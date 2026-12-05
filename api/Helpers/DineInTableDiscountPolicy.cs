using Cafe.Api.Models;

namespace Cafe.Api.Helpers;

public static class DineInTableDiscountPolicy
{
    public static bool IsValid(string? type) => type is "none" or "staff" or "family" or "happy10";

    public static string? GetChangeBlockReason(DineInSession session)
    {
        if (session.Status != "active")
            return "Reopen ordering before changing the table discount.";
        if (session.AmountPaid > 0 || session.PaymentStatus is "paid" or "processing" or "partially_paid"
            or "pending_cash" or "pending_verification"
            || (session.PaymentEntries ?? new()).Any(entry => entry.Status == "pending"
                || (entry.Status == "confirmed" && entry.Amount > 0)))
            return "Resolve existing table payments before changing its discount.";
        return null;
    }

    public static void ApplyRound(Order order, string type)
    {
        if (!IsValid(type)) throw new InvalidOperationException("Invalid table discount.");
        order.IsStaffOrder = type == "staff";
        order.IsFamilyOrder = type == "family";
        order.StaffDiscountAmount = 0;
        order.FamilyDiscountAmount = 0;
        order.DiscountAmount = 0;
        order.LoyaltyDiscountAmount = 0;
        order.LoyaltyPointsUsed = 0;
        order.CouponCode = null;
        order.Total = Math.Round(order.Subtotal + order.Tax + order.PlatformCharge
            + order.DeliveryFee + order.PackagingCharge, 2);
        OrderDiscountPolicy.Apply(order);
    }

    public static void Apply(DineInSession session, IReadOnlyCollection<Order> rounds, string type)
    {
        if (!IsValid(type)) throw new InvalidOperationException("Invalid table discount.");
        foreach (var round in rounds.Where(round => round.Status is not ("cancelled" or "rejected")))
            ApplyRound(round, type);
        session.TableDiscountType = type;
        session.CouponCode = type == "happy10" ? HappyHourCouponPolicy.Code : null;
        session.DiscountAmount = 0;
        session.LoyaltyPointsUsed = 0;
        session.LoyaltyDiscountAmount = 0;
        session.HappyHourEligibility = type == "happy10" ? new Dictionary<string, bool>() : null;
        if (type == "happy10")
            foreach (var round in rounds.Where(round => round.Status is not ("cancelled" or "rejected")))
                foreach (var item in round.Items)
                    session.HappyHourEligibility![HappyHourCouponPolicy.DineInEligibilityKey(round, item)] =
                        item.HappyHourEligible ?? throw new InvalidOperationException("Happy-hour eligibility is missing.");
        DineInBillTotals.Apply(session, rounds);
    }
}
