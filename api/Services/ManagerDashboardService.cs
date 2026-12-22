using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Helpers;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;

namespace Cafe.Api.Services;

public interface IManagerDashboardService
{
    Task<ManagerDashboardResponse> GetAsync(string outletId, CancellationToken cancellationToken);
    Task<ManagerDashboardResponse> GetRangeAsync(string outletId, DateTime startDate, DateTime endExclusive, CancellationToken cancellationToken);
}

public sealed class ManagerDashboardService(
    IFinanceRepository finance, IMenuRepository menu, IInventoryRepository inventory,
    IStaffRepository staff, ILogger<ManagerDashboardService> logger) : IManagerDashboardService
{
    public Task<ManagerDashboardResponse> GetAsync(string outletId, CancellationToken cancellationToken) =>
        ReadAsync(outletId, null, null, cancellationToken);

    public Task<ManagerDashboardResponse> GetRangeAsync(string outletId, DateTime startDate, DateTime endExclusive, CancellationToken cancellationToken) =>
        ReadAsync(outletId, startDate, endExclusive, cancellationToken);

    private async Task<ManagerDashboardResponse> ReadAsync(string outletId, DateTime? startDate, DateTime? endExclusive, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outletId);
        cancellationToken.ThrowIfCancellationRequested();
        var online = startDate.HasValue && endExclusive.HasValue
            ? finance.GetDashboardOnlineSalesAsync(outletId, startDate.Value, endExclusive.Value)
            : finance.GetOnlineSalesAsync(outletId: outletId, includeWebSales: true);
        var offline = startDate.HasValue && endExclusive.HasValue
            ? finance.GetDashboardSalesAsync(outletId, IstDateHelper.IstWallTimeToUtc(startDate.Value), IstDateHelper.IstWallTimeToUtc(endExclusive.Value))
            : finance.GetAllSalesAsync(outletId);
        var expenses = startDate.HasValue && endExclusive.HasValue
            ? finance.GetDashboardExpensesAsync(outletId, IstDateHelper.IstWallTimeToUtc(startDate.Value), IstDateHelper.IstWallTimeToUtc(endExclusive.Value))
            : finance.GetAllExpensesAsync(outletId);
        var items = menu.GetMenuAsync(outletId);
        var attendance = ReadOptional(() => staff.GetAllTodayAttendanceAsync(outletId), "Staff attendance");
        var alerts = ReadOptional(() => inventory.GetAllAlertsAsync(outletId), "Stock alerts");
        var zomatoStart = startDate ?? DateTime.MinValue;
        var zomatoEndExclusive = endExclusive ?? DateTime.MaxValue;
        var zomatoReports = ReadOptional(() => finance.GetZomatoSourceRecordsByPeriodAsync(
            outletId, zomatoStart, endExclusive?.AddDays(-1) ?? DateTime.MaxValue, cancellationToken), "Zomato parser reports");
        var subscriptions = ReadOptional(() => finance.GetSubscriptionEarningsAsync(outletId, startDate ?? DateTime.MinValue,
            endExclusive ?? DateTime.MaxValue, cancellationToken), "Subscription earnings");
        await Task.WhenAll(online, offline, expenses, items, attendance, alerts, zomatoReports, subscriptions).WaitAsync(cancellationToken);
        var attendanceResult = await attendance;
        var alertsResult = await alerts;
        var zomatoReportsResult = await zomatoReports;
        var subscriptionResult = await subscriptions;
        var unavailable = new List<string>();
        if (attendanceResult == null) unavailable.Add("Staff attendance");
        if (alertsResult == null) unavailable.Add("Stock alerts");
        var onlineSales = await online;
        IReadOnlyList<DashboardZomatoAdjustmentResponse> zomatoAdjustments = [];
        if (zomatoReportsResult == null) unavailable.Add("Zomato parser reports");
        if (subscriptionResult == null) unavailable.Add("Subscription earnings");
        if (zomatoReportsResult?.Count > 0)
        {
            try
            {
                foreach (var platform in zomatoReportsResult.GroupBy(record => MongoService.PayoutPlatform(record.Platform)))
                {
                    if (platform.Key == "Swiggy")
                    {
                        var parsedIds = platform.SelectMany(r => r.SourceData == null ? [] :
                            (System.Text.Json.JsonSerializer.Deserialize<ZomatoReportSourceData>(r.SourceData.ToJson(
                                new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson }))?.Orders.Select(o => o.OrderId) ?? []))
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        onlineSales.RemoveAll(sale => string.Equals(sale.Platform, "Swiggy", StringComparison.OrdinalIgnoreCase) && parsedIds.Contains(sale.OrderId));
                    }
                    var existing = onlineSales.Where(sale => string.Equals(sale.Platform, platform.Key, StringComparison.OrdinalIgnoreCase))
                        .Select(sale => sale.OrderId);
                    onlineSales = onlineSales.Concat(ZomatoSalesPayoutInsightService.ToDashboardOnlineSales(
                        platform.ToList(), zomatoStart, zomatoEndExclusive, existing, platform.Key)).ToList();
                }
                zomatoAdjustments = ZomatoSalesPayoutInsightService.ToDashboardAdjustments(zomatoReportsResult);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Unable to merge platform parser reports into the Manager dashboard");
                unavailable.Add("Platform parser reports");
            }
        }
        return new(
            (await items).Select(item => new DashboardMenuItemResponse(item.Id, item.Name,
                item.CategoryId ?? "", item.Category, item.OnlinePrice, item.IsAvailable)).ToArray(),
            onlineSales.Select(sale => new DashboardOnlineSaleResponse(
                sale.Platform, sale.OrderId, sale.CustomerName, Timestamp(sale.OrderAt),
                sale.OrderedItems.Select(item => new DashboardOrderedItemResponse(item.ItemName, item.Quantity)).ToArray(),
                sale.BillSubTotal, sale.PackagingCharges, sale.DiscountAmount, sale.Payout,
                sale.PlatformDeduction, sale.Rating, sale.Review, sale.Freebies)).ToArray(),
            (await offline).Select(sale => new DashboardOfflineSaleResponse(
                sale.Id, Timestamp(sale.Date), sale.Items.Select(item => new DashboardSalesItemResponse(
                    item.ItemName, item.Quantity, item.UnitPrice, item.TotalPrice)).ToArray(),
                sale.TotalAmount, sale.PaymentMethod, sale.RecordedBy, Timestamp(sale.CreatedAt), Timestamp(sale.UpdatedAt))).ToArray(),
            (await expenses).Select(expense => new DashboardExpenseResponse(
                expense.Id, Timestamp(expense.Date), expense.ExpenseType, expense.ExpenseSource,
                expense.Amount, expense.PaymentMethod, expense.RecordedBy,
                Timestamp(expense.CreatedAt), Timestamp(expense.UpdatedAt))).ToArray(),
            attendanceResult?.Select(row => new DashboardAttendanceResponse(
                row.StaffId, row.Status, OptionalTimestamp(row.ClockIn), OptionalTimestamp(row.ClockOut),
                row.Sessions.Select(session => new DashboardAttendanceSessionResponse(
                    OptionalTimestamp(session.ClockIn), OptionalTimestamp(session.ClockOut))).ToArray())).ToArray(),
            alertsResult?.Select(alert => new DashboardStockAlertResponse(
                alert.Id, alert.InventoryId, alert.IngredientName, alert.Type.ToString(), alert.Severity.ToString(),
                alert.Message, alert.IsResolved, Timestamp(alert.CreatedAt))).ToArray(),
            unavailable,
            zomatoAdjustments, subscriptionResult);
    }

    private async Task<SubscriptionEarnings?> ReadOptional(Func<Task<SubscriptionEarnings>> read, string source)
    {
        try { return await read(); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Unable to load Manager dashboard {Source}", source);
            return null;
        }
    }

    private async Task<List<T>?> ReadOptional<T>(Func<Task<List<T>>> read, string source)
    {
        try { return await read(); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Unable to load Manager dashboard {Source}", source);
            return null;
        }
    }

    // Match the existing client: unzoned financial/attendance dates are IST; UTC dates stay UTC.
    private static DateTimeOffset Timestamp(DateTime date) => date == DateTime.MinValue
        ? DateTimeOffset.MinValue
        : date.Kind == DateTimeKind.Unspecified
            ? new DateTimeOffset(date, TimeSpan.FromMinutes(330))
            : new DateTimeOffset(date);

    private static DateTimeOffset? OptionalTimestamp(DateTime? date) => date.HasValue ? Timestamp(date.Value) : null;
}
