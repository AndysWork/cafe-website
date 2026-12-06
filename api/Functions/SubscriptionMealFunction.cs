using System.Net;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;

namespace Cafe.Api.Functions;

public sealed class SubscriptionMealFunction(IOperationsRepository subscriptions, ISubscriptionMealService meals,
    AuthService auth, ILogger<SubscriptionMealFunction> log, IUserRepository users,
    IStaffRepository staffRepository, IOutletRepository outlets)
{
    [Function("GetSubscriptionMeals")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "subscriptions/{id}/meals")] HttpRequestData req, string id) =>
        Handle(req, id, false, (sub, _) => Dashboard(req, sub));

    [Function("SwapSubscriptionMeal")]
    public Task<HttpResponseData> Swap(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "subscriptions/{id}/meals/swap")] HttpRequestData req, string id) =>
        Handle(req, id, false, async (sub, _) =>
        {
            var (request, error) = await ValidationHelper.ValidateBody<SwapSubscriptionMealRequest>(req);
            if (error != null) return error;
            await meals.Swap(sub, request);
            return await Dashboard(req, sub);
        });

    [Function("RescheduleSubscriptionDelivery")]
    [OpenApiOperation("RescheduleSubscriptionDelivery", tags: new[] { "Subscriptions" },
        Summary = "Change today's delivery to another future configured IST window before the current window's two-hour cutoff.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiRequestBody("application/json", typeof(RescheduleSubscriptionDeliveryRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(SubscriptionMealDashboard))]
    [OpenApiResponseWithBody(HttpStatusCode.BadRequest, "application/json", typeof(object), Description = "Ineligible day, cutoff or delivery window.")]
    [OpenApiResponseWithBody(HttpStatusCode.Conflict, "application/json", typeof(object), Description = "Subscription revision changed; refresh before retrying.")]
    public Task<HttpResponseData> RescheduleDelivery(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "subscriptions/{id}/meals/reschedule-delivery")]
        HttpRequestData req, string id, CancellationToken cancellationToken) =>
        Handle(req, id, false, async (sub, _) =>
        {
            var (request, error) = await ValidationHelper.ValidateBody<RescheduleSubscriptionDeliveryRequest>(req);
            if (error != null) return error;
            var dashboard = await meals.RescheduleDelivery(sub, request, cancellationToken);
            var response = req.CreateResponse(HttpStatusCode.OK);
            response.Headers.Add("Cache-Control", "private, no-store");
            await response.WriteAsJsonAsync(dashboard, cancellationToken);
            return response;
        });

    [Function("CustomizeSubscriptionWeek")]
    public Task<HttpResponseData> Customize(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "subscriptions/{id}/meals/next-week")] HttpRequestData req, string id) =>
        Handle(req, id, false, async (sub, _) =>
        {
            var (request, error) = await ValidationHelper.ValidateBody<CustomizeSubscriptionWeekRequest>(req);
            if (error != null) return error;
            await meals.Customize(sub, request);
            return await Dashboard(req, sub);
        });

    [Function("SubscriptionMealFeedback")]
    public Task<HttpResponseData> Feedback(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "subscriptions/{id}/meals/feedback")] HttpRequestData req, string id) =>
        Handle(req, id, false, async (sub, _) =>
        {
            var (request, error) = await ValidationHelper.ValidateBody<SubscriptionMealFeedbackRequest>(req);
            if (error != null) return error;
            await meals.Feedback(sub, request);
            return await Dashboard(req, sub);
        });

    [Function("RateSubscriptionWeek")]
    public Task<HttpResponseData> RateWeek(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "subscriptions/{id}/meals/weekly-rating")] HttpRequestData req, string id) =>
        Handle(req, id, false, async (sub, _) =>
        {
            var (request, error) = await ValidationHelper.ValidateBody<RateSubscriptionWeekRequest>(req);
            if (error != null) return error;
            await meals.RateWeek(sub, request);
            return await Dashboard(req, sub);
        });

    [Function("ConfirmSubscriptionMealDelivery")]
    public Task<HttpResponseData> Confirm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "manage/subscriptions/{id}/meals/delivered")] HttpRequestData req, string id) =>
        Handle(req, id, true, async (sub, staffId) =>
        {
            var (request, error) = await ValidationHelper.ValidateBody<ConfirmSubscriptionMealRequest>(req);
            if (error != null) return error;
            await meals.Confirm(sub, request, staffId);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { message = "Meal delivery confirmed." });
            return response;
        });

    [Function("GetSubscriptionMealDeliveries")]
    public Task<HttpResponseData> Deliveries(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/subscriptions/meals/today")] HttpRequestData req) =>
        Respond(req, async () =>
        {
            var (allowed, _, _, error) = await AuthorizationHelper.ValidateAdminOrManagerRole(req, auth);
            if (!allowed) return error!;
            var outlet = await Outlet(req);
            var today = MongoService.GetIstNow().Date;
            var candidates = await subscriptions.GetSubscriptionDeliveryCandidatesAsync(outlet, today);
            var result = new List<SubscriptionMealDelivery>();
            foreach (var sub in candidates)
            {
                var day = SubscriptionMealPolicy.Schedule(sub).FirstOrDefault(day => day.Date == SubscriptionMealPolicy.DateKey(today));
                if (day != null) result.Add(new(sub.Id!, sub.PlanName, sub.CustomerName, sub.CustomerPhone,
                    sub.DeliveryAddress, SubscriptionDeliveryPolicy.EffectiveTimeSlot(sub, day), sub.Status, sub.Revision, day));
            }
            var response = req.CreateResponse(HttpStatusCode.OK);
            response.Headers.Add("Cache-Control", "private, no-store");
            await response.WriteAsJsonAsync(result);
            return response;
        });

    [Function("GetSubscriptionJourneys")]
    [OpenApiOperation("GetSubscriptionJourneys", tags: new[] { "Subscriptions" }, Summary = "Page through active and paused paid subscriber journeys in the selected outlet.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("page", In = ParameterLocation.Query, Required = false, Type = typeof(int))]
    [OpenApiParameter("pageSize", In = ParameterLocation.Query, Required = false, Type = typeof(int))]
    [OpenApiParameter("search", In = ParameterLocation.Query, Required = false, Type = typeof(string))]
    [OpenApiParameter("status", In = ParameterLocation.Query, Required = false, Type = typeof(string))]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(SubscriptionJourneyPage))]
    public Task<HttpResponseData> Journeys(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/subscriptions/journeys")] HttpRequestData req,
        CancellationToken cancellationToken) => Respond(req, async () =>
    {
        var (allowed, _, _, error) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!allowed) return error!;
        var outlet = await Outlet(req);
        int Number(string key, int fallback, int maximum)
        {
            var value = req.Query[key];
            return value == null ? fallback : int.TryParse(value, out var number) && number >= 1 && number <= maximum
                ? number : throw SubscriptionMealPolicy.Invalid($"Choose a valid {key} between 1 and {maximum}.");
        }
        var page = Number("page", 1, 1_000_000);
        var pageSize = Number("pageSize", 20, 100);
        var search = req.Query["search"]?.Trim() ?? string.Empty;
        var status = req.Query["status"] ?? string.Empty;
        if (search.Length > 100 || status is not ("" or "active" or "paused"))
            throw SubscriptionMealPolicy.Invalid("Search up to 100 characters and choose active, paused or all current subscribers.");
        var result = await subscriptions.GetSubscriptionJourneyPageAsync(outlet, page, pageSize, search, status,
            MongoService.GetIstNow(), cancellationToken);
        var response = req.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Cache-Control", "private, no-store");
        await response.WriteAsJsonAsync(result, cancellationToken);
        return response;
    });

    [Function("GetSubscriptionJourney")]
    [OpenApiOperation("GetSubscriptionJourney", tags: new[] { "Subscriptions" }, Summary = "Read confirmed deliveries, feedback, pauses and recorded meal changes for a paid subscriber.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(SubscriptionJourney))]
    public Task<HttpResponseData> Journey(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/subscriptions/{id}/journey")] HttpRequestData req,
        string id, CancellationToken cancellationToken) => Respond(req, async () =>
    {
        var (allowed, _, _, error) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!allowed) return error!;
        var outlet = await Outlet(req);
        var journey = await subscriptions.GetSubscriptionJourneyAsync(outlet, id, MongoService.GetIstNow(), cancellationToken)
            ?? throw new SubscriptionMealException(HttpStatusCode.NotFound, "Subscriber journey not found in this outlet.");
        var response = req.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Cache-Control", "private, no-store");
        await response.WriteAsJsonAsync(journey, cancellationToken);
        return response;
    });

    private Task<HttpResponseData> Handle(HttpRequestData req, string id, bool staff,
        Func<CustomerSubscription, string, Task<HttpResponseData>> action) => Respond(req, async () =>
    {
        var (allowed, userId, _, error) = staff
            ? await AuthorizationHelper.ValidateAdminOrManagerRole(req, auth)
            : await AuthorizationHelper.ValidateAuthenticatedUser(req, auth);
        if (!allowed) return error!;
        var sub = await subscriptions.GetCustomerSubscriptionByIdAsync(id);
        if (sub == null || (!staff && sub.UserId != userId)
            || (staff && sub.OutletId != await Outlet(req)))
            throw new SubscriptionMealException(HttpStatusCode.NotFound, "Subscription not found.");
        return await action(sub, userId!);
    });

    private async Task<string> Outlet(HttpRequestData req)
    {
        var (allowed, outletId, error) = await OutletHelper.ValidateOutletAccess(req, auth, users, staffRepository, outlets);
        if (!allowed) throw new SubscriptionMealException(HttpStatusCode.Forbidden, error ?? "Outlet access required.");
        if (string.IsNullOrWhiteSpace(outletId)) throw SubscriptionMealPolicy.Invalid("Select an outlet to manage meal deliveries.");
        return outletId;
    }

    private async Task<HttpResponseData> Dashboard(HttpRequestData req, CustomerSubscription sub)
    {
        var dashboard = await meals.Dashboard(sub);
        var response = req.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Cache-Control", "private, no-store");
        await response.WriteAsJsonAsync(dashboard);
        return response;
    }

    private async Task<HttpResponseData> Respond(HttpRequestData req, Func<Task<HttpResponseData>> action)
    {
        try { return await action(); }
        catch (SubscriptionMealException ex)
        {
            log.LogWarning("Subscription meal request rejected: {Message}", ex.Message);
            var response = req.CreateResponse(ex.Status);
            await response.WriteAsJsonAsync(new { error = ex.Message });
            return response;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Subscription meal request failed");
            var response = req.CreateResponse(HttpStatusCode.InternalServerError);
            await response.WriteAsJsonAsync(new { error = "Unable to complete the meal request. Refresh to check the latest state before retrying." });
            return response;
        }
    }
}
