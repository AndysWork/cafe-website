using Cafe.Api.Helpers;
using Cafe.Api.Models;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public partial class MongoService
{
    public async Task<SubscriptionEarnings> GetSubscriptionEarningsAsync(string? outletId, DateTime start, DateTime endExclusive,
        CancellationToken cancellationToken = default)
    {
        var startDate = start.Date;
        var endDate = endExclusive.Date;
        var startKey = SubscriptionMealPolicy.DateKey(startDate);
        var endKey = SubscriptionMealPolicy.DateKey(endDate);
        var filter = Builders<CustomerSubscription>.Filter.Eq(s => s.PaymentStatus, "paid");
        if (!string.IsNullOrWhiteSpace(outletId)) filter &= Builders<CustomerSubscription>.Filter.Eq(s => s.OutletId, outletId);
        var date = Builders<CustomerSubscription>.Filter;
        var meal = Builders<SubscriptionMealDay>.Filter;
        var lower = startDate == DateTime.MinValue.Date ? startDate : startDate.AddDays(-1);
        var upper = endDate == DateTime.MaxValue.Date ? endDate : endDate.AddDays(1);
        filter &= date.Or(
            date.And(date.Gte(s => s.PaymentConfirmedAt, lower), date.Lte(s => s.PaymentConfirmedAt, upper)),
            date.And(date.Eq(s => s.PaymentConfirmedAt, null), date.Gte(s => s.CreatedAt, lower), date.Lte(s => s.CreatedAt, upper)),
            date.ElemMatch(s => s.MealDays, meal.Gte(d => d.Date, startKey) & meal.Lt(d => d.Date, endKey) & meal.Ne(d => d.DeliveredAtUtc, null)));
        var subscriptions = await _customerSubscriptions.Find(filter).ToListAsync(cancellationToken);
        var result = new SubscriptionEarnings();
        foreach (var sub in subscriptions)
        {
            var paidAt = sub.PaymentConfirmedAt ?? sub.CreatedAt;
            var paidDate = IstDateHelper.ToIstDate(paidAt);
            if (paidDate >= startDate && paidDate < endDate)
                result.Payments.Add(new() { Id = sub.Id ?? "", OutletId = sub.OutletId, CustomerName = sub.CustomerName,
                    PlanName = sub.PlanName, Date = SubscriptionMealPolicy.DateKey(paidDate), Amount = sub.AmountPaid });
            foreach (var day in sub.MealDays.Where(d => d.DeliveredAtUtc.HasValue && d.Date.CompareTo(startKey) >= 0 && d.Date.CompareTo(endKey) < 0))
            {
                result.Deliveries.Add(new() { SubscriptionId = sub.Id ?? "", OutletId = sub.OutletId, CustomerName = sub.CustomerName,
                    Date = day.Date, DeliveredAt = day.DeliveredAtUtc, Items = day.Items.Select(i => new SubscriptionDeliveredItem
                    { MenuItemId = i.MenuItemId, Name = i.MenuItemName, Category = i.CategoryName, Quantity = i.DailyQuantity, UnitPrice = i.UnitPrice }).ToList() });
            }
        }
        return result;
    }
}
