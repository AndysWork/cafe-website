using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

[Collection("Auth environment")]
public sealed class DineInCustomerAttributionTests
{
    private const string WaiterId = "111111111111111111111111";
    private const string CustomerId = "222222222222222222222222";
    private const string OutletId = "333333333333333333333333";
    private const string SessionId = "444444444444444444444444";
    private const string MenuItemId = "555555555555555555555555";
    private readonly Mock<IOrderRepository> _orders = new();
    private readonly Mock<IMenuRepository> _menu = new();
    private readonly Mock<IOutletRepository> _outlets = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly List<Order> _savedOrders = new();
    private readonly List<OutboxMessage> _messages = new();
    private readonly AuthService _auth;
    private readonly DineInFunction _function;
    private readonly DineInOrderWorkflowFunction _workflow;
    private readonly CafeTableFunction _floor;
    private readonly OrderFunction _orderFunction;
    private DineInSession? _session;
    private readonly HappyHourClock _happyHourClock = new();

    private sealed class HappyHourClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public DineInCustomerAttributionTests()
    {
        var secret = Environment.GetEnvironmentVariable("Jwt__Secret");
        try
        {
            Environment.SetEnvironmentVariable("Jwt__Secret", new string('a', 64));
            _auth = new AuthService();
        }
        finally
        {
            Environment.SetEnvironmentVariable("Jwt__Secret", secret);
        }

        var database = new Mock<IMongoDatabase>();
        var tables = new Mock<IMongoCollection<CafeTable>> { DefaultValue = DefaultValue.Mock };
        tables.Setup(collection => collection.FindAsync(
                It.IsAny<FilterDefinition<CafeTable>>(),
                It.IsAny<FindOptions<CafeTable, CafeTable>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                var cursor = new Mock<IAsyncCursor<CafeTable>>();
                cursor.SetupGet(value => value.Current).Returns(new[] {
                    new CafeTable { OutletId = OutletId, TableNumber = "T1", TableKey = "T1" }
                });
                cursor.SetupSequence(value => value.MoveNextAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(true).ReturnsAsync(false);
                return Task.FromResult(cursor.Object);
            });
        database.Setup(value => value.GetCollection<CafeTable>("CafeTables", null)).Returns(tables.Object);
        var outbox = new Mock<IMongoCollection<OutboxMessage>> { DefaultValue = DefaultValue.Mock };
        outbox.Setup(collection => collection.InsertOneAsync(
                It.IsAny<OutboxMessage>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback<OutboxMessage, InsertOneOptions, CancellationToken>((message, _, _) => _messages.Add(message))
            .Returns(Task.CompletedTask);
        database.Setup(value => value.GetCollection<OutboxMessage>("OutboxMessages", null)).Returns(outbox.Object);

        _outlets.Setup(value => value.GetOutletByIdAsync(OutletId, It.IsAny<bool>()))
            .ReturnsAsync(new Outlet { Id = OutletId, OutletName = "Cafe", IsActive = true });
        _users.Setup(value => value.GetUserByIdAsync(WaiterId)).ReturnsAsync(new User
        {
            Id = WaiterId, Username = "waiter-login", FirstName = "Gourab", LastName = "Ghosh"
        });
        _menu.Setup(value => value.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), OutletId))
            .ReturnsAsync(new List<CafeMenuItem> {
                new() { Id = MenuItemId, Name = "Tea", IsAvailable = true, DineInPrice = 100 }
            });
        _menu.Setup(value => value.GetSubCategoriesAsync(OutletId)).ReturnsAsync(new List<MenuSubCategory>());
        _orders.Setup(value => value.GetActiveDineInSessionByTableAsync(OutletId, "T1"))
            .ReturnsAsync(() => _session?.Status is "active" or "bill_requested" ? _session : null);
        _orders.Setup(value => value.GetActiveDineInSessionsAsync(OutletId))
            .ReturnsAsync(() => _session?.Status is "active" or "bill_requested"
                ? new List<DineInSession> { _session } : new List<DineInSession>());
        _orders.Setup(value => value.CreateDineInSessionAsync(It.IsAny<DineInSession>()))
            .ReturnsAsync((DineInSession session) => { session.Id = SessionId; return _session = session; });
        _orders.Setup(value => value.CreateOrderAsync(It.IsAny<Order>()))
            .ReturnsAsync((Order order) => { _savedOrders.Add(order); return order; });
        _orders.Setup(value => value.GetOrderByIdAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => _savedOrders.SingleOrDefault(order => order.Id == id));
        _orders.Setup(value => value.GetOrdersByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync((IReadOnlyCollection<string> ids) => _savedOrders.Where(order => ids.Contains(order.Id!)).ToList());
        _orders.Setup(value => value.UpdateDineInSessionAsync(It.IsAny<DineInSession>())).ReturnsAsync(true);
        _orders.Setup(value => value.UpdateDineInSessionAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime?>())).ReturnsAsync(true);
        _orders.Setup(value => value.UpdateOrderAsync(It.IsAny<Order>())).ReturnsAsync(true);
        _orders.Setup(value => value.TrySetDineInTableDiscountAsync(It.IsAny<DineInSession>(),
                It.IsAny<IReadOnlyCollection<Order>>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyDictionary<string, DateTime>>()))
            .ReturnsAsync(true);
        _orders.Setup(value => value.TryAppendDineInRoundAsync(It.IsAny<DineInSession>(), It.IsAny<Order>(), It.IsAny<DateTime>()))
            .ReturnsAsync((DineInSession session, Order round, DateTime _) => {
                _savedOrders.Add(round);
                _session = session;
                return true;
            });
        _orders.Setup(value => value.TryUpdateDineInSessionTotalsAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime>(), It.IsAny<bool>()))
            .ReturnsAsync((DineInSession session, DateTime _, bool _) => { _session = session; return true; });
        _orders.Setup(value => value.TryCloseCancelledDineInSessionAsync(
                It.IsAny<string>(), It.IsAny<DateTime>(), WaiterId))
            .ReturnsAsync(true);
        _orders.Setup(value => value.GetDineInSessionByIdAsync(SessionId)).ReturnsAsync(() => _session);
        _orders.Setup(value => value.TryCancelDineInKotAsync(
                It.IsAny<string>(), OutletId, It.IsAny<IReadOnlyCollection<string>>(), WaiterId, It.IsAny<string>()))
            .ReturnsAsync((string id, string _, IReadOnlyCollection<string> statuses, string _, string _) =>
            {
                var order = _savedOrders.Single(item => item.Id == id);
                if (!statuses.Contains(order.Status)) return false;
                order.Status = "cancelled";
                return true;
            });
        _orders.Setup(value => value.GetNextDineInKotNumberAsync(OutletId)).ReturnsAsync("KOT-001");
        _function = new DineInFunction(
            _orders.Object, _menu.Object, _outlets.Object,
            new CafeTableRepository(database.Object, NullLogger<CafeTableRepository>.Instance),
            _users.Object, Mock.Of<IOfferRepository>(), Mock.Of<ILoyaltyRepository>(),
            Mock.Of<IOperationsRepository>(), null!, _auth,
            new OutboxService(database.Object, NullLogger<OutboxService>.Instance),
            null!, new ConfigurationBuilder().Build(), NullLoggerFactory.Instance, _happyHourClock);
        _workflow = new DineInOrderWorkflowFunction(
            _orders.Object, _menu.Object, _outlets.Object, _auth,
            new OutboxService(database.Object, NullLogger<OutboxService>.Instance),
            NullLoggerFactory.Instance);
        _floor = new CafeTableFunction(
            new CafeTableRepository(database.Object, NullLogger<CafeTableRepository>.Instance),
            _orders.Object, _outlets.Object, _users.Object, Mock.Of<IStaffRepository>(), _auth, null!, NullLoggerFactory.Instance);
        database.Setup(value => value.GetCollection<EventLog>("EventLogs", null))
            .Returns(new Mock<IMongoCollection<EventLog>> { DefaultValue = DefaultValue.Mock }.Object);
        _orderFunction = new OrderFunction(
            _orders.Object, _menu.Object, Mock.Of<IOfferRepository>(), Mock.Of<ILoyaltyRepository>(),
            _users.Object, Mock.Of<IStaffRepository>(), _outlets.Object, Mock.Of<IOperationsRepository>(), null!, _auth, null!,
            new EventLogService(database.Object, NullLogger<EventLogService>.Instance),
            null!, null!, NullLoggerFactory.Instance);
    }

    [Theory]
    [InlineData("Asha")]
    [InlineData(null)]
    public async Task MultiRoleWaiterOrderStoresSeparateIdentitiesAndEarnsNoPoints(string? customerName)
    {
        var response = await PlaceOrder(customerName);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(_session);
        Assert.Null(_session.UserId);
        Assert.Equal(WaiterId, _session.WaiterUserId);
        Assert.Equal("Gourab Ghosh", _session.WaiterName);
        Assert.Equal(customerName, _session.CustomerName);
        Assert.Null(_session.CustomerPhone);
        var order = Assert.Single(_savedOrders);
        Assert.Equal("guest_dinein", order.UserId);
        Assert.Equal(customerName, order.CustomerName);
        Assert.Equal(WaiterId, order.WaiterUserId);
        Assert.Equal("Gourab Ghosh", order.WaiterName);
        Assert.Equal(customerName ?? "Walk-in customer", order.Username);
        Assert.Contains(_messages, message => message.EventType == "ThermalKotPrint");
        Assert.Equal(0, ReadBody(response).GetProperty("session").GetProperty("estimatedPointsToEarn").GetInt32());
        await Settle();
        Assert.DoesNotContain(_messages, message => message.EventType.StartsWith("Loyalty"));
    }

    [Fact]
    public async Task AnonymousDineInOrderAndReservationAreRejectedBeforeProcessing()
    {
        var dineInRequest = Request(new { });
        dineInRequest.Headers.Remove("Authorization");
        var orderResponse = await _function.PlaceDineInOrder(dineInRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, orderResponse.StatusCode);
        Assert.Empty(_savedOrders);

        var reservationRequest = Request(new { });
        reservationRequest.Headers.Remove("Authorization");
        var reservations = new TableReservationFunction(null!, _auth, null!, NullLoggerFactory.Instance);
        var reservationResponse = await reservations.CreateReservation(reservationRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, reservationResponse.StatusCode);

        var authenticatedResponse = await reservations.CreateReservation(Request(new { }, isWaiter: false));
        Assert.Equal(HttpStatusCode.BadRequest, authenticatedResponse.StatusCode);
    }

    [Fact]
    public async Task WaiterAddingRoundPreservesQrCustomerAndAwardsOnlyThatCustomer()
    {
        _session = new DineInSession {
            Id = SessionId, OutletId = OutletId, TableNumber = "T1",
            UserId = CustomerId, CustomerName = "QR customer", CustomerPhone = "9999999999"
        };
        var response = await PlaceOrder("Do not overwrite QR customer");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(CustomerId, _session.UserId);
        Assert.Equal("QR customer", _session.CustomerName);
        Assert.Equal("9999999999", _session.CustomerPhone);
        Assert.Equal(WaiterId, _session.WaiterUserId);
        Assert.Equal("Gourab Ghosh", _session.WaiterName);
        var order = Assert.Single(_savedOrders);
        Assert.Equal(CustomerId, order.UserId);
        Assert.Equal("QR customer", order.CustomerName);
        Assert.Equal(WaiterId, order.WaiterUserId);
        Assert.Equal(10, ReadBody(response).GetProperty("session").GetProperty("estimatedPointsToEarn").GetInt32());
        await Settle();
        var award = Assert.Single(_messages, message => message.EventType == "LoyaltyPointsAwardExact");
        using var payload = JsonDocument.Parse(award.Payload);
        Assert.Equal(CustomerId, payload.RootElement.GetProperty("UserId").GetString());
        Assert.Equal(10, payload.RootElement.GetProperty("Points").GetInt32());
    }

