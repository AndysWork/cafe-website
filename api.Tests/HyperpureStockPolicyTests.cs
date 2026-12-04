using Cafe.Api.Models;
using Cafe.Api.Services;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class HyperpureStockPolicyTests
{
    private const string Outlet = "507f1f77bcf86cd799439011";

    [Fact]
    public void Approval_UsesExactPackSizesAndAlreadyReceivedQuantities()
    {
        var doc = Document();
        var approval = HyperpureApprovalPolicy.Build(doc, Outlet, [], []);
        Assert.True(approval.CanApprove);
        Assert.Equal("kg", approval.Lines[0].InventoryUnit);
        Assert.Equal(0.5m, approval.Lines[0].InventoryUnitsPerInvoiceUnit);
        Assert.Equal(2m, approval.Lines[0].InventoryQuantity);
        Assert.Equal(100.8m, approval.Lines[0].CostPerInventoryUnit);
        Assert.Equal("pc", approval.Lines[1].InventoryUnit);
        Assert.Equal(400m, approval.Lines[1].InventoryQuantity);
        Assert.DoesNotContain(doc.Warnings, w => w.Code == "QUANTITY_AND_CONVERSION_REVIEW");
    }

    [Theory]
    [InlineData("Tomato approx 1 kg")]
    [InlineData("Tomato 1-2 kg")]
    [InlineData("Oil 2 x 500 ml")]
    [InlineData("Oil 500 ml / 1 litre")]
    [InlineData("Corn Flour pouch")]
    [InlineData("Corn Flour 0 gm")]
    [InlineData("Fork (Pack of 10) (Pack of 2)")]
    [InlineData("Fork (Pack of 10.5)")]
    public void Approval_HoldsEntireDocumentForUncertainConversion(string description)
    {
        var doc = Document();
        doc.Lines[0] = doc.Lines[0] with { Description = description };
        var approval = HyperpureApprovalPolicy.Build(doc, Outlet, [], []);
        Assert.False(approval.CanApprove);
        Assert.True(approval.Lines[0].RequiresReview);
        Assert.False(approval.Lines[1].RequiresReview);
        Assert.NotEmpty(approval.ReviewReasons);
    }

    [Fact]
    public void Approval_NoFuzzyMappingAndNoReuseOfInactiveOrForeignMapping()
    {
        var doc = Document();
        var target = new Inventory { Id = "507f1f77bcf86cd799439022", OutletId = Outlet, Unit = "kg", IngredientName = "Corn flour" };
        var key = HyperpureApprovalPolicy.Key(Outlet, doc.SupplierGstin, doc.Lines[0]);
        var mapping = new HyperpureMapping { Id = key, OutletId = Outlet, InventoryId = target.Id, Unit = "kg", Factor = 0.6m };
        var automatic = HyperpureApprovalPolicy.Build(doc, Outlet, [target], []);
        Assert.NotEqual(target.Id, automatic.Lines[0].InventoryId);
        Assert.Equal(target.Id, HyperpureApprovalPolicy.Build(doc, Outlet, [target], [mapping]).Lines[0].InventoryId);
        target.IsActive = false;
        Assert.True(HyperpureApprovalPolicy.Build(doc, Outlet, [target], [mapping]).Lines[0].RequiresReview);
        target.IsActive = true;
        target.OutletId = "507f1f77bcf86cd799439099";
        Assert.True(HyperpureApprovalPolicy.Build(doc, Outlet, [target], [mapping]).Lines[0].RequiresReview);
    }

    [Fact]
    public void VariableWeightExplicitMappingIsNotRememberable()
    {
        var source = Document().Lines[0] with { Description = "Tomato approx 1 kg" };
        Assert.False(HyperpureApprovalPolicy.CanRemember(source));
        Assert.False(HyperpureApprovalPolicy.CanRemember(source with { Description = "Cabbage (1 Pc), 700 gm - 1.25 Kg" }));
        Assert.True(HyperpureApprovalPolicy.CanRemember(Document().Lines[0]));
    }

    [Fact]
    public void Approval_CombinesAnExplicitFixedWeightWithPackCount()
    {
        var doc = Document();
        doc.Lines[0] = doc.Lines[0] with { Description = "Soyabean Oil, 1 L Pouch (Pack of 12)" };
        var approval = HyperpureApprovalPolicy.Build(doc, Outlet, [], []);
        Assert.True(approval.CanApprove);
        Assert.Equal("litre", approval.Lines[0].InventoryUnit);
        Assert.Equal(12, approval.Lines[0].InventoryUnitsPerInvoiceUnit);
    }

    [Fact]
    public void Transfer_ConsumesFifoAndPreservesCostsBatchExpiryAndOpeningStock()
    {
        var source = Stock(0, 0);
        var now = DateTime.UtcNow;
        source.Batches =
        [
            new() { Id = "new", InitialQuantity = 3, RemainingQuantity = 3, CostPerUnit = 12.5m, PurchasePrice = 37.5m, ReceivedDate = now },
            new() { Id = "old", InitialQuantity = 2, RemainingQuantity = 2, CostPerUnit = 10.1m, PurchasePrice = 20.2m,
                ReceivedDate = now.AddDays(-1), ExpiryDate = now.AddDays(10) }
        ];
        source.CurrentStock = 5;
        source.TotalValue = 57.7m;
        var target = Stock(1, 8);
        var lines = HyperpureTransferPolicy.Apply(source, target, 2.5m, "transfer", now);
        Assert.Equal("old", lines[0].SourceBatchId);
        Assert.Equal(20.2m, lines[0].TotalCost);
        Assert.Equal(6.25m, lines[1].TotalCost);
        Assert.Equal(2.5m, source.CurrentStock);
        Assert.Equal(3.5m, target.CurrentStock);
        Assert.Equal(65.7m, source.TotalValue + target.TotalValue);
        Assert.Equal(3, target.Batches.Count);
        Assert.Equal(now.AddDays(10), target.Batches[1].ExpiryDate);
        Assert.Equal("transfer", target.Batches[1].ReferenceNumber);
    }

    [Fact]
    public void Transfer_RepeatedFractionalDepletionDoesNotLoseTaxInclusiveBatchValue()
    {
        var source = Stock(3, 10m / 3m);
        source.Batches = [new() { InitialQuantity = 3, RemainingQuantity = 3, CostPerUnit = 10m / 3m, PurchasePrice = 10 }];
        source.TotalValue = 10;
        var target = Stock(0, 0);
        var total = 0m;
        for (var n = 0; n < 6; n++)
        {
            total += HyperpureTransferPolicy.Apply(source, target, 0.5m, "transfer", DateTime.UtcNow).Sum(l => l.TotalCost);
            Assert.Equal(10, source.TotalValue + target.TotalValue);
        }
        Assert.Equal(0, source.CurrentStock);
        Assert.Equal(10, total);
        Assert.Equal(10, target.TotalValue);
    }

    [Theory]
    [InlineData("litre", Outlet, 1)]
    [InlineData("kg", "507f1f77bcf86cd799439099", 1)]
    [InlineData("kg", Outlet, 0)]
    public void Transfer_RejectsIncompatibleUnitsOutletsOrNonpositiveQuantity(string unit, string outlet, int quantity)
    {
        var source = Stock(1, 10);
        source.Batches = [new() { InitialQuantity = 1, RemainingQuantity = 1, CostPerUnit = 10, PurchasePrice = 10 }];
        var target = Stock(0, 0);
        target.Unit = unit;
        target.OutletId = outlet;
        Assert.Throws<ArgumentException>(() => HyperpureTransferPolicy.Apply(source, target, quantity, "ref", DateTime.UtcNow));
        Assert.Equal(1, source.CurrentStock);
        Assert.Equal(0, target.CurrentStock);
    }

    [Fact]
    public void Transfer_RejectsInconsistentSourceBatchesAndInsufficientStock()
    {
        var source = Stock(2, 10);
        var target = Stock(0, 0);
        Assert.Throws<HyperpureConflictException>(() => HyperpureTransferPolicy.Apply(source, target, 1, "ref", DateTime.UtcNow));
        source.Batches = [new() { InitialQuantity = 2, RemainingQuantity = 2, CostPerUnit = 10, PurchasePrice = 20 }];
        Assert.Throws<HyperpureConflictException>(() => HyperpureTransferPolicy.Apply(source, target, 3, "ref", DateTime.UtcNow));
    }

    [Theory]
    [InlineData("Order No:", "Reference:", "order number")]
    [InlineData("GSTIN :", "Registration :", "GSTIN")]
    [InlineData("01 Dec 2026", "date unavailable", "invoice date")]
    public void Parser_FieldSpecificDiagnosticsDoNotEchoDocumentData(string from, string to, string field)
    {
        var exception = Assert.Throws<ArgumentException>(() => HyperpurePdfParser.ParseText(HyperpurePurchaseTests.Text.Replace(from, to), 2));
        Assert.Contains(field, exception.Message);
        Assert.DoesNotContain("TEST-ORDER-001", exception.Message);
        Assert.DoesNotContain("19AAAAA0000A1Z5", exception.Message);
    }

    private static HyperpureDocument Document() =>
        HyperpurePdfParser.ParseText(HyperpurePurchaseTests.Text.Replace("9.71 9.71", "9.7 9.7"), 2);
    private static Inventory Stock(decimal quantity, decimal cost) => new()
        { OutletId = Outlet, Unit = "kg", CurrentStock = quantity, CostPerUnit = cost, TotalValue = quantity * cost };
}
