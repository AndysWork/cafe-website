using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using Cafe.Api.Helpers;
using System.Text.Json;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;

namespace Cafe.Api.Functions;

public class OnlineSaleFunction
{
    private readonly ILogger<OnlineSaleFunction> _log;
    private readonly MongoService _mongo;
    private readonly AuthService _auth;
    private readonly IOrderRepository _orderRepo;
    private readonly IOperationsRepository _operationsRepo;

    public OnlineSaleFunction(
        ILogger<OnlineSaleFunction> log,
        MongoService mongo,
        AuthService auth,
        IOrderRepository orderRepo,
        IOperationsRepository operationsRepo)
    {
        _log = log;
        _mongo = mongo;
        _auth = auth;
        _orderRepo = orderRepo;
        _operationsRepo = operationsRepo;
    }

    private static decimal CalculateExpectedPayout(OnlineSale sale)
    {
        // Expected payout based on upload sheet arithmetic
        // = Bill subtotal + packaging - discount - platform deduction
        return sale.BillSubTotal + sale.PackagingCharges - sale.DiscountAmount - sale.PlatformDeduction;
    }

    // GET /api/online-sales/web-dashboard - Aggregate Web Sales admin dashboard in one call
    [Function("GetWebSalesDashboard")]
    [OpenApiOperation(operationId: "GetWebSalesDashboard", tags: new[] { "OnlineSales" }, Summary = "Get web sales dashboard aggregate", Description = "Returns Web Sales dashboard data in one response (summary, web orders, partners, web sales and daily income)")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "startDate", In = ParameterLocation.Query, Required = false, Type = typeof(string), Description = "Start date (yyyy-MM-dd). Defaults to month start.")]
    [OpenApiParameter(name: "endDate", In = ParameterLocation.Query, Required = false, Type = typeof(string), Description = "End date (yyyy-MM-dd). Defaults to today.")]
    [OpenApiParameter(name: "page", In = ParameterLocation.Query, Required = false, Type = typeof(int), Description = "Order page number")]
    [OpenApiParameter(name: "pageSize", In = ParameterLocation.Query, Required = false, Type = typeof(int), Description = "Order page size (max 500)")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = false, Type = typeof(string), Description = "Outlet ID")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(object), Description = "Dashboard aggregate fetched successfully")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Invalid input")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    public async Task<HttpResponseData> GetWebSalesDashboard(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/web-dashboard")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];
            var (page, pageSize) = PaginationHelper.ParsePagination(req);

            var now = MongoService.GetIstNow();
            var startDate = string.IsNullOrWhiteSpace(startDateStr)
                ? IstDateHelper.ToIstDate(new DateTime(now.Year, now.Month, 1))
                : IstDateHelper.TryParseIstDate(startDateStr, out var parsedStart)
                    ? parsedStart
                    : DateTime.MinValue;
            var endDate = string.IsNullOrWhiteSpace(endDateStr)
                ? IstDateHelper.ToIstDate(now)
                : IstDateHelper.TryParseIstDate(endDateStr, out var parsedEnd)
                    ? parsedEnd
                    : DateTime.MinValue;

            if (startDate == DateTime.MinValue || endDate == DateTime.MinValue)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "Invalid date format" });
                return badRequest;
            }

            if (endDate < startDate)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "endDate must be greater than or equal to startDate" });
                return badRequest;
            }
            endDate = IstDateHelper.ToIstDayEnd(endDate);

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var outletForPartners = string.IsNullOrWhiteSpace(outletId) ? "default" : outletId;

            var sales = await _mongo.GetOnlineSalesByDateRangeAsync("Web Sales", startDate, endDate, outletId, includeWebSales: true);
            var dailyIncome = await _mongo.GetDailyOnlineIncomeAsync(startDate, endDate, outletId, includeWebSales: true);
            var webDailyIncome = dailyIncome
                .Where(x => string.Equals(x.Platform, "Web Sales", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var allOrders = await _orderRepo.GetAllOrdersAsync(outletId, null, null);
            var webOrdersAll = allOrders
                .Where(OrderChannelHelper.IsWebOrder)
                .OrderByDescending(OrderDateHelper.ToIstCreatedAt)
                .ToList();

            var effectivePage = page ?? 1;
            var effectivePageSize = pageSize ?? 100;
            var totalWebOrders = webOrdersAll.Count;
            var pagedOrders = webOrdersAll
                .Skip((effectivePage - 1) * effectivePageSize)
                .Take(effectivePageSize)
                .ToList();

            // Always include all running orders so admin can track complete active workflow.
            var runningOrders = webOrdersAll
                .Where(o => o.Status != "delivered" && o.Status != "cancelled")
                .ToList();

            var webOrders = runningOrders
                .Concat(pagedOrders)
                .GroupBy(o => o.Id)
                .Select(g => g.First())
                .OrderByDescending(OrderDateHelper.ToIstCreatedAt)
                .ToList();

            var partners = await _operationsRepo.GetDeliveryPartnersAsync(outletForPartners);

            var grossOrderValue = webOrdersAll.Sum(o => o.Total);
            var summary = new
            {
                totalOrders = webOrdersAll.Count,
                activeOrders = webOrdersAll.Count(o => o.Status != "delivered" && o.Status != "cancelled"),
                deliveredOrders = webOrdersAll.Count(o => o.Status == "delivered"),
                cancelledOrders = webOrdersAll.Count(o => o.Status == "cancelled"),
                grossOrderValue,
                averageOrderValue = webOrdersAll.Count > 0 ? Math.Round(grossOrderValue / webOrdersAll.Count, 2) : 0m,
                webSalesPayout = sales.Sum(s => s.Payout),
                webSalesDiscount = sales.Sum(s => s.DiscountAmount),
                webSalesDeductions = sales.Sum(s => s.PlatformDeduction)
            };

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new
            {
                success = true,
                period = new
                {
                    startDate = startDate.ToString("yyyy-MM-dd"),
                    endDate = endDate.ToString("yyyy-MM-dd")
                },
                data = new
                {
                    summary,
                    pagination = new
                    {
                        page = effectivePage,
                        pageSize = effectivePageSize,
                        totalOrders = totalWebOrders,
                        totalPages = (int)Math.Ceiling((double)totalWebOrders / Math.Max(1, effectivePageSize))
                    },
                    orders = webOrders,
                    partners,
                    webSales = sales,
                    dailyIncome = webDailyIncome
                }
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting web sales dashboard aggregate");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales - Get all online sales with optional platform filter
    [Function("GetOnlineSales")]
    [OpenApiOperation(operationId: "GetOnlineSales", tags: new[] { "OnlineSales" }, Summary = "Get online sales", Description = "Retrieves all online sales with optional platform filter (Admin only)")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "platform", In = ParameterLocation.Query, Required = false, Type = typeof(string), Description = "Platform filter (Zomato, Swiggy or Ownly)")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = false, Type = typeof(string), Description = "Outlet ID")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(List<OnlineSale>), Description = "Successfully retrieved online sales")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Forbidden, Description = "User not authorized")]
    public async Task<HttpResponseData> GetOnlineSales(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var platform = query["platform"]; // Optional: "Zomato", "Swiggy", or "Web Sales"
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var (page, pageSize) = PaginationHelper.ParsePagination(req);
            var sales = await _mongo.GetOnlineSalesAsync(platform, outletId, page, pageSize, includeWebSales);

            var response = req.CreateResponse(HttpStatusCode.OK);
            if (page.HasValue && pageSize.HasValue)
            {
                var totalCount = await _mongo.GetOnlineSalesCountAsync(platform, outletId, includeWebSales);
                PaginationHelper.AddPaginationHeaders(response, totalCount, page.Value, pageSize.Value);
            }
            await response.WriteAsJsonAsync(new { success = true, data = sales });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting online sales");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/date-range - Get sales in date range
    [Function("GetOnlineSalesByDateRange")]
    [OpenApiOperation(operationId: "GetOnlineSalesByDateRange", tags: new[] { "OnlineSales" }, Summary = "Get online sales by date range", Description = "Retrieves online sales within a specified date range")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "platform", In = ParameterLocation.Query, Required = false, Type = typeof(string), Description = "Platform filter")]
    [OpenApiParameter(name: "startDate", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "Start date (ISO format)")]
    [OpenApiParameter(name: "endDate", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "End date (ISO format)")]
    [OpenApiParameter(name: "businessAnalytics", In = ParameterLocation.Query, Required = false, Type = typeof(bool), Description = "Include deduplicated Zomato reports and only web-channel orders for business analytics")]
    [OpenApiParameter(name: "includeAllOrderTypes", In = ParameterLocation.Query, Required = false, Type = typeof(bool), Description = "For business analytics, include all app order types in Web Sales rather than only web-channel orders")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = false, Type = typeof(string), Description = "Outlet ID")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(List<OnlineSale>), Description = "Successfully retrieved online sales")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Invalid date format")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    public async Task<HttpResponseData> GetOnlineSalesByDateRange(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/date-range")] HttpRequestData req,
        CancellationToken cancellationToken)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var platform = query["platform"];
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;
            var businessAnalytics = bool.TryParse(query["businessAnalytics"], out var analytics) && analytics;
            var includeAllOrderTypes = bool.TryParse(query["includeAllOrderTypes"], out var allOrderTypes) && allOrderTypes;
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];

            if (string.IsNullOrEmpty(startDateStr) || string.IsNullOrEmpty(endDateStr))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "startDate and endDate are required" });
                return badRequest;
            }

            if (!IstDateHelper.TryParseIstDate(startDateStr, out var startDate))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = $"Invalid startDate format: {startDateStr}" });
                return badRequest;
            }

            if (!IstDateHelper.TryParseIstDate(endDateStr, out var endDate))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = $"Invalid endDate format: {endDateStr}" });
                return badRequest;
            }
            endDate = IstDateHelper.ToIstDayEnd(endDate);

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var sales = businessAnalytics
                ? await _mongo.GetAnalyticsOnlineSalesByDateRangeAsync(platform, startDate, endDate, outletId, includeWebSales, includeAllOrderTypes)
                : await _mongo.GetOnlineSalesByDateRangeAsync(platform, startDate, endDate, outletId, includeWebSales);
            var adjustments = new List<DashboardZomatoAdjustmentResponse>();
            if (businessAnalytics && (string.IsNullOrWhiteSpace(platform)
                || string.Equals(platform, "Zomato", StringComparison.OrdinalIgnoreCase)
                || string.Equals(platform, "Swiggy", StringComparison.OrdinalIgnoreCase)
                || string.Equals(platform, "Ownly", StringComparison.OrdinalIgnoreCase)))
            {
                var reports = await _mongo.GetZomatoSourceRecordsForAnalyticsAsync(
                    outletId, startDate, endDate, cancellationToken, platform);
                sales = ZomatoSalesPayoutInsightService.MergeAnalyticsOnlineSales(
                    sales, reports, startDate.Date, endDate.Date.AddDays(1));
                adjustments = reports.GroupBy(report => report.OutletId, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(group => ZomatoSalesPayoutInsightService.ToDashboardAdjustments(group.ToList()))
                    .ToList();
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            if (businessAnalytics)
                await response.WriteAsJsonAsync(new { success = true, data = sales, zomatoAdjustments = adjustments,
                    subscriptionEarnings = string.IsNullOrWhiteSpace(platform) ? await _mongo.GetSubscriptionEarningsAsync(outletId, startDate.Date, endDate.Date.AddDays(1), cancellationToken) : null });
            else
                await response.WriteAsJsonAsync(new { success = true, data = sales,
                    subscriptionEarnings = string.IsNullOrWhiteSpace(platform) ? await _mongo.GetSubscriptionEarningsAsync(outletId, startDate.Date, endDate.Date.AddDays(1), cancellationToken) : null });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting online sales by date range");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/daily-income - Get daily income grouped by date and platform
    [Function("GetDailyOnlineIncome")]
    public async Task<HttpResponseData> GetDailyOnlineIncome(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/daily-income")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];

            if (string.IsNullOrEmpty(startDateStr) || string.IsNullOrEmpty(endDateStr))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "startDate and endDate are required" });
                return badRequest;
            }

            if (!IstDateHelper.TryParseIstDate(startDateStr, out var startDate))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = $"Invalid startDate format: {startDateStr}" });
                return badRequest;
            }

            if (!IstDateHelper.TryParseIstDate(endDateStr, out var endDate))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = $"Invalid endDate format: {endDateStr}" });
                return badRequest;
            }
            endDate = IstDateHelper.ToIstDayEnd(endDate);

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var dailyIncome = await _mongo.GetDailyOnlineIncomeAsync(startDate, endDate, outletId, includeWebSales);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, data = dailyIncome });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting daily online income");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/payout-variance - Detect payout settlement variance
    [Function("GetOnlineSalesPayoutVariance")]
    public async Task<HttpResponseData> GetOnlineSalesPayoutVariance(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/payout-variance")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var platform = query["platform"];
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];
            var outletIdFromQuery = query["outletId"];

            if (string.IsNullOrWhiteSpace(startDateStr) || string.IsNullOrWhiteSpace(endDateStr))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "startDate and endDate are required" });
                return badRequest;
            }

            if (!IstDateHelper.TryParseIstDate(startDateStr, out var startDate) || !IstDateHelper.TryParseIstDate(endDateStr, out var endDate))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "Invalid date format" });
                return badRequest;
            }
            endDate = IstDateHelper.ToIstDayEnd(endDate);

            var outletId = !string.IsNullOrWhiteSpace(outletIdFromQuery)
                ? outletIdFromQuery
                : OutletHelper.GetOutletIdForAdmin(req, _auth);

            var sales = await _mongo.GetOnlineSalesByDateRangeAsync(platform, startDate, endDate, outletId, includeWebSales);

            var varianceRows = sales.Select(sale =>
            {
                var expected = CalculateExpectedPayout(sale);
                var variance = sale.Payout - expected;
                return new PayoutVarianceOrderResponse
                {
                    OrderId = sale.OrderId,
                    Platform = sale.Platform,
                    OrderAt = sale.OrderAt,
                    BillSubTotal = sale.BillSubTotal,
                    PackagingCharges = sale.PackagingCharges,
                    DiscountAmount = sale.DiscountAmount,
                    PlatformDeduction = sale.PlatformDeduction,
                    ExpectedPayout = expected,
                    ActualPayout = sale.Payout,
                    Variance = variance
                };
            }).ToList();

            var expectedTotal = varianceRows.Sum(x => x.ExpectedPayout);
            var actualTotal = varianceRows.Sum(x => x.ActualPayout);
            var varianceTotal = actualTotal - expectedTotal;

            var summary = new PayoutVarianceSummaryResponse
            {
                TotalOrders = varianceRows.Count,
                ExpectedPayout = expectedTotal,
                ActualPayout = actualTotal,
                TotalVariance = varianceTotal,
                VariancePercent = expectedTotal > 0 ? Math.Round((varianceTotal / expectedTotal) * 100, 2) : 0,
                OverpaidOrders = varianceRows.Count(x => x.Variance > 0.01m),
                UnderpaidOrders = varianceRows.Count(x => x.Variance < -0.01m),
                PerfectMatchOrders = varianceRows.Count(x => Math.Abs(x.Variance) <= 0.01m)
            };

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new
            {
                success = true,
                data = new
                {
                    summary,
                    orders = varianceRows
                        .OrderByDescending(x => Math.Abs(x.Variance))
                        .Take(200)
                        .ToList()
                }
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting payout variance");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/benchmark - Compare online metrics across outlets
    [Function("GetOnlineSalesOutletBenchmark")]
    public async Task<HttpResponseData> GetOnlineSalesOutletBenchmark(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/benchmark")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var platform = query["platform"];
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];
            var outletIdsParam = query["outletIds"];

            if (string.IsNullOrWhiteSpace(startDateStr) || string.IsNullOrWhiteSpace(endDateStr))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "startDate and endDate are required" });
                return badRequest;
            }

            if (!IstDateHelper.TryParseIstDate(startDateStr, out var startDate) || !IstDateHelper.TryParseIstDate(endDateStr, out var endDate))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "Invalid date format" });
                return badRequest;
            }
            endDate = IstDateHelper.ToIstDayEnd(endDate);

            var filterOutletIds = !string.IsNullOrWhiteSpace(outletIdsParam)
                ? outletIdsParam.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => id.Trim()).ToHashSet()
                : null;

            var outlets = await _mongo.GetAllOutletsAsync();
            if (filterOutletIds != null && filterOutletIds.Count > 0)
            {
                outlets = outlets.Where(o => filterOutletIds.Contains(o.Id ?? "default")).ToList();
            }

            var rows = new List<OutletOnlineProfitBenchmarkResponse>();
            foreach (var outlet in outlets)
            {
                var outletId = outlet.Id ?? "default";
                var sales = await _mongo.GetOnlineSalesByDateRangeAsync(platform, startDate, endDate, outletId, includeWebSales);

                var totalBill = sales.Sum(s => s.BillSubTotal);
                var totalPayout = sales.Sum(s => s.Payout);
                var expectedPayout = sales.Sum(CalculateExpectedPayout);
                var totalDeduction = sales.Sum(s => s.PlatformDeduction);
                var totalDiscount = sales.Sum(s => s.DiscountAmount);
                var totalPackaging = sales.Sum(s => s.PackagingCharges);
                var variance = totalPayout - expectedPayout;

                rows.Add(new OutletOnlineProfitBenchmarkResponse
                {
                    OutletId = outletId,
                    OutletName = outlet.OutletName,
                    TotalOrders = sales.Count,
                    TotalBillValue = totalBill,
                    TotalPayout = totalPayout,
                    ExpectedPayout = expectedPayout,
                    PayoutVariance = variance,
                    PayoutVariancePercent = expectedPayout > 0 ? Math.Round((variance / expectedPayout) * 100, 2) : 0,
                    TotalDeduction = totalDeduction,
                    TotalDiscount = totalDiscount,
                    TotalPackaging = totalPackaging,
                    AverageOrderValue = sales.Count > 0 ? Math.Round(totalPayout / sales.Count, 2) : 0
                });
            }

            if (!rows.Any())
            {
                var fallbackOutletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
                var sales = await _mongo.GetOnlineSalesByDateRangeAsync(platform, startDate, endDate, fallbackOutletId, includeWebSales);
                var totalBill = sales.Sum(s => s.BillSubTotal);
                var totalPayout = sales.Sum(s => s.Payout);
                var expectedPayout = sales.Sum(CalculateExpectedPayout);
                var variance = totalPayout - expectedPayout;

                rows.Add(new OutletOnlineProfitBenchmarkResponse
                {
                    OutletId = fallbackOutletId ?? "default",
                    OutletName = "Current Outlet",
                    TotalOrders = sales.Count,
                    TotalBillValue = totalBill,
                    TotalPayout = totalPayout,
                    ExpectedPayout = expectedPayout,
                    PayoutVariance = variance,
                    PayoutVariancePercent = expectedPayout > 0 ? Math.Round((variance / expectedPayout) * 100, 2) : 0,
                    TotalDeduction = sales.Sum(s => s.PlatformDeduction),
                    TotalDiscount = sales.Sum(s => s.DiscountAmount),
                    TotalPackaging = sales.Sum(s => s.PackagingCharges),
                    AverageOrderValue = sales.Count > 0 ? Math.Round(totalPayout / sales.Count, 2) : 0
                });
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new
            {
                success = true,
                period = new { startDate = startDate.ToString("yyyy-MM-dd"), endDate = endDate.ToString("yyyy-MM-dd") },
                totalOutlets = rows.Count,
                data = rows.OrderByDescending(r => r.TotalPayout).ToList()
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting outlet benchmark");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/id/{id} - Get single sale
    [Function("GetOnlineSaleById")]
    public async Task<HttpResponseData> GetOnlineSaleById(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/id/{id}")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            // Validate that id is a valid MongoDB ObjectId (24-character hex string)
            if (string.IsNullOrEmpty(id) || id.Length != 24 || !System.Text.RegularExpressions.Regex.IsMatch(id, "^[0-9a-fA-F]{24}$"))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "Invalid ID format. Expected a 24-character hexadecimal string." });
                return badRequest;
            }

            var sale = await _mongo.GetOnlineSaleByIdAsync(id);

            if (sale == null)
            {
                var notFoundResponse = req.CreateResponse(HttpStatusCode.NotFound);
                await notFoundResponse.WriteAsJsonAsync(new { success = false, message = "Online sale not found" });
                return notFoundResponse;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, data = sale });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting online sale by ID");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // POST /api/online-sales - Create new online sale
    [Function("CreateOnlineSale")]
    public async Task<HttpResponseData> CreateOnlineSale(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "online-sales")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var requestBody = await new StreamReader(req.Body).ReadToEndAsync();
            var request = JsonSerializer.Deserialize<CreateOnlineSaleRequest>(requestBody, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (request == null)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "Invalid request body" });
                return badRequest;
            }

            var validationErrors = ValidationHelper.ValidateModel(request);
            if (validationErrors.Any())
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "Validation failed", errors = validationErrors });
                return badRequest;
            }

            // Validate outlet access
            var (hasAccess, outletId, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo);
            if (!hasAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError });
                return forbidden;
            }

            var sale = new OnlineSale
            {
                OutletId = outletId,
                Platform = request.Platform,
                OrderId = request.OrderId,
                CustomerName = request.CustomerName,
                OrderAt = request.OrderAt,
                Distance = request.Distance,
                OrderedItems = request.OrderedItems.Select(i => new OrderedItem
                {
                    Quantity = i.Quantity,
                    ItemName = i.ItemName,
                    MenuItemId = i.MenuItemId
                }).ToList(),
                Instructions = request.Instructions,
                DiscountCoupon = request.DiscountCoupon,
                BillSubTotal = request.BillSubTotal,
                PackagingCharges = request.PackagingCharges,
                DiscountAmount = request.DiscountAmount,
                TotalCommissionable = request.TotalCommissionable,
                Payout = request.Payout,
                PlatformDeduction = request.PlatformDeduction,
                Investment = request.Investment,
                MiscCharges = request.MiscCharges,
                Rating = request.Rating,
                Review = request.Review,
                KPT = request.KPT,
                RWT = request.RWT,
                OrderMarking = request.OrderMarking,
                Complain = request.Complain
            };

            var created = await _mongo.CreateOnlineSaleAsync(sale, userId!);

            var response = req.CreateResponse(HttpStatusCode.Created);
            await response.WriteAsJsonAsync(new { success = true, data = created });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error creating online sale");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // PUT /api/online-sales/id/{id} - Update online sale
    [Function("UpdateOnlineSale")]
    public async Task<HttpResponseData> UpdateOnlineSale(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "online-sales/id/{id}")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var requestBody = await new StreamReader(req.Body).ReadToEndAsync();
            var request = JsonSerializer.Deserialize<UpdateOnlineSaleRequest>(requestBody, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (request == null)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "Invalid request body" });
                return badRequest;
            }

            var updated = await _mongo.UpdateOnlineSaleAsync(id, request);

            if (updated == null)
            {
                var notFoundResponse = req.CreateResponse(HttpStatusCode.NotFound);
                await notFoundResponse.WriteAsJsonAsync(new { success = false, message = "Online sale not found" });
                return notFoundResponse;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, data = updated });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating online sale");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // DELETE /api/online-sales/id/{id} - Delete online sale
    [Function("DeleteOnlineSale")]
    public async Task<HttpResponseData> DeleteOnlineSale(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "online-sales/id/{id}")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var deleted = await _mongo.DeleteOnlineSaleAsync(id);

            if (!deleted)
            {
                var notFoundResponse = req.CreateResponse(HttpStatusCode.NotFound);
                await notFoundResponse.WriteAsJsonAsync(new { success = false, message = "Online sale not found" });
                return notFoundResponse;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, message = "Online sale deleted successfully" });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error deleting online sale");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // DELETE /api/online-sales/bulk - Bulk delete online sales by criteria
    [Function("BulkDeleteOnlineSales")]
    public async Task<HttpResponseData> BulkDeleteOnlineSales(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "online-sales/bulk")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var platform = query["platform"];
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];

            DateTime? startDate = null;
            DateTime? endDate = null;

            if (startDateStr != null)
            {
                if (!IstDateHelper.TryParseIsoDate(startDateStr, out var parsedStart))
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { success = false, message = "startDate must use yyyy-MM-dd" });
                    return badRequest;
                }
                startDate = parsedStart;
            }

            if (endDateStr != null)
            {
                if (!IstDateHelper.TryParseIsoDate(endDateStr, out var parsedEnd))
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { success = false, message = "endDate must use yyyy-MM-dd" });
                    return badRequest;
                }
                endDate = IstDateHelper.ToIstDayEnd(parsedEnd);
            }

            if (startDate.HasValue && endDate.HasValue && startDate > endDate)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { success = false, message = "endDate must not precede startDate" });
                return badRequest;
            }

            var deletedCount = await _mongo.BulkDeleteOnlineSalesAsync(platform, startDate, endDate);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new 
            { 
                success = true, 
                message = $"Successfully deleted {deletedCount} online sale(s)",
                deletedCount = deletedCount
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error bulk deleting online sales");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/reviews/five-star - Get 5-star reviews for landing page
    [Function("GetFiveStarReviews")]
    public async Task<HttpResponseData> GetFiveStarReviews(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/reviews/five-star")] HttpRequestData req)
    {
        try
        {
            // No authorization required - public endpoint for landing page
            
            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var limitStr = query["limit"] ?? "10";
            var limit = int.TryParse(limitStr, out var l) ? l : 10;
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;

            // Extract outlet ID from request header (optional)
            var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);

            var reviews = await _mongo.GetFiveStarReviewsAsync(limit, outletId, includeWebSales);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, data = reviews });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting five star reviews");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/discount-coupons - Get unique discount coupons by platform
    [Function("GetDiscountCoupons")]
    public async Task<HttpResponseData> GetDiscountCoupons(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/discount-coupons")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;
            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var coupons = await _mongo.GetUniqueDiscountCouponsAsync(outletId, includeWebSales);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, data = coupons });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting discount coupons");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // PUT /api/online-sales/discount-coupons/{couponCode}/{platform}/status - Toggle coupon active status
    [Function("UpdateDiscountCouponStatus")]
    public async Task<HttpResponseData> UpdateDiscountCouponStatus(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "online-sales/discount-coupons/{couponCode}/{platform}/status")] HttpRequestData req,
        string couponCode,
        string platform)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (requestBody, validationError) = await ValidationHelper.ValidateBody<UpdateCouponStatusRequest>(req);
            if (validationError != null) return validationError;

            // Create or update the coupon status
            var updatedCoupon = await _mongo.CreateOrUpdateDiscountCouponAsync(
                couponCode, 
                platform, 
                requestBody.IsActive, 
                userId!
            );

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { 
                success = true, 
                message = $"Coupon '{couponCode}' for {platform} is now {(requestBody.IsActive ? "active" : "inactive")}",
                data = updatedCoupon
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating discount coupon status");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/discount-coupons/active - Get only active coupons
    [Function("GetActiveDiscountCoupons")]
    public async Task<HttpResponseData> GetActiveDiscountCoupons(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/discount-coupons/active")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var coupons = await _mongo.GetActiveDiscountCouponsAsync();

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { success = true, data = coupons });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting active discount coupons");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // PUT /api/online-sales/discount-coupons/{id}/max-value - Update coupon max value
    [Function("UpdateDiscountCouponMaxValue")]
    public async Task<HttpResponseData> UpdateDiscountCouponMaxValue(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "online-sales/discount-coupons/{id}/max-value")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (requestBody, validationError) = await ValidationHelper.ValidateBody<UpdateCouponMaxValueRequest>(req);
            if (validationError != null) return validationError;

            var updated = await _mongo.UpdateDiscountCouponMaxValueAsync(id, requestBody.MaxValue);
            
            if (!updated)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Coupon not found" });
                return notFound;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { 
                success = true, 
                message = $"Coupon max value updated to {requestBody.MaxValue?.ToString() ?? "unlimited"}"
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating discount coupon max value");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // PUT /api/online-sales/discount-coupons/{id}/discount-percentage - Update coupon discount percentage
    [Function("UpdateDiscountCouponPercentage")]
    public async Task<HttpResponseData> UpdateDiscountCouponPercentage(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "online-sales/discount-coupons/{id}/discount-percentage")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (requestBody, validationError) = await ValidationHelper.ValidateBody<UpdateCouponDiscountPercentageRequest>(req);
            if (validationError != null) return validationError;

            var updated = await _mongo.UpdateDiscountCouponPercentageAsync(id, requestBody.DiscountPercentage);
            
            if (!updated)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Coupon not found" });
                return notFound;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { 
                success = true, 
                message = $"Coupon discount percentage updated to {requestBody.DiscountPercentage?.ToString() ?? "unset"}%"
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating discount coupon percentage");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

    // GET /api/online-sales/kpt-analysis - Get KPT analysis by menu items
    [Function("GetKptAnalysis")]
    public async Task<HttpResponseData> GetKptAnalysis(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "online-sales/kpt-analysis")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var platform = query["platform"]; // Optional: "Zomato", "Swiggy", or "Web Sales"
            var includeWebSales = bool.TryParse(query["includeWebSales"], out var includeWeb) && includeWeb;
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];

            DateTime? startDate = null;
            DateTime? endDate = null;

            if (!string.IsNullOrEmpty(startDateStr) && IstDateHelper.TryParseIstDate(startDateStr, out var parsedStart))
            {
                startDate = parsedStart;
            }

            if (!string.IsNullOrEmpty(endDateStr) && IstDateHelper.TryParseIstDate(endDateStr, out var parsedEnd))
            {
                endDate = IstDateHelper.ToIstDayEnd(parsedEnd);
            }

            // Get outlet ID for filtering
            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);

            // Get sales with KPT data
            var sales = await _mongo.GetOnlineSalesAsync(platform, outletId, includeWebSales: includeWebSales);
            
            // Filter by date range if provided
            if (startDate.HasValue)
            {
                sales = sales.Where(s => s.OrderAt >= startDate.Value).ToList();
            }
            if (endDate.HasValue)
            {
                // Add one day to include the end date
                sales = sales.Where(s => s.OrderAt < endDate.Value.AddDays(1)).ToList();
            }

            // Filter only sales with KPT data
            var salesWithKpt = sales.Where(s => s.KPT.HasValue && s.KPT.Value > 0).ToList();

            // Group by menu items and calculate statistics
            var menuItemStats = new Dictionary<string, MenuItemKptStats>();

            foreach (var sale in salesWithKpt)
            {
                // Calculate total items in this order (sum of all quantities)
                var totalItemsInOrder = sale.OrderedItems.Sum(i => i.Quantity);
                
                // Calculate per-item KPT (divide total KPT by number of items)
                var kptValue = sale.KPT ?? 0m;
                var perItemKpt = totalItemsInOrder > 0 
                    ? kptValue / totalItemsInOrder 
                    : kptValue;

                foreach (var item in sale.OrderedItems)
                {
                    var itemName = item.ItemName?.Trim() ?? "Unknown Item";

                    if (!menuItemStats.ContainsKey(itemName))
                    {
                        menuItemStats[itemName] = new MenuItemKptStats
                        {
                            ItemName = itemName,
                            PreparationTimes = new List<decimal>(),
                            OrderCount = 0,
                            TotalQuantity = 0,
                            MenuItemId = item.MenuItemId
                        };
                    }

                    // Add the proportional KPT for this item (per-item KPT × quantity)
                    // This represents this item's contribution to the total preparation time
                    var itemKpt = perItemKpt * item.Quantity;
                    menuItemStats[itemName].PreparationTimes.Add(itemKpt);
                    menuItemStats[itemName].OrderCount++;
                    menuItemStats[itemName].TotalQuantity += item.Quantity;
                }
            }

            // Calculate statistics for each menu item
            var results = menuItemStats.Values.Select(stats =>
            {
                var times = stats.PreparationTimes.OrderBy(x => x).ToList();
                var count = times.Count;

                return new
                {
                    itemName = stats.ItemName,
                    menuItemId = stats.MenuItemId,
                    orderCount = stats.OrderCount,
                    totalQuantity = stats.TotalQuantity,
                    avgPreparationTime = times.Average(),
                    minPreparationTime = times.Min(),
                    maxPreparationTime = times.Max(),
                    medianPreparationTime = count % 2 == 0 
                        ? (times[count / 2 - 1] + times[count / 2]) / 2 
                        : times[count / 2],
                    // Standard deviation calculation
                    stdDeviation = Math.Sqrt(times.Average(t => Math.Pow((double)(t - times.Average()), 2))),
                    preparationTimeRange = $"{times.Min():F1} - {times.Max():F1} min"
                };
            })
            .OrderByDescending(x => x.orderCount)
            .ToList();

            // Handle case when no data is available
            var summary = salesWithKpt.Any() ? new
            {
                totalOrdersAnalyzed = salesWithKpt.Count,
                totalMenuItems = results.Count,
                dateRange = new
                {
                    start = startDate?.ToString("yyyy-MM-dd") ?? salesWithKpt.MinBy(s => s.OrderAt)?.OrderAt.ToString("yyyy-MM-dd"),
                    end = endDate?.ToString("yyyy-MM-dd") ?? salesWithKpt.MaxBy(s => s.OrderAt)?.OrderAt.ToString("yyyy-MM-dd")
                },
                platform = string.IsNullOrEmpty(platform) ? "All Platforms" : platform,
                averageKptAllOrders = salesWithKpt.Average(s => s.KPT!.Value),
                minKptAllOrders = salesWithKpt.Min(s => s.KPT!.Value),
                maxKptAllOrders = salesWithKpt.Max(s => s.KPT!.Value)
            } : new
            {
                totalOrdersAnalyzed = 0,
                totalMenuItems = 0,
                dateRange = new
                {
                    start = startDate?.ToString("yyyy-MM-dd"),
                    end = endDate?.ToString("yyyy-MM-dd")
                },
                platform = string.IsNullOrEmpty(platform) ? "All Platforms" : platform,
                averageKptAllOrders = 0m,
                minKptAllOrders = 0m,
                maxKptAllOrders = 0m
            };

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new 
            { 
                success = true, 
                summary,
                menuItems = results 
            });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error analyzing KPT data");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { success = false, message = "An internal error occurred" });
            return errorResponse;
        }
    }

}

// Helper class for KPT statistics
internal class MenuItemKptStats
{
    public string ItemName { get; set; } = string.Empty;
    public string? MenuItemId { get; set; }
    public List<decimal> PreparationTimes { get; set; } = new();
    public int OrderCount { get; set; }
    public int TotalQuantity { get; set; }
}