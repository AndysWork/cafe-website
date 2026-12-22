using MongoDB.Bson;
using MongoDB.Driver;
using Cafe.Api.Models;

namespace Cafe.Api.Services;

public partial class MongoService
{
    public static string PayoutPlatform(string? platform) =>
        string.Equals(platform, "Ownly", StringComparison.OrdinalIgnoreCase) ? "Ownly" :
        string.Equals(platform, "Swiggy", StringComparison.OrdinalIgnoreCase) ? "Swiggy" : "Zomato";

    private static FilterDefinition<ZomatoSalesPayoutInsightRecord> PlatformFilter(string? platform)
    {
        var builder = Builders<ZomatoSalesPayoutInsightRecord>.Filter;
        return PayoutPlatform(platform) == "Ownly"
            ? builder.Eq(x => x.Platform, "Ownly")
            : builder.Or(builder.Eq(x => x.Platform, "Zomato"), builder.Eq(x => x.Platform, null), builder.Exists(x => x.Platform, false));
    }

    public async Task<ZomatoSalesPayoutInsightRecord> UpsertZomatoSalesPayoutInsightRecordAsync(
        string outletId,
        DateTime periodStartDate,
        DateTime periodEndDate,
        BsonDocument insightsPayload,
        string parsedBy,
        BsonDocument sourceData, string? platform = null)
    {
        if (string.IsNullOrWhiteSpace(outletId))
        {
            throw new ArgumentException("Outlet ID is required.", nameof(outletId));
        }

        var normalizedStart = periodStartDate.Date;
        var normalizedEnd = periodEndDate.Date;
        var filter = Builders<ZomatoSalesPayoutInsightRecord>.Filter.And(
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Eq(x => x.OutletId, outletId),
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Eq(x => x.PeriodStartDate, normalizedStart),
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Eq(x => x.PeriodEndDate, normalizedEnd), PlatformFilter(platform));

        var now = GetIstNow();
        var existing = await _zomatoSalesPayoutInsightRecords.Find(filter).FirstOrDefaultAsync();

        var record = new ZomatoSalesPayoutInsightRecord
        {
            Id = existing?.Id,
            OutletId = outletId,
            Platform = PayoutPlatform(platform),
            PeriodStartDate = normalizedStart,
            PeriodEndDate = normalizedEnd,
            InsightsPayload = insightsPayload,
            SourceData = sourceData,
            ParsedBy = parsedBy,
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now
        };

        if (existing == null)
        {
            await _zomatoSalesPayoutInsightRecords.InsertOneAsync(record);
            return record;
        }

        await _zomatoSalesPayoutInsightRecords.ReplaceOneAsync(filter, record);
        return record;
    }

    public async Task<List<ZomatoSalesPayoutInsightRecord>> GetZomatoSalesPayoutInsightRecordsAsync(string outletId, int limit = 52, string? platform = null)
    {
        if (string.IsNullOrWhiteSpace(outletId))
        {
            throw new ArgumentException("Outlet ID is required.", nameof(outletId));
        }

        return await _zomatoSalesPayoutInsightRecords
            .Find(Builders<ZomatoSalesPayoutInsightRecord>.Filter.Eq(x => x.OutletId, outletId) & PlatformFilter(platform))
            .Project<ZomatoSalesPayoutInsightRecord>(Builders<ZomatoSalesPayoutInsightRecord>.Projection.Exclude(x => x.SourceData))
            .SortByDescending(x => x.PeriodStartDate)
            .Limit(limit)
            .ToListAsync();
    }

    public async Task<List<ZomatoSalesPayoutInsightRecord>> GetZomatoSourceRecordsByPeriodAsync(
        string outletId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(outletId))
            throw new ArgumentException("Outlet ID is required.", nameof(outletId));

