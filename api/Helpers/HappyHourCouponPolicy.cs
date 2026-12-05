using Cafe.Api.Models;
using Cafe.Api.Repositories;
using System.Net;

namespace Cafe.Api.Helpers;

public static class HappyHourCouponPolicy
{
    public const string Code = "HAPPY10";

    public static bool IsHappyHourCoupon(string? code) =>
        string.Equals(code?.Trim(), Code, StringComparison.OrdinalIgnoreCase);

    public static string DineInEligibilityKey(Order order, OrderItem item) =>
        $"{order.Id ?? throw new InvalidOperationException("A dine-in order ID is required.")}:{item.MenuItemId}";

    public static bool IsAvailable(DateTime utcNow)
    {
        var time = IstDateHelper.NormalizeToIst(utcNow).TimeOfDay;
        return time >= TimeSpan.FromHours(12) && time < new TimeSpan(16, 30, 0);
    }

    public static decimal CalculateDiscount(IEnumerable<OrderItem> items) =>
        Math.Round(items.Where(item => item.HappyHourEligible == true)
            .Sum(item => item.Total) * 0.10m, 2, MidpointRounding.AwayFromZero);

    public static (HttpStatusCode Status, string Error)? ValidateDineInApplication(
        DineInSession session, DateTime utcNow)
    {
        if (session.Status != "active")
            return (HttpStatusCode.Conflict, "Coupons can only be applied before requesting the final bill.");
        if (!string.IsNullOrWhiteSpace(session.CouponCode) && !IsHappyHourCoupon(session.CouponCode))
            return (HttpStatusCode.Conflict, "Remove the current coupon before applying HAPPY10");
        if (!IsAvailable(utcNow))
            return (HttpStatusCode.Conflict, "HAPPY10 is available from 12:00 PM until 4:30 PM IST");
        if (session.LoyaltyPointsUsed > 0 || session.LoyaltyDiscountAmount > 0)
            return (HttpStatusCode.BadRequest, "HAPPY10 cannot be combined with loyalty points");
        if (session.AmountPaid > 0 || (session.PaymentEntries ?? new()).Any(entry => entry.Status == "pending"))
            return (HttpStatusCode.Conflict, "Resolve existing payments before applying HAPPY10");
        return null;
    }

    public static async Task PopulateEligibilityAsync(
        IMenuRepository menu, string outletId, IReadOnlyCollection<OrderItem> items)
    {
        var ids = items.Select(item => item.MenuItemId).Distinct(StringComparer.Ordinal).ToList();
        var menuItems = await menu.GetMenuItemsByIdsAsync(ids, outletId);
        var byId = menuItems.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var subcategories = await menu.GetSubCategoriesAsync(outletId);
        var bySubcategoryId = subcategories.ToDictionary(item => item.Id, StringComparer.Ordinal);

        foreach (var item in items)
        {
            if (!byId.TryGetValue(item.MenuItemId, out var menuItem))
                throw new InvalidOperationException("Cannot verify happy-hour eligibility for a menu item.");

            if (string.IsNullOrWhiteSpace(menuItem.SubCategoryId))
            {
                item.HappyHourEligible = true;
                continue;
            }

            if (!bySubcategoryId.TryGetValue(menuItem.SubCategoryId, out var subcategory))
                throw new InvalidOperationException("Cannot verify happy-hour eligibility for a subcategory.");

            item.HappyHourEligible = !subcategory.Name.Contains("combo", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static async Task PopulateReconciliationEligibilityAsync(
        IMenuRepository menu, Order order, IReadOnlyCollection<OrderItem> originalItems, DineInSession? session)
    {
        var unknownItems = new List<OrderItem>();
        foreach (var item in order.Items)
        {
            if (session?.HappyHourEligibility != null
                && session.HappyHourEligibility.TryGetValue(DineInEligibilityKey(order, item), out var recorded))
                item.HappyHourEligible = recorded;
            else
                item.HappyHourEligible = originalItems.FirstOrDefault(original =>
                    original.MenuItemId == item.MenuItemId && original.HappyHourEligible.HasValue)?.HappyHourEligible;
            if (!item.HappyHourEligible.HasValue) unknownItems.Add(item);
        }
        if (unknownItems.Count > 0)
        {
            var outletId = order.OutletId;
            if (string.IsNullOrWhiteSpace(outletId))
                throw new InvalidOperationException("An outlet is required to verify happy-hour eligibility.");
            await PopulateEligibilityAsync(menu, outletId, unknownItems);
        }
    }
}
