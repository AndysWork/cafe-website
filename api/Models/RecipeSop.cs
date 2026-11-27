namespace Cafe.Api.Models;

/// <summary>Confirmed preparation limits and oven settings for a bilingual recipe SOP.</summary>
public sealed record RecipeSopRequest
{
    public int MaxPrepMinutes { get; init; }
    public string CookingMethod { get; init; } = "";
    public decimal? OvenTemperatureCelsius { get; init; }
    public string? OvenMode { get; init; }
    public int? OvenPreheatMinutes { get; init; }
    public int? OvenCookingMinutes { get; init; }
}

public sealed record RecipeSopTranslation
{
    public string RecipeNameBengali { get; init; } = "";
    public string CookingMethodBengali { get; init; } = "";
    public string? OvenModeBengali { get; init; }
    public List<string> IngredientNamesBengali { get; init; } = [];
    public List<string> StepsBengali { get; init; } = [];
}

/// <summary>One original ingredient with its Bengali name and unchanged per-serving quantity/unit.</summary>
public sealed record RecipeSopIngredient(string EnglishName, string BengaliName, decimal Quantity, string Unit);

/// <summary>An original preparation step with its Bengali translation.</summary>
public sealed record RecipeSopStep(string English, string Bengali);

/// <summary>Saved bilingual SOP with original culinary data and confirmed oven instructions.</summary>
public sealed record RecipeSopResponse(string Model, DateTimeOffset GeneratedAt,
    string RecipeNameEnglish, string RecipeNameBengali, int PreparationMinutes, string YieldUnit,
    RecipeSopRequest Settings, string CookingMethodBengali, string? OvenModeBengali,
    List<RecipeSopIngredient> Ingredients, List<RecipeSopStep> Steps);
