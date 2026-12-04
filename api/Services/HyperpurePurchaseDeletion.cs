using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public sealed partial class HyperpurePurchaseService
{
    public async Task DeleteAsync(string id, string outletId, string userId, DateTimeOffset confirmedAt, CancellationToken ct)
    {
        using var session = await _client.StartSessionAsync(cancellationToken: ct);
        try
        {
            await session.WithTransactionAsync(async (s, token) =>
            {
                var import = await _imports.Find(s, i => i.Id == id && i.OutletId == outletId).FirstOrDefaultAsync(token)
                    ?? throw new KeyNotFoundException("Purchase not found.");
                if (import.Status != "confirmed" || import.Confirmation == null ||
                    import.Confirmation.ConfirmedAt != confirmedAt)
                    throw new HyperpureConflictException("The purchase has changed. Refresh history before deleting it.");
                if (import.StockDestination != "hyperpure")
                    throw new HyperpureConflictException("Earlier purchases recorded in main inventory cannot be deleted here.");

                var now = MongoService.GetIstNow();
                foreach (var group in import.Confirmation.Lines.GroupBy(l => l.InventoryId))
                {
                    if (string.IsNullOrWhiteSpace(group.Key))
                        throw new HyperpureConflictException("The purchase has incomplete stock records and cannot be deleted.");
                    var item = await _inventory.Find(s, i => i.Id == group.Key && i.OutletId == outletId).FirstOrDefaultAsync(token)
                        ?? throw new HyperpureConflictException("The purchase stock item is missing. Reconcile inventory before deleting.");
                    if (item.Batches == null || item.CurrentStock != item.Batches.Sum(b => b.RemainingQuantity))
                        throw new HyperpureConflictException("Stock batches are inconsistent. Reconcile inventory before deleting.");
                    foreach (var line in group)
                    {
                        var matches = item.Batches.Where(b => b.BatchNumber == $"{import.Document.OrderNumber}/{line.LineNumber}" &&
                            b.ReferenceNumber == import.Document.OrderNumber && b.SupplierName == "Hyperpure").ToList();
                        if (matches.Count != 1)
                            throw new HyperpureConflictException("The purchase batch is missing or ambiguous. Reconcile inventory before deleting.");
                        var batch = matches[0];
                        if (batch.InitialQuantity != line.InventoryQuantity || batch.RemainingQuantity != batch.InitialQuantity ||
                            batch.PurchasePrice != line.ReceivedCost || batch.CostPerUnit != line.CostPerInventoryUnit)
                            throw new HyperpureConflictException("Stock from this challan has been used or changed; it cannot be deleted.");
                        var used = await _transactions.Find(s, t => t.OutletId == outletId && t.InventoryId == item.Id &&
                            t.BatchId == batch.Id && t.Type != TransactionType.StockIn).AnyAsync(token);
                        if (used)
                            throw new HyperpureConflictException("Stock from this challan has been transferred or used; it cannot be deleted.");
                        var before = item.CurrentStock;
                        item.Batches.Remove(batch);
                        HyperpureTransferPolicy.Revalue(item);
                        await _transactions.InsertOneAsync(s, new InventoryTransaction
                        {
                            InventoryId = item.Id!, OutletId = outletId, IngredientName = item.IngredientName,
                            Unit = item.Unit, Type = TransactionType.Adjustment, Quantity = -line.InventoryQuantity,
                            CostPerUnit = line.CostPerInventoryUnit, TotalCost = -line.ReceivedCost,
                            StockBefore = before, StockAfter = item.CurrentStock, BatchId = batch.Id,
                            ReferenceNumber = import.Document.OrderNumber, SupplierName = "Hyperpure",
                            Reason = "Deleted Hyperpure purchase reversal", PerformedBy = userId, TransactionDate = now
                        }, cancellationToken: token);
                    }
                    var latest = item.Batches.OrderByDescending(b => b.ReceivedDate).ThenByDescending(b => b.Id).FirstOrDefault();
                    item.LastPurchasePrice = latest?.PurchasePrice;
                    item.LastPurchaseDate = latest?.ReceivedDate;
                    item.LastRestockDate = latest?.ReceivedDate;
                    item.UpdatedAt = now;
                    item.LastUpdatedBy = userId;
                    await _inventory.ReplaceOneAsync(s, i => i.Id == item.Id && i.OutletId == outletId, item, cancellationToken: token);
                }
                var claims = Builders<BsonDocument>.Filter.Eq("importId", id) & Builders<BsonDocument>.Filter.Eq("outletId", outletId);
                await _claims.DeleteManyAsync(s, claims, cancellationToken: token);
                await _imports.DeleteOneAsync(s, i => i.Id == id && i.OutletId == outletId, cancellationToken: token);
                return true;
            }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoCommandException ex) when (ex.Code is 20 or 303 || ex.CodeName == "IllegalOperation")
        {
            throw new HyperpureUnavailableException("Deleting a purchase requires MongoDB transactions. No stock was changed.");
        }
        catch (NotSupportedException)
        {
            throw new HyperpureUnavailableException("Atomic purchase deletion is unsupported by this database. No stock was changed.");
        }
    }
}
