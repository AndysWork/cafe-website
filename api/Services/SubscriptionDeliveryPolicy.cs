using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Cafe.Api.Models;
using static Cafe.Api.Services.SubscriptionMealPolicy;

namespace Cafe.Api.Services;

public static class SubscriptionDeliveryPolicy
{
    public static IReadOnlyList<string> TimeSlots { get; } = Array.AsReadOnly(new[]
    {
        "8:00 AM - 9:30 AM (Breakfast)",
        "12:30 PM - 2:00 PM (Lunch)",
        "3.00 PM to 4.30 PM (Pre Workout Punch)",
        "4:30 PM - 6:00 PM (Evening Snacks)",
        "7:30 PM - 9:00 PM (Dinner)"
    });

    private static readonly Regex Window = new(
        @"^\s*(\d{1,2}[:.]\d{2}\s*[AP]M)\s*(?:-|to)\s*(\d{1,2}[:.]\d{2}\s*[AP]M)(?:\s*\([^)]*\))?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static string EffectiveTimeSlot(CustomerSubscription sub, SubscriptionMealDay day) =>
        day.DeliveryTimeSlot ?? sub.DeliveryTimeSlot;

    private static DateTimeOffset Ist(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeSpan.FromHours(5.5));

    private static DateTime? Start(string? slot, DateTime date)
    {
        var match = Window.Match(slot ?? string.Empty);
        var formats = new[] { "h:mm tt", "hh:mm tt" };
        bool Time(string value, out TimeOnly time) => TimeOnly.TryParseExact(
            value.Replace('.', ':').ToUpperInvariant(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
        return match.Success && Time(match.Groups[1].Value, out var start)
            && Time(match.Groups[2].Value, out var end) && end > start
                ? date.Date.Add(start.ToTimeSpan()) : null;
    }

    public static SubscriptionDeliveryRescheduling Availability(CustomerSubscription sub, DateTime now)
    {
        var day = Schedule(sub).FirstOrDefault(day => day.Date == DateKey(now));
        var current = day == null ? sub.DeliveryTimeSlot : EffectiveTimeSlot(sub, day);
        var start = Start(current, now);
        var cutoff = start.HasValue ? Ist(start.Value.AddHours(-2)) : (DateTimeOffset?)null;
        string? reason = null;
        if (sub.Status != "active" || sub.PaymentStatus != "paid" || sub.EndDate <= now)
            reason = "Delivery changes require an active, paid, unpaused subscription.";
        else if (day == null)
            reason = "No delivery is scheduled for today.";
        else if (day.DeliveredAtUtc != null)
            reason = "Today's delivery has already been confirmed.";
        else if (cutoff == null)
            reason = "The current delivery window is invalid. Contact the cafe to correct it.";
        else if (Ist(now) > cutoff)
            reason = "Rescheduling closes two hours before the currently scheduled delivery window starts.";

        var slots = TimeSlots.Where(slot => Start(slot, now) != start)
            .Select(slot => new SubscriptionDeliverySlot(slot, Ist(Start(slot, now)!.Value)))
            .Where(slot => slot.StartsAt > Ist(now)).ToList();
        if (reason == null && slots.Count == 0)
            reason = "No other delivery windows are available later today.";
        return new(current, cutoff, reason == null ? slots : new(), reason);
    }

    public static SubscriptionDeliveryTimeChange Reschedule(CustomerSubscription sub,
        RescheduleSubscriptionDeliveryRequest request, DateTime now)
    {
        if (request.Date != DateKey(now))
            throw Invalid("Delivery can only be rescheduled within today (IST).");
        if (request.Revision != sub.Revision)
            throw new SubscriptionMealException(HttpStatusCode.Conflict, "This subscription changed. Refresh and try again.");
        var availability = Availability(sub, now);
        if (availability.UnavailableReason != null) throw Invalid(availability.UnavailableReason);
        var slot = availability.AvailableSlots.FirstOrDefault(slot => slot.TimeSlot == request.TimeSlot);
        if (slot == null) throw Invalid("Choose a different configured delivery window that starts later today.");
        var day = Meal(sub, request.Date);
        var change = new SubscriptionDeliveryTimeChange(EffectiveTimeSlot(sub, day), slot.TimeSlot, Ist(now));
        day.DeliveryTimeSlot = slot.TimeSlot;
        day.DeliveryTimeChanges.Add(change);
        SaveDay(sub, day);
        return change;
    }
}
