using System.Net;
using System.Text.Json;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;

namespace Cafe.Api.Functions;

public class MenuPricingFunction
{
    private readonly MongoService _mongo;
    private readonly AuthService _auth;
    private readonly ILogger<MenuPricingFunction> _logger;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public MenuPricingFunction(MongoService mongo, AuthService auth, ILogger<MenuPricingFunction> logger)
    {
        _mongo = mongo;
        _auth = auth;
        _logger = logger;
    }

    [Function("GetAggregatorPriceReferences")]
    public async Task<HttpResponseData> GetReferences(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "menu/pricing/aggregator-references")] HttpRequestData req)
    {
        var (authorized, _, _, authError) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
        if (!authorized) return authError!;
        var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
        if (!ObjectId.TryParse(outletId, out _))
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid outlet.");
        try
        {
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(await _mongo.GetAggregatorPriceReferencesAsync(outletId!));
            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get aggregator price references for outlet {OutletId}", outletId);
            return await Error(req, HttpStatusCode.InternalServerError, "Could not load aggregator price references.");
        }
    }

    [Function("GetMenuPricing")]
    public async Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "menu/{id}/pricing")] HttpRequestData req,
        string id)
    {
        var (authorized, _, _, authError) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
        if (!authorized) return authError!;
        var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
        if (!ObjectId.TryParse(id, out _) || !ObjectId.TryParse(outletId, out _))
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid outlet and menu item.");
        try
        {
            var state = await _mongo.GetMenuPricingStateAsync(id, outletId!);
            if (state == null) return await Error(req, HttpStatusCode.NotFound, "Menu item not found in this outlet.");
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(state);
            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get pricing for menu item {MenuItemId}", id);
            return await Error(req, HttpStatusCode.InternalServerError, "Could not load pricing.");
        }
    }

    [Function("SaveMenuPricingDraft")]
    public async Task<HttpResponseData> SaveDraft(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "menu/{id}/pricing/draft")] HttpRequestData req,
        string id)
    {
        var (authorized, _, _, authError) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
        if (!authorized) return authError!;
        var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
        if (!ObjectId.TryParse(id, out _) || !ObjectId.TryParse(outletId, out _))
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid outlet and menu item.");
        try
        {
            var request = JsonSerializer.Deserialize<SaveMenuPricingDraftRequest>(await new StreamReader(req.Body).ReadToEndAsync(), JsonOptions);
            if (request?.ExpectedCurrent == null || request.CafePrice is null or <= 0 or > 100000 ||
                request.AggregatorPrice is null or <= 0 or > 100000)
                return await Error(req, HttpStatusCode.BadRequest, "Enter both prices greater than zero and at most 100000, and review the current prices.");

            var state = await _mongo.SaveMenuPricingDraftAsync(id, outletId!, request);
            if (state == null)
                return await Error(req, HttpStatusCode.Conflict, "Prices or the draft changed. Reload and review them before saving.");
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(state);
            return response;
        }
        catch (JsonException)
        {
            return await Error(req, HttpStatusCode.BadRequest, "Invalid pricing draft.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save pricing draft for menu item {MenuItemId}", id);
            return await Error(req, HttpStatusCode.InternalServerError, "Could not save pricing draft.");
        }
    }

    [Function("PublishMenuPricing")]
    public async Task<HttpResponseData> Publish(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "menu/{id}/pricing/publish")] HttpRequestData req,
        string id)
    {
        var (authorized, _, _, authError) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
        if (!authorized) return authError!;
        var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
        if (!ObjectId.TryParse(id, out _) || !ObjectId.TryParse(outletId, out _))
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid outlet and menu item.");
        try
        {
            var request = JsonSerializer.Deserialize<PublishMenuPricingRequest>(await new StreamReader(req.Body).ReadToEndAsync(), JsonOptions);
            if (string.IsNullOrWhiteSpace(request?.DraftVersion))
                return await Error(req, HttpStatusCode.BadRequest, "A saved draft is required.");
            var state = await _mongo.PublishMenuPricingAsync(id, outletId!, request.DraftVersion);
            if (state == null)
                return await Error(req, HttpStatusCode.Conflict, "Prices or the draft changed. Reload and review them before publishing.");
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(state);
            return response;
        }
        catch (JsonException)
        {
            return await Error(req, HttpStatusCode.BadRequest, "Invalid publish request.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish pricing for menu item {MenuItemId}", id);
            return await Error(req, HttpStatusCode.InternalServerError, "Could not publish pricing.");
        }
    }

    private static async Task<HttpResponseData> Error(HttpRequestData req, HttpStatusCode status, string message)
    {
        var response = req.CreateResponse(status);
        await response.WriteAsJsonAsync(new { error = message });
        return response;
    }
}
