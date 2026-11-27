using Cafe.Api.Models;
using Cafe.Api.Repositories;
using MongoDB.Bson;

namespace Cafe.Api.Services;

public interface IAiRecipeSopGenerator
{
    string Model { get; }
    Task<RecipeSopTranslation> GenerateAsync(AiRecipeContent recipe, RecipeSopRequest settings, CancellationToken ct);
}

public interface IRecipeSopService
{
    string Model { get; }
    Task<RecipeSopResponse> GetAsync(string outletId, string id, CancellationToken ct);
    Task<RecipeSopResponse> GenerateAsync(string outletId, string id, RecipeSopRequest settings, CancellationToken ct);
}

public sealed class RecipeSopService(IAiRecipeStudioRepository store, IAiRecipeSopGenerator generator) : IRecipeSopService
{
    public string Model => generator.Model;

    public async Task<RecipeSopResponse> GetAsync(string outletId, string id, CancellationToken ct) =>
        (await SessionAsync(outletId, id, ct)).Sop ??
        throw new RecipeStudioException(404, "No SOP has been generated for this recipe.");

    public async Task<RecipeSopResponse> GenerateAsync(string outletId, string id, RecipeSopRequest settings, CancellationToken ct)
    {
        var session = await SessionAsync(outletId, id, ct);
        Validate(session, settings);
        var translated = await generator.GenerateAsync(session.Recipe, settings, ct);
        if (!OpenAiRecipeGenerator.IsValidSop(translated, session.Recipe, settings))
            throw new RecipeStudioException(502, "AI returned an incomplete Bengali translation or changed recipe numbers/units. No SOP was saved. Try again.");
        var sop = new RecipeSopResponse(generator.Model, DateTimeOffset.UtcNow,
            session.Recipe.Name, translated.RecipeNameBengali, session.Recipe.PreparationMinutes,
            session.Request.YieldUnit, settings, translated.CookingMethodBengali, translated.OvenModeBengali,
            session.Recipe.Ingredients.Select((item, index) =>
                new RecipeSopIngredient(item.Name, translated.IngredientNamesBengali[index], item.Quantity, item.Unit)).ToList(),
            session.Recipe.Steps.Select((step, index) => new RecipeSopStep(step, translated.StepsBengali[index])).ToList());
        await store.SaveSopAsync(outletId, id, sop, ct);
        return sop;
    }

    private async Task<AiRecipeSession> SessionAsync(string outletId, string id, CancellationToken ct)
    {
        if (!ObjectId.TryParse(id, out _)) throw new RecipeStudioException(400, "Invalid Studio recipe ID.");
        return await store.GetAsync(outletId, id, ct) ??
            throw new RecipeStudioException(404, "Studio recipe not found in this outlet.");
    }

    public static bool RequiresOven(AiRecipeContent recipe, string method) =>
        method.Contains("oven", StringComparison.OrdinalIgnoreCase) ||
        recipe.Steps.Any(step => step.Contains("oven", StringComparison.OrdinalIgnoreCase));

    public static void Validate(AiRecipeSession session, RecipeSopRequest settings)
    {
        if (session.Recipe.Ingredients is not { Count: > 0 } || session.Recipe.Steps is not { Count: > 0 })
            throw new RecipeStudioException(422, "A recipe with ingredients and preparation steps is required for an SOP.");
        if (settings.MaxPrepMinutes is < 1 or > 120 ||
            session.Recipe.PreparationMinutes > settings.MaxPrepMinutes)
            throw new RecipeStudioException(400, "Enter a maximum preparation time between 1 and 120 minutes that covers this recipe.");
        if (session.Request.MaxPrepMinutes > 0 && settings.MaxPrepMinutes != session.Request.MaxPrepMinutes)
            throw new RecipeStudioException(400, "Keep the original recipe's maximum preparation time.");
        if (string.IsNullOrWhiteSpace(settings.CookingMethod) || settings.CookingMethod.Length > 60 ||
            (!string.IsNullOrWhiteSpace(session.Request.CookingMethod) && settings.CookingMethod != session.Request.CookingMethod))
            throw new RecipeStudioException(400, "Keep the original recipe's cooking method, or enter it if missing.");

        if (RequiresOven(session.Recipe, settings.CookingMethod))
        {
            if (settings.OvenTemperatureCelsius is null or < 30 or > 350 ||
                settings.OvenMode is not ("Convection" or "Conventional" or "Grill") ||
                settings.OvenPreheatMinutes is null or < 0 ||
                settings.OvenCookingMinutes is null or <= 0 ||
                settings.OvenPreheatMinutes + settings.OvenCookingMinutes > settings.MaxPrepMinutes)
                throw new RecipeStudioException(400, "Confirm oven temperature (30–350°C), mode, preheat time and cooking time within the maximum preparation time.");
        }
        else if (settings.OvenTemperatureCelsius != null || settings.OvenMode != null ||
            settings.OvenPreheatMinutes != null || settings.OvenCookingMinutes != null)
            throw new RecipeStudioException(400, "Oven settings do not apply to this recipe's preparation method.");
    }
}