        var filter = Builders<ZomatoSalesPayoutInsightRecord>.Filter.And(
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Eq(x => x.OutletId, outletId),
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Lte(x => x.PeriodStartDate, endDate.Date),
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Gte(x => x.PeriodEndDate, startDate.Date), PlatformFilter("Zomato"));
        var zomato = await _zomatoSalesPayoutInsightRecords.Find(filter)
            .Project<ZomatoSalesPayoutInsightRecord>(Builders<ZomatoSalesPayoutInsightRecord>.Projection.Exclude(x => x.InsightsPayload))
            .ToListAsync(cancellationToken);
        var ownly = await GetOwnlyReportsAsync(outletId, startDate, endDate, cancellationToken);
        var swiggy = await GetSwiggyReportsAsync(outletId, startDate, endDate, cancellationToken);
        return zomato.Concat(ownly.Select(OwnlyAnalyticsRecord)).Concat(swiggy.Select(SwiggyAnalyticsRecord)).ToList();
    }

    public async Task<List<ZomatoSalesPayoutInsightRecord>> GetZomatoSourceRecordsForAnalyticsAsync(
        string? outletId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken, string? platform = null)
    {
        var builder = Builders<ZomatoSalesPayoutInsightRecord>.Filter;
        var filter = builder.Lte(x => x.PeriodStartDate, endDate.Date)
            & builder.Gte(x => x.PeriodEndDate, startDate.Date);
        if (!string.IsNullOrWhiteSpace(outletId))
            filter &= builder.Eq(x => x.OutletId, outletId);
        if (!string.IsNullOrWhiteSpace(platform) && !string.Equals(platform, "Ownly", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(platform, "Swiggy", StringComparison.OrdinalIgnoreCase))
            filter &= PlatformFilter("Zomato");
        else if (string.IsNullOrWhiteSpace(platform)) filter &= PlatformFilter("Zomato");
        if (string.Equals(platform, "Swiggy", StringComparison.OrdinalIgnoreCase))
            return (await GetSwiggyReportsAsync(outletId, startDate, endDate, cancellationToken)).Select(SwiggyAnalyticsRecord).ToList();
        if (string.Equals(platform, "Ownly", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(outletId))
                return (await _ownlyReportRecords.Find(Builders<OwnlyReportRecord>.Filter.Gte(r => r.PeriodEndDate, startDate.Date)
                    & Builders<OwnlyReportRecord>.Filter.Lte(r => r.PeriodStartDate, endDate.Date)).ToListAsync(cancellationToken))
                    .Select(OwnlyAnalyticsRecord).ToList();
            return (await GetOwnlyReportsAsync(outletId, startDate, endDate, cancellationToken)).Select(OwnlyAnalyticsRecord).ToList();
        }
        var zomato = await _zomatoSalesPayoutInsightRecords.Find(filter)
            .Project<ZomatoSalesPayoutInsightRecord>(Builders<ZomatoSalesPayoutInsightRecord>.Projection.Exclude(x => x.InsightsPayload))
            .ToListAsync(cancellationToken);
        if (string.Equals(platform, "Zomato", StringComparison.OrdinalIgnoreCase)) return zomato;
        var ownlyFilter = Builders<OwnlyReportRecord>.Filter.Gte(r => r.PeriodEndDate, startDate.Date)
            & Builders<OwnlyReportRecord>.Filter.Lte(r => r.PeriodStartDate, endDate.Date);
        if (!string.IsNullOrWhiteSpace(outletId)) ownlyFilter &= Builders<OwnlyReportRecord>.Filter.Eq(r => r.OutletId, outletId);
        var ownly = await _ownlyReportRecords.Find(ownlyFilter).ToListAsync(cancellationToken);
        var swiggy = await GetSwiggyReportsAsync(outletId, startDate, endDate, cancellationToken);
        return zomato.Concat(ownly.Select(OwnlyAnalyticsRecord)).Concat(swiggy.Select(SwiggyAnalyticsRecord)).ToList();
    }

    public async Task<List<ZomatoSalesPayoutInsightRecord>> GetPlatformSourceRecordsByPeriodAsync(
        string outletId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken, string? platform)
    {
        var records = await _zomatoSalesPayoutInsightRecords.Find(Builders<ZomatoSalesPayoutInsightRecord>.Filter.Eq(x => x.OutletId, outletId)
            & Builders<ZomatoSalesPayoutInsightRecord>.Filter.Lte(x => x.PeriodStartDate, endDate.Date)
            & Builders<ZomatoSalesPayoutInsightRecord>.Filter.Gte(x => x.PeriodEndDate, startDate.Date)).ToListAsync(cancellationToken);
        return records.Where(record => MongoService.PayoutPlatform(record.Platform) == MongoService.PayoutPlatform(platform)).ToList();
    }

    private static ZomatoSalesPayoutInsightRecord OwnlyAnalyticsRecord(OwnlyReportRecord record)
    {
        var data = System.Text.Json.JsonSerializer.Deserialize<OwnlyReport>(record.Data.ToJson(
            new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson })) ?? new();
        var source = new ZomatoReportSourceData();
        foreach (var order in data.Orders)
        {
            var date = DateTime.Parse(order.Date);
            source.Orders.Add(new OrderHistoryRow { OrderId = order.OrderId, PlacedAt = date, Status = order.Status,
                CustomerName = order.Customer, BillSubtotal = order.ItemGross, Total = order.ItemGross,
                ItemsInOrder = string.Join(", ", order.Items.Select(i => $"{i.Quantity} x {i.Name}")),
                RestaurantDiscountOthers = order.Discount, PackagingCharges = order.Packaging });
            if (order.Status.Equals("Delivered", StringComparison.OrdinalIgnoreCase))
                source.Settlements.Add(new SettlementRow { OrderId = order.OrderId, OrderDate = date, OrderStatus = order.Status,
                    Subtotal = order.ItemGross, NetOrderValue = order.ItemGross, TotalCommissionableValue = order.ItemGross,
                    OrderLevelPayout = order.Payout, SettlementStatus = "settled" });
        }
        return new ZomatoSalesPayoutInsightRecord { Id = record.Id, OutletId = record.OutletId, Platform = "Ownly",
            PeriodStartDate = record.PeriodStartDate, PeriodEndDate = record.PeriodEndDate, UpdatedAt = record.UpdatedAt,
            SourceData = BsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(source)) };
    }

    private static ZomatoSalesPayoutInsightRecord SwiggyAnalyticsRecord(SwiggyReportRecord record)
    {
        var data = System.Text.Json.JsonSerializer.Deserialize<SwiggyReport>(record.Data.ToJson(
            new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson })) ?? new();
        var source = new ZomatoReportSourceData();
        foreach (var order in data.Orders)
        {
            var date = DateTime.Parse(order.Date);
            source.Orders.Add(new OrderHistoryRow { OrderId = order.OrderId, PlacedAt = date, Status = order.Status,
                DistanceKm = order.Distance, BillSubtotal = order.ItemTotal, Total = order.CustomerPaid,
                ItemsInOrder = string.Join(", ", order.Items.Select(i => $"{i.Quantity} x {i.Name}")),
                RestaurantDiscountOthers = order.Discount, PackagingCharges = order.Packaging });
            if (order.Payout.HasValue)
                source.Settlements.Add(new SettlementRow { OrderId = order.OrderId, OrderDate = date, OrderStatus = order.Status,
                    Subtotal = order.ItemTotal, PackagingCharge = order.Packaging, OtherRestaurantDiscount = order.Discount,
                    NetOrderValue = order.CustomerPaid, TotalCommissionableValue = order.CustomerPaid,
                    OrderLevelPayout = order.Payout.Value, NetDeductions = order.Fees + order.TaxesDeducted, SettlementStatus = "settled" });
        }
        source.AdditionalTotals.Add(new AdditionalDeductionTotal { Label = "Total Deductions", AdjustedAmount = data.Summary.Deductions });
        source.AdditionalTotals.Add(new AdditionalDeductionTotal { Label = "Total Additions", AdjustedAmount = data.Summary.Additions });
        return new ZomatoSalesPayoutInsightRecord { Id = record.Id, OutletId = record.OutletId, Platform = "Swiggy",
            PeriodStartDate = record.PeriodStartDate, PeriodEndDate = record.PeriodEndDate, UpdatedAt = record.UpdatedAt,
            SourceData = BsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(source)) };
    }

    public async Task<long> DeleteZomatoSalesPayoutInsightRecordsByPeriodAsync(string outletId, DateTime startDate, DateTime endDate, string? platform = null)
    {
        if (string.IsNullOrWhiteSpace(outletId))
        {
            throw new ArgumentException("Outlet ID is required.", nameof(outletId));
        }

        var normalizedStart = startDate.Date;
        var normalizedEnd = endDate.Date;

        var filter = Builders<ZomatoSalesPayoutInsightRecord>.Filter.And(
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Eq(x => x.OutletId, outletId),
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Lte(x => x.PeriodStartDate, normalizedEnd),
            Builders<ZomatoSalesPayoutInsightRecord>.Filter.Gte(x => x.PeriodEndDate, normalizedStart), PlatformFilter(platform));

        var result = await _zomatoSalesPayoutInsightRecords.DeleteManyAsync(filter);
        return result.DeletedCount;
    }
}
