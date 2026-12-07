using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public interface IHyperpurePurchaseService
{
    Task<HyperpurePreviewResponse> PreviewAsync(CreateHyperpurePreviewRequest request, string outletId, string userId, CancellationToken ct);
    Task<HyperpurePreviewResponse?> GetAsync(string id, string outletId, CancellationToken ct);
    Task<HyperpurePurchaseHistoryResponse> HistoryAsync(string outletId, int page, int pageSize, CancellationToken ct);
    Task<HyperpurePreviewResponse> ConfirmAsync(string id, string outletId, string userId, ConfirmHyperpurePurchaseRequest request, CancellationToken ct);
    Task DeleteAsync(string id, string outletId, string userId, DateTimeOffset confirmedAt, CancellationToken ct);
    Task<HyperpureStockResponse> StockAsync(string outletId, CancellationToken ct);
    Task ResolveTransferredBatchDatesAsync(IReadOnlyCollection<Inventory> inventory, CancellationToken ct);
    Task<HyperpureMainMatchResponse> MainMatchesAsync(string outletId, CancellationToken ct);
    Task SaveMainMatchAsync(string sourceId, string targetId, string outletId, string userId, CancellationToken ct);
    Task ClearMainMatchAsync(string sourceId, string outletId, CancellationToken ct);
    Task<HyperpureItemPreviewResponse> PreviewItemsAsync(HyperpureItemPreviewRequest request, string outletId, CancellationToken ct);
    Task<HyperpureItemCreationResponse> CreateItemsAsync(HyperpureItemCreationRequest request, string outletId, string userId, CancellationToken ct);
    Task<HyperpureItemCreationResponse?> GetItemCreationAsync(string key, string outletId, CancellationToken ct);
    Task<HyperpureTransferResponse> TransferAsync(CreateHyperpureTransferRequest request, string outletId, string userId, CancellationToken ct);
    Task<HyperpureTransferResponse?> GetTransferAsync(string key, string outletId, CancellationToken ct);
    Task<HyperpureTransferHistoryResponse> TransferHistoryAsync(string outletId, int page, int pageSize, CancellationToken ct);
    Task<HyperpurePriceInsightsResponse> PriceInsightsAsync(string outletId, CancellationToken ct);
    Task<HyperpureMergeAnalysis> AnalyzeMergesAsync(string outletId, CancellationToken ct);
    Task<HyperpureMergeAudit> MergeAsync(HyperpureMergeRequest request, string outletId, string userId, CancellationToken ct);
    Task<HyperpureMergeAudit?> GetMergeAsync(string key, string outletId, CancellationToken ct);
}

public sealed class HyperpureConflictException(string message) : Exception(message);
public sealed class HyperpureUnavailableException(string message) : Exception(message);

public sealed partial class HyperpurePurchaseService : IHyperpurePurchaseService
{
    private readonly IMongoClient _client;
    private readonly IMongoCollection<HyperpurePurchaseImport> _imports;
    private readonly IMongoCollection<Inventory> _inventory;
    private readonly IMongoCollection<InventoryTransaction> _transactions;
    private readonly IMongoCollection<Ingredient> _ingredients;
    private readonly IMongoCollection<BsonDocument> _claims;
    private readonly IMongoCollection<Inventory> _mainInventory;
    private readonly IMongoCollection<InventoryTransaction> _mainTransactions;
    private readonly IMongoCollection<HyperpureMapping> _mappings;
    private readonly IMongoCollection<HyperpureTransfer> _transfers;
    private readonly IMongoCollection<HyperpureMergeAudit> _merges;
    private readonly IMongoCollection<HyperpureMainMatch> _mainMatches;
    private readonly IMongoCollection<InventoryCategory> _mainCategories;
    private readonly IMongoCollection<HyperpureItemCreationAudit> _itemCreations;
    private readonly IAiInventoryNaming? _naming;

    public HyperpurePurchaseService(IMongoDatabase database, IMongoClient client, IAiInventoryNaming? naming = null)
    {
        _client = client;
        _naming = naming;
        _imports = database.GetCollection<HyperpurePurchaseImport>("HyperpurePurchaseImports");
        _inventory = database.GetCollection<Inventory>("HyperpureInventory");
        _transactions = database.GetCollection<InventoryTransaction>("HyperpureInventoryTransactions");
        _mainInventory = database.GetCollection<Inventory>("Inventory");
        _mainTransactions = database.GetCollection<InventoryTransaction>("InventoryTransactions");
        _mappings = database.GetCollection<HyperpureMapping>("HyperpureMappings");
        _transfers = database.GetCollection<HyperpureTransfer>("HyperpureTransfers");
        _merges = database.GetCollection<HyperpureMergeAudit>("HyperpureMerges");
        _mainMatches = database.GetCollection<HyperpureMainMatch>("HyperpureMainMatches");
        _mainCategories = database.GetCollection<InventoryCategory>("InventoryCategories");
        _itemCreations = database.GetCollection<HyperpureItemCreationAudit>("HyperpureItemCreations");
        _ingredients = database.GetCollection<Ingredient>("Ingredients");
        _claims = database.GetCollection<BsonDocument>("HyperpurePurchaseClaims");
    }

