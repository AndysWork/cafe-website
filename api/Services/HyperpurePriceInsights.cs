using Cafe.Api.Models;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public sealed partial class HyperpurePurchaseService
{
    public async Task<HyperpurePriceInsightsResponse> PriceInsightsAsync(string outletId, CancellationToken ct)
    {
        var filter = Builders<HyperpurePurchaseImport>.Filter.Eq(i => i.OutletId, outletId) &
                     Builders<HyperpurePurchaseImport>.Filter.Eq(i => i.Status, "confirmed");
        var purchases = await _imports.Find(filter)
            .Project(i => new HyperpurePurchaseHistoryItem(i.Id, i.OutletId, i.Status, i.FileName,
                i.DocumentHash, i.Document, i.Confirmation, i.StockDestination ?? "main"))
            .ToListAsync(ct);
        var inventory = await _inventory.Find(i => i.OutletId == outletId).ToListAsync(ct);
        var resolved = purchases.Select(p => p.StockDestination != "hyperpure" || p.Confirmation == null ? p :
            p with { Confirmation = p.Confirmation with { Lines = p.Confirmation.Lines.Select(l =>
                l.InventoryId == null || inventory.All(i => i.Id != l.InventoryId) ? l :
                l with { InventoryId = HyperpureMergePolicy.Resolve(l.InventoryId, outletId, inventory).Id }).ToList() } });
        var insights = BuildPriceInsights(resolved);
        return new(insights.Items.Select(i => i.StockDestination != "hyperpure" ? i :
            i with { Name = inventory.SingleOrDefault(item => item.Id == i.InventoryId)?.IngredientName ?? i.Name }).ToList());
    }

    public static HyperpurePriceInsightsResponse BuildPriceInsights(IEnumerable<HyperpurePurchaseHistoryItem> purchases)
    {
        var observations = purchases.Where(p => p.Confirmation != null)
            .SelectMany(p => p.Confirmation!.Lines
                .Where(l => !string.IsNullOrEmpty(l.InventoryId) && !string.IsNullOrEmpty(l.InventoryUnit) && l.InventoryQuantity > 0)
                .GroupBy(l => new { l.InventoryId, l.InventoryUnit })
                .Select(g => new
                {
                    Id = g.Key.InventoryId!, Unit = g.Key.InventoryUnit!, Destination = p.StockDestination,
                    Name = p.Document.Lines.FirstOrDefault(l => l.LineNumber == g.First().LineNumber)?.Description ?? g.Key.InventoryId!,
                    Date = p.Document.InvoiceDate, Order = p.Document.OrderNumber,
                    ConfirmedAt = p.Confirmation!.ConfirmedAt, PurchaseId = p.Id,
                    Cost = g.Sum(l => l.ReceivedCost) / g.Sum(l => l.InventoryQuantity)
                }));
        var items = observations.GroupBy(o => new { o.Id, o.Unit, o.Destination })
            .Select(group =>
            {
                var latest = group.OrderByDescending(o => o.Date, StringComparer.Ordinal)
                    .ThenByDescending(o => o.ConfirmedAt).ThenByDescending(o => o.PurchaseId, StringComparer.Ordinal)
                    .Take(2).ToList();
                var first = latest[0];
                var previous = latest.Count > 1 ? latest[1] : null;
                return new HyperpurePriceInsight(first.Id, first.Destination, first.Name, first.Unit,
                    first.Date, first.Order, first.Cost, previous?.Date, previous?.Order, previous?.Cost);
            }).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new(items);
    }
}
