using Cafe.Api.Models;
using Cafe.Api.Helpers;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public partial class MongoService
{
    public async Task<long> DeleteDineInSessionHistoryBeforeDateAsync(string outletId, DateTime keepFromDate)
    {
        if (string.IsNullOrWhiteSpace(outletId))
        {
            return 0;
        }

        var cutoff = keepFromDate.Date;
        var cleanOutletId = outletId.Trim();
        var filterBuilder = Builders<DineInSession>.Filter;
        var outletFilter = MongoDB.Bson.ObjectId.TryParse(cleanOutletId, out var outletObjectId)
            ? filterBuilder.Or(
                filterBuilder.Eq("outletId", cleanOutletId),
                filterBuilder.Eq("outletId", outletObjectId))
            : filterBuilder.Eq("outletId", cleanOutletId);

        var filter = filterBuilder.And(
            outletFilter,
            filterBuilder.Lt(s => s.CreatedAt, cutoff));

        var result = await _dineInSessions.DeleteManyAsync(filter);
        return result.DeletedCount;
    }

    public async Task<DineInSession> CreateDineInSessionAsync(DineInSession session)
    {
        session.CreatedAt = GetUtcNow();
        session.CreatedAtIsUtc = IstDateHelper.UtcTimestampMarker;
        session.UpdatedAt = GetUtcNow();
        await _dineInSessions.InsertOneAsync(session);
        return session;
    }

    public async Task<DineInSession?> GetActiveDineInSessionByTableAsync(string outletId, string tableNumber)
    {
        var activeStatuses = new[] { "active", "bill_requested" };
        var cleanTable = System.Text.RegularExpressions.Regex.Replace(tableNumber.Trim(), @"(?i)^table\s*", string.Empty).Trim();
        var tablePattern = string.IsNullOrWhiteSpace(cleanTable)
            ? System.Text.RegularExpressions.Regex.Escape(tableNumber.Trim())
            : $"^(?:Table\\s*)?{System.Text.RegularExpressions.Regex.Escape(cleanTable)}$";

        var filterBuilder = Builders<DineInSession>.Filter;
        var filters = new List<FilterDefinition<DineInSession>>
        {
            filterBuilder.Regex(s => s.TableNumber, new MongoDB.Bson.BsonRegularExpression(tablePattern, "i")),
            filterBuilder.In(s => s.Status, activeStatuses)
        };

        if (!string.IsNullOrWhiteSpace(outletId))
        {
            var cleanOutlet = outletId.Trim();
            if (MongoDB.Bson.ObjectId.TryParse(cleanOutlet, out var oId))
            {
                filters.Add(filterBuilder.Or(
                    filterBuilder.Eq("outletId", cleanOutlet),
                    filterBuilder.Eq("outletId", oId)
                ));
            }
            else
            {
                filters.Add(filterBuilder.Eq("outletId", cleanOutlet));
            }
        }

        return await _dineInSessions.Find(filterBuilder.And(filters)).SortByDescending(s => s.CreatedAt).FirstOrDefaultAsync();
    }

    public async Task<DineInSession?> GetLatestDineInSessionByTableAsync(string outletId, string tableNumber)
    {
        var cleanTable = System.Text.RegularExpressions.Regex.Replace(tableNumber.Trim(), @"(?i)^table\s*", string.Empty).Trim();
        var tablePattern = string.IsNullOrWhiteSpace(cleanTable)
            ? System.Text.RegularExpressions.Regex.Escape(tableNumber.Trim())
            : $"^(?:Table\\s*)?{System.Text.RegularExpressions.Regex.Escape(cleanTable)}$";

        var filterBuilder = Builders<DineInSession>.Filter;
        var filters = new List<FilterDefinition<DineInSession>>
        {
            filterBuilder.Regex(s => s.TableNumber, new MongoDB.Bson.BsonRegularExpression(tablePattern, "i"))
        };

        if (!string.IsNullOrWhiteSpace(outletId))
        {
            var cleanOutlet = outletId.Trim();
            if (MongoDB.Bson.ObjectId.TryParse(cleanOutlet, out var oId))
            {
                filters.Add(filterBuilder.Or(
                    filterBuilder.Eq("outletId", cleanOutlet),
                    filterBuilder.Eq("outletId", oId)
                ));
            }
            else
            {
                filters.Add(filterBuilder.Eq("outletId", cleanOutlet));
            }
        }

        return await _dineInSessions.Find(filterBuilder.And(filters)).SortByDescending(s => s.CreatedAt).FirstOrDefaultAsync();
    }

    public async Task<DineInSession?> GetDineInSessionByIdAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;
        var cleanId = sessionId.Trim();
        var filter = Builders<DineInSession>.Filter.Eq("_id", cleanId);
        if (MongoDB.Bson.ObjectId.TryParse(cleanId, out var objId))
        {
            filter = Builders<DineInSession>.Filter.Or(filter, Builders<DineInSession>.Filter.Eq("_id", objId));
        }
        return await _dineInSessions.Find(filter).FirstOrDefaultAsync();
    }

    public async Task<List<DineInSession>> GetDineInSessionsByIdsAsync(IReadOnlyCollection<string> sessionIds)
    {
        return await _dineInSessions.Find(Builders<DineInSession>.Filter.In(s => s.Id, sessionIds))
            .ToListAsync();
    }

    public async Task<List<DineInSession>> GetActiveDineInSessionsAsync(string outletId)
    {
        var activeStatuses = new[] { "active", "bill_requested" };
        var filter = Builders<DineInSession>.Filter.And(
            Builders<DineInSession>.Filter.Eq(s => s.OutletId, outletId),
            Builders<DineInSession>.Filter.In(s => s.Status, activeStatuses)
        );

        return await _dineInSessions.Find(filter).SortByDescending(s => s.CreatedAt).ToListAsync();
    }

    public async Task<bool> TryCloseCancelledDineInSessionAsync(
        string sessionId,
        DateTime expectedUpdatedAt,
        string actor)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(actor)) return false;

        var cleanId = sessionId.Trim();
        var filterBuilder = Builders<DineInSession>.Filter;
        var idFilter = filterBuilder.Eq("_id", cleanId);
        if (MongoDB.Bson.ObjectId.TryParse(cleanId, out var objId))
        {
            idFilter = filterBuilder.Or(idFilter, filterBuilder.Eq("_id", objId));
        }

        var noActivePaymentEntries = filterBuilder.Not(
            filterBuilder.ElemMatch(
                session => session.PaymentEntries,
                entry => entry.Status != "rejected"));
        var filter = filterBuilder.And(
            idFilter,
            filterBuilder.In(session => session.Status, new[] { "active", "bill_requested" }),
            filterBuilder.Eq(session => session.PaymentStatus, "unpaid"),
            filterBuilder.Eq(session => session.AmountPaid, 0),
            filterBuilder.Or(
                filterBuilder.Exists(session => session.RazorpayOrderId, false),
                filterBuilder.Eq(session => session.RazorpayOrderId, (string?)null),
                filterBuilder.Eq(session => session.RazorpayOrderId, string.Empty)),
            filterBuilder.Eq(session => session.UpdatedAt, expectedUpdatedAt),
            noActivePaymentEntries);

        var now = GetUtcNow();
        var update = Builders<DineInSession>.Update
            .Set(session => session.Status, "cancelled")
            .Set(session => session.UpdatedAt, now)
            .Push(session => session.Timeline, new DineInSessionEvent
            {
                EventType = "session_cancelled_cleanup",
                Message = "Stale table session closed because all linked order rounds were cancelled",
                Actor = actor,
                CreatedAt = now,
                CreatedAtIsUtc = IstDateHelper.UtcTimestampMarker
            });
        var result = await _dineInSessions.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }

    public async Task<List<DineInSession>> GetDineInSessionsByDateRangeAsync(
        string outletId, DateTime start, DateTime endExclusive)
    {
        var filter = Builders<DineInSession>.Filter.And(
            Builders<DineInSession>.Filter.Eq(s => s.OutletId, outletId),
            Builders<DineInSession>.Filter.Gte(s => s.CreatedAt, start),
            Builders<DineInSession>.Filter.Lt(s => s.CreatedAt, endExclusive));
        return await _dineInSessions.Find(filter).SortByDescending(s => s.CreatedAt).ToListAsync();
    }

    public async Task<bool> TryUpdateDineInOrderItemStatusAsync(
        string orderId,
        int itemIndex,
        string expectedOrderStatus,
        string expectedItemStatus,
        string newItemStatus,
        string userId)
    {
        if (itemIndex < 0) return false;
        var itemPath = $"items.{itemIndex}";
        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(order => order.Id, orderId),
            Builders<Order>.Filter.Eq(order => order.OrderType, "dine-in"),
            Builders<Order>.Filter.Eq(order => order.Status, expectedOrderStatus),
            expectedItemStatus == "pending"
                ? Builders<Order>.Filter.Or(
                    Builders<Order>.Filter.Eq($"{itemPath}.kitchenStatus", expectedItemStatus),
                    Builders<Order>.Filter.Exists($"{itemPath}.kitchenStatus", false),
                    Builders<Order>.Filter.Eq($"{itemPath}.kitchenStatus", (string?)null))
                : Builders<Order>.Filter.Eq($"{itemPath}.kitchenStatus", expectedItemStatus),
            Builders<Order>.Filter.Ne(order => order.IsDeleted, true));
        var now = GetUtcNow();
        var update = Builders<Order>.Update
            .Set($"{itemPath}.kitchenStatus", newItemStatus)
            .Set(x => x.UpdatedAt, now);
        if (newItemStatus == "ready")
        {
            update = update
                .Set($"{itemPath}.kitchenReadyAt", now)
                .Set($"{itemPath}.kitchenReadyByUserId", userId);
        }
        else if (newItemStatus == "served")
        {
            update = update
                .Set($"{itemPath}.servedAt", now)
                .Set($"{itemPath}.servedByUserId", userId);
        }

        var result = await _orders.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }

    public async Task<bool> TryCompleteDineInOrderPreparationAsync(
        string orderId,
        List<KitchenChecklistItem> checklist,
        DateTime readyAt,
        DateTime prepStartedAt,
        decimal kptMinutes)
    {
        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(order => order.Id, orderId),
            Builders<Order>.Filter.Eq(order => order.OrderType, "dine-in"),
            Builders<Order>.Filter.Eq(order => order.Status, "preparing"),
            Builders<Order>.Filter.Ne(order => order.IsDeleted, true));
        var update = Builders<Order>.Update
            .Set(order => order.Status, "ready")
            .Set(order => order.KitchenChecklist, checklist)
            .Set(order => order.KitchenReadyAt, readyAt)
            .Set(order => order.KitchenPrepStartedAt, prepStartedAt)
            .Set(order => order.KptMinutes, kptMinutes)
            .Set(order => order.UpdatedAt, readyAt);
        var result = await _orders.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }

    public async Task<List<DineInSession>> GetUserDineInSessionsAsync(string userId)
    {
        return await _dineInSessions.Find(s => s.UserId == userId).SortByDescending(s => s.CreatedAt).Limit(50).ToListAsync();
    }

    public Task<bool> UpdateDineInSessionAsync(DineInSession session) =>
        UpdateDineInSessionAsync(session, null);

    public async Task<bool> TrySetDineInTableDiscountAsync(DineInSession session, IReadOnlyCollection<Order> rounds,
        DateTime expectedSessionUpdatedAt, IReadOnlyDictionary<string, DateTime> expectedOrderUpdatedAt)
    {
        using var transaction = await _database.Client.StartSessionAsync();
        return await transaction.WithTransactionAsync(async (handle, token) =>
        {
            var now = GetUtcNow();
            session.UpdatedAt = now < expectedSessionUpdatedAt.AddMilliseconds(1)
                ? expectedSessionUpdatedAt.AddMilliseconds(1) : now;
            var sessionFilter = Builders<DineInSession>.Filter.And(
                DineInSessionVersionFilter(session, expectedSessionUpdatedAt), UnpaidDineInSessionFilter());
            var savedSession = await _dineInSessions.UpdateOneAsync(handle, sessionFilter, TableBillUpdate(session), cancellationToken: token);
            if (savedSession.MatchedCount != 1)
            {
                await handle.AbortTransactionAsync(token);
                return false;
            }
            foreach (var round in rounds.Where(round => round.Status is not ("cancelled" or "rejected")))
            {
                var version = expectedOrderUpdatedAt[round.Id!];
                round.UpdatedAt = now < version.AddMilliseconds(1) ? version.AddMilliseconds(1) : now;
                var roundBuilder = Builders<Order>.Filter;
                var idFilter = roundBuilder.Eq("_id", round.Id);
                if (MongoDB.Bson.ObjectId.TryParse(round.Id, out var objectId))
                    idFilter = roundBuilder.Or(idFilter, roundBuilder.Eq("_id", objectId));
                var filter = roundBuilder.And(idFilter, roundBuilder.Eq(order => order.UpdatedAt, version),
                    roundBuilder.Nin(order => order.Status, new[] { "cancelled", "rejected" }),
                    roundBuilder.Nin(order => order.PaymentStatus,
                        new[] { "paid", "processing", "partially_paid", "pending_cash", "pending_verification" }));
                var update = Builders<Order>.Update
                    .Set(order => order.IsStaffOrder, round.IsStaffOrder)
                    .Set(order => order.IsFamilyOrder, round.IsFamilyOrder)
                    .Set(order => order.StaffDiscountAmount, round.StaffDiscountAmount)
                    .Set(order => order.FamilyDiscountAmount, round.FamilyDiscountAmount)
                    .Set(order => order.DiscountAmount, round.DiscountAmount)
                    .Set(order => order.CouponCode, round.CouponCode)
                    .Set(order => order.LoyaltyDiscountAmount, round.LoyaltyDiscountAmount)
                    .Set(order => order.LoyaltyPointsUsed, round.LoyaltyPointsUsed)
                    .Set(order => order.Items, round.Items)
                    .Set(order => order.Total, round.Total)
                    .Set(order => order.UpdatedAt, round.UpdatedAt);
                var savedRound = await _orders.UpdateOneAsync(handle, filter, update, cancellationToken: token);
                if (savedRound.MatchedCount != 1)
                {
                    await handle.AbortTransactionAsync(token);
                    return false;
                }
            }
            return true;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority));
    }

    public async Task<bool> TryAppendDineInRoundAsync(DineInSession session, Order round, DateTime expectedSessionUpdatedAt)
    {
        using var transaction = await _database.Client.StartSessionAsync();
        return await transaction.WithTransactionAsync(async (handle, token) =>
        {
            var now = GetUtcNow();
            session.UpdatedAt = now < expectedSessionUpdatedAt.AddMilliseconds(1)
                ? expectedSessionUpdatedAt.AddMilliseconds(1) : now;
            var update = TableBillUpdate(session)
                .Set(s => s.CustomerName, session.CustomerName)
                .Set(s => s.CustomerPhone, session.CustomerPhone)
                .Set(s => s.WaiterUserId, session.WaiterUserId)
                .Set(s => s.WaiterName, session.WaiterName);
            var savedSession = await _dineInSessions.UpdateOneAsync(handle,
                DineInSessionVersionFilter(session, expectedSessionUpdatedAt), update, cancellationToken: token);
            if (savedSession.MatchedCount != 1)
            {
                await handle.AbortTransactionAsync(token);
                return false;
            }
            await _orders.InsertOneAsync(handle, round, cancellationToken: token);
            return true;
        }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority));
    }

    private static FilterDefinition<DineInSession> DineInSessionVersionFilter(DineInSession session, DateTime version)
    {
        var builder = Builders<DineInSession>.Filter;
        var idFilter = builder.Eq("_id", session.Id);
        if (MongoDB.Bson.ObjectId.TryParse(session.Id, out var objectId))
            idFilter = builder.Or(idFilter, builder.Eq("_id", objectId));
        return builder.And(idFilter, builder.Eq(s => s.UpdatedAt, version),
            builder.Eq(s => s.Status, "active"), builder.Ne(s => s.PaymentStatus, "processing"));
    }

    private static FilterDefinition<DineInSession> UnpaidDineInSessionFilter()
    {
        var builder = Builders<DineInSession>.Filter;
        return builder.And(builder.Eq(s => s.AmountPaid, 0),
            builder.Nin(s => s.PaymentStatus, new[] { "paid", "processing", "partially_paid", "pending_cash", "pending_verification" }),
            builder.Not(builder.ElemMatch(s => s.PaymentEntries,
                entry => entry.Status == "pending" || (entry.Status == "confirmed" && entry.Amount > 0))));
    }

    private static UpdateDefinition<DineInSession> TableBillUpdate(DineInSession session) =>
        Builders<DineInSession>.Update
            .Set(s => s.OrderIds, session.OrderIds)
            .Set(s => s.TableDiscountType, session.TableDiscountType)
            .Set(s => s.Subtotal, session.Subtotal)
            .Set(s => s.TaxAmount, session.TaxAmount)
            .Set(s => s.GrandTotal, session.GrandTotal)
            .Set(s => s.CouponCode, session.CouponCode)
            .Set(s => s.DiscountAmount, session.DiscountAmount)
            .Set(s => s.HappyHourEligibility, session.HappyHourEligibility)
            .Set(s => s.LoyaltyDiscountAmount, session.LoyaltyDiscountAmount)
            .Set(s => s.LoyaltyPointsUsed, session.LoyaltyPointsUsed)
            .Set(s => s.Timeline, session.Timeline)
            .Set(s => s.UpdatedAt, session.UpdatedAt);

    public async Task<bool> UpdateDineInSessionAsync(DineInSession session, DateTime? expectedUpdatedAt)
    {
        if (session == null || string.IsNullOrWhiteSpace(session.Id)) return false;
        session.UpdatedAt = GetUtcNow();
        var cleanId = session.Id.Trim();
        var filter = Builders<DineInSession>.Filter.Eq("_id", cleanId);
        if (MongoDB.Bson.ObjectId.TryParse(cleanId, out var objId))
        {
            filter = Builders<DineInSession>.Filter.Or(filter, Builders<DineInSession>.Filter.Eq("_id", objId));
        }
        if (expectedUpdatedAt.HasValue)
        {
            filter = Builders<DineInSession>.Filter.And(filter,
                Builders<DineInSession>.Filter.Eq(s => s.UpdatedAt, expectedUpdatedAt.Value),
                Builders<DineInSession>.Filter.Eq(s => s.Status, "active"),
                UnpaidDineInSessionFilter());
            if (session.UpdatedAt < expectedUpdatedAt.Value.AddMilliseconds(1))
                session.UpdatedAt = expectedUpdatedAt.Value.AddMilliseconds(1);
        }
        var result = await _dineInSessions.ReplaceOneAsync(filter, session);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryUpdateDineInSessionTotalsAsync(DineInSession session, DateTime expectedUpdatedAt, bool updatePayments = false)
    {
        if (string.IsNullOrWhiteSpace(session.Id)) return false;
        var cleanId = session.Id.Trim();
        var builder = Builders<DineInSession>.Filter;
        var idFilter = builder.Eq("_id", cleanId);
        if (MongoDB.Bson.ObjectId.TryParse(cleanId, out var objId))
            idFilter = builder.Or(idFilter, builder.Eq("_id", objId));

        var filter = builder.And(idFilter,
            builder.Eq(s => s.UpdatedAt, expectedUpdatedAt),
            builder.Ne(s => s.PaymentStatus, "processing"));
        var now = GetUtcNow();
        if (now < expectedUpdatedAt.AddMilliseconds(1)) now = expectedUpdatedAt.AddMilliseconds(1);
        var update = Builders<DineInSession>.Update
            .Set(s => s.Subtotal, session.Subtotal)
            .Set(s => s.TaxAmount, session.TaxAmount)
            .Set(s => s.DiscountAmount, session.DiscountAmount)
            .Set(s => s.CouponCode, session.CouponCode)
            .Set(s => s.TableDiscountType, session.TableDiscountType)
            .Set(s => s.HappyHourEligibility, session.HappyHourEligibility)
            .Set(s => s.LoyaltyDiscountAmount, session.LoyaltyDiscountAmount)
            .Set(s => s.LoyaltyPointsUsed, session.LoyaltyPointsUsed)
            .Set(s => s.GrandTotal, session.GrandTotal)
            .Set(s => s.UpdatedAt, now);
        if (updatePayments)
        {
            update = update
                .Set(s => s.AmountPaid, session.AmountPaid)
                .Set(s => s.PaymentMethod, session.PaymentMethod)
                .Set(s => s.UpiReference, session.UpiReference)
                .Set(s => s.PaymentEntries, session.PaymentEntries)
                .Set(s => s.Timeline, session.Timeline);
        }
        var result = await _dineInSessions.UpdateOneAsync(filter, update);
        return result.MatchedCount == 1;
    }

    public async Task<bool> TransitionDineInPaymentStatusAsync(
        string sessionId,
        IReadOnlyCollection<string> expectedStatuses,
        string newStatus)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || expectedStatuses.Count == 0) return false;

        var cleanId = sessionId.Trim();
        var idFilter = Builders<DineInSession>.Filter.Eq("_id", cleanId);
        if (MongoDB.Bson.ObjectId.TryParse(cleanId, out var objId))
        {
            idFilter = Builders<DineInSession>.Filter.Or(
                idFilter,
                Builders<DineInSession>.Filter.Eq("_id", objId));
        }

        var filter = Builders<DineInSession>.Filter.And(
            idFilter,
            Builders<DineInSession>.Filter.In(s => s.PaymentStatus, expectedStatuses));
        var update = Builders<DineInSession>.Update
            .Set(s => s.PaymentStatus, newStatus)
            .Set(s => s.UpdatedAt, GetUtcNow());
        var result = await _dineInSessions.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }
}
