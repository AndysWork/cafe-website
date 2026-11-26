using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Cafe.Api.Services;
using Cafe.Api.Models;
using Cafe.Api.Helpers;
using System.Net;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.OpenApi.Models;

namespace Cafe.Api.Functions;

public class MenuFunction
{
    private readonly MongoService _mongo;
    private readonly AuthService _auth;
    private readonly ILogger _log;
    private readonly string _menuImageBaseUrl;

    public MenuFunction(MongoService mongo, AuthService auth, ILoggerFactory loggerFactory)
    {
        _mongo = mongo;
        _auth = auth;
        _log = loggerFactory.CreateLogger<MenuFunction>();
        _menuImageBaseUrl = BuildMenuImageBaseUrl();
    }

    /// <summary>
    /// Retrieves all menu items
    /// </summary>
    /// <param name="req">HTTP request</param>
    /// <returns>List of all menu items with pricing and details</returns>
    /// <response code="200">Successfully retrieved menu items</response>
    // GET: Get all menu items
    [Function("GetMenu")]
    [OpenApiOperation(operationId: "GetMenu", tags: new[] { "Menu" }, Summary = "Get all menu items", Description = "Retrieves all menu items with pricing and availability")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = false, Type = typeof(string), Description = "Optional outlet ID for filtering menu items")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(List<CafeMenuItem>), Description = "Successfully retrieved menu items")]
    public async Task<HttpResponseData> GetMenu([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "menu")] HttpRequestData req)
    {
        try
        {
            var role = AuthorizationHelper.GetRoleFromAuthorizationHeader(req, _auth);
            var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
            
            // Allow public access without outlet ID (returns all menu items)
            var (page, pageSize) = PaginationHelper.ParsePagination(req);
            var items = await _mongo.GetMenuAsync(outletId, page, pageSize);

            if (!IsAdminLikeRole(role))
            {
                items = await FilterVisibleMenuItemsForCustomerAsync(items, outletId);
            }

            NormalizeMenuImageUrls(items);
            var res = req.CreateResponse(HttpStatusCode.OK);
            if (page.HasValue && pageSize.HasValue)
            {
                var totalCount = await _mongo.GetMenuCountAsync(outletId);
                PaginationHelper.AddPaginationHeaders(res, totalCount, page.Value, pageSize.Value);
            }
            await res.WriteAsJsonAsync(items);
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting menu items");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    /// <summary>
    /// Retrieves menu items for a specific category
    /// </summary>
    /// <param name="req">HTTP request</param>
    /// <param name="categoryId">The category ID to filter by</param>
    /// <returns>List of menu items in the specified category</returns>
    /// <response code="200">Successfully retrieved menu items</response>
    /// <response code="400">Outlet ID is required</response>
    // GET: Get menu items by CategoryId
    [Function("GetMenuItemsByCategory")]
    [OpenApiOperation(operationId: "GetMenuItemsByCategory", tags: new[] { "Menu" }, Summary = "Get menu items by category", Description = "Retrieves all menu items in a specific category")]
    [OpenApiParameter(name: "categoryId", In = ParameterLocation.Path, Required = true, Type = typeof(string), Description = "Category ID")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = true, Type = typeof(string), Description = "Outlet ID for filtering menu items")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(List<CafeMenuItem>), Description = "Successfully retrieved menu items")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Outlet ID is required")]
    public async Task<HttpResponseData> GetMenuItemsByCategory([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "categories/{categoryId}/menu")] HttpRequestData req, string categoryId)
    {
        try
        {
            var role = AuthorizationHelper.GetRoleFromAuthorizationHeader(req, _auth);
            var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
            
            if (string.IsNullOrWhiteSpace(outletId))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Outlet ID is required. Provide X-Outlet-Id header or authenticate with a user that has a default outlet." });
                return badRequest;
            }
            
            var items = await _mongo.GetMenuItemsByCategoryAsync(categoryId, outletId);
            if (!IsAdminLikeRole(role))
            {
                items = await FilterVisibleMenuItemsForCustomerAsync(items, outletId);
            }

            NormalizeMenuImageUrls(items);
            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(items);
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting menu items for category {CategoryId}", categoryId);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    /// <summary>
    /// Retrieves menu items for a specific subcategory
    /// </summary>
    /// <param name="req">HTTP request</param>
    /// <param name="subCategoryId">The subcategory ID to filter by</param>
    /// <returns>List of menu items in the specified subcategory</returns>
    /// <response code="200">Successfully retrieved menu items</response>
    /// <response code="400">Outlet ID is required</response>
    // GET: Get menu items by SubCategoryId
    [Function("GetMenuItemsBySubCategory")]
    [OpenApiOperation(operationId: "GetMenuItemsBySubCategory", tags: new[] { "Menu" }, Summary = "Get menu items by subcategory", Description = "Retrieves all menu items in a specific subcategory")]
    [OpenApiParameter(name: "subCategoryId", In = ParameterLocation.Path, Required = true, Type = typeof(string), Description = "Subcategory ID")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = true, Type = typeof(string), Description = "Outlet ID for filtering menu items")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(List<CafeMenuItem>), Description = "Successfully retrieved menu items")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Outlet ID is required")]
    public async Task<HttpResponseData> GetMenuItemsBySubCategory([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "subcategories/{subCategoryId}/menu")] HttpRequestData req, string subCategoryId)
    {
        try
        {
            var role = AuthorizationHelper.GetRoleFromAuthorizationHeader(req, _auth);
            var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
            
            if (string.IsNullOrWhiteSpace(outletId))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Outlet ID is required. Provide X-Outlet-Id header or authenticate with a user that has a default outlet." });
                return badRequest;
            }
            
            var items = await _mongo.GetMenuItemsBySubCategoryAsync(subCategoryId, outletId);
            if (!IsAdminLikeRole(role))
            {
                items = await FilterVisibleMenuItemsForCustomerAsync(items, outletId);
            }

            NormalizeMenuImageUrls(items);
            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(items);
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting menu items for subcategory {SubCategoryId}", subCategoryId);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    /// <summary>
    /// Retrieves a specific menu item by ID
    /// </summary>
    /// <param name="req">HTTP request</param>
    /// <param name="id">The menu item ID</param>
    /// <returns>Menu item details including name, description, pricing, and category</returns>
    /// <response code="200">Successfully retrieved menu item</response>
    /// <response code="400">Outlet ID is required</response>
    /// <response code="404">Menu item not found</response>
    // GET: Get single menu item by ID
    [Function("GetMenuItem")]
    [OpenApiOperation(operationId: "GetMenuItem", tags: new[] { "Menu" }, Summary = "Get menu item by ID", Description = "Retrieves a specific menu item by its ID")]
    [OpenApiParameter(name: "id", In = ParameterLocation.Path, Required = true, Type = typeof(string), Description = "Menu item ID")]
    [OpenApiParameter(name: "X-Outlet-Id", In = ParameterLocation.Header, Required = true, Type = typeof(string), Description = "Outlet ID for filtering menu items")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(CafeMenuItem), Description = "Successfully retrieved menu item")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Outlet ID is required")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.NotFound, Description = "Menu item not found")]
    public async Task<HttpResponseData> GetMenuItem([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "menu/{id}")] HttpRequestData req, string id)
    {
        try
        {
            var role = AuthorizationHelper.GetRoleFromAuthorizationHeader(req, _auth);
            var outletId = OutletHelper.GetOutletIdFromRequest(req, _auth);
            
            if (string.IsNullOrWhiteSpace(outletId))
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Outlet ID is required. Provide X-Outlet-Id header or authenticate with a user that has a default outlet." });
                return badRequest;
            }
            
            var item = await _mongo.GetMenuItemAsync(id, outletId);
            if (item == null)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Menu item not found" });
                return notFound;
            }

            if (!IsAdminLikeRole(role))
            {
                var filteredItems = await FilterVisibleMenuItemsForCustomerAsync(new List<CafeMenuItem> { item }, outletId);
                if (filteredItems.Count == 0)
                {
                    var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                    await notFound.WriteAsJsonAsync(new { error = "Menu item not found" });
                    return notFound;
                }
            }

            NormalizeMenuImageUrl(item);

            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(item);
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error getting menu item {Id}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    private static bool IsAdminLikeRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return false;

        var normalized = role.Trim().ToLowerInvariant();
        return normalized == "admin";
    }

    private static bool IsVisibleToCustomers(bool? flag)
    {
        return flag != false;
    }

    private async Task<List<CafeMenuItem>> FilterVisibleMenuItemsForCustomerAsync(List<CafeMenuItem> items, string? outletId)
    {
        if (items == null || items.Count == 0)
        {
            return new List<CafeMenuItem>();
        }

        var categories = await _mongo.GetCategoriesAsync(outletId);
        var hiddenCategoryIds = categories
            .Where(c => !IsVisibleToCustomers(c.IsVisibleToCustomers))
            .Select(c => c.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var subCategories = await _mongo.GetSubCategoriesAsync(outletId);
        var hiddenSubCategoryIds = subCategories
            .Where(sc => !IsVisibleToCustomers(sc.IsVisibleToCustomers))
            .Select(sc => sc.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return items.Where(item =>
                IsVisibleToCustomers(item.IsVisibleToCustomers)
                && (string.IsNullOrWhiteSpace(item.CategoryId) || !hiddenCategoryIds.Contains(item.CategoryId))
                && (string.IsNullOrWhiteSpace(item.SubCategoryId) || !hiddenSubCategoryIds.Contains(item.SubCategoryId)))
            .ToList();
    }

    /// <summary>
    /// Creates a new menu item (Admin only)
    /// </summary>
    /// <param name="req">HTTP request with menu item data</param>
    /// <returns>Created menu item with ID</returns>
    /// <response code="201">Menu item successfully created</response>
    /// <response code="400">Invalid menu item data</response>
    /// <response code="401">User not authenticated</response>
    /// <response code="403">User not authorized (admin role required)</response>
    // POST: Create new menu item (Admin only)
    [Function("CreateMenuItem")]
    [OpenApiOperation(operationId: "CreateMenuItem", tags: new[] { "Menu" }, Summary = "Create a new menu item", Description = "Creates a new menu item (Admin only)")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody(contentType: "application/json", bodyType: typeof(CafeMenuItem), Required = true, Description = "Menu item details")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.Created, contentType: "application/json", bodyType: typeof(CafeMenuItem), Description = "Menu item successfully created")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.BadRequest, Description = "Invalid menu item data")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Forbidden, Description = "User not authorized")]
    public async Task<HttpResponseData> CreateMenuItem([HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "menu")] HttpRequestData req)
    {
        try
        {
            // Validate admin authorization
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (item, validationError) = await ValidationHelper.ValidateBody<CafeMenuItem>(req);
            if (validationError != null) return validationError;

            if (item.CafePrice.HasValue)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Publish Cafe Price through the pricing draft workflow." });
                return badRequest;
            }

            // Get or validate outlet ID
            var (hasAccess, outletId, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo);
            if (!hasAccess)
            {
                var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                await forbidden.WriteAsJsonAsync(new { error = accessError });
                return forbidden;
            }
            
            // Set the outlet ID if not provided
            if (string.IsNullOrEmpty(item.OutletId))
            {
                item.OutletId = outletId!;
            }

            if (item.WebPrice <= 0)
            {
                item.WebPrice = item.ShopSellingPrice;
            }

            // Validate CategoryId exists
            if (!string.IsNullOrEmpty(item.CategoryId))
            {
                var category = await _mongo.GetCategoryAsync(item.CategoryId);
                if (category == null)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"Category with ID {item.CategoryId} not found" });
                    return badRequest;
                }
            }

            // Validate SubCategoryId exists and belongs to the specified Category
            if (!string.IsNullOrEmpty(item.SubCategoryId))
            {
                var subCategory = await _mongo.GetSubCategoryAsync(item.SubCategoryId);
                if (subCategory == null)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"SubCategory with ID {item.SubCategoryId} not found" });
                    return badRequest;
                }

                // Verify SubCategory belongs to the specified Category
                if (!string.IsNullOrEmpty(item.CategoryId) && subCategory.CategoryId != item.CategoryId)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"SubCategory {item.SubCategoryId} does not belong to Category {item.CategoryId}" });
                    return badRequest;
                }
            }

            var created = await _mongo.CreateMenuItemAsync(item);
            var res = req.CreateResponse(HttpStatusCode.Created);
            await res.WriteAsJsonAsync(new { success = true, data = created });
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error creating menu item");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    // PUT: Update menu item (Admin only)
    [Function("UpdateMenuItem")]
    [OpenApiOperation(operationId: "UpdateMenuItem", tags: new[] { "Menu" }, Summary = "Update menu item", Description = "Updates an existing menu item (Admin only)")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "id", In = ParameterLocation.Path, Required = true, Type = typeof(string), Description = "Menu item ID")]
    [OpenApiRequestBody(contentType: "application/json", bodyType: typeof(CafeMenuItem), Required = true, Description = "Updated menu item details")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(CafeMenuItem), Description = "Successfully updated menu item")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.NotFound, Description = "Menu item not found")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Forbidden, Description = "User not authorized")]
    public async Task<HttpResponseData> UpdateMenuItem([HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "menu/{id}")] HttpRequestData req, string id)
    {
        try
        {
            // Validate admin authorization
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (item, validationError) = await ValidationHelper.ValidateBody<CafeMenuItem>(req);
            if (validationError != null) return validationError;

            // Ensure outlet ID is set
            if (string.IsNullOrEmpty(item.OutletId))
            {
                // Get outlet ID from request
                var (hasAccess, outletId, accessError) = await OutletHelper.ValidateOutletAccess(req, _auth, _mongo);
                if (!hasAccess)
                {
                    var forbidden = req.CreateResponse(HttpStatusCode.Forbidden);
                    await forbidden.WriteAsJsonAsync(new { error = accessError });
                    return forbidden;
                }
                item.OutletId = outletId!;
            }

            if (item.WebPrice <= 0)
            {
                item.WebPrice = item.ShopSellingPrice;
            }

            var existing = await _mongo.GetMenuItemAsync(id, item.OutletId);
            if (existing?.CafePrice is decimal cafePrice &&
                (item.ShopSellingPrice != cafePrice || item.WebPrice != cafePrice ||
                 item.DineInPrice != cafePrice || item.OnlinePrice != cafePrice))
            {
                var conflict = req.CreateResponse(HttpStatusCode.Conflict);
                await conflict.WriteAsJsonAsync(new { error = "Change this item's prices using the recipe pricing draft and publish workflow." });
                return conflict;
            }

            // Validate CategoryId exists
            if (!string.IsNullOrEmpty(item.CategoryId))
            {
                var category = await _mongo.GetCategoryAsync(item.CategoryId);
                if (category == null)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"Category with ID {item.CategoryId} not found" });
                    return badRequest;
                }
            }

            // Validate SubCategoryId exists and belongs to the specified Category
            if (!string.IsNullOrEmpty(item.SubCategoryId))
            {
                var subCategory = await _mongo.GetSubCategoryAsync(item.SubCategoryId);
                if (subCategory == null)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"SubCategory with ID {item.SubCategoryId} not found" });
                    return badRequest;
                }

                // Verify SubCategory belongs to the specified Category
                if (!string.IsNullOrEmpty(item.CategoryId) && subCategory.CategoryId != item.CategoryId)
                {
                    var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                    await badRequest.WriteAsJsonAsync(new { error = $"SubCategory {item.SubCategoryId} does not belong to Category {item.CategoryId}" });
                    return badRequest;
                }
            }

            item.Id = id;
            var success = await _mongo.UpdateMenuItemAsync(id, item);
            
            if (!success)
            {
                var failed = req.CreateResponse(existing == null ? HttpStatusCode.NotFound : HttpStatusCode.Conflict);
                await failed.WriteAsJsonAsync(new { error = existing == null ? "Menu item not found" : "Menu pricing changed. Reload and review before editing." });
                return failed;
            }

            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(item);
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error updating menu item {Id}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    // PATCH: Toggle menu item availability (Admin only)
    [Function("ToggleMenuItemAvailability")]
    [OpenApiOperation(operationId: "ToggleMenuItemAvailability", tags: new[] { "Menu" }, Summary = "Toggle menu item availability", Description = "Toggles the availability status of a menu item")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "id", In = ParameterLocation.Path, Required = true, Type = typeof(string), Description = "Menu item ID")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(CafeMenuItem), Description = "Successfully toggled availability")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.NotFound, Description = "Menu item not found")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    public async Task<HttpResponseData> ToggleMenuItemAvailability(
        [HttpTrigger(AuthorizationLevel.Anonymous, "patch", Route = "menu/{id}/toggle-availability")] HttpRequestData req, 
        string id)
    {
        try
        {
            // Validate admin authorization
            var (isAuthorized, _, _, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var success = await _mongo.ToggleMenuItemAvailabilityAsync(id);
            
            if (!success)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Menu item not found" });
                return notFound;
            }

            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(new { success = true, message = "Availability toggled successfully" });
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error toggling availability for menu item {Id}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    /// <summary>
    /// Deletes a menu item (Admin only)
    /// </summary>
    /// <param name="req">HTTP request</param>
    /// <param name="id">The menu item ID to delete</param>
    /// <returns>Success message</returns>
    /// <response code="200">Menu item successfully deleted</response>
    /// <response code="404">Menu item not found</response>
    /// <response code="401">User not authenticated</response>
    /// <response code="403">User not authorized (admin role required)</response>
    [Function("DeleteMenuItem")]
    [OpenApiOperation(operationId: "DeleteMenuItem", tags: new[] { "Menu" }, Summary = "Delete a menu item", Description = "Deletes a menu item (Admin only)")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiParameter(name: "id", In = ParameterLocation.Path, Required = true, Type = typeof(string), Description = "Menu item ID")]
    [OpenApiResponseWithBody(statusCode: HttpStatusCode.OK, contentType: "application/json", bodyType: typeof(object), Description = "Menu item successfully deleted")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.NotFound, Description = "Menu item not found")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Unauthorized, Description = "User not authenticated")]
    [OpenApiResponseWithoutBody(statusCode: HttpStatusCode.Forbidden, Description = "User not authorized")]
    public async Task<HttpResponseData> DeleteMenuItem([HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "menu/{id}")] HttpRequestData req, string id)
    {
        try
        {
            // Validate admin authorization
            var (isAuthorized, _, username, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var success = await _mongo.DeleteMenuItemAsync(id);
            
            if (!success)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { error = "Menu item not found" });
                return notFound;
            }

            _log.LogInformation("Menu item deleted - ID: {Id}, User: {User}", id, username);
            
            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(new { success = true, message = "Menu item deleted successfully" });
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error deleting menu item {Id}", id);
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    /// <summary>
    /// Copy menu item data (recipe, price forecast, future prices, oil usage, ingredients) from one outlet to another
    /// </summary>
    /// <param name="req">HTTP request with menuItemName, sourceOutletId, targetOutletId</param>
    /// <returns>Success message with copied data details</returns>
    /// <response code="200">Successfully copied menu item data</response>
    /// <response code="404">Source menu item not found</response>
    /// <response code="400">Invalid request parameters</response>
    [Function("CopyMenuItemFromOutlet")]
    public async Task<HttpResponseData> CopyMenuItemFromOutlet(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "menu/copy-from-outlet")] HttpRequestData req)
    {
        try
        {
            // Validate admin authorization
            var (isAuthorized, userId, username, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            var (body, validationError) = await ValidationHelper.ValidateBody<CopyMenuItemRequest>(req);
            if (validationError != null) return validationError;

            if (body.SourceOutletId == body.TargetOutletId)
            {
                var badRequest = req.CreateResponse(HttpStatusCode.BadRequest);
                await badRequest.WriteAsJsonAsync(new { error = "Source and target outlets cannot be the same" });
                return badRequest;
            }

            var copiedData = new CopyMenuItemResponse
            {
                MenuItemName = body.MenuItemName,
                SourceOutletId = body.SourceOutletId,
                TargetOutletId = body.TargetOutletId
            };

            // Copy Recipe
            var copiedRecipe = await _mongo.CopyRecipeFromOutletAsync(body.MenuItemName, body.SourceOutletId, body.TargetOutletId);
            copiedData.RecipeCopied = copiedRecipe != null;
            if (copiedRecipe != null)
            {
                copiedData.CopiedRecipeId = copiedRecipe.Id;
                _log.LogInformation("Recipe copied for {MenuItemName} from {SourceOutlet} to {TargetOutlet} by {User}", 
                    body.MenuItemName, body.SourceOutletId, body.TargetOutletId, username);
            }

            // Copy Price Forecast
            var copiedForecast = await _mongo.CopyPriceForecastFromOutletAsync(body.MenuItemName, body.SourceOutletId, body.TargetOutletId);
            copiedData.PriceForecastCopied = copiedForecast != null;
            if (copiedForecast != null)
            {
                copiedData.CopiedForecastId = copiedForecast.Id;
                _log.LogInformation("Price forecast copied for {MenuItemName} from {SourceOutlet} to {TargetOutlet} by {User}", 
                    body.MenuItemName, body.SourceOutletId, body.TargetOutletId, username);
            }

            // Update future prices in target outlet's menu item if available
            if (copiedForecast != null && !string.IsNullOrEmpty(copiedForecast.MenuItemId))
            {
                var targetMenuItem = await _mongo.GetMenuItemsByNameAndOutletAsync(body.MenuItemName, body.TargetOutletId);
                if (targetMenuItem != null)
                {
                    await _mongo.UpdateMenuItemFuturePricesAsync(targetMenuItem.Id, 
                        copiedForecast.FutureShopPrice, 
                        copiedForecast.FutureOnlinePrice,
                        copiedForecast.FutureWebPrice);
                    copiedData.FuturePricesUpdated = true;
                }
            }

            if (!copiedData.RecipeCopied && !copiedData.PriceForecastCopied)
            {
                var notFound = req.CreateResponse(HttpStatusCode.NotFound);
                await notFound.WriteAsJsonAsync(new { 
                    error = $"No recipe or price forecast found for menu item '{body.MenuItemName}' in source outlet",
                    menuItemName = body.MenuItemName,
                    sourceOutletId = body.SourceOutletId
                });
                return notFound;
            }

            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(new { 
                success = true,
                message = "Menu item data copied successfully",
                data = copiedData
            });
            
            // Log audit trail
            _log.LogInformation("Menu item data copied - Action: {Action}, User: {User}, MenuItem: {MenuItem}, From: {Source}, To: {Target}, RecipeCopied: {RecipeCopied}, ForecastCopied: {ForecastCopied}",
                "CopyMenuItemFromOutlet", username, body.MenuItemName, body.SourceOutletId, body.TargetOutletId, 
                copiedData.RecipeCopied, copiedData.PriceForecastCopied);

            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error copying menu item data");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    /// <summary>
    /// Harmonize categories, subcategories, and menu items across all outlets using a source outlet.
    /// This ensures menu structure consistency for the same items in different outlets.
    /// </summary>
    [Function("HarmonizeMenuAcrossOutlets")]
    public async Task<HttpResponseData> HarmonizeMenuAcrossOutlets(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "menu/harmonize-outlets")] HttpRequestData req)
    {
        try
        {
            var (isAuthorized, _, username, errorResponse) = await AuthorizationHelper.ValidateAdminRole(req, _auth);
            if (!isAuthorized) return errorResponse!;

            MenuOutletHarmonizeRequest body;
            try
            {
                body = await req.ReadFromJsonAsync<MenuOutletHarmonizeRequest>() ?? new MenuOutletHarmonizeRequest();
            }
            catch
            {
                body = new MenuOutletHarmonizeRequest();
            }

            var syncResult = await _mongo.HarmonizeMenuAcrossOutletsAsync(
                body.SourceOutletId,
                body.IncludeInactiveOutlets,
                body.DisableExtraItemsNotInSource,
                body.TargetOutletIds
            );

            _log.LogInformation(
                "Menu harmonization completed by {User}. SourceOutlet={SourceOutletId}, OutletsProcessed={OutletsProcessed}, Created={Created}, Updated={Updated}, Disabled={Disabled}",
                username,
                syncResult.SourceOutletId,
                syncResult.OutletsProcessed,
                syncResult.TotalMenuItemsCreated,
                syncResult.TotalMenuItemsUpdated,
                syncResult.TotalExtraMenuItemsDisabled
            );

            var res = req.CreateResponse(HttpStatusCode.OK);
            await res.WriteAsJsonAsync(new
            {
                success = true,
                message = "Menu harmonization across outlets completed successfully.",
                data = syncResult
            });
            return res;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error harmonizing menu across outlets");
            var res = req.CreateResponse(HttpStatusCode.InternalServerError);
            await res.WriteAsJsonAsync(new { error = "An internal error occurred" });
            return res;
        }
    }

    private static string BuildMenuImageBaseUrl()
    {
        var cdnBase = Environment.GetEnvironmentVariable("Blob__CdnBaseUrl");
        if (!string.IsNullOrWhiteSpace(cdnBase))
        {
            return $"{cdnBase.TrimEnd('/')}/menu-images";
        }

        var connectionString = Environment.GetEnvironmentVariable("Blob__ConnectionString") ?? string.Empty;
        if (connectionString.Contains("UseDevelopmentStorage=true", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var accountName = connectionString
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .FirstOrDefault(pair => pair.Length == 2 && pair[0].Trim().Equals("AccountName", StringComparison.OrdinalIgnoreCase))?[1]
            ?.Trim();

        return string.IsNullOrWhiteSpace(accountName)
            ? string.Empty
            : $"https://{accountName}.blob.core.windows.net/menu-images";
    }

    private void NormalizeMenuImageUrls(IEnumerable<CafeMenuItem> items)
    {
        foreach (var item in items)
        {
            NormalizeMenuImageUrl(item);
        }
    }

    private void NormalizeMenuImageUrl(CafeMenuItem item)
    {
        item.ImageUrl = NormalizeLegacyMenuImageUrl(item.ImageUrl);
        item.ImageThumbnailUrl = NormalizeLegacyMenuImageUrl(item.ImageThumbnailUrl);
    }

    private string NormalizeLegacyMenuImageUrl(string? sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(sourceUrl) || string.IsNullOrWhiteSpace(_menuImageBaseUrl))
        {
            return sourceUrl ?? string.Empty;
        }

        if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var parsed))
        {
            return sourceUrl;
        }

        var host = parsed.Host.ToLowerInvariant();
        if (host != "127.0.0.1" && host != "localhost")
        {
            return sourceUrl;
        }

        var marker = "/menu-images/";
        var absolutePath = parsed.AbsolutePath;
        var markerIndex = absolutePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return sourceUrl;
        }

        var blobPath = absolutePath[(markerIndex + marker.Length)..].TrimStart('/');
        return string.IsNullOrWhiteSpace(blobPath)
            ? sourceUrl
            : $"{_menuImageBaseUrl}/{blobPath}";
    }
}

public class CopyMenuItemRequest
{
    public string MenuItemName { get; set; } = string.Empty;
    public string SourceOutletId { get; set; } = string.Empty;
    public string TargetOutletId { get; set; } = string.Empty;
}

public class CopyMenuItemResponse
{
    public string MenuItemName { get; set; } = string.Empty;
    public string SourceOutletId { get; set; } = string.Empty;
    public string TargetOutletId { get; set; } = string.Empty;
    public bool RecipeCopied { get; set; }
    public string? CopiedRecipeId { get; set; }
    public bool PriceForecastCopied { get; set; }
    public string? CopiedForecastId { get; set; }
    public bool FuturePricesUpdated { get; set; }
}

public class MenuOutletHarmonizeRequest
{
    public string? SourceOutletId { get; set; }
    public bool IncludeInactiveOutlets { get; set; } = false;
    public bool DisableExtraItemsNotInSource { get; set; } = false;
    public List<string>? TargetOutletIds { get; set; }
}
