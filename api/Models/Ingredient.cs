using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using Cafe.Api.Services;

namespace Cafe.Api.Models
{
    public class Ingredient : ISoftDeletable
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string? Id { get; set; }

        [BsonElement("outletId")]
        [BsonRepresentation(BsonType.ObjectId)]
        [BsonIgnoreIfNull]
        public string? OutletId { get; set; }

        [BsonElement("name")]
        public required string Name { get; set; }

        [BsonElement("category")]
        public required string Category { get; set; } // vegetables, spices, dairy, meat, grains, oils, beverages, others

        [BsonElement("marketPrice")]
        public decimal MarketPrice { get; set; }

        [BsonElement("unit")]
        public required string Unit { get; set; } // kg, gm, ml, pc, ltr

        [BsonElement("lastUpdated")]
        public DateTime LastUpdated { get; set; } = MongoService.GetIstNow();

        [BsonElement("isActive")]
        public bool IsActive { get; set; } = true;

        // Price tracking fields
        [BsonElement("priceSource")]
        public string PriceSource { get; set; } = "manual"; // manual, agmarknet, scraped, api

        [BsonElement("lastPriceFetch")]
        public DateTime? LastPriceFetch { get; set; }

        [BsonElement("priceChangePercentage")]
        public decimal? PriceChangePercentage { get; set; }

        [BsonElement("previousPrice")]
        public decimal? PreviousPrice { get; set; }

        [BsonElement("autoUpdateEnabled")]
        public bool AutoUpdateEnabled { get; set; } = false;

        [BsonElement("createdAt")]
        public DateTime CreatedAt { get; set; } = MongoService.GetIstNow();

        [BsonElement("updatedAt")]
        public DateTime UpdatedAt { get; set; } = MongoService.GetIstNow();

