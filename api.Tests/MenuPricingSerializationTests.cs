using System.Text.Json;
using System.Text.Json.Serialization;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Xunit;

namespace Cafe.Api.Tests;

public class MenuPricingSerializationTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [Fact]
    public void PricingReviewIncludesNullsButPublicMenuHidesInternalPrices()
    {
        using var state = JsonDocument.Parse(JsonSerializer.Serialize(new MenuPricingState(), Options));
        Assert.Equal(JsonValueKind.Null, state.RootElement.GetProperty("draft").ValueKind);
        Assert.Equal(JsonValueKind.Null, state.RootElement.GetProperty("current").GetProperty("cafePrice").ValueKind);
        Assert.Equal(JsonValueKind.Null, state.RootElement.GetProperty("current").GetProperty("aggregatorPrice").ValueKind);

        var item = new CafeMenuItem { CafePrice = 80, AggregatorPrice = 100, PricingDraft = new MenuPricingDraft() };
        using var publicMenu = JsonDocument.Parse(JsonSerializer.Serialize(item, Options));
        Assert.Equal(80, publicMenu.RootElement.GetProperty("cafePrice").GetDecimal());
        Assert.False(publicMenu.RootElement.TryGetProperty("aggregatorPrice", out _));
        Assert.False(publicMenu.RootElement.TryGetProperty("pricingDraft", out _));
    }

    [Fact]
    public void RecipePricingAssumptionsRoundTripThroughJsonAndBson()
    {
        var recipe = new MenuItemRecipe
        {
            MenuItemName = "Tea",
            PricingAssumptions = new RecipePricingAssumptions
            {
                TargetMarginPercentage = 20,
                Zomato = new PlatformPricingAssumptions { DeductionPercentage = 25, FixedDeduction = 10 },
                Swiggy = new PlatformPricingAssumptions { DeductionPercentage = 30 },
                Aggregator = new PlatformPricingAssumptions { DeductionPercentage = 28, FixedDeduction = 5 }
            }
        };
        var bsonRecipe = BsonSerializer.Deserialize<MenuItemRecipe>(recipe.ToBson());
        var jsonRecipe = JsonSerializer.Deserialize<MenuItemRecipe>(JsonSerializer.Serialize(bsonRecipe, Options), Options);
        Assert.Equal(20, jsonRecipe!.PricingAssumptions!.TargetMarginPercentage);
        Assert.Equal(25, jsonRecipe.PricingAssumptions.Zomato!.DeductionPercentage);
        Assert.Equal(10, jsonRecipe.PricingAssumptions.Zomato.FixedDeduction);
        Assert.Equal(30, jsonRecipe.PricingAssumptions.Swiggy!.DeductionPercentage);
        Assert.Null(jsonRecipe.PricingAssumptions.Swiggy.FixedDeduction);
        Assert.Equal(28, jsonRecipe.PricingAssumptions.Aggregator!.DeductionPercentage);
        Assert.Equal(5, jsonRecipe.PricingAssumptions.Aggregator.FixedDeduction);
    }

    [Fact]
    public void GlobalRecipeSettingsRoundTripWithoutOutletScope()
    {
        var settings = new RecipeSettings
        {
            CafeTargetMargin = 20, AggregatorTargetMargin = 30, AggregatorDeductionPercentage = 25,
            FoodCostThreshold = 40, OpexThreshold = 15
        };
        var result = BsonSerializer.Deserialize<RecipeSettings>(settings.ToBson());
        Assert.Equal("global", result.Id);
        Assert.Equal(20, result.CafeTargetMargin);
        Assert.Equal(30, result.AggregatorTargetMargin);
        Assert.Equal(25, result.AggregatorDeductionPercentage);
        Assert.Equal(40, result.FoodCostThreshold);
        Assert.Equal(15, result.OpexThreshold);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, Options));
        Assert.Equal(25, json.RootElement.GetProperty("aggregatorDeductionPercentage").GetDecimal());
        var oldSettings = BsonSerializer.Deserialize<RecipeSettings>(new BsonDocument { { "_id", "global" } });
        Assert.Null(oldSettings.AggregatorDeductionPercentage);
    }
}
