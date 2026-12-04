using Cafe.Api.Models;
using Cafe.Api.Repositories;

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
}
