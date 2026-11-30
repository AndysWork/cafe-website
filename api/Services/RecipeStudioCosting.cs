using Cafe.Api.Models;

namespace Cafe.Api.Services;

public static class RecipeStudioCosting
{
    public static AiRecipeEstimate EstimateModel(AiRecipeContent recipe, AiRecipeRequest request,
        IReadOnlyList<Inventory> inventory, RecipeSettings settings)
    {
        var estimate = new AiRecipeEstimate();
        foreach (var item in recipe.Ingredients)
        {
            if (item.EstimatedUnitPrice is null or < 0 or > 100000)
                throw new RecipeStudioException(502, $"AI did not provide a valid estimated price for {item.Name}.");
            estimate.Lines.Add(new AiRecipeLine
            {
                Name = item.Name, Quantity = item.Quantity, Unit = item.Unit, PriceUnit = item.Unit,
                UnitPrice = item.EstimatedUnitPrice, Cost = Round(item.Quantity * item.EstimatedUnitPrice.Value),
                PriceSource = "model",
                InStock = HasStock(item.Name, item.Quantity * request.Servings, item.Unit, inventory)
            });
        }
        estimate.IngredientCost = estimate.Lines.Sum(line => line.Cost!.Value);
        estimate.WastageCost = Round(estimate.IngredientCost.Value * request.WastagePercentage / 100);
        estimate.DirectCost = estimate.IngredientCost + estimate.WastageCost + request.PackagingCost +
            request.FuelCost + request.OtherDirectCost;
        ApplyPricing(estimate, request, settings);
        return estimate;
    }

    public static bool HasStock(string name, decimal quantity, string unit, IReadOnlyList<Inventory> inventory) =>
        inventory.Any(stock => stock.IsActive && stock.IngredientName.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            (!stock.ExpiryDate.HasValue || stock.ExpiryDate.Value.Date >= MongoService.GetIstNow().Date) &&
            (stock.Unit == unit || (new[] { "gm", "kg" }.Contains(stock.Unit) && new[] { "gm", "kg" }.Contains(unit)) ||
                (new[] { "ml", "ltr" }.Contains(stock.Unit) && new[] { "ml", "ltr" }.Contains(unit))) &&
            stock.CurrentStock >= ConvertQuantity(quantity, unit, stock.Unit));

    public static decimal ConvertQuantity(decimal quantity, string from, string to)
    {
        static (string Dimension, decimal Factor) Unit(string unit) => unit.Trim().ToLowerInvariant() switch
        {
            "kg" => ("weight", 1000), "gm" or "g" => ("weight", 1),
            "ltr" or "l" => ("volume", 1000), "ml" => ("volume", 1),
            "pc" or "pcs" => ("count", 1), "dozen" => ("count", 12),
            _ => throw new RecipeStudioException(422, $"Unsupported unit: {unit}.")
        };
        var source = Unit(from);
        var target = Unit(to);
        if (source.Dimension != target.Dimension)
            throw new RecipeStudioException(422, $"Cannot convert {from} to {to} without an explicit weight or density.");
        return quantity * source.Factor / target.Factor;
    }