    public async Task<HyperpurePreviewResponse> PreviewAsync(CreateHyperpurePreviewRequest request, string outletId, string userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.FileName) || request.FileName.Length > 255 ||
            !request.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(request.PdfBase64) || request.PdfBase64.Length > 7_000_000)
            throw new ArgumentException("Provide a PDF file name and base64 PDF no larger than 5 MB.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(request.PdfBase64); }
        catch (FormatException) { throw new ArgumentException("PDF data is not valid base64."); }
        var document = request.DocumentType switch
        {
            null or "" or "challan" => HyperpurePdfParser.Parse(bytes),
            "invoice" => HyperpureInvoicePdfParser.Parse(bytes),
            _ => throw new ArgumentException("Document type must be 'challan' or 'invoice'.")
        };
        var hash = Hash(bytes);
        var id = Hash(Encoding.UTF8.GetBytes($"{outletId}|{document.SupplierGstin}|{document.OrderNumber}"));
        // Document identity protects re-rendered files; the index also protects identical bytes with another identity.
        await _imports.Indexes.CreateManyAsync(
        [
            new CreateIndexModel<HyperpurePurchaseImport>(
                Builders<HyperpurePurchaseImport>.IndexKeys.Ascending(i => i.OutletId).Ascending(i => i.DocumentHash),
                new CreateIndexOptions { Unique = true, Name = "outlet_document_hash" }),
            new CreateIndexModel<HyperpurePurchaseImport>(
                Builders<HyperpurePurchaseImport>.IndexKeys.Ascending(i => i.OutletId).Ascending(i => i.Status)
                    .Descending(i => i.ConfirmedAtUtc).Descending(i => i.Id),
                new CreateIndexOptions { Name = "outlet_purchase_history" })
        ], ct);
        var import = new HyperpurePurchaseImport
        {
            Id = id, OutletId = outletId, FileName = Path.GetFileName(request.FileName),
            DocumentHash = hash, OriginalPdf = bytes, Document = document, CreatedBy = userId,
            StockDestination = "hyperpure"
        };
        try { await _imports.InsertOneAsync(import, cancellationToken: ct); }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var existing = await _imports.Find(i => i.Id == id && i.OutletId == outletId).FirstOrDefaultAsync(ct);
            if (existing == null || existing.DocumentHash != hash)
                throw new HyperpureConflictException("This supplier/order or PDF already exists. Review the existing import; a replacement cannot be imported.");
            if (existing.Status == "preview")
            {
                var updated = await _imports.FindOneAndUpdateAsync(
                    i => i.Id == id && i.OutletId == outletId && i.Status == "preview" && i.DocumentHash == hash,
                    Builders<HyperpurePurchaseImport>.Update.Set(i => i.Document, document),
                    new FindOneAndUpdateOptions<HyperpurePurchaseImport> { ReturnDocument = ReturnDocument.After }, ct);
                existing = updated ?? await _imports.Find(i => i.Id == id && i.OutletId == outletId).FirstOrDefaultAsync(ct)
                    ?? throw new HyperpureConflictException("The purchase changed during preview. Upload the document again.");
                if (existing.DocumentHash != hash)
                    throw new HyperpureConflictException("This supplier/order now has a different document. Review the existing import.");
            }
            import = existing;
        }
        return await ResponseAsync(import, ct);
    }

    public async Task<HyperpurePreviewResponse?> GetAsync(string id, string outletId, CancellationToken ct)
    {
        var import = await _imports.Find(i => i.Id == id && i.OutletId == outletId).FirstOrDefaultAsync(ct);
        return import == null ? null : await ResponseAsync(import, ct);
    }

    public async Task<HyperpurePurchaseHistoryResponse> HistoryAsync(string outletId, int page, int pageSize, CancellationToken ct)
    {
        if (page is < 1 or > 10000 || pageSize is < 1 or > 50)
            throw new ArgumentException("Page must be 1–10000 and pageSize 1–50.");
        var filter = Builders<HyperpurePurchaseImport>.Filter.Eq(i => i.OutletId, outletId) &
                     Builders<HyperpurePurchaseImport>.Filter.Eq(i => i.Status, "confirmed");
        var total = await _imports.CountDocumentsAsync(filter, cancellationToken: ct);
        var items = await _imports.Find(filter).SortByDescending(i => i.ConfirmedAtUtc)
            .ThenByDescending(i => i.Id).Skip((page - 1) * pageSize).Limit(pageSize)
            .Project(i => new HyperpurePurchaseHistoryItem(i.Id, i.OutletId, i.Status, i.FileName,
                i.DocumentHash, i.Document, i.Confirmation, i.StockDestination ?? "main")).ToListAsync(ct);
        return new(items, total, page, pageSize);
    }

    public async Task<HyperpurePreviewResponse> ConfirmAsync(string id, string outletId, string userId, ConfirmHyperpurePurchaseRequest request, CancellationToken ct)
    {
        if (request.Lines?.Any(l => l == null) == true)
            throw new ArgumentException("Receipt lines cannot be null.");
        var normalized = request with
        {
            Lines = request.Lines?.OrderBy(l => l.LineNumber).ToList() ?? [],
            AcknowledgedWarningCodes = request.AcknowledgedWarningCodes?.Distinct().Order().ToList() ?? []
        };
        var confirmationHash = Hash(JsonSerializer.SerializeToUtf8Bytes(normalized));
        using var session = await _client.StartSessionAsync(cancellationToken: ct);
        try
        {
            var committed = await session.WithTransactionAsync(async (s, token) =>
            {
                var import = await _imports.Find(s, i => i.Id == id && i.OutletId == outletId).FirstOrDefaultAsync(token)
                    ?? throw new KeyNotFoundException("Import not found for this outlet.");
                if (import.Status == "confirmed")
                {
                    if (import.ConfirmationHash != confirmationHash)
                        throw new HyperpureConflictException("This document is already confirmed with different receipt decisions.");
                    return import;
                }
                import.Document = CurrentReceiptDocument(import.Document);
                var items = await _inventory.Find(s, i => i.OutletId == outletId).ToListAsync(token);
                var mappings = await _mappings.Find(s, m => m.OutletId == outletId).ToListAsync(token);
                var approval = HyperpureApprovalPolicy.Build(import.Document, outletId, items, mappings);
                var overrides = normalized.Lines!;
                if (overrides.Select(l => l.LineNumber).Distinct().Count() != overrides.Count ||
                    overrides.Any(l => import.Document.Lines.All(d => d.LineNumber != l.LineNumber)))
                    throw new ArgumentException("Review overrides must identify distinct document lines.");
                var resolved = new List<HyperpureReceiptLineRequest>();
                foreach (var source in import.Document.Lines)
                {
                    var auto = approval.Lines.Single(l => l.LineNumber == source.LineNumber);
                    var review = overrides.SingleOrDefault(l => l.LineNumber == source.LineNumber);
                    if (review == null && auto.RequiresReview)
                        throw new ArgumentException($"Line {source.LineNumber}: {auto.Reason} Submit an explicit line override with inventoryUnit and inventoryUnitsPerInvoiceUnit.");
                    review ??= new(source.LineNumber, auto.InventoryId, auto.InventoryUnit, source.InvoiceQuantity,
                        auto.InventoryUnitsPerInvoiceUnit, true, true, null, null);
                    if (review.ReceivedInvoiceQuantity != source.InvoiceQuantity)
                        throw new ArgumentException($"Line {source.LineNumber}: uploaded documents are fully received; quantity must equal the document quantity.");
                    var unit = review.InventoryUnit;
                    if (unit is not ("kg" or "litre" or "pc"))
                        throw new ArgumentException($"Line {source.LineNumber}: choose stock unit kg, litre or pc.");
                    var targetId = string.IsNullOrWhiteSpace(review.InventoryId) ? auto.InventoryId : review.InventoryId;
                    if (!ObjectId.TryParse(targetId, out _)) throw new ArgumentException("Invalid Hyperpure inventory ID.");
                    var item = items.SingleOrDefault(i => i.Id == targetId);
                    if (item == null)
                    {
                        if (targetId != auto.InventoryId)
                            throw new ArgumentException("Choose an existing Hyperpure inventory item or the proposed item.");
                        item = new Inventory { Id = targetId, OutletId = outletId, IngredientName = source.Description,
                            Unit = unit, Category = "Hyperpure", CreatedBy = userId };
                        items.Add(item);
                        await _inventory.InsertOneAsync(s, item, cancellationToken: token);
                    }
                    resolved.Add(review with { InventoryId = targetId });
                }
                var acknowledged = normalized.AcknowledgedWarningCodes!
                    .Concat(["DELIVERY_CHALLAN", "TAX_INVOICE"]).Distinct().ToList();
                var receipt = HyperpureReceiptPolicy.ValidateAndCalculate(import.Document,
                    new(acknowledged, resolved), items, outletId);
                // Claims are global: uploading the same delivery under another outlet cannot receive it twice.
                await _claims.InsertManyAsync(s,
                [
                    new BsonDocument
                    {
                        { "_id", $"order:{import.Document.SupplierGstin}:{import.Document.OrderNumber}" },
                        { "importId", id }, { "outletId", outletId }
                    },
                    new BsonDocument
                    {
                        { "_id", $"pdf:{import.DocumentHash}" },
                        { "importId", id }, { "outletId", outletId }
                    }
                ], cancellationToken: token);
                var now = MongoService.GetIstNow();
                foreach (var group in receipt.Where(l => l.InventoryQuantity > 0).GroupBy(l => l.InventoryId))
                {
                    var item = items.Single(i => i.Id == group.Key);
                    foreach (var line in group)
                    {
                        var transaction = HyperpureReceiptPolicy.ApplyReceipt(item, line, import.Document, userId, now);
                        await _transactions.InsertOneAsync(s, transaction, cancellationToken: token);
                    }
                    await _inventory.ReplaceOneAsync(s, i => i.Id == item.Id && i.OutletId == outletId, item, cancellationToken: token);
                }
                foreach (var source in import.Document.Lines.Where(HyperpureApprovalPolicy.CanRemember))
                {
                    var line = receipt.Single(l => l.LineNumber == source.LineNumber);
                    var key = HyperpureApprovalPolicy.Key(outletId, import.Document.SupplierGstin, source);
                    await _mappings.ReplaceOneAsync(s, m => m.Id == key, new HyperpureMapping
                    {
                        Id = key, OutletId = outletId, InventoryId = line.InventoryId!, Unit = line.InventoryUnit!,
                        Factor = line.InventoryUnitsPerInvoiceUnit
                    }, new ReplaceOptions { IsUpsert = true }, token);
                }
                import.Status = "confirmed";
                import.StockDestination = "hyperpure";
                import.ConfirmationHash = confirmationHash;
                import.Review = new(acknowledged, resolved);
                import.Confirmation = new(userId, DateTimeOffset.UtcNow, receipt.Sum(l => l.ReceivedCost), receipt);
                import.ConfirmedAtUtc = import.Confirmation.ConfirmedAt.UtcDateTime;
                await _imports.ReplaceOneAsync(s, i => i.Id == id && i.OutletId == outletId, import, cancellationToken: token);
                return import;
            }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
            return await ResponseAsync(committed, ct);
        }
        catch (MongoCommandException ex) when (ex.Code is 20 or 303 || ex.CodeName == "IllegalOperation")
        {
            throw new HyperpureUnavailableException("Import requires MongoDB replica-set or sharded transactions. No partial stock changes were committed.");
        }
        catch (MongoException ex) when (
            ex is MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey } ||
            ex is MongoBulkWriteException<BsonDocument> bulk && bulk.WriteErrors.Any(e => e.Category == ServerErrorCategory.DuplicateKey))
        {
            var committed = await _imports.Find(i => i.Id == id && i.OutletId == outletId).FirstOrDefaultAsync(ct);
            if (committed?.Status == "confirmed" && committed.ConfirmationHash == confirmationHash)
                return await ResponseAsync(committed, ct);
            throw new HyperpureConflictException("This supplier/order or PDF has already been received, possibly under another outlet. No stock was added.");
        }
        catch (NotSupportedException)
        {
            throw new HyperpureUnavailableException("This MongoDB deployment does not support atomic purchase imports. No stock was changed.");
        }
    }

    private async Task<HyperpurePreviewResponse> ResponseAsync(HyperpurePurchaseImport import, CancellationToken ct)
    {
        var items = await _inventory.Find(i => i.OutletId == import.OutletId).ToListAsync(ct);
        var options = items.Where(i => i.IsActive).Select(i => new HyperpureInventoryOption(i.Id!, i.IngredientName, i.Unit)).ToList();
        var mappings = await _mappings.Find(m => m.OutletId == import.OutletId).ToListAsync(ct);
        var document = import.Status == "confirmed" ? import.Document : CurrentReceiptDocument(import.Document);
        return new(import.Id, import.OutletId, import.Status, import.FileName, import.DocumentHash,
            document, options, import.Confirmation,
            import.Status == "confirmed" ? import.StockDestination : "hyperpure",
            import.Status == "confirmed" ? null : HyperpureApprovalPolicy.Build(document, import.OutletId, items, mappings));
    }

    private static HyperpureDocument CurrentReceiptDocument(HyperpureDocument document) => document with
    {
        Warnings = document.Warnings.Where(w => w.Code != "QUANTITY_AND_CONVERSION_REVIEW").ToList()
    };

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
