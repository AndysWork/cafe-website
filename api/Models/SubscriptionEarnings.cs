namespace Cafe.Api.Models;

public sealed class SubscriptionEarnings
{
    public List<SubscriptionPaymentEarning> Payments { get; set; } = [];
    public List<SubscriptionDeliveredBasket> Deliveries { get; set; } = [];
    public decimal Revenue => Payments.Sum(payment => payment.Amount);
}

public sealed class SubscriptionPaymentEarning
{
    public string Id { get; set; } = "";
    public string OutletId { get; set; } = "";
    public string? CustomerName { get; set; }
    public string PlanName { get; set; } = "";
    public string Date { get; set; } = "";
    public decimal Amount { get; set; }
}

public sealed class SubscriptionDeliveredBasket
{
    public string SubscriptionId { get; set; } = "";
    public string OutletId { get; set; } = "";
    public string? CustomerName { get; set; }
    public string Date { get; set; } = "";
    public DateTime? DeliveredAt { get; set; }
    public List<SubscriptionDeliveredItem> Items { get; set; } = [];
}

public sealed class SubscriptionDeliveredItem
{
    public string MenuItemId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Category { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}
