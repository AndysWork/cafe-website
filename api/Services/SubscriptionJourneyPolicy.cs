using Cafe.Api.Helpers;
using Cafe.Api.Models;
using static Cafe.Api.Services.SubscriptionMealPolicy;

namespace Cafe.Api.Services;

public static class SubscriptionJourneyPolicy
{
    private static List<SubscriptionMealDay> Days(CustomerSubscription sub) =>
        Schedule(sub).Concat(sub.MealDays)
            .Concat(sub.MealPausedDates.Select(date => new SubscriptionMealDay { Date = date, Items = BaseItems(sub, ParseDate(date)) }))
            .GroupBy(day => day.Date).Select(group => sub.MealDays.FirstOrDefault(day => day.Date == group.Key) ?? group.First())
            .OrderBy(day => day.Date).ToList();

    public static SubscriptionJourneySummary Summary(CustomerSubscription sub, DateTime now)
    {
        var days = Days(sub);
        var delivered = days.Where(day => day.DeliveredAtUtc != null).ToList();
        var ratings = delivered.Where(day => day.Rating.HasValue).Select(day => (decimal)day.Rating!.Value).ToList();
        var nextWeek = WeekStart(now).AddDays(7);
        return new(sub.Id!, sub.CustomerName, sub.CustomerPhone, sub.PlanName, sub.Status,
            delivered.Count, days.Count(day => !sub.MealPausedDates.Contains(day.Date) || day.DeliveredAtUtc != null),
            delivered.Count(day => day.Rating.HasValue || day.FeedbackTags.Count > 0 || !string.IsNullOrWhiteSpace(day.Feedback)),
            ratings.Count == 0 ? null : decimal.Round(ratings.Average(), 2),
            days.Sum(day => day.DeliveryTimeChanges.Count), SubscriptionPausePolicy.PausesUsed(sub),
            sub.MealSwapWeeks.Distinct().Count(), days.Count(day => ParseDate(day.Date) >= nextWeek
                && ParseDate(day.Date) < nextWeek.AddDays(7) && !sub.MealPausedDates.Contains(day.Date)
                && (day.BasketChanges.Any(change => change.Kind == "customize") || LegacyChange(sub, day))));
    }

    private static bool LegacyChange(CustomerSubscription sub, SubscriptionMealDay day) =>
        day.BasketChanges.Count == 0 && !SameBasket(day.Items, BaseItems(sub, ParseDate(day.Date)));

    private static List<SubscriptionJourneyItem> Items(List<SubscriptionItem> items) =>
        items.Select(item => new SubscriptionJourneyItem(item.MenuItemId, item.MenuItemName, item.DailyQuantity)).ToList();

    public static SubscriptionJourney Journey(CustomerSubscription sub, DateTime now) =>
        new(Summary(sub, now), DateKey(now), DateKey(WeekStart(now).AddDays(7)),
            DateKey(sub.StartDate), DateKey(sub.EndDate), sub.DeliveryTimeSlot, sub.DeliveryAddress,
            new(sub.DeliveryDays), Days(sub).Select(day => new SubscriptionJourneyDay(day.Date, Items(day.Items),
                SubscriptionDeliveryPolicy.EffectiveTimeSlot(sub, day),
                day.DeliveredAtUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(day.DeliveredAtUtc.Value, DateTimeKind.Utc)) : null,
                sub.MealPausedDates.Contains(day.Date) && day.DeliveredAtUtc == null,
                day.DeliveredAtUtc.HasValue ? day.Rating : null,
                day.DeliveredAtUtc.HasValue ? new(day.FeedbackTags) : new(),
                day.DeliveredAtUtc.HasValue ? day.Feedback : null,
                new(day.DeliveryTimeChanges), day.BasketChanges.Select(change => new SubscriptionJourneyBasketChange(
                    change.Kind, change.ChangedAt, Items(change.PreviousItems), Items(change.Items))).ToList(),
                LegacyChange(sub, day))).ToList(),
            sub.WeekRatings.OrderByDescending(rating => rating.WeekStart).ToList(),
            sub.MealSwapWeeks.Distinct().OrderByDescending(week => week).ToList(),
            sub.PauseStartsUtc.Concat(sub.Status == "paused"
                    ? new[] { IstDateHelper.IstWallTimeToUtc(SubscriptionPausePolicy.PauseStartedAt(sub)) } : Array.Empty<DateTime>())
                .Distinct().OrderByDescending(start => start)
                .Select(start => new DateTimeOffset(DateTime.SpecifyKind(start, DateTimeKind.Utc))).ToList(),
            sub.Status == "paused" ? new DateTimeOffset(IstDateHelper.IstWallTimeToUtc(SubscriptionPausePolicy.ResumeAt(sub))) : null,
            sub.TotalDaysPaused, sub.PausesRemaining);
}
