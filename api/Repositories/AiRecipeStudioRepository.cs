using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Repositories;

public interface IAiRecipeStudioRepository
{
    Task InsertAsync(AiRecipeSession session, CancellationToken ct);
    Task<AiRecipeSession?> GetAsync(string outletId, string id, CancellationToken ct);
    Task<List<AiRecipeSession>> ListAsync(string outletId, int page, bool savedOnly, CancellationToken ct);
    Task<bool> DeleteAsync(string outletId, string id, CancellationToken ct);
    Task SaveDraftAsync(string outletId, string id, CancellationToken ct);
    Task SaveImageAsync(string outletId, string id, string url, string thumbnail, CancellationToken ct);
    Task ApproveAsync(AiRecipeSession session, MenuItemRecipe recipe, CancellationToken ct);
    Task SaveSopAsync(string outletId, string id, RecipeSopResponse sop, CancellationToken ct);
    Task SaveCalculatorAsync(AiRecipeSession session, MenuItemRecipe recipe, CancellationToken ct);
    Task SaveNutritionAsync(AiRecipeSession session, CancellationToken ct);
}

public sealed class AiRecipeStudioRepository(IMongoDatabase database) : IAiRecipeStudioRepository
{
    private readonly IMongoCollection<AiRecipeSession> sessions = database.GetCollection<AiRecipeSession>("AiRecipeSessions");
    private readonly IMongoCollection<MenuItemRecipe> recipes = database.GetCollection<MenuItemRecipe>("Recipes");

    private FilterDefinition<AiRecipeSession> SessionFilter(string outletId, string id) =>
        Builders<AiRecipeSession>.Filter.And(
            Builders<AiRecipeSession>.Filter.Eq("_id", ObjectId.Parse(id)),
            Builders<AiRecipeSession>.Filter.Eq(session => session.OutletId, outletId));

    public Task InsertAsync(AiRecipeSession session, CancellationToken ct) =>
        sessions.InsertOneAsync(session, cancellationToken: ct);

    public Task<AiRecipeSession?> GetAsync(string outletId, string id, CancellationToken ct)
    {
        var filter = SessionFilter(outletId, id);
        return sessions.Find(filter).FirstOrDefaultAsync(ct)!;
    }

    public Task<List<AiRecipeSession>> ListAsync(string outletId, int page, bool savedOnly, CancellationToken ct)
    {
        var filter = Builders<AiRecipeSession>.Filter.Eq(session => session.OutletId, outletId);
        if (savedOnly) filter &= Builders<AiRecipeSession>.Filter.In(session => session.Status, ["draft", "approved"]);
        return sessions.Find(filter).SortByDescending(session => session.CreatedAt).ThenByDescending(session => session.Id)
            .Skip((page - 1) * 20).Limit(20).ToListAsync(ct);
    }

    public async Task<bool> DeleteAsync(string outletId, string id, CancellationToken ct)
    {
        var result = await sessions.DeleteOneAsync(SessionFilter(outletId, id), ct);
        if (result.DeletedCount == 0) return false;
        await recipes.UpdateManyAsync(item => item.OutletId == outletId && item.StudioSource != null &&
                item.StudioSource.SessionId == id,
            Builders<MenuItemRecipe>.Update.Unset(item => item.StudioSource), cancellationToken: ct);
        return true;
    }

