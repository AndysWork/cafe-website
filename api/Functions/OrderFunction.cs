using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Cafe.Api.Services;
using Cafe.Api.Models;
using Cafe.Api.Helpers;
using Cafe.Api.Repositories;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Globalization;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Functions;

public class OrderFunction
{
    private const decimal BillToPointRate = 0.10m; // ₹1 = 0.1 loyalty points
    private const int ReviewWithItemRatingsBonusPoints = 3;
    private static readonly string[] HistoryCleanupDateFormats =
    {
        "dd.MM.yy",
        "dd.MM.yyyy",
        "dd-MM-yy",
        "dd-MM-yyyy",
        "yyyy-MM-dd"
    };

    private readonly IOrderRepository _orderRepo;
    private readonly IMenuRepository _menuRepo;
    private readonly IOfferRepository _offerRepo;
    private readonly ILoyaltyRepository _loyaltyRepo;
    private readonly IUserRepository _userRepo;
    private readonly IStaffRepository _staffRepo;
    private readonly IOutletRepository _outletRepo;
    private readonly IOperationsRepository _operationsRepo;
    private readonly MongoService _mongo;  // retained for OutletHelper compatibility and static helpers
    private readonly AuthService _auth;
    private readonly NotificationService _notificationService;
    private readonly ILogger _log;
    private readonly EventLogService _eventLog;
    private readonly OutboxService _outbox;
    private readonly IdempotencyService _idempotency;
    private readonly ICustomerJourneyService? _journeys;

    public OrderFunction(
        IOrderRepository orderRepo,
        IMenuRepository menuRepo,
        IOfferRepository offerRepo,
        ILoyaltyRepository loyaltyRepo,
        IUserRepository userRepo,
        IStaffRepository staffRepo,
        IOutletRepository outletRepo,
        IOperationsRepository operationsRepo,
        MongoService mongo,
        AuthService auth,
        NotificationService notificationService,
        EventLogService eventLog,
        OutboxService outbox,
        IdempotencyService idempotency,
        ILoggerFactory loggerFactory,
        ICustomerJourneyService? journeys = null)
    {
        _orderRepo = orderRepo;
        _menuRepo = menuRepo;
        _offerRepo = offerRepo;
        _loyaltyRepo = loyaltyRepo;
        _userRepo = userRepo;
        _staffRepo = staffRepo;
        _outletRepo = outletRepo;
        _operationsRepo = operationsRepo;
        _mongo = mongo;
        _auth = auth;
        _notificationService = notificationService;
        _eventLog = eventLog;
        _outbox = outbox;
        _idempotency = idempotency;
        _log = loggerFactory.CreateLogger<OrderFunction>();
        _journeys = journeys;
    }

