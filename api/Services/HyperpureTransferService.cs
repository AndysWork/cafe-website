using System.Text;
using System.Text.Json;
using System.Globalization;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public sealed partial class HyperpurePurchaseService
{
    public async Task<HyperpureTransferHistoryResponse> TransferHistoryAsync(string outletId, int page, int pageSize, CancellationToken ct)
    {
        if (page is < 1 or > 10000 || pageSize is < 1 or > 50)
            throw new ArgumentException("Page must be 1–10000 and pageSize 1–50.");
        var filter = Builders<HyperpureTransfer>.Filter.Eq(t => t.Receipt.OutletId, outletId);
        var total = await _transfers.CountDocumentsAsync(filter, cancellationToken: ct);
        var transfers = await _transfers.Find(filter).SortByDescending(t => t.Receipt.CreatedAt)
            .ThenByDescending(t => t.Id).Skip((page - 1) * pageSize).Limit(pageSize).ToListAsync(ct);
        return new(transfers.Select(t => t.Receipt).ToList(), total, page, pageSize);
    }

    public async Task<HyperpureStockResponse> StockAsync(string outletId, CancellationToken ct)
    {
        var items = await _inventory.Find(i => i.OutletId == outletId && i.IsActive).ToListAsync(ct);
        var targets = await _mainInventory.Find(i => i.OutletId == outletId && i.IsActive)
            .Project(i => new HyperpureInventoryOption(i.Id!, i.IngredientName, i.Unit)).ToListAsync(ct);
        var references = items.SelectMany(i => i.Batches).Select(b => b.ReferenceNumber)
            .OfType<string>().Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().ToArray();
        var documentDates = new Dictionary<string, string>(StringComparer.Ordinal);
        if (references.Length > 0)
        {
            var documents = await _imports.Find(i => i.OutletId == outletId && i.Status == "confirmed"
                    && i.StockDestination == "hyperpure" && references.Contains(i.Document.OrderNumber))
                .Project<BsonDocument>(Builders<HyperpurePurchaseImport>.Projection
                    .Include(i => i.Document.OrderNumber).Include(i => i.Document.InvoiceDate).Exclude(i => i.Id))
                .ToListAsync(ct);
            foreach (var purchase in documents)
            {
                var document = purchase["Document"].AsBsonDocument;
                documentDates.Add(document["OrderNumber"].AsString, document["InvoiceDate"].AsString);
            }
        }
        return new(items.Select(i => new HyperpureStockItem(i.Id!, i.IngredientName, i.Unit,
            i.CurrentStock, i.CostPerUnit, i.TotalValue, i.Batches
                .Select(b => new HyperpureStockBatch(b.Id, b.BatchNumber, b.RemainingQuantity, b.CostPerUnit,
                    b.ExpiryDate.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(b.ExpiryDate.Value, DateTimeKind.Utc)) : null,
                    b.InitialQuantity, b.ReferenceNumber != null && documentDates.TryGetValue(b.ReferenceNumber, out var date)
                        ? date : b.ReceivedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), b.ReferenceNumber))
                .ToList())).ToList(), targets);
    }

    private static string TransferId(string key, string outlet)
    {
        if (!Guid.TryParseExact(key, "D", out var guid))
            throw new ArgumentException("Idempotency key must be a UUID in hyphenated format.");
        return Hash(Encoding.UTF8.GetBytes($"{outlet}|{guid:D}"));
    }

    public async Task<HyperpureTransferResponse?> GetTransferAsync(string key, string outletId, CancellationToken ct)
    {
        var id = TransferId(key, outletId);
        var transfer = await _transfers.Find(t => t.Id == id && t.Receipt.OutletId == outletId).FirstOrDefaultAsync(ct);
        return transfer?.Receipt;
    }

    public async Task<HyperpureTransferResponse> TransferAsync(CreateHyperpureTransferRequest request,
        string outletId, string userId, CancellationToken ct)
    {
        var id = TransferId(request.IdempotencyKey, outletId);
        request = request with { IdempotencyKey = Guid.Parse(request.IdempotencyKey).ToString("D") };
        if (!ObjectId.TryParse(request.SourceInventoryId, out _) ||
            !ObjectId.TryParse(request.TargetInventoryId, out _) ||
            request.Quantity is <= 0 or > 1_000_000_000 || request.Notes?.Length > 2000)
            throw new ArgumentException("Choose valid inventory IDs, a positive quantity and notes up to 2000 characters.");
        if (request.SourceBatchId != null && (string.IsNullOrWhiteSpace(request.SourceBatchId) || request.SourceBatchId.Length > 200))
            throw new ArgumentException("Choose a valid source lot ID up to 200 characters, or omit it for FIFO.");
        var requestHash = Hash(JsonSerializer.SerializeToUtf8Bytes(request));
        using var session = await _client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(async (s, token) =>
            {
                var existing = await _transfers.Find(s, t => t.Id == id).FirstOrDefaultAsync(token);
                if (existing != null)
                {
                    if (existing.RequestHash != requestHash)
                        throw new HyperpureConflictException("This transfer key was used with different transfer details.");
                    return existing.Receipt;
                }
                var source = await _inventory.Find(s, i => i.Id == request.SourceInventoryId &&
                    i.OutletId == outletId && i.IsActive).FirstOrDefaultAsync(token)
                    ?? throw new KeyNotFoundException("Source stock not found.");
                var target = await _mainInventory.Find(s, i => i.Id == request.TargetInventoryId &&
                    i.OutletId == outletId && i.IsActive).FirstOrDefaultAsync(token)
                    ?? throw new KeyNotFoundException("Main inventory target not found.");
                var now = MongoService.GetIstNow();
                var sourceBefore = source.CurrentStock;
                var targetBefore = target.CurrentStock;
                var allocations = HyperpureTransferPolicy.Apply(source, target, request.Quantity, id, now, request.SourceBatchId);
                var total = allocations.Sum(l => l.TotalCost);
                var receipt = new HyperpureTransferResponse(id, request.IdempotencyKey, outletId,
                    source.Id!, target.Id!, request.Quantity, source.Unit, total, userId,
                    DateTimeOffset.UtcNow, allocations);
                source.LastUpdatedBy = target.LastUpdatedBy = userId;
                source.UpdatedAt = target.UpdatedAt = now;
                await _inventory.ReplaceOneAsync(s, i => i.Id == source.Id && i.OutletId == outletId, source, cancellationToken: token);
                await _mainInventory.ReplaceOneAsync(s, i => i.Id == target.Id && i.OutletId == outletId, target, cancellationToken: token);
                foreach (var line in allocations)
                {
                    await _transactions.InsertOneAsync(s, Audit(source, line, sourceBefore, sourceBefore - line.Quantity,
                        line.SourceBatchId, "Hyperpure transfer to main", request, id, userId, now), cancellationToken: token);
                    await _mainTransactions.InsertOneAsync(s, Audit(target, line, targetBefore, targetBefore + line.Quantity,
                        line.TargetBatchId, "Transfer from Hyperpure inventory", request, id, userId, now), cancellationToken: token);
                    sourceBefore -= line.Quantity;
                    targetBefore += line.Quantity;
                }
                if (!string.IsNullOrEmpty(target.IngredientId))
                    await _ingredients.UpdateOneAsync(s, i => i.Id == target.IngredientId && i.OutletId == outletId && !i.IsDeleted,
                        Builders<Ingredient>.Update.Set(i => i.MarketPrice, target.CostPerUnit)
                            .Set(i => i.PriceSource, "inventory").Set(i => i.UpdatedAt, now).Set(i => i.LastUpdated, now),
                        cancellationToken: token);
                await _transfers.InsertOneAsync(s, new HyperpureTransfer { Id = id, RequestHash = requestHash, Receipt = receipt },
                    cancellationToken: token);
                return receipt;
            }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoCommandException ex) when (ex.Code is 20 or 303 || ex.CodeName == "IllegalOperation")
        {
            throw new HyperpureUnavailableException("Transfers require MongoDB replica-set or sharded transactions. No stock was changed.");
        }
        catch (NotSupportedException)
        {
            throw new HyperpureUnavailableException("Atomic transfers are unsupported by this database. No stock was changed.");
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var existing = await _transfers.Find(t => t.Id == id).FirstOrDefaultAsync(ct);
            if (existing?.RequestHash == requestHash) return existing.Receipt;
            throw new HyperpureConflictException("This transfer key was already used. Retrieve transfer status.");
        }
    }

    private static InventoryTransaction Audit(Inventory item, HyperpureTransferLine line, decimal before,
        decimal after, string batchId, string reason, CreateHyperpureTransferRequest request, string reference,
        string user, DateTime now) => new()
    {
        InventoryId = item.Id!, OutletId = item.OutletId, IngredientName = item.IngredientName,
        Unit = item.Unit, Type = TransactionType.Transfer, Quantity = line.Quantity, CostPerUnit = line.CostPerUnit,
        TotalCost = line.TotalCost, StockBefore = before, StockAfter = after, BatchId = batchId,
        ReferenceNumber = reference, SupplierName = "Hyperpure", Reason = reason, Notes = request.Notes,
        PerformedBy = user, TransactionDate = now
    };
}

