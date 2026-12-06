using Cafe.Api.Models;
using Cafe.Api.Services;
using Xunit;

namespace Cafe.Api.Tests;

public class HyperpureMergeTests
{
    private static Inventory Item(string id, string name, decimal quantity = 5, decimal cost = 10) => new()
    {
        Id = id, OutletId = "outlet", IngredientName = name, Unit = "kg",
        CurrentStock = quantity, TotalValue = quantity * cost, CostPerUnit = cost,
        Batches = [new() { Id = $"batch-{id}", InitialQuantity = quantity, RemainingQuantity = quantity,
            CostPerUnit = cost, PurchasePrice = quantity * cost, BatchNumber = $"order-{id}/1" }]
    };

    [Fact]
    public void Analysis_SuggestsWeightBasedNamingVariantsButSeparatesVarietyUnitAndOutlet()
    {
        var items = new[] { Item("1", "Onion Big, 5 Kg"), Item("2", "Onion New Big, 5 Kg"),
            Item("3", "Onion Red Big, 5 Kg"), Item("4", "Onion Big, 10 Kg"),
            Item("5", "Onion New Big, 5 Kg"), Item("6", "Onion New Big, 5 Kg") };
        items[4].Unit = "pc";
        items[5].OutletId = "another";
        var suggestion = Assert.Single(HyperpureMergePolicy.Analyze(items).Suggestions);
        Assert.Equal(new[] { "1", "2", "4" }, suggestion.Items.Select(i => i.Id).Order());
        Assert.All(items, i => Assert.True(i.IsActive));
    }

    [Fact]
    public void Analysis_MatchesCornFlourAcrossBrandsAndFixedWeightPacks()
    {
        var items = new[] { Item("1", "Mayurank - Corn Flour, 1 Kg"),
            Item("2", "Yoka - Corn Flour, 500 gm"),
            Item("3", "Yoka - Corn Meal, 500 gm"),
            Item("4", "Yoka - Corn Flour Gluten Free, 500 gm") };
        var suggestion = Assert.Single(HyperpureMergePolicy.Analyze(items).Suggestions);
        Assert.Equal("Corn Flour", suggestion.CanonicalName);
        Assert.Equal(new[] { "1", "2" }, suggestion.Items.Select(i => i.Id).Order());
        Assert.All(items, i => Assert.True(i.IsActive));
    }

    [Fact]
    public void Analysis_GroupsCapsicumPackVariantsByColourWithoutMergingGreen()
    {
        var items = new[] {
            Item("red-big", "Red Capsicum (Big), 400 - 600 gm"),
            Item("yellow-big", "Yellow Capsicum (Big), 400 - 600 gm"),
            Item("green", "Green Capsicum (Mixed Size), 1.9 - 2.1 Kg"),
            Item("red-mixed", "Red Capsicum (Mixed Size/Shape), 900 gm - 1100 gm"),
            Item("yellow-mixed", "Yellow Capsicum (Mixed Size/Shape), 900 gm - 1100 gm")
        };
        var suggestions = HyperpureMergePolicy.Analyze(items).Suggestions;
        Assert.Equal(2, suggestions.Count);
        var red = Assert.Single(suggestions, s => s.CanonicalName == "Red Capsicum");
        var yellow = Assert.Single(suggestions, s => s.CanonicalName == "Yellow Capsicum");
        Assert.Equal(new[] { "red-big", "red-mixed" }, red.Items.Select(i => i.Id).Order());
        Assert.Equal(new[] { "yellow-big", "yellow-mixed" }, yellow.Items.Select(i => i.Id).Order());
        Assert.All(items, i => Assert.True(i.IsActive));
        Assert.All(items, i => Assert.Single(i.Batches));
    }

    [Theory]
    [InlineData("pc", "Red Capsicum (Mixed Size/Shape), 900 gm - 1100 gm")]
    [InlineData("kg", "Yellow Capsicum (Mixed Size/Shape), 900 gm - 1100 gm")]
    [InlineData("kg", "Red Capsicum (Chopped), 900 gm - 1100 gm")]
    [InlineData("kg", "Red Capsicum (Organic), 900 gm - 1100 gm")]
    [InlineData("kg", "Red Capsicum (Big), 2 x 500 gm")]
    public void Analysis_KeepsCapsicumColoursVarietiesPieceUnitsAndMultipacksSeparate(string unit, string otherName)
    {
        var items = new[] { Item("1", "Red Capsicum (Big), 400 - 600 gm"), Item("2", otherName) };
        foreach (var item in items) item.Unit = unit;
        Assert.Empty(HyperpureMergePolicy.Analyze(items).Suggestions);
    }

    [Theory]
    [InlineData("pc", "Brand A - Corn Flour, 1 Kg", "Brand B - Corn Flour, 500 gm")]
    [InlineData("kg", "Brand A - Corn Flour, 1 - 2 Kg", "Brand B - Corn Flour, 1 Kg")]
    [InlineData("kg", "Brand A - Corn Flour, 2 x 500 gm", "Brand B - Corn Flour, 500 gm")]
    public void Analysis_DoesNotDiscardPieceQuantityOrAmbiguousPacks(string unit, string first, string second)
    {
        var items = new[] { Item("1", first), Item("2", second) };
        foreach (var item in items) item.Unit = unit;
        Assert.Empty(HyperpureMergePolicy.Analyze(items).Suggestions);
    }

