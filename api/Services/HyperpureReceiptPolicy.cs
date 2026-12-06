using Cafe.Api.Models;
using MongoDB.Bson;
using System.Globalization;

namespace Cafe.Api.Services;

public static class HyperpureReceiptPolicy
{
    public static List<HyperpureReceivedLine> ValidateAndCalculate(
        HyperpureDocument document, ConfirmHyperpurePurchaseRequest request,
        IReadOnlyCollection<Inventory> inventory, string outletId)
    {
        if (!document.CanConfirm)
            throw new ArgumentException("Extraction has blocking validation errors.");
        if (request.Lines == null || request.Lines.Count != document.Lines.Count ||
            request.Lines.Any(l => l == null) ||
            request.Lines.Select(l => l.LineNumber).Distinct().Count() != document.Lines.Count ||
            !request.Lines.Select(l => l.LineNumber).Order().SequenceEqual(document.Lines.Select(l => l.LineNumber).Order()))
            throw new ArgumentException("Review every extracted line exactly once.");
        if (request.AcknowledgedWarningCodes == null ||
            document.Warnings.Any(w => !request.AcknowledgedWarningCodes.Contains(w.Code, StringComparer.Ordinal)))
            throw new ArgumentException("Acknowledge every document warning before confirmation.");

        var result = new List<HyperpureReceivedLine>();
        foreach (var source in document.Lines)
        {
            var line = request.Lines.Single(l => l.LineNumber == source.LineNumber);
            if (!line.QuantityVerified || line.ReceivedInvoiceQuantity < 0 ||
                line.ReceivedInvoiceQuantity > source.InvoiceQuantity)
                throw new ArgumentException($"Line {source.LineNumber}: explicitly verify received invoice quantity between zero and {source.InvoiceQuantity}.");
            if (line.Notes?.Length > 2000)
                throw new ArgumentException("Line notes must not exceed 2000 characters.");
            if (line.ReceivedInvoiceQuantity == 0)
            {
                if (string.IsNullOrWhiteSpace(line.Notes))
                    throw new ArgumentException($"Line {source.LineNumber}: explain why no stock is received.");
                result.Add(new(source.LineNumber, null, null, 0, 0, 0, 0, 0, null, line.Notes));
                continue;
            }
            if (!ObjectId.TryParse(line.InventoryId, out _) ||
                !line.ConversionVerified || line.InventoryUnitsPerInvoiceUnit <= 0 ||
                line.InventoryUnitsPerInvoiceUnit > 1_000_000m)
                throw new ArgumentException($"Line {source.LineNumber}: choose an inventory item and explicitly verify a positive conversion factor.");
            var target = inventory.SingleOrDefault(i => i.Id == line.InventoryId && i.OutletId == outletId && i.IsActive);
            if (target == null || target.Unit != line.InventoryUnit)
                throw new ArgumentException($"Line {source.LineNumber}: inventory mapping is inactive, unavailable in this outlet or its unit has changed.");
            var quantity = line.ReceivedInvoiceQuantity * line.InventoryUnitsPerInvoiceUnit;
            if (quantity is <= 0 or > 1_000_000_000m)
                throw new ArgumentException($"Line {source.LineNumber}: converted quantity is out of range.");
            // Money is rounded once per received line; unit costs retain decimal precision.
            var cost = decimal.Round(source.TotalAmount * line.ReceivedInvoiceQuantity / source.InvoiceQuantity, 2, MidpointRounding.AwayFromZero);
            if (cost <= 0)
                throw new ArgumentException($"Line {source.LineNumber}: received cost must be at least one paisa.");
            result.Add(new(source.LineNumber, target.Id, target.Unit, line.ReceivedInvoiceQuantity,
                line.InventoryUnitsPerInvoiceUnit, quantity, cost, cost / quantity, line.ExpiryDate, line.Notes));
        }
        if (result.All(l => l.InventoryQuantity == 0))
            throw new ArgumentException("At least one line must have a positive received quantity.");
        return result;
    }

