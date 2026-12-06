using System.Net;
using System.Text;
using System.Text.Json;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;

namespace Cafe.Api.Functions;

public sealed class HyperpurePurchaseFunction(
    IHyperpurePurchaseService purchases, AuthService auth, MongoService mongo,
    ILogger<HyperpurePurchaseFunction> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Function("PreviewHyperpurePurchase")]
    [OpenApiOperation("PreviewHyperpurePurchase", tags: new[] { "Inventory" }, Summary = "Locally extract and validate a Hyperpure PDF without changing stock.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(CreateHyperpurePreviewRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.Created, "application/json", typeof(HyperpurePreviewResponse))]
    public Task<HttpResponseData> Preview(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "inventory/hyperpure/preview")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, user) =>
        {
            var input = await ReadJson<CreateHyperpurePreviewRequest>(req, 7_100_000, ct);
            var result = await purchases.PreviewAsync(input, outlet, user, ct);
            return await Json(req, HttpStatusCode.Created, result, ct,
                $"/api/inventory/hyperpure/imports/{result.Id}");
        }, ct);

    [Function("GetHyperpurePurchase")]
    [OpenApiOperation("GetHyperpurePurchase", tags: new[] { "Inventory" }, Summary = "Retrieve an outlet-bound Hyperpure preview or committed purchase.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpurePreviewResponse))]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/imports/{id}")] HttpRequestData req,
        string id, CancellationToken ct) =>
        Execute(req, async (outlet, _) =>
        {
            var result = await purchases.GetAsync(id, outlet, ct);
            return result == null
                ? await Json(req, HttpStatusCode.NotFound, new { error = "Import not found for this outlet." }, ct)
                : await Json(req, HttpStatusCode.OK, result, ct);
        }, ct);

    [Function("GetHyperpurePurchaseHistory")]
    [OpenApiOperation("GetHyperpurePurchaseHistory", tags: new[] { "Inventory" }, Summary = "List confirmed Hyperpure purchases with received quantities and tax-inclusive costs.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpurePurchaseHistoryResponse))]
    public Task<HttpResponseData> History(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/imports")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, _) =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            if (!int.TryParse(query["page"] ?? "1", out var page) ||
                !int.TryParse(query["pageSize"] ?? "20", out var pageSize))
                throw new ArgumentException("Page and pageSize must be integers.");
            return await Json(req, HttpStatusCode.OK, await purchases.HistoryAsync(outlet, page, pageSize, ct), ct);
        }, ct);

    [Function("DeleteHyperpurePurchase")]
    [OpenApiOperation("DeleteHyperpurePurchase", tags: new[] { "Inventory" }, Summary = "Reverse and delete a confirmed purchase whose stock is untouched.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiParameter("confirmedAt", In = ParameterLocation.Query, Required = true, Type = typeof(string))]
    [OpenApiResponseWithoutBody(HttpStatusCode.NoContent)]
    public Task<HttpResponseData> Delete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "inventory/hyperpure/imports/{id}")] HttpRequestData req,
        string id, CancellationToken ct) =>
        Execute(req, async (outlet, user) =>
        {
            var value = System.Web.HttpUtility.ParseQueryString(req.Url.Query)["confirmedAt"];
            if (!DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var confirmedAt))
                throw new ArgumentException("The confirmed purchase timestamp is required.");
            await purchases.DeleteAsync(id, outlet, user, confirmedAt, ct);
            return req.CreateResponse(HttpStatusCode.NoContent);
        }, ct);

    [Function("ConfirmHyperpurePurchase")]
    [OpenApiOperation("ConfirmHyperpurePurchase", tags: new[] { "Inventory" }, Summary = "Atomically receive a reviewed Hyperpure purchase once.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("id", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiRequestBody("application/json", typeof(ConfirmHyperpurePurchaseRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpurePreviewResponse))]
    public Task<HttpResponseData> Confirm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "inventory/hyperpure/imports/{id}/confirm")] HttpRequestData req,
        string id, CancellationToken ct) =>
        Execute(req, async (outlet, user) =>
        {
            var input = await ReadJson<ConfirmHyperpurePurchaseRequest>(req, 200_000, ct);
            return await Json(req, HttpStatusCode.OK, await purchases.ConfirmAsync(id, outlet, user, input, ct), ct);
        }, ct);

    [Function("GetHyperpureStock")]
    [OpenApiOperation("GetHyperpureStock", tags: new[] { "Inventory" }, Summary = "Separate supplier inventory and main stock transfer targets.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureStockResponse))]
    public Task<HttpResponseData> Stock(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/stock")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, _) => await Json(req, HttpStatusCode.OK,
            await purchases.StockAsync(outlet, ct), ct), ct);

    [Function("PreviewHyperpureMainItems")]
    [OpenApiOperation("PreviewHyperpureMainItems", tags: new[] { "Inventory" }, Summary = "Use configured OpenAI to propose simplified names and categories. No inventory changes.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(HyperpureItemPreviewRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureItemPreviewResponse))]
    public Task<HttpResponseData> PreviewMainItems(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "inventory/hyperpure/item-proposals")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, _) => await Json(req, HttpStatusCode.OK,
            await purchases.PreviewItemsAsync(await ReadJson<HyperpureItemPreviewRequest>(req, 20000, ct), outlet, ct), ct), ct);

    [Function("CreateHyperpureMainItems")]
    [OpenApiOperation("CreateHyperpureMainItems", tags: new[] { "Inventory" }, Summary = "Approve zero-stock main items, categories and source matches atomically. Never transfers stock.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(HyperpureItemCreationRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureItemCreationResponse))]
    public Task<HttpResponseData> CreateMainItems(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "inventory/hyperpure/item-creations")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, user) => await Json(req, HttpStatusCode.OK,
            await purchases.CreateItemsAsync(await ReadJson<HyperpureItemCreationRequest>(req, 500000, ct), outlet, user, ct), ct), ct);

    [Function("GetHyperpureMainItemCreation")]
    [OpenApiOperation("GetHyperpureMainItemCreation", tags: new[] { "Inventory" }, Summary = "Recover an approved item creation using its saved key.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("key", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureItemCreationResponse))]
    public Task<HttpResponseData> GetMainItemCreation(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/item-creations/{key}")] HttpRequestData req,
        string key, CancellationToken ct) =>
        Execute(req, async (outlet, _) =>
        {
            var result = await purchases.GetItemCreationAsync(key, outlet, ct);
            return result == null ? await Json(req, HttpStatusCode.NotFound, new { error = "Item creation not recorded." }, ct)
                : await Json(req, HttpStatusCode.OK, result, ct);
        }, ct);

    [Function("GetHyperpureMainMatches")]
    [OpenApiOperation("GetHyperpureMainMatches", tags: new[] { "Inventory" }, Summary = "Local main inventory suggestions and valid approved matches; no stock changes.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureMainMatchResponse))]
    public Task<HttpResponseData> MainMatches(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/main-matches")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, _) => await Json(req, HttpStatusCode.OK,
            await purchases.MainMatchesAsync(outlet, ct), ct), ct);

    [Function("SaveHyperpureMainMatch")]
    [OpenApiOperation("SaveHyperpureMainMatch", tags: new[] { "Inventory" }, Summary = "Remember one explicitly approved main inventory match without transferring stock.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("sourceId", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiRequestBody("application/json", typeof(UpdateHyperpureMainMatchRequest), Required = true)]
    [OpenApiResponseWithoutBody(HttpStatusCode.NoContent)]
    public Task<HttpResponseData> SaveMainMatch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "inventory/hyperpure/main-matches/{sourceId}")] HttpRequestData req,
        string sourceId, CancellationToken ct) =>
        Execute(req, async (outlet, user) =>
        {
            var input = await ReadJson<UpdateHyperpureMainMatchRequest>(req, 1000, ct);
            await purchases.SaveMainMatchAsync(sourceId, input.TargetId, outlet, user, ct);
            return req.CreateResponse(HttpStatusCode.NoContent);
        }, ct);

    [Function("ClearHyperpureMainMatch")]
    [OpenApiOperation("ClearHyperpureMainMatch", tags: new[] { "Inventory" }, Summary = "Forget an approved main inventory match without changing stock.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("sourceId", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiResponseWithoutBody(HttpStatusCode.NoContent)]
    public Task<HttpResponseData> ClearMainMatch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "inventory/hyperpure/main-matches/{sourceId}")] HttpRequestData req,
        string sourceId, CancellationToken ct) =>
        Execute(req, async (outlet, _) =>
        {
            await purchases.ClearMainMatchAsync(sourceId, outlet, ct);
            return req.CreateResponse(HttpStatusCode.NoContent);
        }, ct);

    [Function("AnalyzeHyperpureMerges")]
    [OpenApiOperation("AnalyzeHyperpureMerges", tags: new[] { "Inventory" }, Summary = "Locally suggest similar inventory names without changing stock.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureMergeAnalysis))]
    public Task<HttpResponseData> AnalyzeMerges(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/merge-suggestions")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, _) => await Json(req, HttpStatusCode.OK,
            await purchases.AnalyzeMergesAsync(outlet, ct), ct), ct);

    [Function("MergeHyperpureInventory")]
    [OpenApiOperation("MergeHyperpureInventory", tags: new[] { "Inventory" }, Summary = "Approve an idempotent atomic same-unit inventory merge.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(HyperpureMergeRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureMergeResponse))]
    public Task<HttpResponseData> Merge(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "inventory/hyperpure/merges")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, user) => await Json(req, HttpStatusCode.OK,
            HyperpureMergeResponse.From(await purchases.MergeAsync(await ReadJson<HyperpureMergeRequest>(req, 20000, ct), outlet, user, ct)), ct), ct);

    [Function("GetHyperpureMerge")]
    [OpenApiOperation("GetHyperpureMerge", tags: new[] { "Inventory" }, Summary = "Recover a merge by its idempotency key.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureMergeResponse))]
    [OpenApiParameter("key", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    public Task<HttpResponseData> GetMerge(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/merges/{key}")] HttpRequestData req,
        string key, CancellationToken ct) =>
        Execute(req, async (outlet, _) =>
        {
            var result = await purchases.GetMergeAsync(key, outlet, ct);
            return result == null ? await Json(req, HttpStatusCode.NotFound, new { error = "Merge not found." }, ct)
                : await Json(req, HttpStatusCode.OK, HyperpureMergeResponse.From(result), ct);
        }, ct);

    [Function("TransferHyperpureStock")]
    [OpenApiOperation("TransferHyperpureStock", tags: new[] { "Inventory" }, Summary = "Idempotent atomic same-unit transfer from one selected supplier lot, or FIFO when sourceBatchId is omitted.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(CreateHyperpureTransferRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureTransferResponse))]
    public Task<HttpResponseData> Transfer(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "inventory/hyperpure/transfers")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, user) =>
        {
            var input = await ReadJson<CreateHyperpureTransferRequest>(req, 10000, ct);
            return await Json(req, HttpStatusCode.OK, await purchases.TransferAsync(input, outlet, user, ct), ct);
        }, ct);

    [Function("GetHyperpureTransfer")]
    [OpenApiOperation("GetHyperpureTransfer", tags: new[] { "Inventory" }, Summary = "Recover the durable outcome of a transfer using its persisted idempotency key.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter("key", In = ParameterLocation.Path, Required = true, Type = typeof(string))]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureTransferResponse))]
    public Task<HttpResponseData> GetTransfer(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/transfers/{key}")] HttpRequestData req,
        string key, CancellationToken ct) =>
        Execute(req, async (outlet, _) =>
        {
            var result = await purchases.GetTransferAsync(key, outlet, ct);
            return result == null
                ? await Json(req, HttpStatusCode.NotFound, new { error = "Transfer not found for this outlet." }, ct)
                : await Json(req, HttpStatusCode.OK, result, ct);
        }, ct);

    [Function("GetHyperpureTransferHistory")]
    [OpenApiOperation("GetHyperpureTransferHistory", tags: new[] { "Inventory" }, Summary = "List completed outlet transfers.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpureTransferHistoryResponse))]
    public Task<HttpResponseData> TransferHistory(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/transfers")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, _) =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            if (!int.TryParse(query["page"] ?? "1", out var page) || !int.TryParse(query["pageSize"] ?? "20", out var pageSize))
                throw new ArgumentException("Page and pageSize must be integers.");
            return await Json(req, HttpStatusCode.OK, await purchases.TransferHistoryAsync(outlet, page, pageSize, ct), ct);
        }, ct);

    [Function("GetHyperpurePriceInsights")]
    [OpenApiOperation("GetHyperpurePriceInsights", tags: new[] { "Inventory" }, Summary = "Compare actual latest and previous purchase unit costs.")]
    [OpenApiSecurity("bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(HyperpurePriceInsightsResponse))]
    public Task<HttpResponseData> PriceInsights(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "inventory/hyperpure/price-insights")] HttpRequestData req,
        CancellationToken ct) =>
        Execute(req, async (outlet, _) => await Json(req, HttpStatusCode.OK,
            await purchases.PriceInsightsAsync(outlet, ct), ct), ct);

    private async Task<HttpResponseData> Execute(HttpRequestData req,
        Func<string, string, Task<HttpResponseData>> action, CancellationToken ct)
    {
        try
        {
            var (allowed, userId, _, error) = await AuthorizationHelper.ValidateAdminRole(req, auth);
            if (!allowed) return error!;
            if (string.IsNullOrWhiteSpace(userId))
                return await Json(req, HttpStatusCode.Unauthorized, new { error = "User identity required." }, ct);
            var requestedOutlet = OutletHelper.GetOutletIdFromRequest(req, auth);
            if (!ObjectId.TryParse(requestedOutlet, out _))
                throw new ArgumentException("Select one valid outlet before importing purchases.");
            var (access, outletId, accessError) = await OutletHelper.ValidateOutletAccess(req, auth, mongo);
            if (!access || string.IsNullOrWhiteSpace(outletId))
                return await Json(req, HttpStatusCode.Forbidden, new { error = accessError ?? "Outlet access required." }, ct);
            return await action(outletId, userId);
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or OverflowException)
        {
            return await Json(req, HttpStatusCode.BadRequest,
                new { error = ex is JsonException or OverflowException ? "Invalid request data." : ex.Message }, ct);
        }
        catch (KeyNotFoundException)
        {
            return await Json(req, HttpStatusCode.NotFound, new { error = "Import or inventory item not found for this outlet." }, ct);
        }
        catch (HyperpureItemReviewException ex)
        {
            return await Json(req, HttpStatusCode.Conflict, new { error = ex.Message, code = "ITEM_REVIEW_REQUIRED" }, ct);
        }
        catch (HyperpureConflictException ex)
        {
            return await Json(req, HttpStatusCode.Conflict, new { error = ex.Message }, ct);
        }
        catch (HyperpureUnavailableException ex)
        {
            return await Json(req, HttpStatusCode.ServiceUnavailable, new { error = ex.Message }, ct);
        }
        catch (RecipeStudioException ex)
        {
            logger.LogWarning("Hyperpure inventory AI failed with status {StatusCode}.", ex.StatusCode);
            return await Json(req, (HttpStatusCode)ex.StatusCode, new { error = ex.Message }, ct);
        }
        catch (HttpRequestException)
        {
            logger.LogWarning("Hyperpure inventory AI provider connection failed.");
            return await Json(req, HttpStatusCode.BadGateway, new { error = "Unable to reach inventory AI. No items were created." }, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return await Json(req, HttpStatusCode.GatewayTimeout, new { error = "Inventory AI timed out. No items were created." }, ct);
        }
        catch (MongoException)
        {
            logger.LogError("Hyperpure database operation failed; confirm outcome must be checked via the import status endpoint.");
            return await Json(req, HttpStatusCode.ServiceUnavailable, new
            {
                error = "Database unavailable. Retrieve import or transfer status before retrying with identical decisions and the same transfer key. Operations are atomic.",
                code = "CHECK_IMPORT_STATUS"
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            logger.LogError("Hyperpure operation failed. Retrieve import status before retrying confirmation.");
            return await Json(req, HttpStatusCode.InternalServerError, new
            {
                error = "Purchase processing failed. Retrieve import or transfer status before retrying with the same transfer key.",
                code = "CHECK_IMPORT_STATUS"
            }, ct);
        }
    }

    private static async Task<T> ReadJson<T>(HttpRequestData req, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await req.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit)
                throw new ArgumentException("Request body exceeds the allowed size.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }
        return JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(buffer.ToArray()), JsonOptions)
            ?? throw new ArgumentException("Request body is required.");
    }

    private static async Task<HttpResponseData> Json(
        HttpRequestData req, HttpStatusCode status, object payload, CancellationToken ct, string? location = null)
    {
        var response = req.CreateResponse(status);
        response.Headers.Add("Cache-Control", "no-store");
        if (location != null) response.Headers.Add("Location", location);
        await response.WriteAsJsonAsync(payload, ct);
        return response;
    }
}
