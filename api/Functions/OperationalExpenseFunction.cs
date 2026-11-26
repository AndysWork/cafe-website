using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Cafe.Api.Services;
using Cafe.Api.Models;
using Cafe.Api.Helpers;
using System.Net;

namespace Cafe.Api.Functions;

public class OperationalExpenseFunction
{
    private readonly MongoService _mongo;
    private readonly AuthService _auth;
    private readonly ILogger _log;

    public OperationalExpenseFunction(MongoService mongo, AuthService auth, ILoggerFactory loggerFactory)
    {
        _mongo = mongo;
        _auth = auth;
        _log = loggerFactory.CreateLogger<OperationalExpenseFunction>();
    }

    // GET: Get all operational expenses (Admin only)
    [Function("GetAllOperationalExpenses")]
    public async Task<HttpResponseData> GetAllOperationalExpenses(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "operational-expenses")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateCashierRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var expenses = await _mongo.GetAllOperationalExpensesAsync(outletId);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(expenses);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting operational expenses");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to get operational expenses" });
            return error;
        }
    }

    // GET: Get operational expenses by year (Admin only)
    [Function("GetOperationalExpensesByYear")]
    public async Task<HttpResponseData> GetOperationalExpensesByYear(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "operational-expenses/year/{year}")] HttpRequestData req, int year)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateCashierRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var expenses = await _mongo.GetOperationalExpensesByYearAsync(year, outletId);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(expenses);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting operational expenses for year {year}");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to get operational expenses" });
            return error;
        }
    }

    // GET: Get operational expense by month and year (Admin only)
    [Function("GetOperationalExpenseByMonthYear")]
    public async Task<HttpResponseData> GetOperationalExpenseByMonthYear(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "operational-expenses/{year:int}/{month:int}")] HttpRequestData req, int year, int month)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateCashierRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var expense = await _mongo.GetOperationalExpenseByMonthYearAsync(month, year, outletId);
            
            if (expense == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Operational expense not found for this month" });
                return notFound;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(expense);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting operational expense for {month}/{year}");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to get operational expense" });
            return error;
        }
    }

    // GET: Calculate rent for a month from offline expenses (Admin only)
    [Function("CalculateRentForMonth")]
    public async Task<HttpResponseData> CalculateRentForMonth(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "operational-expenses/calculate-rent/{year}/{month}")] HttpRequestData req, int year, int month)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateCashierRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var outletId = OutletHelper.GetOutletIdForAdmin(req, _auth);
            var rentAmount = await _mongo.CalculateRentForMonthAsync(month, year, outletId);
            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { rent = rentAmount });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error calculating rent for {month}/{year}");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to calculate rent" });
            return error;
        }
    }

    // POST: Create new operational expense (Admin only)
    [Function("CreateOperationalExpense")]
    public async Task<HttpResponseData> CreateOperationalExpense(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "operational-expenses")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, userId, username, errorResponse) = 
                await AuthorizationHelper.ValidateCashierRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var (requestBody, validationError) = await ValidationHelper.ValidateBody<CreateOperationalExpenseRequest>(req);
            if (validationError != null) return validationError;

            var costInputValidationError = ValidateCostInputs(requestBody.CostInputs);
            if (costInputValidationError != null)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = costInputValidationError });
                return badRequest;
            }

            var transactionTypeValidationError = ValidateTransactionType(requestBody.TransactionType);
            if (transactionTypeValidationError != null)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = transactionTypeValidationError });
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

            // Check if operational expense already exists for this month/year
            var existing = await _mongo.GetOperationalExpenseByMonthYearAsync(requestBody.Month, requestBody.Year, outletId);
            if (existing != null)
            {
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new { error = $"Operational expense already exists for {requestBody.Month}/{requestBody.Year}" });
                return conflict;
            }

            var expense = new OperationalExpense
            {
                OutletId = outletId,
                Month = requestBody.Month,
                Year = requestBody.Year,
                CostInputs = requestBody.CostInputs,
                Notes = requestBody.Notes,
                RecordedBy = username ?? "Unknown",
                TransactionType = requestBody.TransactionType
            };

            var created = await _mongo.CreateOperationalExpenseAsync(expense);
            var response = req.CreateResponse(HttpStatusCode.Created);
            await response.WriteAsJsonAsync(created);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error creating operational expense");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to create operational expense" });
            return error;
        }
    }

    // PUT: Update operational expense (Admin only)
    [Function("UpdateOperationalExpense")]
    public async Task<HttpResponseData> UpdateOperationalExpense(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "operational-expenses/{id}")] HttpRequestData req, string id)
    {
        try
        {
            var (isAuthorized, _, username, errorResponse) = 
                await AuthorizationHelper.ValidateCashierRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var (requestBody, validationError) = await ValidationHelper.ValidateBody<UpdateOperationalExpenseRequest>(req);
            if (validationError != null) return validationError;

            var costInputValidationError = ValidateCostInputs(requestBody.CostInputs);
            if (costInputValidationError != null)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = costInputValidationError });
                return badRequest;
            }

            var transactionTypeValidationError = ValidateTransactionType(requestBody.TransactionType);
            if (transactionTypeValidationError != null)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = transactionTypeValidationError });
                return badRequest;
            }

            var existing = await _mongo.GetOperationalExpenseByIdAsync(id);
            if (existing == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Operational expense not found" });
                return notFound;
            }

            // Update fields
            existing.CostInputs = requestBody.CostInputs;
            existing.TransactionType = requestBody.TransactionType;
            existing.Notes = requestBody.Notes;

            var success = await _mongo.UpdateOperationalExpenseAsync(id, existing);
            
            if (!success)
            {
                var error = req.CreateResponse(HttpStatusCode.InternalServerError);
                await error.WriteAsJsonAsync(new { error = "Failed to update operational expense" });
                return error;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(existing);
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating operational expense");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to update operational expense" });
            return error;
        }
    }

    // DELETE: Delete operational expense (Admin only)
    [Function("DeleteOperationalExpense")]
    public async Task<HttpResponseData> DeleteOperationalExpense(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "operational-expenses/{id}")] HttpRequestData req, string id)
    {
        try
        {
            var (isAuthorized, _, _, errorResponse) = 
                await AuthorizationHelper.ValidateCashierRole(req, _auth);
            
            if (!isAuthorized)
                return errorResponse!;

            var success = await _mongo.DeleteOperationalExpenseAsync(id);
            
            if (!success)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Operational expense not found" });
                return notFound;
            }

            var response = req.CreateResponse(HttpStatusCode.OK);
            await response.WriteAsJsonAsync(new { message = "Operational expense deleted successfully" });
            return response;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error deleting operational expense");
            var error = req.CreateResponse(HttpStatusCode.InternalServerError);
            await error.WriteAsJsonAsync(new { error = "Failed to delete operational expense" });
            return error;
        }
    }

    private static string? ValidateCostInputs(List<OperationalCostInput>? costInputs)
    {
        if (costInputs == null || costInputs.Count == 0)
        {
            return "At least one cost input is required";
        }

        foreach (var input in costInputs)
        {
            if (string.IsNullOrWhiteSpace(input.Key))
            {
                return "Each cost input must include a key";
            }

            if (string.IsNullOrWhiteSpace(input.Label))
            {
                return "Each cost input must include a label";
            }

            if (input.ExpectedValue < 0 || input.ActualValue < 0)
            {
                return "Expected and actual values cannot be negative";
            }
        }

        return null;
    }

    private static string? ValidateTransactionType(string? transactionType)
    {
        if (string.IsNullOrWhiteSpace(transactionType))
        {
            return "Transaction type is required";
        }

        var allowedTransactionTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Cash",
            "Online",
            "Card",
            "UPI"
        };

        if (!allowedTransactionTypes.Contains(transactionType))
        {
            return "Transaction type must be one of: Cash, Online, Card, UPI";
        }

        return null;
    }
}