    [Fact]
    public async Task QrCustomerOrderStillOwnsItsSessionAndAwaitsWaiterApproval()
    {
        var request = Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1",
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }, isWaiter: false);
        var response = await _function.PlaceDineInOrder(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(CustomerId, _session!.UserId);
        Assert.Equal("customer-login", _session.CustomerName);
        var order = Assert.Single(_savedOrders);
        Assert.Null(order.WaiterUserId);
        Assert.Null(order.WaiterName);
        Assert.Equal("awaiting_waiter_approval", order.Status);
        Assert.DoesNotContain(_messages, message => message.EventType == "ThermalKotPrint");
        Assert.Equal(10, LoyaltyHelper.GetDineInPointsToEarn(_session, _savedOrders));
    }

    [Theory]
    [InlineData(" Asha ", " Roy ", null, "Asha Roy")]
    [InlineData("Asha", null, null, "Asha")]
    [InlineData(null, "Roy", null, "Roy")]
    [InlineData(" ", null, null, "customer-login")]
    [InlineData("Asha", "Roy", " Guest Name ", "Guest Name")]
    public async Task CustomerOrderUsesTheProfileNameWithoutChangingAccountOwnership(
        string? firstName, string? lastName, string? enteredName, string expectedName)
    {
        _users.Setup(value => value.GetUserByIdAsync(CustomerId)).ReturnsAsync(new User {
            Id = CustomerId, Username = "customer-login", FirstName = firstName, LastName = lastName
        });
        var response = await _function.PlaceDineInOrder(Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1", CustomerName = enteredName,
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }, isWaiter: false));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expectedName, _session!.CustomerName);
        var order = Assert.Single(_savedOrders);
        Assert.Equal(expectedName, order.CustomerName);
        Assert.Equal(CustomerId, order.UserId);
        Assert.Null(order.WaiterUserId);
    }

    [Fact]
    public async Task CustomerSessionStartUsesBothProfileNameParts()
    {
        _users.Setup(value => value.GetUserByIdAsync(CustomerId)).ReturnsAsync(new User {
            Id = CustomerId, Username = "customer-login", FirstName = "Asha", LastName = "Roy"
        });
        var response = await _function.StartSession(Request(new StartDineInSessionRequest {
            OutletId = OutletId, TableNumber = "T1"
        }, isWaiter: false));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Asha Roy", _session!.CustomerName);
        Assert.Equal(CustomerId, _session.UserId);
        Assert.Null(_session.WaiterUserId);
    }

    [Fact]
    public async Task ExplicitStaffSessionStartDoesNotRegisterTheWaiterAsCustomer()
    {
        var response = await _function.StartSession(Request(new StartDineInSessionRequest {
            OutletId = OutletId, TableNumber = "T1", CustomerName = "Asha"
        }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Null(_session!.UserId);
        Assert.Equal("Asha", _session.CustomerName);
        Assert.Equal(WaiterId, _session.WaiterUserId);
        Assert.Equal("Gourab Ghosh", _session.WaiterName);
    }

    [Fact]
    public async Task EachRoundKeepsItsOwnWaiterWithoutChangingTheSessionOpeningWaiter()
    {
        await PlaceOrder("Asha");
        _users.Setup(value => value.GetUserByIdAsync(CustomerId)).ReturnsAsync(new User {
            Id = CustomerId, FirstName = "Second", LastName = "Waiter"
        });
        var response = await _function.PlaceDineInOrder(Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1",
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }, waiterId: CustomerId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(WaiterId, _session!.WaiterUserId);
        Assert.Equal("Gourab Ghosh", _session.WaiterName);
        Assert.Null(_session.UserId);
        Assert.Equal("Asha", _savedOrders[1].CustomerName);
        Assert.Equal(CustomerId, _savedOrders[1].WaiterUserId);
        Assert.Equal("Second Waiter", _savedOrders[1].WaiterName);
        Assert.Equal(200, _session.GrandTotal);
        await Settle();
        Assert.DoesNotContain(_messages, message => message.EventType.StartsWith("Loyalty"));
    }

    [Fact]
    public async Task ClientCannotSpoofTheRecordedWaiter()
    {
        var response = await _function.PlaceDineInOrder(Request(new {
            outletId = OutletId, tableNumber = "T1", customerName = "Asha",
            waiterUserId = CustomerId, waiterName = "Forged",
            items = new[] { new { menuItemId = MenuItemId, quantity = 1 } }
        }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = Assert.Single(_savedOrders);
        Assert.Equal(WaiterId, order.WaiterUserId);
        Assert.Equal("Gourab Ghosh", order.WaiterName);
    }

    [CollectionDefinition("Auth environment", DisableParallelization = true)]
    public sealed class AuthEnvironmentCollection;

    [Fact]
    public async Task LegacyWaiterOwnedSessionDoesNotAwardSettlementPoints()
    {
        _session = new DineInSession {
            Id = SessionId, OutletId = OutletId, TableNumber = "T1", UserId = WaiterId,
            CustomerName = "waiter-login", GrandTotal = 100
        };
        var order = new Order {
            Id = MenuItemId, OrderType = "dine-in", DineInSessionId = SessionId,
            DineInOrderSource = "waiter", UserId = WaiterId, ApprovedByUserId = WaiterId,
            Subtotal = 100, Total = 100
        };
        _session.OrderIds.Add(order.Id);
        _savedOrders.Add(order);
        await Settle();
        Assert.DoesNotContain(_messages, message => message.EventType.StartsWith("Loyalty"));
    }

    [Fact]
    public async Task CustomerNameValidationRejectsOverlongNamesBeforePersisting()
    {
        var response = await PlaceOrder(new string('x', 101));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_savedOrders);
        Assert.Null(_session);
    }

    [Fact]
    public void IdentityFieldsSurviveMongoSerialization()
    {
        var order = new Order {
            CustomerName = "Asha", WaiterUserId = WaiterId, WaiterName = "Gourab Ghosh"
        };
        var savedOrder = BsonSerializer.Deserialize<Order>(order.ToBson());
        Assert.Equal("Asha", savedOrder.CustomerName);
        Assert.Equal(WaiterId, savedOrder.WaiterUserId);
        Assert.Equal("Gourab Ghosh", savedOrder.WaiterName);
        var session = new DineInSession {
            CustomerName = "Asha", WaiterUserId = WaiterId, WaiterName = "Gourab Ghosh"
        };
        var savedSession = BsonSerializer.Deserialize<DineInSession>(session.ToBson());
        Assert.Null(savedSession.UserId);
        Assert.Equal("Asha", savedSession.CustomerName);
        Assert.Equal(WaiterId, savedSession.WaiterUserId);
        Assert.Equal("Gourab Ghosh", savedSession.WaiterName);
    }

    [Theory]
    [InlineData("active", "pending")]
    [InlineData("bill_requested", "confirmed")]
    public async Task CancellingLastKotClosesUnpaidSessionAndPreservesAudit(string sessionStatus, string orderStatus)
    {
        await PlaceOrder("Asha");
        var order = Assert.Single(_savedOrders);
        order.Status = orderStatus;
        _session!.Status = sessionStatus;

        var response = await _workflow.CancelKot(Request(new { reason = "Customer left" }), order.Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("cancelled", _session.Status);
        Assert.Equal(0, _session.GrandTotal);
        Assert.Equal("unpaid", _session.PaymentStatus);
        Assert.Contains(order.Id!, _session.OrderIds);
        Assert.Contains(_session.Timeline, item => item.EventType == "kot_cancelled" && item.Actor == WaiterId);
        Assert.Contains(_session.Timeline, item => item.EventType == "session_cancelled" && item.Actor == WaiterId);
        Assert.Contains(_messages, item => item.EventType == "ThermalKotCancellationPrint");

        var floorResponse = await _floor.GetFloor(Request(new { }));
        Assert.Equal(HttpStatusCode.OK, floorResponse.StatusCode);
        var floorTable = Assert.Single(ReadBody(floorResponse).GetProperty("data").EnumerateArray());
        Assert.Equal("free", floorTable.GetProperty("status").GetString());
    }

    [Fact]
    public async Task CancellingLastKotAllowsANewCustomerSessionOnTheSameTable()
    {
        await PlaceOrder("Asha");
        var previousSession = _session!;
        await _workflow.CancelKot(Request(new { reason = "Customer left" }), _savedOrders[0].Id!);

        var response = await PlaceOrder("New customer");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotSame(previousSession, _session);
        Assert.Equal("New customer", _session!.CustomerName);
        Assert.Equal(_savedOrders[1].Id, Assert.Single(_session.OrderIds));
    }

    [Theory]
    [InlineData("awaiting_waiter_approval")]
    [InlineData("pending")]
    [InlineData("preparing")]
    [InlineData("served")]
    public async Task CancellingKotKeepsTableOpenWhenAnotherRoundRemains(string remainingStatus)
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        _savedOrders[1].Status = remainingStatus;

        var response = await _workflow.CancelKot(Request(new { reason = "Duplicate round" }), _savedOrders[0].Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("active", _session!.Status);
        Assert.Equal(100, _session.GrandTotal);
        Assert.DoesNotContain(_session.Timeline, item => item.EventType == "session_cancelled");
    }

    [Theory]
    [InlineData("partially_paid", 10, null)]
    [InlineData("unpaid", 10, null)]
    [InlineData("pending_cash", 0, "pending")]
    [InlineData("processing", 0, null)]
    [InlineData("unpaid", 0, "confirmed")]
    public async Task CancellingLastKotDoesNotDiscardPaymentActivity(string paymentStatus, int amountPaid, string? entryStatus)
    {
        await PlaceOrder("Asha");
        _session!.PaymentStatus = paymentStatus;
        _session.AmountPaid = amountPaid;
        if (entryStatus != null) _session.PaymentEntries.Add(new() { Status = entryStatus, Amount = 10 });

        var response = await _workflow.CancelKot(Request(new { reason = "Customer cancelled" }), _savedOrders[0].Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("active", _session.Status);
        Assert.Equal(amountPaid, _session.AmountPaid);
        Assert.Equal(paymentStatus, _session.PaymentStatus);
    }

    [Fact]
    public async Task CancellingKotDoesNotCloseSessionWithMissingRound()
    {
        await PlaceOrder("Asha");
        _session!.OrderIds.Add("missing-order");

        var response = await _workflow.CancelKot(Request(new { reason = "Customer cancelled" }), _savedOrders[0].Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("active", _session.Status);
    }

    [Fact]
    public async Task KotAlreadyInPreparationCannotBeCancelledOrCloseTheTable()
    {
        await PlaceOrder("Asha");
        _savedOrders[0].Status = "preparing";

        var response = await _workflow.CancelKot(Request(new { reason = "Customer cancelled" }), _savedOrders[0].Id!);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("active", _session!.Status);
        Assert.Equal(100, _session.GrandTotal);
        Assert.DoesNotContain(_messages, item => item.EventType == "ThermalKotCancellationPrint");
    }

    [Fact]
    public async Task WaiterSessionOrdersExcludeCancelledKotsButRetainOtherRounds()
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        _savedOrders[0].Status = "cancelled";

        var response = await _workflow.GetSessionOrders(Request(new { }), SessionId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = Assert.Single(ReadBody(response).GetProperty("orders").EnumerateArray());
        Assert.Equal(_savedOrders[1].Id, order.GetProperty("orderId").GetString());
        Assert.Equal(2, _session!.OrderIds.Count);
    }

    [Fact]
    public async Task CleanupCancelledSessionsPreviewsOnlyFullyCancelledUnpaidSessions()
    {
        await PlaceOrder("Asha");
        _savedOrders[0].Status = "cancelled";
        _session!.Status = "active";

        var response = await _floor.CleanupCancelledSessions(
            Request(new { }, roleOverride: "admin"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = ReadBody(response);
        Assert.True(body.GetProperty("dryRun").GetBoolean());
        Assert.Equal(1, body.GetProperty("candidateCount").GetInt32());
        Assert.Equal(0, body.GetProperty("closedCount").GetInt32());
        Assert.Equal("T1", body.GetProperty("candidates")[0].GetProperty("tableNumber").GetString());
        _orders.Verify(value => value.TryCloseCancelledDineInSessionAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Never);
        Assert.Equal("active", _session.Status);
    }

    [Fact]
    public async Task CleanupCancelledSessionsClosesPreviewedSessionWithConditionalUpdate()
    {
        await PlaceOrder("Asha");
        _savedOrders[0].Status = "cancelled";
        _session!.Status = "bill_requested";
        var expectedUpdatedAt = _session.UpdatedAt;

        var response = await _floor.CleanupCancelledSessions(
            Request(new { }, roleOverride: "admin", dryRun: "false"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = ReadBody(response);
        Assert.False(body.GetProperty("dryRun").GetBoolean());
        Assert.Equal(1, body.GetProperty("closedCount").GetInt32());
        _orders.Verify(value => value.TryCloseCancelledDineInSessionAsync(
            SessionId, expectedUpdatedAt, WaiterId), Times.Once);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("awaiting_waiter_approval")]
    [InlineData("preparing")]
    [InlineData("served")]
    public async Task CleanupCancelledSessionsSkipsAnySessionWithNonCancelledOrder(string activeOrderStatus)
    {
        await PlaceOrder("Asha");
        _savedOrders[0].Status = activeOrderStatus;
        _session!.Status = "active";

        var response = await _floor.CleanupCancelledSessions(
            Request(new { }, roleOverride: "admin"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, ReadBody(response).GetProperty("candidateCount").GetInt32());
        _orders.Verify(value => value.TryCloseCancelledDineInSessionAsync(
            It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task CleanupCancelledSessionsSkipsSessionsWithPaymentActivity()
    {
        await PlaceOrder("Asha");
        _savedOrders[0].Status = "cancelled";
        _session!.PaymentStatus = "partially_paid";
        _session.AmountPaid = 5;

        var response = await _floor.CleanupCancelledSessions(
            Request(new { }, roleOverride: "admin"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, ReadBody(response).GetProperty("candidateCount").GetInt32());
    }

    [Fact]
    public async Task CleanupCancelledSessionsIsRestrictedToAdmins()
    {
        var response = await _floor.CleanupCancelledSessions(Request(new { }));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        _orders.Verify(value => value.GetActiveDineInSessionsAsync(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(2, 200)]
    [InlineData(1, 100)]
    public async Task ReconciliationUpdatesDineInBillWithoutChangingPayments(int quantity, int revisedRoundTotal)
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        _session!.AmountPaid = 40;
        _session.PaymentStatus = "partially_paid";
        _session.DiscountAmount = 10;

        var response = await Reconcile(_savedOrders[0], quantity);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(revisedRoundTotal + 100, _session.Subtotal);
        Assert.Equal(revisedRoundTotal + 90, _session.GrandTotal);
        Assert.Equal(40, _session.AmountPaid);
        Assert.Equal("partially_paid", _session.PaymentStatus);
        Assert.Equal("active", _session.Status);
        var bill = ReadBody(await _function.GetSessionBill(Request(new { }, roleOverride: "admin"), SessionId));
        Assert.Equal(revisedRoundTotal + 50, bill.GetProperty("amountDue").GetDecimal());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpecialDiscountAppliesOnlyToTheSelectedRoundAndIsRecomputedDuringReconciliation(bool family)
    {
        var discount = family ? 30m : 20m;
        var payable = 100 - discount;
        var discountField = family ? "familyDiscountAmount" : "staffDiscountAmount";
        var response = await _function.PlaceDineInOrder(Request(new CreateOrderRequest
        {
            OutletId = OutletId, TableNumber = "T1", IsStaffOrder = !family, IsFamilyOrder = family,
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var staff = Assert.Single(_savedOrders);
        Assert.Equal(!family, staff.IsStaffOrder);
        Assert.Equal(family, staff.IsFamilyOrder);
        Assert.Equal(discount, family ? staff.FamilyDiscountAmount : staff.StaffDiscountAmount);
        Assert.Equal(payable, staff.Total);
        var firstBill = ReadBody(response).GetProperty("session");
        Assert.Equal(discount, firstBill.GetProperty(discountField).GetDecimal());
        Assert.Equal(0, firstBill.GetProperty("orderAdjustments").GetDecimal());
        Assert.False(firstBill.GetProperty("canApplyCoupon").GetBoolean());
        var couponResponse = await _function.ApplyCoupon(Request(new { couponCode = "SAVE" }), SessionId);
        Assert.Equal(HttpStatusCode.BadRequest, couponResponse.StatusCode);

        await PlaceOrder("Asha");
        Assert.False(_savedOrders[1].IsStaffOrder);
        Assert.False(_savedOrders[1].IsFamilyOrder);
        Assert.Equal(100, _savedOrders[1].Total);
        Assert.Equal(100 + payable, _session!.GrandTotal);
        response = await Reconcile(staff, 2);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2 * discount, family ? staff.FamilyDiscountAmount : staff.StaffDiscountAmount);
        Assert.Equal(2 * payable, staff.Total);
        Assert.Equal(100 + 2 * payable, _session.GrandTotal);
        Assert.Equal(2 * discount, ReadBody(response).GetProperty(discountField).GetDecimal());
        response = await Reconcile(staff, 2, manualTotal: 1);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(2 * payable, staff.Total);
        Assert.Equal(100 + 2 * payable, _session.GrandTotal);
        var itemVoid = new DineInVoidRequest { OrderId = staff.Id!, MenuItemId = MenuItemId, Quantity = 1 };
        _session.VoidRequests.Add(itemVoid);
        response = await _function.ReviewVoidRequest(Request(new { decision = "approved" }, roleOverride: "admin"),
            SessionId, itemVoid.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(discount, family ? staff.FamilyDiscountAmount : staff.StaffDiscountAmount);
        Assert.Equal(payable, staff.Total);
        Assert.Equal(100 + payable, _session.GrandTotal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task CustomerCannotRequestSpecialDiscount(bool dineIn, bool family)
    {
        var request = Request(new CreateOrderRequest
        {
            OutletId = OutletId, TableNumber = "T1", IsStaffOrder = !family, IsFamilyOrder = family,
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }, isWaiter: false);
        var response = dineIn ? await _function.PlaceDineInOrder(request) : await _orderFunction.CreateOrder(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_savedOrders);
        Assert.Null(_session);
    }

    [Theory]
    [InlineData("dine-in")]
    [InlineData("takeaway")]
    [InlineData("reconcile")]
    public async Task StaffAndFamilyFlagsTogetherAreRejectedBeforeSaving(string route)
    {
        if (route == "reconcile") await PlaceOrder("Asha");
        var count = _savedOrders.Count;
        var request = Request(new
        {
            outletId = OutletId, tableNumber = "T1", customerName = "Asha",
            reason = "Correct discount designation", isStaffOrder = true, isFamilyOrder = true,
            items = new[] { new { menuItemId = MenuItemId, quantity = 1 } }
        }, roleOverride: "admin");
        var response = route switch
        {
            "dine-in" => await _function.PlaceDineInOrder(request),
            "takeaway" => await new WaiterTakeawayFunction(
                _orders.Object, _menu.Object, _outlets.Object, _users.Object,
                null!, _auth, null!, NullLoggerFactory.Instance).CreateTakeawayOrder(request),
            _ => await _orderFunction.AdminReconcileOrder(request, _savedOrders[0].Id!)
        };
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(count, _savedOrders.Count);
        _orders.Verify(value => value.UpdateOrderAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public void SessionCouponsAndLoyaltyCannotDiscountStaffOrFamilyRoundsAgain()
    {
        var staff = new Order { IsStaffOrder = true, Subtotal = 100, Total = 80, StaffDiscountAmount = 20, DiscountAmount = 20 };
        var family = new Order { IsFamilyOrder = true, Subtotal = 100, Total = 70, FamilyDiscountAmount = 30, DiscountAmount = 30 };
        var normal = new Order { Subtotal = 50, Total = 50 };
        var session = new DineInSession { DiscountAmount = 60, LoyaltyDiscountAmount = 10, LoyaltyPointsUsed = 40 };
        DineInBillTotals.Apply(session, new[] { staff, family, normal });
        Assert.Equal(50, OrderDiscountPolicy.CouponEligibleSubtotal(new[] { staff, family, normal }));
        Assert.Equal(50, session.DiscountAmount);
        Assert.Equal(0, session.LoyaltyDiscountAmount);
        Assert.Equal(150, session.GrandTotal);
        Assert.Equal(0, session.LoyaltyPointsUsed);
        session.CouponCode = "OLD";
        DineInBillTotals.Apply(session, new[] { staff, family });
        Assert.Equal(0, session.DiscountAmount);
        Assert.Null(session.CouponCode);
        Assert.Equal(150, session.GrandTotal);
    }

    [Fact]
    public async Task FloorTotalsBatchRoundsAndRejectMissingLinkedOrders()
    {
        _savedOrders.Add(new Order { Id = "one", Subtotal = 100, Total = 100 });
        _savedOrders.Add(new Order { Id = "two", Subtotal = 80, Total = 80, Status = "cancelled" });
        var first = new DineInSession { OrderIds = new() { "one", "two" } };
        var second = new DineInSession { OrderIds = new() { "one" } };
        await DineInBillTotals.RecalculateAllAsync(_orders.Object, new[] { first, second });
        Assert.Equal(100, first.GrandTotal);
        Assert.Equal(100, second.GrandTotal);
        _orders.Verify(repository => repository.GetOrdersByIdsAsync(
            It.Is<IReadOnlyCollection<string>>(ids => ids.Count == 2)), Times.Once);
        _orders.Verify(repository => repository.GetOrderByIdAsync(It.IsAny<string>()), Times.Never);

        first.OrderIds.Add("missing");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => DineInBillTotals.RecalculateAllAsync(_orders.Object, new[] { first }));
    }

    [Fact]
    public async Task AdminCanConvertTakeawayToStaffOrderIncludingPackagingAndReplacingDiscounts()
    {
        var order = new Order
        {
            Id = "staff-takeaway", OrderType = "pickup", Status = "delivered", PaymentStatus = "paid",
            PaymentMethod = "cash_at_counter", Subtotal = 100, PackagingCharge = 10, Total = 100,
            DiscountAmount = 5, LoyaltyDiscountAmount = 5, LoyaltyPointsUsed = 20, CouponCode = "OLD",
            Items = new() { new() { MenuItemId = MenuItemId, Name = "Tea", Quantity = 1, Price = 100, Total = 100 } }
        };
        _savedOrders.Add(order);
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct historical staff takeaway", isStaffOrder = true
        }, roleOverride: "admin"), order.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(order.IsStaffOrder);
        Assert.Equal(22, order.StaffDiscountAmount);
        Assert.Equal(22, order.DiscountAmount);
        Assert.Equal(88, order.Total);
        Assert.Null(order.CouponCode);
        Assert.Equal(0, order.LoyaltyPointsUsed);
        Assert.Equal(0, order.LoyaltyDiscountAmount);
        var collection = OrderPeriodCollection.Calculate(_savedOrders, new Dictionary<string, DineInSession>());
        Assert.Equal(88, collection.Cash);
        Assert.Equal(88, collection.Total);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconciliationPreservesWelcomeRedemptionWhenCouponFieldsAreCleared(bool family)
    {
        var order = new Order
        {
            Id = "welcome-order", OrderType = "pickup", Status = "delivered",
            CouponCode = "WELCOME15", DiscountAmount = 15, Subtotal = 100, Total = 85,
            Items = new() { new() { MenuItemId = MenuItemId, Name = "Tea", Quantity = 1, Price = 100, Total = 100 } }
        };
        _savedOrders.Add(order);
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct historical discount", clearCouponAndLoyalty = true, isFamilyOrder = family
        }, roleOverride: "admin"), order.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(order.CouponCode);
        Assert.Equal(family ? 30 : 0, order.DiscountAmount);
        Assert.Equal(family ? 70 : 100, order.Total);
        Assert.True(order.WelcomeCouponRedeemed);
    }

    [Fact]
    public async Task SharedDineInBillsRejectWelcomeCoupon()
    {
        await PlaceOrder("Asha");
        var response = await _function.ApplyCoupon(Request(new { couponCode = "WELCOME15" }), SessionId);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(WelcomeCouponPolicy.WebOnlyMessage, ReadBody(response).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("dine-in", null, 0)]
    [InlineData("dine-in", 9, 0)]
    [InlineData("pickup", null, 2)]
    [InlineData("pickup", 9, 9)]
    [InlineData("delivery", 9, 9)]
    public async Task AdminEditsCannotAddOrRetainPlatformChargesForDineIn(
        string orderType, int? requestedCharge, decimal expectedCharge)
    {
        var order = new Order
        {
            Id = "existing-order", OrderType = orderType, Status = "pending",
            Subtotal = 100, PlatformCharge = 2, Total = 102,
            Items = new() { new() { MenuItemId = MenuItemId, Name = "Tea", Quantity = 1, Price = 100, Total = 100 } }
        };
        _savedOrders.Add(order);

        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct platform charge", platformCharge = requestedCharge
        }, roleOverride: "admin"), order.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedCharge, order.PlatformCharge);
        Assert.Equal(100 + expectedCharge, order.Total);
    }

    [Theory]
    [InlineData("cash_at_counter", true)]
    [InlineData("upi-qr", true)]
    [InlineData("upi-qr", false)]
    public async Task AdminSpecialConversionUpdatesOnlySelectedRoundAndPreservesActualPartialCollections(string method, bool paid)
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        _session!.Status = paid ? "paid" : "active";
        _session.PaymentStatus = paid ? "paid" : "partially_paid";
        _session.AmountPaid = paid ? 200 : 50;
        _session.PaymentEntries = new() { new() { Amount = _session.AmountPaid, PaymentMethod = method, Status = "confirmed" } };
        foreach (var (staff, family) in new[] { (true, false), (false, true), (false, true), (false, false) })
        {
            var discount = staff ? 20 : family ? 30 : 0;
            var response = await _orderFunction.AdminReconcileOrder(Request(new
            {
                reason = "Correct historical special designation", isStaffOrder = staff, isFamilyOrder = family
            }, roleOverride: "admin"), order.Id!);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(staff, order.IsStaffOrder);
            Assert.Equal(family, order.IsFamilyOrder);
            Assert.Equal(staff ? 20 : 0, order.StaffDiscountAmount);
            Assert.Equal(family ? 30 : 0, order.FamilyDiscountAmount);
            Assert.Equal(discount, order.DiscountAmount);
            Assert.Equal(100 - discount, order.Total);
            Assert.False(_savedOrders[1].IsStaffOrder);
            Assert.False(_savedOrders[1].IsFamilyOrder);
            Assert.Equal(100, _savedOrders[1].Total);
            var expectedBill = 200 - discount;
            var expectedCollection = paid ? expectedBill : 50;
            Assert.Equal(expectedBill, _session.GrandTotal);
            Assert.Equal(expectedCollection, _session.AmountPaid);
            Assert.Equal(expectedCollection, _session.PaymentEntries.Sum(entry => entry.Amount));
            var collection = OrderPeriodCollection.Calculate(_savedOrders,
                new Dictionary<string, DineInSession> { [SessionId] = _session });
            Assert.Equal(expectedCollection, collection.Total);
            Assert.Equal(method == "upi-qr" ? expectedCollection : 0, collection.Upi);
            Assert.Equal(method == "cash_at_counter" ? expectedCollection : 0, collection.Cash);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpecialConversionCorrectsPaidSessionWhenReplacingCouponLeavesRoundTotalUnchanged(bool family)
    {
        var discount = family ? 30 : 20;
        var total = 100 - discount;
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.DiscountAmount = discount;
        order.CouponCode = "OLD";
        order.Total = total;
        _session!.DiscountAmount = 10;
        _session.CouponCode = "SESSION";
        _session.Status = _session.PaymentStatus = "paid";
        _session.GrandTotal = _session.AmountPaid = total - 10;
        _session.PaymentEntries = new() { new() { Amount = total - 10, PaymentMethod = "upi-qr", Status = "confirmed" } };
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Replace historical coupon with special pricing", isStaffOrder = !family, isFamilyOrder = family
        }, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(total, order.Total);
        Assert.Equal(discount, family ? order.FamilyDiscountAmount : order.StaffDiscountAmount);
        Assert.Equal(0, _session.DiscountAmount);
        Assert.Null(_session.CouponCode);
        Assert.Equal(total, _session.GrandTotal);
        Assert.Equal(total, _session.AmountPaid);
        Assert.Equal(total, _session.PaymentEntries.Sum(entry => entry.Amount));
    }

    [Theory]
    [InlineData("dine-in", "waiter", null, false, HttpStatusCode.Forbidden)]
    [InlineData("delivery", "admin", null, false, HttpStatusCode.BadRequest)]
    [InlineData("dine-in", "admin", 1, false, HttpStatusCode.BadRequest)]
    [InlineData("dine-in", "waiter", null, true, HttpStatusCode.Forbidden)]
    [InlineData("delivery", "admin", null, true, HttpStatusCode.BadRequest)]
    [InlineData("dine-in", "admin", 1, true, HttpStatusCode.BadRequest)]
    public async Task InvalidSpecialConversionIsRejectedBeforeSaving(string type, string role, int? manualTotal, bool family, HttpStatusCode expected)
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.OrderType = type;
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct special designation", isStaffOrder = !family, isFamilyOrder = family, manualTotalOverride = manualTotal
        }, roleOverride: role), order.Id!);
        Assert.Equal(expected, response.StatusCode);
        Assert.False(order.IsStaffOrder);
        Assert.False(order.IsFamilyOrder);
        Assert.Equal(100, order.Total);
        _orders.Verify(value => value.UpdateOrderAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task ReconciliationUpdatesSettledBillAndRecordedPaymentWithoutReopening()
    {
        await PlaceOrder("Asha");
        _session!.Status = "paid";
        _session.PaymentStatus = "paid";
        _session.AmountPaid = 100;
        _session.PaymentMethod = "upi-qr";

        var response = await Reconcile(_savedOrders[0], 2, manualTotal: 150);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(200, _session.Subtotal);
        Assert.Equal(150, _session.GrandTotal);
        Assert.Equal(150, _session.AmountPaid);
        Assert.Equal("paid", _session.Status);
        Assert.Equal("paid", _session.PaymentStatus);
        var bill = ReadBody(await _function.GetSessionBill(Request(new { }, roleOverride: "admin"), SessionId));
        Assert.Equal(0, bill.GetProperty("amountDue").GetDecimal());
        Assert.Equal(-50, bill.GetProperty("orderAdjustments").GetDecimal());
        Assert.Equal(150, _session.PaymentEntries.Sum(entry => entry.Amount));
    }

    [Theory]
    [InlineData(true, "upi-qr", 284)]
    [InlineData(false, "cash_at_counter", 100)]
    [InlineData(false, "cod", 100)]
    public async Task PaidSessionItemChangesUpdateBillPaidAndCollectionUsingSelectedMethod(bool addItem, string method, int expected)
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.Items.Add(new() { MenuItemId = "snack", Name = "Snack", Quantity = 1, Price = 121, Total = 121 });
        order.Subtotal = order.Total = 221;
        _session!.GrandTotal = _session.Subtotal = _session.AmountPaid = 221;
        _session.Status = _session.PaymentStatus = "paid";
        _session.PaymentEntries = new()
        {
            new() { Id = "cash", Amount = 100, PaymentMethod = "cash_at_counter", Status = "confirmed" },
            new() { Id = "upi", Amount = 121, PaymentMethod = "upi-qr", Status = "confirmed" },
            new() { Id = "pending", Amount = 10, PaymentMethod = "upi-qr", Status = "pending" }
        };
        var items = new List<AdminReconcileOrderItemRequest>
        {
            new() { MenuItemId = MenuItemId, Name = "Tea", Quantity = 1, BaseUnitPrice = 100 }
        };
        if (addItem)
        {
            items.Add(new() { MenuItemId = "snack", Name = "Snack", Quantity = 1, BaseUnitPrice = 121 });
            items.Add(new() { MenuItemId = "extra", Name = "Extra", Quantity = 1, BaseUnitPrice = 63 });
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var response = await _orderFunction.AdminReconcileOrder(Request(new
            {
                reason = "Correct historical paid bill items",
                paymentMethod = method,
                items
            }, roleOverride: "admin"), order.Id!);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(expected, _session.GrandTotal);
        Assert.Equal(expected, _session.AmountPaid);
        Assert.Equal("paid", _session.PaymentStatus);
        Assert.Equal("paid", _session.Status);
        Assert.Equal(10, _session.PaymentEntries.Single(entry => entry.Id == "pending").Amount);
        Assert.All(_session.PaymentEntries.Where(entry => entry.Status == "confirmed"), entry => Assert.True(entry.Amount >= 0));
        var audit = Assert.Single(_session.Timeline, entry => entry.EventType == "AdminReconciledPaidBill");
        Assert.Equal("221", audit.Metadata!["previousAmountPaid"]);
        var collection = OrderPeriodCollection.Calculate(_savedOrders,
            new Dictionary<string, DineInSession> { [SessionId] = _session });
        Assert.Equal(expected, collection.Total);
        Assert.Equal(method == "upi-qr" ? expected : 0, collection.Upi);
        Assert.Equal(method == "upi-qr" ? 0 : expected, collection.Cash);
        Assert.Equal(expected, collection.SessionPayments[SessionId].Total);
        Assert.Equal(expected, collection.SessionPayments[SessionId].GrandTotal);
    }

    [Fact]
    public async Task ResavingPreviouslyReconciledPaidBillRepairsStaleRecordedAmount()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.Items[0].Price = order.Items[0].Total = order.Subtotal = order.Total = 284;
        _session!.GrandTotal = 284;
        _session.Status = _session.PaymentStatus = "paid";
        _session.AmountPaid = 221;
        _session.PaymentEntries = new() { new() { Amount = 221, PaymentMethod = "upi-qr", Status = "confirmed" } };
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Repair earlier paid bill reconciliation",
            paymentMethod = "upi-qr",
            items = new[] { new { menuItemId = MenuItemId, name = "Tea", quantity = 1, baseUnitPrice = 284 } }
        }, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(284, _session.GrandTotal);
        Assert.Equal(284, _session.AmountPaid);
        Assert.Equal(284, _session.PaymentEntries.Sum(entry => entry.Amount));
    }

    [Fact]
    public async Task PaidBillCorrectionRequiresSelectedMethodForSplitPaymentsBeforeSaving()
    {
        await PlaceOrder("Asha");
        _session!.PaymentStatus = "paid";
        _session.AmountPaid = 100;
        _session.PaymentEntries = new()
        {
            new() { Amount = 40, PaymentMethod = "cash_at_counter", Status = "confirmed" },
            new() { Amount = 60, PaymentMethod = "upi-qr", Status = "confirmed" }
        };
        var response = await Reconcile(_savedOrders[0], 2);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Choose Cash/COD or UPI", ReadBody(response).GetProperty("error").GetString());
        _orders.Verify(value => value.UpdateOrderAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task CancellingTheOnlyPaidRoundClearsItsRecordedCollectionWithoutNegativeEntries()
    {
        await PlaceOrder("Asha");
        _session!.PaymentStatus = _session.Status = "paid";
        _session.AmountPaid = 100;
        _session.PaymentEntries = new() { new() { Amount = 100, PaymentMethod = "upi-qr", Status = "confirmed" } };
        var response = await Reconcile(_savedOrders[0], 1, status: "cancelled");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, _session.GrandTotal);
        Assert.Equal(0, _session.AmountPaid);
        Assert.Equal(0, Assert.Single(_session.PaymentEntries).Amount);
    }

    [Fact]
    public async Task ReconciliationExcludesCancelledRoundsFromTheBill()
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");

        var response = await Reconcile(_savedOrders[0], 1, status: "cancelled");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100, _session!.GrandTotal);
    }

    [Theory]
    [InlineData("cash_at_counter", 110, 0, "admin")]
    [InlineData("cod", 110, 0, "admin")]
    [InlineData("upi-qr", 0, 110, "admin")]
    [InlineData("cash_at_counter", 110, 0, "manager")]
    [InlineData("cod", 110, 0, "manager")]
    [InlineData("upi-qr", 0, 110, "manager")]
    public async Task ReconciliationReclassifiesFullSessionAndHistoricalCollections(string method, int cash, int upi, string reportRole)
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        _session!.AmountPaid = 110;
        _session.PaymentStatus = "partially_paid";
        _session.PaymentMethod = "cash_at_counter";
        _session.PaymentEntries = new()
        {
            new() { Id = "cash", Amount = 30, PaymentMethod = "cash_at_counter", Status = "confirmed" },
            new() { Id = "upi", Amount = 70, PaymentMethod = "upi-qr", Status = "confirmed" },
            new() { Id = "pending", Amount = 90, PaymentMethod = "upi-qr", Status = "pending" }
        };
        var order = _savedOrders[0];
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct historic payment method",
            paymentMethod = method
        }, roleOverride: "admin"), order.Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(110, _session.AmountPaid);
        Assert.Equal("partially_paid", _session.PaymentStatus);
        Assert.Equal("upi-qr", _session.PaymentEntries.Single(entry => entry.Id == "pending").PaymentMethod);
        var audit = Assert.Single(_session.Timeline, entry => entry.EventType == "AdminReconciledPaymentMethod");
        Assert.Equal("cash_at_counter", audit.Metadata!["previousSessionMethod"]);
        _orders.Verify(value => value.TryUpdateDineInSessionTotalsAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime>(), true), Times.Once);

        var start = new DateTime(2026, 11, 8);
        _users.Setup(value => value.GetUserByIdAsync(WaiterId))
            .ReturnsAsync(new User { Id = WaiterId, AssignedOutlets = new() { OutletId } });
        _orders.Setup(value => value.GetAllOrdersAsync(OutletId, 1, 500, start, start.AddDays(1)))
            .ReturnsAsync(_savedOrders);
        _orders.Setup(value => value.GetDineInSessionsByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync(new List<DineInSession> { _session });
        var request = Request(new { }, roleOverride: reportRole);
        request.Headers.Add("X-Outlet-Id", OutletId);
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString("from=2026-11-08&to=2026-11-08"));
        var report = ReadBody(await _orderFunction.GetOrderPeriodCollection(request));
        Assert.Equal(cash, report.GetProperty("cash").GetDecimal());
        Assert.Equal(upi, report.GetProperty("upi").GetDecimal());
        Assert.Equal(110, report.GetProperty("total").GetDecimal());
        var session = report.GetProperty("sessionPayments").GetProperty(SessionId);
        Assert.Equal(cash, session.GetProperty("cash").GetDecimal());
        Assert.Equal(upi, session.GetProperty("upi").GetDecimal());
        Assert.Equal(0, session.GetProperty("unallocated").GetDecimal());
    }

    [Fact]
    public async Task ReconciliationCanRepairPreviouslySavedMethodAndRetryWithoutAddingCollection()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.PaymentMethod = "upi-qr";
        _session!.AmountPaid = 40;
        _session.PaymentEntries = new();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var response = await _orderFunction.AdminReconcileOrder(Request(new
            {
                reason = "Repair earlier reconciliation",
                paymentMethod = "upi-qr",
                reconcileSessionPaymentMethod = true
            }, roleOverride: "admin"), order.Id!);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(40, Assert.Single(_session.PaymentEntries).Amount);
        Assert.Equal("upi-qr", _session.PaymentEntries[0].PaymentMethod);
        Assert.Equal(40, _session.AmountPaid);
    }

    [Fact]
    public async Task ReconciliationPreservesSplitPaymentsWhenOrderMethodDoesNotChange()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.PaymentMethod = "cash_at_counter";
        _session!.AmountPaid = 100;
        _session.PaymentEntries = new()
        {
            new() { Amount = 30, PaymentMethod = "cash_at_counter", Status = "confirmed" },
            new() { Amount = 70, PaymentMethod = "upi-qr", Status = "confirmed" }
        };
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct only bill amount",
            paymentMethod = order.PaymentMethod,
            manualTotalOverride = 150
        }, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(70, _session.PaymentEntries.Single(entry => entry.PaymentMethod == "upi-qr").Amount);
        Assert.Equal(100, _session.AmountPaid);
        Assert.Equal(150, _session.GrandTotal);
        _orders.Verify(value => value.TryUpdateDineInSessionTotalsAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime>(), false), Times.Once);
    }

    [Theory]
    [InlineData(1, false, 285)]
    [InlineData(2, false, 185)]
    [InlineData(1, true, 245)]
    [InlineData(2, true, 165)]
    public async Task ItemCancellationUpdatesMultiRoundDuesWithoutChangingPayments(
        int quantity, bool staffOrder, decimal expectedTotal)
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.UserId = CustomerId;
        order.Items[0].Quantity = 3;
        order.Items[0].Total = order.Subtotal = order.Total = 300;
        order.IsStaffOrder = staffOrder;
        OrderDiscountPolicy.Apply(order);
        await PlaceOrder("Asha");
        _session!.DiscountAmount = 10;
        _session.LoyaltyDiscountAmount = 5;
        _session.AmountPaid = 50;
        _session.PaymentStatus = "partially_paid";
        _session.PaymentEntries = new() {
            new() { Amount = 50, PaymentMethod = "cash_at_counter", Status = "confirmed" }
        };

        var response = await _orderFunction.CancelOrderItem(
            Request(new { quantity }, isWaiter: false), order.Id!, MenuItemId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, order.PlatformCharge);
        Assert.Equal(expectedTotal, _session.GrandTotal);
        Assert.Equal(50, _session.AmountPaid);
        Assert.Equal(50, Assert.Single(_session.PaymentEntries).Amount);
        Assert.Equal("partially_paid", _session.PaymentStatus);
        _orders.Verify(value => value.TryUpdateDineInSessionTotalsAsync(
            It.IsAny<DineInSession>(), It.IsAny<DateTime>(), false), Times.Once);
        var payments = ReadBody(await _function.GetCashierPendingDineInPayments(Request(new { }, roleOverride: "admin")));
        Assert.Equal(expectedTotal - 50, payments.GetProperty("sessions")[0].GetProperty("amountDue").GetDecimal());
        var floor = ReadBody(await _floor.GetFloor(Request(new { }, roleOverride: "admin")));
        Assert.Equal(expectedTotal - 50, floor.GetProperty("data")[0].GetProperty("amountDue").GetDecimal());
    }

    [Fact]
    public async Task RemovingAnEntireItemUpdatesTheSessionAndKeepsTheOtherItem()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.UserId = CustomerId;
        order.Items.Add(new() { MenuItemId = "snack", Name = "Snack", Quantity = 1, Price = 60, Total = 60 });
        order.Subtotal = order.Total = _session!.GrandTotal = 160;

        var response = await _orderFunction.CancelOrderItem(
            Request(new { quantity = 1 }, isWaiter: false), order.Id!, MenuItemId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("snack", Assert.Single(order.Items).MenuItemId);
        Assert.Equal(60, _session.GrandTotal);
    }

    [Theory]
    [InlineData(40, 45)]
    [InlineData(100, 0)]
    public async Task DuesReadsRecalculateAlreadyStaleSessionsWithoutWritingOrChangingCollections(
        decimal paid, decimal expectedDue)
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        _savedOrders[1].Status = "cancelled";
        _session!.DiscountAmount = 10;
        _session.LoyaltyDiscountAmount = 5;
        _session.AmountPaid = paid;
        _session.PaymentEntries = new() {
            new() { Amount = paid, Status = "confirmed", PaymentMethod = "cash_at_counter" },
            new() { Amount = 10, Status = "pending", PaymentMethod = "upi-qr" }
        };
        _orders.Invocations.Clear();

        _session.GrandTotal = 200;
        var cashierResponse = await _function.GetCashierPendingDineInPayments(Request(new { }, roleOverride: "admin"));
        Assert.Equal(HttpStatusCode.OK, cashierResponse.StatusCode);
        var cashier = ReadBody(cashierResponse);
        Assert.Equal(85, cashier.GetProperty("sessions")[0].GetProperty("grandTotal").GetDecimal());
        Assert.Equal(expectedDue, cashier.GetProperty("sessions")[0].GetProperty("amountDue").GetDecimal());
        Assert.Equal(expectedDue, cashier.GetProperty("payments")[0].GetProperty("amountDue").GetDecimal());
        Assert.Equal(10, cashier.GetProperty("payments")[0].GetProperty("pendingPayment").GetProperty("amount").GetDecimal());

        _session.GrandTotal = 200;
        var floorResponse = await _floor.GetFloor(Request(new { }, roleOverride: "admin"));
        Assert.Equal(HttpStatusCode.OK, floorResponse.StatusCode);
        var floor = ReadBody(floorResponse).GetProperty("data")[0];
        Assert.Equal(85, floor.GetProperty("grandTotal").GetDecimal());
        Assert.Equal(expectedDue, floor.GetProperty("amountDue").GetDecimal());
        Assert.Equal(paid, _session.AmountPaid);
        Assert.Equal(paid + 10, _session.PaymentEntries.Sum(entry => entry.Amount));
        _orders.Verify(value => value.UpdateDineInSessionAsync(It.IsAny<DineInSession>()), Times.Never);
        _orders.Verify(value => value.TryUpdateDineInSessionTotalsAsync(
            It.IsAny<DineInSession>(), It.IsAny<DateTime>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task ItemCancellationDoesNotModifyAnOrderDuringTablePaymentProcessing()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.UserId = CustomerId;
        order.Items[0].Quantity = 2;
        _session!.PaymentStatus = "processing";

        var response = await _orderFunction.CancelOrderItem(
            Request(new { quantity = 1 }, isWaiter: false), order.Id!, MenuItemId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(2, order.Items[0].Quantity);
        _orders.Verify(value => value.UpdateOrderAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task ItemCancellationReportsWhenItsSavedChangeCannotSynchronizeTheBill()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.UserId = CustomerId;
        order.Items[0].Quantity = 2;
        _orders.Setup(value => value.TryUpdateDineInSessionTotalsAsync(
            It.IsAny<DineInSession>(), It.IsAny<DateTime>(), false)).ReturnsAsync(false);

        var response = await _orderFunction.CancelOrderItem(
            Request(new { quantity = 1 }, isWaiter: false), order.Id!, MenuItemId);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("do not repeat the cancellation", ReadBody(response).GetProperty("error").GetString());
        _orders.Verify(value => value.UpdateOrderAsync(order), Times.Once);
        _orders.Verify(value => value.TryUpdateDineInSessionTotalsAsync(
            It.IsAny<DineInSession>(), It.IsAny<DateTime>(), false), Times.Exactly(5));
    }

    [Fact]
    public async Task ReconciliationRetriesPaymentCorrectionAgainstTheLatestCollection()
    {
        await PlaceOrder("Asha");
        _session!.AmountPaid = 40;
        _session.PaymentEntries = new() { new() { Amount = 40, PaymentMethod = "cash_at_counter", Status = "confirmed" } };
        _orders.Setup(value => value.GetDineInSessionByIdAsync(SessionId))
            .ReturnsAsync(() => BsonSerializer.Deserialize<DineInSession>(_session.ToBson()));
        var attempts = 0;
        _orders.Setup(value => value.TryUpdateDineInSessionTotalsAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime>(), true))
            .ReturnsAsync((DineInSession session, DateTime _, bool _) =>
            {
                if (++attempts == 1)
                {
                    _session.AmountPaid += 10;
                    _session.PaymentEntries.Add(new() { Amount = 10, PaymentMethod = "cash_at_counter", Status = "confirmed" });
                    _session.UpdatedAt = _session.UpdatedAt.AddSeconds(1);
                    return false;
                }
                _session = session;
                return true;
            });
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct historical payment method",
            paymentMethod = "upi-qr"
        }, roleOverride: "admin"), _savedOrders[0].Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, attempts);
        Assert.Equal(50, _session.AmountPaid);
        Assert.Equal(50, _session.PaymentEntries.Sum(entry => entry.Amount));
        Assert.All(_session.PaymentEntries, entry => Assert.Equal("upi-qr", entry.PaymentMethod));
        Assert.Single(_session.Timeline, entry => entry.EventType == "AdminReconciledPaymentMethod");
    }

    [Fact]
    public async Task ReconciliationCorrectsTheFinalMergedSession()
    {
        await PlaceOrder("Asha");
        var original = _session!;
        var merged = new DineInSession
        {
            Id = "666666666666666666666666", OutletId = OutletId,
            OrderIds = new(original.OrderIds), AmountPaid = 100,
            PaymentEntries = new() { new() { Amount = 100, PaymentMethod = "cash_at_counter", Status = "confirmed" } }
        };
        original.MergedIntoSessionId = merged.Id;
        _orders.Setup(value => value.GetDineInSessionByIdAsync(SessionId)).ReturnsAsync(original);
        _orders.Setup(value => value.GetDineInSessionByIdAsync(merged.Id)).ReturnsAsync(merged);
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct merged table collection",
            paymentMethod = "upi-qr"
        }, roleOverride: "admin"), _savedOrders[0].Id!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(merged.Id, _session!.Id);
        Assert.Equal("upi-qr", Assert.Single(_session.PaymentEntries).PaymentMethod);
        Assert.Empty(original.PaymentEntries);
    }

    [Fact]
    public async Task ReconciliationPreservesKitchenStateForUnchangedItems()
    {
        await PlaceOrder("Asha");
        var original = _savedOrders[0].Items[0];
        original.KitchenStatus = "served";
        original.ServedByUserId = WaiterId;
        original.ServedAt = DateTime.UtcNow;

        var response = await Reconcile(_savedOrders[0], 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var item = Assert.Single(_savedOrders[0].Items);
        Assert.Equal("served", item.KitchenStatus);
        Assert.Equal(WaiterId, item.ServedByUserId);
        Assert.Equal(original.ServedAt, item.ServedAt);
    }

    [Fact]
    public async Task AddingAndRemovingItemsRecalculatesTheTableBalance()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Add missing item",
            items = new[]
            {
                new { menuItemId = MenuItemId, name = "Tea", quantity = 1, baseUnitPrice = 100 },
                new { menuItemId = "second", name = "Snack", quantity = 1, baseUnitPrice = 50 }
            }
        }, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(150, _session!.GrandTotal);

        response = await Reconcile(order, 1);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100, _session.GrandTotal);
    }

    [Fact]
    public async Task ReconciliationRetriesWhenSessionChangesDuringCalculation()
    {
        await PlaceOrder("Asha");
        var attempts = 0;
        _orders.Setup(value => value.TryUpdateDineInSessionTotalsAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime>(), false))
            .ReturnsAsync((DineInSession session, DateTime _, bool _) =>
            {
                if (++attempts == 1)
                {
                    session.AmountPaid = 30;
                    session.UpdatedAt = session.UpdatedAt.AddSeconds(1);
                    return false;
                }
                _session = session;
                return true;
            });

        var response = await Reconcile(_savedOrders[0], 2);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, attempts);
        Assert.Equal(30, _session!.AmountPaid);
        Assert.Equal(200, _session.GrandTotal);
    }

    [Fact]
    public async Task ReconciliationReportsWhenBillCannotBeUpdatedAfterOrderWasSaved()
    {
        await PlaceOrder("Asha");
        _orders.Setup(value => value.TryUpdateDineInSessionTotalsAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime>(), false))
            .ReturnsAsync(false);

        var response = await Reconcile(_savedOrders[0], 2);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("order was saved", ReadBody(response).GetProperty("error").GetString());
        _orders.Verify(value => value.TryUpdateDineInSessionTotalsAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime>(), false), Times.Exactly(5));
    }

    [Fact]
    public async Task ReconciliationDoesNotSaveWhenPaymentIsProcessing()
    {
        await PlaceOrder("Asha");
        _session!.PaymentStatus = "processing";

        var response = await Reconcile(_savedOrders[0], 2);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        _orders.Verify(value => value.UpdateOrderAsync(It.IsAny<Order>()), Times.Never);
    }

    private Task<HttpResponseData> Reconcile(Order order, int quantity, int? manualTotal = null, string? status = null) =>
        _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct bill items",
            status = status ?? order.Status,
            manualTotalOverride = manualTotal,
            items = new[] { new { menuItemId = MenuItemId, name = "Tea", quantity, baseUnitPrice = 100 } }
        }, roleOverride: "admin"), order.Id!);

    [Fact]
    public async Task HappyHourQuoteReturnsTablePricingWithoutPackagingOrPlatformCharges()
    {
        var quote = new HappyHourCouponFunction(_menu.Object, Mock.Of<IOperationsRepository>(),
            _auth, NullLoggerFactory.Instance, _happyHourClock);
        var response = await quote.Quote(Request(new HappyHourCouponQuoteRequest {
            OutletId = OutletId, Pricing = "dine-in",
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = ReadBody(response);
        Assert.Equal(100m, body.GetProperty("subtotal").GetDecimal());
        Assert.Equal(10m, body.GetProperty("discountAmount").GetDecimal());
        Assert.Equal(90m, body.GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task HappyHourDoesNotOverwriteAChangedTableOrReportKitchenSuccess()
    {
        await PlaceOrder(null);
        _orders.Setup(value => value.UpdateDineInSessionAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime?>())).ReturnsAsync(false);
        _messages.Clear();
        var response = await _function.PlaceDineInOrder(Request(HappyHourRound()));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("do not resubmit", ReadBody(response).GetProperty("error").GetString());
        Assert.Equal(2, _savedOrders.Count);
        Assert.Empty(_messages);
    }

    [Fact]
    public async Task WaiterCanApplyHappyHourToANewTableAndLaterRoundsWithoutDoubleDiscounting()
    {
        var response = await _function.PlaceDineInOrder(Request(HappyHourRound()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("HAPPY10", _session!.CouponCode);
        Assert.Equal(10m, _session.DiscountAmount);
        Assert.Equal(90m, _session.GrandTotal);
        Assert.Equal(100m, Assert.Single(_savedOrders).Total);
        await PlaceOrder(null);
        Assert.Equal(20m, _session.DiscountAmount);
        Assert.Equal(180m, _session.GrandTotal);
    }

    [Theory]
    [InlineData("coupon", HttpStatusCode.Conflict)]
    [InlineData("loyalty", HttpStatusCode.BadRequest)]
    [InlineData("payment", HttpStatusCode.Conflict)]
    [InlineData("pending-payment", HttpStatusCode.Conflict)]
    [InlineData("bill", HttpStatusCode.Conflict)]
    [InlineData("expired", HttpStatusCode.Conflict)]
    [InlineData("price", HttpStatusCode.Conflict)]
    [InlineData("eligibility", HttpStatusCode.Conflict)]
    [InlineData("staff", HttpStatusCode.BadRequest)]
    [InlineData("family", HttpStatusCode.BadRequest)]
    public async Task WaiterHappyHourRejectsConflictsBeforeSavingTheRound(string conflict, HttpStatusCode expected)
    {
        await PlaceOrder(null);
        var request = HappyHourRound();
        switch (conflict)
        {
            case "coupon": _session!.CouponCode = "OTHER"; break;
            case "loyalty": _session!.LoyaltyPointsUsed = 1; break;
            case "payment": _session!.AmountPaid = 10; break;
            case "pending-payment": _session!.PaymentEntries.Add(new() { Status = "pending" }); break;
            case "bill": _session!.Status = "bill_requested"; break;
            case "expired": _happyHourClock.Now = new(2026, 12, 5, 11, 0, 0, TimeSpan.Zero); break;
            case "price": request.ExpectedHappyHourSubtotal = 99; break;
            case "eligibility": request.ExpectedHappyHourDiscount = 5; break;
            case "staff": request.IsStaffOrder = true; break;
            case "family": request.IsFamilyOrder = true; break;
        }
        var response = await _function.PlaceDineInOrder(Request(request));
        Assert.Equal(expected, response.StatusCode);
        Assert.Single(_savedOrders);
        Assert.NotEmpty(ReadBody(response).GetProperty("error").GetString()!);
    }

    [Fact]
    public async Task HappyHourRejectionsDoNotOpenAnEmptyTabOrPermitQrCustomersToApplyIt()
    {
        var request = HappyHourRound();
        var forbidden = await _function.PlaceDineInOrder(Request(request, isWaiter: false));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        request.ExpectedHappyHourTotal = 1;
        var stale = await _function.PlaceDineInOrder(Request(request));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Null(_session);
        Assert.Empty(_savedOrders);
    }

    [Fact]
    public async Task HappyHourRejectsComboOnlyRounds()
    {
        _menu.Setup(value => value.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), OutletId))
            .ReturnsAsync(new List<CafeMenuItem> {
                new() { Id = MenuItemId, Name = "Combo", IsAvailable = true, DineInPrice = 100, SubCategoryId = "combo" }
            });
        _menu.Setup(value => value.GetSubCategoriesAsync(OutletId))
            .ReturnsAsync(new List<MenuSubCategory> { new() { Id = "combo", Name = "COMBOS" } });
        var response = await _function.PlaceDineInOrder(Request(HappyHourRound()));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("non-combo", ReadBody(response).GetProperty("error").GetString());
        Assert.Null(_session);
    }

    [Fact]
    public async Task HappyHourRequiresAReviewedQuoteAndPreservesStaffAndFamilyRounds()
    {
        var missingQuote = HappyHourRound();
        missingQuote.ExpectedHappyHourDiscount = null;
        Assert.Equal(HttpStatusCode.Conflict,
            (await _function.PlaceDineInOrder(Request(missingQuote))).StatusCode);
        Assert.Null(_session);
        foreach (var family in new[] { false, true })
        {
            var specialRound = HappyHourRound();
            specialRound.CouponCode = null;
            specialRound.IsStaffOrder = !family;
            specialRound.IsFamilyOrder = family;
            Assert.Equal(HttpStatusCode.Created,
                (await _function.PlaceDineInOrder(Request(specialRound))).StatusCode);
        }
        await PlaceOrder(null);
        Assert.Equal(HttpStatusCode.Created,
            (await _function.PlaceDineInOrder(Request(HappyHourRound()))).StatusCode);
        Assert.Equal(20m, _session!.DiscountAmount);
        Assert.Equal(330m, _session.GrandTotal);
        Assert.Equal(80m, _savedOrders[0].Total);
        Assert.Equal(70m, _savedOrders[1].Total);
    }

    private static CreateOrderRequest HappyHourRound() => new()
    {
        OutletId = OutletId, TableNumber = "T1", CouponCode = "HAPPY10",
        ExpectedHappyHourDiscount = 10, ExpectedHappyHourSubtotal = 100, ExpectedHappyHourTotal = 90,
        Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
    };

    [Fact]
    public async Task ReconciliationRetainsHappyHourAndRecalculatesAnOrdersDiscount()
    {
        await PlaceOrder(null);
        var order = Assert.Single(_savedOrders);
        order.DineInSessionId = null;
        order.OrderType = "pickup";
        order.CouponCode = "HAPPY10";
        order.Items[0].HappyHourEligible = true;
        order.DiscountAmount = 10;
        order.Total = 90;
        _menu.Setup(value => value.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), OutletId))
            .ReturnsAsync(new List<CafeMenuItem>());

        var response = await Reconcile(order, 2);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("HAPPY10", order.CouponCode);
        Assert.Equal(20m, order.DiscountAmount);
        Assert.Equal(180m, order.Total);
        Assert.True(order.Items[0].HappyHourEligible);
    }

    [Fact]
    public async Task ReconciliationUpdatesHappyHourTableSnapshotsAndHistoricalPaidTotals()
    {
        await _function.PlaceDineInOrder(Request(HappyHourRound()));
        var order = Assert.Single(_savedOrders);
        _session!.Status = "paid";
        _session.PaymentStatus = "paid";
        _session.PaymentMethod = "cash_at_counter";
        _session.AmountPaid = 90;
        _session.PaymentEntries.Add(new() { Amount = 90, PaymentMethod = "cash_at_counter", Status = "confirmed" });
        _happyHourClock.Now = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);

        var response = await Reconcile(order, 2);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(200m, order.Total);
        Assert.Equal("HAPPY10", _session.CouponCode);
        Assert.Equal(20m, _session.DiscountAmount);
        Assert.Equal(180m, _session.GrandTotal);
        Assert.Equal(180m, _session.AmountPaid);
        Assert.Equal(180m, _session.PaymentEntries.Sum(entry => entry.Amount));
    }

    [Fact]
    public async Task ReconciliationExcludesNewComboItemsFromTheHappyHourTableBill()
    {
        await _function.PlaceDineInOrder(Request(HappyHourRound()));
        var order = Assert.Single(_savedOrders);
        const string comboId = "666666666666666666666666";
        _menu.Setup(value => value.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), OutletId))
            .ReturnsAsync(new List<CafeMenuItem> {
                new() { Id = comboId, SubCategoryId = "combo" }
            });
        _menu.Setup(value => value.GetSubCategoriesAsync(OutletId))
            .ReturnsAsync(new List<MenuSubCategory> { new() { Id = "combo", Name = "COMBOS" } });
        var response = await _orderFunction.AdminReconcileOrder(Request(new AdminReconcileOrderRequest {
            Reason = "Add missing combo item",
            Items = new() {
                new() { MenuItemId = MenuItemId, Name = "Tea", Quantity = 2, BaseUnitPrice = 100 },
                new() { MenuItemId = comboId, Name = "Combo", Quantity = 1, BaseUnitPrice = 300 }
            }
        }, roleOverride: "admin"), order.Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(20m, _session!.DiscountAmount);
        Assert.Equal(480m, _session.GrandTotal);
        Assert.False(_session.HappyHourEligibility![$"{order.Id}:{comboId}"]);
        Assert.True(_session.HappyHourEligibility[$"{order.Id}:{MenuItemId}"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReconciliationCanReplaceOneHappyHourRoundWithStaffOrFamilyPricing(bool family)
    {
        await _function.PlaceDineInOrder(Request(HappyHourRound()));
        await PlaceOrder(null);
        var order = _savedOrders[0];
        var response = await _orderFunction.AdminReconcileOrder(Request(new AdminReconcileOrderRequest {
            Reason = "Correct special pricing",
            IsStaffOrder = !family, IsFamilyOrder = family,
            Items = new() { new() { MenuItemId = MenuItemId, Name = "Tea", Quantity = 1, BaseUnitPrice = 100 } }
        }, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(10m, _session!.DiscountAmount);
        Assert.Equal(family ? 160m : 170m, _session.GrandTotal);
    }

    [Theory]
    [InlineData("total")]
    [InlineData("discount")]
    [InlineData("loyalty")]
    public async Task ReconciliationDoesNotStackManualDiscountsWithTableHappyHour(string correction)
    {
        await _function.PlaceDineInOrder(Request(HappyHourRound()));
        var order = Assert.Single(_savedOrders);
        var request = new AdminReconcileOrderRequest { Reason = "Correct table bill charges" };
        if (correction == "total") request.ManualTotalOverride = 1;
        if (correction == "discount") request.DiscountAmount = 5;
        if (correction == "loyalty") request.LoyaltyDiscountAmount = 5;
        var response = await _orderFunction.AdminReconcileOrder(Request(request, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(90m, _session!.GrandTotal);
    }

    [Fact]
    public async Task ReconciliationRejectsUnknownHappyHourItemsAndManualOverridesButAllowsExplicitClearing()
    {
        await PlaceOrder(null);
        var order = Assert.Single(_savedOrders);
        order.DineInSessionId = null;
        order.OrderType = "pickup";
        order.CouponCode = "HAPPY10";
        order.Items[0].HappyHourEligible = true;
        order.DiscountAmount = 10;
        order.Total = 90;
        Assert.Equal(HttpStatusCode.BadRequest, (await Reconcile(order, 2, manualTotal: 1)).StatusCode);

        _orders.Invocations.Clear();
        _menu.Setup(value => value.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), OutletId))
            .ReturnsAsync(new List<CafeMenuItem>());
        var invalid = await _orderFunction.AdminReconcileOrder(Request(new AdminReconcileOrderRequest {
            Reason = "Add unknown item",
            Items = new() { new() { MenuItemId = "missing", Name = "Unknown", Quantity = 1, BaseUnitPrice = 100 } }
        }, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
        _orders.Verify(value => value.UpdateOrderAsync(It.IsAny<Order>()), Times.Never);

        var cleared = await _orderFunction.AdminReconcileOrder(Request(new AdminReconcileOrderRequest {
            Reason = "Explicitly remove coupon",
            ClearCouponAndLoyalty = true,
            Items = new() { new() { MenuItemId = MenuItemId, Name = "Tea", Quantity = 2, BaseUnitPrice = 100 } }
        }, roleOverride: "admin"), order.Id!);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(order.CouponCode);
        Assert.Equal(0m, order.DiscountAmount);
        Assert.Equal(200m, order.Total);
    }

    [Fact]
    public async Task TableSwitchesReplaceDiscountsAcrossEveryRoundAndPrintedBillFields()
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        foreach (var (type, total, savings) in new[] {
            ("staff", 160m, 40m), ("family", 140m, 60m), ("happy10", 180m, 20m), ("none", 200m, 0m)
        })
        {
            var response = await SetTableDiscount(type);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var bill = ReadBody(response).GetProperty("session");
            Assert.Equal(type, bill.GetProperty("tableDiscountType").GetString());
            Assert.Equal(total, bill.GetProperty("grandTotal").GetDecimal());
            Assert.Equal(type == "staff" ? savings : 0, bill.GetProperty("staffDiscountAmount").GetDecimal());
            Assert.Equal(type == "family" ? savings : 0, bill.GetProperty("familyDiscountAmount").GetDecimal());
            Assert.Equal(type == "happy10" ? savings : 0, bill.GetProperty("discountAmount").GetDecimal());
            Assert.All(_savedOrders, round => {
                Assert.Equal(type == "staff", round.IsStaffOrder);
                Assert.Equal(type == "family", round.IsFamilyOrder);
                Assert.Null(round.CouponCode);
                Assert.Equal(0, round.LoyaltyDiscountAmount);
            });
        }
    }

    [Theory]
    [InlineData("staff", true, 80)]
    [InlineData("staff", false, 80)]
    [InlineData("family", true, 70)]
    [InlineData("family", false, 70)]
    [InlineData("happy10", true, 90)]
    [InlineData("happy10", false, 90)]
    public async Task LaterWaiterAndQrRoundsInheritTheWholeTableSelection(string type, bool waiter, decimal expected)
    {
        await PlaceOrder("Asha");
        Assert.Equal(HttpStatusCode.OK, (await SetTableDiscount(type)).StatusCode);
        _session!.UserId = CustomerId;
        _happyHourClock.Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var response = await _function.PlaceDineInOrder(Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1", TableDiscountType = waiter ? type : null,
            ExpectedHappyHourSubtotal = type == "happy10" ? 100 : null,
            ExpectedHappyHourDiscount = type == "happy10" ? 10 : null,
            ExpectedHappyHourTotal = type == "happy10" ? 90 : null,
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }, isWaiter: waiter));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(expected * 2, _session.GrandTotal);
        Assert.Equal(type == "staff", _savedOrders[1].IsStaffOrder);
        Assert.Equal(type == "family", _savedOrders[1].IsFamilyOrder);
    }

    [Theory]
    [InlineData("paid", 0)]
    [InlineData("processing", 0)]
    [InlineData("partially_paid", 1)]
    [InlineData("pending_cash", 0)]
    [InlineData("pending_verification", 0)]
    [InlineData("unpaid", 1)]
    public async Task TableDiscountChangesRejectPaidAndInProgressPayments(string status, decimal paid)
    {
        await PlaceOrder("Asha");
        _session!.PaymentStatus = status;
        _session.AmountPaid = paid;
        Assert.Equal(HttpStatusCode.Conflict, (await SetTableDiscount("family")).StatusCode);
        Assert.False(_savedOrders[0].IsFamilyOrder);
        _orders.Verify(value => value.TrySetDineInTableDiscountAsync(It.IsAny<DineInSession>(),
            It.IsAny<IReadOnlyCollection<Order>>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyDictionary<string, DateTime>>()), Times.Never);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("confirmed")]
    public async Task TableDiscountChangesAlsoCheckPaymentEntries(string status)
    {
        await PlaceOrder("Asha");
        _session!.PaymentEntries.Add(new() { Amount = 50, Status = status });
        Assert.Equal(HttpStatusCode.Conflict, (await SetTableDiscount("staff")).StatusCode);
        Assert.False(_savedOrders[0].IsStaffOrder);
    }

    [Fact]
    public async Task RetainingHappyHourQuotesComboDraftsAfterTheWindowWithoutRewritingRounds()
    {
        await PlaceOrder("Asha");
        await SetTableDiscount("happy10");
        _happyHourClock.Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        _menu.Setup(value => value.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), OutletId))
            .ReturnsAsync(new List<CafeMenuItem> {
                new() { Id = MenuItemId, IsAvailable = true, DineInPrice = 100 },
                new() { Id = "combo", IsAvailable = true, DineInPrice = 200, SubCategoryId = "combo-category" }
            });
        _menu.Setup(value => value.GetSubCategoriesAsync(OutletId))
            .ReturnsAsync(new List<MenuSubCategory> { new() { Id = "combo-category", Name = "Combos" } });
        var quote = await SetTableDiscount("happy10", new() { new() { MenuItemId = "combo", Quantity = 1 } });
        Assert.Equal(HttpStatusCode.OK, quote.StatusCode);
        Assert.Equal(0, ReadBody(quote).GetProperty("roundDiscountAmount").GetDecimal());
        Assert.Equal(200, ReadBody(quote).GetProperty("roundTotal").GetDecimal());
        _savedOrders[0].Status = "cancelled";
        DineInBillTotals.Apply(_session!, _savedOrders);
        Assert.Equal(HttpStatusCode.OK, (await SetTableDiscount("happy10",
            new() { new() { MenuItemId = "combo", Quantity = 1 } })).StatusCode);
        var order = await _function.PlaceDineInOrder(Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1", TableDiscountType = "happy10", CouponCode = "HAPPY10",
            ExpectedHappyHourSubtotal = 200, ExpectedHappyHourDiscount = 0, ExpectedHappyHourTotal = 200,
            Items = new() { new() { MenuItemId = "combo", Quantity = 1 } }
        }));
        Assert.Equal(HttpStatusCode.Created, order.StatusCode);
        Assert.Equal(200, _session!.GrandTotal);
        _orders.Verify(value => value.TrySetDineInTableDiscountAsync(It.IsAny<DineInSession>(),
            It.IsAny<IReadOnlyCollection<Order>>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyDictionary<string, DateTime>>()), Times.Once);
    }

    [Fact]
    public async Task NewHappyHourSwitchOutsideWindowKeepsThePreviousDiscount()
    {
        await PlaceOrder("Asha");
        await SetTableDiscount("staff");
        _happyHourClock.Now = new(2026, 12, 5, 11, 0, 0, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.Conflict, (await SetTableDiscount("happy10")).StatusCode);
        Assert.Equal("staff", _session!.TableDiscountType);
        Assert.Equal(80, _session.GrandTotal);
    }

    [Theory]
    [InlineData("staff", 160)]
    [InlineData("family", 140)]
    [InlineData("happy10", 180)]
    public async Task FirstRoundPersistsItsSelectionAndLaterRoundsInheritIt(string type, decimal expectedBill)
    {
        var response = await _function.PlaceDineInOrder(Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1", TableDiscountType = type,
            ExpectedHappyHourSubtotal = type == "happy10" ? 100 : null,
            ExpectedHappyHourDiscount = type == "happy10" ? 10 : null,
            ExpectedHappyHourTotal = type == "happy10" ? 90 : null,
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PlaceOrder("Asha")).StatusCode);
        Assert.Equal(type, _session!.TableDiscountType);
        Assert.Equal(expectedBill, _session.GrandTotal);
    }

    [Fact]
    public async Task VersionConflictDoesNotSaveOrPrintAnUnlinkedRound()
    {
        await PlaceOrder("Asha");
        await SetTableDiscount("family");
        _orders.Setup(value => value.TryAppendDineInRoundAsync(It.IsAny<DineInSession>(), It.IsAny<Order>(), It.IsAny<DateTime>()))
            .ReturnsAsync(false);
        var before = _messages.Count;
        var response = await PlaceOrder("Asha");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Single(_savedOrders);
        Assert.Equal(before, _messages.Count);
    }

    [Fact]
    public async Task DiscountVersionConflictIsSurfaced()
    {
        await PlaceOrder("Asha");
        _orders.Setup(value => value.TrySetDineInTableDiscountAsync(It.IsAny<DineInSession>(),
                It.IsAny<IReadOnlyCollection<Order>>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlyDictionary<string, DateTime>>()))
            .ReturnsAsync(false);
        var response = await SetTableDiscount("family");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("table changed", ReadBody(response).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("staff", "HAPPY10")]
    [InlineData("staff", "SAVE")]
    [InlineData("family", "HAPPY10")]
    [InlineData("family", "SAVE")]
    public async Task BillCouponControlsCannotStackAnotherDiscountOnWholeTablePricing(string type, string coupon)
    {
        await PlaceOrder("Asha");
        await SetTableDiscount(type);
        var response = await _function.ApplyCoupon(Request(new { couponCode = coupon }), SessionId);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(type, _session!.TableDiscountType);
        Assert.Null(_session.CouponCode);
    }

    [Fact]
    public async Task BillCouponRemovalRespectsPaymentLocksAndVersionConflicts()
    {
        await PlaceOrder("Asha");
        await SetTableDiscount("happy10");
        _session!.PaymentEntries.Add(new() { Amount = 50, Status = "pending" });
        Assert.Equal(HttpStatusCode.Conflict, (await _function.RemoveCoupon(Request(new { }), SessionId)).StatusCode);
        Assert.Equal("happy10", _session.TableDiscountType);
        _session.PaymentEntries.Clear();
        _orders.Setup(value => value.UpdateDineInSessionAsync(It.IsAny<DineInSession>(), It.IsAny<DateTime?>())).ReturnsAsync(false);
        Assert.Equal(HttpStatusCode.Conflict, (await _function.RemoveCoupon(Request(new { }), SessionId)).StatusCode);
    }

    [Fact]
    public async Task ConflictingCouponAndTableSelectionIsRejectedBeforeCreatingASession()
    {
        var response = await _function.PlaceDineInOrder(Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1", TableDiscountType = "family", CouponCode = "HAPPY10",
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(_session);
        Assert.Empty(_savedOrders);
    }

    [Fact]
    public async Task WholeTableDiscountIncludesOnlyActiveRoundsAndClearsAllOtherSavings()
    {
        await PlaceOrder("Asha");
        await PlaceOrder("Asha");
        _savedOrders[1].Status = "rejected";
        _savedOrders[1].IsStaffOrder = true;
        _savedOrders[1].StaffDiscountAmount = 20;
        _savedOrders[0].CouponCode = "OLD";
        _savedOrders[0].DiscountAmount = 15;
        _savedOrders[0].LoyaltyDiscountAmount = 5;
        _session!.LoyaltyDiscountAmount = 10;
        var response = await SetTableDiscount("FAMILY");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("family", _session.TableDiscountType);
        Assert.Equal(70, _session.GrandTotal);
        Assert.Equal(0, _session.LoyaltyDiscountAmount);
        Assert.Null(_savedOrders[0].CouponCode);
        Assert.Equal(30, _savedOrders[0].DiscountAmount);
        Assert.Equal(0, _savedOrders[0].LoyaltyDiscountAmount);
        Assert.Equal(0, ReadBody(response).GetProperty("session").GetProperty("staffDiscountAmount").GetDecimal());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DiscountTransactionUsesVersionedWritesAndAbortsOnAnyConflict(bool sessionMatches, bool roundMatches)
    {
        var handle = new Mock<IClientSessionHandle>();
        handle.Setup(value => value.WithTransactionAsync(
                It.IsAny<Func<IClientSessionHandle, CancellationToken, Task<bool>>>(),
                It.IsAny<TransactionOptions>(), It.IsAny<CancellationToken>()))
            .Returns((Func<IClientSessionHandle, CancellationToken, Task<bool>> action, TransactionOptions _, CancellationToken token)
                => action(handle.Object, token));
        var client = new Mock<IMongoClient>();
        client.Setup(value => value.StartSessionAsync(It.IsAny<ClientSessionOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(handle.Object);
        var database = new Mock<IMongoDatabase>();
        database.SetupGet(value => value.Client).Returns(client.Object);
        var sessionCollection = new Mock<IMongoCollection<DineInSession>>();
        var orderCollection = new Mock<IMongoCollection<Order>>();
        FilterDefinition<DineInSession>? sessionFilter = null;
        FilterDefinition<Order>? roundFilter = null;
        sessionCollection.Setup(value => value.UpdateOneAsync(handle.Object, It.IsAny<FilterDefinition<DineInSession>>(),
                It.IsAny<UpdateDefinition<DineInSession>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, FilterDefinition<DineInSession>, UpdateDefinition<DineInSession>, UpdateOptions, CancellationToken>(
                (_, filter, _, _, _) => sessionFilter = filter)
            .ReturnsAsync(new UpdateResult.Acknowledged(sessionMatches ? 1 : 0, sessionMatches ? 1 : 0, null));
        orderCollection.Setup(value => value.UpdateOneAsync(handle.Object, It.IsAny<FilterDefinition<Order>>(),
                It.IsAny<UpdateDefinition<Order>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, FilterDefinition<Order>, UpdateDefinition<Order>, UpdateOptions, CancellationToken>(
                (_, filter, _, _, _) => roundFilter = filter)
            .ReturnsAsync(new UpdateResult.Acknowledged(roundMatches ? 1 : 0, roundMatches ? 1 : 0, null));
        var service = (MongoService)RuntimeHelpers.GetUninitializedObject(typeof(MongoService));
        foreach (var (field, value) in new (string, object)[] {
            ("_database", database.Object), ("_dineInSessions", sessionCollection.Object), ("_orders", orderCollection.Object)
        })
            typeof(MongoService).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(service, value);
        var version = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        var session = new DineInSession { Id = SessionId, UpdatedAt = version, TableDiscountType = "staff" };
        var round = new Order { Id = MenuItemId, UpdatedAt = version };
        var saved = await service.TrySetDineInTableDiscountAsync(session, new[] { round }, version,
            new Dictionary<string, DateTime> { [MenuItemId] = version });
        Assert.Equal(sessionMatches && roundMatches, saved);
        handle.Verify(value => value.AbortTransactionAsync(It.IsAny<CancellationToken>()),
            sessionMatches && roundMatches ? Times.Never() : Times.Once());
        var registry = BsonSerializer.SerializerRegistry;
        var rendered = sessionFilter!.Render(new RenderArgs<DineInSession>(registry.GetSerializer<DineInSession>(), registry));
        Assert.Equal(version, rendered["updatedAt"].ToUniversalTime());
        Assert.Equal("active", rendered["status"].AsString);
        Assert.Equal(new[] { BsonType.String, BsonType.ObjectId },
            rendered["$or"].AsBsonArray.Select(value => value["_id"].BsonType));
        if (sessionMatches)
        {
            var renderedRound = roundFilter!.Render(new RenderArgs<Order>(registry.GetSerializer<Order>(), registry));
            Assert.Equal(version, renderedRound["updatedAt"].ToUniversalTime());
            Assert.Equal(new[] { BsonType.String, BsonType.ObjectId },
                renderedRound["$or"].AsBsonArray.Select(value => value["_id"].BsonType));
        }
        else Assert.Null(roundFilter);
    }

    private Task<HttpResponseData> SetTableDiscount(string type, List<OrderItemRequest>? items = null) =>
        _function.SetTableDiscount(Request(new SetDineInTableDiscountRequest {
            OutletId = OutletId, TableNumber = "T1", DiscountType = type, Items = items ?? new()
        }));

    private Task<HttpResponseData> PlaceOrder(string? customerName) =>
        _function.PlaceDineInOrder(Request(new CreateOrderRequest {
            OutletId = OutletId, TableNumber = "T1", CustomerName = customerName,
            Items = new() { new() { MenuItemId = MenuItemId, Quantity = 1 } }
        }));

    private async Task Settle()
    {
        Assert.NotNull(_session);
        _session.AmountPaid = _session.GrandTotal;
        // Exercise the shared finalizer used by both cashier payment entry and confirmation.
        var finalize = typeof(DineInFunction).GetMethod("FinalizeSessionPaymentAsync",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.True(await (Task<bool>)finalize.Invoke(_function, new object[] { _session })!);
        Assert.Equal("paid", _session.Status);
    }

    [Fact]
    public async Task OrderListFiltersIstDatesAndReturnsPackagingCharge()
    {
        var start = new DateTime(2026, 11, 8);
        var end = new DateTime(2026, 11, 10);
        _orders.Setup(value => value.GetAllOrdersAsync(null, 2, 500, start, end))
            .ReturnsAsync(new List<Order> { new() { Id = "123", PackagingCharge = 25,
                OrderType = "dine-in", DineInSessionId = "session",
                CreatedAt = new DateTime(2026, 11, 8, 18, 35, 0, DateTimeKind.Utc) } });
        _orders.Setup(value => value.GetAllOrdersCountAsync(null, start, end)).ReturnsAsync(501);
        var request = Request(new { }, roleOverride: "admin");
        var mock = Mock.Get(request);
        mock.SetupGet(value => value.Url).Returns(new Uri("http://localhost/api/orders?startDate=2026-11-08&endDate=2026-11-09&page=2&pageSize=500"));
        mock.SetupGet(value => value.Query).Returns(System.Web.HttpUtility.ParseQueryString(request.Url.Query));

        var response = await _orderFunction.GetAllOrders(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(25m, ReadBody(response)[0].GetProperty("packagingCharge").GetDecimal());
        Assert.True(ReadBody(response)[0].GetProperty("createdAtIsUtc").GetBoolean());
        _orders.Verify(value => value.GetAllOrdersAsync(null, 2, 500, start, end), Times.Once);
        _orders.Verify(value => value.GetAllOrdersCountAsync(null, start, end), Times.Once);
        Assert.True(response.Headers.TryGetValues("X-Total-Count", out var counts));
        Assert.Equal("501", Assert.Single(counts));
    }

    [Fact]
    public async Task OrderTraversalCanSkipRepeatedCountsWithoutChangingRows()
    {
        _orders.Setup(value => value.GetAllOrdersAsync(null, 1, 500, null, null))
            .ReturnsAsync(new List<Order> { new() { Id = "123", Total = 100 } });
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(value => value.Url).Returns(
            new Uri("http://localhost/api/orders?page=1&pageSize=500&includeTotalCount=false"));
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString(request.Url.Query));

        var response = await _orderFunction.GetAllOrders(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("123", ReadBody(response)[0].GetProperty("id").GetString());
        Assert.False(response.Headers.TryGetValues("X-Total-Count", out _));
        _orders.Verify(value => value.GetAllOrdersCountAsync(
            It.IsAny<string?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()), Times.Never);
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid")]
    public async Task OrderTraversalRejectsInvalidCountOption(string value)
    {
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(item => item.Query).Returns(
            System.Web.HttpUtility.ParseQueryString($"includeTotalCount={value}"));
        var response = await _orderFunction.GetAllOrders(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _orders.Verify(item => item.GetAllOrdersAsync(It.IsAny<string?>(), It.IsAny<int?>(),
            It.IsAny<int?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()), Times.Never);
    }

    [Fact]
    public async Task SlaAlertsBatchLinkedRoundsAndPreserveStatusThresholds()
    {
        var now = MongoService.GetUtcNow();
        _session = new DineInSession {
            Id = SessionId, OutletId = OutletId, TableNumber = "T1", Status = "active",
            OrderIds = Enumerable.Range(0, 501).Select(index => $"round-{index}").ToList()
        };
        _session.OrderIds.Add("round-0");
        _session.OrderIds.Add("missing");
        foreach (var id in _session.OrderIds.Distinct().Where(id => id != "missing"))
            _savedOrders.Add(new Order {
                Id = id, OutletId = OutletId,
                Status = id == "round-0" ? "pending" : id == "round-1" ? "preparing" : "delivered",
                CreatedAt = now.AddMinutes(id == "round-1" ? -10 : -13)
            });
        _orders.Setup(value => value.GetOrderByIdAsync(It.IsAny<string>()))
            .Throws(new InvalidOperationException("SLA should not query individual rounds."));
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString($"outletId={OutletId}"));

        var response = await _function.GetSlaAlerts(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var alerts = ReadBody(response).GetProperty("alerts").EnumerateArray().ToArray();
        Assert.Equal(2, alerts.Length);
        Assert.All(alerts, alert => {
            Assert.Equal("round-0", alert.GetProperty("orderId").GetString());
            Assert.Equal(6, alert.GetProperty("thresholdMinutes").GetInt32());
            Assert.Equal("critical", alert.GetProperty("severity").GetString());
        });
        _orders.Verify(value => value.GetOrdersByIdsAsync(
            It.Is<IReadOnlyCollection<string>>(ids => ids.Count <= 500)), Times.Exactly(2));
        _orders.Verify(value => value.GetOrderByIdAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task OrderListRejectsReversedDateRange()
    {
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString("startDate=2026-11-09&endDate=2026-11-08"));

        var response = await _orderFunction.GetAllOrders(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReconcilePreservesUnmarkedUtcOrderTimestampRepresentation()
    {
        await PlaceOrder("Asha");
        var order = _savedOrders[0];
        order.CreatedAtIsUtc = null;
        var response = await _orderFunction.AdminReconcileOrder(Request(new
        {
            reason = "Correct order time",
            createdAt = "2026-11-09T00:05:00+05:30"
        }, roleOverride: "admin"), order.Id!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(order.CreatedAtIsUtc);
        Assert.Equal(new DateTime(2026, 11, 8, 18, 35, 0, DateTimeKind.Utc), order.CreatedAt);
    }

    [Fact]
    public async Task UpiReportLoadsEveryPageWithinTheSelectedDateRange()
    {
        var start = new DateTime(2026, 11, 8);
        var end = start.AddDays(1);
        var firstPage = Enumerable.Range(0, 500).Select(index => new Order {
            Id = index.ToString(), CreatedAt = start.AddHours(12),
            PaymentMethod = "upi-qr", PaymentStatus = "paid"
        }).ToList();
        _orders.Setup(value => value.GetAllOrdersAsync(null, 1, 500, start, end)).ReturnsAsync(firstPage);
        _orders.Setup(value => value.GetAllOrdersAsync(null, 2, 500, start, end))
            .ReturnsAsync(new List<Order> { new() {
                Id = "last", CreatedAt = start.AddHours(10), PaymentMethod = "upi-qr", PaymentStatus = "pending"
            } });
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString("from=2026-11-08&to=2026-11-08"));

        var response = await _orderFunction.GetUpiPaymentReconciliationReport(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = ReadBody(response).GetProperty("summary");
        Assert.Equal(501, summary.GetProperty("totalUpiOrders").GetInt32());
        Assert.Equal(500, summary.GetProperty("confirmed").GetInt32());
        Assert.Equal(1, summary.GetProperty("pending").GetInt32());
    }

    [Fact]
    public async Task OrderPeriodCollectionLoadsLinkedSessionsAndResolvesMerges()
    {
        var start = new DateTime(2026, 11, 8);
        _orders.Setup(value => value.GetAllOrdersAsync(null, 1, 500, start, start.AddDays(1)))
            .ReturnsAsync(new List<Order> {
                new() { Id = "round", OutletId = OutletId, DineInSessionId = SessionId, PaymentStatus = "paid", Total = 100 },
                new() { Id = "takeaway", OutletId = OutletId, PaymentMethod = "cash_at_counter", PaymentStatus = "paid", Total = 40 }
            });
        var mergedId = "666666666666666666666666";
        _orders.Setup(value => value.GetDineInSessionsByIdsAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Contains(SessionId))))
            .ReturnsAsync(new List<DineInSession> { new() { Id = SessionId, OutletId = OutletId, MergedIntoSessionId = mergedId } });
        _orders.Setup(value => value.GetDineInSessionsByIdsAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Contains(mergedId))))
            .ReturnsAsync(new List<DineInSession> { new() { Id = mergedId, OutletId = OutletId, AmountPaid = 60,
                PaymentEntries = new() { new() { Id = "entry", Status = "confirmed", PaymentMethod = "upi-qr", Amount = 60 } } } });
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString("from=2026-11-08&to=2026-11-08"));

        var response = await _orderFunction.GetOrderPeriodCollection(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = ReadBody(response);
        Assert.Equal(60, result.GetProperty("upi").GetDecimal());
        Assert.Equal(40, result.GetProperty("cash").GetDecimal());
        Assert.Equal(100, result.GetProperty("total").GetDecimal());
        Assert.Equal("upi-qr", result.GetProperty("sessionMethods").GetProperty(SessionId)[0].GetString());
        var sessionPayment = result.GetProperty("sessionPayments").GetProperty(SessionId);
        Assert.Equal(mergedId, sessionPayment.GetProperty("sessionId").GetString());
        Assert.Equal(60, sessionPayment.GetProperty("upi").GetDecimal());
        Assert.Equal(0, sessionPayment.GetProperty("cash").GetDecimal());
    }

    [Fact]
    public async Task OrderPeriodCollectionIncludesAllPagesWithoutDoubleCountingOrders()
    {
        var start = new DateTime(2026, 11, 8);
        var firstPage = Enumerable.Range(0, 500).Select(index => new Order {
            Id = index.ToString(), PaymentStatus = "paid", PaymentMethod = "upi-qr", Total = 1
        }).ToList();
        _orders.Setup(value => value.GetAllOrdersAsync(null, 1, 500, start, start.AddDays(1))).ReturnsAsync(firstPage);
        _orders.Setup(value => value.GetAllOrdersAsync(null, 2, 500, start, start.AddDays(1)))
            .ReturnsAsync(new List<Order> { firstPage[0], new() { Id = "last", PaymentStatus = "paid", PaymentMethod = "cash_at_counter", Total = 1 } });
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString("from=2026-11-08&to=2026-11-08"));

        var response = await _orderFunction.GetOrderPeriodCollection(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(501, ReadBody(response).GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task OrderPeriodCollectionRequiresAuthorizedRoleAndAValidDateRange()
    {
        var unauthorized = await _orderFunction.GetOrderPeriodCollection(Request(new { }, isWaiter: false));
        Assert.NotEqual(HttpStatusCode.OK, unauthorized.StatusCode);
        var request = Request(new { }, roleOverride: "admin");
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString("from=2026-11-09&to=2026-11-08"));
        var invalid = await _orderFunction.GetOrderPeriodCollection(request);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task ManagerCollectionRejectsUnassignedInactiveOrUnscopedOutlets(bool assigned, bool active, bool scoped)
    {
        _users.Setup(value => value.GetUserByIdAsync(WaiterId)).ReturnsAsync(new User {
            Id = WaiterId, AssignedOutlets = assigned ? new() { OutletId } : new()
        });
        _outlets.Setup(value => value.GetOutletByIdAsync(OutletId, It.IsAny<bool>()))
            .ReturnsAsync(new Outlet { Id = OutletId, IsActive = active });
        var request = Request(new { }, roleOverride: "manager");
        if (scoped) request.Headers.Add("X-Outlet-Id", OutletId);
        Mock.Get(request).SetupGet(value => value.Query).Returns(
            System.Web.HttpUtility.ParseQueryString("from=2026-11-08&to=2026-11-08"));

        var response = await _orderFunction.GetOrderPeriodCollection(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        _orders.Verify(value => value.GetAllOrdersAsync(It.IsAny<string?>(), It.IsAny<int>(),
            It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>()), Times.Never);
    }

    private HttpRequestData Request(
        object body,
        bool isWaiter = true,
        string? waiterId = null,
        string? roleOverride = null,
        string? dryRun = null)
    {
        var services = new ServiceCollection().AddSingleton<IOptions<WorkerOptions>>(
            Options.Create(new WorkerOptions {
                Serializer = new JsonObjectSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            })).BuildServiceProvider();
        var context = new Mock<FunctionContext>();
        context.SetupProperty(value => value.InstanceServices, services);
        var request = new Mock<HttpRequestData>(context.Object);
        request.SetupGet(value => value.Url).Returns(new Uri($"http://localhost/api/test?outletId={OutletId}"));
        var query = new System.Collections.Specialized.NameValueCollection { { "outletId", OutletId } };
        if (dryRun != null) query.Add("dryRun", dryRun);
        request.SetupGet(value => value.Query).Returns(query);
        var token = _auth.GenerateJwtToken(
            roleOverride == null ? isWaiter ? waiterId ?? WaiterId : CustomerId : WaiterId,
            roleOverride == null ? isWaiter ? "waiter-login" : "customer-login" : "admin-login",
            roleOverride ?? (isWaiter ? "cashier" : "user"),
            additionalRoles: roleOverride == null && isWaiter ? new[] { "waiter", "delivery-partner" } : null);
        request.SetupGet(value => value.Headers).Returns(new HttpHeadersCollection {
            { "Authorization", $"Bearer {token}" }
        });
        request.SetupGet(value => value.Body)
            .Returns(new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body))));
        request.Setup(value => value.CreateResponse()).Returns(() =>
        {
            var response = new Mock<HttpResponseData>(context.Object);
            response.SetupProperty(value => value.StatusCode);
            response.SetupProperty(value => value.Headers, new HttpHeadersCollection());
            response.SetupProperty(value => value.Body, new MemoryStream());
            return response.Object;
        });
        return request.Object;
    }

    private static JsonElement ReadBody(HttpResponseData response)
    {
        response.Body.Position = 0;
        using var document = JsonDocument.Parse(response.Body);
        return document.RootElement.Clone();
    }
}
