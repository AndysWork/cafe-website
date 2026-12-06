using System.Reflection;
using System.Text.Json;
using Cafe.Api.Functions;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class OutboxEmailTests
{
    [Fact]
    public async Task OutboxSchedulesRetryRatherThanCompletingFailedEmail()
    {
        var message = new OutboxMessage
        {
            Id = "111111111111111111111111",
            EventType = "StatusUpdateEmail",
            Payload = JsonSerializer.Serialize(new OutboxProcessorFunction.StatusUpdateEmailPayload(
                "test@example.test", "Customer", "order", "confirmed")),
            Status = "pending",
            MaxRetries = 5
        };
        var updates = new List<BsonDocument>();
        var collection = new Mock<IMongoCollection<OutboxMessage>> { DefaultValue = DefaultValue.Mock };
        collection.Setup(value => value.FindAsync(It.IsAny<FilterDefinition<OutboxMessage>>(),
                It.IsAny<FindOptions<OutboxMessage, OutboxMessage>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                var cursor = new Mock<IAsyncCursor<OutboxMessage>>();
                cursor.SetupGet(value => value.Current).Returns(new[] { message });
                cursor.SetupSequence(value => value.MoveNextAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(true).ReturnsAsync(false);
                return Task.FromResult(cursor.Object);
            });
        collection.Setup(value => value.UpdateOneAsync(It.IsAny<FilterDefinition<OutboxMessage>>(),
                It.IsAny<UpdateDefinition<OutboxMessage>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<OutboxMessage>, UpdateDefinition<OutboxMessage>, UpdateOptions, CancellationToken>(
                (_, update, _, _) =>
                {
                    var registry = BsonSerializer.SerializerRegistry;
                    updates.Add(update.Render(new RenderArgs<OutboxMessage>(registry.GetSerializer<OutboxMessage>(), registry)).AsBsonDocument);
                })
            .ReturnsAsync(new UpdateResult.Acknowledged(1, 1, null));
        var database = new Mock<IMongoDatabase>();
        database.Setup(value => value.GetCollection<OutboxMessage>("OutboxMessages", null)).Returns(collection.Object);
        var outbox = new OutboxService(database.Object, NullLogger<OutboxService>.Instance);
        var email = new Mock<IEmailService>();
        email.Setup(service => service.SendOrderStatusUpdateEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(false);
        var processor = new OutboxProcessorFunction(outbox, null!, email.Object, null!, null!, null!, null!, null!,
            null!, null!, null!, null!, null!, NullLogger<OutboxProcessorFunction>.Instance);
        var lastRun = typeof(OutboxProcessorFunction).GetField("_lastProcessedAtUtc", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousRun = lastRun.GetValue(null);
        try
        {
            lastRun.SetValue(null, DateTime.MinValue);
            await processor.Run(new TimerInfo());
        }
        finally
        {
            lastRun.SetValue(null, previousRun);
        }

        Assert.Equal(2, updates.Count);
        Assert.Equal("processing", updates[0]["$set"]["status"].AsString);
        Assert.Equal("failed", updates[1]["$set"]["status"].AsString);
        Assert.Equal(1, updates[1]["$inc"]["retryCount"].AsInt32);
        Assert.True(updates[1]["$set"]["nextRetryAt"].IsValidDateTime);
    }

    [Theory]
    [InlineData("OrderEmailCustomer")]
    [InlineData("OrderEmailAdmin")]
    [InlineData("StatusUpdateEmail")]
    public async Task FailedEmailDeliveryThrowsForOutboxRetry(string eventType)
    {
        var email = new Mock<IEmailService>();
        email.Setup(service => service.SendOrderConfirmationEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<List<OrderItem>>()))
            .ReturnsAsync(false);
        email.Setup(service => service.SendOrderStatusUpdateEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(false);
        var processor = new OutboxProcessorFunction(null!, null!, email.Object, null!, null!, null!, null!, null!,
            null!, null!, null!, null!, null!, NullLogger<OutboxProcessorFunction>.Instance);
        var method = typeof(OutboxProcessorFunction).GetMethod("ProcessMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var payload = eventType == "StatusUpdateEmail"
            ? JsonSerializer.Serialize(new OutboxProcessorFunction.StatusUpdateEmailPayload("test@example.test", "Customer", "order", "confirmed"))
            : JsonSerializer.Serialize(new OutboxProcessorFunction.OrderEmailPayload("test@example.test", "Customer", "order", 100, "[]"));
        var message = new OutboxMessage { EventType = eventType, Payload = payload };

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await (Task)method.Invoke(processor, new object[] { message })!);
    }

    [Fact]
    public async Task SuccessfulEmailDeliveryCompletesNormally()
    {
        var email = new Mock<IEmailService>();
        email.Setup(service => service.SendOrderConfirmationEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<List<OrderItem>>()))
            .ReturnsAsync(true);
        var processor = new OutboxProcessorFunction(null!, null!, email.Object, null!, null!, null!, null!, null!,
            null!, null!, null!, null!, null!, NullLogger<OutboxProcessorFunction>.Instance);
        var method = typeof(OutboxProcessorFunction).GetMethod("ProcessMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var payload = JsonSerializer.Serialize(new OutboxProcessorFunction.OrderEmailPayload("test@example.test", "Customer", "order", 100, "[]"));

        await (Task)method.Invoke(processor, new object[] { new OutboxMessage { EventType = "OrderEmailCustomer", Payload = payload } })!;
        email.Verify(service => service.SendOrderConfirmationEmailAsync(
            "test@example.test", "Customer", "order", 100, It.IsAny<List<OrderItem>>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubscriptionDeliveryEmailsUseOperationalMessagesAndFailuresTriggerRetry(bool sent)
    {
        var email = new Mock<IEmailService>();
        email.Setup(service => service.SendMessageEmailAsync("admin@example.test", "Admin", "Delivery changed", "Lunch to dinner"))
            .ReturnsAsync(sent);
        var processor = new OutboxProcessorFunction(null!, null!, email.Object, null!, null!, null!, null!, null!,
            null!, null!, null!, null!, null!, NullLogger<OutboxProcessorFunction>.Instance);
        var method = typeof(OutboxProcessorFunction).GetMethod("ProcessMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var message = new OutboxMessage
        {
            EventType = "SubscriptionDeliveryEmailAdmin",
            Payload = JsonSerializer.Serialize(new SubscriptionDeliveryEmailPayload("admin@example.test", "Admin", "Delivery changed", "Lunch to dinner"))
        };
        var delivery = (Task)method.Invoke(processor, new object[] { message })!;
        if (sent) await delivery;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => delivery);
        email.Verify(service => service.SendMessageEmailAsync("admin@example.test", "Admin", "Delivery changed", "Lunch to dinner"), Times.Once);
    }
}
