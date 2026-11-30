using System.Diagnostics;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;

namespace Cafe.Api.Services;

public interface IAiRecipeStudioService
{
    Task<AiRecipeConfigurationResponse> ConfigurationAsync(string outletId, CancellationToken ct);
    Task<AiRecipeSession> GenerateAsync(string outletId, string userId, AiRecipeRequest request, CancellationToken ct);
    Task<AiRecipeSession> GetAsync(string outletId, string id, CancellationToken ct);
    Task<List<AiRecipeSession>> ListAsync(string outletId, int page, bool savedOnly, CancellationToken ct);
    Task DeleteAsync(string outletId, string id, CancellationToken ct);
    Task<AiRecipeSession> SaveDraftAsync(string outletId, string id, CancellationToken ct);
    Task<AiRecipeSession> ApproveAsync(string outletId, string id, bool reviewConfirmed, CancellationToken ct);
    Task<MenuItemRecipe> CalculatorAsync(string outletId, string id, CancellationToken ct);
    Task<AiRecipeSession> UseMenuImageAsync(string outletId, string id, string menuItemId, CancellationToken ct);
    Task<AiRecipeSession> UploadImageAsync(string outletId, string id, Stream stream, string fileName, string contentType, CancellationToken ct);
}

public sealed class AiRecipeStudioService(IAiRecipeGenerator generator, IAiRecipeStudioRepository store,
    IPricingRepository pricing, IInventoryRepository inventory, IMenuRepository menu, BlobStorageService blobs) : IAiRecipeStudioService
{
    public async Task<AiRecipeConfigurationResponse> ConfigurationAsync(string outletId, CancellationToken ct)
    {
        var settings = await pricing.GetRecipeSettingsAsync().WaitAsync(ct);
        return new(settings ?? new RecipeSettings(), generator.IsConfigured, generator.Model);
    }

    public async Task<AiRecipeSession> GenerateAsync(string outletId, string userId, AiRecipeRequest request, CancellationToken ct)
    {
        Validate(request);
        if (!generator.IsConfigured)
            throw new RecipeStudioException(503, "OpenAI is not configured. Set OpenAI__ApiKey on the API server.");
        var selectedMenuItem = (await menu.GetMenuAsync(outletId).WaitAsync(ct))
            .FirstOrDefault(item => item.Id == request.MenuItemId);
        if (selectedMenuItem == null)
            throw new RecipeStudioException(400, "Select an existing menu item from this outlet.");
        request = request with { MenuItemName = selectedMenuItem.Name, Concept = request.Concept.Trim() };
        var ingredientsTask = pricing.GetIngredientsAsync(outletId);
        var inventoryTask = inventory.GetActiveInventoryAsync(outletId);
        var configTask = ConfigurationAsync(outletId, ct);
        await Task.WhenAll(ingredientsTask, inventoryTask, configTask).WaitAsync(ct);
        var stocks = await inventoryTask;
        var available = stocks.Where(item => item.CurrentStock > 0 &&
            (!item.ExpiryDate.HasValue || item.ExpiryDate.Value.Date >= MongoService.GetIstNow().Date))
            .Select(item => item.IngredientName).Distinct(StringComparer.OrdinalIgnoreCase).Take(200).ToArray();
        var clock = Stopwatch.StartNew();
        var recipe = await generator.GenerateAsync(request, available, ct);
        recipe.Name = selectedMenuItem.Name;
        var config = await configTask;
        var session = new AiRecipeSession
        {
            OutletId = outletId, CreatedBy = userId, Model = generator.Model, Request = request, Recipe = recipe,
            GenerationMilliseconds = clock.ElapsedMilliseconds,
            Estimate = RecipeStudioCosting.Estimate(recipe, request, await ingredientsTask, stocks, config.Settings)
        };
        session.ImageUrl = selectedMenuItem.ImageUrl;
        session.ImageThumbnailUrl = selectedMenuItem.ImageThumbnailUrl;
        await store.InsertAsync(session, ct);
        return session;
    }

    public async Task<AiRecipeSession> GetAsync(string outletId, string id, CancellationToken ct)
    {
        if (!MongoDB.Bson.ObjectId.TryParse(id, out _))
            throw new RecipeStudioException(400, "Invalid Studio recipe ID.");
        var session = await store.GetAsync(outletId, id, ct) ??
            throw new RecipeStudioException(404, "Studio recipe not found in this outlet.");
        RecipeStudioCosting.ApplyPricing(session.Estimate, session.Request,
            await pricing.GetRecipeSettingsAsync().WaitAsync(ct) ?? new RecipeSettings());
        return session;
    }

    public async Task<List<AiRecipeSession>> ListAsync(string outletId, int page, bool savedOnly, CancellationToken ct)
    {
        if (page is < 1 or > 10000) throw new RecipeStudioException(400, "Page must be between 1 and 10000.");
        var sessions = await store.ListAsync(outletId, page, savedOnly, ct);
        if (sessions.Count > 0)
        {
            var settings = await pricing.GetRecipeSettingsAsync().WaitAsync(ct) ?? new RecipeSettings();
            foreach (var session in sessions)
                RecipeStudioCosting.ApplyPricing(session.Estimate, session.Request, settings);
        }
        return sessions;
    }

    public async Task DeleteAsync(string outletId, string id, CancellationToken ct)
    {
        if (!MongoDB.Bson.ObjectId.TryParse(id, out _))
            throw new RecipeStudioException(400, "Invalid Studio recipe ID.");
        if (!await store.DeleteAsync(outletId, id, ct))
            throw new RecipeStudioException(404, "Studio recipe not found in this outlet.");
    }

    public async Task<AiRecipeSession> SaveDraftAsync(string outletId, string id, CancellationToken ct)
    {
        await GetAsync(outletId, id, ct);
        await store.SaveDraftAsync(outletId, id, ct);
        return await GetAsync(outletId, id, ct);
    }

    public async Task<AiRecipeSession> ApproveAsync(string outletId, string id, bool reviewConfirmed, CancellationToken ct)
    {
        if (!reviewConfirmed) throw new RecipeStudioException(400, "Review the recipe, allergens and estimates before approving.");
        var session = await GetAsync(outletId, id, ct);
        if (session.Status == "approved") return session;
        var recipe = CalculatorRecipe(session);
        recipe.Notes = "Reviewed and approved by an administrator.\n" + recipe.Notes;
        await store.ApproveAsync(session, recipe, ct);
        return await GetAsync(outletId, id, ct);
    }

    public async Task<MenuItemRecipe> CalculatorAsync(string outletId, string id, CancellationToken ct)
    {
        var session = await GetAsync(outletId, id, ct);
        if (session.RecipeId == null) return CalculatorRecipe(session);
        var saved = await pricing.GetRecipeByIdAsync(session.RecipeId).WaitAsync(ct);
        if (saved == null || saved.OutletId != outletId)
            throw new RecipeStudioException(404, "The approved recipe was not found in this outlet.");
        return saved;
    }

    public static MenuItemRecipe CalculatorRecipe(AiRecipeSession session)
    {
        var estimate = session.Estimate;
        var recipe = new MenuItemRecipe
        {
            Id = session.RecipeId, OutletId = session.OutletId, MenuItemName = session.Recipe.Name,
            MenuItemId = session.Request.MenuItemId,
            DietaryType = session.Recipe.DietaryType,
            Ingredients = session.Recipe.Ingredients.Select((item, index) =>
            {
                var line = estimate.Lines.ElementAtOrDefault(index);
                var needsPricing = line == null || !line.Cost.HasValue || !line.UnitPrice.HasValue || string.IsNullOrWhiteSpace(line.IngredientId);
                return new IngredientUsage
                {
                    IngredientId = line?.IngredientId ?? "", IngredientName = item.Name, Quantity = item.Quantity,
                    Unit = item.Unit, UnitPrice = line?.UnitPrice, PriceUnit = line?.PriceUnit, TotalCost = line?.Cost,
                    NeedsPricing = needsPricing,
                    PricingWarning = needsPricing ? line?.Warning ?? "Link this ingredient and enter a valid local price in Recipe Calculator." : null
                };
            }).ToList(),
            Instructions = string.Join("\n", session.Recipe.Steps.Select((step, index) => $"{index + 1}. {step}")),
            Nutrition = session.Recipe.Nutrition, PreparationTimeMinutes = session.Recipe.PreparationMinutes,
            Notes = $"AI-assisted recipe ({session.Status}). Nutrition and allergen estimates require independent verification.\n{session.Recipe.Description}",
            TotalIngredientCost = estimate.IngredientCost ?? 0,
            TotalOverheadCost = (estimate.DirectCost - estimate.IngredientCost) ?? 0,
            TotalMakingCost = estimate.DirectCost ?? 0,
            OverheadCosts = new OverheadCosts
            {
                LabourCharge = 0, RentAllocation = 0, ElectricityCharge = 0, Miscellaneous = 0,
                WastagePercentage = session.Request.WastagePercentage
            },
            StudioDirectCosts = new RecipeStudioDirectCosts
            {
                PackagingCost = session.Request.PackagingCost, FuelCost = session.Request.FuelCost,
                OtherCost = session.Request.OtherDirectCost
            },
            StudioSource = new RecipeStudioSource
            {
                SessionId = session.Id, Model = session.Model, Request = session.Request, Recipe = session.Recipe
            },
            SuggestedSellingPrice = estimate.Channels.FirstOrDefault()?.SellingPrice ?? 0,
            ImageUrl = session.ImageUrl, ImageThumbnailUrl = session.ImageThumbnailUrl
        };
        var unresolved = recipe.Ingredients.Where(line => line.NeedsPricing).Select(line => line.IngredientName).ToArray();
        if (unresolved.Length > 0)
            recipe.Notes += $"\nNeeds pricing before cost estimates are available: {string.Join(", ", unresolved)}.";
        return recipe;
    }

    public async Task<AiRecipeSession> UseMenuImageAsync(string outletId, string id, string menuItemId, CancellationToken ct)
    {
        await EditableAsync(outletId, id, ct);
        var item = (await menu.GetMenuAsync(outletId).WaitAsync(ct)).FirstOrDefault(item => item.Id == menuItemId);
        if (item == null || string.IsNullOrWhiteSpace(item.ImageUrl))
            throw new RecipeStudioException(400, "Select an existing image from this outlet.");
        await store.SaveImageAsync(outletId, id, item.ImageUrl, item.ImageThumbnailUrl ?? item.ImageUrl, ct);
        return await GetAsync(outletId, id, ct);
    }

    public async Task<AiRecipeSession> UploadImageAsync(string outletId, string id, Stream stream,
        string fileName, string contentType, CancellationToken ct)
    {
        await EditableAsync(outletId, id, ct);
        var (url, thumbnail) = await blobs.UploadMenuImageAsync(stream, fileName, contentType, outletId).WaitAsync(ct);
        try { await store.SaveImageAsync(outletId, id, url, thumbnail, ct); }
        catch
        {
            await blobs.DeleteMenuImageAsync(url);
            throw;
        }
        return await GetAsync(outletId, id, ct);
    }

    private async Task EditableAsync(string outletId, string id, CancellationToken ct)
    {
        if ((await GetAsync(outletId, id, ct)).Status == "approved")
            throw new RecipeStudioException(409, "Approved recipes are read-only in Studio. Edit the saved recipe in Recipe Calculator.");
    }

    public static void Validate(AiRecipeRequest request)
    {
        var allowedTags = new[] { "Vegetarian", "Non-Vegetarian", "Eggless", "Vegan", "Jain Friendly", "High Protein", "Spicy" };
        if (!MongoDB.Bson.ObjectId.TryParse(request.MenuItemId, out _) ||
            request.Concept == null || request.Concept.Length > 250 ||
            request.Cuisine == null || request.Cuisine.Length > 60 ||
            string.IsNullOrWhiteSpace(request.Category) || request.Category.Length > 80 ||
            request.SubCategory?.Length > 80 ||
            request.Servings is < 1 or > 100 || request.MaxPrepMinutes is < 1 or > 240 ||
            !new[] { "Plate", "Bowl", "Piece", "Glass" }.Contains(request.YieldUnit) ||
            string.IsNullOrWhiteSpace(request.CookingMethod) || request.CookingMethod.Length > 80 ||
            request.Equipment is not { Count: <= 10 } || request.Equipment.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 60) ||
            request.DietaryTags is not { Count: <= 7 } || request.DietaryTags.Any(tag => !allowedTags.Contains(tag)) ||
            request.CafeTargetMargin is < 0 or >= 100 || request.WastagePercentage is < 0 or > 100 ||
            new[] { request.PackagingCost, request.FuelCost, request.OtherDirectCost }.Any(cost => cost is < 0 or > 100000))
            throw new RecipeStudioException(400, "Invalid recipe constraints, quantities, margins or direct costs.");
        if (request.DietaryTags.Contains("Non-Vegetarian") &&
            request.DietaryTags.Any(tag => tag is "Vegetarian" or "Vegan" or "Jain Friendly"))
            throw new RecipeStudioException(400, "Choose compatible dietary tags.");
    }
}
