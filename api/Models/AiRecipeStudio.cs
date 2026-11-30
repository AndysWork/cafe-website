using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Cafe.Api.Models;

/// <summary>Culinary constraints and explicit per-item cost assumptions for generation.</summary>
public sealed record AiRecipeRequest
{
    public string? MenuItemId { get; init; }
    public string? MenuItemName { get; init; }
    public string Concept { get; init; } = "";
    public string Cuisine { get; init; } = "";
    public string Category { get; init; } = "Snacks & Starters";
    public string? SubCategory { get; init; }
    public int Servings { get; init; } = 1;
    public string YieldUnit { get; init; } = "Plate";
    public decimal? CafeTargetMargin { get; init; }
    public List<string> DietaryTags { get; init; } = [];
    public bool UseInventory { get; init; } = true;
    public int MaxPrepMinutes { get; init; } = 20;
    public string CookingMethod { get; init; } = "Tawa / Oven";
    public List<string> Equipment { get; init; } = ["Oven", "Deep Fryer", "Tandoor"];
    public decimal WastagePercentage { get; init; } = 3;
    public decimal PackagingCost { get; init; }
    public decimal FuelCost { get; init; }
    public decimal OtherDirectCost { get; init; }
}

public sealed class AiRecipeContent
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string DietaryType { get; set; } = "";
    public string YieldDescription { get; set; } = "";
    public int PreparationMinutes { get; set; }
    public int Confidence { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<AiRecipeIngredient> Ingredients { get; set; } = [];
    public List<string> Steps { get; set; } = [];
    public List<string> Allergens { get; set; } = [];
    public List<AiRecipeSubstitution> Substitutions { get; set; } = [];
    public RecipeNutrition Nutrition { get; set; } = new();
}

public sealed class AiRecipeIngredient
{
    public string Name { get; set; } = "";
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal? EstimatedUnitPrice { get; set; }
}

public sealed class AiRecipeSubstitution
{
    public string Ingredient { get; set; } = "";
    public string Replacement { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class AiRecipeLine
{
    public string PriceSource { get; set; } = "local";
    public string? IngredientId { get; set; }
    public string Name { get; set; } = "";
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "";
    public decimal? UnitPrice { get; set; }
    public string? PriceUnit { get; set; }
    public decimal? Cost { get; set; }
    public bool InStock { get; set; }
    public string? Warning { get; set; }
}

public sealed record AiRecipeChannel(string Channel, decimal? SellingPrice, decimal? NetPayout,
    decimal? Profit, decimal? Margin, decimal? DeductionPercentage, decimal? OpexContribution = null);

public sealed class AiRecipeEstimate
{
    public decimal CalculatorOverheadCost { get; set; }
    public List<AiRecipeLine> Lines { get; set; } = [];
    public decimal? IngredientCost { get; set; }
    public decimal? WastageCost { get; set; }
    public decimal? DirectCost { get; set; }
    public decimal? OpexContributionPercentage { get; set; }
    public decimal? OpexPerItem { get; set; }
    public string OpexPeriod { get; set; } = "";
    public string? OpexError { get; set; }
    public bool UsesExpectedOpex { get; set; }
    public decimal? TotalCost { get; set; }
    public List<AiRecipeChannel> Channels { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

[BsonIgnoreExtraElements]
public sealed class AiRecipeSession
{
    [BsonId, BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();
    public string OutletId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string Status { get; set; } = "generated";
    public string? RecipeId { get; set; }
    public string Model { get; set; } = "";
    public long GenerationMilliseconds { get; set; }
    public AiRecipeRequest Request { get; set; } = new();
    public AiRecipeContent Recipe { get; set; } = new();
    public AiRecipeEstimate Estimate { get; set; } = new();
    public string? ImageUrl { get; set; }
    public string? ImageThumbnailUrl { get; set; }
    [BsonIgnoreIfNull]
    public RecipeSopResponse? Sop { get; set; }
    public bool NutritionStale { get; set; }
    public bool SopStale { get; set; }
}

public sealed class RecipeStudioSource
{
    public string SessionId { get; set; } = "";
    public string Model { get; set; } = "";
    public AiRecipeRequest Request { get; set; } = new();
    public AiRecipeContent Recipe { get; set; } = new();
    public bool NutritionStale { get; set; }
    public bool SopStale { get; set; }
}

/// <summary>Human confirmation required before saving an approved recipe.</summary>
public sealed record AiRecipeReviewRequest
{
    public bool ReviewConfirmed { get; init; }
}

/// <summary>Existing outlet menu image to attach to a Studio draft.</summary>
public sealed record AiRecipeImageRequest
{
    public string MenuItemId { get; init; } = "";
}

/// <summary>Studio provider configuration and global pricing contribution settings.</summary>
public sealed record AiRecipeConfigurationResponse(RecipeSettings Settings, bool AiConfigured, string Model,
    string SopModel = "gpt-6.1-terra");

/// <summary>Generated recipe, local estimates and review state without internal audit identities.</summary>
public sealed record AiRecipeSessionResponse(string Id, string Status, string? RecipeId,
    DateTimeOffset CreatedAt, string Model, long GenerationMilliseconds, AiRecipeRequest Request,
    AiRecipeContent Recipe, AiRecipeEstimate Estimate, string? ImageUrl, string? ImageThumbnailUrl,
    RecipeSopResponse? Sop = null, bool NutritionStale = false, bool SopStale = false)
{
    public static AiRecipeSessionResponse From(AiRecipeSession session) =>
        new(session.Id, session.Status, session.RecipeId,
            new DateTimeOffset(DateTime.SpecifyKind(session.CreatedAt, DateTimeKind.Utc)), session.Model,
            session.GenerationMilliseconds, session.Request, session.Recipe, session.Estimate,
            session.ImageUrl, session.ImageThumbnailUrl, session.Sop, session.NutritionStale, session.SopStale);
}
