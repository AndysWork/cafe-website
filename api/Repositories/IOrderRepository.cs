using Cafe.Api.Models;

namespace Cafe.Api.Repositories;

public interface IOrderRepository
{
    Task<Order> CreateOrderAsync(Order order);
    Task<bool> HasUsedWelcomeCouponAsync(string userId);
    Task<List<Order>> GetUserOrdersAsync(string userId, int? page = null, int? pageSize = null);
    Task<long> GetUserOrdersCountAsync(string userId);
    Task<List<Order>> GetAllOrdersAsync(string? outletId = null, int? page = null, int? pageSize = null, DateTime? startDate = null, DateTime? endExclusive = null);
    Task<List<Order>> GetDashboardOrdersAsync(string outletId, DateTime startDate, DateTime endExclusive, int page, int pageSize);
    Task<long> GetAllOrdersCountAsync(string? outletId = null, DateTime? startDate = null, DateTime? endExclusive = null);
    Task<Order?> GetOrderByIdAsync(string orderId);
    Task<List<Order>> GetOrdersByIdsAsync(IReadOnlyCollection<string> orderIds);
    Task<bool> UpdateOrderStatusAsync(string orderId, string status);
    Task<bool> TryUpdateOrderStatusAsync(string orderId, IReadOnlyCollection<string> expectedStatuses, string status);
    Task<string> GetNextDineInKotNumberAsync(string outletId);
    Task<bool> TryReviewQrDineInOrderAsync(string orderId, string outletId, string decision, string userId, string? reason, string? kotNumber);
    Task<bool> TryEditPendingQrDineInOrderAsync(Order order);
    Task<bool> TryQueueDineInKotReprintAsync(string orderId, string outletId, string userId);
    Task<bool> TryCancelDineInKotAsync(string orderId, string outletId, IReadOnlyCollection<string> expectedStatuses, string userId, string reason);
    Task<bool> UpdateOrderAsync(Order order);
    Task<bool> UpdatePaymentStatusAsync(string orderId, string paymentStatus);
    Task<bool> UpdateReceiptImageUrlAsync(string orderId, string? receiptImageUrl);
    Task<bool> DeleteOrderAsync(string orderId);
    Task<long> DeleteOrderHistoryBeforeDateAsync(string outletId, DateTime keepFromDate);

    // Kitchen Display
    Task<List<Order>> GetOrdersByStatusAsync(string[] statuses, string? outletId = null);

    // Reviews
    Task<CustomerReview> CreateReviewAsync(CustomerReview review);
    Task<CustomerReview?> GetReviewByOrderIdAsync(string orderId);
    Task<List<CustomerReview>> GetReviewsByUserIdAsync(string userId);
    Task<List<CustomerReview>> GetAllReviewsAsync(string? outletId = null, int page = 1, int pageSize = 50);
    Task<double> GetAverageRatingAsync(string? outletId = null);

    // Order issues
    Task<OrderIssue> CreateOrderIssueAsync(OrderIssue issue);
    Task<List<OrderIssue>> GetOrderIssuesAsync(string orderId);
    Task<bool> UpdateOrderIssueStatusAsync(string orderId, string issueId, string status, string? resolutionNotes = null, bool refundProcessed = false);

    // Dine-In Table Sessions
    Task<DineInSession> CreateDineInSessionAsync(DineInSession session);
    Task<DineInSession?> GetActiveDineInSessionByTableAsync(string outletId, string tableNumber);
    Task<DineInSession?> GetLatestDineInSessionByTableAsync(string outletId, string tableNumber);
    Task<DineInSession?> GetDineInSessionByIdAsync(string sessionId);
    Task<List<DineInSession>> GetDineInSessionsByIdsAsync(IReadOnlyCollection<string> sessionIds);
    Task<List<DineInSession>> GetActiveDineInSessionsAsync(string outletId);
    Task<bool> TryCloseCancelledDineInSessionAsync(string sessionId, DateTime expectedUpdatedAt, string actor);
    Task<List<DineInSession>> GetDineInSessionsByDateRangeAsync(string outletId, DateTime start, DateTime endExclusive);
    Task<List<DineInSession>> GetUserDineInSessionsAsync(string userId);
    Task<bool> UpdateDineInSessionAsync(DineInSession session);
    Task<bool> UpdateDineInSessionAsync(DineInSession session, DateTime? expectedUpdatedAt);
    Task<bool> TrySetDineInTableDiscountAsync(DineInSession session, IReadOnlyCollection<Order> rounds,
        DateTime expectedSessionUpdatedAt, IReadOnlyDictionary<string, DateTime> expectedOrderUpdatedAt);
    Task<bool> TryAppendDineInRoundAsync(DineInSession session, Order round, DateTime expectedSessionUpdatedAt);
    Task<bool> TryUpdateDineInSessionTotalsAsync(DineInSession session, DateTime expectedUpdatedAt, bool updatePayments = false);
    Task<bool> TransitionDineInPaymentStatusAsync(string sessionId, IReadOnlyCollection<string> expectedStatuses, string newStatus);
}
