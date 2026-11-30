using Cafe.Api.Models;

namespace Cafe.Api.Helpers;

public static class OrderDiscountPolicy
{
    public static decimal CouponEligibleSubtotal(IEnumerable<Order> orders) => orders
        .Where(order => !order.IsStaffOrder && !order.IsFamilyOrder
            && !string.Equals(order.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.Status, "rejected", StringComparison.OrdinalIgnoreCase))
        .Sum(order => order.Subtotal);

    public static void Apply(Order order)
    {
        if (order.IsStaffOrder && order.IsFamilyOrder)
            throw new InvalidOperationException("An order cannot be both a Staff Order and a Family Order.");
        if (!order.IsStaffOrder && !order.IsFamilyOrder) return;

        var gross = Math.Max(0, order.Subtotal + order.Tax + order.PlatformCharge
            + order.DeliveryFee + order.PackagingCharge);
        order.StaffDiscountAmount = order.IsStaffOrder
            ? Math.Round(gross * 0.20m, 2, MidpointRounding.AwayFromZero) : 0;
        order.FamilyDiscountAmount = order.IsFamilyOrder
            ? Math.Round(gross * 0.30m, 2, MidpointRounding.AwayFromZero) : 0;
        // Labelled discounts are included in DiscountAmount, not additional deductions.
        order.DiscountAmount = order.StaffDiscountAmount + order.FamilyDiscountAmount;
        order.CouponCode = null;
        order.LoyaltyPointsUsed = 0;
        order.LoyaltyDiscountAmount = 0;
        order.Total = Math.Round(gross - order.DiscountAmount, 2, MidpointRounding.AwayFromZero);
    }
}
