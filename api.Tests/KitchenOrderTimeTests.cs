using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure.Core.Serialization;
using Cafe.Api.Functions;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

[Collection("Auth environment")]
public class KitchenOrderTimeTests
{
    [Fact]
    public async Task KitchenOrdersExposeTheSelectedVariantForEachItem()
    {
        var previous = Environment.GetEnvironmentVariable("Jwt__Secret");
        AuthService auth;
        try
        {
            Environment.SetEnvironmentVariable("Jwt__Secret", new string('a', 64));
            auth = new AuthService();
        }
        finally { Environment.SetEnvironmentVariable("Jwt__Secret", previous); }

        var order = new Order
        {
            Id = "order-1", Status = "preparing", OrderType = "dine-in",
            Items = new()
            {
                new() { Name = "Chai", Quantity = 2, SelectedVariantName = "Large" },
                new() { Name = "Chai", Quantity = 1, SelectedVariantName = "Small" },
                new() { Name = "Toast", Quantity = 1 }
            }
        };
        var cursor = new Mock<IAsyncCursor<Order>>();
        cursor.SetupGet(value => value.Current).Returns(new[] { order });
        cursor.SetupSequence(value => value.MoveNextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true).ReturnsAsync(false);
        var collection = new Mock<IMongoCollection<Order>>();
        collection.Setup(value => value.FindAsync(It.IsAny<FilterDefinition<Order>>(),
                It.IsAny<FindOptions<Order, Order>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(cursor.Object);
        var mongo = (MongoService)RuntimeHelpers.GetUninitializedObject(typeof(MongoService));
        typeof(MongoService).GetField("_orders", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(mongo, collection.Object);
        var database = Mock.Of<IMongoDatabase>();
        var function = new KitchenDisplayFunction(mongo, auth,
            new OutboxService(database, NullLogger<OutboxService>.Instance),
            new EventLogService(database, NullLogger<EventLogService>.Instance), NullLoggerFactory.Instance);

        var services = new ServiceCollection();
        services.AddOptions<WorkerOptions>().Configure(options =>
            options.Serializer = new JsonObjectSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var context = new Mock<FunctionContext>();
        context.SetupProperty(value => value.InstanceServices, services.BuildServiceProvider());
        var request = new Mock<HttpRequestData>(context.Object);
        request.SetupGet(value => value.Headers).Returns(new HttpHeadersCollection
        {
            { "Authorization", $"Bearer {auth.GenerateJwtToken("admin", "admin", "admin")}" }
        });
        request.Setup(value => value.CreateResponse()).Returns(() =>
        {
            var httpResponse = new Mock<HttpResponseData>(context.Object);
            httpResponse.SetupProperty(value => value.StatusCode, HttpStatusCode.OK);
            httpResponse.SetupProperty(value => value.Headers, new HttpHeadersCollection());
            httpResponse.SetupProperty(value => value.Body, new MemoryStream());
            return httpResponse.Object;
        });

        var response = await function.GetKitchenOrders(request.Object);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(response.Body);
        var items = json.RootElement[0].GetProperty("items");
        Assert.Equal("Large", items[0].GetProperty("selectedVariantName").GetString());
        Assert.Equal("Small", items[1].GetProperty("selectedVariantName").GetString());
        Assert.Equal(JsonValueKind.Null, items[2].GetProperty("selectedVariantName").ValueKind);
        Assert.Equal("preparing", items[0].GetProperty("kitchenStatus").GetString());
        Assert.Equal(2, items[0].GetProperty("quantity").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public void PhoneOrdersUseUtcCreationTimeWithoutAddingFiveAndAHalfHours(bool? marker)
    {
        var createdUtc = new DateTime(2026, 11, 10, 14, 50, 0, DateTimeKind.Utc);
        var order = new Order
        {
            Id = PhoneDeliveryOrderRules.IdempotentOrderId("cashier", "outlet", "phone-order"),
            OrderSource = "phone",
            OrderType = "delivery",
            CreatedAt = createdUtc,
            CreatedAtIsUtc = marker
        };

        var createdAt = OrderDateHelper.ToKitchenCreatedAtIst(order);

        Assert.Equal(new DateTimeOffset(2026, 11, 10, 20, 20, 0, TimeSpan.FromMinutes(330)), createdAt);
        Assert.Equal(6, IstDateHelper.GetSessionElapsedMinutes(createdAt.DateTime, false, createdUtc.AddMinutes(6)));
        Assert.EndsWith("+05:30", System.Text.Json.JsonSerializer.Serialize(createdAt).Trim('"'));
    }

    [Fact]
    public void PhoneOrderHashIsNotUsedToGuessTheTimestampTimezone()
    {
        var createdUtc = new DateTime(2026, 11, 10, 14, 50, 0, DateTimeKind.Utc);
        var order = new Order
        {
            Id = ObjectId.GenerateNewId(createdUtc.AddMinutes(-330)).ToString(),
            OrderSource = "phone",
            OrderType = "delivery",
            CreatedAt = createdUtc
        };

        Assert.True(DineInTimestampHelper.IsLegacyWallClock(order.CreatedAt, order.Id));
        Assert.Equal(createdUtc, OrderDateHelper.ToKitchenCreatedAtIst(order).UtcDateTime);
    }

    [Fact]
    public void ExplicitLegacyPhoneOrderMarkerPreservesIstWallClock()
    {
        var order = new Order
        {
            OrderSource = "phone",
            OrderType = "delivery",
            CreatedAt = new DateTime(2026, 11, 10, 20, 20, 0, DateTimeKind.Utc),
            CreatedAtIsUtc = false
        };

        Assert.Equal(new DateTimeOffset(2026, 11, 10, 20, 20, 0, TimeSpan.FromMinutes(330)),
            OrderDateHelper.ToKitchenCreatedAtIst(order));
    }

    [Fact]
    public void PhoneOrderKitchenDateUsesIstAcrossMidnight()
    {
        var order = new Order
        {
            OrderSource = "phone",
            OrderType = "delivery",
            CreatedAt = new DateTime(2026, 11, 10, 18, 35, 0, DateTimeKind.Utc)
        };

        Assert.Equal(new DateTime(2026, 11, 11), OrderDateHelper.ToKitchenCreatedAtIst(order).Date);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void DineInElapsedMinutesDoNotIncludeTheIstOffset(bool? marker, bool legacyWallClock)
    {
        var createdUtc = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        var order = new Order
        {
            Id = ObjectId.GenerateNewId(createdUtc).ToString(),
            OrderType = "dine-in",
            DineInSessionId = "session",
            CreatedAt = legacyWallClock ? createdUtc.AddMinutes(330) : createdUtc,
            CreatedAtIsUtc = marker
        };

        var createdAt = OrderDateHelper.ToKitchenCreatedAtIst(order);

        Assert.Equal(new DateTimeOffset(2026, 11, 9, 17, 30, 0, TimeSpan.FromMinutes(330)), createdAt);
        Assert.Equal(6, IstDateHelper.GetSessionElapsedMinutes(createdAt.DateTime, false, createdUtc.AddMinutes(6)));
        Assert.Equal(0, IstDateHelper.GetSessionElapsedMinutes(createdAt.DateTime, false, createdUtc.AddMinutes(-1)));
        Assert.EndsWith("+05:30", System.Text.Json.JsonSerializer.Serialize(createdAt).Trim('"'));
    }

    [Fact]
    public void ExplicitUtcMarkerOverridesLegacyHeuristic()
    {
        var idTime = new DateTime(2026, 11, 9, 6, 30, 0, DateTimeKind.Utc);
        var order = new Order
        {
            Id = ObjectId.GenerateNewId(idTime).ToString(),
            OrderType = "dine-in",
            DineInSessionId = "session",
            CreatedAt = idTime.AddMinutes(330),
            CreatedAtIsUtc = true
        };

        Assert.Equal(order.CreatedAt, OrderDateHelper.ToKitchenCreatedAtIst(order).UtcDateTime);
    }

    [Theory]
    [InlineData("delivery")]
    [InlineData("pickup")]
    [InlineData("dine-in")]
    public void UnlinkedUnmarkedOrdersRetainIstWallClockSemantics(string orderType)
    {
        var storedTime = new DateTime(2026, 11, 9, 17, 30, 0, DateTimeKind.Utc);
        var order = new Order
        {
            Id = ObjectId.GenerateNewId(storedTime).ToString(),
            OrderType = orderType,
            CreatedAt = storedTime
        };

        Assert.Equal(new DateTimeOffset(2026, 11, 9, 17, 30, 0, TimeSpan.FromMinutes(330)),
            OrderDateHelper.ToKitchenCreatedAtIst(order));
    }

    [Fact]
    public void KitchenCreationDateCrossesMidnightInIst()
    {
        var order = new Order
        {
            OrderType = "dine-in",
            DineInSessionId = "session",
            CreatedAt = new DateTime(2026, 11, 8, 18, 35, 0, DateTimeKind.Utc)
        };

        Assert.Equal(new DateTime(2026, 11, 9), OrderDateHelper.ToKitchenCreatedAtIst(order).Date);
    }
}