        // Soft-delete support
        [BsonElement("isDeleted")]  public bool IsDeleted { get; set; }
        [BsonElement("deletedAt")] public DateTime? DeletedAt { get; set; }
        [BsonElement("deletedBy")] public string? DeletedBy { get; set; }
    }

    public class IngredientUsage
    {
        public string? PriceSource { get; set; }
        [BsonElement("ingredientId")]
        public required string IngredientId { get; set; }

        [BsonElement("ingredientName")]
        public required string IngredientName { get; set; }

        [BsonElement("quantity")]
        public decimal Quantity { get; set; }

        [BsonElement("unit")]
        public required string Unit { get; set; }

        [BsonElement("unitPrice")]
        public decimal? UnitPrice { get; set; }

        [BsonElement("priceUnit")]
        [BsonIgnoreIfNull]
        public string? PriceUnit { get; set; }

        [BsonElement("totalCost")]
        public decimal? TotalCost { get; set; }

        [BsonIgnoreIfDefault]
        public bool NeedsPricing { get; set; }

        [BsonIgnoreIfNull]
        public string? PricingWarning { get; set; }
    }

    public class OverheadCosts
    {
        [BsonElement("labourCharge")]
        public decimal LabourCharge { get; set; } = 10;

        [BsonElement("rentAllocation")]
        public decimal RentAllocation { get; set; } = 5;

        [BsonElement("electricityCharge")]
        public decimal ElectricityCharge { get; set; } = 3;

        [BsonElement("wastagePercentage")]
        public decimal WastagePercentage { get; set; } = 5;

        [BsonElement("miscellaneous")]
        public decimal Miscellaneous { get; set; } = 2;

        [BsonElement("operationalHoursPerDay")]
        public int OperationalHoursPerDay { get; set; } = 11;

        [BsonElement("workingDaysPerMonth")]
        public int WorkingDaysPerMonth { get; set; } = 30;
    }

    public class OilUsage
    {
        [BsonElement("fryingTimeMinutes")]
        public decimal FryingTimeMinutes { get; set; }

        [BsonElement("oilCapacityLiters")]
        public decimal OilCapacityLiters { get; set; }

        [BsonElement("oilPricePer750ml")]
        public decimal OilPricePer750ml { get; set; }

        [BsonElement("oilUsageDays")]
        public decimal OilUsageDays { get; set; }

        [BsonElement("oilUsageHoursPerDay")]
        public decimal OilUsageHoursPerDay { get; set; }

        [BsonElement("calculatedOilCost")]
        public decimal CalculatedOilCost { get; set; }
    }

    public class PriceForecastData
    {
        [BsonElement("packagingCost")]
        public decimal PackagingCost { get; set; }

        [BsonElement("onlineDeduction")]
        public decimal OnlineDeduction { get; set; }

        [BsonElement("onlineDiscount")]
        public decimal OnlineDiscount { get; set; }

        [BsonElement("shopPrice")]
        public decimal ShopPrice { get; set; }

        [BsonElement("shopDeliveryPrice")]
        public decimal ShopDeliveryPrice { get; set; }

        [BsonElement("onlinePrice")]
        public decimal OnlinePrice { get; set; }

        [BsonElement("webPrice")]
        public decimal WebPrice { get; set; }

        [BsonElement("onlinePayout")]
        public decimal OnlinePayout { get; set; }

        [BsonElement("onlineProfit")]
        public decimal OnlineProfit { get; set; }

        [BsonElement("offlineProfit")]
        public decimal OfflineProfit { get; set; }

        [BsonElement("takeawayProfit")]
        public decimal TakeawayProfit { get; set; }

        [BsonElement("webProfit")]
        public decimal WebProfit { get; set; }

        // Future pricing for planning
        [BsonElement("futureShopPrice")]
        public decimal? FutureShopPrice { get; set; }

        [BsonElement("futureOnlinePrice")]
        public decimal? FutureOnlinePrice { get; set; }

        [BsonElement("futureWebPrice")]
        public decimal? FutureWebPrice { get; set; }

        [BsonElement("futureShopProfit")]
        public decimal? FutureShopProfit { get; set; }

        [BsonElement("futureOnlineProfit")]
        public decimal? FutureOnlineProfit { get; set; }

        [BsonElement("futureWebProfit")]
        public decimal? FutureWebProfit { get; set; }
    }

    public class KptAnalysis
    {
        [BsonElement("avgPreparationTime")]
        public decimal AvgPreparationTime { get; set; }

        [BsonElement("minPreparationTime")]
        public decimal MinPreparationTime { get; set; }

        [BsonElement("maxPreparationTime")]
        public decimal MaxPreparationTime { get; set; }

        [BsonElement("medianPreparationTime")]
        public decimal MedianPreparationTime { get; set; }

        [BsonElement("stdDeviation")]
        public decimal StdDeviation { get; set; }

        [BsonElement("orderCount")]
        public decimal OrderCount { get; set; }
    }

    public class RecipeNutrition
    {
        [BsonElement("calories")]
        public decimal? Calories { get; set; }

        [BsonElement("proteinGrams")]
        public decimal? ProteinGrams { get; set; }

        [BsonElement("carbohydratesGrams")]
        public decimal? CarbohydratesGrams { get; set; }

        [BsonElement("fatGrams")]
        public decimal? FatGrams { get; set; }

        public decimal? FibreGrams { get; set; }
        public decimal? SugarGrams { get; set; }
        public decimal? SaturatedFatGrams { get; set; }
        public decimal? SodiumMg { get; set; }
        public decimal? CholesterolMg { get; set; }
        public decimal? CalciumMg { get; set; }
        public decimal? IronMg { get; set; }
        public decimal? PotassiumMg { get; set; }
        public decimal? VitaminAMcg { get; set; }
        public decimal? VitaminCMg { get; set; }
        public decimal? VitaminDMcg { get; set; }
        public decimal? VitaminB12Mcg { get; set; }

        public bool IsValid() => new[] { Calories, ProteinGrams, CarbohydratesGrams, FatGrams,
            FibreGrams, SugarGrams, SaturatedFatGrams, SodiumMg, CholesterolMg, CalciumMg,
            IronMg, PotassiumMg, VitaminAMcg, VitaminCMg, VitaminDMcg, VitaminB12Mcg }
            .All(value => value == null || value is >= 0 and <= 100000);
    }

    public class PlatformPricingAssumptions
    {
        [BsonElement("deductionPercentage")]
        public decimal? DeductionPercentage { get; set; }

        [BsonElement("fixedDeduction")]
        public decimal? FixedDeduction { get; set; }
    }

    public class RecipePricingAssumptions
    {
        [BsonElement("targetMarginPercentage")]
        public decimal? TargetMarginPercentage { get; set; }

        [BsonElement("zomato")]
        public PlatformPricingAssumptions? Zomato { get; set; }

        [BsonElement("swiggy")]
        public PlatformPricingAssumptions? Swiggy { get; set; }

        [BsonElement("aggregator")]
        public PlatformPricingAssumptions? Aggregator { get; set; }

        public bool IsValid() =>
            (TargetMarginPercentage == null || TargetMarginPercentage is >= 0 and < 100) &&
            new[] { Zomato, Swiggy, Aggregator }.All(platform => platform == null ||
                ((platform.DeductionPercentage == null || platform.DeductionPercentage is >= 0 and < 100) &&
                 platform.FixedDeduction.GetValueOrDefault() >= 0));
    }

    public class RecipeSettings
    {
        [BsonId]
        public string Id { get; set; } = "global";

        [BsonElement("cafeTargetMargin")]
        public decimal? CafeTargetMargin { get; set; }

        [BsonElement("aggregatorTargetMargin")]
        public decimal? AggregatorTargetMargin { get; set; }

        [BsonElement("aggregatorDeductionPercentage")]
        public decimal? AggregatorDeductionPercentage { get; set; }

        [BsonElement("foodCostThreshold")]
        public decimal? FoodCostThreshold { get; set; }

        [BsonElement("opexThreshold")]
        public decimal? OpexThreshold { get; set; }
    }

    public class MenuItemRecipe
    {
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string? Id { get; set; }

        [BsonElement("menuItemId")]
        public string? MenuItemId { get; set; }

        [BsonIgnoreIfNull]
        public string? ImageUrl { get; set; }

        [BsonIgnoreIfNull]
        public string? ImageThumbnailUrl { get; set; }

        [BsonIgnoreIfNull]
        public RecipeStudioDirectCosts? StudioDirectCosts { get; set; }

        [BsonIgnoreIfNull]
        public RecipeStudioSource? StudioSource { get; set; }

        [BsonElement("menuItemName")]
        public required string MenuItemName { get; set; }

        [BsonElement("dietaryType")]
        public string DietaryType { get; set; } = "veg";

        [BsonElement("outletId")]
        [BsonRepresentation(BsonType.ObjectId)]
        public string? OutletId { get; set; }

        [BsonElement("ingredients")]
        public List<IngredientUsage> Ingredients { get; set; } = new List<IngredientUsage>();

        [BsonElement("overheadCosts")]
        public OverheadCosts OverheadCosts { get; set; } = new OverheadCosts();

        [BsonElement("totalIngredientCost")]
        public decimal TotalIngredientCost { get; set; }

        [BsonElement("totalOverheadCost")]
        public decimal TotalOverheadCost { get; set; }

        [BsonElement("totalMakingCost")]
        public decimal TotalMakingCost { get; set; }

        [BsonElement("profitMargin")]
        public decimal ProfitMargin { get; set; } = 30;

        [BsonElement("suggestedSellingPrice")]
        public decimal SuggestedSellingPrice { get; set; }

        [BsonElement("actualSellingPrice")]
        public decimal? ActualSellingPrice { get; set; }

        [BsonElement("notes")]
        public string? Notes { get; set; }

        [BsonElement("instructions")]
        [BsonIgnoreIfNull]
        public string? Instructions { get; set; }

        [BsonElement("nutrition")]
        [BsonIgnoreIfNull]
        public RecipeNutrition? Nutrition { get; set; }

        [BsonElement("pricingAssumptions")]
        [BsonIgnoreIfNull]
        public RecipePricingAssumptions? PricingAssumptions { get; set; }

        [BsonElement("oilUsage")]
        public OilUsage? OilUsage { get; set; }

        [BsonElement("priceForecast")]
        public PriceForecastData? PriceForecast { get; set; }

        [BsonElement("preparationTimeMinutes")]
        public decimal? PreparationTimeMinutes { get; set; }

        [BsonElement("kptAnalysis")]
        public KptAnalysis? KptAnalysis { get; set; }

        [BsonElement("createdAt")]
        public DateTime CreatedAt { get; set; } = MongoService.GetIstNow();

        [BsonElement("updatedAt")]
        public DateTime UpdatedAt { get; set; } = MongoService.GetIstNow();
    }

    public class RecipeRowUpload
    {
        public string MenuItemName { get; set; } = string.Empty;
        public string DietaryType { get; set; } = "veg";
        public string IngredientName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public string Unit { get; set; } = "kg";
        public decimal? UnitPrice { get; set; }
        public decimal? ProfitMargin { get; set; }
        public decimal? PackagingCost { get; set; }
        public decimal? ShopPrice { get; set; }
        public decimal? OnlinePrice { get; set; }
        public string? Notes { get; set; }
    }

    public sealed class RecipeStudioDirectCosts
    {
        public decimal PackagingCost { get; set; }
        public decimal FuelCost { get; set; }
        public decimal OtherCost { get; set; }
    }

    public class BulkUploadRecipeResult
    {
        public int RecipesCreated { get; set; }
        public int RecipesUpdated { get; set; }
        public int TotalRows { get; set; }
        public int TotalRecipes { get; set; }
        public int FailedRows { get; set; }
        public List<string> Errors { get; set; } = new();
        public string Message { get; set; } = string.Empty;
    }
}

