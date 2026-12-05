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
    public void Analysis_SuggestsNewNamingVariantButSeparatesPackVarietyUnitAndOutlet()
    {
        var items = new[] { Item("1", "Onion Big, 5 Kg"), Item("2", "Onion New Big, 5 Kg"),
            Item("3", "Onion Red Big, 5 Kg"), Item("4", "Onion Big, 10 Kg"),
            Item("5", "Onion New Big, 5 Kg"), Item("6", "Onion New Big, 5 Kg") };
        items[4].Unit = "pc";
        items[5].OutletId = "another";
        var suggestion = Assert.Single(HyperpureMergePolicy.Analyze(items).Suggestions);
        Assert.Equal(new[] { "1", "2" }, suggestion.Items.Select(i => i.Id).Order());
        Assert.All(items, i => Assert.True(i.IsActive));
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
}
