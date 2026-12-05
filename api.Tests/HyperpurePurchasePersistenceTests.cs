using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Bson;
using MongoDB.Driver;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class LocalHyperpureMongoFactAttribute : FactAttribute
{
    public LocalHyperpureMongoFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYPERPURE_TEST_MONGO")))
            Skip = "Set HYPERPURE_TEST_MONGO to an isolated loopback MongoDB replica set.";
    }
}

public sealed class LocalHyperpureStandaloneFactAttribute : FactAttribute
{
    public LocalHyperpureStandaloneFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYPERPURE_TEST_STANDALONE")))
            Skip = "Set HYPERPURE_TEST_STANDALONE to an isolated loopback standalone MongoDB.";
    }
}

public sealed class HyperpurePurchasePersistenceTests : IAsyncLifetime
{
    private MongoClient? _client;
    private IMongoDatabase _database = null!;
    private HyperpurePurchaseService _service = null!;
    private readonly string _databaseName = "hyperpure_test_" + Guid.NewGuid().ToString("N");
    private const string Outlet = "507f1f77bcf86cd799439011";
    private const string OtherOutlet = "507f1f77bcf86cd799439099";
    private const string MainId = "507f1f77bcf86cd799439012";

    public async Task InitializeAsync()
    {
        var uri = Environment.GetEnvironmentVariable("HYPERPURE_TEST_MONGO");
        if (string.IsNullOrWhiteSpace(uri)) return;
        var url = new MongoUrl(uri);
        if (url.Servers.Any(s => s.Host != "127.0.0.1" && s.Host != "localhost"))
            throw new InvalidOperationException("Integration tests may only use an isolated loopback MongoDB.");
        _client = new MongoClient(url);
        _database = _client.GetDatabase(_databaseName);
        _service = new HyperpurePurchaseService(_database, _client);
        await _database.GetCollection<Inventory>("Inventory").InsertOneAsync(new()
            { Id = MainId, OutletId = Outlet, IngredientName = "Corn flour", Unit = "kg", CurrentStock = 1, CostPerUnit = 80, TotalValue = 80 });
    }

    public Task DisposeAsync() => _client == null ? Task.CompletedTask : _client.DropDatabaseAsync(_databaseName);