    [Fact]
    public void Merge_PreservesBatchIdsCostsAndHistoricalSourceAlias()
    {
        var target = Item("1", "Onion Big, 5 Kg");
        var source = Item("2", "Onion New Big, 5 Kg", 3, 20);
        var batch = source.Batches[0];
        HyperpureMergePolicy.Apply(target, [source], "Onion");
        Assert.Equal(8m, target.CurrentStock);
        Assert.Equal(110m, target.TotalValue);
        Assert.Equal(110m / 8m, target.CostPerUnit);
        Assert.Same(batch, target.Batches.Single(b => b.Id == batch.Id));
        Assert.Equal(60m, batch.PurchasePrice);
        Assert.False(source.IsActive);
        Assert.Empty(source.Batches);
        Assert.Equal(0m, source.CurrentStock);
        Assert.Same(target, HyperpureMergePolicy.Resolve(source.Id!, "outlet", [source, target]));
    }

    [Fact]
    public void Merge_RejectsInconsistentStockBeforeChangingEitherItem()
    {
        var target = Item("1", "Onion");
        var source = Item("2", "Onion New");
        source.CurrentStock = 6;
        Assert.Throws<HyperpureConflictException>(() => HyperpureMergePolicy.Apply(target, [source], "Onion"));
        Assert.Equal(5m, target.CurrentStock);
        Assert.True(source.IsActive);
        source.CurrentStock = 5;
        source.Unit = "pc";
        Assert.Throws<HyperpureConflictException>(() => HyperpureMergePolicy.Apply(target, [source], "Onion"));
    }

    [Fact]
    public void AliasResolution_FollowsChainsAndRejectsCycles()
    {
        var a = Item("1", "Onion");
        var b = Item("2", "Onion New");
        var c = Item("3", "Onion Big");
        a.MergedIntoId = b.Id;
        b.MergedIntoId = c.Id;
        Assert.Same(c, HyperpureMergePolicy.Resolve(a.Id!, "outlet", [a, b, c]));
        c.MergedIntoId = a.Id;
        Assert.Throws<HyperpureConflictException>(() => HyperpureMergePolicy.Resolve(a.Id!, "outlet", [a, b, c]));
    }

    [Fact]
    public void Approval_RoutesOriginalExactSupplierIdentityToApprovedMergeTarget()
    {
        var document = HyperpurePdfParser.ParseText(HyperpurePurchaseTests.Text, 2);
        var outlet = "507f1f77bcf86cd799439011";
        var before = HyperpureApprovalPolicy.Build(document, outlet, [], []);
        var source = new Inventory { Id = before.Lines[0].InventoryId, OutletId = outlet,
            IngredientName = document.Lines[0].Description, Unit = "kg", IsActive = false,
            MergedIntoId = "507f1f77bcf86cd799439012" };
        var target = new Inventory { Id = source.MergedIntoId, OutletId = outlet,
            IngredientName = "Canonical corn flour", Unit = "kg" };
        var approval = HyperpureApprovalPolicy.Build(document, outlet, [source, target], []);
        Assert.Equal(target.Id, approval.Lines[0].InventoryId);
        Assert.Equal(0.5m, approval.Lines[0].InventoryUnitsPerInvoiceUnit);
        Assert.False(approval.Lines[0].RequiresReview);
    }

    [Fact]
    public void Approval_MergedBrandsKeepTheirOwnPackConversionFactors()
    {
        var outlet = "507f1f77bcf86cd799439011";
        var first = HyperpurePdfParser.ParseText(HyperpurePurchaseTests.Text.Replace(
            "Corn Flour, 500 gm", "Mayurank - Corn Flour, 1 Kg"), 2);
        var second = HyperpurePdfParser.ParseText(HyperpurePurchaseTests.Text.Replace(
            "Corn Flour, 500 gm", "Yoka - Corn Flour, 500 gm"), 2);
        var targetId = HyperpureApprovalPolicy.Build(first, outlet, [], []).Lines[0].InventoryId;
        var sourceId = HyperpureApprovalPolicy.Build(second, outlet, [], []).Lines[0].InventoryId;
        var target = new Inventory { Id = targetId, OutletId = outlet, Unit = "kg", IngredientName = "Corn Flour" };
        var source = new Inventory { Id = sourceId, OutletId = outlet, Unit = "kg",
            IngredientName = "Yoka - Corn Flour, 500 gm", IsActive = false, MergedIntoId = targetId };
        var large = HyperpureApprovalPolicy.Build(first, outlet, [target, source], []).Lines[0];
        var small = HyperpureApprovalPolicy.Build(second, outlet, [target, source], []).Lines[0];
        Assert.Equal(targetId, large.InventoryId);
        Assert.Equal(targetId, small.InventoryId);
        Assert.Equal(1m, large.InventoryUnitsPerInvoiceUnit);
        Assert.Equal(0.5m, small.InventoryUnitsPerInvoiceUnit);
        Assert.Equal(4m, large.InventoryQuantity);
        Assert.Equal(2m, small.InventoryQuantity);
    }
}