public static class HyperpureTransferPolicy
{
    public static List<HyperpureTransferLine> Apply(Inventory source, Inventory target, decimal quantity,
        string reference, DateTime now, string? sourceBatchId = null)
    {
        if (quantity <= 0 || source.OutletId != target.OutletId || !source.IsActive || !target.IsActive ||
            string.IsNullOrWhiteSpace(source.Unit) || source.Unit != target.Unit)
            throw new ArgumentException("Transfer requires active stock in the same outlet with exactly matching units. No conversion is inferred.");
        Check(source, false);
        if (source.CurrentStock < quantity)
            throw new HyperpureConflictException("Insufficient Hyperpure stock.");
        if (sourceBatchId != null)
        {
            if (string.IsNullOrWhiteSpace(sourceBatchId))
                throw new ArgumentException("Choose a source lot ID or omit it for FIFO.");
            var selected = source.Batches.Where(b => b.Id == sourceBatchId).ToList();
            if (selected.Count != 1)
                throw new HyperpureConflictException("The selected source lot is missing or ambiguous. Refresh stock before transferring.");
            if (selected[0].RemainingQuantity < quantity)
                throw new HyperpureConflictException("Insufficient stock in the selected lot. No other lots will be used.");
        }
        Check(target, true);
        var remaining = quantity;
        var result = new List<HyperpureTransferLine>();
        foreach (var batch in source.Batches.Where(b => b.RemainingQuantity > 0 && (sourceBatchId == null || b.Id == sourceBatchId))
            .OrderBy(b => b.ReceivedDate).ThenBy(b => b.Id))
        {
            var amount = Math.Min(batch.RemainingQuantity, remaining);
            var before = Value(batch);
            batch.RemainingQuantity -= amount;
            var cost = before - Value(batch);
            var destination = new StockBatch
            {
                BatchNumber = batch.BatchNumber, InitialQuantity = amount, RemainingQuantity = amount,
                CostPerUnit = cost / amount, PurchasePrice = cost, ExpiryDate = batch.ExpiryDate,
                ReceivedDate = now, SupplierName = "Hyperpure", ReferenceNumber = reference
            };
            target.Batches.Add(destination);
            result.Add(new(batch.Id, destination.Id, amount, destination.CostPerUnit, cost));
            remaining -= amount;
            if (remaining == 0) break;
        }
        Revalue(source);
        Revalue(target);
        target.LastRestockDate = now;
        return result;
    }