    /// <summary>
    /// Creates a new order for the authenticated user
    /// </summary>
    /// <param name="req">HTTP request containing order details including items, delivery method, and payment info</param>
    /// <returns>Created order with order ID and confirmation details</returns>
    /// <response code="201">Order successfully created</response>
    /// <response code="400">Invalid request data or menu item not found</response>
    /// <response code="401">User not authenticated</response>
    [Function("CreateOrder")]
    [OpenApiOperation(operationId: "CreateOrder", tags: new[] { "Orders" }, Summary = "Create a new order", Description = "Creates a new order for the authenticated user")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody(contentType: "application/json", bodyType: typeof(CreateOrderRequest), Required = true, Description = "Order details including items and delivery information")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.Created, contentType: "application/json", bodyType: typeof(Order), Description = "Order successfully created")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Invalid request data")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Conflict, Description = "The outlet or selected ordering channel is unavailable")]
    public async Task<HttpResponseData> CreateOrder(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "orders")] HttpRequestData req)
    {
        string? idempotencyKey = null;
        string? idempotencyUserId = null;

        try
        {
            // Validate user authorization (any authenticated user can create orders)
            var authHeader = req.Headers.TryGetValues("Authorization", out var authValues) ? authValues.FirstOrDefault() : null;
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);

            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var username = principal.FindFirst(ClaimTypes.Name)?.Value;

            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(username))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Invalid user information" });
                return badRequest;
            }

            // Parse request
            var (orderRequest, validationError) = await ValidationHelper.ValidateBody<CreateOrderRequest>(req);
            if (validationError != null) return validationError;
            if (orderRequest.IsStaffOrder || orderRequest.IsFamilyOrder)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Use the authorized waiter takeaway or dine-in screen for Staff or Family Orders." });
                return forbidden;
            }

            // Resolve outlet for this order.
            // Admins keep strict access behavior while customers are not blocked by assigned outlet lists.
            var role = principal.FindFirst(ClaimTypes.Role)?.Value;
            var (outletResolved, outletId, outletError, suggestions) = await ResolveOrderOutletAsync(req, orderRequest, role);
            if (!outletResolved || string.IsNullOrWhiteSpace(outletId))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new
                {
                    error = outletError ?? "Unable to resolve outlet for this order",
                    suggestions = suggestions ?? new List<OutletSuggestionResponse>()
                });
                return badRequest;
            }

            var orderType = string.IsNullOrWhiteSpace(orderRequest.OrderType)
                ? "delivery"
                : orderRequest.OrderType.Trim().ToLowerInvariant();
            var channel = NormalizeOrderChannel(orderRequest.Channel, orderType);

            if (orderType != "delivery" && orderType != "pickup" && orderType != "dine-in")
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Invalid order type" });
                return badRequest;
            }

            var orderingOutlet = await _mongo.GetOutletByIdAsync(outletId, bypassCache: true);
            var orderingError = OutletHelper.GetOrderingUnavailableReason(orderingOutlet, orderType);
            if (orderingError != null)
            {
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new { error = orderingError });
                return conflict;
            }

            var normalizedPhone = orderRequest.PhoneNumber?.Trim() ?? string.Empty;
            if (orderType == "delivery")
            {
                if (string.IsNullOrWhiteSpace(orderRequest.DeliveryAddress))
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = "Delivery address is required for delivery orders" });
                    return badRequest;
                }

                if (string.IsNullOrWhiteSpace(normalizedPhone))
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = "Phone number is required for delivery orders" });
                    return badRequest;
                }
            }

            if (orderType == "dine-in" && string.IsNullOrWhiteSpace(orderRequest.TableNumber))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Table number is required for dine-in orders" });
                return badRequest;
            }

            // Validate and build order items
            var orderItems = new List<OrderItem>();
            decimal subtotal = 0;

            // Batch fetch all menu items at once (fixes N+1 query)
            var menuItemIds = orderRequest.Items.Select(i => i.MenuItemId).Distinct().ToList();
            var allMenuItems = await _menuRepo.GetMenuItemsByIdsAsync(menuItemIds, outletId);
            var menuItemMap = allMenuItems
                .Where(m => m.Id != null)
                .ToDictionary(m => m.Id!, m => m);

            // Batch fetch all categories at once
            var categoryIds = allMenuItems
                .Where(m => !string.IsNullOrEmpty(m.CategoryId))
                .Select(m => m.CategoryId!)
                .Distinct()
                .ToList();
            var categories = categoryIds.Count > 0
                ? await _menuRepo.GetCategoriesByIdsAsync(categoryIds)
                : new Dictionary<string, string>();

            foreach (var item in orderRequest.Items)
            {
                if (!menuItemMap.TryGetValue(item.MenuItemId, out var menuItem))
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"Menu item {item.MenuItemId} not found" });
                    return badRequest;
                }

                if (!menuItem.IsAvailable)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"{menuItem.Name} is currently unavailable" });
                    return badRequest;
                }

                string? categoryName = null;
                if (!string.IsNullOrEmpty(menuItem.CategoryId))
                {
                    categories.TryGetValue(menuItem.CategoryId, out categoryName);
                }

                var baseUnitPrice = menuItem.WebPrice > 0
                    ? menuItem.WebPrice
                    : (menuItem.ShopSellingPrice > 0 ? menuItem.ShopSellingPrice : menuItem.OnlinePrice);

                string? selectedVariantName = null;
                decimal? selectedVariantPrice = null;
                if (!string.IsNullOrWhiteSpace(item.SelectedVariantName))
                {
                    var matchedVariant = (menuItem.Variants ?? new List<MenuItemVariant>()).FirstOrDefault(v =>
                        v.VariantName.Equals(item.SelectedVariantName.Trim(), StringComparison.OrdinalIgnoreCase));

                    if (matchedVariant == null)
                    {
                        var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                        await badRequest.WriteAsJsonAsync(new { error = $"Selected variant '{item.SelectedVariantName}' is not available for {menuItem.Name}" });
                        return badRequest;
                    }

                    selectedVariantName = matchedVariant.VariantName;
                    selectedVariantPrice = matchedVariant.Price;
                    baseUnitPrice = matchedVariant.Price;
                }

                var selectedAddOns = new List<OrderItemAddOn>();
                if (item.SelectedAddOnNames != null && item.SelectedAddOnNames.Count > 0)
                {
                    var addOnMap = (menuItem.AddOns ?? new List<MenuItemAddOn>())
                        .Where(a => a.IsActive)
                        .ToDictionary(a => a.Name.Trim().ToLowerInvariant(), a => a);

                    foreach (var addOnName in item.SelectedAddOnNames)
                    {
                        var normalizedAddOn = (addOnName ?? string.Empty).Trim().ToLowerInvariant();
                        if (string.IsNullOrWhiteSpace(normalizedAddOn)) continue;

                        if (!addOnMap.TryGetValue(normalizedAddOn, out var matchedAddOn))
                        {
                            var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                            await badRequest.WriteAsJsonAsync(new { error = $"Selected add-on '{addOnName}' is not available for {menuItem.Name}" });
                            return badRequest;
                        }

                        selectedAddOns.Add(new OrderItemAddOn
                        {
                            Name = matchedAddOn.Name,
                            Price = matchedAddOn.Price
                        });
                    }
                }

                var addOnTotal = selectedAddOns.Sum(a => a.Price);
                var unitPrice = baseUnitPrice + addOnTotal;
                var itemTotal = unitPrice * item.Quantity;
                subtotal += itemTotal;

                orderItems.Add(new OrderItem
                {
                    MenuItemId = menuItem.Id!,
                    Name = menuItem.Name,
                    Description = menuItem.Description,
                    CategoryId = menuItem.CategoryId,
                    CategoryName = categoryName,
                    Quantity = item.Quantity,
                    Price = unitPrice,
                    BaseUnitPrice = baseUnitPrice,
                    SelectedVariantName = selectedVariantName,
                    SelectedVariantPrice = selectedVariantPrice,
                    SelectedAddOns = selectedAddOns,
                    AddOnTotal = addOnTotal,
                    Total = itemTotal
                });
            }

            // Tax is temporarily disabled until GSTIN onboarding is completed.
            // Platform charge is a flat ₹2 per order for now.
            var tax = 0m;
            var platformCharge = subtotal > 0 && orderType != "dine-in" ? 2m : 0m;

            // Apply coupon discount
            decimal discountAmount = 0;
            string? couponCode = null;
            Offer? appliedOffer = null;
            if (!string.IsNullOrWhiteSpace(orderRequest.CouponCode))
            {
                couponCode = orderRequest.CouponCode.Trim().ToUpper();
                if (HappyHourCouponPolicy.IsHappyHourCoupon(couponCode))
                {
                    if (orderRequest.LoyaltyPointsUsed > 0)
                    {
                        var conflict = req.CreateResponse(HttpStatusCode.BadRequest);
                        await conflict.WriteAsJsonAsync(new { error = "HAPPY10 cannot be combined with loyalty points" });
                        return conflict;
                    }
                    if (!HappyHourCouponPolicy.IsAvailable(DateTime.UtcNow))
                    {
                        var expired = req.CreateResponse(HttpStatusCode.Conflict);
                        await expired.WriteAsJsonAsync(new { error = "HAPPY10 is available from 12:00 PM until 4:30 PM IST" });
                        return expired;
                    }
                    await HappyHourCouponPolicy.PopulateEligibilityAsync(_menuRepo, outletId, orderItems);
                    discountAmount = HappyHourCouponPolicy.CalculateDiscount(orderItems);
                    if (discountAmount <= 0 || orderRequest.ExpectedHappyHourDiscount != discountAmount
                        || orderRequest.ExpectedHappyHourSubtotal != subtotal)
                    {
                        var changed = req.CreateResponse(HttpStatusCode.Conflict);
                        await changed.WriteAsJsonAsync(new { error = "HAPPY10 discount changed; review the total again" });
                        return changed;
                    }
                }
                else
                {
                    var offer = await _offerRepo.GetOfferByCodeAsync(couponCode);
                    if (offer != null && offer.IsActive && offer.ValidFrom <= MongoService.GetIstNow() && offer.ValidTill >= MongoService.GetIstNow())
                    {
                        if (offer.UsageLimit.HasValue && offer.UsageCount >= offer.UsageLimit.Value)
                        {
                            // Coupon exhausted — ignore silently
                        }
                        else if (offer.MinOrderAmount.HasValue && subtotal < offer.MinOrderAmount.Value)
                        {
                            // Minimum order not met — ignore silently
                        }
                        else
                        {
                            appliedOffer = offer;
                            if (offer.DiscountType == "percentage")
                                discountAmount = Math.Round(subtotal * (offer.DiscountValue / 100m), 2);
                            else if (offer.DiscountType == "flat")
                                discountAmount = Math.Round(offer.DiscountValue, 2);

                            if (offer.MaxDiscount.HasValue && discountAmount > offer.MaxDiscount.Value)
                                discountAmount = offer.MaxDiscount.Value;
                        }
                    }
                }
            }

            // Apply loyalty points discount
            int loyaltyPointsUsed = 0;
            decimal loyaltyDiscountAmount = 0;
            if (orderRequest.LoyaltyPointsUsed > 0)
            {
                var loyaltyAccount = await _loyaltyRepo.GetLoyaltyAccountAsync(userId);
                if (loyaltyAccount != null && loyaltyAccount.CurrentPoints >= orderRequest.LoyaltyPointsUsed)
                {
                    loyaltyPointsUsed = orderRequest.LoyaltyPointsUsed;
                    // 1 point = ₹0.25
                    loyaltyDiscountAmount = Math.Round(loyaltyPointsUsed * 0.25m, 2);
                }
            }

            var deliveryFee = orderType == "delivery"
                ? await _operationsRepo.CalculateDeliveryFeeAsync(outletId, subtotal)
                : 0m;
            var happyHourPackaging = HappyHourCouponPolicy.IsHappyHourCoupon(couponCode)
                ? orderRequest.Items.Sum(item => menuItemMap[item.MenuItemId].PackagingCharge * item.Quantity) : 0m;
            var payableBeforeWallet = Math.Max(0, subtotal + tax + platformCharge + deliveryFee
                + happyHourPackaging - discountAmount - loyaltyDiscountAmount);
            if (HappyHourCouponPolicy.IsHappyHourCoupon(couponCode)
                && orderRequest.ExpectedHappyHourTotal != payableBeforeWallet)
            {
                var changed = req.CreateResponse(HttpStatusCode.Conflict);
                await changed.WriteAsJsonAsync(new { error = "Order charges changed; review the HAPPY10 total again" });
                return changed;
            }
            var total = payableBeforeWallet;

            var plannedOrderId = ObjectId.GenerateNewId().ToString();

            // Snapshot the profile name separately from the login identity.
            var user = await _userRepo.GetUserByIdAsync(userId);
            var customerName = user?.GetDisplayName(username) ?? username;

            // Determine payment method and status
            var paymentMethod = orderRequest.PaymentMethod?.ToLower() ?? "cod";
            var paymentStatus = paymentMethod == "dine_in_tab" ? "unpaid" : "pending";
            var upiReference = string.IsNullOrWhiteSpace(orderRequest.UpiReference)
                ? null
                : orderRequest.UpiReference.Trim();

            // Parse and validate scheduled order
            DateTime? scheduledFor = null;
            bool isScheduled = false;
            if (orderRequest.ScheduledFor.HasValue)
            {
                scheduledFor = orderRequest.ScheduledFor.Value;
                // Ensure scheduled time is at least 30 minutes in the future
                var minScheduleTime = MongoService.GetIstNow().AddMinutes(30);
                if (scheduledFor.Value < minScheduleTime)
                {
                    return req.CreateResponse(System.Net.HttpStatusCode.BadRequest);
                }
                // Ensure scheduled time is not more than 7 days in the future
                var maxScheduleTime = MongoService.GetIstNow().AddDays(7);
                if (scheduledFor.Value > maxScheduleTime)
                {
                    return req.CreateResponse(System.Net.HttpStatusCode.BadRequest);
                }
                isScheduled = true;
            }

            // Create order
            var order = new Order
            {
                Id = plannedOrderId,
                OutletId = outletId,
                UserId = userId,
                Username = username,
                CustomerName = customerName,
                UserEmail = user?.Email,
                Items = orderItems,
                Subtotal = subtotal,
                Tax = tax,
                PlatformCharge = platformCharge,
                PackagingCharge = happyHourPackaging,
                Total = total,
                Status = isScheduled ? "scheduled" : (paymentMethod == "dine_in_tab" ? "confirmed" : "pending"),
                PaymentStatus = paymentStatus,
                PaymentMethod = paymentMethod,
                UpiReference = paymentMethod == "upi-qr" ? upiReference : null,
                DeliveryAddress = orderType == "delivery" ? orderRequest.DeliveryAddress?.Trim() : null,
                PhoneNumber = string.IsNullOrWhiteSpace(normalizedPhone) ? null : normalizedPhone,
                PreparationNotes = string.IsNullOrWhiteSpace(orderRequest.PreparationNotes) ? null : orderRequest.PreparationNotes.Trim(),
                Notes = orderRequest.Notes,
                CouponCode = couponCode,
                DiscountAmount = discountAmount,
                LoyaltyPointsUsed = loyaltyPointsUsed,
                LoyaltyDiscountAmount = loyaltyDiscountAmount,
                DeliveryFee = deliveryFee,
                OrderType = orderType,
                Channel = channel,
                TableNumber = orderType == "dine-in" ? orderRequest.TableNumber?.Trim() : null,
                DineInSessionId = orderRequest.DineInSessionId,
                RoundNumber = orderRequest.RoundNumber ?? 1,
                WalletAmountUsed = 0,
                ScheduledFor = scheduledFor,
                IsScheduled = isScheduled,
                CreatedAt = MongoService.GetIstNow(),
                UpdatedAt = MongoService.GetIstNow()
            };

            idempotencyKey = GetIdempotencyKey(req);
            idempotencyUserId = userId;
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                var requestHash = IdempotencyService.ComputeRequestHash(
                    JsonSerializer.Serialize(orderRequest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                var start = await _idempotency.TryBeginAsync(idempotencyKey, "orders.create", userId, requestHash);
                if (start.IsConflict)
                {
                    var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                    await conflict.WriteAsJsonAsync(new { error = "Idempotency key reused with different order data" });
                    return conflict;
                }

                if (start.IsInProgress)
                {
                    var accepted = req.CreateResponse(HttpStatusCode.Accepted);
                    await accepted.WriteAsJsonAsync(new { message = "Order creation is already in progress" });
                    return accepted;
                }

                if (start.ReplayStatusCode.HasValue)
                {
                    return await BuildReplayResponseAsync(req, start.ReplayStatusCode.Value, start.ReplayBody);
                }
            }

            if (WelcomeCouponPolicy.IsWelcome(couponCode))
            {
                if (channel != "web" || appliedOffer?.Id == null || discountAmount <= 0)
                {
                    if (!string.IsNullOrWhiteSpace(idempotencyKey))
                        await _idempotency.MarkFailedAsync(idempotencyKey, "orders.create", userId, "Welcome coupon unavailable");
                    var invalid = req.CreateResponse(HttpStatusCode.BadRequest);
                    await invalid.WriteAsJsonAsync(new { error = channel != "web"
                        ? WelcomeCouponPolicy.WebOnlyMessage : "WELCOME15 is not available for this order." });
                    return invalid;
                }
                if (await _orderRepo.HasUsedWelcomeCouponAsync(userId))
                {
                    if (!string.IsNullOrWhiteSpace(idempotencyKey))
                        await _idempotency.MarkFailedAsync(idempotencyKey, "orders.create", userId, "Welcome coupon already used");
                    var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                    await conflict.WriteAsJsonAsync(new { error = WelcomeCouponPolicy.AlreadyUsedMessage });
                    return conflict;
                }
            }

            var couponReserved = false;
            var loyaltyDeducted = false;
            var orderCreated = false;
            try
            {
                if (appliedOffer?.Id != null)
                {
                    couponReserved = await _offerRepo.IncrementOfferUsageAsync(appliedOffer.Id);
                    if (!couponReserved)
                    {
                        if (!string.IsNullOrWhiteSpace(idempotencyKey))
                            await _idempotency.MarkFailedAsync(idempotencyKey, "orders.create", userId, "Coupon usage limit reached");
                        var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                        await conflict.WriteAsJsonAsync(new { error = "This coupon has just reached its usage limit" });
                        return conflict;
                    }
                }

                if (loyaltyPointsUsed > 0)
                {
                    loyaltyDeducted = await _loyaltyRepo.DeductLoyaltyPointsAsync(
                        userId, loyaltyPointsUsed, $"Used for order #{plannedOrderId[^6..]}", plannedOrderId);
                    if (!loyaltyDeducted)
                    {
                        if (couponReserved && appliedOffer?.Id != null)
                            await _offerRepo.DecrementOfferUsageAsync(appliedOffer.Id);

                        if (!string.IsNullOrWhiteSpace(idempotencyKey))
                            await _idempotency.MarkFailedAsync(idempotencyKey, "orders.create", userId, "Loyalty point balance changed");

                        var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                        await conflict.WriteAsJsonAsync(new { error = "Loyalty point balance changed. Please review your total and try again." });
                        return conflict;
                    }
                }

                var createdOrder = await _orderRepo.CreateOrderAsync(order);
                orderCreated = true;
                if (orderRequest.Journey != null && _journeys != null)
                {
                    try
                    {
                        await _journeys.ConfirmOrderAsync(orderRequest.Journey, createdOrder, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning(ex, "Order {OrderId} was saved, but journey attribution failed; client confirmation can retry", createdOrder.Id);
                    }
                }
            _log.LogInformation("Order {OrderId} created by user {Username}", createdOrder.Id, username);

            // Event sourcing: record order creation (FLAW 15)
            _ = _eventLog.LogEventAsync("Order", createdOrder.Id ?? "", "Created",
                actorId: userId, actorRole: "user",
                newState: new { createdOrder.Status, createdOrder.Total, createdOrder.PaymentMethod, ItemCount = orderItems.Count },
                outletId: outletId);

            // Outbox pattern: enqueue side effects for reliable delivery (FLAW 17)
            var orderItemsJson = JsonSerializer.Serialize(orderItems);

            if (!string.IsNullOrEmpty(orderRequest.PhoneNumber))
            {
                var orderDetails = string.Join("\n", orderItems.Select(item => $"- {item.Name} x{item.Quantity} (₹{item.Total:N2})"));
                await _outbox.EnqueueAsync("OrderWhatsApp", "Order", createdOrder.Id!,
                    new { PhoneNumber = orderRequest.PhoneNumber, Username = customerName, OrderId = createdOrder.Id!, Total = total, OrderDetails = orderDetails });
            }

            if (!string.IsNullOrEmpty(user?.Email))
            {
                await _outbox.EnqueueAsync("OrderEmailCustomer", "Order", createdOrder.Id!,
                    new { Email = user.Email, CustomerName = customerName, OrderId = createdOrder.Id!, Total = total, OrderItemsJson = orderItemsJson });
            }

            await _outbox.EnqueueAsync("OrderEmailAdmin", "Order", createdOrder.Id!,
                new { Email = "maataracafekpa@gmail.com", CustomerName = $"Admin (Order by {customerName})", OrderId = createdOrder.Id!, Total = total, OrderItemsJson = orderItemsJson });

            await _outbox.EnqueueAsync("OrderNotificationUser", "Order", createdOrder.Id!,
                new { UserId = userId, Type = "order_status", Title = "Order Placed Successfully! 🎉",
                    Message = $"Your order #{createdOrder.Id?[^6..]} has been placed. Total: ₹{total:N2}",
                    Data = new Dictionary<string, string> { { "orderId", createdOrder.Id ?? "" }, { "status", "pending" } },
                    ActionUrl = "/orders" });

            await _outbox.EnqueueAsync("OrderNotificationAdmin", "Order", createdOrder.Id!,
                new { OrderId = createdOrder.Id!, Total = total });

            await _outbox.EnqueueAsync("OrderNotificationKitchen", "Order", createdOrder.Id!,
                new { OrderId = createdOrder.Id!, Total = total });

            if (string.Equals(createdOrder.OrderType, "delivery", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(createdOrder.OutletId))
            {
                await _outbox.EnqueueAsync("DeliveryPartnerBroadcast", "Order", createdOrder.Id!,
                    new { OrderId = createdOrder.Id!, OutletId = createdOrder.OutletId, Trigger = "placed" });
            }

            var response = req.CreateResponse(HttpStatusCode.Created);
            var responsePayload = MapToOrderResponse(createdOrder);
            await response.WriteAsJsonAsync(responsePayload);

            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                await _idempotency.MarkCompletedAsync(
                    idempotencyKey, "orders.create", userId, (int)HttpStatusCode.Created,
                    JsonSerializer.Serialize(responsePayload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
            return response;
            }
            catch (WelcomeCouponAlreadyUsedException)
            {
                if (loyaltyDeducted)
                    await _loyaltyRepo.RestoreLoyaltyPointsAsync(
                        userId, loyaltyPointsUsed, $"Order #{plannedOrderId[^6..]} creation failed", plannedOrderId);
                if (couponReserved && appliedOffer?.Id != null)
                    await _offerRepo.DecrementOfferUsageAsync(appliedOffer.Id);
                if (!string.IsNullOrWhiteSpace(idempotencyKey))
                    await _idempotency.MarkFailedAsync(idempotencyKey, "orders.create", userId, "Welcome coupon already used");
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new { error = WelcomeCouponPolicy.AlreadyUsedMessage });
                return conflict;
            }
            catch
            {
                if (!orderCreated && loyaltyDeducted)
                {
                    await _loyaltyRepo.RestoreLoyaltyPointsAsync(
                        userId, loyaltyPointsUsed, $"Order #{plannedOrderId[^6..]} creation failed", plannedOrderId);
                }
                if (!orderCreated && couponReserved && appliedOffer?.Id != null)
                {
                    await _offerRepo.DecrementOfferUsageAsync(appliedOffer.Id);
                }
                throw;
            }
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(idempotencyKey) && !string.IsNullOrWhiteSpace(idempotencyUserId))
            {
                await _idempotency.MarkFailedAsync(idempotencyKey, "orders.create", idempotencyUserId, "Order creation failed");
            }
            _log.LogError(ex, "Error creating order");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while creating the order" });
            return res;
        }
    }

    [Function("GetOrderOutletSuggestions")]
    public async Task<HttpResponseData> GetOrderOutletSuggestions(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "order-outlet-suggestions")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAuthenticatedUser(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var orderType = (req.Query["orderType"] ?? "delivery").Trim().ToLowerInvariant();
            var deliveryAddress = req.Query["deliveryAddress"]?.Trim() ?? string.Empty;

            decimal subtotal = 0;
            var subtotalRaw = req.Query["subtotal"];
            if (!string.IsNullOrWhiteSpace(subtotalRaw))
            {
                decimal.TryParse(subtotalRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out subtotal);
            }

            var suggestions = await BuildOutletSuggestionsAsync(orderType, deliveryAddress, subtotal);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(suggestions);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting outlet suggestions for order");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while generating outlet suggestions" });
            return res;
        }
    }

    /// <summary>
    /// Retrieves all orders for the authenticated user
    /// </summary>
    /// <param name="req">HTTP request with authorization header</param>
    /// <returns>List of user's orders with order details</returns>
    /// <response code="200">Successfully retrieved user's orders</response>
    /// <response code="401">User not authenticated</response>
    // GET: Get user's orders (Authenticated users only)
    [Function("GetMyOrders")]
    public async Task<HttpResponseData> GetMyOrders(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "orders/my")] HttpRequestData req)
    {
        try
        {
            // Validate user authorization
            var authHeader = req.Headers.GetValues("Authorization").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);

            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (string.IsNullOrEmpty(userId))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Invalid user information" });
                return badRequest;
            }

            var (page, pageSize) = PaginationHelper.ParsePagination(req);
            var orders = await _orderRepo.GetUserOrdersAsync(userId, page, pageSize);
            var orderResponses = orders.Select(MapToOrderResponse).ToList();

            var response = req.CreateResponse(HttpStatusCode.OK);
            if (page.HasValue && pageSize.HasValue)
            {
                var totalCount = await _orderRepo.GetUserOrdersCountAsync(userId);
                PaginationHelper.AddPaginationHeaders(response, totalCount, page.Value, pageSize.Value);
            }
            await response.WriteAsJsonAsync(orderResponses);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting user orders");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while retrieving orders" });
            return res;
        }
    }

    [Function("GetDashboardOrders")]
    [OpenApiOperation(operationId: "GetDashboardOrders", tags: new[] { "Orders" }, Summary = "Read period and current operational dashboard orders")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "from", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "Inclusive first IST date (yyyy-MM-dd).")]
    [OpenApiParameter(name: "to", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "Inclusive last IST date (yyyy-MM-dd).")]
    [OpenApiParameter(name: "page", In = ParameterLocation.Query, Required = true, Type = typeof(int), Description = "Page number; each page contains at most 500 orders.")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(List<OrderResponse>), Description = "Dashboard orders")]
    [OpenApiResponseWithoutBody(HttpStatusCode.BadRequest, Description = "Invalid date range or page")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Forbidden, Description = "Outlet access denied")]
    public async Task<HttpResponseData> GetDashboardOrders(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/dashboard/orders")] HttpRequestData req,
        CancellationToken cancellationToken)
    {
        var (authorized, _, _, authError) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
        if (!authorized) return authError!;
        if (!IstDateHelper.TryParseIsoDate(req.Query["from"], out var from)
            || !IstDateHelper.TryParseIsoDate(req.Query["to"], out var to)
            || from.Year < 2 || to.Date == DateTime.MaxValue.Date || from > to
            || !int.TryParse(req.Query["page"], out var page) || page < 1
            || page > int.MaxValue / PaginationHelper.MaxPageSize)
        {
            var invalid = req.CreateResponse(HttpStatusCode.BadRequest);
            await invalid.WriteAsJsonAsync(new { error = "Use a valid IST date range and page." }, cancellationToken);
            return invalid;
        }
        try
        {
            var (allowed, outletId, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _userRepo, _staffRepo, _outletRepo);
            if (!allowed || string.IsNullOrWhiteSpace(outletId))
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError ?? "An assigned outlet is required" }, cancellationToken);
                return forbidden;
            }
            var orders = await _orderRepo.GetDashboardOrdersAsync(outletId, from.Date, to.Date.AddDays(1), page, PaginationHelper.MaxPageSize)
                .WaitAsync(cancellationToken);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(orders.Select(MapToOrderResponse).ToList(), cancellationToken);
            return response;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.LogError(exception, "Unable to load dashboard orders");
            var response = req.CreateResponse(HttpStatusCode.InternalServerError);
            await response.WriteAsJsonAsync(new { error = "Unable to load dashboard orders" }, cancellationToken);
            return response;
        }
    }

    /// <summary>
    /// Retrieves orders in the system (Admin, Manager, Cashier)
    /// </summary>
    /// <param name="req">HTTP request with authorization header</param>
    /// <returns>List of all orders</returns>
    /// <response code="200">Successfully retrieved all orders</response>
    /// <response code="401">User not authenticated</response>
    /// <response code="403">User not authorized</response>
    // GET: Get all orders for accessible outlet scope
    [Function("GetAllOrders")]
    [OpenApiOperation(operationId: "GetAllOrders", tags: new[] { "Orders" }, Summary = "Get orders for an outlet")]
    [OpenApiParameter(name: "startDate", In = ParameterLocation.Query, Required = false, Type = typeof(string), Description = "Inclusive IST start date (yyyy-MM-dd).")]
    [OpenApiParameter(name: "endDate", In = ParameterLocation.Query, Required = false, Type = typeof(string), Description = "Inclusive IST end date (yyyy-MM-dd).")]
    [OpenApiParameter(name: "page", In = ParameterLocation.Query, Required = false, Type = typeof(int), Description = "Page number.")]
    [OpenApiParameter(name: "pageSize", In = ParameterLocation.Query, Required = false, Type = typeof(int), Description = "Page size (maximum 500).")]
    [OpenApiParameter(name: "includeTotalCount", In = ParameterLocation.Query, Required = false, Type = typeof(bool), Description = "Include pagination count headers (default true). Set false when traversing all pages.")]
    public async Task<HttpResponseData> GetAllOrders(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "orders")] HttpRequestData req)
    {
        try
        {
            // Validate admin/manager/cashier authorization
            var (isAuthorized, _, role, errorResponse) = await AuthorizationHelper.ValidateCashierRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            string? outletId;
            if (string.Equals(role, RoleHelper.Admin, StringComparison.OrdinalIgnoreCase))
            {
                outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            }
            else
            {
                var (hasAccess, resolvedOutletId, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo);
                if (!hasAccess)
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Outlet access denied" });
                    return forbidden;
                }

                outletId = resolvedOutletId;
            }

            var (page, pageSize) = PaginationHelper.ParsePagination(req);
            var channel = ParseChannelQuery(req.Url.Query);
            var includeTotalCount = true;
            var countText = req.Query["includeTotalCount"];
            if (countText != null && !bool.TryParse(countText, out includeTotalCount))
            {
                var bad = req.CreateResponse(HttpStatusCode.BadRequest);
                await bad.WriteAsJsonAsync(new { error = "includeTotalCount must be true or false" });
                return bad;
            }
            var startText = req.Query["startDate"];
            var endText = req.Query["endDate"];
            DateTime? startDate = null;
            DateTime? endExclusive = null;
            if (!string.IsNullOrWhiteSpace(startText))
            {
                if (!IstDateHelper.TryParseIstDate(startText, out var parsedStart))
                {
                    var bad = req.CreateResponse(HttpStatusCode.BadRequest);
                    await bad.WriteAsJsonAsync(new { error = "Invalid startDate" });
                    return bad;
                }
                startDate = parsedStart.Date;
            }
            if (!string.IsNullOrWhiteSpace(endText))
            {
                if (!IstDateHelper.TryParseIstDate(endText, out var parsedEnd) || parsedEnd.Date == DateTime.MaxValue.Date)
                {
                    var bad = req.CreateResponse(HttpStatusCode.BadRequest);
                    await bad.WriteAsJsonAsync(new { error = "Invalid endDate" });
                    return bad;
                }
                endExclusive = parsedEnd.Date.AddDays(1);
            }
            if (startDate.HasValue && endExclusive.HasValue && startDate.Value >= endExclusive.Value)
            {
                var bad = req.CreateResponse(HttpStatusCode.BadRequest);
                await bad.WriteAsJsonAsync(new { error = "startDate must be on or before endDate" });
                return bad;
            }

            List<Order> orders;
            if (!string.IsNullOrWhiteSpace(channel))
            {
                var allOrders = await _orderRepo.GetAllOrdersAsync(outletId, null, null, startDate, endExclusive);
                orders = allOrders
                    .Where(o => IsChannelMatch(o.Channel, channel!))
                    .ToList();
            }
            else
            {
                orders = await _orderRepo.GetAllOrdersAsync(outletId, page, pageSize, startDate, endExclusive);
            }

            var orderResponses = orders.Select(MapToOrderResponse).ToList();

            var response = req.CreateResponse(HttpStatusCode.OK);
            if (includeTotalCount && string.IsNullOrWhiteSpace(channel) && page.HasValue && pageSize.HasValue)
            {
                var totalCount = await _orderRepo.GetAllOrdersCountAsync(outletId, startDate, endExclusive);
                PaginationHelper.AddPaginationHeaders(response, totalCount, page.Value, pageSize.Value);
            }
            await response.WriteAsJsonAsync(orderResponses);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting all orders");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while retrieving orders" });
            return res;
        }
    }

    /// <summary>
    /// Retrieves a specific order by ID
    /// </summary>
    /// <param name="req">HTTP request with authorization header</param>
    /// <param name="id">The order ID</param>
    /// <returns>Order details</returns>
    /// <response code="200">Successfully retrieved order</response>
    /// <response code="401">User not authenticated</response>
    /// <response code="403">Access denied (users can only view their own orders)</response>
    /// <response code="404">Order not found</response>
    // GET: Get order by ID
    [Function("GetOrder")]
    public async Task<HttpResponseData> GetOrder(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "orders/{id}")] HttpRequestData req,
        string id)
    {
        try
        {
            // Validate user authorization
            var authHeader = req.Headers.GetValues("Authorization").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);

            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var order = await _orderRepo.GetOrderByIdAsync(id);

            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (!IsEligibleForAdminReconciliation(order))
            {
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new
                {
                    error = "Reconciliation is allowed only for Web Sales, Dine-In, Takeaway, Phone Order, and Counter Sale orders"
                });
                return conflict;
            }

            // Users can only view their own orders, admins can view all
            var isAdminOrManager = RoleHelper.HasAnyRole(principal, RoleHelper.ManagerRoles);
            if (!isAdminOrManager && order.UserId != userId)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Access denied" });
                return forbidden;
            }

            var managerOnly = RoleHelper.HasAnyRole(principal, new[] { RoleHelper.Manager })
                && !RoleHelper.HasAnyRole(principal, new[] { RoleHelper.Admin });
            if (managerOnly)
            {
                if (string.IsNullOrWhiteSpace(order.OutletId))
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = "Order is not assigned to an accessible outlet" });
                    return forbidden;
                }

                var (hasOutletAccess, _, accessError) = await OutletHelper.ValidateOutletAccess(
                    req, _auth, _userRepo, _staffRepo, _outletRepo, order.OutletId);
                if (!hasOutletAccess)
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Access denied" });
                    return forbidden;
                }
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(MapToOrderResponse(order));
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting order {OrderId}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while retrieving the order" });
            return res;
        }
    }

    [Function("GetOrderTracking")]
    public async Task<HttpResponseData> GetOrderTracking(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "orders/{id}/tracking")] HttpRequestData req,
        string id)
    {
        try
        {
            var authHeader = req.Headers.GetValues("Authorization").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);
            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var role = principal.FindFirst(ClaimTypes.Role)?.Value;

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (role != "admin" && order.UserId != userId)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Access denied" });
                return forbidden;
            }

            var estimatedAt = EstimateDeliveryTime(order);
            int? etaMinutes = estimatedAt.HasValue
                ? Math.Max(0, (int)Math.Ceiling((estimatedAt.Value - MongoService.GetIstNow()).TotalMinutes))
                : null;

            DeliveryTrackingPartnerInfo? partnerInfo = null;
            if (!string.IsNullOrWhiteSpace(order.DeliveryPartnerId))
            {
                var partner = await _operationsRepo.GetDeliveryPartnerByIdAsync(order.DeliveryPartnerId);
                if (partner != null)
                {
                    partnerInfo = new DeliveryTrackingPartnerInfo
                    {
                        Id = partner.Id,
                        Name = partner.Name,
                        Phone = partner.Phone,
                        VehicleType = partner.VehicleType,
                        VehicleNumber = partner.VehicleNumber,
                        Status = partner.Status,
                        CurrentLatitude = partner.CurrentLatitude,
                        CurrentLongitude = partner.CurrentLongitude,
                        LastLocationUpdatedAt = partner.LastLocationUpdatedAt
                    };
                }
            }

            var hasLocation = partnerInfo?.CurrentLatitude.HasValue == true && partnerInfo?.CurrentLongitude.HasValue == true;

            var payload = new OrderTrackingResponse
            {
                OrderId = order.Id ?? id,
                Status = order.Status,
                OrderType = order.OrderType,
                IsScheduled = order.IsScheduled,
                ScheduledFor = order.ScheduledFor,
                EstimatedDeliveryAt = estimatedAt,
                EtaMinutes = etaMinutes,
                EtaLabel = BuildEtaLabel(order.Status, etaMinutes, estimatedAt),
                LiveLocationAvailable = hasLocation,
                LiveLocationMapUrl = hasLocation
                    ? $"https://maps.google.com/?q={partnerInfo!.CurrentLatitude!.Value},{partnerInfo.CurrentLongitude!.Value}"
                    : null,
                DeliveryPartner = partnerInfo,
                SupportPhone = "+91-9876543210",
                SupportEmail = "support@cafemanagement.com"
            };

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(payload);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting tracking for order {OrderId}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while retrieving tracking" });
            return res;
        }
    }

    [Function("CreateOrderIssue")]
    public async Task<HttpResponseData> CreateOrderIssue(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "orders/{id}/issues")] HttpRequestData req,
        string id)
    {
        try
        {
            var authHeader = req.Headers.GetValues("Authorization").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);
            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var username = principal.FindFirst(ClaimTypes.Name)?.Value;
            var role = principal.FindFirst(ClaimTypes.Role)?.Value;

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (role != "admin" && order.UserId != userId)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Access denied" });
                return forbidden;
            }

            var (issueRequest, validationError) = await ValidationHelper.ValidateBody<CreateOrderIssueRequest>(req);
            if (validationError != null) return validationError;

            var validCategories = new[] { "missing-item", "wrong-item", "damaged-item", "delay", "quality", "other" };
            var category = issueRequest.Category.Trim().ToLowerInvariant();
            if (!validCategories.Contains(category))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Invalid issue category" });
                return badRequest;
            }

            var issue = new OrderIssue
            {
                OrderId = id,
                OutletId = order.OutletId,
                UserId = userId ?? order.UserId,
                Username = username ?? order.Username,
                Category = category,
                Description = issueRequest.Description.Trim(),
                Status = "open",
                CreatedAt = MongoService.GetIstNow(),
                UpdatedAt = MongoService.GetIstNow()
            };

            var created = await _orderRepo.CreateOrderIssueAsync(issue);

            await _outbox.EnqueueAsync("OrderIssueNotification", "Order", id,
                new { OrderId = id, Category = category, Description = issue.Description, Username = issue.Username });

            var response = req.CreateResponse(HttpStatusCode.Created);
            await response.WriteAsJsonAsync(created);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error creating issue for order {OrderId}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while creating issue" });
            return res;
        }
    }

    [Function("GetOrderIssues")]
    public async Task<HttpResponseData> GetOrderIssues(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "orders/{id}/issues")] HttpRequestData req,
        string id)
    {
        try
        {
            var authHeader = req.Headers.GetValues("Authorization").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);
            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var isAdmin = RoleHelper.HasAnyRole(principal, new[] { RoleHelper.Admin });
            var isManager = RoleHelper.HasAnyRole(principal, new[] { RoleHelper.Manager });

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (!isAdmin && !isManager && order.UserId != userId)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Access denied" });
                return forbidden;
            }

            if (isManager && !isAdmin)
            {
                if (string.IsNullOrWhiteSpace(order.OutletId))
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = "Order is not assigned to an accessible outlet" });
                    return forbidden;
                }

                var (hasOutletAccess, _, accessError) = await OutletHelper.ValidateOutletAccess(
                    req, _auth, _userRepo, _staffRepo, _outletRepo, order.OutletId);
                if (!hasOutletAccess)
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Access denied" });
                    return forbidden;
                }
            }

            var issues = await _orderRepo.GetOrderIssuesAsync(id);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(issues);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting issues for order {OrderId}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while retrieving issues" });
            return res;
        }
    }

    [Function("UpdateOrderIssueStatus")]
    public async Task<HttpResponseData> UpdateOrderIssueStatus(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "orders/{id}/issues/{issueId}")] HttpRequestData req,
        string id,
        string issueId)
    {
        try
        {
            var (isAuthorized, _, role, errorResponse) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (string.Equals(role, RoleHelper.Manager, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(order.OutletId))
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Order is not assigned to an accessible outlet" });
                return forbidden;
            }

            var (hasOutletAccess, _, accessError) = await OutletHelper.ValidateOutletAccess(
                req, _auth, _userRepo, _staffRepo, _outletRepo, order.OutletId);
            if (!hasOutletAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Access denied" });
                return forbidden;
            }

            var (updateRequest, validationError) = await ValidationHelper.ValidateBody<UpdateOrderIssueStatusRequest>(req);
            if (validationError != null) return validationError;

            var nextStatus = updateRequest.Status.Trim().ToLowerInvariant();
            var validStatuses = new[] { "open", "in-progress", "resolved", "closed" };
            if (!validStatuses.Contains(nextStatus))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Invalid issue status" });
                return badRequest;
            }

            var updated = await _orderRepo.UpdateOrderIssueStatusAsync(id, issueId, nextStatus, updateRequest.ResolutionNotes, updateRequest.RefundProcessed);
            if (!updated)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Issue not found" });
                return notFound;
            }

            await TryAwardWorkflowLoyaltyPointsAsync(order);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, message = "Issue updated" });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating issue {IssueId} for order {OrderId}", issueId, id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while updating issue" });
            return res;
        }
    }

    [Function("CancelOrderItem")]
    public async Task<HttpResponseData> CancelOrderItem(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "orders/{id}/items/{menuItemId}/cancel")] HttpRequestData req,
        string id,
        string menuItemId)
    {
        try
        {
            var authHeader = req.Headers.GetValues("Authorization").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);
            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var role = principal.FindFirst(ClaimTypes.Role)?.Value;
            var isCashierRole = RoleHelper.HasAnyRole(principal, RoleHelper.CashierRoles);

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (!isCashierRole && order.UserId != userId)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Access denied" });
                return forbidden;
            }

            if (isCashierRole)
            {
                var (hasAccess, _, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo, order.OutletId);
                if (!hasAccess)
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Outlet access denied" });
                    return forbidden;
                }
            }

            if (order.Status != "pending" && order.Status != "confirmed" && order.Status != "scheduled")
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = $"Cannot modify items when order is '{order.Status}'" });
                return badRequest;
            }

            var (cancelRequest, validationError) = await ValidationHelper.ValidateBody<CancelOrderItemRequest>(req);
            if (validationError != null) return validationError;

            if (PhoneDeliveryOrderRules.IsPhoneOrder(order))
            {
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new { error = "Phone order items cannot be edited after payment review; cancel an unpaid order and recreate it" });
                return conflict;
            }

            var item = order.Items.FirstOrDefault(i => i.MenuItemId == menuItemId);
            if (item == null)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Item is not part of this order" });
                return badRequest;
            }

            if (!string.IsNullOrWhiteSpace(order.CouponCode) || order.LoyaltyPointsUsed > 0)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new
                {
                    error = "Individual items cannot be cancelled after applying a coupon or loyalty points. Cancel the full order so the discount is refunded correctly."
                });
                return badRequest;
            }

            if (!string.IsNullOrWhiteSpace(order.DineInSessionId))
            {
                var session = await DineInBillTotals.GetReconciliationSessionAsync(_orderRepo, order);
                if (string.Equals(session.PaymentStatus, "processing", StringComparison.OrdinalIgnoreCase))
                {
                    var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                    await conflict.WriteAsJsonAsync(new { error = "A table payment is being processed. Retry cancellation afterwards." });
                    return conflict;
                }
            }

            var qtyToCancel = Math.Min(item.Quantity, Math.Max(1, cancelRequest.Quantity));
            if (qtyToCancel >= item.Quantity)
            {
                if (order.Items.Count == 1)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = "Use cancel order to remove the final item so coupon and loyalty refunds are processed correctly" });
                    return badRequest;
                }
                order.Items.Remove(item);
            }
            else
            {
                item.Quantity -= qtyToCancel;
                item.Total = Math.Round(item.Price * item.Quantity, 2);
            }

            if (order.Items.Count == 0)
            {
                order.Status = "cancelled";
            }

            order.Subtotal = Math.Round(order.Items.Sum(i => i.Total), 2);
            order.Tax = 0m;
            order.PlatformCharge = order.Subtotal > 0 && order.OrderType != "dine-in" ? 2m : 0m;
            order.DiscountAmount = Math.Min(order.DiscountAmount, order.Subtotal);

            var loyaltyCap = Math.Max(0, order.Subtotal + order.Tax + order.PlatformCharge + order.DeliveryFee - order.DiscountAmount);
            order.LoyaltyDiscountAmount = Math.Min(order.LoyaltyDiscountAmount, loyaltyCap);
            order.Total = Math.Max(0, order.Subtotal + order.Tax + order.PlatformCharge + order.DeliveryFee - order.DiscountAmount - order.LoyaltyDiscountAmount);
            OrderDiscountPolicy.Apply(order);
            order.UpdatedAt = MongoService.GetIstNow();

            var updated = await _orderRepo.UpdateOrderAsync(order);
            if (!updated)
            {
                var error = req.CreateResponse(HttpStatusCode.InternalServerError);
                await error.WriteAsJsonAsync(new { error = "Failed to update order" });
                return error;
            }

            _ = _eventLog.LogEventAsync("Order", id, "ItemCancelled",
                actorId: userId,
                actorRole: role,
                newState: new { MenuItemId = menuItemId, QuantityCancelled = qtyToCancel, Subtotal = order.Subtotal, Total = order.Total },
                outletId: order.OutletId);

            if (!string.IsNullOrWhiteSpace(order.DineInSessionId))
            {
                try
                {
                    await DineInBillTotals.SynchronizeReconciledOrderAsync(_orderRepo, order);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Item cancellation for order {OrderId} was saved but its dine-in bill could not be updated", id);
                    var syncFailed = req.CreateResponse(HttpStatusCode.ServiceUnavailable);
                    await syncFailed.WriteAsJsonAsync(new
                    {
                        error = "The item cancellation was saved, but the table bill could not be updated. Refresh the table bill before taking payment; do not repeat the cancellation."
                    });
                    return syncFailed;
                }
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(MapToOrderResponse(order));
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error cancelling order item {MenuItemId} for order {OrderId}", menuItemId, id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while cancelling item" });
            return res;
        }
    }

    [Function("AdminReconcileOrder")]
    public async Task<HttpResponseData> AdminReconcileOrder(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "manage/orders/{id}/reconcile")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, adminUserId, role, errorResponse) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
            if (!isAuthorized || string.IsNullOrWhiteSpace(adminUserId))
            {
                return errorResponse!;
            }

            var (reconcileRequest, validationError) = await ValidationHelper.ValidateBody<AdminReconcileOrderRequest>(req);
            if (validationError != null) return validationError;

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (string.Equals(role, RoleHelper.Manager, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(order.OutletId))
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = "Order is not assigned to an accessible outlet" });
                    return forbidden;
                }

                var (hasOutletAccess, _, accessError) = await OutletHelper.ValidateOutletAccess(
                    req, _auth, _userRepo, _staffRepo, _outletRepo, order.OutletId);
                if (!hasOutletAccess)
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Access denied" });
                    return forbidden;
                }
            }

            var originalItems = order.Items.ToList();
            if (WelcomeCouponPolicy.IsWelcome(order.CouponCode) && order.DiscountAmount > 0)
                order.WelcomeCouponRedeemed = true;

            var isStaffOrder = reconcileRequest.IsStaffOrder ?? order.IsStaffOrder;
            var isFamilyOrder = reconcileRequest.IsFamilyOrder ?? order.IsFamilyOrder;
            if (isStaffOrder && isFamilyOrder)
            {
                var badDiscount = req.CreateResponse(HttpStatusCode.BadRequest);
                await badDiscount.WriteAsJsonAsync(new { error = "Choose either Staff Order or Family Order, not both." });
                return badDiscount;
            }
            if (((isStaffOrder && !order.IsStaffOrder) || (isFamilyOrder && !order.IsFamilyOrder))
                && !string.Equals(order.OrderType, "dine-in", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(order.OrderType, "pickup", StringComparison.OrdinalIgnoreCase))
            {
                var invalidStaffOrder = req.CreateResponse(HttpStatusCode.BadRequest);
                await invalidStaffOrder.WriteAsJsonAsync(new { error = "Staff and Family Order discounts are available only for Dine-In and Takeaway orders." });
                return invalidStaffOrder;
            }

            DineInSession? reconciliationSession = null;
            if ((isStaffOrder || isFamilyOrder) && (reconcileRequest.ManualSubtotalOverride.HasValue || reconcileRequest.ManualTotalOverride.HasValue))
            {
                var invalidOverride = req.CreateResponse(HttpStatusCode.BadRequest);
                await invalidOverride.WriteAsJsonAsync(new { error = "Staff and Family Orders use item prices and fixed 20% or 30% discounts. Change the items or charges instead of overriding subtotal or total." });
                return invalidOverride;
            }
            if (!string.IsNullOrWhiteSpace(order.DineInSessionId))
            {
                DineInSession session;
                try
                {
                    session = await DineInBillTotals.GetReconciliationSessionAsync(_orderRepo, order);
                }
                catch (InvalidOperationException ex)
                {
                    _log.LogWarning(ex, "Unable to verify dine-in session for reconciliation of order {OrderId}", id);
                    var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                    await conflict.WriteAsJsonAsync(new { error = "The order's linked dine-in session could not be verified." });
                    return conflict;
                }
                if (string.Equals(session.PaymentStatus, "processing", StringComparison.OrdinalIgnoreCase))
                {
                    var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                    await conflict.WriteAsJsonAsync(new { error = "A table payment is being processed. Retry reconciliation afterwards." });
                    return conflict;
                }
                reconciliationSession = session;
            }

            if (reconciliationSession?.TableDiscountType is string tableDiscount
                && (isStaffOrder != (tableDiscount == "staff") || isFamilyOrder != (tableDiscount == "family")))
            {
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new { error = "Use the waiter table discount controls to change the discount across the whole bill." });
                return conflict;
            }

            var retainOrderHappyHour = HappyHourCouponPolicy.IsHappyHourCoupon(order.CouponCode)
                && !reconcileRequest.ClearCouponAndLoyalty && !isStaffOrder && !isFamilyOrder;
            var retainTableHappyHour = HappyHourCouponPolicy.IsHappyHourCoupon(reconciliationSession?.CouponCode)
                && !isStaffOrder && !isFamilyOrder;
            if ((retainOrderHappyHour || retainTableHappyHour)
                && (reconcileRequest.ManualSubtotalOverride.HasValue || reconcileRequest.ManualTotalOverride.HasValue
                    || reconcileRequest.LoyaltyDiscountAmount > 0 || order.LoyaltyPointsUsed > 0
                    || (retainOrderHappyHour && order.LoyaltyDiscountAmount > 0)
                    || (retainTableHappyHour && reconcileRequest.DiscountAmount > 0)))
            {
                var invalidHappyOverride = req.CreateResponse(HttpStatusCode.BadRequest);
                await invalidHappyOverride.WriteAsJsonAsync(new {
                    error = retainTableHappyHour
                        ? "HAPPY10 on the table uses item prices and a fixed 10% discount. Remove it from the table bill before applying manual totals or additional discounts."
                        : "HAPPY10 uses item prices and a fixed 10% discount on eligible items. Clear the coupon before applying manual totals or loyalty discounts."
                });
                return invalidHappyOverride;
            }

            var normalizedStatus = reconcileRequest.Status?.Trim().ToLowerInvariant();
            var normalizedPaymentStatus = reconcileRequest.PaymentStatus?.Trim().ToLowerInvariant();
            var normalizedPaymentMethod = reconcileRequest.PaymentMethod?.Trim().ToLowerInvariant();

            var validStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "scheduled", "pending", "confirmed", "preparing", "ready",
                "served", "out-for-delivery", "delivered", "cancelled", "awaiting_waiter_approval"
            };
            var validPaymentStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "pending", "paid", "refunded", "partially_paid", "unpaid", "pending_verification", "pending_cash", "processing"
            };
            var validPaymentMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "cod", "upi-qr", "dine_in_tab", "cash_at_counter"
            };

            if (!string.IsNullOrWhiteSpace(normalizedStatus) && !validStatuses.Contains(normalizedStatus))
            {
                var badStatus = req.CreateResponse(HttpStatusCode.BadRequest);
                await badStatus.WriteAsJsonAsync(new
                {
                    error = $"Invalid status. Valid values: {string.Join(", ", validStatuses.OrderBy(x => x))}"
                });
                return badStatus;
            }

            if (!string.IsNullOrWhiteSpace(normalizedPaymentStatus) && !validPaymentStatuses.Contains(normalizedPaymentStatus))
            {
                var badPaymentStatus = req.CreateResponse(HttpStatusCode.BadRequest);
                await badPaymentStatus.WriteAsJsonAsync(new
                {
                    error = $"Invalid payment status. Valid values: {string.Join(", ", validPaymentStatuses.OrderBy(x => x))}"
                });
                return badPaymentStatus;
            }

            if (!string.IsNullOrWhiteSpace(normalizedPaymentMethod) && !validPaymentMethods.Contains(normalizedPaymentMethod))
            {
                var badPaymentMethod = req.CreateResponse(HttpStatusCode.BadRequest);
                await badPaymentMethod.WriteAsJsonAsync(new
                {
                    error = $"Invalid payment method. Valid values: {string.Join(", ", validPaymentMethods.OrderBy(x => x))}"
                });
                return badPaymentMethod;
            }

            if (reconcileRequest.ReconcileSessionPaymentMethod
                && normalizedPaymentMethod is not ("cod" or "cash_at_counter" or "upi-qr"))
            {
                var invalidSessionMethod = req.CreateResponse(HttpStatusCode.BadRequest);
                await invalidSessionMethod.WriteAsJsonAsync(new { error = "Choose Cash/COD or UPI to correct the session's recorded collection." });
                return invalidSessionMethod;
            }
            var reclassifySessionPayments = !string.IsNullOrWhiteSpace(order.DineInSessionId)
                && normalizedPaymentMethod is ("cod" or "cash_at_counter" or "upi-qr")
                && (reconcileRequest.ReconcileSessionPaymentMethod
                    || !string.Equals(order.PaymentMethod, normalizedPaymentMethod, StringComparison.OrdinalIgnoreCase));

            var oldState = new
            {
                order.IsStaffOrder,
                order.StaffDiscountAmount,
                order.IsFamilyOrder,
                order.FamilyDiscountAmount,
                order.CreatedAt,
                order.Status,
                order.PaymentStatus,
                order.PaymentMethod,
                order.Subtotal,
                order.Tax,
                order.PlatformCharge,
                order.DeliveryFee,
                order.PackagingCharge,
                order.DiscountAmount,
                order.LoyaltyDiscountAmount,
                order.Total,
                ItemsCount = order.Items.Count
            };

            var now = MongoService.GetIstNow();

            if (reconcileRequest.Items != null)
            {
                if (reconcileRequest.Items.Count == 0)
                {
                    var badItems = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badItems.WriteAsJsonAsync(new { error = "When provided, items list cannot be empty" });
                    return badItems;
                }

                var existingDineInItems = !string.IsNullOrWhiteSpace(order.DineInSessionId)
                    ? order.Items.ToList()
                    : new List<OrderItem>();
                order.Items = reconcileRequest.Items.Select(item =>
                {
                    var addOns = (item.SelectedAddOns ?? new List<OrderItemAddOn>())
                        .Where(a => !string.IsNullOrWhiteSpace(a.Name) && a.Price >= 0)
                        .Select(a => new OrderItemAddOn
                        {
                            Name = a.Name.Trim(),
                            Price = Math.Round(a.Price, 2)
                        })
                        .ToList();

                    var addOnTotal = Math.Round(addOns.Sum(a => a.Price), 2);
                    var baseUnitPrice = Math.Round(item.BaseUnitPrice, 2);
                    var unitPrice = Math.Round(baseUnitPrice + addOnTotal, 2);
                    var total = Math.Round(unitPrice * item.Quantity, 2);

                    var updatedItem = new OrderItem
                    {
                        MenuItemId = item.MenuItemId.Trim(),
                        Name = item.Name.Trim(),
                        Description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim(),
                        CategoryName = string.IsNullOrWhiteSpace(item.CategoryName) ? null : item.CategoryName.Trim(),
                        Quantity = item.Quantity,
                        BaseUnitPrice = baseUnitPrice,
                        Price = unitPrice,
                        SelectedVariantName = string.IsNullOrWhiteSpace(item.SelectedVariantName) ? null : item.SelectedVariantName.Trim(),
                        SelectedVariantPrice = string.IsNullOrWhiteSpace(item.SelectedVariantName) ? null : baseUnitPrice,
                        SelectedAddOns = addOns,
                        AddOnTotal = addOnTotal,
                        Total = total
                    };
                    var matchingIndex = existingDineInItems.FindIndex(existing =>
                        existing.MenuItemId == updatedItem.MenuItemId
                        && existing.Quantity == updatedItem.Quantity
                        && existing.Price == updatedItem.Price
                        && string.Equals(existing.SelectedVariantName, updatedItem.SelectedVariantName, StringComparison.Ordinal)
                        && (existing.SelectedAddOns ?? new List<OrderItemAddOn>()).Count == addOns.Count
                        && (existing.SelectedAddOns ?? new List<OrderItemAddOn>())
                            .Zip(addOns).All(pair => pair.First.Name == pair.Second.Name && pair.First.Price == pair.Second.Price));
                    if (matchingIndex >= 0)
                    {
                        var existing = existingDineInItems[matchingIndex];
                        updatedItem.CategoryId = existing.CategoryId;
                        updatedItem.KitchenStatus = existing.KitchenStatus;
                        updatedItem.KitchenReadyAt = existing.KitchenReadyAt;
                        updatedItem.KitchenReadyByUserId = existing.KitchenReadyByUserId;
                        updatedItem.ServedAt = existing.ServedAt;
                        updatedItem.ServedByUserId = existing.ServedByUserId;
                        existingDineInItems.RemoveAt(matchingIndex);
                    }
                    return updatedItem;
                }).ToList();
            }

            if (order.Items.Count == 0)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Order must contain at least one item" });
                return badRequest;
            }

            order.Status = string.IsNullOrWhiteSpace(normalizedStatus) ? order.Status : normalizedStatus;
            order.PaymentStatus = string.IsNullOrWhiteSpace(normalizedPaymentStatus) ? order.PaymentStatus : normalizedPaymentStatus;
            order.PaymentMethod = string.IsNullOrWhiteSpace(normalizedPaymentMethod) ? order.PaymentMethod : normalizedPaymentMethod;

            order.UpiReference = reconcileRequest.UpiReference?.Trim();
            order.DeliveryAddress = reconcileRequest.DeliveryAddress?.Trim();
            order.PhoneNumber = reconcileRequest.PhoneNumber?.Trim();
            order.CustomerName = reconcileRequest.CustomerName?.Trim();
            order.Notes = reconcileRequest.Notes?.Trim();
            order.PreparationNotes = reconcileRequest.PreparationNotes?.Trim();

            if (!string.IsNullOrWhiteSpace(reconcileRequest.CreatedAt))
            {
                if (!DateTimeOffset.TryParse(reconcileRequest.CreatedAt.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsedCreatedAt))
                {
                    var badCreatedAt = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badCreatedAt.WriteAsJsonAsync(new
                    {
                        error = "Invalid createdAt value. Use an ISO timestamp like 2026-11-02T10:00:00+05:30."
                    });
                    return badCreatedAt;
                }

                var createdAtIsUtc = OrderDateHelper.IsCreatedAtUtc(order);
                order.CreatedAt = createdAtIsUtc
                    ? parsedCreatedAt.UtcDateTime
                    : parsedCreatedAt.DateTime;
                order.CreatedAtIsUtc = createdAtIsUtc;
            }

            if (reconcileRequest.ClearCouponAndLoyalty)
            {
                order.CouponCode = null;
                order.LoyaltyPointsUsed = 0;
                order.DiscountAmount = 0;
                order.LoyaltyDiscountAmount = 0;
            }

            if ((order.IsStaffOrder && !isStaffOrder) || (order.IsFamilyOrder && !isFamilyOrder))
            {
                order.StaffDiscountAmount = 0;
                order.FamilyDiscountAmount = 0;
                order.DiscountAmount = 0;
            }
            order.IsStaffOrder = isStaffOrder;
            order.IsFamilyOrder = isFamilyOrder;

            order.Subtotal = reconcileRequest.ManualSubtotalOverride.HasValue
                ? Math.Round(reconcileRequest.ManualSubtotalOverride.Value, 2)
                : Math.Round(order.Items.Sum(i => i.Total), 2);

            order.Tax = Math.Round(reconcileRequest.Tax ?? order.Tax, 2);
            order.PlatformCharge = string.Equals(order.OrderType, "dine-in", StringComparison.OrdinalIgnoreCase)
                ? 0m : Math.Round(reconcileRequest.PlatformCharge ?? order.PlatformCharge, 2);
            order.DeliveryFee = Math.Round(reconcileRequest.DeliveryFee ?? order.DeliveryFee, 2);
            order.PackagingCharge = Math.Round(reconcileRequest.PackagingCharge ?? order.PackagingCharge, 2);
            order.DiscountAmount = Math.Round(reconcileRequest.DiscountAmount ?? order.DiscountAmount, 2);
            order.LoyaltyDiscountAmount = Math.Round(reconcileRequest.LoyaltyDiscountAmount ?? order.LoyaltyDiscountAmount, 2);

            if (retainOrderHappyHour || HappyHourCouponPolicy.IsHappyHourCoupon(reconciliationSession?.CouponCode))
            {
                try
                {
                    await HappyHourCouponPolicy.PopulateReconciliationEligibilityAsync(
                        _menuRepo, order, originalItems, reconciliationSession);
                }
                catch (InvalidOperationException ex)
                {
                    _log.LogWarning(ex, "Unable to verify HAPPY10 eligibility for reconciliation of order {OrderId}", id);
                    var invalidEligibility = req.CreateResponse(HttpStatusCode.Conflict);
                    await invalidEligibility.WriteAsJsonAsync(new {
                        error = "Cannot verify HAPPY10 eligibility for the edited items. Select valid menu items or restore the original items."
                    });
                    return invalidEligibility;
                }
            }
            if (retainOrderHappyHour)
            {
                order.DiscountAmount = HappyHourCouponPolicy.CalculateDiscount(order.Items);
                order.LoyaltyPointsUsed = 0;
                order.LoyaltyDiscountAmount = 0;
            }

            var gross = Math.Max(0, order.Subtotal + order.Tax + order.PlatformCharge + order.DeliveryFee + order.PackagingCharge);
            order.DiscountAmount = Math.Min(Math.Max(0, order.DiscountAmount), gross);
            var afterDiscount = Math.Max(0, gross - order.DiscountAmount);
            order.LoyaltyDiscountAmount = Math.Min(Math.Max(0, order.LoyaltyDiscountAmount), afterDiscount);

            order.Total = reconcileRequest.ManualTotalOverride.HasValue
                ? Math.Round(Math.Max(0, reconcileRequest.ManualTotalOverride.Value), 2)
                : Math.Round(Math.Max(0, gross - order.DiscountAmount - order.LoyaltyDiscountAmount), 2);
            OrderDiscountPolicy.Apply(order);

            var reconcilePaidBill = reconcileRequest.Items != null || order.Total != oldState.Total
                || order.IsStaffOrder != oldState.IsStaffOrder
                || order.IsFamilyOrder != oldState.IsFamilyOrder
                || !string.Equals(order.Status, oldState.Status, StringComparison.OrdinalIgnoreCase);
            string? paidSessionPaymentMethod = null;
            if (reconcilePaidBill && reconciliationSession != null
                && string.Equals(reconciliationSession.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    paidSessionPaymentMethod = DineInBillTotals.ResolvePaidSessionPaymentMethod(reconciliationSession, normalizedPaymentMethod);
                }
                catch (InvalidOperationException ex)
                {
                    _log.LogWarning(ex, "Payment method required for paid session reconciliation of order {OrderId}", id);
                    var invalidMethod = req.CreateResponse(HttpStatusCode.BadRequest);
                    await invalidMethod.WriteAsJsonAsync(new { error = ex.Message });
                    return invalidMethod;
                }
            }

            if (reconcileRequest.ClearDeliveryPartnerAssignment || string.Equals(order.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                order.DeliveryPartnerId = null;
                order.DeliveryPartnerName = null;
                order.NotifiedAt = null;
                order.NotifiedTargetsCount = 0;
            }

            if (string.Equals(order.Status, "delivered", StringComparison.OrdinalIgnoreCase))
            {
                if (!order.CompletedAt.HasValue)
                {
                    order.CompletedAt = now;
                    order.CompletedAtIsUtc = false;
                }
            }
            else if (!string.IsNullOrWhiteSpace(normalizedStatus))
            {
                order.CompletedAt = null;
                order.CompletedAtIsUtc = null;
            }

            if (string.Equals(order.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
            {
                order.PaymentRecordedByUserId = adminUserId;
                order.PaymentRecordedAt ??= now;
            }
            else if (!string.IsNullOrWhiteSpace(normalizedPaymentStatus))
            {
                order.PaymentRecordedByUserId = null;
                order.PaymentRecordedAt = null;
            }

            order.UpdatedAt = now;
            order.LastReconciledAt = now;
            order.LastReconciledByUserId = adminUserId;
            order.LastReconciledByRole = string.IsNullOrWhiteSpace(role) ? RoleHelper.Admin : role;
            order.LastReconciliationReason = reconcileRequest.Reason.Trim();

            var updated = await _orderRepo.UpdateOrderAsync(order);
            if (!updated)
            {
                var updateFailed = req.CreateResponse(HttpStatusCode.InternalServerError);
                await updateFailed.WriteAsJsonAsync(new { error = "Failed to reconcile order" });
                return updateFailed;
            }

            _ = _eventLog.LogEventAsync("Order", id, "AdminReconciled",
                actorId: adminUserId,
                actorRole: string.IsNullOrWhiteSpace(role) ? RoleHelper.Admin : role,
                oldState: oldState,
                newState: new
                {
                    order.IsStaffOrder,
                    order.StaffDiscountAmount,
                    order.IsFamilyOrder,
                    order.FamilyDiscountAmount,
                    order.CreatedAt,
                    order.Status,
                    order.PaymentStatus,
                    order.PaymentMethod,
                    order.Subtotal,
                    order.Tax,
                    order.PlatformCharge,
                    order.DeliveryFee,
                    order.PackagingCharge,
                    order.DiscountAmount,
                    order.LoyaltyDiscountAmount,
                    order.Total,
                    ItemsCount = order.Items.Count,
                    Reason = order.LastReconciliationReason
                },
                outletId: order.OutletId);

            if (!string.IsNullOrWhiteSpace(order.DineInSessionId))
            {
                try
                {
                    await DineInBillTotals.SynchronizeReconciledOrderAsync(_orderRepo, order,
                        reclassifySessionPayments
                            ? (normalizedPaymentMethod == "cod" ? "cash_at_counter" : normalizedPaymentMethod)
                            : null, paidSessionPaymentMethod, reconcilePaidBill);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Order {OrderId} was reconciled but its dine-in bill could not be updated", id);
                    var syncFailed = req.CreateResponse(HttpStatusCode.ServiceUnavailable);
                    await syncFailed.WriteAsJsonAsync(new
                    {
                        error = "The order was saved, but the table bill could not be updated. Retry reconciliation after checking the table payment."
                    });
                    return syncFailed;
                }
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(MapToOrderResponse(order));
            return response;
        }
        catch (MongoWriteException ex) when (WelcomeCouponPolicy.IsDuplicateRedemption(ex))
        {
            var conflict = req.CreateResponse(HttpStatusCode.Conflict);
            await conflict.WriteAsJsonAsync(new { error = WelcomeCouponPolicy.AlreadyUsedMessage });
            return conflict;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error reconciling order {OrderId}", id);
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "An error occurred while reconciling order" });
            return error;
        }
    }

    [Function("AdminReconcileOrderLegacyRoute")]
    public Task<HttpResponseData> AdminReconcileOrderLegacyRoute(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "orders/{id}/reconcile")] HttpRequestData req,
        string id)
    {
        return AdminReconcileOrder(req, id);
    }

    [Function("AdminCreateMissedOrder")]
    public async Task<HttpResponseData> AdminCreateMissedOrder(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "manage/orders/reconcile/missed")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, adminUserId, role, errorResponse) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
            if (!isAuthorized || string.IsNullOrWhiteSpace(adminUserId))
            {
                return errorResponse!;
            }

            var (hasOutletAccess, outletId, outletError) = await OutletHelper.ValidateOutletAccess(
                req, _auth, _userRepo, _staffRepo, _outletRepo);
            if (!hasOutletAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = outletError ?? "Unable to validate outlet access" });
                return forbidden;
            }
            if (string.IsNullOrWhiteSpace(outletId))
            {
                var badOutlet = req.CreateResponse(HttpStatusCode.BadRequest);
                await badOutlet.WriteAsJsonAsync(new { error = "Please select an outlet before adding missed orders" });
                return badOutlet;
            }

            var (createRequest, validationError) = await ValidationHelper.ValidateBody<AdminCreateMissedOrderRequest>(req);
            if (validationError != null) return validationError;

            if (!DateTimeOffset.TryParse(createRequest.CreatedAt.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsedCreatedAt))
            {
                var badCreatedAt = req.CreateResponse(HttpStatusCode.BadRequest);
                await badCreatedAt.WriteAsJsonAsync(new
                {
                    error = "Invalid createdAt value. Use an ISO timestamp like 2026-11-02T10:00:00+05:30."
                });
                return badCreatedAt;
            }

            var normalizedStatus = string.IsNullOrWhiteSpace(createRequest.Status)
                ? "delivered"
                : createRequest.Status.Trim().ToLowerInvariant();
            var normalizedPaymentStatus = string.IsNullOrWhiteSpace(createRequest.PaymentStatus)
                ? "paid"
                : createRequest.PaymentStatus.Trim().ToLowerInvariant();
            var normalizedPaymentMethod = string.IsNullOrWhiteSpace(createRequest.PaymentMethod)
                ? "cash_at_counter"
                : createRequest.PaymentMethod.Trim().ToLowerInvariant();
            var orderType = createRequest.OrderType.Trim().ToLowerInvariant();
            var channel = NormalizeOrderChannel(createRequest.Channel, orderType);

            var validStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "scheduled", "pending", "confirmed", "preparing", "ready",
                "served", "out-for-delivery", "delivered", "cancelled", "awaiting_waiter_approval"
            };
            var validPaymentStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "pending", "paid", "refunded", "partially_paid", "unpaid", "pending_verification", "pending_cash", "processing"
            };
            var validPaymentMethods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "cod", "upi-qr", "dine_in_tab", "cash_at_counter"
            };

            if (!validStatuses.Contains(normalizedStatus))
            {
                var badStatus = req.CreateResponse(HttpStatusCode.BadRequest);
                await badStatus.WriteAsJsonAsync(new
                {
                    error = $"Invalid status. Valid values: {string.Join(", ", validStatuses.OrderBy(x => x))}"
                });
                return badStatus;
            }

            if (!validPaymentStatuses.Contains(normalizedPaymentStatus))
            {
                var badPaymentStatus = req.CreateResponse(HttpStatusCode.BadRequest);
                await badPaymentStatus.WriteAsJsonAsync(new
                {
                    error = $"Invalid payment status. Valid values: {string.Join(", ", validPaymentStatuses.OrderBy(x => x))}"
                });
                return badPaymentStatus;
            }

            if (!validPaymentMethods.Contains(normalizedPaymentMethod))
            {
                var badPaymentMethod = req.CreateResponse(HttpStatusCode.BadRequest);
                await badPaymentMethod.WriteAsJsonAsync(new
                {
                    error = $"Invalid payment method. Valid values: {string.Join(", ", validPaymentMethods.OrderBy(x => x))}"
                });
                return badPaymentMethod;
            }

            var orderItems = createRequest.Items.Select(item =>
            {
                var addOns = (item.SelectedAddOns ?? new List<OrderItemAddOn>())
                    .Where(a => !string.IsNullOrWhiteSpace(a.Name) && a.Price >= 0)
                    .Select(a => new OrderItemAddOn
                    {
                        Name = a.Name.Trim(),
                        Price = Math.Round(a.Price, 2)
                    })
                    .ToList();

                var addOnTotal = Math.Round(addOns.Sum(a => a.Price), 2);
                var baseUnitPrice = Math.Round(item.BaseUnitPrice, 2);
                var unitPrice = Math.Round(baseUnitPrice + addOnTotal, 2);
                var total = Math.Round(unitPrice * item.Quantity, 2);

                return new OrderItem
                {
                    MenuItemId = item.MenuItemId.Trim(),
                    Name = item.Name.Trim(),
                    Description = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description.Trim(),
                    CategoryName = string.IsNullOrWhiteSpace(item.CategoryName) ? null : item.CategoryName.Trim(),
                    Quantity = item.Quantity,
                    BaseUnitPrice = baseUnitPrice,
                    Price = unitPrice,
                    SelectedVariantName = string.IsNullOrWhiteSpace(item.SelectedVariantName) ? null : item.SelectedVariantName.Trim(),
                    SelectedVariantPrice = string.IsNullOrWhiteSpace(item.SelectedVariantName) ? null : baseUnitPrice,
                    SelectedAddOns = addOns,
                    AddOnTotal = addOnTotal,
                    Total = total
                };
            }).ToList();

            if (orderItems.Count == 0)
            {
                var badItems = req.CreateResponse(HttpStatusCode.BadRequest);
                await badItems.WriteAsJsonAsync(new { error = "At least one order item is required" });
                return badItems;
            }

            var computedSubtotal = Math.Round(orderItems.Sum(x => x.Total), 2);
            var subtotal = createRequest.ManualSubtotalOverride.HasValue
                ? Math.Round(Math.Max(0, createRequest.ManualSubtotalOverride.Value), 2)
                : computedSubtotal;
            var tax = Math.Round(Math.Max(0, createRequest.Tax ?? 0), 2);
            var platformCharge = orderType == "dine-in"
                ? 0m : Math.Round(Math.Max(0, createRequest.PlatformCharge ?? 0), 2);
            var deliveryFee = Math.Round(Math.Max(0, createRequest.DeliveryFee ?? 0), 2);
            var packagingCharge = Math.Round(Math.Max(0, createRequest.PackagingCharge ?? 0), 2);
            var discountAmount = Math.Round(Math.Max(0, createRequest.DiscountAmount ?? 0), 2);
            var loyaltyDiscountAmount = Math.Round(Math.Max(0, createRequest.LoyaltyDiscountAmount ?? 0), 2);

            var computedTotal = Math.Round(subtotal + tax + platformCharge + deliveryFee + packagingCharge - discountAmount - loyaltyDiscountAmount, 2);
            var total = createRequest.ManualTotalOverride.HasValue
                ? Math.Round(Math.Max(0, createRequest.ManualTotalOverride.Value), 2)
                : Math.Max(0, computedTotal);

            discountAmount = Math.Min(discountAmount, subtotal + tax + platformCharge + deliveryFee + packagingCharge);
            loyaltyDiscountAmount = Math.Min(loyaltyDiscountAmount, Math.Max(0, subtotal + tax + platformCharge + deliveryFee + packagingCharge - discountAmount));

            var now = MongoService.GetIstNow();
            var createdAt = parsedCreatedAt.DateTime;
            var displayName = string.IsNullOrWhiteSpace(createRequest.Username)
                ? (string.IsNullOrWhiteSpace(createRequest.CustomerName) ? "Walk-in customer" : createRequest.CustomerName!.Trim())
                : createRequest.Username.Trim();

            var order = new Order
            {
                Id = ObjectId.GenerateNewId().ToString(),
                OutletId = outletId,
                UserId = adminUserId,
                Username = displayName,
                CustomerName = string.IsNullOrWhiteSpace(createRequest.CustomerName) ? null : createRequest.CustomerName.Trim(),
                OrderSource = string.IsNullOrWhiteSpace(createRequest.OrderSource) ? null : createRequest.OrderSource.Trim().ToLowerInvariant(),
                Items = orderItems,
                Subtotal = subtotal,
                Tax = tax,
                PlatformCharge = platformCharge,
                Total = total,
                Status = normalizedStatus,
                PaymentStatus = normalizedPaymentStatus,
                PaymentMethod = normalizedPaymentMethod,
                UpiReference = string.IsNullOrWhiteSpace(createRequest.UpiReference) ? null : createRequest.UpiReference.Trim(),
                DeliveryAddress = string.IsNullOrWhiteSpace(createRequest.DeliveryAddress) ? null : createRequest.DeliveryAddress.Trim(),
                PhoneNumber = string.IsNullOrWhiteSpace(createRequest.PhoneNumber) ? null : createRequest.PhoneNumber.Trim(),
                Notes = string.IsNullOrWhiteSpace(createRequest.Notes) ? null : createRequest.Notes.Trim(),
                PreparationNotes = string.IsNullOrWhiteSpace(createRequest.PreparationNotes) ? null : createRequest.PreparationNotes.Trim(),
                DiscountAmount = discountAmount,
                LoyaltyDiscountAmount = loyaltyDiscountAmount,
                DeliveryFee = deliveryFee,
                PackagingCharge = packagingCharge,
                OrderType = orderType,
                Channel = channel,
                CreatedAt = createdAt,
                UpdatedAt = now,
                LastReconciledAt = now,
                LastReconciledByUserId = adminUserId,
                LastReconciledByRole = string.IsNullOrWhiteSpace(role) ? RoleHelper.Admin : role,
                LastReconciliationReason = createRequest.Reason.Trim(),
                CompletedAt = normalizedStatus == "delivered" ? createdAt : null,
                PaymentRecordedByUserId = normalizedPaymentStatus == "paid" ? adminUserId : null,
                PaymentRecordedAt = normalizedPaymentStatus == "paid" ? createdAt : null
            };

            var createdOrder = await _orderRepo.CreateOrderAsync(order);

            _ = _eventLog.LogEventAsync("Order", createdOrder.Id!, "AdminInsertedMissedOrder",
                actorId: adminUserId,
                actorRole: string.IsNullOrWhiteSpace(role) ? RoleHelper.Admin : role,
                newState: new
                {
                    createdOrder.Id,
                    createdOrder.OrderType,
                    createdOrder.Channel,
                    createdOrder.OrderSource,
                    createdOrder.Status,
                    createdOrder.PaymentStatus,
                    createdOrder.Total,
                    createdOrder.CreatedAt,
                    createdOrder.LastReconciliationReason
                },
                outletId: createdOrder.OutletId);

            var response = req.CreateResponse(HttpStatusCode.Created);
            await response.WriteAsJsonAsync(MapToOrderResponse(createdOrder));
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error creating missed order from reconciliation");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "An error occurred while creating missed order" });
            return error;
        }
    }

    [Function("AdminCreateMissedOrderLegacyRoute")]
    public Task<HttpResponseData> AdminCreateMissedOrderLegacyRoute(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "orders/reconcile/missed")] HttpRequestData req)
    {
        return AdminCreateMissedOrder(req);
    }

    /// <summary>
    /// Updates the status of an order (Admin, Manager, Cashier)
    /// </summary>
    /// <param name="req">HTTP request with new status (pending, confirmed, preparing, ready, out-for-delivery, delivered, cancelled)</param>
    /// <param name="id">The order ID</param>
    /// <returns>Updated order details</returns>
    /// <response code="200">Order status successfully updated</response>
    /// <response code="400">Invalid status or order not found</response>
    /// <response code="401">User not authenticated</response>
    /// <response code="403">User not authorized</response>
    // PUT: Update order status
    [Function("UpdateOrderStatus")]
    public async Task<HttpResponseData> UpdateOrderStatus(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "orders/{id}/status")] HttpRequestData req,
        string id)
    {
        try
        {
            // Validate admin/manager/cashier authorization
            var (isAuthorized, userId, role, errorResponse) = await AuthorizationHelper.ValidateCashierRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (statusRequest, validationError) = await ValidationHelper.ValidateBody<UpdateOrderStatusRequest>(req);
            if (validationError != null) return validationError;

            // Validate status value
            var validStatuses = new[] { "pending", "confirmed", "preparing", "ready", "out-for-delivery", "delivered", "cancelled" };
            if (!validStatuses.Contains(statusRequest.Status.ToLower()))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = $"Invalid status. Valid values: {string.Join(", ", validStatuses)}" });
                return badRequest;
            }

            var oldOrder = await _orderRepo.GetOrderByIdAsync(id);
            if (oldOrder == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }
            if (!string.Equals(role, RoleHelper.Admin, StringComparison.OrdinalIgnoreCase))
            {
                var (hasAccess, _, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo, oldOrder.OutletId);
                if (!hasAccess)
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Outlet access denied" });
                    return forbidden;
                }
            }

            var requiredChannel = ParseChannelQuery(req.Url.Query);
            if (!string.IsNullOrWhiteSpace(requiredChannel) && !IsChannelMatch(oldOrder.Channel, requiredChannel))
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = $"Order channel does not match required '{requiredChannel}'" });
                return forbidden;
            }

            var oldStatus = oldOrder.Status;
            var nextStatus = statusRequest.Status.ToLowerInvariant();

            if (PhoneDeliveryOrderRules.IsPhoneOrder(oldOrder))
            {
                var (access, _, _) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo, oldOrder.OutletId);
                var block = PhoneDeliveryOrderRules.WorkflowBlockReason(oldOrder, nextStatus);
                if (!access || block != null)
                {
                    var conflict = req.CreateResponse(!access ? HttpStatusCode.Forbidden : HttpStatusCode.Conflict);
                    await conflict.WriteAsJsonAsync(new { error = !access ? "Outlet access denied" : block });
                    return conflict;
                }
            }

            if (!IsValidStatusTransition(oldStatus, nextStatus))
            {
                var badTransition = req.CreateResponse(HttpStatusCode.BadRequest);
                await badTransition.WriteAsJsonAsync(new { error = $"Invalid status transition from '{oldStatus}' to '{nextStatus}'" });
                return badTransition;
            }

            if (RequiresPaymentConfirmationBeforeProgress(oldOrder, nextStatus))
            {
                var paymentRequired = req.CreateResponse(HttpStatusCode.BadRequest);
                await paymentRequired.WriteAsJsonAsync(new { error = "Payment is pending. Confirm payment before moving this order to next workflow step." });
                return paymentRequired;
            }

            if (nextStatus == "out-for-delivery" && oldOrder.OrderType == "delivery")
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Delivery partner must pick up the ready order to move it to out-for-delivery" });
                return badRequest;
            }

            var success = PhoneDeliveryOrderRules.IsPhoneOrder(oldOrder)
                ? await _orderRepo.TryUpdateOrderStatusAsync(id, new[] { oldStatus }, nextStatus)
                : await _orderRepo.UpdateOrderStatusAsync(id, nextStatus);

            if (!success)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (nextStatus == "cancelled")
                await _mongo.ReleasePhonePartnerAsync(oldOrder);

            // Event sourcing: record status transition (FLAW 15)
            _ = _eventLog.LogEventAsync("Order", id, "StatusChanged",
                actorId: userId, actorRole: string.IsNullOrWhiteSpace(role) ? "staff" : role,
                oldState: new { Status = oldStatus },
                newState: new { Status = nextStatus },
                outletId: order?.OutletId);

            // Outbox: enqueue status update notifications (FLAW 17)
            if (order != null && !string.IsNullOrEmpty(order.PhoneNumber))
            {
                await _outbox.EnqueueAsync("StatusUpdateWhatsApp", "Order", id,
                    new { PhoneNumber = order.PhoneNumber, Username = order.CustomerName ?? order.Username ?? "Customer", OrderId = order.Id!, Status = statusRequest.Status });
            }

            var shouldSendStatusEmail = string.Equals(nextStatus, "confirmed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(nextStatus, "delivered", StringComparison.OrdinalIgnoreCase);

            if (order != null && !string.IsNullOrEmpty(order.UserEmail) && shouldSendStatusEmail)
            {
                await _outbox.EnqueueAsync("StatusUpdateEmail", "Order", id,
                    new { Email = order.UserEmail, Username = order.CustomerName ?? order.Username ?? "Customer", OrderId = order.Id!, Status = statusRequest.Status });
            }

            if (order != null && !string.IsNullOrEmpty(order.UserId))
            {
                await _outbox.EnqueueAsync("StatusUpdateNotification", "Order", id,
                    new { OrderId = order.Id!, Status = statusRequest.Status });
            }

            if (order != null
                && string.Equals(order.OrderType, "delivery", StringComparison.OrdinalIgnoreCase)
                && (nextStatus == "confirmed" || nextStatus == "ready"))
            {
                await _outbox.EnqueueAsync("DeliveryPartnerStatusAlert", "Order", order.Id!,
                    new { OrderId = order.Id!, OutletId = order.OutletId, Status = nextStatus, DeliveryPartnerId = order.DeliveryPartnerId });
            }

            if (nextStatus == "delivered" && order != null)
            {
                order.CompletedAt = MongoService.GetIstNow();
                order.CompletedAtIsUtc = false;
                order.UpdatedAt = MongoService.GetIstNow();
                await _orderRepo.UpdateOrderAsync(order);
                await TryAwardWorkflowLoyaltyPointsAsync(order);
            }

            _log.LogInformation("Order {OrderId} status updated to {Status}", id, statusRequest.Status);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { message = "Order status updated successfully", status = statusRequest.Status });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating order status {OrderId}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while updating the order status" });
            return res;
        }
    }

    /// <summary>
    /// Confirms payment for an order after manual verification by an admin or assigned-outlet manager.
    /// </summary>
    [Function("AdminConfirmOrderPayment")]
    public async Task<HttpResponseData> AdminConfirmOrderPayment(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "orders/{id}/payment/confirm")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, userId, role, errorResponse) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (confirmRequest, validationError) = await ValidationHelper.ValidateBody<AdminConfirmPaymentRequest>(req);
            if (validationError != null) return validationError;

            var order = await _orderRepo.GetOrderByIdAsync(id);
            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            if (string.Equals(role, RoleHelper.Manager, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(order.OutletId))
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Order is not assigned to an accessible outlet" });
                return forbidden;
            }

            var (hasOutletAccess, _, accessError) = await OutletHelper.ValidateOutletAccess(
                req, _auth, _userRepo, _staffRepo, _outletRepo, order.OutletId);
            if (!hasOutletAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Access denied" });
                return forbidden;
            }

            if (order.PaymentStatus == "paid")
            {
                var ok = req.CreateResponse(HttpStatusCode.OK);
                await ok.WriteAsJsonAsync(new { success = true, message = "Payment already confirmed", paymentStatus = order.PaymentStatus });
                return ok;
            }

            if (order.PaymentStatus == "refunded")
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Cannot confirm payment for a refunded order" });
                return badRequest;
            }

            if (PhoneDeliveryOrderRules.IsPhoneOrder(order))
            {
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new { error = "Phone COD payment must be recorded by the assigned delivery partner after pickup" });
                return conflict;
            }

            var actorRole = string.IsNullOrWhiteSpace(role) ? RoleHelper.Admin : role;
            var paymentAuditNote = $"{actorRole} payment confirmation by {userId ?? actorRole}";
            if (!string.IsNullOrWhiteSpace(confirmRequest.PaymentReference))
            {
                paymentAuditNote += $" | Ref: {confirmRequest.PaymentReference.Trim()}";
            }
            if (!string.IsNullOrWhiteSpace(confirmRequest.AdminNote))
            {
                paymentAuditNote += $" | Note: {confirmRequest.AdminNote.Trim()}";
            }

            var updated = await _orderRepo.UpdatePaymentStatusAsync(id, "paid");

            if (!updated)
            {
                var error = req.CreateResponse(HttpStatusCode.InternalServerError);
                await error.WriteAsJsonAsync(new { error = "Failed to confirm payment" });
                return error;
            }

            var isUpiPayment = string.Equals(order.PaymentMethod, "upi-qr", StringComparison.OrdinalIgnoreCase)
                || string.Equals(order.PaymentMethod, "upi", StringComparison.OrdinalIgnoreCase);

            if (isUpiPayment)
            {
                if (!string.IsNullOrWhiteSpace(confirmRequest.PaymentReference))
                {
                    order.UpiReference = confirmRequest.PaymentReference.Trim();
                }

                order.UpiConfirmedBy = userId ?? "admin";
                order.UpiConfirmedAt = MongoService.GetIstNow();
            }

            if (!string.IsNullOrWhiteSpace(paymentAuditNote))
            {
                order.Notes = string.IsNullOrWhiteSpace(order.Notes)
                    ? paymentAuditNote
                    : $"{order.Notes} | {paymentAuditNote}";
            }

            order.UpdatedAt = MongoService.GetIstNow();
            await _orderRepo.UpdateOrderAsync(order);

            _ = _eventLog.LogEventAsync("Order", id, "PaymentConfirmedByAdmin",
                actorId: userId,
                actorRole: actorRole,
                oldState: new { PaymentStatus = order.PaymentStatus },
                newState: new { PaymentStatus = "paid", PaymentReference = confirmRequest.PaymentReference },
                outletId: order.OutletId);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, message = "Payment confirmed. Order can now continue in workflow.", paymentStatus = "paid" });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error confirming payment for order {OrderId}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while confirming payment" });
            return res;
        }
    }

    // DELETE: Cancel order
    [Function("CancelOrder")]
    public async Task<HttpResponseData> CancelOrder(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "orders/{id}")] HttpRequestData req,
        string id)
    {
        try
        {
            // Validate user authorization
            var authHeader = req.Headers.GetValues("Authorization").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Authentication required" });
                return unauthorized;
            }

            var token = authHeader.Substring("Bearer ".Length).Trim();
            var principal = _auth.ValidateToken(token);

            if (principal == null)
            {
                var unauthorized = req.CreateResponse(HttpStatusCode.Unauthorized);
                await unauthorized.WriteAsJsonAsync(new { error = "Invalid or expired token" });
                return unauthorized;
            }

            var userId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var role = principal.FindFirst(ClaimTypes.Role)?.Value;

            var order = await _orderRepo.GetOrderByIdAsync(id);

            if (order == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Order not found" });
                return notFound;
            }

            // Users can only cancel their own orders, admins can cancel any
            if (PhoneDeliveryOrderRules.IsPhoneOrder(order))
            {
                var (allowed, _, _, roleError) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
                if (!allowed) return roleError!;
                var (access, _, _) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo, order.OutletId);
                var block = PhoneDeliveryOrderRules.WorkflowBlockReason(order, "cancelled");
                if (!access || block != null)
                {
                    var conflict = req.CreateResponse(!access ? HttpStatusCode.Forbidden : HttpStatusCode.Conflict);
                    await conflict.WriteAsJsonAsync(new { error = !access ? "Outlet access denied" : block });
                    return conflict;
                }
            }
            if (!PhoneDeliveryOrderRules.IsPhoneOrder(order) && role != "admin" && order.UserId != userId)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = "Access denied" });
                return forbidden;
            }

            // Can only cancel pending or confirmed orders
            if (order.Status != "pending" && order.Status != "confirmed" && order.Status != "scheduled")
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = $"Cannot cancel order with status '{order.Status}'" });
                return badRequest;
            }

            var success = await _orderRepo.TryUpdateOrderStatusAsync(
                id,
                new[] { "pending", "confirmed", "scheduled" },
                "cancelled");

            if (!success)
            {
                var error = req.CreateResponse(HttpStatusCode.Conflict);
                await error.WriteAsJsonAsync(new { error = "Order status changed before cancellation could complete. Refresh and try again." });
                return error;
            }

            await _mongo.ReleasePhonePartnerAsync(order);

            if (order.LoyaltyPointsUsed > 0)
            {
                await _loyaltyRepo.RestoreLoyaltyPointsAsync(
                    order.UserId, order.LoyaltyPointsUsed, $"Refund for cancelled order #{id[^6..]}", id);
            }

            if (!string.IsNullOrWhiteSpace(order.CouponCode)
                && !HappyHourCouponPolicy.IsHappyHourCoupon(order.CouponCode))
            {
                var appliedOffer = await _offerRepo.GetOfferByCodeAsync(order.CouponCode);
                if (appliedOffer?.Id != null)
                    await _offerRepo.DecrementOfferUsageAsync(appliedOffer.Id);
            }

            // Event sourcing: record cancellation (FLAW 15)
            _ = _eventLog.LogEventAsync("Order", id, "Cancelled",
                actorId: userId, actorRole: role,
                oldState: new { order.Status },
                newState: new { Status = "cancelled" },
                outletId: order.OutletId);

            _log.LogInformation("Order {OrderId} cancelled by user {UserId}", id, userId);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { message = "Order cancelled successfully" });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error cancelling order {OrderId}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An error occurred while cancelling the order" });
            return res;
        }
    }

    [Function("DeleteOrderHistoryByOutletCode")]
    public async Task<HttpResponseData> DeleteOrderHistoryByOutletCode(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "manage/orders/history/delete")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (body, validationError) = await ValidationHelper.ValidateBody<DeleteOrderHistoryRequest>(req);
            if (validationError != null) return validationError;

            var outletCode = body!.OutletCode.Trim().ToUpperInvariant();
            if (!TryParseHistoryCleanupKeepFromDate(body.KeepFromDate, out var keepFromDate))
            {
                var badDateResponse = req.CreateResponse(HttpStatusCode.BadRequest);
                await badDateResponse.WriteAsJsonAsync(new
                {
                    error = "Invalid keepFromDate. Use one of: dd.MM.yy, dd.MM.yyyy, dd-MM-yy, dd-MM-yyyy, yyyy-MM-dd"
                });
                return badDateResponse;
            }

            var outlet = await _mongo.GetOutletByCodeAsync(outletCode);
            if (outlet?.Id == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = $"Outlet with code '{outletCode}' not found" });
                return notFound;
            }

            var deletedOrdersCount = await _orderRepo.DeleteOrderHistoryBeforeDateAsync(outlet.Id, keepFromDate);
            var deletedDineInSessionsCount = await _mongo.DeleteDineInSessionHistoryBeforeDateAsync(outlet.Id, keepFromDate);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new
            {
                message = "Order history cleanup completed",
                outletCode,
                outletId = outlet.Id,
                keepFromDate = keepFromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                deletedTillDate = keepFromDate.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                deletedOrdersCount,
                deletedDineInSessionsCount,
                totalDeletedRecords = deletedOrdersCount + deletedDineInSessionsCount
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error deleting order history by outlet code");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "An error occurred while deleting order history" });
            return error;
        }
    }

    [Function("GetOrderPeriodCollection")]
    [OpenApiOperation(operationId: "GetOrderPeriodCollection", tags: new[] { "Orders" }, Summary = "Get recorded collection by order date")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "from", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "First order date in IST (yyyy-MM-dd).")]
    [OpenApiParameter(name: "to", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "Last order date in IST (yyyy-MM-dd).")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = false, Type = typeof(string), Description = "Outlet ID.")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(OrderPeriodCollectionResult), Description = "Recorded collection by payment method.")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Invalid date range.")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "Authentication required.")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Forbidden, Description = "Admin or assigned-outlet Manager access required.")]
    public async Task<HttpResponseData> GetOrderPeriodCollection(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/reports/order-period-collection")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
            if (!isAuthorized) return errorResponse!;
            if (!TryParseDateQuery(req, "from", out var from)
                || !TryParseDateQuery(req, "to", out var to)
                || !from.HasValue || !to.HasValue || from.Value > to.Value || to.Value.Date == DateTime.MaxValue.Date)
            {
                var invalidRange = req.CreateResponse(HttpStatusCode.BadRequest);
                await invalidRange.WriteAsJsonAsync(new { error = "Use a valid date range in yyyy-MM-dd format." });
                return invalidRange;
            }

            var (hasAccess, outletId, accessError) = await OutletHelper.ValidateOutletAccess(
                req, _auth, _userRepo, _staffRepo, _outletRepo);
            if (!hasAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError });
                return forbidden;
            }
            var orders = new Dictionary<string, Order>();
            for (var page = 1; ; page++)
            {
                var batch = await _orderRepo.GetAllOrdersAsync(outletId, page, PaginationHelper.MaxPageSize, from, to.Value.Date.AddDays(1));
                foreach (var order in batch)
                {
                    if (string.IsNullOrEmpty(order.Id))
                        throw new InvalidOperationException("Cannot calculate collection for an order without an ID.");
                    orders.TryAdd(order.Id, order);
                }
                if (batch.Count < PaginationHelper.MaxPageSize) break;
            }

            var sessions = new Dictionary<string, DineInSession>();
            var requested = new HashSet<string>();
            var pending = orders.Values.Select(order => order.DineInSessionId)
                .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).Distinct().ToList();
            while (pending.Count > 0)
            {
                var batchIds = pending.Where(requested.Add).ToArray();
                if (batchIds.Length == 0) break;
                pending.Clear();
                foreach (var chunk in batchIds.Chunk(PaginationHelper.MaxPageSize))
                {
                    var batch = await _orderRepo.GetDineInSessionsByIdsAsync(chunk);
                    foreach (var session in batch)
                    {
                        if (string.IsNullOrWhiteSpace(session.Id))
                            throw new InvalidOperationException("Cannot calculate collection for a session without an ID.");
                        sessions[session.Id] = session;
                        if (!string.IsNullOrWhiteSpace(session.MergedIntoSessionId))
                            pending.Add(session.MergedIntoSessionId);
                    }
                }
            }

            var result = OrderPeriodCollection.Calculate(orders.Values, sessions);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(result);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error calculating order-period collection");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to calculate order-period collection" });
            return error;
        }
    }

    [Function("GetUpiPaymentReconciliationReport")]
    public async Task<HttpResponseData> GetUpiPaymentReconciliationReport(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/reports/upi-reconciliation")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (hasOutletAccess, outletId, accessError) = await OutletHelper.ValidateOutletAccess(
                req, _auth, _userRepo, _staffRepo, _outletRepo);
            if (!hasOutletAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError ?? "Unable to validate outlet access" });
                return forbidden;
            }
            if (!TryParseDateQuery(req, "from", out var from)
                || !TryParseDateQuery(req, "to", out var to)
                || (from.HasValue && to.HasValue && from.Value > to.Value))
            {
                var invalidRange = req.CreateResponse(HttpStatusCode.BadRequest);
                await invalidRange.WriteAsJsonAsync(new { error = "Use a valid date range in yyyy-MM-dd format." });
                return invalidRange;
            }
            var toExclusive = to?.Date.AddDays(1);

            var orders = new Dictionary<string, Order>();
            for (var page = 1; ; page++)
            {
                var batch = await _orderRepo.GetAllOrdersAsync(outletId, page, PaginationHelper.MaxPageSize, from, toExclusive);
                foreach (var order in batch)
                {
                    if (string.IsNullOrEmpty(order.Id))
                        throw new InvalidOperationException("Cannot generate UPI report for an order without an ID.");
                    orders.TryAdd(order.Id, order);
                }
                if (batch.Count < PaginationHelper.MaxPageSize) break;
            }
            var upiOrders = orders.Values
                .Where(o => string.Equals(o.PaymentMethod, "upi-qr", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(o.PaymentMethod, "upi", StringComparison.OrdinalIgnoreCase))
                .Where(o => OrderDateHelper.IsCreatedInRange(o, from, toExclusive))
                .OrderByDescending(OrderDateHelper.ToIstCreatedAt)
                .ToList();

            var pending = upiOrders.Count(o => string.Equals(o.PaymentStatus, "pending", StringComparison.OrdinalIgnoreCase));
            var confirmed = upiOrders.Count(o => string.Equals(o.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase));
            var refunded = upiOrders.Count(o => string.Equals(o.PaymentStatus, "refunded", StringComparison.OrdinalIgnoreCase));
            var proofSubmitted = upiOrders.Count(o => !string.IsNullOrWhiteSpace(o.UpiReference) || !string.IsNullOrWhiteSpace(o.UpiProofUrl));

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new
            {
                generatedAt = MongoService.GetIstNow(),
                outletId,
                dateRange = new { from, to },
                summary = new
                {
                    totalUpiOrders = upiOrders.Count,
                    pending,
                    confirmed,
                    refunded,
                    proofSubmitted,
                    pendingWithoutProof = upiOrders.Count(o => string.Equals(o.PaymentStatus, "pending", StringComparison.OrdinalIgnoreCase)
                        && string.IsNullOrWhiteSpace(o.UpiReference)
                        && string.IsNullOrWhiteSpace(o.UpiProofUrl)),
                    confirmedWithoutProof = upiOrders.Count(o => string.Equals(o.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase)
                        && string.IsNullOrWhiteSpace(o.UpiReference)
                        && string.IsNullOrWhiteSpace(o.UpiProofUrl))
                },
                items = upiOrders.Select(o => new
                {
                    id = o.Id,
                    userId = o.UserId,
                    username = o.Username,
                    total = o.Total,
                    paymentStatus = o.PaymentStatus,
                    upiReference = o.UpiReference,
                    upiProofUrl = o.UpiProofUrl,
                    upiConfirmedBy = o.UpiConfirmedBy,
                    upiConfirmedAt = o.UpiConfirmedAt,
                    createdAt = o.CreatedAt,
                    createdAtIsUtc = OrderDateHelper.IsCreatedAtUtc(o),
                    updatedAt = o.UpdatedAt
                })
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error generating UPI reconciliation report");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "An error occurred while generating UPI reconciliation report" });
            return error;
        }
    }

    // Helper method to map Order to OrderResponse
    internal static OrderResponse MapToOrderResponse(Order order)
    {
        return new OrderResponse
        {
            OrderSource = order.OrderSource,
            DeliveryLocationUrl = order.DeliveryLocationUrl,
            RecordedByName = order.RecordedByName,
            KotNumber = order.KotNumber,
            Id = order.Id!,
            UserId = order.UserId,
            Username = order.Username,
            CustomerName = order.CustomerName,
            WaiterUserId = order.WaiterUserId,
            WaiterName = order.WaiterName,
            UserEmail = order.UserEmail,
            Items = order.Items,
            Subtotal = order.Subtotal,
            Tax = order.Tax,
            PlatformCharge = order.PlatformCharge,
            PackagingCharge = order.PackagingCharge,
            Total = order.Total,
            CouponCode = order.CouponCode,
            DiscountAmount = order.DiscountAmount,
            IsStaffOrder = order.IsStaffOrder,
            StaffDiscountAmount = order.StaffDiscountAmount,
            IsFamilyOrder = order.IsFamilyOrder,
            FamilyDiscountAmount = order.FamilyDiscountAmount,
            LoyaltyPointsUsed = order.LoyaltyPointsUsed,
            LoyaltyDiscountAmount = order.LoyaltyDiscountAmount,
            Status = order.Status,
            PaymentStatus = order.PaymentStatus,
            PaymentMethod = order.PaymentMethod,
            RazorpayOrderId = order.RazorpayOrderId,
            RazorpayPaymentId = order.RazorpayPaymentId,
            UpiReference = order.UpiReference,
            UpiConfirmedBy = order.UpiConfirmedBy,
            UpiConfirmedAt = order.UpiConfirmedAt,
            UpiProofUrl = order.UpiProofUrl,
            DeliveryAddress = order.DeliveryAddress,
            PhoneNumber = order.PhoneNumber,
            PreparationNotes = order.PreparationNotes,
            Notes = order.Notes,
            CreatedAt = order.CreatedAt,
            CreatedAtIsUtc = OrderDateHelper.IsCreatedAtUtc(order),
            UpdatedAt = order.UpdatedAt,
            LastReconciledAt = order.LastReconciledAt,
            LastReconciledByUserId = order.LastReconciledByUserId,
            LastReconciledByRole = order.LastReconciledByRole,
            LastReconciliationReason = order.LastReconciliationReason,
            CompletedAt = order.CompletedAt,
            ReceiptImageUrl = order.ReceiptImageUrl,
            DeliveryFee = order.DeliveryFee,
            OutletId = order.OutletId,
            OrderType = order.OrderType,
            Channel = string.IsNullOrWhiteSpace(order.Channel) ? "web" : order.Channel,
            RequestedDeliveryAtUtc = order.RequestedDeliveryAtUtc,
            ScheduledFor = order.ScheduledFor,
            IsScheduled = order.IsScheduled,
            DeliveryPartnerId = order.DeliveryPartnerId,
            DeliveryPartnerName = order.DeliveryPartnerName,
            DeliveryRouteUrl = order.DeliveryRouteUrl,
            DeliveryRouteShortCode = order.DeliveryRouteShortCode,
            DeliveryRouteShortUrl = order.DeliveryRouteShortUrl,
            DeliveryDistanceKm = order.DeliveryDistanceKm,
            DeliveryEtaMinutes = order.DeliveryEtaMinutes,
            ManualDeliveryFeeOverride = order.ManualDeliveryFeeOverride,
            ManualDeliveryDistanceKmOverride = order.ManualDeliveryDistanceKmOverride,
            DeliveryRouteUpdatedAt = order.DeliveryRouteUpdatedAt,
            TableNumber = order.TableNumber,
            DineInSessionId = order.DineInSessionId,
            RoundNumber = order.RoundNumber,
            LoyaltyPointsAwarded = order.LoyaltyPointsAwarded,
            LoyaltyPointsAwardedValue = order.LoyaltyPointsAwardedValue
        };
    }

    private async Task<(bool resolved, string? outletId, string? error, List<OutletSuggestionResponse>? suggestions)> ResolveOrderOutletAsync(
        HttpRequestData req,
        CreateOrderRequest orderRequest,
        string? role)
    {
        var requestedOutletId = orderRequest.OutletId?.Trim();
        if (string.IsNullOrWhiteSpace(requestedOutletId))
        {
            requestedOutletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
        }

        // Preserve strict behavior for admin/staff operational flows.
        if (string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase))
        {
            var (hasAccess, outletId, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo, requestedOutletId);
            if (!hasAccess)
            {
                return (false, null, accessError ?? "Unable to validate outlet access", null);
            }

            if (!string.IsNullOrWhiteSpace(outletId))
            {
                return (true, outletId, null, null);
            }

            var firstActiveOutlet = (await _mongo.GetActiveOutletsAsync()).FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.Id));
            if (firstActiveOutlet?.Id != null)
            {
                return (true, firstActiveOutlet.Id, null, null);
            }

            return (false, null, "No active outlets available to place this order", null);
        }

        if (!string.IsNullOrWhiteSpace(requestedOutletId))
        {
            var outlet = await _mongo.GetOutletByIdAsync(requestedOutletId);
            if (outlet != null && outlet.IsActive)
            {
                return (true, requestedOutletId, null, null);
            }

            var fallbackSuggestions = await BuildOutletSuggestionsAsync(orderRequest.OrderType, orderRequest.DeliveryAddress, 0);
            return (false, null, "Selected outlet is unavailable. Please choose a suggested outlet.", fallbackSuggestions);
        }

        var suggestions = await BuildOutletSuggestionsAsync(orderRequest.OrderType, orderRequest.DeliveryAddress, 0);
        return (false, null, "Please choose an outlet before placing the order.", suggestions);
    }

    private async Task<List<OutletSuggestionResponse>> BuildOutletSuggestionsAsync(string? orderType, string? deliveryAddress, decimal subtotal)
    {
        var normalizedOrderType = string.IsNullOrWhiteSpace(orderType) ? "delivery" : orderType.Trim().ToLowerInvariant();
        var addressText = deliveryAddress?.Trim().ToLowerInvariant() ?? string.Empty;

        var activeOutlets = await _mongo.GetActiveOutletsAsync();
        var suggestions = new List<OutletSuggestionResponse>();

        foreach (var outlet in activeOutlets)
        {
            if (string.IsNullOrWhiteSpace(outlet.Id)) continue;

            if (OutletHelper.GetOrderingUnavailableReason(outlet, normalizedOrderType) != null) continue;

            var zones = await _mongo.GetActiveDeliveryZonesAsync(outlet.Id);
            var closestZone = zones.OrderBy(z => z.MinDistance).FirstOrDefault();

            var estimatedEta = normalizedOrderType == "delivery"
                ? (closestZone?.EstimatedMinutes ?? 35)
                : 10;

            var estimatedDistance = normalizedOrderType == "delivery"
                ? (closestZone?.MinDistance ?? 0)
                : 0;

            var estimatedFee = normalizedOrderType == "delivery"
                ? await _mongo.CalculateDeliveryFeeAsync(outlet.Id, subtotal)
                : 0;

            var rating = await _mongo.GetAverageRatingAsync(outlet.Id);

            var locationMatch = 0d;
            if (!string.IsNullOrWhiteSpace(addressText))
            {
                if (!string.IsNullOrWhiteSpace(outlet.City) && addressText.Contains(outlet.City.ToLowerInvariant())) locationMatch += 20;
                if (!string.IsNullOrWhiteSpace(outlet.State) && addressText.Contains(outlet.State.ToLowerInvariant())) locationMatch += 10;
                if (!string.IsNullOrWhiteSpace(outlet.Address) && addressText.Contains(outlet.Address.ToLowerInvariant())) locationMatch += 5;
            }

            var ratingScore = Math.Min(5d, Math.Max(0, rating)) * 10;
            var etaScore = Math.Max(0, 30 - Math.Min(30, estimatedEta));
            var feeScore = Math.Max(0, 25 - Math.Min(25, (double)estimatedFee));
            var score = Math.Round(ratingScore + etaScore + feeScore + locationMatch, 2);

            var reasons = new List<string>
            {
                $"Rating {Math.Round(rating, 1):0.0}/5",
                normalizedOrderType == "delivery"
                    ? $"Estimated ETA {estimatedEta} min"
                    : "Best for quick pickup/dine-in",
                normalizedOrderType == "delivery"
                    ? $"Approx. delivery fee ₹{estimatedFee:0.##}"
                    : "No delivery fee"
            };

            if (locationMatch > 0)
            {
                reasons.Add("Address match confidence boosted");
            }

            suggestions.Add(new OutletSuggestionResponse
            {
                OutletId = outlet.Id,
                OutletName = outlet.OutletName,
                OutletCode = outlet.OutletCode,
                Address = outlet.Address,
                City = outlet.City,
                State = outlet.State,
                Rating = Math.Round(rating, 1),
                EstimatedEtaMinutes = estimatedEta,
                EstimatedDistanceKm = Math.Round(estimatedDistance, 1),
                EstimatedDeliveryFee = Math.Round(estimatedFee, 2),
                Score = score,
                Reasons = reasons
            });
        }

        return suggestions
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.EstimatedEtaMinutes)
            .Take(5)
            .ToList();
    }

    private static DateTime? EstimateDeliveryTime(Order order)
    {
        var now = MongoService.GetIstNow();

        if (order.Status == "delivered" || order.Status == "cancelled") return now;

        if (order.IsScheduled && order.ScheduledFor.HasValue && order.ScheduledFor.Value > now)
        {
            return order.ScheduledFor.Value.AddMinutes(35);
        }

        var baseMinutes = order.Status switch
        {
            "pending" => 35,
            "confirmed" => 28,
            "preparing" => 18,
            "ready" => order.OrderType == "delivery" ? 10 : 0,
            "out-for-delivery" => 8,
            _ => 25
        };

        return now.AddMinutes(baseMinutes);
    }

    private static string BuildEtaLabel(string status, int? etaMinutes, DateTime? estimatedAt)
    {
        if (status == "delivered") return "Delivered";
        if (status == "cancelled") return "Cancelled";
        if (!etaMinutes.HasValue || !estimatedAt.HasValue) return "ETA unavailable";
        if (etaMinutes.Value <= 1) return "Arriving now";
        return $"Arriving in {etaMinutes.Value} min";
    }

    private async Task TryAwardWorkflowLoyaltyPointsAsync(Order order)
    {
        if (LoyaltyHelper.IsWaiterOrGuestDineInOrder(order)) return;
        if (order.Status != "delivered") return;

        var issues = await _orderRepo.GetOrderIssuesAsync(order.Id!);
        var hasOpenIssue = issues.Any(i => i.Status == "open" || i.Status == "in-progress");
        if (hasOpenIssue) return;

        var paidBillValue = GetEligiblePaidBillValue(order);
        var basePoints = (int)Math.Floor(paidBillValue * BillToPointRate);
        if (basePoints <= 0) return;

        var alreadyAwarded = Math.Max(0, order.LoyaltyPointsAwardedValue);
        var pointsToAward = basePoints - alreadyAwarded;
        if (pointsToAward <= 0) return;

        await _outbox.EnqueueAsync("LoyaltyPointsAwardExact", "Order", order.Id!,
            new { UserId = order.UserId, Points = pointsToAward, Reason = $"Order #{order.Id} completion", OrderId = order.Id });

        if (!string.IsNullOrEmpty(order.PhoneNumber))
        {
            await _outbox.EnqueueAsync("LoyaltyWhatsApp", "Order", order.Id!,
                new { PhoneNumber = order.PhoneNumber, Username = order.CustomerName ?? order.Username ?? "Customer", PointsEarned = pointsToAward, TotalPoints = pointsToAward });
        }

        await _outbox.EnqueueAsync("LoyaltyNotification", "Order", order.Id!,
            new { UserId = order.UserId, PointsEarned = pointsToAward, TotalPoints = pointsToAward, Reason = $"Order #{order.Id?[^6..]}" });

        order.LoyaltyPointsAwarded = true;
        order.LoyaltyPointsAwardedValue = alreadyAwarded + pointsToAward;
        order.UpdatedAt = MongoService.GetIstNow();
        await _orderRepo.UpdateOrderAsync(order);

        _ = _eventLog.LogEventAsync("Loyalty", order.UserId, "PointsAwarded",
            actorId: null, actorRole: "system",
            newState: new { Points = pointsToAward, Reason = $"Order #{order.Id} completion" },
            outletId: order.OutletId);
    }

    private static decimal GetEligiblePaidBillValue(Order order)
    {
        // The payable amount is already net of loyalty/wallet/coupon redemption.
        // Award points only on this paid amount.
        return Math.Max(0m, order.Total);
    }

    private static bool HasOrderAndItemRatings(Order order, CustomerReview review)
    {
        if (review.Rating < 1) return false;

        var uniqueOrderItems = order.Items
            .Select(i => i.MenuItemId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (uniqueOrderItems.Count == 0) return false;

        var ratedItemIds = (review.ItemRatings ?? new List<ItemRating>())
            .Where(r => !string.IsNullOrWhiteSpace(r.MenuItemId) && r.Rating >= 1)
            .Select(r => r.MenuItemId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return uniqueOrderItems.All(id => ratedItemIds.Contains(id));
    }

    private static bool IsValidStatusTransition(string current, string next)
    {
        if (current == next) return true;

        if (next == "cancelled")
        {
            return current == "scheduled" || current == "pending" || current == "confirmed" || current == "preparing" || current == "ready" || current == "out-for-delivery";
        }

        var transitions = new Dictionary<string, string[]>
        {
            ["scheduled"] = new[] { "pending", "confirmed" },
            ["pending"] = new[] { "confirmed" },
            ["confirmed"] = new[] { "preparing" },
            ["preparing"] = new[] { "ready" },
            ["ready"] = new[] { "out-for-delivery", "delivered" },
            ["out-for-delivery"] = new[] { "delivered" },
            ["delivered"] = Array.Empty<string>(),
            ["cancelled"] = Array.Empty<string>()
        };

        return transitions.TryGetValue(current, out var allowed) && allowed.Contains(next);
    }

    private static string NormalizeOrderChannel(string? requestedChannel, string orderType)
    {
        if (!string.IsNullOrWhiteSpace(requestedChannel))
        {
            var value = requestedChannel.Trim().ToLowerInvariant();
            if (value == "web" || value == "shop" || value == "partner")
            {
                return value;
            }
        }

        return orderType == "dine-in" ? "shop" : "web";
    }

    private static string? ParseChannelQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var trimmed = query.TrimStart('?');
        if (string.IsNullOrWhiteSpace(trimmed)) return null;

        foreach (var segment in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = segment.Split('=', 2);
            if (parts.Length == 0) continue;

            var key = Uri.UnescapeDataString(parts[0]);
            if (!string.Equals(key, "channel", StringComparison.OrdinalIgnoreCase)) continue;

            var raw = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
            var value = raw.Trim().ToLowerInvariant();
            if (value == "web" || value == "shop" || value == "partner")
            {
                return value;
            }
        }

        return null;
    }

    private static bool IsChannelMatch(string? orderChannel, string targetChannel)
    {
        return string.Equals((orderChannel ?? "web").Trim(), targetChannel, StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetIdempotencyKey(HttpRequestData req)
    {
        if (!req.Headers.TryGetValues("X-Idempotency-Key", out var values)) return null;
        var key = values.FirstOrDefault()?.Trim();
        return string.IsNullOrWhiteSpace(key) || key.Length > 128 ? null : key;
    }

    private static async Task<HttpResponseData> BuildReplayResponseAsync(HttpRequestData req, int statusCode, string? body)
    {
        var response = req.CreateResponse((HttpStatusCode)statusCode);
        response.Headers.Add("Content-Type", "application/json; charset=utf-8");
        await response.WriteStringAsync(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return response;
    }

    private static bool RequiresPaymentConfirmationBeforeProgress(Order order, string nextStatus)
    {
        if (nextStatus == "pending" || nextStatus == "cancelled")
        {
            return false;
        }

        var paymentMethod = (order.PaymentMethod ?? "").Trim().ToLowerInvariant();
        var paymentPending = !string.Equals(order.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase);

        // Delivered state is only valid after successful payment for all payment methods.
        if (nextStatus == "delivered")
        {
            return paymentPending;
        }

        // UPI orders must be verified by admin while accepting (pending -> confirmed).
        if (nextStatus == "confirmed")
        {
            var isUpiPayment = paymentMethod == "upi" || paymentMethod == "upi-qr";
            return isUpiPayment && paymentPending;
        }

        return paymentMethod == "upi-qr" && paymentPending;
    }

    private static bool IsEligibleForAdminReconciliation(Order order)
    {
        if (string.Equals(order.OrderSource, "phone", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(order.OrderType, "dine-in", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(order.TakeawaySource, "waiter", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(order.Channel, "web", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var isCounterSale =
            string.Equals(order.Channel, "shop", StringComparison.OrdinalIgnoreCase)
            && string.Equals(order.OrderType, "pickup", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.TakeawaySource, "waiter", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(order.OrderSource, "phone", StringComparison.OrdinalIgnoreCase)
            && string.Equals(order.Status, "delivered", StringComparison.OrdinalIgnoreCase)
            && string.Equals(order.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(order.PaymentMethod, "cash_at_counter", StringComparison.OrdinalIgnoreCase)
                || string.Equals(order.PaymentMethod, "upi-qr", StringComparison.OrdinalIgnoreCase));

        return isCounterSale;
    }

    private static bool TryParseDateQuery(HttpRequestData req, string key, out DateTime? result)
    {
        var value = req.Query[key];
        result = null;
        if (value == null) return true;
        if (!IstDateHelper.TryParseIsoDate(value, out var parsed)) return false;
        result = parsed;
        return true;
    }

    private static bool TryParseHistoryCleanupKeepFromDate(string raw, out DateTime keepFromDate)
    {
        keepFromDate = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var dateToken = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        if (DateTime.TryParseExact(dateToken, HistoryCleanupDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            keepFromDate = exact.Date;
            return true;
        }

        if (IstDateHelper.TryParseIstDate(trimmed, out var parsed))
        {
            keepFromDate = IstDateHelper.ToIstDate(parsed);
            return true;
        }

        return false;
    }
}
