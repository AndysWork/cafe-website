namespace Cafe.Api.Models;

/// <summary>Operational overview of a purchased subscriber's actual delivery journey.</summary>
public sealed record SubscriptionJourneySummary(string SubscriptionId, string? CustomerName, string? CustomerPhone,
    string PlanName, string Status, int DeliveredCount, int ScheduledCount, int FeedbackCount,
    decimal? AverageMealRating, int RescheduleCount, int PausesUsed, int SwapsUsed, int NextWeekChangedDays);

/// <summary>Paginated current paid subscribers for the selected outlet.</summary>
public sealed record SubscriptionJourneyPage(List<SubscriptionJourneySummary> Subscribers, long Total, int Page, int PageSize);

/// <summary>One item in the subscriber's purchased or changed meal basket.</summary>
public sealed record SubscriptionJourneyItem(string MenuItemId, string Name, int Quantity);

/// <summary>A recorded meal swap or customization, without exposing pricing internals.</summary>
public sealed record SubscriptionJourneyBasketChange(string Kind, DateTimeOffset ChangedAt,
    List<SubscriptionJourneyItem> PreviousItems, List<SubscriptionJourneyItem> Items);

/// <summary>A scheduled, confirmed or pause-skipped meal with its saved feedback and changes.</summary>
public sealed record SubscriptionJourneyDay(string Date, List<SubscriptionJourneyItem> Items, string TimeSlot,
    DateTimeOffset? DeliveredAt, bool Paused, int? Rating, List<string> FeedbackTags, string? Feedback,
    List<SubscriptionDeliveryTimeChange> DeliveryTimeChanges, List<SubscriptionJourneyBasketChange> BasketChanges,
    bool LegacyBasketChange);

/// <summary>Read-only subscriber journey, including known pause history and next-week meals.</summary>
public sealed record SubscriptionJourney(SubscriptionJourneySummary Summary, string Today, string NextWeekStart,
    string StartDate, string EndDate, string UsualTimeSlot, string? Address, List<string> DeliveryDays,
    List<SubscriptionJourneyDay> Days, List<SubscriptionWeekRating> WeeklyRatings, List<string> SwapWeeks,
    List<DateTimeOffset> PauseStarts, DateTimeOffset? PauseEndsAt, int TotalDaysPaused, int PausesRemaining);
