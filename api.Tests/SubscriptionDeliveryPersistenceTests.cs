using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class SubscriptionDeliveryPersistenceTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ReschedulingAtomicallySavesRevisionGuardedDayAlertsAndEmailsOrRejectsTheWrite(bool matches, bool emailWriteFails)
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.FromHours(5.5));
        var original = new CustomerSubscription
        {
            Id = "111111111111111111111111", UserId = "222222222222222222222222", OutletId = "333333333333333333333333",
            PlanName = "Lunch plan", CustomerName = "Customer", CustomerPhone = "12345", DeliveryAddress = "Cafe road",
            Status = "active", PaymentStatus = "paid", StartDate = now.Date, EndDate = now.Date.AddDays(7),
            DeliveryTimeSlot = "3.00 PM to 4.30 PM (Pre Workout Punch)",
            Items = new() { new() { MenuItemId = "meal", MenuItemName = "Meal", DailyQuantity = 1 } }
        };
        var stored = BsonSerializer.Deserialize<CustomerSubscription>(original.ToBson());
        var session = new Mock<IClientSessionHandle>();
        TransactionOptions? options = null;
        session.Setup(s => s.WithTransactionAsync(
                It.IsAny<Func<IClientSessionHandle, CancellationToken, Task<CustomerSubscription>>>(),
                It.IsAny<TransactionOptions>(), It.IsAny<CancellationToken>()))
            .Returns((Func<IClientSessionHandle, CancellationToken, Task<CustomerSubscription>> callback,
                TransactionOptions transactionOptions, CancellationToken token) =>
            {
                options = transactionOptions;
                return callback(session.Object, token);
            });
        var client = new Mock<IMongoClient>();
        client.Setup(c => c.StartSessionAsync(It.IsAny<ClientSessionOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(session.Object);
        var subscriptions = new Mock<IMongoCollection<CustomerSubscription>>();
        subscriptions.Setup(c => c.FindAsync(session.Object, It.IsAny<FilterDefinition<CustomerSubscription>>(),
                It.IsAny<FindOptions<CustomerSubscription, CustomerSubscription>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(stored.Revision == 0 ? new[] { BsonSerializer.Deserialize<CustomerSubscription>(stored.ToBson()) } : []));
        FilterDefinition<CustomerSubscription>? savedFilter = null;
        subscriptions.Setup(c => c.ReplaceOneAsync(session.Object, It.IsAny<FilterDefinition<CustomerSubscription>>(),
                It.IsAny<CustomerSubscription>(), It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, FilterDefinition<CustomerSubscription>, CustomerSubscription, ReplaceOptions, CancellationToken>(
                (_, filter, replacement, _, _) =>
                {
                    savedFilter = filter;
                    if (matches) stored = BsonSerializer.Deserialize<CustomerSubscription>(replacement.ToBson());
                })
            .ReturnsAsync(new ReplaceOneResult.Acknowledged(matches ? 1 : 0, matches ? 1 : 0, null));
        var users = new Mock<IMongoCollection<User>>();
        users.Setup(c => c.FindAsync(session.Object, It.IsAny<FilterDefinition<User>>(),
                It.IsAny<FindOptions<User, User>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(new[]
            {
                new User { Id = "444444444444444444444444", Email = "admin@example.test", FirstName = "Admin", Role = "admin" },
                new User { Id = "555555555555555555555555", Email = "second@example.test", Roles = new() { "admin" } },
                new User { Id = "666666666666666666666666", Email = "", Role = "admin" }
            }));
        var notifications = new Mock<IMongoCollection<AppNotification>>();
        var alerts = new List<AppNotification>();
        notifications.Setup(c => c.InsertManyAsync(session.Object, It.IsAny<IEnumerable<AppNotification>>(),
                It.IsAny<InsertManyOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, IEnumerable<AppNotification>, InsertManyOptions, CancellationToken>(
                (_, values, _, _) => alerts.AddRange(values))
            .Returns(Task.CompletedTask);
        var outbox = new Mock<IMongoCollection<OutboxMessage>>();
        var emails = new List<OutboxMessage>();
        outbox.Setup(c => c.InsertManyAsync(session.Object, It.IsAny<IEnumerable<OutboxMessage>>(),
                It.IsAny<InsertManyOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, IEnumerable<OutboxMessage>, InsertManyOptions, CancellationToken>(
                (_, values, _, _) => emails.AddRange(values))
            .Returns(emailWriteFails ? Task.FromException(new InvalidOperationException("Outbox unavailable")) : Task.CompletedTask);
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.GetCollection<OutboxMessage>("OutboxMessages", null)).Returns(outbox.Object);
        var mongo = (MongoService)RuntimeHelpers.GetUninitializedObject(typeof(MongoService));
        foreach (var (field, value) in new (string, object)[]
        {
            ("_client", client.Object), ("_database", database.Object), ("_customerSubscriptions", subscriptions.Object),
            ("_users", users.Object), ("_notifications", notifications.Object),
            ("_logger", NullLogger<MongoService>.Instance), ("_subscriptionDeliveryClock", new FixedClock(now))
        })
            typeof(MongoService).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(mongo, value);
        var request = new RescheduleSubscriptionDeliveryRequest { Date = "2026-12-06", TimeSlot = "7:30 PM - 9:00 PM (Dinner)", Revision = 0 };

        if (!matches)
        {
            var error = await Assert.ThrowsAsync<SubscriptionMealException>(() => mongo.RescheduleSubscriptionDeliveryAsync(original, request));
            Assert.Equal(HttpStatusCode.Conflict, error.Status);
            Assert.Empty(alerts);
            Assert.Empty(emails);
        }
        else if (emailWriteFails)
            await Assert.ThrowsAsync<InvalidOperationException>(() => mongo.RescheduleSubscriptionDeliveryAsync(original, request));
        else
        {
            var result = await mongo.RescheduleSubscriptionDeliveryAsync(original, request);
            Assert.Equal(1, result.Revision);
            var day = Assert.Single(result.MealDays);
            Assert.Equal(request.TimeSlot, day.DeliveryTimeSlot);
            Assert.Equal(original.DeliveryTimeSlot, Assert.Single(day.DeliveryTimeChanges).PreviousTimeSlot);
            Assert.Equal(original.DeliveryTimeSlot, result.DeliveryTimeSlot);
            Assert.Equal(3, alerts.Count);
            Assert.All(alerts, alert =>
            {
                Assert.Equal("/admin/subscriptions", alert.ActionUrl);
                Assert.Equal(original.Id, alert.Data!["subscriptionId"]);
                Assert.Equal(original.OutletId, alert.Data["outletId"]);
                Assert.Equal(now.UtcDateTime, alert.CreatedAt);
                Assert.True(alert.CreatedAtIsUtc);
                Assert.Contains("Pre Workout Punch", alert.Message);
                Assert.Contains("Dinner", alert.Message);
            });
            Assert.Equal(2, emails.Count);
            Assert.All(emails, email =>
            {
                Assert.Equal("SubscriptionDeliveryEmailAdmin", email.EventType);
                Assert.Equal(original.Id, email.AggregateId);
                Assert.Equal("pending", email.Status);
                var payload = JsonSerializer.Deserialize<SubscriptionDeliveryEmailPayload>(email.Payload)!;
                Assert.Contains("Customer", payload.Content);
                Assert.Contains("2026-12-06", payload.Content);
                Assert.Contains("Dinner", payload.Content);
            });
            await Assert.ThrowsAsync<SubscriptionMealException>(() => mongo.RescheduleSubscriptionDeliveryAsync(original, request));
            Assert.Equal(3, alerts.Count);
            Assert.Equal(2, emails.Count);
        }
        Assert.Equal(ReadConcern.Snapshot, options!.ReadConcern);
        Assert.Equal(WriteConcern.WMajority, options.WriteConcern);
        var registry = BsonSerializer.SerializerRegistry;
        var guards = savedFilter!.Render(new RenderArgs<CustomerSubscription>(registry.GetSerializer<CustomerSubscription>(), registry)).ToJson();
        Assert.Contains("\"revision\" : 0", guards);
        Assert.Contains("\"$exists\" : false", guards);
        Assert.Contains(original.UserId, guards);
        Assert.Contains(original.OutletId, guards);
        Assert.Empty(original.MealDays);
    }

    private static IAsyncCursor<T> Cursor<T>(IEnumerable<T> values)
    {
        var cursor = new Mock<IAsyncCursor<T>>();
        cursor.SetupGet(c => c.Current).Returns(values);
        cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
        return cursor.Object;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }
}
