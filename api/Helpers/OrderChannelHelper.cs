using Cafe.Api.Models;

namespace Cafe.Api.Helpers;

public static class OrderChannelHelper
{
    public static bool IsWebOrder(Order order)
    {
        if (string.Equals(order.OrderSource, "phone", StringComparison.OrdinalIgnoreCase)) return false;
        var channel = order.Channel?.Trim();
        return !string.IsNullOrWhiteSpace(channel)
            ? string.Equals(channel, "web", StringComparison.OrdinalIgnoreCase)
            : !string.Equals(order.OrderType, "dine-in", StringComparison.OrdinalIgnoreCase);
    }
}
