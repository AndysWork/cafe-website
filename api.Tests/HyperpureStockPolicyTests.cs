using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using System.Text.Json;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class HyperpureStockPolicyTests
{
    private const string Outlet = "507f1f77bcf86cd799439011";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stock_UsesDocumentDatesForExistingLotsAndRetainsUnlinkedStockDates(bool linkedDocuments)
    {
        var item = Stock(2, 10);
        item.Batches = [
            new() { Id = "partial", BatchNumber = "ORDER-1/1", ReferenceNumber = "ORDER-1",
                InitialQuantity = 5, RemainingQuantity = 2, CostPerUnit = 10, PurchasePrice = 50,
                ReceivedDate = new DateTime(2026, 12, 2, 23, 45, 0, DateTimeKind.Utc) },
            new() { Id = "depleted", BatchNumber = "ORDER-2/2", ReferenceNumber = "ORDER-2",
                InitialQuantity = 3, RemainingQuantity = 0, CostPerUnit = 20, PurchasePrice = 60,
                ReceivedDate = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Unspecified),
                ExpiryDate = new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc) }
        ];
        var source = new Mock<IMongoCollection<Inventory>>();
        source.Setup(collection => collection.FindAsync(It.IsAny<FilterDefinition<Inventory>>(),
                It.IsAny<FindOptions<Inventory, Inventory>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(new[] { item }));
        var main = new Mock<IMongoCollection<Inventory>>();
        main.Setup(collection => collection.FindAsync(It.IsAny<FilterDefinition<Inventory>>(),
                It.IsAny<FindOptions<Inventory, HyperpureInventoryOption>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(new[] { new HyperpureInventoryOption("target", "Flour", "kg") }));
        var database = new Mock<IMongoDatabase>();
        var imports = new Mock<IMongoCollection<HyperpurePurchaseImport>>();
        imports.Setup(collection => collection.FindAsync(It.IsAny<FilterDefinition<HyperpurePurchaseImport>>(),
                It.IsAny<FindOptions<HyperpurePurchaseImport, BsonDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(linkedDocuments ? new[] {
                new BsonDocument("Document", new BsonDocument { ["OrderNumber"] = "ORDER-1", ["InvoiceDate"] = "2026-11-28" }),
                new BsonDocument("Document", new BsonDocument { ["OrderNumber"] = "ORDER-2", ["InvoiceDate"] = "2026-12-01" })
            } : Array.Empty<BsonDocument>()));
        database.Setup(value => value.GetCollection<Inventory>("HyperpureInventory", null)).Returns(source.Object);
        database.Setup(value => value.GetCollection<Inventory>("Inventory", null)).Returns(main.Object);
        database.Setup(value => value.GetCollection<HyperpurePurchaseImport>("HyperpurePurchaseImports", null)).Returns(imports.Object);
        var service = new HyperpurePurchaseService(database.Object, Mock.Of<IMongoClient>());

        var response = await service.StockAsync(Outlet, CancellationToken.None);
        var stock = Assert.Single(response.Items);
        Assert.Equal(2, stock.CurrentStock);
        Assert.Equal(20, stock.TotalValue);
        Assert.Equal(2, stock.Batches.Count);
        Assert.Equal(linkedDocuments ? "2026-11-28" : "2026-12-02", stock.Batches[0].ReceivedDate);
        Assert.Equal(5, stock.Batches[0].InitialQuantity);
        Assert.Equal("ORDER-1", stock.Batches[0].ReferenceNumber);
        Assert.Equal(linkedDocuments ? "2026-12-01" : "2026-12-05", stock.Batches[1].ReceivedDate);
        Assert.Equal(0, stock.Batches[1].RemainingQuantity);
        Assert.Equal(20, stock.Batches[1].CostPerUnit);
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 0, 0, 0, TimeSpan.Zero), stock.Batches[1].ExpiryDate);
        Assert.Single(response.MainInventoryOptions);
        Assert.Equal(2, item.CurrentStock);
        Assert.Equal(2, item.Batches[0].RemainingQuantity);
        Assert.Equal(new DateTime(2026, 12, 2, 23, 45, 0, DateTimeKind.Utc), item.Batches[0].ReceivedDate);
    }

    private static IAsyncCursor<T> Cursor<T>(IEnumerable<T> items)
    {
        var cursor = new Mock<IAsyncCursor<T>>();
        cursor.SetupGet(value => value.Current).Returns(items);
        cursor.SetupSequence(value => value.MoveNextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true).ReturnsAsync(false);
        return cursor.Object;
    }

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
        Assert.Equal(now.AddDays(-1), target.Batches[1].ReceivedDate);
        Assert.Equal(now, target.LastRestockDate);
    }

    [Fact]
    public void Transfer_UsesEachPurchaseDocumentDateForFifoAndSelectedLot()
    {
        var now = new DateTime(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc);
        var source = Stock(2, 10);
        source.Batches = [
            new() { Id = "later", ReferenceNumber = "LATER", InitialQuantity = 1, RemainingQuantity = 1, CostPerUnit = 10, ReceivedDate = now.AddDays(-3) },
            new() { Id = "earlier", ReferenceNumber = "EARLIER", InitialQuantity = 1, RemainingQuantity = 1, CostPerUnit = 10, ReceivedDate = now.AddDays(-1) }
        ];
        var dates = new Dictionary<string, DateTime> {
            ["EARLIER"] = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            ["LATER"] = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc)
        };
        var target = Stock(0, 0);
        var first = HyperpureTransferPolicy.Apply(source, target, 1, "transfer-1", now, documentDates: dates);
        Assert.Equal("earlier", Assert.Single(first).SourceBatchId);
        Assert.Equal(dates["EARLIER"], target.Batches[0].ReceivedDate);
        var second = HyperpureTransferPolicy.Apply(source, target, 1, "transfer-2", now, "later", dates);
        Assert.Equal("later", Assert.Single(second).SourceBatchId);
        Assert.Equal(dates["LATER"], target.Batches[1].ReceivedDate);
        Assert.Equal(now, target.LastRestockDate);
        var restored = BsonSerializer.Deserialize<Inventory>(target.ToBson());
        Assert.Equal(dates["EARLIER"], restored.Batches[0].ReceivedDate);
        Assert.Equal(dates["LATER"], restored.Batches[1].ReceivedDate);
    }

    [Fact]
    public async Task HistoricalTransfers_ResolveEachMatchedLotWithoutAlteringOtherBatches()
    {
        var now = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        var first = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var second = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        var item = Stock(4, 10);
        item.Id = "target";
        item.Batches = [
            new() { Id = "a", BatchNumber = "ORDER-1/35", ReferenceNumber = "transfer-1", SupplierName = "Hyperpure", ReceivedDate = now },
            new() { Id = "b", BatchNumber = "ORDER-2/17", ReferenceNumber = "transfer-2", SupplierName = "Hyperpure", ReceivedDate = now },
            new() { Id = "unmatched", BatchNumber = "ORDER-1/1", ReferenceNumber = "transfer-1", SupplierName = "Hyperpure", ReceivedDate = now },
            new() { Id = "manual", BatchNumber = "ORDER-1/1", ReferenceNumber = "transfer-1", SupplierName = "Other", ReceivedDate = now },
            new() { Id = "other-outlet", BatchNumber = "ORDER-1/1", ReferenceNumber = "transfer-3", SupplierName = "Hyperpure", ReceivedDate = now }
        ];
        HyperpureTransfer Transfer(string id, string batch, string outlet = Outlet) => new() { Id = id,
            Receipt = new(id, "key", outlet, "source", "target", 1, "kg", 10, "actor",
                new DateTimeOffset(now), [new("source-batch", batch, 1, 10, 10)]) };
        var transfers = new Mock<IMongoCollection<HyperpureTransfer>>();
        transfers.Setup(collection => collection.FindAsync(It.IsAny<FilterDefinition<HyperpureTransfer>>(),
                It.IsAny<FindOptions<HyperpureTransfer, HyperpureTransfer>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(new[] { Transfer("transfer-1", "a"), Transfer("transfer-2", "b"),
                Transfer("transfer-3", "other-outlet", "other") }));
        var imports = new Mock<IMongoCollection<HyperpurePurchaseImport>>();
        imports.Setup(collection => collection.FindAsync(It.IsAny<FilterDefinition<HyperpurePurchaseImport>>(),
                It.IsAny<FindOptions<HyperpurePurchaseImport, BsonDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(new[] {
                new BsonDocument("Document", new BsonDocument { ["OrderNumber"] = "ORDER-1", ["InvoiceDate"] = "2026-12-01" }),
                new BsonDocument("Document", new BsonDocument { ["OrderNumber"] = "ORDER-2", ["InvoiceDate"] = "2026-12-06" })
            }));
        var database = new Mock<IMongoDatabase>();
        database.Setup(value => value.GetCollection<HyperpureTransfer>("HyperpureTransfers", null)).Returns(transfers.Object);
        database.Setup(value => value.GetCollection<HyperpurePurchaseImport>("HyperpurePurchaseImports", null)).Returns(imports.Object);
        var service = new HyperpurePurchaseService(database.Object, Mock.Of<IMongoClient>());
        await service.ResolveTransferredBatchDatesAsync([item], CancellationToken.None);
        Assert.Equal(first, item.Batches[0].ReceivedDate);
        Assert.Equal(second, item.Batches[1].ReceivedDate);
        Assert.Equal(now, item.Batches[2].ReceivedDate);
        Assert.Equal(now, item.Batches[3].ReceivedDate);
        Assert.Equal(now, item.Batches[4].ReceivedDate);
        Assert.Equal(4, item.CurrentStock);
        Assert.Equal(40, item.TotalValue);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(3)]
    public void Transfer_SelectedNewerLotPreservesOtherLotsAndCosts(decimal quantity)
    {
        var now = DateTime.UtcNow;
        var source = Stock(5, 10);
        source.Batches = [
            new() { Id = "old", BatchNumber = "OLD/1", InitialQuantity = 2, RemainingQuantity = 2,
                CostPerUnit = 10, PurchasePrice = 20, ReceivedDate = now.AddDays(-2) },
            new() { Id = "new", BatchNumber = "NEW/1", InitialQuantity = 3, RemainingQuantity = 3,
                CostPerUnit = 10m / 3m, PurchasePrice = 10, ReceivedDate = now.AddDays(-1), ExpiryDate = now.AddDays(10) }
        ];
        source.TotalValue = 30;
        var target = Stock(0, 0);
        var line = Assert.Single(HyperpureTransferPolicy.Apply(source, target, quantity, "transfer", now, "new"));
        Assert.Equal("new", line.SourceBatchId);
        Assert.Equal(2, source.Batches[0].RemainingQuantity);
        Assert.Equal(3 - quantity, source.Batches[1].RemainingQuantity);
        Assert.Equal(5 - quantity, source.CurrentStock);
        Assert.Equal(quantity, target.CurrentStock);
        Assert.Equal(30, source.TotalValue + target.TotalValue);
        var destination = Assert.Single(target.Batches);
        Assert.Equal("NEW/1", destination.BatchNumber);
        Assert.Equal(now.AddDays(10), destination.ExpiryDate);
        Assert.Equal(line.TotalCost, destination.PurchasePrice);
    }

    [Theory]
    [InlineData("missing", 1)]
    [InlineData("depleted", 1)]
    [InlineData("selected", 3)]
    [InlineData("duplicate", 1)]
    public void Transfer_InvalidLotDoesNotFallBackOrMutateEitherInventory(string lotId, decimal quantity)
    {
        var source = Stock(6, 10);
        source.Batches = [
            new() { Id = "selected", InitialQuantity = 2, RemainingQuantity = 2, CostPerUnit = 10 },
            new() { Id = "other", InitialQuantity = 2, RemainingQuantity = 2, CostPerUnit = 10 },
            new() { Id = "depleted", InitialQuantity = 1, RemainingQuantity = 0, CostPerUnit = 10 },
            new() { Id = "duplicate", InitialQuantity = 1, RemainingQuantity = 1, CostPerUnit = 10 },
            new() { Id = "duplicate", InitialQuantity = 1, RemainingQuantity = 1, CostPerUnit = 10 }
        ];
        var target = Stock(1, 8);
        Assert.Throws<HyperpureConflictException>(() =>
            HyperpureTransferPolicy.Apply(source, target, quantity, "ref", DateTime.UtcNow, lotId));
        Assert.Equal(6, source.CurrentStock);
        Assert.Equal(2, source.Batches[0].RemainingQuantity);
        Assert.Equal(2, source.Batches[1].RemainingQuantity);
        Assert.Equal(1, target.CurrentStock);
        Assert.Empty(target.Batches);
    }

    [Fact]
    public void Transfer_LegacyRequestSerializationStaysCompatibleAndSelectedLotChangesIdentity()
    {
        var request = new CreateHyperpureTransferRequest("key", "source", "target", 1);
        var legacy = JsonSerializer.Serialize(new { request.IdempotencyKey, request.SourceInventoryId,
            request.TargetInventoryId, request.Quantity, request.Notes });
        Assert.Equal(legacy, JsonSerializer.Serialize(request));
        Assert.Equal(legacy, JsonSerializer.Serialize(request with { SourceBatchId = null }));
        Assert.NotEqual(JsonSerializer.Serialize(request with { SourceBatchId = "one" }),
            JsonSerializer.Serialize(request with { SourceBatchId = "two" }));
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