    public static AiRecipeEstimate Estimate(AiRecipeContent recipe, AiRecipeRequest request,
        IReadOnlyList<Ingredient> ingredients, IReadOnlyList<Inventory> inventory, RecipeSettings settings)
    {
        var result = new AiRecipeEstimate();
        foreach (var item in recipe.Ingredients)
        {
            var line = new AiRecipeLine { Name = item.Name, Quantity = item.Quantity, Unit = item.Unit };
            var matches = ingredients.Where(ingredient => ingredient.IsActive && !ingredient.IsDeleted &&
                ingredient.Name.Trim().Equals(item.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            var stocks = inventory.Where(stock => stock.IsActive &&
                (matches.Length == 1 && stock.IngredientId == matches[0].Id ||
                 stock.IngredientName.Trim().Equals(item.Name.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();
            var ingredient = matches.Length == 1 ? matches[0] : null;
            var stock = stocks.Length == 1 ? stocks[0] : null;
            line.IngredientId = ingredient?.Id ?? stock?.IngredientId;
            if (matches.Length > 1 || stocks.Length > 1)
                line.Warning = "Multiple inventory/ingredient matches; choose the correct ingredient in Recipe Calculator.";
            else if (ingredient == null && stock == null)
                line.Warning = "No local price found. Link and price this ingredient in Recipe Calculator.";
            else
            {
                try
                {
                    line.UnitPrice = stock?.CostPerUnit ?? ingredient!.MarketPrice;
                    line.PriceUnit = stock?.Unit ?? ingredient!.Unit;
                    if (line.UnitPrice < 0)
                        throw new RecipeStudioException(422, "Local ingredient price is invalid.");
                    line.Cost = Round(ConvertQuantity(item.Quantity, item.Unit, line.PriceUnit) * line.UnitPrice.Value);
                    line.InStock = stock != null && stock.CurrentStock >=
                        ConvertQuantity(item.Quantity * request.Servings, item.Unit, stock.Unit) &&
                        (!stock.ExpiryDate.HasValue || stock.ExpiryDate.Value.Date >= MongoService.GetIstNow().Date);
                    if (string.IsNullOrWhiteSpace(line.IngredientId))
                        line.Warning = "Inventory is not linked to an ingredient. Link it in Recipe Calculator.";
                }
                catch (RecipeStudioException ex)
                {
                    line.Cost = null;
                    line.Warning = ex.Message;
                }
            }
            result.Lines.Add(line);
        }
        if (result.Lines.All(line => line.Cost.HasValue))
        {
            result.IngredientCost = result.Lines.Sum(line => line.Cost!.Value);
            result.WastageCost = Round(result.IngredientCost.Value * request.WastagePercentage / 100);
            result.DirectCost = result.IngredientCost + result.WastageCost + request.PackagingCost +
                request.FuelCost + request.OtherDirectCost;
        }
        ApplyPricing(result, request, settings);
        return result;
    }

    public static void ApplyPricing(AiRecipeEstimate result, AiRecipeRequest request, RecipeSettings settings)
    {
        foreach (var line in result.Lines)
            line.Warning = line.Warning switch
            {
                "No local price found. Add this ingredient and regenerate before approving." =>
                    "No local price found. Link and price this ingredient in Recipe Calculator.",
                "Multiple inventory/ingredient matches; resolve the duplicate names before approving." =>
                    "Multiple inventory/ingredient matches; choose the correct ingredient in Recipe Calculator.",
                "Inventory is not linked to an ingredient. Link it before approving." =>
                    "Inventory is not linked to an ingredient. Link it in Recipe Calculator.",
                _ => line.Warning
            };
        result.OpexContributionPercentage = settings.OpexThreshold;
        result.OpexPeriod = "";
        result.OpexError = null;
        result.UsesExpectedOpex = false;
        result.Warnings.Clear();
        if (result.Lines.Any(line => line.PriceSource == "model"))
            result.Warnings.Add("AI-estimated INR prices from model knowledge, not live quotes. Review or map ingredients in Recipe Calculator.");
        result.Channels =
        [
            Channel("Dine-in / Direct", result.DirectCost, request.CafeTargetMargin ?? settings.CafeTargetMargin, 0, settings.OpexThreshold),
            Channel("Zomato", result.DirectCost, settings.AggregatorTargetMargin, settings.AggregatorDeductionPercentage, settings.OpexThreshold),
            Channel("Swiggy", result.DirectCost, settings.AggregatorTargetMargin, settings.AggregatorDeductionPercentage, settings.OpexThreshold)
        ];
        result.OpexPerItem = result.Channels[0].OpexContribution;
        result.TotalCost = result.DirectCost + result.OpexPerItem;
        foreach (var channel in result.Channels.Where(channel => channel.SellingPrice.HasValue))
        {
            var basis = channel.NetPayout!.Value;
            if (settings.FoodCostThreshold.HasValue && result.IngredientCost / basis * 100 > settings.FoodCostThreshold)
                result.Warnings.Add($"{channel.Channel}: food cost exceeds the configured threshold.");
        }
        if (result.Channels.Any(channel => channel.SellingPrice == null) && result.DirectCost.HasValue)
            result.Warnings.Add("Configure target margins, Opex contribution and aggregator deduction in Recipe Settings. Each target margin plus Opex contribution must be less than 100%.");
    }

    private static AiRecipeChannel Channel(string name, decimal? cost, decimal? margin, decimal? deduction, decimal? opex)
    {
        if (cost is null or <= 0 || margin is null or < 0 or >= 100 || deduction is null or < 0 or >= 100 ||
            opex is null or < 0 or >= 100 || margin + opex >= 100)
            return new(name, null, null, null, null, deduction);
        var price = Math.Ceiling(cost.Value / (1 - (margin.Value + opex.Value) / 100) / (1 - deduction.Value / 100) * 100) / 100;
        var payout = Round(price * (1 - deduction.Value / 100));
        var contribution = Round(payout * opex.Value / 100);
        var profit = Round(payout - cost.Value - contribution);
        return new(name, price, payout, profit, Round(profit / payout * 100), deduction, contribution);
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