    public async Task SaveDraftAsync(string outletId, string id, CancellationToken ct)
    {
        var filter = Builders<AiRecipeSession>.Filter.And(
            SessionFilter(outletId, id),
            Builders<AiRecipeSession>.Filter.Eq(session => session.Status, "generated"));
        await sessions.UpdateOneAsync(filter, Builders<AiRecipeSession>.Update.Set(session => session.Status, "draft")
            .Set(session => session.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);
    }

    public async Task SaveSopAsync(string outletId, string id, RecipeSopResponse sop, CancellationToken ct)
    {
        var result = await sessions.UpdateOneAsync(SessionFilter(outletId, id),
            Builders<AiRecipeSession>.Update.Set(session => session.Sop, sop)
                .Set(session => session.SopStale, false)
                .Set(session => session.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);
        if (result.MatchedCount == 0)
            throw new RecipeStudioException(404, "Studio recipe not found in this outlet.");
    }

    public async Task SaveCalculatorAsync(AiRecipeSession session, MenuItemRecipe recipe, CancellationToken ct)
    {
        recipe.Id = session.RecipeId ?? session.Id;
        if (await recipes.Find(item => item.OutletId == session.OutletId &&
            item.MenuItemName == recipe.MenuItemName && item.Id != recipe.Id).AnyAsync(ct))
            throw new RecipeStudioException(409, "A recipe with this name already exists. Open that recipe instead.");
        await recipes.ReplaceOneAsync(item => item.Id == recipe.Id && item.OutletId == session.OutletId,
            recipe, new ReplaceOptions { IsUpsert = true }, ct);
        session.RecipeId = recipe.Id;
        session.Status = "approved";
        session.UpdatedAt = DateTime.UtcNow;
        UpdateResult result;
        try
        {
            result = await sessions.UpdateOneAsync(SessionFilter(session.OutletId, session.Id),
                Builders<AiRecipeSession>.Update.Set(item => item.Recipe, session.Recipe)
                    .Set(item => item.Estimate, session.Estimate).Set(item => item.Request, session.Request)
                    .Set(item => item.RecipeId, recipe.Id).Set(item => item.Status, session.Status)
                    .Set(item => item.ImageUrl, recipe.ImageUrl).Set(item => item.ImageThumbnailUrl, recipe.ImageThumbnailUrl)
                    .Set(item => item.NutritionStale, session.NutritionStale).Set(item => item.SopStale, session.SopStale)
                    .Set(item => item.UpdatedAt, session.UpdatedAt), cancellationToken: ct);
        }
        catch (MongoException ex)
        {
            throw new RecipeStudioException(503, "Calculator recipe was saved, but Studio synchronization failed. Retry Save to complete synchronization.", ex);
        }
        if (result.MatchedCount == 0)
            throw new RecipeStudioException(409, "Calculator recipe was saved, but its Studio entry was removed. Reopen the saved Calculator recipe.");
    }

    public async Task SaveNutritionAsync(AiRecipeSession session, CancellationToken ct)
    {
        if (session.RecipeId != null)
        {
            var result = await recipes.UpdateOneAsync(item => item.Id == session.RecipeId && item.OutletId == session.OutletId,
                Builders<MenuItemRecipe>.Update.Set(item => item.Nutrition, session.Recipe.Nutrition)
                    .Set(item => item.StudioSource!.Recipe.Nutrition, session.Recipe.Nutrition)
                    .Set(item => item.StudioSource!.NutritionStale, false), cancellationToken: ct);
            if (result.MatchedCount == 0)
                throw new RecipeStudioException(404, "The linked Calculator recipe was not found. Nutrition was not updated.");
        }
        session.NutritionStale = false;
        session.UpdatedAt = DateTime.UtcNow;
        var saved = await sessions.UpdateOneAsync(SessionFilter(session.OutletId, session.Id),
            Builders<AiRecipeSession>.Update.Set(item => item.Recipe.Nutrition, session.Recipe.Nutrition)
                .Set(item => item.NutritionStale, false).Set(item => item.UpdatedAt, session.UpdatedAt), cancellationToken: ct);
        if (saved.MatchedCount == 0)
            throw new RecipeStudioException(409, "The Studio entry was removed while saving nutrition. Refresh before retrying.");
    }

    public async Task SaveImageAsync(string outletId, string id, string url, string thumbnail, CancellationToken ct)
    {
        var filter = Builders<AiRecipeSession>.Filter.And(
            SessionFilter(outletId, id),
            Builders<AiRecipeSession>.Filter.Ne(session => session.Status, "approved"));
        var result = await sessions.UpdateOneAsync(filter, Builders<AiRecipeSession>.Update.Set(session => session.ImageUrl, url)
            .Set(session => session.ImageThumbnailUrl, thumbnail).Set(session => session.UpdatedAt, DateTime.UtcNow),
            cancellationToken: ct);
        if (result.MatchedCount == 0)
            throw new RecipeStudioException(409, "The recipe was approved while the image was being uploaded.");
    }

    public async Task ApproveAsync(AiRecipeSession session, MenuItemRecipe recipe, CancellationToken ct)
    {
        // A stable ID makes approval retry-safe, including a failure between recipe insertion and session update.
        recipe.Id = session.Id;
        var duplicate = await recipes.Find(item => item.OutletId == session.OutletId &&
            item.MenuItemName == recipe.MenuItemName && item.Id != recipe.Id).AnyAsync(ct);
        if (duplicate)
            throw new RecipeStudioException(409, "A recipe with this name already exists. Review it in Recipe Calculator instead of overwriting it.");
        try
        {
            await recipes.UpdateOneAsync(item => item.Id == recipe.Id && item.OutletId == session.OutletId,
                new BsonDocument("$setOnInsert", recipe.ToBsonDocument()),
                new UpdateOptions { IsUpsert = true }, ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            if (!await recipes.Find(item => item.Id == recipe.Id && item.OutletId == session.OutletId).AnyAsync(ct))
                throw;
        }
        await sessions.UpdateOneAsync(SessionFilter(session.OutletId, session.Id),
            Builders<AiRecipeSession>.Update.Set(item => item.Status, "approved")
                .Set(item => item.RecipeId, recipe.Id).Set(item => item.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);
    }
}
