using Cafe.Api.Helpers;
using Cafe.Api.Models;
using System.Net;

namespace Cafe.Api.Services;

public sealed class SubscriptionMealException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

public static class SubscriptionMealPolicy
{
    public static string DateKey(DateTime date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    public static DateTime WeekStart(DateTime date) => date.Date.AddDays(-((int)date.DayOfWeek + 6) % 7);
    public static DateTime ParseDate(string? value) => IstDateHelper.TryParseIsoDate(value, out var date)
        ? date : throw Invalid("Choose a valid date (yyyy-MM-dd).");
    public static SubscriptionMealException Invalid(string message) => new(HttpStatusCode.BadRequest, message);

    public static List<SubscriptionMealDay> Schedule(CustomerSubscription sub)
    {
        var meals = new List<SubscriptionMealDay>();
        for (var date = sub.StartDate.Date; date < sub.EndDate.Date; date = date.AddDays(1))
        {
            var items = BaseItems(sub, date);
            if (items.Count == 0) continue;
            var key = DateKey(date);
            var saved = sub.MealDays.FirstOrDefault(day => day.Date == key);
            if (sub.MealPausedDates.Contains(key) && saved?.DeliveredAtUtc == null) continue;
            meals.Add(saved ?? new SubscriptionMealDay { Date = key, Items = items });
        }
        return meals;
    }

    public static List<SubscriptionItem> BaseItems(CustomerSubscription sub, DateTime date)
    {
        var weekday = date.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture);
        bool Serves(List<string>? days) => days is not { Count: > 0 } || days.Contains("Everyday")
            || days.Contains(weekday) || (days.Contains("Weekdays") && date.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday);
        return Serves(sub.DeliveryDays)
            ? sub.Items.Where(item => Serves(item.ServingDays)).Select(Copy).ToList()
            : new();
    }

    public static SubscriptionItem Copy(SubscriptionItem item) => new()
    {
        MenuItemId = item.MenuItemId, MenuItemName = item.MenuItemName, UnitPrice = item.UnitPrice,
        DailyQuantity = item.DailyQuantity, ImageUrl = item.ImageUrl, CategoryName = item.CategoryName,
        IsVeg = item.IsVeg, ServingDays = new(item.ServingDays ?? new() { "Everyday" })
    };

    public static SubscriptionMealDay Meal(CustomerSubscription sub, string date) =>
        Schedule(sub).FirstOrDefault(day => day.Date == date) ?? throw Invalid("There is no scheduled meal on that date.");

    public static void RequireActive(CustomerSubscription sub, DateTime now)
    {
        if (sub.PaymentStatus != "paid" || sub.Status != "active" || sub.EndDate <= now)
            throw Invalid("Meal changes and delivery confirmations require an active, paid, unpaused subscription.");
    }

    public static void Swap(CustomerSubscription sub, SwapSubscriptionMealRequest request, DateTime now)
    {
        RequireActive(sub, now);
        var date = ParseDate(request.Date);
        if (date < now.Date || WeekStart(date) != WeekStart(now))
            throw Invalid("Swap a meal scheduled for today or later in the current IST week.");
        var week = DateKey(WeekStart(date));
        if (sub.MealSwapWeeks.Contains(week)) throw Invalid("Your one meal swap for this week has already been used.");
        var day = Meal(sub, request.Date);
        if (day.DeliveredAtUtc != null) throw Invalid("Delivered meals cannot be changed.");
        var original = day.Items.FindIndex(item => item.MenuItemId == request.FromMenuItemId);
        var replacement = sub.Items.FirstOrDefault(item => item.MenuItemId == request.ToMenuItemId);
        if (original < 0 || replacement == null || day.Items.Any(item => item.MenuItemId == request.ToMenuItemId))
            throw Invalid("Choose a different meal from your purchased basket that is not already scheduled that day.");
        day.Items = day.Items.Select(Copy).ToList();
        var previous = day.Items.Select(Copy).ToList();
        day.Items[original] = Copy(replacement);
        day.BasketChanges.Add(new("swap", new DateTimeOffset(IstDateHelper.IstWallTimeToUtc(now)),
            previous, day.Items.Select(Copy).ToList()));
        SaveDay(sub, day);
        sub.MealSwapWeeks.Add(week);
    }

    public static void Customize(CustomerSubscription sub, CustomizeSubscriptionWeekRequest request, DateTime now)
    {
        RequireActive(sub, now);
        var start = WeekStart(now).AddDays(7);
        var scheduled = Schedule(sub).Where(day => ParseDate(day.Date) >= start && ParseDate(day.Date) < start.AddDays(7)).ToList();
        if (request.Days is not { Count: > 0 } || request.Days.Any(day => day == null)
            || request.Days.Select(day => day.Date).Distinct().Count() != request.Days.Count)
            throw Invalid("Select unique meal dates for next week.");
        var replacements = new List<SubscriptionMealDay>();
        foreach (var selection in request.Days)
        {
            var day = scheduled.FirstOrDefault(day => day.Date == selection.Date);
            if (day == null || day.DeliveredAtUtc != null || selection.MenuItemIds == null
                || selection.MenuItemIds.Count != day.Items.Count || selection.MenuItemIds.Distinct().Count() != selection.MenuItemIds.Count)
                throw Invalid("Only next week's scheduled, undelivered meals can be customized; keep the same basket size.");
            var items = selection.MenuItemIds.Select(id => sub.Items.FirstOrDefault(item => item.MenuItemId == id)
                ?? throw Invalid("Select meals only from your purchased subscription.")).Select(Copy).ToList();
            var changes = new List<SubscriptionBasketChange>(day.BasketChanges);
            if (!SameBasket(day.Items, items))
                changes.Add(new("customize", new DateTimeOffset(IstDateHelper.IstWallTimeToUtc(now)),
                    day.Items.Select(Copy).ToList(), items.Select(Copy).ToList()));
            replacements.Add(new SubscriptionMealDay { Date = day.Date, Items = items, BasketChanges = changes,
                DeliveryTimeSlot = day.DeliveryTimeSlot, DeliveryTimeChanges = new(day.DeliveryTimeChanges) });
        }
        Dictionary<string, int> Totals(IEnumerable<SubscriptionMealDay> days) => days.SelectMany(day => day.Items)
            .GroupBy(item => item.MenuItemId).ToDictionary(group => group.Key, group => group.Sum(item => item.DailyQuantity));
        var original = Totals(scheduled.Select(day => new SubscriptionMealDay { Items = BaseItems(sub, ParseDate(day.Date)) }));
        var updated = Totals(scheduled.Select(day => replacements.FirstOrDefault(replacement => replacement.Date == day.Date) ?? day));
        if (original.Count != updated.Count || original.Any(pair => !updated.TryGetValue(pair.Key, out var count) || count != pair.Value))
            throw Invalid("Rearrange next week's meals without changing the total quantity of each purchased item.");
        foreach (var day in replacements) SaveDay(sub, day);
    }

    public static void SaveDay(CustomerSubscription sub, SubscriptionMealDay day)
    {
        sub.MealDays.RemoveAll(existing => existing.Date == day.Date);
        sub.MealDays.Add(day);
    }

    public static bool SameBasket(List<SubscriptionItem> first, List<SubscriptionItem> second) =>
        first.Select(item => (item.MenuItemId, item.DailyQuantity)).OrderBy(item => item.MenuItemId)
            .SequenceEqual(second.Select(item => (item.MenuItemId, item.DailyQuantity)).OrderBy(item => item.MenuItemId));
}