    [LocalHyperpureMongoFact]
    public async Task Merge_IsIdempotentPreservesHistoryAndAllowsUntouchedPurchaseDeletion()
    {
        var preview = await Preview();
        var confirmed = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var source = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Unit == "kg");
        var targetId = ObjectId.GenerateNewId().ToString();
        await _database.GetCollection<Inventory>("HyperpureInventory").InsertOneAsync(new()
            { Id = targetId, OutletId = Outlet, IngredientName = "Canonical flour", Unit = "kg" });
        var request = new HyperpureMergeRequest(Guid.NewGuid().ToString("D"), targetId, [source.Id], "Canonical flour");
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            _service.MergeAsync(request, Outlet, "actor", default)));
        Assert.Equal(results[0].Id, results[1].Id);
        Assert.Equal(1, await Count<HyperpureMergeAudit>("HyperpureMerges"));
        Assert.Null(await _service.GetMergeAsync(request.IdempotencyKey, OtherOutlet, default));
        var stock = await _service.StockAsync(Outlet, default);
        Assert.Equal(source.CurrentStock, stock.Items.Single(i => i.Id == targetId).CurrentStock);
        Assert.Equal(source.TotalValue, stock.Items.Single(i => i.Id == targetId).TotalValue);
        Assert.DoesNotContain(stock.Items, i => i.Id == source.Id);
        var historical = (await _service.GetAsync(preview.Id, Outlet, default))!;
        Assert.Equal(confirmed.Confirmation!.Lines, historical.Confirmation!.Lines);
        await _service.DeleteAsync(preview.Id, Outlet, "actor", confirmed.Confirmation.ConfirmedAt, default);
        Assert.All((await _service.StockAsync(Outlet, default)).Items, i => Assert.Equal(0m, i.CurrentStock));
        var reupload = await Preview();
        Assert.Equal(targetId, reupload.Approval!.Lines.Single(l => l.LineNumber == 1).InventoryId);
    }

    [LocalHyperpureMongoFact]
    public async Task Approval_IsConcurrentIdempotentAndDoesNotTouchMainOrPurchaseOrders()
    {
        var preview = await Preview();
        Assert.True(preview.Approval!.CanApprove);
        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            new HyperpurePurchaseService(_database, _client!).ConfirmAsync(preview.Id, Outlet, "actor", new(), default)));
        Assert.All(responses, r => Assert.Equal("hyperpure", r.StockDestination));
        var stock = await _service.StockAsync(Outlet, default);
        Assert.Equal(2, stock.Items.Count);
        Assert.Equal(2m, stock.Items.Single(i => i.Unit == "kg").CurrentStock);
        Assert.Equal(407.4m, stock.Items.Sum(i => i.TotalValue));
        Assert.Equal(1, (await Main()).CurrentStock);
        Assert.Equal(0, await Count<InventoryTransaction>("InventoryTransactions"));
        Assert.Equal(0, await Count<PurchaseOrder>("PurchaseOrders"));
        Assert.Equal(2, await Count<InventoryTransaction>("HyperpureInventoryTransactions"));
        Assert.Equal(2, await Count<HyperpureMapping>("HyperpureMappings"));
        var history = await _service.HistoryAsync(Outlet, 1, 20, default);
        Assert.Equal("hyperpure", Assert.Single(history.Items).StockDestination);
        Assert.Equal(407.4m, history.Items[0].Confirmation!.ReceivedTotal);
        Assert.Empty((await _service.HistoryAsync(OtherOutlet, 1, 20, default)).Items);
    }

    [LocalHyperpureMongoFact]
    public async Task DuplicateClaimsAndOutletIsolationHoldAcrossStores()
    {
        var preview = await Preview();
        Assert.Null(await _service.GetAsync(preview.Id, OtherOutlet, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _service.ConfirmAsync(preview.Id, OtherOutlet, "actor", new(), default));
        await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var other = await _service.PreviewAsync(Pdf(), OtherOutlet, "actor", default);
        await Assert.ThrowsAsync<HyperpureConflictException>(() => _service.ConfirmAsync(other.Id, OtherOutlet, "actor", new(), default));
        Assert.Empty((await _service.StockAsync(OtherOutlet, default)).Items);
        Assert.Equal("preview", (await _service.GetAsync(other.Id, OtherOutlet, default))!.Status);
        Assert.Equal(preview.Id, (await Preview()).Id);
        await Assert.ThrowsAsync<HyperpureConflictException>(() => _service.PreviewAsync(Pdf(extra: "Rerender"), Outlet, "actor", default));
    }

    [LocalHyperpureMongoFact]
    public async Task ReuploadRefreshesAnUnconfirmedPreviewButNotAConfirmedPurchase()
    {
        var preview = await Preview();
        var imports = _database.GetCollection<HyperpurePurchaseImport>("HyperpurePurchaseImports");
        var stale = preview.Document with { CanConfirm = false };
        await imports.UpdateOneAsync(i => i.Id == preview.Id,
            Builders<HyperpurePurchaseImport>.Update.Set(i => i.Document, stale));
        var refreshed = await Preview();
        Assert.Equal(preview.Id, refreshed.Id);
        Assert.True(refreshed.Document.CanConfirm);
        var confirmed = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        await imports.UpdateOneAsync(i => i.Id == preview.Id,
            Builders<HyperpurePurchaseImport>.Update.Set(i => i.Document, stale));
        var again = await Preview();
        Assert.Equal("confirmed", again.Status);
        Assert.False(again.Document.CanConfirm);
        Assert.Equal(confirmed.Confirmation!.ReceivedTotal, again.Confirmation!.ReceivedTotal);
    }

    [LocalHyperpureMongoFact]
    public async Task DeleteReversesOnlyItsStockAndAllowsReupload()
    {
        var preview = await Preview();
        var confirmed = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var next = await _service.PreviewAsync(Pdf(CleanText.Replace("TEST-ORDER-001", "TEST-ORDER-002")), Outlet, "actor", default);
        await _service.ConfirmAsync(next.Id, Outlet, "actor", new(), default);
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            _service.DeleteAsync(preview.Id, OtherOutlet, "actor", confirmed.Confirmation!.ConfirmedAt, default));
        await _service.DeleteAsync(preview.Id, Outlet, "actor", confirmed.Confirmation!.ConfirmedAt, default);
        Assert.Null(await _service.GetAsync(preview.Id, Outlet, default));
        var stock = await _service.StockAsync(Outlet, default);
        Assert.Equal(407.4m, stock.Items.Sum(i => i.TotalValue));
        Assert.Equal(2m, stock.Items.Single(i => i.Unit == "kg").CurrentStock);
        Assert.Equal(1, (await Main()).CurrentStock);
        Assert.Single((await _service.HistoryAsync(Outlet, 1, 20, default)).Items);
        Assert.Equal(2, await _database.GetCollection<InventoryTransaction>("HyperpureInventoryTransactions")
            .CountDocumentsAsync(t => t.Reason == "Deleted Hyperpure purchase reversal"));
        var reuploaded = await Preview();
        var newConfirmation = await _service.ConfirmAsync(reuploaded.Id, Outlet, "actor", new(), default);
        await Assert.ThrowsAsync<HyperpureConflictException>(() =>
            _service.DeleteAsync(preview.Id, Outlet, "actor", confirmed.Confirmation.ConfirmedAt, default));
        Assert.Equal("confirmed", (await _service.GetAsync(newConfirmation.Id, Outlet, default))!.Status);
    }

    [LocalHyperpureMongoFact]
    public async Task DeleteRejectsTransferredBatchWithoutChangingAnyStockOrClaims()
    {
        var preview = await Preview();
        var confirmed = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var source = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Unit == "kg");
        await _service.TransferAsync(new(Guid.NewGuid().ToString(), source.Id, MainId, 0.5m), Outlet, "actor", default);
        await Assert.ThrowsAsync<HyperpureConflictException>(() =>
            _service.DeleteAsync(preview.Id, Outlet, "actor", confirmed.Confirmation!.ConfirmedAt, default));
        Assert.Equal(1.5m, (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Id == source.Id).CurrentStock);
        Assert.Equal(1.5m, (await Main()).CurrentStock);
        Assert.Equal(2, await Count<BsonDocument>("HyperpurePurchaseClaims"));
        Assert.Equal("confirmed", (await _service.GetAsync(preview.Id, Outlet, default))!.Status);
    }

    [LocalHyperpureMongoFact]
    public async Task DeleteRejectsLegacyMainInventoryPurchases()
    {
        var preview = await Preview();
        var confirmed = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        await _database.GetCollection<HyperpurePurchaseImport>("HyperpurePurchaseImports").UpdateOneAsync(
            i => i.Id == preview.Id, Builders<HyperpurePurchaseImport>.Update.Set(i => i.StockDestination, "main"));
        await Assert.ThrowsAsync<HyperpureConflictException>(() =>
            _service.DeleteAsync(preview.Id, Outlet, "actor", confirmed.Confirmation!.ConfirmedAt, default));
        Assert.Equal(407.4m, (await _service.StockAsync(Outlet, default)).Items.Sum(i => i.TotalValue));
    }

    [LocalHyperpureMongoFact]
    public async Task DeleteFailureRollsBackReversalAndClaims()
    {
        var preview = await Preview();
        var confirmed = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        await _database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "collMod", "HyperpureInventoryTransactions" },
            { "validator", new BsonDocument("Reason", new BsonDocument("$ne", "Deleted Hyperpure purchase reversal")) }
        });
        await Assert.ThrowsAsync<MongoWriteException>(() =>
            _service.DeleteAsync(preview.Id, Outlet, "actor", confirmed.Confirmation!.ConfirmedAt, default));
        Assert.Equal(407.4m, (await _service.StockAsync(Outlet, default)).Items.Sum(i => i.TotalValue));
        Assert.Equal(2, await Count<BsonDocument>("HyperpurePurchaseClaims"));
        Assert.Equal("confirmed", (await _service.GetAsync(preview.Id, Outlet, default))!.Status);
    }

    [LocalHyperpureMongoFact]
    public async Task ConcurrentDeleteAndTransferCannotBothChangeTheSameBatch()
    {
        var preview = await Preview();
        var confirmed = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var source = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Unit == "kg");
        var deletion = Task.Run(async () =>
        {
            try { await _service.DeleteAsync(preview.Id, Outlet, "actor", confirmed.Confirmation!.ConfirmedAt, default); return true; }
            catch (HyperpureConflictException) { return false; }
        });
        var transfer = Task.Run(async () =>
        {
            try { await _service.TransferAsync(new(Guid.NewGuid().ToString(), source.Id, MainId, 0.5m), Outlet, "actor", default); return true; }
            catch (HyperpureConflictException) { return false; }
        });
        Assert.NotEqual(await deletion, await transfer);
        if (deletion.Result)
        {
            Assert.Null(await _service.GetAsync(preview.Id, Outlet, default));
            Assert.Equal(1, (await Main()).CurrentStock);
        }
        else
        {
            Assert.Equal("confirmed", (await _service.GetAsync(preview.Id, Outlet, default))!.Status);
            Assert.Equal(1.5m, (await Main()).CurrentStock);
        }
    }

    [LocalHyperpureMongoFact]
    public async Task HeldLineCanBeResolvedAloneAndExactMappingRemembered()
    {
        var text = CleanText.Replace("Corn Flour, 500 gm", "Corn Flour pouch");
        var preview = await _service.PreviewAsync(Pdf(text), Outlet, "actor", default);
        Assert.False(preview.Approval!.CanApprove);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default));
        Assert.Empty((await _service.StockAsync(Outlet, default)).Items);
        var request = new ConfirmHyperpurePurchaseRequest(Lines:
            [new(1, null, "kg", 4, 0.5m, true, true, null, "Supplier pack verified")]);
        var receipt = await _service.ConfirmAsync(preview.Id, Outlet, "actor", request, default);
        Assert.Equal(2, receipt.Confirmation!.Lines.Count);
        var next = await _service.PreviewAsync(Pdf(text.Replace("TEST-ORDER-001", "TEST-ORDER-002")), Outlet, "actor", default);
        Assert.True(next.Approval!.CanApprove);
        Assert.Equal(0.5m, next.Approval.Lines[0].InventoryUnitsPerInvoiceUnit);
        Assert.Equal(receipt.Confirmation.Lines[0].InventoryId, next.Approval.Lines[0].InventoryId);
    }

    [LocalHyperpureMongoFact]
    public async Task AutomaticApprovalAcceptsEmptyLinesAndWarningAcknowledgmentsButNotPartialQuantities()
    {
        var preview = await _service.PreviewAsync(Pdf(HyperpurePurchaseTests.Text), Outlet, "actor", default);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ConfirmAsync(preview.Id, Outlet, "actor", new(Lines: []), default));
        var warnings = new List<string> { "TAX_COMPONENT_DISCREPANCY" };
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ConfirmAsync(preview.Id, Outlet, "actor",
            new(warnings, [new(1, null, "kg", 2, 0.5m, true, true, null, null)]), default));
        Assert.Empty((await _service.StockAsync(Outlet, default)).Items);
        var result = await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(warnings, []), default);
        Assert.Equal(407.4m, result.Confirmation!.ReceivedTotal);
        Assert.Equal(2, result.Confirmation.Lines.Count);
    }

    [LocalHyperpureMongoFact]
    public async Task TransferRetryStatusAndConcurrencyPreserveBatchValueAndMainStock()
    {
        var preview = await Preview();
        await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var source = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Unit == "kg");
        var request = new CreateHyperpureTransferRequest(Guid.NewGuid().ToString(), source.Id, MainId, 0.75m);
        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            new HyperpurePurchaseService(_database, _client!).TransferAsync(request, Outlet, "actor", default)));
        Assert.All(responses, r => Assert.Equal(75.6m, r.TotalCost));
        Assert.NotNull(await _service.GetTransferAsync(request.IdempotencyKey, Outlet, default));
        Assert.Null(await _service.GetTransferAsync(request.IdempotencyKey, OtherOutlet, default));
        Assert.Null(await _service.GetTransferAsync(Guid.NewGuid().ToString(), Outlet, default));
        Assert.Equal(1.75m, (await Main()).CurrentStock);
        Assert.Equal(155.6m, (await Main()).TotalValue);
        var remaining = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Id == source.Id);
        Assert.Equal(1.25m, remaining.CurrentStock);
        Assert.Equal(201.6m, remaining.TotalValue + responses[0].TotalCost);
        Assert.Equal(1, await Count<HyperpureTransfer>("HyperpureTransfers"));
        Assert.Equal(1, await Count<InventoryTransaction>("InventoryTransactions"));
        await Assert.ThrowsAsync<HyperpureConflictException>(() =>
            _service.TransferAsync(request with { Quantity = 1 }, Outlet, "actor", default));
        await Assert.ThrowsAsync<HyperpureConflictException>(() =>
            _service.TransferAsync(request with { IdempotencyKey = Guid.NewGuid().ToString(), Quantity = 2 }, Outlet, "actor", default));
    }

    [LocalHyperpureMongoFact]
    public async Task PriceInsightsAndTransferHistoryAreOutletScoped()
    {
        var first = await Preview();
        await _service.ConfirmAsync(first.Id, Outlet, "actor", new(), default);
        var secondText = CleanText.Replace("TEST-ORDER-001", "TEST-ORDER-002")
            .Replace("01 Dec 2026", "02 Dec 2026");
        var second = await _service.PreviewAsync(Pdf(secondText), Outlet, "actor", default);
        await _service.ConfirmAsync(second.Id, Outlet, "actor", new(), default);
        var insights = await _service.PriceInsightsAsync(Outlet, default);
        var flour = Assert.Single(insights.Items, i => i.Unit == "kg");
        Assert.Equal(100.8m, flour.LatestCost);
        Assert.Equal(100.8m, flour.PreviousCost);
        Assert.Equal("TEST-ORDER-002", flour.LatestOrderNumber);
        Assert.Empty((await _service.PriceInsightsAsync(OtherOutlet, default)).Items);
        var source = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Unit == "kg");
        await _service.TransferAsync(new(Guid.NewGuid().ToString(), source.Id, MainId, 0.5m), Outlet, "actor", default);
        var transfers = await _service.TransferHistoryAsync(Outlet, 1, 20, default);
        Assert.Equal(1, transfers.Total);
        Assert.Equal(0.5m, Assert.Single(transfers.Items).Quantity);
        Assert.Empty((await _service.TransferHistoryAsync(OtherOutlet, 1, 20, default)).Items);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.TransferHistoryAsync(Outlet, 0, 20, default));
    }

    [LocalHyperpureMongoFact]
    public async Task ApprovalFailureRollsBackStockClaimsMappingsAndAudit()
    {
        var preview = await Preview();
        await _database.CreateCollectionAsync("HyperpureInventoryTransactions", new CreateCollectionOptions<BsonDocument>
        {
            Validator = new BsonDocument("Reason", new BsonDocument("$eq", "reject"))
        });
        await Assert.ThrowsAsync<MongoWriteException>(() => _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default));
        Assert.Empty((await _service.StockAsync(Outlet, default)).Items);
        Assert.Equal(0, await Count<BsonDocument>("HyperpurePurchaseClaims"));
        Assert.Equal(0, await Count<HyperpureMapping>("HyperpureMappings"));
        Assert.Equal("preview", (await _service.GetAsync(preview.Id, Outlet, default))!.Status);
        await _database.DropCollectionAsync("HyperpureInventoryTransactions");
        Assert.Equal("confirmed", (await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default)).Status);
    }

    [LocalHyperpureMongoFact]
    public async Task LegacyConfirmedMainImportIsNotMigratedOrReceivedAgain()
    {
        var preview = await Preview();
        var imports = _database.GetCollection<HyperpurePurchaseImport>("HyperpurePurchaseImports");
        await imports.UpdateOneAsync(i => i.Id == preview.Id,
            Builders<HyperpurePurchaseImport>.Update.Set(i => i.Status, "confirmed")
                .Unset(i => i.StockDestination).Set(i => i.ConfirmationHash, "historical"));
        Assert.Equal("main", (await _service.GetAsync(preview.Id, Outlet, default))!.StockDestination);
        Assert.Equal("main", Assert.Single((await _service.HistoryAsync(Outlet, 1, 20, default)).Items).StockDestination);
        await Assert.ThrowsAsync<HyperpureConflictException>(() => _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default));
        Assert.Empty((await _service.StockAsync(Outlet, default)).Items);
        Assert.Equal(1, (await Main()).CurrentStock);
    }

    [LocalHyperpureMongoFact]
    public async Task TransferFailureRollsBackBothStocksBatchesAndAudit()
    {
        var preview = await Preview();
        await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var source = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Unit == "kg");
        await _database.CreateCollectionAsync("InventoryTransactions", new CreateCollectionOptions<BsonDocument>
        {
            Validator = new BsonDocument("Reason", new BsonDocument("$eq", "reject"))
        });
        var request = new CreateHyperpureTransferRequest(Guid.NewGuid().ToString(), source.Id, MainId, 1);
        await Assert.ThrowsAsync<MongoWriteException>(() => _service.TransferAsync(request, Outlet, "actor", default));
        Assert.Equal(2, (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Id == source.Id).CurrentStock);
        Assert.Equal(1, (await Main()).CurrentStock);
        Assert.Empty((await Main()).Batches);
        Assert.Equal(0, await Count<HyperpureTransfer>("HyperpureTransfers"));
        Assert.Equal(2, await Count<InventoryTransaction>("HyperpureInventoryTransactions"));
        Assert.Null(await _service.GetTransferAsync(request.IdempotencyKey, Outlet, default));
    }

    [LocalHyperpureMongoFact]
    public async Task DifferentTransferKeysCannotConcurrentlyOverspendTheSameSource()
    {
        var preview = await Preview();
        await _service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default);
        var source = (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Unit == "kg");
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                await new HyperpurePurchaseService(_database, _client!).TransferAsync(
                    new(Guid.NewGuid().ToString(), source.Id, MainId, 1.5m), Outlet, "actor", default);
                return true;
            }
            catch (HyperpureConflictException) { return false; }
        }));
        Assert.Single(outcomes, o => o);
        Assert.Equal(0.5m, (await _service.StockAsync(Outlet, default)).Items.Single(i => i.Id == source.Id).CurrentStock);
        Assert.Equal(2.5m, (await Main()).CurrentStock);
    }

    [LocalHyperpureStandaloneFact]
    public async Task StandaloneCannotPartiallyApproveOrTransfer()
    {
        var url = new MongoUrl(Environment.GetEnvironmentVariable("HYPERPURE_TEST_STANDALONE"));
        if (url.Servers.Any(s => s.Host != "127.0.0.1" && s.Host != "localhost"))
            throw new InvalidOperationException("Integration tests may only use loopback MongoDB.");
        var client = new MongoClient(url);
        var database = client.GetDatabase(_databaseName + "_standalone");
        try
        {
            var service = new HyperpurePurchaseService(database, client);
            var preview = await service.PreviewAsync(Pdf(), Outlet, "actor", default);
            await Assert.ThrowsAsync<HyperpureUnavailableException>(() => service.ConfirmAsync(preview.Id, Outlet, "actor", new(), default));
            await Assert.ThrowsAsync<HyperpureUnavailableException>(() => service.TransferAsync(
                new(Guid.NewGuid().ToString(), MainId, MainId, 1), Outlet, "actor", default));
            Assert.Empty((await service.StockAsync(Outlet, default)).Items);
            Assert.Equal(0, await database.GetCollection<HyperpureTransfer>("HyperpureTransfers")
                .CountDocumentsAsync(FilterDefinition<HyperpureTransfer>.Empty));
        }
        finally { await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName); }
    }

    private Task<long> Count<T>(string name) => _database.GetCollection<T>(name).CountDocumentsAsync(FilterDefinition<T>.Empty);
    private Task<Inventory> Main() => _database.GetCollection<Inventory>("Inventory").Find(i => i.Id == MainId).SingleAsync();
    private Task<HyperpurePreviewResponse> Preview() => _service.PreviewAsync(Pdf(), Outlet, "actor", default);
    private static string CleanText => HyperpurePurchaseTests.Text.Replace("9.71 9.71", "9.7 9.7");
    private static readonly CreateHyperpurePreviewRequest DefaultPdf = BuildPdf();
    private static CreateHyperpurePreviewRequest Pdf(string? text = null, string extra = "") =>
        text == null && extra == "" ? DefaultPdf : BuildPdf(text, extra);
    private static CreateHyperpurePreviewRequest BuildPdf(string? text = null, string extra = "")
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(1200, 1200);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var y = 1160;
        foreach (var line in ((text ?? CleanText) + "\n" + extra).Split('\n'))
        {
            if (line.Length > 0) page.AddText(line.TrimEnd('\r'), 10, new PdfPoint(20, y), font);
            y -= 18;
        }
        return new("synthetic-delivery.pdf", Convert.ToBase64String(builder.Build()));
    }
}