    private static void Check(Inventory item, bool allowInitial)
    {
        item.Batches ??= [];
        if (allowInitial && item.Batches.Count == 0 && item.CurrentStock > 0 && item.CostPerUnit >= 0)
            item.Batches.Add(new StockBatch { BatchNumber = "INITIAL-STOCK", InitialQuantity = item.CurrentStock,
                RemainingQuantity = item.CurrentStock, CostPerUnit = item.CostPerUnit,
                PurchasePrice = item.CurrentStock * item.CostPerUnit, ExpiryDate = item.ExpiryDate, ReceivedDate = item.CreatedAt });
        if (item.CurrentStock < 0 || item.Batches.Sum(b => b.RemainingQuantity) != item.CurrentStock ||
            item.Batches.Any(b => b.RemainingQuantity < 0 || b.InitialQuantity <= 0 ||
                b.RemainingQuantity > b.InitialQuantity || b.CostPerUnit < 0 || b.PurchasePrice < 0))
            throw new HyperpureConflictException("Reconcile inconsistent stock or batches before transferring.");
    }
    private static decimal Value(StockBatch batch) => batch.RemainingQuantity == batch.InitialQuantity && batch.PurchasePrice.HasValue
        ? batch.PurchasePrice.Value : batch.RemainingQuantity * batch.CostPerUnit;
    internal static void Revalue(Inventory item)
    {
        item.CurrentStock = item.Batches.Sum(b => b.RemainingQuantity);
        item.TotalValue = item.Batches.Sum(Value);
        item.CostPerUnit = item.CurrentStock > 0 ? item.TotalValue / item.CurrentStock : 0;
        item.ExpiryDate = item.Batches.Where(b => b.RemainingQuantity > 0 && b.ExpiryDate.HasValue).Select(b => b.ExpiryDate).Min();
        item.Status = item.CurrentStock == 0 ? StockStatus.OutOfStock :
            item.CurrentStock <= item.MinimumStock ? StockStatus.LowStock :
            item.MaximumStock > 0 && item.CurrentStock > item.MaximumStock ? StockStatus.Overstock : StockStatus.InStock;
    }
}
