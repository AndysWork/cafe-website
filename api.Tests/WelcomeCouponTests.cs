using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core.Serialization;
using Cafe.Api.Functions;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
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
public sealed class WelcomeCouponTests
{
    private const string UserId = "111111111111111111111111";
    private readonly Mock<IOfferRepository> _offers = new();
    private readonly Mock<IOrderRepository> _orders = new();
    private readonly AuthService _auth;
    private readonly OfferFunction _function;

    public WelcomeCouponTests()
    {
        var previous = Environment.GetEnvironmentVariable("Jwt__Secret");
        try
        {
            Environment.SetEnvironmentVariable("Jwt__Secret", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
            _auth = new AuthService();
        }
        finally { Environment.SetEnvironmentVariable("Jwt__Secret", previous); }
        _function = new OfferFunction(_offers.Object, _orders.Object, _auth,
            Mock.Of<IWhatsAppService>(), NullLogger<OfferFunction>.Instance);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ValidationChecksTheAuthenticatedCustomersRedemption(bool used, bool valid)
    {
        _orders.Setup(repository => repository.HasUsedWelcomeCouponAsync(UserId)).ReturnsAsync(used);
        _offers.Setup(repository => repository.ValidateOfferAsync(It.IsAny<OfferValidationRequest>()))
            .ReturnsAsync(new OfferValidationResponse { IsValid = true });

        var response = await _function.ValidateOffer(Request("WELCOME15"));
        response.Body.Position = 0;
        var result = await JsonSerializer.DeserializeAsync<OfferValidationResponse>(response.Body,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(result);
        Assert.Equal(valid, result.IsValid);
        if (used) Assert.Equal(WelcomeCouponPolicy.AlreadyUsedMessage, result.Message);
        _orders.Verify(repository => repository.HasUsedWelcomeCouponAsync(UserId), Times.Once);
        _offers.Verify(repository => repository.ValidateOfferAsync(It.IsAny<OfferValidationRequest>()),
            used ? Times.Never : Times.Once);
    }

    [Fact]
    public async Task OtherCouponsDoNotCheckWelcomeHistory()
    {
        _offers.Setup(repository => repository.ValidateOfferAsync(It.IsAny<OfferValidationRequest>()))
            .ReturnsAsync(new OfferValidationResponse { IsValid = true });

        var response = await _function.ValidateOffer(Request("OTHER"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _orders.Verify(repository => repository.HasUsedWelcomeCouponAsync(It.IsAny<string>()), Times.Never);
    }

    [LocalMongoFact]
    public async Task IndexEnforcesHistoricalAndConcurrentRedemptionsAndAllowsCancellation()
    {
        var client = new MongoClient("mongodb://127.0.0.1:29078");
        var databaseName = "welcome_coupon_test_" + Guid.NewGuid().ToString("N");
        var orders = client.GetDatabase(databaseName).GetCollection<Order>("Orders");
        try
        {
            var oldOrder = new Order { UserId = UserId, CouponCode = "WELCOME15", DiscountAmount = 15, Status = "delivered" };
            await orders.InsertOneAsync(oldOrder);
            await WelcomeCouponPolicy.EnsureIndexAsync(orders);
            Assert.True(await orders.Find(WelcomeCouponPolicy.ActiveRedemptionFilter()).AnyAsync());
            await orders.InsertOneAsync(new Order
                { UserId = UserId, CouponCode = "WELCOME15", DiscountAmount = 0, Status = "pending" });

            var otherCustomer = new Order { UserId = "other", CouponCode = "WELCOME15", DiscountAmount = 15, Status = "pending", WelcomeCouponRedeemed = true };
            await orders.InsertOneAsync(otherCustomer);
            await orders.UpdateOneAsync(order => order.Id == otherCustomer.Id,
                Builders<Order>.Update.Set(order => order.CouponCode, null).Set(order => order.DiscountAmount, 0));
            await Assert.ThrowsAsync<MongoWriteException>(() => orders.InsertOneAsync(
                new Order { UserId = "other", CouponCode = "WELCOME15", DiscountAmount = 15, Status = "pending", WelcomeCouponRedeemed = true }));
            var duplicate = await Assert.ThrowsAsync<MongoWriteException>(() => orders.InsertOneAsync(
                new Order { UserId = UserId, CouponCode = "WELCOME15", DiscountAmount = 15, Status = "pending", WelcomeCouponRedeemed = true }));
            Assert.True(WelcomeCouponPolicy.IsDuplicateRedemption(duplicate));

            await orders.UpdateOneAsync(order => order.Id == oldOrder.Id, Builders<Order>.Update.Set(order => order.Status, "cancelled"));
            var attempts = Enumerable.Range(0, 8).Select(async _ =>
            {
                try
                {
                    await orders.InsertOneAsync(new Order
                    {
                        UserId = UserId, CouponCode = "WELCOME15", DiscountAmount = 15,
                        Status = "pending", WelcomeCouponRedeemed = true
                    });
                    return true;
                }
                catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
                {
                    return false;
                }
            });
            Assert.Single(await Task.WhenAll(attempts), success => success);
            await Assert.ThrowsAsync<MongoWriteException>(() => orders.UpdateOneAsync(
                order => order.Id == oldOrder.Id, Builders<Order>.Update.Set(order => order.Status, "delivered")));
        }
        finally
        {
            await client.DropDatabaseAsync(databaseName);
        }
    }

    [LocalMongoFact]
    public async Task IndexCreationFailsClosedForHistoricalDuplicates()
    {
        var client = new MongoClient("mongodb://127.0.0.1:29078");
        var databaseName = "welcome_coupon_test_" + Guid.NewGuid().ToString("N");
        var orders = client.GetDatabase(databaseName).GetCollection<Order>("Orders");
        try
        {
            await orders.InsertManyAsync(Enumerable.Range(0, 2).Select(_ =>
                new Order { UserId = UserId, CouponCode = "WELCOME15", DiscountAmount = 15, Status = "delivered" }));
            var exception = await Assert.ThrowsAsync<MongoCommandException>(() => WelcomeCouponPolicy.EnsureIndexAsync(orders));
            Assert.Equal(11000, exception.Code);
        }
        finally
        {
            await client.DropDatabaseAsync(databaseName);
        }
    }

    [LocalMongoFact]
    public async Task CleanupKeepsOnlyMinimalActiveRedemptionHistory()
    {
        var client = new MongoClient("mongodb://127.0.0.1:29078");
        var databaseName = "welcome_coupon_test_" + Guid.NewGuid().ToString("N");
        var database = client.GetDatabase(databaseName);
        var orders = database.GetCollection<Order>("Orders");
        try
        {
            var active = new Order
            {
                UserId = UserId, CouponCode = "WELCOME15", DiscountAmount = 15,
                Status = "delivered", IsDeleted = true, DeletedAt = DateTime.UtcNow.AddDays(-31),
                DeliveryAddress = "Private address"
            };
            var cancelled = new Order
            {
                UserId = "other", CouponCode = "WELCOME15", DiscountAmount = 15,
                Status = "cancelled", IsDeleted = true, DeletedAt = DateTime.UtcNow.AddDays(-31)
            };
            await orders.InsertManyAsync(new[] { active, cancelled });
            await WelcomeCouponPolicy.EnsureIndexAsync(orders);
            var cleanup = new OrphanCleanupFunction(database, _auth, NullLogger<OrphanCleanupFunction>.Instance);
            var response = await cleanup.RunManual(Request("OTHER", "admin"));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var documents = await database.GetCollection<BsonDocument>("Orders").Find(new BsonDocument()).ToListAsync();
            var retained = Assert.Single(documents);
            Assert.Equal(new[] { "_id", "userId", "status", "welcomeCouponRedeemed", "isDeleted" },
                retained.Names);
            Assert.Equal(UserId, retained["userId"].AsString);
            Assert.True(await orders.Find(WelcomeCouponPolicy.ActiveRedemptionFilter()).AnyAsync());
            await Assert.ThrowsAsync<MongoWriteException>(() => orders.InsertOneAsync(
                new Order { UserId = UserId, CouponCode = "WELCOME15", DiscountAmount = 15, Status = "pending", WelcomeCouponRedeemed = true }));
        }
        finally
        {
            await client.DropDatabaseAsync(databaseName);
        }
    }

    private HttpRequestData Request(string code, string role = "user")
    {
        var services = new ServiceCollection();
        services.AddOptions<WorkerOptions>().Configure(options =>
            options.Serializer = new JsonObjectSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var context = new Mock<FunctionContext>();
        context.SetupProperty(value => value.InstanceServices, services.BuildServiceProvider());
        var request = new Mock<HttpRequestData>(context.Object);
        var headers = new HttpHeadersCollection
        {
            { "Authorization", $"Bearer {_auth.GenerateJwtToken(UserId, "Test customer", role)}" }
        };
        request.SetupGet(value => value.Headers).Returns(headers);
        request.SetupGet(value => value.Body).Returns(new MemoryStream(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new OfferValidationRequest { Code = code, OrderAmount = 100 },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)))));
        request.Setup(value => value.CreateResponse()).Returns(() =>
        {
            var response = new Mock<HttpResponseData>(context.Object);
            response.SetupProperty(value => value.StatusCode, HttpStatusCode.OK);
            response.SetupProperty(value => value.Headers, new HttpHeadersCollection());
            response.SetupProperty(value => value.Body, new MemoryStream());
            return response.Object;
        });
        return request.Object;
    }
}

public sealed class LocalMongoFactAttribute : FactAttribute
{
    public LocalMongoFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CAFE_TEST_MONGO") != "mongodb://127.0.0.1:29078")
            Skip = "Requires an isolated MongoDB 6+ server at 127.0.0.1:29078 and CAFE_TEST_MONGO opt-in.";
    }
}
