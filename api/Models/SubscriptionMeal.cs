using System.ComponentModel.DataAnnotations;

namespace Cafe.Api.Models;

public sealed class SubscriptionMealDay
{
    public string Date { get; set; } = string.Empty;
    public List<SubscriptionItem> Items { get; set; } = new();
    public DateTime? DeliveredAtUtc { get; set; }
    public string? DeliveredBy { get; set; }
    public string? DeliveryTimeSlot { get; set; }
    public List<SubscriptionDeliveryTimeChange> DeliveryTimeChanges { get; set; } = new();
    public List<SubscriptionBasketChange> BasketChanges { get; set; } = new();
    public SubscriptionMealNutrition? Nutrition { get; set; }
    public int? Rating { get; set; }
    public List<string> FeedbackTags { get; set; } = new();
    public string? Feedback { get; set; }
}

public sealed record SubscriptionMealNutrition(decimal? Calories, decimal? ProteinGrams,
    decimal? CarbohydratesGrams, decimal? FatGrams, decimal? FibreGrams);

public sealed record SubscriptionWeekRating(string WeekStart, int Rating);

/// <summary>Records an explicit swap or customization with the previous and resulting basket.</summary>
public sealed record SubscriptionBasketChange(string Kind, DateTimeOffset ChangedAt,
    List<SubscriptionItem> PreviousItems, List<SubscriptionItem> Items);

/// <summary>Changes only today's delivery window using the displayed subscription revision.</summary>
public sealed record RescheduleSubscriptionDeliveryRequest
{
    [Required] public string Date { get; init; } = string.Empty;
    [Required, StringLength(100)] public string TimeSlot { get; init; } = string.Empty;
    [Range(0, int.MaxValue)] public int Revision { get; init; }
}

/// <summary>Records a customer's delivery timing change for one scheduled day.</summary>
public sealed record SubscriptionDeliveryTimeChange(string PreviousTimeSlot, string TimeSlot, DateTimeOffset ChangedAt);

/// <summary>A configured delivery window that has not yet started today.</summary>
public sealed record SubscriptionDeliverySlot(string TimeSlot, DateTimeOffset StartsAt);

/// <summary>Today's effective delivery window, rescheduling deadline and available alternatives.</summary>
public sealed record SubscriptionDeliveryRescheduling(string? CurrentTimeSlot, DateTimeOffset? CutoffAt,
    List<SubscriptionDeliverySlot> AvailableSlots, string? UnavailableReason);

public sealed record SubscriptionDeliveryEmailPayload(string Email, string Username, string Subject, string Content);

/// <summary>Replaces one scheduled basket item using an item already purchased.</summary>
public sealed record SwapSubscriptionMealRequest
{
    [Required] public string Date { get; init; } = string.Empty;
    [Required] public string FromMenuItemId { get; init; } = string.Empty;
    [Required] public string ToMenuItemId { get; init; } = string.Empty;
}

/// <summary>Rearranges next week's purchased meals without changing weekly quantities.</summary>
public sealed record CustomizeSubscriptionWeekRequest
{
    [Required] public List<SubscriptionMealSelection> Days { get; init; } = new();
}

public sealed record SubscriptionMealSelection(string Date, List<string> MenuItemIds);

/// <summary>Staff confirms delivery of today's scheduled basket.</summary>
public sealed record ConfirmSubscriptionMealRequest
{
    [Required] public string Date { get; init; } = string.Empty;
    [Range(0, int.MaxValue)] public int Revision { get; init; }
}

/// <summary>Customer feedback about a staff-confirmed meal delivery.</summary>
public sealed record SubscriptionMealFeedbackRequest
{
    [Required] public string Date { get; init; } = string.Empty;
    [Range(1, 5)] public int Rating { get; init; }
    public List<string> Tags { get; init; } = new();
    [StringLength(500)] public string? Comment { get; init; }
}

/// <summary>Customer's rating of delivered meals during the current IST week.</summary>
public sealed record RateSubscriptionWeekRequest
{
    [Required] public string WeekStart { get; init; } = string.Empty;
    [Range(1, 5)] public int Rating { get; init; }
}

/// <summary>Customer meal schedule with saved recipe estimates and actual delivery confirmations.</summary>
public sealed record SubscriptionMealDashboard(string Today, string WeekStart, string NextWeekStart,
    int SwapsRemaining, List<SubscriptionMealDay> Meals, int? WeeklyRating, int Revision,
    SubscriptionDeliveryRescheduling? DeliveryRescheduling = null);

/// <summary>Today's subscription basket requiring confirmation by an outlet administrator or manager.</summary>
public sealed record SubscriptionMealDelivery(string SubscriptionId, string PlanName, string? CustomerName,
    string? CustomerPhone, string? Address, string? TimeSlot, string Status, int Revision, SubscriptionMealDay Meal);
