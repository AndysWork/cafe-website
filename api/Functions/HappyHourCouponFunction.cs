using System.ComponentModel.DataAnnotations;
using System.Net;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Cafe.Api.Functions;

public sealed class HappyHourCouponFunction
{
    private readonly IMenuRepository _menu;
    private readonly IOperationsRepository _operations;
    private readonly AuthService _auth;
    private readonly ILogger _log;
    private readonly TimeProvider _timeProvider;

    public HappyHourCouponFunction(IMenuRepository menu, IOperationsRepository operations, AuthService auth, ILoggerFactory loggerFactory,
        TimeProvider? timeProvider = null)
    {
        _menu = menu;
        _operations = operations;
        _auth = auth;
        _log = loggerFactory.CreateLogger<HappyHourCouponFunction>();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    [Function("GetHappyHourCouponAvailability")]
    public async Task<HttpResponseData> Availability(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "happy-hour-coupon")] HttpRequestData req)
    {
        var response = req.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Cache-Control", "no-store");
        await response.WriteAsJsonAsync(new { available = HappyHourCouponPolicy.IsAvailable(_timeProvider.GetUtcNow().UtcDateTime) });
        return response;
    }

    [Function("QuoteHappyHourCoupon")]
    public async Task<HttpResponseData> Quote(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "happy-hour-coupon/quote")] HttpRequestData req)
    {
        var (authorized, _, _, error) = await AuthorizationHelper.ValidateAuthenticatedUser(req, _auth);
        if (!authorized) return error!;
        try
        {
            var (request, validationError) = await ValidationHelper.ValidateBody<HappyHourCouponQuoteRequest>(req);
            if (validationError != null) return validationError;
            if (!HappyHourCouponPolicy.IsAvailable(_timeProvider.GetUtcNow().UtcDateTime))
                return await Error(req, HttpStatusCode.Conflict, "HAPPY10 is available from 12:00 PM until 4:30 PM IST");
            if (request.Pricing is not ("web" or "shop" or "dine-in"))
                return await Error(req, HttpStatusCode.BadRequest, "Choose web, shop or dine-in pricing");
            if (request.Pricing == "web" && request.OrderType is not ("delivery" or "pickup" or "dine-in"))
                return await Error(req, HttpStatusCode.BadRequest, "Choose a valid order type");
            var (items, subtotal, itemError) = await ShopOrderItemBuilder.BuildAsync(
                _menu, request.Items, request.OutletId, request.Pricing == "web", request.Pricing == "dine-in");
            if (itemError != null) return await Error(req, HttpStatusCode.BadRequest, itemError);
            await HappyHourCouponPolicy.PopulateEligibilityAsync(_menu, request.OutletId, items);
            var discount = HappyHourCouponPolicy.CalculateDiscount(items);
            if (discount <= 0)
                return await Error(req, HttpStatusCode.BadRequest, "HAPPY10 requires eligible non-combo items");
            decimal? total = null;
            if (request.Pricing == "dine-in") total = subtotal - discount;
            if (request.Pricing == "web")
            {
                var menuItems = await _menu.GetMenuItemsByIdsAsync(items.Select(item => item.MenuItemId).Distinct().ToList(), request.OutletId);
                var packagingById = menuItems.ToDictionary(item => item.Id, item => item.PackagingCharge);
                var packaging = items.Sum(item => packagingById[item.MenuItemId] * item.Quantity);
                var deliveryFee = request.OrderType == "delivery"
                    ? await _operations.CalculateDeliveryFeeAsync(request.OutletId, subtotal) : 0;
                var platformCharge = request.OrderType == "dine-in" ? 0 : 2;
                total = Math.Max(0, subtotal + packaging + deliveryFee + platformCharge - discount);
            }
            var response = req.CreateResponse(HttpStatusCode.OK);
            response.Headers.Add("Cache-Control", "no-store");
            await response.WriteAsJsonAsync(new { subtotal, discountAmount = discount, total });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Unable to calculate HAPPY10 quote");
            return await Error(req, HttpStatusCode.InternalServerError, "Unable to calculate HAPPY10; try again");
        }
    }

    private static async Task<HttpResponseData> Error(HttpRequestData req, HttpStatusCode status, string message)
    {
        var response = req.CreateResponse(status);
        await response.WriteAsJsonAsync(new { error = message });
        return response;
    }
}

public sealed class HappyHourCouponQuoteRequest
{
    [Required]
    public string OutletId { get; set; } = string.Empty;

    [Required, MinLength(1), MaxLength(100)]
    public List<OrderItemRequest> Items { get; set; } = new();

    [Required]
    public string Pricing { get; set; } = string.Empty;

    public string? OrderType { get; set; }
}