    public static InventoryTransaction ApplyReceipt(
        Inventory inventory, HyperpureReceivedLine line, HyperpureDocument document, string userId, DateTime now)
    {
        if (!DateTime.TryParseExact(document.InvoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var documentDate))
            throw new ArgumentException("The purchase document date is invalid. No stock was changed.");
        var receivedDate = DateTime.SpecifyKind(documentDate, DateTimeKind.Utc);
        var orderNumber = document.OrderNumber;
        inventory.Batches ??= [];
        if (inventory.CurrentStock < 0 ||
            inventory.Batches.Count > 0 && inventory.Batches.Sum(b => b.RemainingQuantity) != inventory.CurrentStock)
            throw new ArgumentException($"Inventory {inventory.IngredientName}: reconcile inconsistent stock/batches before importing.");
        if (inventory.Batches.Count == 0 && inventory.CurrentStock > 0)
            inventory.Batches.Add(new StockBatch
            {
                BatchNumber = "INITIAL-STOCK", InitialQuantity = inventory.CurrentStock,
                RemainingQuantity = inventory.CurrentStock, CostPerUnit = inventory.CostPerUnit,
                PurchasePrice = inventory.CurrentStock * inventory.CostPerUnit, ExpiryDate = inventory.ExpiryDate, ReceivedDate = inventory.CreatedAt
            });
        var before = inventory.CurrentStock;
        var batch = new StockBatch
        {
            BatchNumber = $"{orderNumber}/{line.LineNumber}", ReferenceNumber = orderNumber,
            InitialQuantity = line.InventoryQuantity, RemainingQuantity = line.InventoryQuantity,
            CostPerUnit = line.CostPerInventoryUnit, PurchasePrice = line.ReceivedCost,
            SupplierName = "Hyperpure", ExpiryDate = line.ExpiryDate?.UtcDateTime, ReceivedDate = receivedDate
        };
        inventory.Batches.Add(batch);
        inventory.CurrentStock += line.InventoryQuantity;
        var active = inventory.Batches.Where(b => b.RemainingQuantity > 0).ToList();
        inventory.TotalValue = active.Sum(b => b.RemainingQuantity == b.InitialQuantity && b.PurchasePrice.HasValue
            ? b.PurchasePrice.Value : b.RemainingQuantity * b.CostPerUnit);
        inventory.CostPerUnit = inventory.TotalValue / inventory.CurrentStock;
        inventory.LastPurchasePrice = line.ReceivedCost;
        inventory.LastPurchaseDate = now;
        inventory.LastRestockDate = now;
        inventory.SupplierName = "Hyperpure";
        inventory.LastUpdatedBy = userId;
        inventory.UpdatedAt = now;
        inventory.ExpiryDate = active.Where(b => b.ExpiryDate.HasValue).Select(b => b.ExpiryDate).Min();
        inventory.Status = inventory.CurrentStock <= 0 ? StockStatus.OutOfStock
            : inventory.CurrentStock <= inventory.MinimumStock ? StockStatus.LowStock
            : inventory.MaximumStock > 0 && inventory.CurrentStock > inventory.MaximumStock ? StockStatus.Overstock
            : StockStatus.InStock;
        return new InventoryTransaction
        {
            InventoryId = inventory.Id!, OutletId = inventory.OutletId, IngredientName = inventory.IngredientName,
            Unit = inventory.Unit, Type = TransactionType.StockIn, Quantity = line.InventoryQuantity,
            CostPerUnit = line.CostPerInventoryUnit, TotalCost = line.ReceivedCost,
            StockBefore = before, StockAfter = inventory.CurrentStock, BatchId = batch.Id,
            SupplierName = "Hyperpure", ReferenceNumber = orderNumber, ExpiryDate = batch.ExpiryDate,
            Reason = "Hyperpure purchase receipt", Notes = line.Notes, PerformedBy = userId, TransactionDate = now
        };
    }
}
