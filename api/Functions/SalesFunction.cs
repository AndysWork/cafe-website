using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Cafe.Api.Services;
using Cafe.Api.Models;
using Cafe.Api.Helpers;
using System.Net;
using System.Security.Claims;
using OfficeOpenXml;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;

namespace Cafe.Api.Functions;

public class SalesFunction
{
    private readonly MongoService _mongo;
    private readonly AuthService _auth;
    private readonly ILogger _log;

    public SalesFunction(MongoService mongo, AuthService auth, ILoggerFactory loggerFactory)
    {
        _mongo = mongo;
        _auth = auth;
        _log = loggerFactory.CreateLogger<SalesFunction>();
    }

    // GET: Get all sales records (Admin only)
    [Function("GetAllSales")]
    [OpenApiOperation(operationId: "GetAllSales", tags: new[] { "Sales" }, Summary = "Get all sales", Description = "Retrieves all sales records (Admin only)")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = false, Type = typeof(string), Description = "Outlet ID")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(List<object>), Description = "Successfully retrieved sales")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Forbidden, Description = "User not authorized")]
    public async Task<HttpResponseData> GetAllSales(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "sales")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateAdminRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            // Extract outlet ID from request (optional for admin)
            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);

            var (page, pageSize) = PaginationHelper.ParsePagination(req);
            var sales = await _mongo.GetAllSalesAsync(outletId, page, pageSize);

            var response = req.CreateResponse(HttpStatusCode.OK);
            if (page.HasValue && pageSize.HasValue)
            {
                var totalCount = await _mongo.GetAllSalesCountAsync(outletId);
                PaginationHelper.AddPaginationHeaders(response, totalCount, page.Value, pageSize.Value);
            }
            await response.WriteAsJsonAsync(sales);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting sales records");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to get sales records" });
            return error;
        }
    }

    // GET: Get sales by date range (Admin only)
    [Function("GetSalesByDateRange")]
    [OpenApiOperation(operationId: "GetSalesByDateRange", tags: new[] { "Sales" }, Summary = "Get sales by date range", Description = "Retrieves sales within a specified date range")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "startDate", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "Start date (ISO format)")]
    [OpenApiParameter(name: "endDate", In = ParameterLocation.Query, Required = true, Type = typeof(string), Description = "End date (ISO format)")]
    [OpenApiParameter(name: "page", In = ParameterLocation.Query, Required = false, Type = typeof(int), Description = "Page number")]
    [OpenApiParameter(name: "pageSize", In = ParameterLocation.Query, Required = false, Type = typeof(int), Description = "Page size (max 500)")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = false, Type = typeof(string), Description = "Outlet ID")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(List<object>), Description = "Successfully retrieved sales")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Invalid date format")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    public async Task<HttpResponseData> GetSalesByDateRange(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "sales/range")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateAdminRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var startDateStr = query["startDate"];
            var endDateStr = query["endDate"];

            if (!IstDateHelper.TryParseIstDate(startDateStr, out var startDate) || 
                !IstDateHelper.TryParseIstDate(endDateStr, out var endDate))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Invalid date format" });
                return badRequest;
            }
            endDate = IstDateHelper.ToIstDayEnd(endDate);

            // Extract outlet ID from request (optional for admin)
            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);

            var (page, pageSize) = PaginationHelper.ParsePagination(req);
            var sales = await _mongo.GetSalesByDateRangeAsync(startDate, endDate, outletId, page, pageSize);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(sales);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting sales by date range");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to get sales records" });
            return error;
        }
    }

    // GET: Get sales summary by date (Admin only)
    [Function("GetSalesSummary")]
    public async Task<HttpResponseData> GetSalesSummary(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "sales/summary")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateAdminRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
            var dateStr = query["date"];

            if (!IstDateHelper.TryParseIstDate(dateStr, out var date))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Invalid date format" });
                return badRequest;
            }

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var summary = await _mongo.GetSalesSummaryByDateAsync(date, outletId);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(summary);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting sales summary");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to get sales summary" });
            return error;
        }
    }

    // POST: Create new sales record (Admin only)
    [Function("CreateSales")]
    public async Task<HttpResponseData> CreateSales(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "sales")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = 
                await AuthorizationHelper.ValidateAdminRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var (salesRequest, validationError) = await ValidationHelper.ValidateBody<CreateSalesRequest>(req);
            if (validationError != null) return validationError;

            // Validate outlet access
            var (hasAccess, outletId, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo);
            if (!hasAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError });
                return forbidden;
            }

            // Get username for recordedBy
            var user = await _mongo.GetUserByIdAsync(userId!);
            var username = user?.Username ?? "Admin";

            // Calculate total and create sales items
            decimal totalAmount = 0;
            var salesItems = new List<SalesItem>();

            foreach (var item in salesRequest.Items)
            {
                var totalPrice = item.UnitPrice * item.Quantity;
                totalAmount += totalPrice;

                salesItems.Add(new SalesItem
                {
                    MenuItemId = item.MenuItemId,
                    ItemName = item.ItemName,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    TotalPrice = totalPrice
                });
            }

            var sales = new Sales
            {
                OutletId = outletId,
                Date = salesRequest.Date,
                Items = salesItems,
                TotalAmount = totalAmount,
                PaymentMethod = salesRequest.PaymentMethod,
                Notes = salesRequest.Notes,
                RecordedBy = username,
                CreatedAt = MongoService.GetIstNow(),
                UpdatedAt = MongoService.GetIstNow()
            };

            var createdSales = await _mongo.CreateSalesAsync(sales);

            var response = req.CreateResponse(HttpStatusCode.Created);
            await response.WriteAsJsonAsync(new { success = true, data = createdSales });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error creating sales record");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to create sales record" });
            return error;
        }
    }

    // PUT: Update sales record (Admin only)
    [Function("UpdateSales")]
    public async Task<HttpResponseData> UpdateSales(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "sales/{id}")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateAdminRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var (salesRequest, validationError) = await ValidationHelper.ValidateBody<CreateSalesRequest>(req);
            if (validationError != null) return validationError;

            var existingSales = await _mongo.GetSalesByIdAsync(id);
            if (existingSales == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Sales record not found" });
                return notFound;
            }

            // Calculate total and create sales items
            decimal totalAmount = 0;
            var salesItems = new List<SalesItem>();

            foreach (var item in salesRequest.Items)
            {
                var totalPrice = item.UnitPrice * item.Quantity;
                totalAmount += totalPrice;

                salesItems.Add(new SalesItem
                {
                    MenuItemId = item.MenuItemId,
                    ItemName = item.ItemName,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    TotalPrice = totalPrice
                });
            }

            existingSales.Date = salesRequest.Date;
            existingSales.Items = salesItems;
            existingSales.TotalAmount = totalAmount;
            existingSales.PaymentMethod = salesRequest.PaymentMethod;
            existingSales.Notes = salesRequest.Notes;

            var success = await _mongo.UpdateSalesAsync(id, existingSales);

            if (!success)
            {
                var error = req.CreateResponse(HttpStatusCode.InternalServerError);
                await error.WriteAsJsonAsync(new { error = "Failed to update sales record" });
                return error;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(existingSales);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating sales record");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to update sales record" });
            return error;
        }
    }

    // DELETE: Delete sales record (Admin only)
    [Function("DeleteSales")]
    public async Task<HttpResponseData> DeleteSales(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "sales/{id}")] HttpRequestData req,
        string id)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateAdminRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var success = await _mongo.DeleteSalesAsync(id);

            if (!success)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Sales record not found" });
                return notFound;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { message = "Sales record deleted successfully" });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error deleting sales record");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to delete sales record" });
            return error;
        }
    }

    // POST: Upload sales from Excel (Admin only)
    [Function("UploadSalesExcel")]
    public async Task<HttpResponseData> UploadSalesExcel(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "sales/upload")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, _, errorResponse) = 
                await AuthorizationHelper.ValidateAdminRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            // Get username for recordedBy
            var user = await _mongo.GetUserByIdAsync(userId!);
            var username = user?.Username ?? "Admin";

            // Set EPPlus license context
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            // Read file bytes from multipart body (preferred) with raw-body fallback.
            byte[] fileBytes;
            if (!req.Headers.TryGetValues("Content-Type", out var contentTypes))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Content-Type header missing" });
                return badRequest;
            }

            var contentType = contentTypes.FirstOrDefault() ?? string.Empty;
            if (contentType.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase) &&
                contentType.Contains("boundary=", StringComparison.OrdinalIgnoreCase))
            {
                var boundary = contentType.Split("boundary=")[1];
                using var bodyStream = new MemoryStream();
                await req.Body.CopyToAsync(bodyStream);
                bodyStream.Position = 0;
                var parts = ParseMultipartFormData(bodyStream, boundary);

                if (!parts.ContainsKey("file") || parts["file"].Data == null || parts["file"].Data.Length == 0)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = "No file uploaded" });
                    return badRequest;
                }

                fileBytes = parts["file"].Data!;
            }
            else
            {
                // Backward compatibility for direct binary upload.
                using var memoryStream = new MemoryStream();
                await req.Body.CopyToAsync(memoryStream);
                fileBytes = memoryStream.ToArray();
            }

            if (fileBytes == null || fileBytes.Length == 0)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "No file data received" });
                return badRequest;
            }

            const int maxFileSizeBytes = 10 * 1024 * 1024;
            if (fileBytes.Length > maxFileSizeBytes)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "File size exceeds 10MB limit" });
                return badRequest;
            }

            var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
            if (string.IsNullOrWhiteSpace(outletId))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Outlet ID is required. Provide X-Outlet-Id header or ensure user has a default outlet." });
                return badRequest;
            }

            var result = await ProcessSalesExcel(fileBytes, username, outletId);

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(result);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error uploading sales Excel file");
            var errorResponse = req.CreateResponse(HttpStatusCode.InternalServerError);
            await errorResponse.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return errorResponse;
        }
    }

    private class MultipartPart
    {
        public string? FileName { get; set; }
        public byte[]? Data { get; set; }
        public string? Text { get; set; }
    }

    private static Dictionary<string, MultipartPart> ParseMultipartFormData(Stream stream, string boundary)
    {
        var parts = new Dictionary<string, MultipartPart>();
        var boundaryBytes = System.Text.Encoding.UTF8.GetBytes("--" + boundary);

        stream.Position = 0;
        var buffer = new byte[stream.Length];
        var bytesRead = stream.Read(buffer, 0, buffer.Length);
        if (bytesRead != buffer.Length)
            throw new InvalidOperationException("Failed to read complete stream");

        var boundaryPositions = new List<int>();
        for (int i = 0; i <= buffer.Length - boundaryBytes.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < boundaryBytes.Length; j++)
            {
                if (buffer[i + j] != boundaryBytes[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
                boundaryPositions.Add(i);
        }

        for (int i = 0; i < boundaryPositions.Count - 1; i++)
        {
            var start = boundaryPositions[i] + boundaryBytes.Length;
            var end = boundaryPositions[i + 1];
            var sectionBytes = new byte[end - start];
            Array.Copy(buffer, start, sectionBytes, 0, sectionBytes.Length);

            int headerEnd = -1;
            for (int j = 0; j < sectionBytes.Length - 3; j++)
            {
                if ((sectionBytes[j] == '\r' && sectionBytes[j + 1] == '\n' && sectionBytes[j + 2] == '\r' && sectionBytes[j + 3] == '\n') ||
                    (sectionBytes[j] == '\n' && sectionBytes[j + 1] == '\n'))
                {
                    headerEnd = j;
                    break;
                }
            }

            if (headerEnd < 0) continue;

            var headerBytes = new byte[headerEnd];
            Array.Copy(sectionBytes, 0, headerBytes, 0, headerEnd);
            var headers = System.Text.Encoding.UTF8.GetString(headerBytes);

            var dispositionMatch = System.Text.RegularExpressions.Regex.Match(headers, @"name=""([^""]+)""");
            if (!dispositionMatch.Success) continue;

            var fieldName = dispositionMatch.Groups[1].Value;
            var fileNameMatch = System.Text.RegularExpressions.Regex.Match(headers, @"filename=""([^""]+)""");

            var part = new MultipartPart();

            int bodyStart = headerEnd + (sectionBytes[headerEnd] == '\r' ? 4 : 2);
            int bodyLength = sectionBytes.Length - bodyStart;

            while (bodyLength > 0 && (sectionBytes[bodyStart + bodyLength - 1] == '\n' || sectionBytes[bodyStart + bodyLength - 1] == '\r'))
            {
                bodyLength--;
            }

            if (fileNameMatch.Success)
            {
                part.FileName = fileNameMatch.Groups[1].Value;
                part.Data = new byte[bodyLength];
                Array.Copy(sectionBytes, bodyStart, part.Data, 0, bodyLength);
            }
            else
            {
                var textBytes = new byte[bodyLength];
                Array.Copy(sectionBytes, bodyStart, textBytes, 0, bodyLength);
                part.Text = System.Text.Encoding.UTF8.GetString(textBytes).Trim();
            }

            parts[fieldName] = part;
        }

        return parts;
    }

    private async Task<object> ProcessSalesExcel(byte[] fileBytes, string recordedBy, string outletId)
    {
        using var package = new ExcelPackage(new MemoryStream(fileBytes));
        var worksheet = package.Workbook.Worksheets.FirstOrDefault();

        if (worksheet == null)
            throw new Exception("No worksheet found in Excel file");

        var rowCount = worksheet.Dimension?.Rows ?? 0;
        if (rowCount < 2)
            throw new Exception("Excel file is empty or has no data rows");

        var salesRecords = new List<Sales>();
        var currentDate = DateTime.MinValue;
        var currentItems = new List<SalesItem>();
        var currentPaymentMethod = "Cash";

        for (int row = 2; row <= rowCount; row++)
        {
            var dateValue = worksheet.Cells[row, 1].Value?.ToString();
            var itemName = worksheet.Cells[row, 2].Value?.ToString();
            var quantityStr = worksheet.Cells[row, 3].Value?.ToString();
            var priceStr = worksheet.Cells[row, 4].Value?.ToString();
            var totalSaleStr = worksheet.Cells[row, 5].Value?.ToString();
            var paymentMethod = worksheet.Cells[row, 6].Value?.ToString() ?? "Cash";

            // Check if this is a new date (new sales record)
            if (!string.IsNullOrEmpty(dateValue) && IstDateHelper.TryParseIstDate(dateValue, out var parsedDate))
            {
                // Save previous record if exists
                if (currentDate != DateTime.MinValue && currentItems.Any())
                {
                    salesRecords.Add(new Sales
                    {
                        OutletId = outletId,
                        Date = currentDate,
                        Items = new List<SalesItem>(currentItems),
                        TotalAmount = currentItems.Sum(i => i.TotalPrice),
                        PaymentMethod = currentPaymentMethod,
                        RecordedBy = recordedBy,
                        CreatedAt = MongoService.GetIstNow(),
                        UpdatedAt = MongoService.GetIstNow()
                    });
                }

                // Start new record
                currentDate = IstDateHelper.ToIstDate(parsedDate);
                currentItems.Clear();
                currentPaymentMethod = paymentMethod;
            }

            // Add item to current record
            if (!string.IsNullOrEmpty(itemName) && 
                int.TryParse(quantityStr, out var quantity) && 
                decimal.TryParse(priceStr, out var price))
            {
                // Use provided TotalSale if available, otherwise calculate
                decimal totalPrice = quantity * price;
                if (!string.IsNullOrEmpty(totalSaleStr) && decimal.TryParse(totalSaleStr, out var parsedTotal))
                {
                    totalPrice = parsedTotal;
                }

                currentItems.Add(new SalesItem
                {
                    ItemName = itemName,
                    Quantity = quantity,
                    UnitPrice = price,
                    TotalPrice = totalPrice
                });
            }
        }

        // Add last record
        if (currentDate != DateTime.MinValue && currentItems.Any())
        {
            salesRecords.Add(new Sales
            {
                OutletId = outletId,
                Date = currentDate,
                Items = new List<SalesItem>(currentItems),
                TotalAmount = currentItems.Sum(i => i.TotalPrice),
                PaymentMethod = currentPaymentMethod,
                RecordedBy = recordedBy,
                CreatedAt = MongoService.GetIstNow(),
                UpdatedAt = MongoService.GetIstNow()
            });
        }

        // Insert all records
        foreach (var sales in salesRecords)
        {
            await _mongo.CreateSalesAsync(sales);
        }

        return new
        {
            message = $"Successfully uploaded {salesRecords.Count} sales records",
            processedRecords = salesRecords.Count,
            totalItems = salesRecords.Sum(s => s.Items.Count),
            totalAmount = salesRecords.Sum(s => s.TotalAmount)
        };
    }
}
