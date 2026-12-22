using MongoDB.Driver;
using MongoDB.Bson;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Caching.Memory;

namespace Cafe.Api.Services;

public partial class MongoService : IMenuRepository, IUserRepository, IOrderRepository, ILoyaltyRepository, IOfferRepository, IFinanceRepository, IPricingRepository, INotificationRepository, IOutletRepository
{
    private readonly ILogger<MongoService> _logger;
    private readonly IMemoryCache _cache;
    private readonly IMongoClient _client;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeZoneInfo IstTimeZone = TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
    private static readonly TimeSpan IstOffset = TimeSpan.FromMinutes(330);
    
    // Helper method to get current IST time
    public static DateTime GetIstNow()
    {
        return TimeZoneInfo.ConvertTime(DateTimeOffset.Now, IstTimeZone).DateTime;
    }

    public static DateTime GetUtcNow()
    {
        return DateTime.UtcNow;
    }
    
    // Helper method to convert a source timestamp to IST
    public static DateTime ConvertToIst(DateTime sourceDateTime)
    {
        return TimeZoneInfo.ConvertTimeFromUtc(sourceDateTime, IstTimeZone);
    }
    
    // Helper method to convert IST to UTC for storage
    public static DateTime ConvertToUtc(DateTime istDateTime)
    {
        return DateTime.SpecifyKind(istDateTime - IstOffset, DateTimeKind.Unspecified);
    }

    // Get storage-time range for a given IST calendar day [start, end)
    private static (DateTime rangeStart, DateTime rangeEnd) GetStorageRangeForIstDay(DateTime istDate)
    {
        var istStart = new DateTime(istDate.Year, istDate.Month, istDate.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var rangeStart = istStart - IstOffset;
        var rangeEnd = rangeStart.AddDays(1);
        return (rangeStart, rangeEnd);
    }

    // Normalize incoming dates (including UTC/offset values) to an IST calendar day at 00:00.
    private static DateTime NormalizeToIstCalendarDate(DateTime date)
    {
        var istDateTime = date.Kind switch
        {
            DateTimeKind.Local => TimeZoneInfo.ConvertTime(date, IstTimeZone),
            DateTimeKind.Unspecified => date,
            _ => ConvertToIst(date)
        };

        return new DateTime(istDateTime.Year, istDateTime.Month, istDateTime.Day, 0, 0, 0, DateTimeKind.Unspecified);
    }

    private readonly IMongoCollection<CafeMenuItem> _menu;
    private readonly IMongoCollection<MenuCategory> _categories;
    private readonly IMongoCollection<MenuSubCategory> _subCategories;
    private readonly IMongoCollection<User> _users;
    private readonly IMongoCollection<Order> _orders;
    private readonly IMongoCollection<LoyaltyAccount> _loyaltyAccounts;
    private readonly IMongoCollection<LoyaltyTierRule> _loyaltyTierRules;
    private readonly IMongoCollection<ReferralRewardConfig> _referralRewardConfigs;
    private readonly IMongoCollection<Reward> _rewards;
    private readonly IMongoCollection<PointsTransaction> _transactions;
    private readonly IMongoCollection<Offer> _offers;
    private readonly IMongoCollection<Sales> _sales;
    private readonly IMongoCollection<Expense> _expenses;
    private readonly IMongoCollection<SalesItemType> _salesItemTypes;
    private readonly IMongoCollection<OfflineExpenseType> _offlineExpenseTypes;
    private readonly IMongoCollection<OnlineExpenseType> _onlineExpenseTypes;
    private readonly IMongoCollection<PasswordResetToken> _passwordResetTokens;
    private readonly IMongoCollection<DailyCashReconciliation> _cashReconciliations;
    private readonly IMongoCollection<OnlineSale> _onlineSales;
    private readonly IMongoCollection<ZomatoSalesPayoutInsightRecord> _zomatoSalesPayoutInsightRecords;
    private readonly IMongoCollection<OwnlyReportRecord> _ownlyReportRecords;
    private readonly IMongoCollection<SwiggyReportRecord> _swiggyReportRecords;
    private readonly IMongoCollection<OperationalExpense> _operationalExpenses;
    private readonly IMongoCollection<PlatformCharge> _platformCharges;
    private readonly IMongoCollection<PriceForecast> _priceForecasts;
    private readonly IMongoCollection<DiscountCoupon> _discountCoupons;
    private readonly IMongoCollection<Ingredient> _ingredients;
    private readonly IMongoCollection<MenuItemRecipe> _recipes;
    private readonly IMongoCollection<RecipeSettings> _recipeSettings;
    private readonly IMongoCollection<IngredientPriceHistory> _priceHistory;
    private readonly IMongoCollection<PriceUpdateSettings> _priceSettings;
    private readonly IMongoCollection<Inventory> _inventory;
    private readonly IMongoCollection<InventoryCategory> _inventoryCategories;
    private readonly IMongoCollection<InventoryTransaction> _inventoryTransactions;
    private readonly IMongoCollection<StockAlert> _stockAlerts;
    private readonly IMongoCollection<OverheadCost> _overheadCosts;
    private readonly IMongoCollection<FrozenItem> _frozenItems;
    private readonly IMongoCollection<Outlet> _outlets;
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<BonusConfiguration> _bonusConfigurations;
    private readonly IMongoCollection<StaffPerformanceRecord> _staffPerformanceRecords;
    private readonly IMongoCollection<DailyPerformanceEntry> _dailyPerformanceEntries;
    private readonly IMongoCollection<AppNotification> _notifications;
    private readonly IMongoCollection<ExternalOrderClaim> _externalClaims;
    private readonly IMongoCollection<CustomerReview> _customerReviews;
    private readonly IMongoCollection<OrderIssue> _orderIssues;
    private readonly IMongoCollection<DeliveryZone> _deliveryZones;
    private readonly IMongoCollection<TableReservation> _tableReservations;
    private readonly IMongoCollection<WastageRecord> _wastageRecords;
    private readonly IMongoCollection<Attendance> _attendance;
    private readonly IMongoCollection<LeaveRequest> _leaveRequests;
    private readonly IMongoCollection<ComboMeal> _comboMeals;
    private readonly IMongoCollection<HappyHourRule> _happyHourRules;
    private readonly IMongoCollection<PurchaseOrder> _purchaseOrders;
    private readonly IMongoCollection<SubscriptionPlan> _subscriptionPlans;
    private readonly IMongoCollection<SubscriptionMenuSet> _subscriptionMenuSets;
    private readonly IMongoCollection<CustomerSubscription> _customerSubscriptions;
    private readonly IMongoCollection<DeliveryPartner> _deliveryPartners;
    private readonly IMongoCollection<DeliveryShift> _deliveryShifts;
    private readonly IMongoCollection<PartnerTripLog> _partnerTripLogs;
    private readonly IMongoCollection<FuelPriceDaily> _fuelPriceDaily;
    private readonly IMongoCollection<CODCollectionLog> _codCollectionLogs;
    private readonly IMongoCollection<DeliveryPartnerReview> _deliveryPartnerReviews;
    private readonly IMongoCollection<ParcelDeliveryTask> _parcelDeliveryTasks;
    private readonly IMongoCollection<PartnerPayoutLedger> _partnerPayoutLedgers;
    private readonly IMongoCollection<ManagerOpsAuditEntry> _managerOpsAuditEntries;
    private readonly IMongoCollection<KitchenVoiceStockRequest> _kitchenVoiceStockRequests;
    private readonly IMongoCollection<CustomerSegment> _customerSegments;
    private readonly IMongoCollection<HomeContentConfig> _homeContentConfigs;
    private readonly IMongoCollection<DineInSession> _dineInSessions;
    private readonly object _tierRulesLock = new();
    private List<LoyaltyTierRule>? _tierRulesCache;
    private readonly object _referralConfigLock = new();
    private ReferralRewardConfig? _referralConfigCache;
    
    private readonly IMongoDatabase _database; // Store database reference for partial classes
    
    // Public properties to expose MongoDB primitives for dependency injection
    public IMongoDatabase Database => _database;
    public IMongoClient Client => _client;

    // Projections for list queries � exclude heavy/sensitive fields not needed in list views
    private static readonly ProjectionDefinition<User> _userListProjection =
        Builders<User>.Projection.Exclude(u => u.PasswordHash);
    private static readonly ProjectionDefinition<Staff> _staffListProjection =
        Builders<Staff>.Projection.Exclude(s => s.Documents);
    private static readonly ProjectionDefinition<Order> _orderListProjection =
        Builders<Order>.Projection.Exclude(o => o.RazorpaySignature);
    private static readonly ProjectionDefinition<OnlineSale> _onlineSaleListProjection =
        Builders<OnlineSale>.Projection
            .Exclude(s => s.Instructions)
            .Exclude(s => s.Review)
            .Exclude(s => s.Complain);
    
    public MongoService(IConfiguration config, ILogger<MongoService> logger, IMemoryCache cache)
    {
        _logger = logger;
        _cache = cache;
        // Azure Functions loads from local.settings.json Values section as environment variables
        var cs = Environment.GetEnvironmentVariable("Mongo__ConnectionString");
        var dbName = Environment.GetEnvironmentVariable("Mongo__Database");
        
        if (string.IsNullOrEmpty(cs))
        {
            throw new InvalidOperationException("MongoDB connection string not found in environment variables. Please check local.settings.json");
        }
        
        if (string.IsNullOrEmpty(dbName))
        {
            throw new InvalidOperationException("MongoDB database name not found in environment variables. Please check local.settings.json");
        }
        
        // Configure MongoDB connection pool settings
        var settings = MongoClientSettings.FromConnectionString(cs);
        
        // Pool sizing � configurable via environment variables for per-environment tuning
        settings.MaxConnectionPoolSize = int.TryParse(
            Environment.GetEnvironmentVariable("Mongo__MaxPoolSize"), out var maxPool) ? maxPool : 100;
        settings.MinConnectionPoolSize = int.TryParse(
            Environment.GetEnvironmentVariable("Mongo__MinPoolSize"), out var minPool) ? minPool : 5;
        
        // Timeouts � fail fast on connection issues; prevent pool exhaustion queueing
        settings.ConnectTimeout = TimeSpan.FromSeconds(10);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
        settings.SocketTimeout = TimeSpan.FromSeconds(30);
        settings.MaxConnectionIdleTime = TimeSpan.FromMinutes(2);
        settings.WaitQueueTimeout = TimeSpan.FromSeconds(10);
        
        _client = new MongoClient(settings);
        _database = _client.GetDatabase(dbName); // Store database reference
        var db = _database;
        _menu = db.GetCollection<CafeMenuItem>("CafeMenu");
        _categories = db.GetCollection<MenuCategory>("MenuCategory");
        _subCategories = db.GetCollection<MenuSubCategory>("MenuSubCategory");
        _users = db.GetCollection<User>("Users");
        _orders = db.GetCollection<Order>("Orders");
        _loyaltyAccounts = db.GetCollection<LoyaltyAccount>("LoyaltyAccounts");
        _loyaltyTierRules = db.GetCollection<LoyaltyTierRule>("LoyaltyTierRules");
        _referralRewardConfigs = db.GetCollection<ReferralRewardConfig>("LoyaltyReferralConfig");
        _rewards = db.GetCollection<Reward>("Rewards");
        _transactions = db.GetCollection<PointsTransaction>("PointsTransactions");
        _offers = db.GetCollection<Offer>("Offers");
        _sales = db.GetCollection<Sales>("Sales");
        _expenses = db.GetCollection<Expense>("Expenses");
        _salesItemTypes = db.GetCollection<SalesItemType>("SalesItemTypes");
        _offlineExpenseTypes = db.GetCollection<OfflineExpenseType>("OfflineExpenseTypes");
        _onlineExpenseTypes = db.GetCollection<OnlineExpenseType>("OnlineExpenseTypes");
        _passwordResetTokens = db.GetCollection<PasswordResetToken>("PasswordResetTokens");
        _cashReconciliations = db.GetCollection<DailyCashReconciliation>("CashReconciliations");
        _onlineSales = db.GetCollection<OnlineSale>("OnlineSales");
        _zomatoSalesPayoutInsightRecords = db.GetCollection<ZomatoSalesPayoutInsightRecord>("ZomatoSalesPayoutInsightRecords");
        _ownlyReportRecords = db.GetCollection<OwnlyReportRecord>("OwnlyReportRecords");
        _swiggyReportRecords = db.GetCollection<SwiggyReportRecord>("SwiggyReportRecords");
        _operationalExpenses = db.GetCollection<OperationalExpense>("OperationalExpenses");
        _platformCharges = db.GetCollection<PlatformCharge>("PlatformCharges");
        _priceForecasts = db.GetCollection<PriceForecast>("PriceForecasts");
        _discountCoupons = db.GetCollection<DiscountCoupon>("DiscountCoupons");
        _ingredients = db.GetCollection<Ingredient>("Ingredients");
        _recipes = db.GetCollection<MenuItemRecipe>("Recipes");
        _priceHistory = db.GetCollection<IngredientPriceHistory>("IngredientPriceHistory");
        _priceSettings = db.GetCollection<PriceUpdateSettings>("PriceUpdateSettings");
        _recipeSettings = db.GetCollection<RecipeSettings>("RecipeSettings");
        _inventory = db.GetCollection<Inventory>("Inventory");
        _inventoryCategories = db.GetCollection<InventoryCategory>("InventoryCategories");
        _inventoryTransactions = db.GetCollection<InventoryTransaction>("InventoryTransactions");
        _stockAlerts = db.GetCollection<StockAlert>("StockAlerts");
        _overheadCosts = db.GetCollection<OverheadCost>("OverheadCosts");
        _frozenItems = db.GetCollection<FrozenItem>("FrozenItems");
        _outlets = db.GetCollection<Outlet>("Outlets");
        _staff = db.GetCollection<Staff>("Staff");
        _bonusConfigurations = db.GetCollection<BonusConfiguration>("BonusConfigurations");
        _staffPerformanceRecords = db.GetCollection<StaffPerformanceRecord>("StaffPerformanceRecords");
        _dailyPerformanceEntries = db.GetCollection<DailyPerformanceEntry>("DailyPerformanceEntries");
        _notifications = db.GetCollection<AppNotification>("Notifications");
        _externalClaims = db.GetCollection<ExternalOrderClaim>("ExternalOrderClaims");
        _customerReviews = db.GetCollection<CustomerReview>("CustomerReviews");
        _orderIssues = db.GetCollection<OrderIssue>("OrderIssues");
        _deliveryZones = db.GetCollection<DeliveryZone>("DeliveryZones");
        _tableReservations = db.GetCollection<TableReservation>("TableReservations");
        _wastageRecords = db.GetCollection<WastageRecord>("WastageRecords");
        _attendance = db.GetCollection<Attendance>("Attendance");
        _leaveRequests = db.GetCollection<LeaveRequest>("LeaveRequests");
        _comboMeals = db.GetCollection<ComboMeal>("ComboMeals");
        _happyHourRules = db.GetCollection<HappyHourRule>("HappyHourRules");
        _purchaseOrders = db.GetCollection<PurchaseOrder>("PurchaseOrders");
        _subscriptionPlans = db.GetCollection<SubscriptionPlan>("SubscriptionPlans");
        _subscriptionMenuSets = db.GetCollection<SubscriptionMenuSet>("SubscriptionMenuSets");
        _customerSubscriptions = db.GetCollection<CustomerSubscription>("CustomerSubscriptions");
        _deliveryPartners = db.GetCollection<DeliveryPartner>("DeliveryPartners");
        _deliveryShifts = db.GetCollection<DeliveryShift>("DeliveryShifts");
        _partnerTripLogs = db.GetCollection<PartnerTripLog>("PartnerTripLogs");
        _fuelPriceDaily = db.GetCollection<FuelPriceDaily>("FuelPriceDaily");
        _codCollectionLogs = db.GetCollection<CODCollectionLog>("CODCollectionLogs");
        _deliveryPartnerReviews = db.GetCollection<DeliveryPartnerReview>("DeliveryPartnerReviews");
        _parcelDeliveryTasks = db.GetCollection<ParcelDeliveryTask>("ParcelDeliveryTasks");
        _partnerPayoutLedgers = db.GetCollection<PartnerPayoutLedger>("PartnerPayoutLedgers");
        _managerOpsAuditEntries = db.GetCollection<ManagerOpsAuditEntry>("ManagerOpsAuditEntries");
        _kitchenVoiceStockRequests = db.GetCollection<KitchenVoiceStockRequest>("KitchenVoiceStockRequests");
        _customerSegments = db.GetCollection<CustomerSegment>("CustomerSegments");
        _homeContentConfigs = db.GetCollection<HomeContentConfig>("HomeContentConfigs");
        _dineInSessions = db.GetCollection<DineInSession>("DineInSessions");
    }

    /// <summary>
    /// Async initialization method called by MongoInitializationService at startup.
    /// Replaces the previous blocking .Wait() calls that caused thread starvation.
    /// </summary>
    public async Task InitializeAsync()
    {
        try
        {
            await EnsureDefaultAdminAsync();
            _logger.LogInformation("Default admin user check completed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ensuring default admin");
        }

        try
        {
            await EnsureIndexesAsync();
            _logger.LogInformation("Database indexes check completed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ensuring indexes");
        }

        try
        {
            await EnsureDefaultRewardsAsync();
            _logger.LogInformation("Default rewards check completed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ensuring default rewards");
        }

        try
        {
            await InitializeDefaultOverheadCostsAsync();
            _logger.LogInformation("Default overhead costs check completed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ensuring default overhead costs");
        }

        try
        {
            await EnsureDefaultOutletAsync();
            _logger.LogInformation("Default outlet check completed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ensuring default outlet");
        }
    }

    #region CafeMenuItem Operations

    // Helper: Get latest active forecast per MenuItemId using MongoDB aggregation ($sort + $group + $first)
    private async Task PopulateFuturePricesAsync(List<CafeMenuItem> menuItems)
    {
        if (menuItems.Count == 0) return;

        var menuItemIds = menuItems
            .Where(m => !string.IsNullOrEmpty(m.Id) && MongoDB.Bson.ObjectId.TryParse(m.Id, out _))
            .Select(m => m.Id!)
            .ToList();
        if (menuItemIds.Count == 0) return;

        var forecastsFilter = Builders<PriceForecast>.Filter.And(
            Builders<PriceForecast>.Filter.In(p => p.MenuItemId, menuItemIds),
            Builders<PriceForecast>.Filter.Eq(p => p.IsFinalized, false)
        );

        // MongoDB aggregation: $match ? $sort ? $group (get latest per MenuItemId)
        var groupStage = new BsonDocument("$group", new BsonDocument
        {
            { "_id", "$MenuItemId" },
            { "FutureShopPrice", new BsonDocument("$first", "$FutureShopPrice") },
            { "FutureOnlinePrice", new BsonDocument("$first", "$FutureOnlinePrice") },
            { "FutureWebPrice", new BsonDocument("$first", "$FutureWebPrice") }
        });

        var results = await _priceForecasts.Aggregate()
            .Match(forecastsFilter)
            .SortByDescending(f => f.CreatedDate)
            .AppendStage<BsonDocument>(groupStage)
            .ToListAsync();

        // Safely convert BsonNull ? null; only non-null values override the item's stored prices
        static decimal? SafeDecimal(BsonDocument doc, string field)
        {
            var v = doc.GetValue(field, BsonNull.Value);
            return v == BsonNull.Value || v.BsonType == BsonType.Null ? null : v.ToDecimal();
        }

        var latestForecasts = results.ToDictionary(
            r => r["_id"].ToString()!,
            r => new
            {
                FutureShopPrice = SafeDecimal(r, "FutureShopPrice"),
                FutureOnlinePrice = SafeDecimal(r, "FutureOnlinePrice"),
                FutureWebPrice = SafeDecimal(r, "FutureWebPrice")
            }
        );

        foreach (var item in menuItems)
        {
            if (item.CafePrice.HasValue) continue;
            if (!string.IsNullOrEmpty(item.Id) && latestForecasts.TryGetValue(item.Id, out var forecast))
            {
                // Only override the stored value when the forecast actually has a non-zero future price
                if (forecast.FutureShopPrice.HasValue && forecast.FutureShopPrice.Value > 0)
                    item.FutureShopPrice = forecast.FutureShopPrice;
                if (forecast.FutureOnlinePrice.HasValue && forecast.FutureOnlinePrice.Value > 0)
                    item.FutureOnlinePrice = forecast.FutureOnlinePrice;
                if (forecast.FutureWebPrice.HasValue && forecast.FutureWebPrice.Value > 0)
                    item.FutureWebPrice = forecast.FutureWebPrice;
            }
        }
    }
    
    // Get all menu items
    public async Task<List<CafeMenuItem>> GetMenuAsync(string? outletId = null, int? page = null, int? pageSize = null)
    {
        var notDeleted = Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true);
        var filter = string.IsNullOrWhiteSpace(outletId)
            ? notDeleted
            : Builders<CafeMenuItem>.Filter.Eq(m => m.OutletId, outletId) & notDeleted;
        
        var fluent = _menu.Find(filter);

        List<CafeMenuItem> menuItems;
        if (page.HasValue && pageSize.HasValue)
            menuItems = await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();
        else
            menuItems = await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
        
        await PopulateFuturePricesAsync(menuItems);
        EnsureWebPrices(menuItems);
        
        return menuItems;
    }

    public async Task<long> GetMenuCountAsync(string? outletId = null)
    {
        var notDeleted = Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true);
        var filter = string.IsNullOrWhiteSpace(outletId)
            ? notDeleted
            : Builders<CafeMenuItem>.Filter.Eq(m => m.OutletId, outletId) & notDeleted;
        return await _menu.CountDocumentsAsync(filter);
    }

    // Get menu items by CategoryId
    public async Task<List<CafeMenuItem>> GetMenuItemsByCategoryAsync(string categoryId, string? outletId = null)
    {
        var filterBuilder = Builders<CafeMenuItem>.Filter;
        var filter = filterBuilder.Eq(item => item.CategoryId, categoryId) & filterBuilder.Ne(item => item.IsDeleted, true);
        
        // Add outlet filter if provided
        if (!string.IsNullOrWhiteSpace(outletId))
        {
            filter &= filterBuilder.Eq(item => item.OutletId, outletId);
        }
        
        var menuItems = await _menu.Find(filter).ToListAsync();
        
        await PopulateFuturePricesAsync(menuItems);
        EnsureWebPrices(menuItems);
        
        return menuItems;
    }

    // Get menu items by SubCategoryId
    public async Task<List<CafeMenuItem>> GetMenuItemsBySubCategoryAsync(string subCategoryId, string? outletId = null)
    {
        var filterBuilder = Builders<CafeMenuItem>.Filter;
        var filter = filterBuilder.Eq(item => item.SubCategoryId, subCategoryId) & filterBuilder.Ne(item => item.IsDeleted, true);
        
        // Add outlet filter if provided
        if (!string.IsNullOrWhiteSpace(outletId))
        {
            filter &= filterBuilder.Eq(item => item.OutletId, outletId);
        }
        
        var menuItems = await _menu.Find(filter).ToListAsync();
        
        await PopulateFuturePricesAsync(menuItems);
        EnsureWebPrices(menuItems);
        
        return menuItems;
    }

    // Get single menu item by ID
    public async Task<CafeMenuItem?> GetMenuItemAsync(string id, string? outletId = null)
    {
        var filterBuilder = Builders<CafeMenuItem>.Filter;
        var filter = filterBuilder.Eq(x => x.Id, id) & filterBuilder.Ne(x => x.IsDeleted, true);
        
        // Add outlet filter if provided
        if (!string.IsNullOrWhiteSpace(outletId))
        {
            filter &= filterBuilder.Eq(x => x.OutletId, outletId);
        }
        
        var menuItem = await _menu.Find(filter).FirstOrDefaultAsync();
        
        // Populate future prices from latest active price forecast
        if (menuItem != null)
        {
            var latestForecast = menuItem.CafePrice.HasValue ? null : await GetLatestActivePriceForecastByMenuItemAsync(id);
            if (latestForecast != null)
            {
                menuItem.FutureShopPrice = latestForecast.FutureShopPrice;
                menuItem.FutureOnlinePrice = latestForecast.FutureOnlinePrice;
                menuItem.FutureWebPrice = latestForecast.FutureWebPrice;
            }

            EnsureWebPrices(new List<CafeMenuItem> { menuItem });
        }
        
        return menuItem;
    }

    private static void EnsureWebPrices(List<CafeMenuItem> menuItems)
    {
        foreach (var item in menuItems)
        {
            if (item.CafePrice.HasValue)
            {
                item.ShopSellingPrice = item.CafePrice.Value;
                item.WebPrice = item.CafePrice.Value;
                item.DineInPrice = item.CafePrice.Value;
                item.OnlinePrice = item.CafePrice.Value;
            }
            else if (item.WebPrice <= 0)
                item.WebPrice = item.ShopSellingPrice;
        }
    }

    private static MenuPricingState ToPricingState(CafeMenuItem item) => new()
    {
        MenuItemId = item.Id,
        MenuItemName = item.Name,
        Current = new MenuPricingSnapshot
        {
            ShopSellingPrice = item.ShopSellingPrice,
            WebPrice = item.WebPrice,
            DineInPrice = item.DineInPrice,
            OnlinePrice = item.OnlinePrice,
            CafePrice = item.CafePrice,
            AggregatorPrice = item.AggregatorPrice
        },
        Draft = item.PricingDraft
    };

    private FilterDefinition<CafeMenuItem> PricingSnapshotFilter(string id, string outletId, MenuPricingSnapshot snapshot)
    {
        var f = Builders<CafeMenuItem>.Filter;
        FilterDefinition<CafeMenuItem> NumberField(
            System.Linq.Expressions.Expression<Func<CafeMenuItem, decimal>> field, decimal value)
        {
            if (value != 0) return f.Eq(field, value);
            var boxed = System.Linq.Expressions.Expression.Lambda<Func<CafeMenuItem, object>>(
                System.Linq.Expressions.Expression.Convert(field.Body, typeof(object)), field.Parameters);
            return f.Or(f.Eq(field, value), f.Exists(boxed, false));
        }

        return f.Eq(x => x.Id, id) & f.Eq(x => x.OutletId, outletId) & f.Ne(x => x.IsDeleted, true)
            & NumberField(x => x.ShopSellingPrice, snapshot.ShopSellingPrice)
            & NumberField(x => x.WebPrice, snapshot.WebPrice)
            & NumberField(x => x.DineInPrice, snapshot.DineInPrice)
            & NumberField(x => x.OnlinePrice, snapshot.OnlinePrice)
            & f.Eq(x => x.CafePrice, snapshot.CafePrice)
            & f.Eq(x => x.AggregatorPrice, snapshot.AggregatorPrice);
    }

    public async Task<MenuPricingState?> GetMenuPricingStateAsync(string id, string outletId)
    {
        var item = await _menu.Find(x => x.Id == id && x.OutletId == outletId && x.IsDeleted != true).FirstOrDefaultAsync();
        return item == null ? null : ToPricingState(item);
    }

    public async Task<List<AggregatorPriceReference>> GetAggregatorPriceReferencesAsync(string outletId)
    {
        var items = await _menu.Find(x => x.OutletId == outletId && x.IsDeleted != true).ToListAsync();
        return items.Select(x => new AggregatorPriceReference(
            x.Id, x.Name, x.CafePrice.HasValue ? x.AggregatorPrice : null)).ToList();
    }

    public async Task<MenuPricingState?> SaveMenuPricingDraftAsync(string id, string outletId, SaveMenuPricingDraftRequest request)
    {
        var draft = new MenuPricingDraft
        {
            Version = Guid.NewGuid().ToString("N"),
            CafePrice = request.CafePrice!.Value,
            AggregatorPrice = request.AggregatorPrice!.Value,
            Snapshot = request.ExpectedCurrent!
        };
        var filter = PricingSnapshotFilter(id, outletId, draft.Snapshot)
            & Builders<CafeMenuItem>.Filter.Eq(x => x.PricingDraft!.Version, request.ExpectedDraftVersion);
        var updated = await _menu.FindOneAndUpdateAsync(filter,
            Builders<CafeMenuItem>.Update.Set(x => x.PricingDraft, draft),
            new FindOneAndUpdateOptions<CafeMenuItem> { ReturnDocument = ReturnDocument.After });
        return updated == null ? null : ToPricingState(updated);
    }

    public async Task<MenuPricingState?> PublishMenuPricingAsync(string id, string outletId, string version)
    {
        var item = await _menu.Find(x => x.Id == id && x.OutletId == outletId && x.IsDeleted != true).FirstOrDefaultAsync();
        var draft = item?.PricingDraft;
        if (draft == null || draft.Version != version) return null;

        var filter = PricingSnapshotFilter(id, outletId, draft.Snapshot)
            & Builders<CafeMenuItem>.Filter.Eq(x => x.PricingDraft!.Version, version);
        var update = Builders<CafeMenuItem>.Update
            .Set(x => x.CafePrice, draft.CafePrice)
            .Set(x => x.AggregatorPrice, draft.AggregatorPrice)
            .Set(x => x.ShopSellingPrice, draft.CafePrice)
            .Set(x => x.WebPrice, draft.CafePrice)
            .Set(x => x.DineInPrice, draft.CafePrice)
            .Set(x => x.OnlinePrice, draft.CafePrice)
            .Unset(x => x.PricingDraft)
            .Set(x => x.LastUpdated, GetIstNow());
        var updated = await _menu.FindOneAndUpdateAsync(filter, update,
            new FindOneAndUpdateOptions<CafeMenuItem> { ReturnDocument = ReturnDocument.After });
        return updated == null ? null : ToPricingState(updated);
    }

    /// <summary>
    /// Batch fetch menu items by IDs in a single query (avoids N+1).
    /// </summary>
    public async Task<List<CafeMenuItem>> GetMenuItemsByIdsAsync(List<string> ids, string? outletId = null)
    {
        var filterBuilder = Builders<CafeMenuItem>.Filter;
        var filter = filterBuilder.In(x => x.Id, ids) & filterBuilder.Ne(x => x.IsDeleted, true);

        if (!string.IsNullOrWhiteSpace(outletId))
        {
            filter &= filterBuilder.Eq(x => x.OutletId, outletId);
        }

        var items = await _menu.Find(filter).ToListAsync();
        EnsureWebPrices(items);
        return items;
    }

    /// <summary>
    /// Batch fetch category names by IDs. Returns dictionary of id -> name.
    /// </summary>
    public async Task<Dictionary<string, string>> GetCategoriesByIdsAsync(List<string> ids)
    {
        var filter = Builders<MenuCategory>.Filter.In(x => x.Id, ids) & Builders<MenuCategory>.Filter.Ne(x => x.IsDeleted, true);
        var categories = await _categories.Find(filter)
            .Project(Builders<MenuCategory>.Projection
                .Include(c => c.Id)
                .Include(c => c.Name))
            .As<MenuCategory>()
            .ToListAsync();

        return categories
            .Where(c => c.Id != null)
            .ToDictionary(c => c.Id!, c => c.Name);
    }

    public async Task<CafeMenuItem?> GetMenuItemsByNameAndOutletAsync(string menuItemName, string outletId)
    {
        // Trim whitespace from search term
        var trimmedName = menuItemName?.Trim() ?? string.Empty;
        _logger.LogDebug("[Menu Item Lookup] Searching for: '{trimmedName}' in outlet: {outletId}");
        
        // Escape special regex characters in the menu item name
        var escapedName = System.Text.RegularExpressions.Regex.Escape(trimmedName);
        
        var filter = Builders<CafeMenuItem>.Filter.And(
            Builders<CafeMenuItem>.Filter.Regex(
                m => m.Name, 
                new MongoDB.Bson.BsonRegularExpression($"^{escapedName}$", "i")
            ),
            Builders<CafeMenuItem>.Filter.Eq(m => m.OutletId, outletId),
            Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true)
        );
        
        var result = await _menu.Find(filter).FirstOrDefaultAsync();
        if (result != null)
        {
            EnsureWebPrices(new List<CafeMenuItem> { result });
            _logger.LogDebug("[Menu Item Lookup] FOUND - Name: '{result.Name}', ID: {result.Id}, Outlet: {result.OutletId}");
        }
        else
        {
            _logger.LogDebug("[Menu Item Lookup] NOT FOUND - Name: '{trimmedName}', Outlet: {outletId}");
            
            // Try to find any menu items with similar names for debugging
            var debugFilter = Builders<CafeMenuItem>.Filter.Eq(m => m.OutletId, outletId) & Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true);
            var allItemsInOutlet = await _menu.Find(debugFilter).Limit(100).ToListAsync();
            _logger.LogDebug("[Menu Item Lookup] Total items in outlet {outletId}: {allItemsInOutlet.Count}");
            foreach (var item in allItemsInOutlet.Take(5))
            {
                _logger.LogDebug("  - Existing: {Name} (ID: {Id})", item.Name, item.Id);
            }
        }
        
        return result;
    }

    // Create new menu item
    public async Task<CafeMenuItem> CreateMenuItemAsync(CafeMenuItem item)
    {
        if (item.WebPrice <= 0)
            item.WebPrice = item.ShopSellingPrice;

        if (!item.IsVisibleToCustomers.HasValue)
            item.IsVisibleToCustomers = true;

        item.CreatedDate = GetIstNow();
        item.LastUpdated = GetIstNow();
        await _menu.InsertOneAsync(item);
        return item;
    }

    // Update existing menu item
    public Task<bool> UpdateMenuItemAsync(string id, CafeMenuItem item) =>
        UpdateMenuItemAsync(id, item, preservePrices: false);

    private async Task<bool> UpdateMenuItemAsync(string id, CafeMenuItem item, bool preservePrices)
    {
        item.LastUpdated = GetIstNow();

        var dietaryType = (item.DietaryType ?? "veg").Trim().ToLowerInvariant();
        if (dietaryType == "nonveg") dietaryType = "non-veg";
        if (dietaryType != "veg" && dietaryType != "non-veg" && dietaryType != "egg" && dietaryType != "vegan")
            dietaryType = "veg";
        
        // Build update definition for only the fields that are provided
        var updateBuilder = Builders<CafeMenuItem>.Update;
        var updates = new List<UpdateDefinition<CafeMenuItem>>();
        
        // Always update LastUpdated
        updates.Add(updateBuilder.Set(x => x.LastUpdated, item.LastUpdated));
        
        // Update fields if they are provided (not null/empty)
        if (!string.IsNullOrEmpty(item.Name))
            updates.Add(updateBuilder.Set(x => x.Name, item.Name));
            
        if (!string.IsNullOrEmpty(item.Description))
            updates.Add(updateBuilder.Set(x => x.Description, item.Description));

        if (!string.IsNullOrEmpty(item.Category))
            updates.Add(updateBuilder.Set(x => x.Category, item.Category));
            
        if (!string.IsNullOrEmpty(item.CategoryId))
            updates.Add(updateBuilder.Set(x => x.CategoryId, item.CategoryId));
            
        if (!string.IsNullOrEmpty(item.SubCategoryId))
            updates.Add(updateBuilder.Set(x => x.SubCategoryId, item.SubCategoryId));
            
        if (!string.IsNullOrEmpty(item.ImageUrl))
            updates.Add(updateBuilder.Set(x => x.ImageUrl, item.ImageUrl));

        if (!string.IsNullOrEmpty(item.ImageThumbnailUrl))
            updates.Add(updateBuilder.Set(x => x.ImageThumbnailUrl, item.ImageThumbnailUrl));

        updates.Add(updateBuilder.Set(x => x.DietaryType, dietaryType));
        updates.Add(updateBuilder.Set(x => x.Quantity, item.Quantity));
        updates.Add(updateBuilder.Set(x => x.FutureShopPrice, item.FutureShopPrice));
        updates.Add(updateBuilder.Set(x => x.FutureOnlinePrice, item.FutureOnlinePrice));
        updates.Add(updateBuilder.Set(x => x.FutureWebPrice, item.FutureWebPrice));
        updates.Add(updateBuilder.Set(x => x.Variants, item.Variants ?? new List<MenuItemVariant>()));
        updates.Add(updateBuilder.Set(x => x.AddOns, item.AddOns ?? new List<MenuItemAddOn>()));
        updates.Add(updateBuilder.Set(x => x.IsAddOnOnly, item.IsAddOnOnly));

        if (!string.IsNullOrEmpty(item.LastUpdatedBy))
            updates.Add(updateBuilder.Set(x => x.LastUpdatedBy, item.LastUpdatedBy));
            
        // Update numeric fields - always update even if zero
        updates.Add(updateBuilder.Set(x => x.MakingPrice, item.MakingPrice));
        updates.Add(updateBuilder.Set(x => x.PackagingCharge, item.PackagingCharge));
        if (!preservePrices)
        {
            updates.Add(updateBuilder.Set(x => x.OnlinePrice, item.OnlinePrice));
            updates.Add(updateBuilder.Set(x => x.DineInPrice, item.DineInPrice));
            updates.Add(updateBuilder.Set(x => x.ShopSellingPrice, item.ShopSellingPrice));
            updates.Add(updateBuilder.Set(x => x.WebPrice, item.WebPrice > 0 ? item.WebPrice : item.ShopSellingPrice));
        }
        updates.Add(updateBuilder.Set(x => x.IsAvailable, item.IsAvailable));

        if (item.IsVisibleToCustomers.HasValue)
            updates.Add(updateBuilder.Set(x => x.IsVisibleToCustomers, item.IsVisibleToCustomers));
        
        var combinedUpdate = updateBuilder.Combine(updates);
        var filter = Builders<CafeMenuItem>.Filter.Eq(x => x.Id, id);
        if (!preservePrices)
        {
            var price = item.ShopSellingPrice;
            var pricesMatch = item.OnlinePrice == price && item.DineInPrice == price &&
                (item.WebPrice > 0 ? item.WebPrice : price) == price;
            filter &= pricesMatch
                ? Builders<CafeMenuItem>.Filter.Or(
                    Builders<CafeMenuItem>.Filter.Eq(x => x.CafePrice, null),
                    Builders<CafeMenuItem>.Filter.Eq(x => x.CafePrice, price))
                : Builders<CafeMenuItem>.Filter.Eq(x => x.CafePrice, null);
        }
        var result = await _menu.UpdateOneAsync(filter, combinedUpdate);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> UpdateMenuItemImageUrlsAsync(string id, string imageUrl, string thumbnailUrl, string updatedBy)
    {
        var now = GetIstNow();

        var update = Builders<CafeMenuItem>.Update
            .Set(x => x.ImageUrl, imageUrl ?? string.Empty)
            .Set(x => x.ImageThumbnailUrl, thumbnailUrl ?? string.Empty)
            .Set(x => x.LastUpdated, now);

        if (!string.IsNullOrWhiteSpace(updatedBy))
        {
            update = update.Set(x => x.LastUpdatedBy, updatedBy);
        }

        var result = await _menu.UpdateOneAsync(x => x.Id == id, update);
        return result.ModifiedCount > 0;
    }

    public async Task<int> SyncMenuItemImageUrlsAcrossOutletsAsync(string sourceMenuItemId, string updatedBy)
    {
        if (string.IsNullOrWhiteSpace(sourceMenuItemId))
            return 0;

        var source = await GetMenuItemAsync(sourceMenuItemId);
        if (source == null || source.IsDeleted)
            return 0;

        var sourceName = (source.Name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(sourceName))
            return 0;

        var activeOutlets = await GetAllOutletsAsync();
        if (activeOutlets == null || activeOutlets.Count == 0)
            return 0;

        var updatedCount = 0;
        foreach (var outlet in activeOutlets.Where(o => o.IsActive && !string.IsNullOrWhiteSpace(o.Id)))
        {
            if (outlet.Id == source.OutletId)
                continue;

            var target = await GetMenuItemsByNameAndOutletAsync(sourceName, outlet.Id!);
            if (target == null || target.IsDeleted)
                continue;

            var changed = !string.Equals(target.ImageUrl ?? string.Empty, source.ImageUrl ?? string.Empty, StringComparison.Ordinal) ||
                          !string.Equals(target.ImageThumbnailUrl ?? string.Empty, source.ImageThumbnailUrl ?? string.Empty, StringComparison.Ordinal);

            if (!changed)
                continue;

            var updated = await UpdateMenuItemImageUrlsAsync(
                target.Id,
                source.ImageUrl ?? string.Empty,
                source.ImageThumbnailUrl ?? string.Empty,
                updatedBy
            );

            if (updated)
                updatedCount++;
        }

        return updatedCount;
    }

    public async Task<MenuOutletHarmonizationResult> HarmonizeMenuAcrossOutletsAsync(
        string? sourceOutletId = null,
        bool includeInactiveOutlets = false,
        bool disableExtraItemsNotInSource = false,
        IEnumerable<string>? targetOutletIds = null)
    {
        var allOutlets = await GetAllOutletsAsync();
        var candidateOutlets = includeInactiveOutlets
            ? allOutlets
            : allOutlets.Where(o => o.IsActive).ToList();

        var normalizedTargetIds = (targetOutletIds ?? Enumerable.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (normalizedTargetIds.Count > 0)
        {
            candidateOutlets = candidateOutlets
                .Where(o => !string.IsNullOrWhiteSpace(o.Id) && normalizedTargetIds.Contains(o.Id!))
                .ToList();
        }

        if (!candidateOutlets.Any())
            throw new InvalidOperationException("No outlets found for harmonization.");

        var sourceOutlet = !string.IsNullOrWhiteSpace(sourceOutletId)
            ? candidateOutlets.FirstOrDefault(o => o.Id == sourceOutletId)
            : null;

        sourceOutlet ??= candidateOutlets.FirstOrDefault();
        if (sourceOutlet?.Id == null)
            throw new InvalidOperationException("Unable to resolve a source outlet for harmonization.");

        var sourceCategories = await GetCategoriesAsync(sourceOutlet.Id);
        var sourceSubCategories = await GetSubCategoriesAsync(sourceOutlet.Id);
        var sourceMenuItems = await GetMenuAsync(sourceOutlet.Id);

        var sourceMenuByName = sourceMenuItems
            .Where(i => !string.IsNullOrWhiteSpace(i.Name))
            .GroupBy(i => NormalizeMenuKey(i.Name))
            .ToDictionary(g => g.Key, g => g.First());

        var sourceItemNameKeys = sourceMenuByName.Keys.ToHashSet();
        var sourceCategoriesById = sourceCategories
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .ToDictionary(c => c.Id!, c => c);
        var sourceSubCategoriesById = sourceSubCategories
            .Where(s => !string.IsNullOrWhiteSpace(s.Id))
            .ToDictionary(s => s.Id!, s => s);

        var result = new MenuOutletHarmonizationResult
        {
            SourceOutletId = sourceOutlet.Id,
            SourceOutletName = sourceOutlet.OutletName,
            OutletsProcessed = candidateOutlets.Count
        };

        foreach (var outlet in candidateOutlets)
        {
            if (string.IsNullOrWhiteSpace(outlet.Id))
                continue;

            var outletSummary = new MenuOutletHarmonizationOutletSummary
            {
                OutletId = outlet.Id,
                OutletName = outlet.OutletName
            };

            var targetCategories = await GetCategoriesAsync(outlet.Id);
            var targetSubCategories = await GetSubCategoriesAsync(outlet.Id);
            var targetMenuItems = await GetMenuAsync(outlet.Id);

            var targetCategoryByName = targetCategories
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .GroupBy(c => NormalizeMenuKey(c.Name))
                .ToDictionary(g => g.Key, g => g.First());

            var targetSubCategoryByComposite = targetSubCategories
                .Where(s => !string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrWhiteSpace(s.CategoryId))
                .GroupBy(s => BuildSubCategoryKey(s.CategoryId, s.Name))
                .ToDictionary(g => g.Key, g => g.First());

            // 1) Ensure categories exist in target outlet by name.
            foreach (var sourceCategory in sourceCategories)
            {
                if (string.IsNullOrWhiteSpace(sourceCategory.Name))
                    continue;

                var categoryNameKey = NormalizeMenuKey(sourceCategory.Name);
                if (targetCategoryByName.ContainsKey(categoryNameKey))
                    continue;

                var createdCategory = await CreateCategoryAsync(new MenuCategory
                {
                    Name = sourceCategory.Name.Trim(),
                    OutletId = outlet.Id
                });

                outletSummary.CategoriesCreated++;
                targetCategoryByName[categoryNameKey] = createdCategory;
            }

            // 2) Ensure subcategories exist in target outlet by (category-name + subcategory-name).
            foreach (var sourceSubCategory in sourceSubCategories)
            {
                if (string.IsNullOrWhiteSpace(sourceSubCategory.Name))
                    continue;

                if (!sourceCategoriesById.TryGetValue(sourceSubCategory.CategoryId, out var sourceParentCategory))
                    continue;

                var parentCategoryNameKey = NormalizeMenuKey(sourceParentCategory.Name);
                if (!targetCategoryByName.TryGetValue(parentCategoryNameKey, out var targetParentCategory)
                    || string.IsNullOrWhiteSpace(targetParentCategory.Id))
                {
                    continue;
                }

                var subCompositeKey = BuildSubCategoryKey(targetParentCategory.Id, sourceSubCategory.Name);
                if (targetSubCategoryByComposite.ContainsKey(subCompositeKey))
                    continue;

                var createdSubCategory = await CreateSubCategoryAsync(new MenuSubCategory
                {
                    Name = sourceSubCategory.Name.Trim(),
                    OutletId = outlet.Id,
                    CategoryId = targetParentCategory.Id
                });

                outletSummary.SubCategoriesCreated++;
                targetSubCategoryByComposite[subCompositeKey] = createdSubCategory;
            }

            var targetMenuByName = targetMenuItems
                .Where(i => !string.IsNullOrWhiteSpace(i.Name))
                .GroupBy(i => NormalizeMenuKey(i.Name))
                .ToDictionary(g => g.Key, g => g.First());

            // 3) Upsert source menu items into target outlet and force availability true.
            foreach (var (_, sourceMenuItem) in sourceMenuByName)
            {
                var sourceCategoryName = ResolveCategoryName(sourceMenuItem, sourceCategoriesById);
                string? mappedTargetCategoryId = null;
                if (!string.IsNullOrWhiteSpace(sourceCategoryName))
                {
                    targetCategoryByName.TryGetValue(NormalizeMenuKey(sourceCategoryName), out var mappedTargetCategory);
                    mappedTargetCategoryId = mappedTargetCategory?.Id;
                }

                var sourceSubCategoryName = ResolveSubCategoryName(sourceMenuItem, sourceSubCategoriesById);
                string? mappedTargetSubCategoryId = null;
                if (!string.IsNullOrWhiteSpace(mappedTargetCategoryId) && !string.IsNullOrWhiteSpace(sourceSubCategoryName))
                {
                    targetSubCategoryByComposite.TryGetValue(
                        BuildSubCategoryKey(mappedTargetCategoryId, sourceSubCategoryName),
                        out var mappedTargetSubCategory
                    );
                    mappedTargetSubCategoryId = mappedTargetSubCategory?.Id;
                }

                var menuKey = NormalizeMenuKey(sourceMenuItem.Name);
                if (targetMenuByName.TryGetValue(menuKey, out var targetExisting))
                {
                    var updateModel = CloneMenuForOutlet(sourceMenuItem, outlet.Id, sourceCategoryName, mappedTargetCategoryId, mappedTargetSubCategoryId);
                    updateModel.LastUpdatedBy = "System - Outlet Harmonize";
                    if (!await UpdateMenuItemAsync(targetExisting.Id, updateModel, preservePrices: targetExisting.CafePrice.HasValue))
                        throw new InvalidOperationException("Menu item changed during harmonization. Reload and retry.");
                    outletSummary.MenuItemsUpdated++;
                }
                else
                {
                    var createModel = CloneMenuForOutlet(sourceMenuItem, outlet.Id, sourceCategoryName, mappedTargetCategoryId, mappedTargetSubCategoryId);
                    createModel.CreatedBy = "System - Outlet Harmonize";
                    createModel.LastUpdatedBy = "System - Outlet Harmonize";
                    await CreateMenuItemAsync(createModel);
                    outletSummary.MenuItemsCreated++;
                }
            }

            // 4) Optionally disable extra menu items not found in source outlet by name.
            if (disableExtraItemsNotInSource)
            {
                foreach (var targetItem in targetMenuItems)
                {
                    if (string.IsNullOrWhiteSpace(targetItem.Name))
                        continue;

                    var targetNameKey = NormalizeMenuKey(targetItem.Name);
                    if (sourceItemNameKeys.Contains(targetNameKey) || targetItem.IsAvailable == false)
                        continue;

                    await _menu.UpdateOneAsync(m => m.Id == targetItem.Id,
                        Builders<CafeMenuItem>.Update.Set(m => m.IsAvailable, false)
                            .Set(m => m.LastUpdatedBy, "System - Outlet Harmonize")
                            .Set(m => m.LastUpdated, GetIstNow()));
                    outletSummary.ExtraMenuItemsDisabled++;
                }
            }

            result.Summaries.Add(outletSummary);
        }

        result.TotalCategoriesCreated = result.Summaries.Sum(s => s.CategoriesCreated);
        result.TotalSubCategoriesCreated = result.Summaries.Sum(s => s.SubCategoriesCreated);
        result.TotalMenuItemsCreated = result.Summaries.Sum(s => s.MenuItemsCreated);
        result.TotalMenuItemsUpdated = result.Summaries.Sum(s => s.MenuItemsUpdated);
        result.TotalExtraMenuItemsDisabled = result.Summaries.Sum(s => s.ExtraMenuItemsDisabled);

        return result;
    }

    private static string NormalizeMenuKey(string? value)
    {
        return (value ?? string.Empty).Trim().ToLowerInvariant();
    }

    private static string BuildSubCategoryKey(string categoryId, string subCategoryName)
    {
        return $"{NormalizeMenuKey(categoryId)}::{NormalizeMenuKey(subCategoryName)}";
    }

    private static string ResolveCategoryName(CafeMenuItem item, Dictionary<string, MenuCategory> categoriesById)
    {
        if (!string.IsNullOrWhiteSpace(item.CategoryId) && categoriesById.TryGetValue(item.CategoryId, out var linked))
        {
            return linked.Name;
        }

        return item.Category?.Trim() ?? string.Empty;
    }

    private static string ResolveSubCategoryName(CafeMenuItem item, Dictionary<string, MenuSubCategory> subCategoriesById)
    {
        if (!string.IsNullOrWhiteSpace(item.SubCategoryId) && subCategoriesById.TryGetValue(item.SubCategoryId, out var linked))
        {
            return linked.Name;
        }

        return string.Empty;
    }

    private static CafeMenuItem CloneMenuForOutlet(
        CafeMenuItem source,
        string outletId,
        string? resolvedCategoryName,
        string? mappedCategoryId,
        string? mappedSubCategoryId)
    {
        return new CafeMenuItem
        {
            Name = source.Name,
            Description = source.Description,
            Category = !string.IsNullOrWhiteSpace(resolvedCategoryName) ? resolvedCategoryName : source.Category,
            CategoryId = string.IsNullOrWhiteSpace(mappedCategoryId) ? null : mappedCategoryId,
            SubCategoryId = string.IsNullOrWhiteSpace(mappedSubCategoryId) ? null : mappedSubCategoryId,
            OutletId = outletId,
            Quantity = source.Quantity,
            MakingPrice = source.MakingPrice,
            PackagingCharge = source.PackagingCharge,
            ShopSellingPrice = source.ShopSellingPrice,
            OnlinePrice = source.OnlinePrice,
            WebPrice = source.WebPrice > 0 ? source.WebPrice : source.ShopSellingPrice,
            DineInPrice = source.DineInPrice,
            FutureShopPrice = source.FutureShopPrice,
            FutureOnlinePrice = source.FutureOnlinePrice,
            FutureWebPrice = source.FutureWebPrice,
            ImageUrl = source.ImageUrl,
            ImageThumbnailUrl = source.ImageThumbnailUrl,
            IsVisibleToCustomers = source.IsVisibleToCustomers ?? true,
            DietaryType = source.DietaryType,
            IsAvailable = true,
            Variants = source.Variants ?? new List<MenuItemVariant>(),
            AddOns = source.AddOns ?? new List<MenuItemAddOn>(),
            IsAddOnOnly = source.IsAddOnOnly
        };
    }

    // Delete menu item (soft-delete with dependency check)
    public async Task<bool> DeleteMenuItemAsync(string id)
    {
        // Check for active recipes referencing this menu item
        var hasRecipe = await _recipes.Find(r => r.MenuItemId == id).AnyAsync();
        if (hasRecipe)
            throw new InvalidOperationException("Cannot delete menu item: it has an associated recipe. Delete the recipe first.");

        // Check for active combo meals referencing this menu item
        var hasCombo = await _comboMeals.Find(c => c.IsDeleted != true && c.Items.Any(i => i.MenuItemId == id)).AnyAsync();
        if (hasCombo)
            throw new InvalidOperationException("Cannot delete menu item: it is included in an active combo meal.");

        var update = Builders<CafeMenuItem>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _menu.UpdateOneAsync(x => x.Id == id && x.IsDeleted != true, update);
        return result.ModifiedCount > 0;
    }

    // Bulk insert menu items (for Excel upload) - appends new items, updates existing by name
    public async Task<int> BulkInsertMenuItemsAsync(List<CafeMenuItem> items)
    {
        if (items == null || items.Count == 0)
            return 0;

        int count = 0;
        foreach (var item in items)
        {
            // Check if item with same name AND outlet ID already exists
            var existingItem = await _menu.Find(x => 
                x.Name.ToLower() == item.Name.ToLower() && 
                x.OutletId == item.OutletId && x.IsDeleted != true).FirstOrDefaultAsync();
            
            if (existingItem != null)
            {
                var existingPricing = ToPricingState(existingItem);
                // Update existing item - merge variants and update other fields
                existingItem.Description = item.Description;
                existingItem.Category = item.Category;
                existingItem.CategoryId = item.CategoryId;
                existingItem.SubCategoryId = item.SubCategoryId;
                existingItem.Quantity = item.Quantity;
                if (!existingItem.CafePrice.HasValue)
                {
                    existingItem.OnlinePrice = item.OnlinePrice;
                    existingItem.ShopSellingPrice = item.ShopSellingPrice;
                    existingItem.WebPrice = item.WebPrice > 0 ? item.WebPrice : item.ShopSellingPrice;
                }
                existingItem.LastUpdatedBy = item.LastUpdatedBy ?? "Admin";
                existingItem.LastUpdated = MongoService.GetIstNow();
                
                // Merge variants - add new ones, update existing by name
                foreach (var newVariant in item.Variants)
                {
                    var existingVariant = existingItem.Variants.FirstOrDefault(v => 
                        v.VariantName.Equals(newVariant.VariantName, StringComparison.OrdinalIgnoreCase));
                    
                    if (existingVariant != null)
                    {
                        // Update existing variant
                        existingVariant.Price = newVariant.Price;
                        existingVariant.Quantity = newVariant.Quantity;
                    }
                    else
                    {
                        // Add new variant
                        existingItem.Variants.Add(newVariant);
                    }
                }

                // Replace add-ons from payload (single source of truth from admin UI)
                existingItem.AddOns = item.AddOns ?? new List<MenuItemAddOn>();
                
                var replaceFilter = PricingSnapshotFilter(existingItem.Id, existingItem.OutletId, existingPricing.Current)
                    & Builders<CafeMenuItem>.Filter.Eq(x => x.PricingDraft!.Version, existingPricing.Draft?.Version);
                var replaced = await _menu.ReplaceOneAsync(replaceFilter, existingItem);
                if (replaced.MatchedCount == 0)
                    throw new InvalidOperationException("Menu pricing changed during bulk upload. Reload and retry.");
            }
            else
            {
                // Insert new item
                await _menu.InsertOneAsync(item);
            }
            
            count++;
        }
        
        return count;
    }
    
    // Clear all menu items (soft-delete all - used before bulk upload)
    public async Task ClearMenuItemsAsync()
    {
        var update = Builders<CafeMenuItem>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        await _menu.UpdateManyAsync(x => x.IsDeleted != true, update);
    }

    // Clear menu items for a specific outlet (soft-delete)
    public async Task ClearMenuItemsByOutletAsync(string outletId)
    {
        var update = Builders<CafeMenuItem>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        await _menu.UpdateManyAsync(m => m.OutletId == outletId && m.IsDeleted != true, update);
    }

    // Toggle menu item availability (stock status)
    public async Task<bool> ToggleMenuItemAvailabilityAsync(string id)
    {
        var item = await _menu.Find(x => x.Id == id && x.IsDeleted != true).FirstOrDefaultAsync();
        if (item == null)
            return false;

        var update = Builders<CafeMenuItem>.Update
            .Set(x => x.IsAvailable, !item.IsAvailable)
            .Set(x => x.LastUpdated, GetIstNow());

        var result = await _menu.UpdateOneAsync(x => x.Id == id, update);
        return result.ModifiedCount > 0;
    }
    
    // Update menu item shop price and making price (called when recipe is saved)
    public async Task<bool> UpdateMenuItemShopPriceAsync(string menuItemId, decimal shopPrice, decimal? makingPrice = null)
    {
        var updateDef = Builders<CafeMenuItem>.Update
            .Set(x => x.ShopSellingPrice, shopPrice)
            .Set(x => x.LastUpdated, GetIstNow());

        if (makingPrice.HasValue && makingPrice.Value > 0)
            updateDef = updateDef.Set(x => x.MakingPrice, makingPrice.Value);

        var result = await _menu.UpdateOneAsync(
            x => x.Id == menuItemId && x.CafePrice == null && x.PricingDraft == null, updateDef);
        return result.ModifiedCount > 0;
    }

    // Bulk sync all recipe making costs + shop prices ? menu items across all outlets
    public async Task<int> SyncAllRecipePricesToMenuItemsAsync()
    {
        var recipes = await _recipes.Find(_ => true).ToListAsync();
        int updated = 0;

        // Group recipes by normalized MenuItemName so we apply the best recipe per item name
        var recipesByName = recipes
            .Where(r => !string.IsNullOrWhiteSpace(r.MenuItemName))
            .GroupBy(r => r.MenuItemName!.Trim().ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.UpdatedAt).First());

        foreach (var (normalizedName, recipe) in recipesByName)
        {
            try
            {
                var updateDef = Builders<CafeMenuItem>.Update
                    .Set(x => x.MakingPrice, recipe.TotalMakingCost)
                    .Set(x => x.LastUpdated, GetIstNow());

                var forecast = recipe.PriceForecast;
                if (forecast?.FutureShopPrice > 0)
                    updateDef = updateDef.Set(x => x.FutureShopPrice, forecast.FutureShopPrice.Value);

                if (forecast?.FutureOnlinePrice > 0)
                    updateDef = updateDef.Set(x => x.FutureOnlinePrice, forecast.FutureOnlinePrice.Value);

                if (forecast?.FutureWebPrice > 0)
                    updateDef = updateDef.Set(x => x.FutureWebPrice, forecast.FutureWebPrice.Value);

                if (forecast?.FutureShopPrice > 0)
                    updateDef = updateDef.Set(x => x.ShopSellingPrice, forecast.FutureShopPrice.Value);
                else if (forecast?.ShopPrice > 0)
                    updateDef = updateDef.Set(x => x.ShopSellingPrice, forecast.ShopPrice);

                if (forecast?.FutureWebPrice > 0)
                    updateDef = updateDef.Set(x => x.WebPrice, forecast.FutureWebPrice.Value);
                else if (forecast?.WebPrice > 0)
                    updateDef = updateDef.Set(x => x.WebPrice, forecast.WebPrice);
                else if (forecast?.FutureShopPrice > 0)
                    updateDef = updateDef.Set(x => x.WebPrice, forecast.FutureShopPrice.Value);
                else if (forecast?.ShopPrice > 0)
                    updateDef = updateDef.Set(x => x.WebPrice, forecast.ShopPrice);

                if (forecast?.FutureOnlinePrice > 0)
                    updateDef = updateDef.Set(x => x.OnlinePrice, forecast.FutureOnlinePrice.Value);
                else if (forecast?.OnlinePrice > 0)
                    updateDef = updateDef.Set(x => x.OnlinePrice, forecast.OnlinePrice);

                if (forecast?.PackagingCost > 0)
                    updateDef = updateDef.Set(x => x.PackagingCharge, forecast.PackagingCost);

                // Build a case-insensitive name filter to match across ALL outlets
                var escapedName = System.Text.RegularExpressions.Regex.Escape(recipe.MenuItemName!.Trim());
                var nameFilter = Builders<CafeMenuItem>.Filter.And(
                    Builders<CafeMenuItem>.Filter.Regex(m => m.Name, new MongoDB.Bson.BsonRegularExpression($"^{escapedName}$", "i")),
                    Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true)
                );

                // Also try to match by explicit MenuItemId if available
                FilterDefinition<CafeMenuItem> combinedFilter;
                if (!string.IsNullOrEmpty(recipe.MenuItemId))
                {
                    combinedFilter = Builders<CafeMenuItem>.Filter.Or(
                        Builders<CafeMenuItem>.Filter.Eq(m => m.Id, recipe.MenuItemId),
                        nameFilter
                    );
                }
                else
                {
                    combinedFilter = nameFilter;
                }

                combinedFilter &= Builders<CafeMenuItem>.Filter.Eq(x => x.CafePrice, null)
                    & Builders<CafeMenuItem>.Filter.Eq(x => x.PricingDraft, null);
                var result = await _menu.UpdateManyAsync(combinedFilter, updateDef);
                if (result.ModifiedCount > 0)
                    updated += (int)result.ModifiedCount;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SyncPrices] Failed for recipe {RecipeName}", recipe.MenuItemName);
            }
        }

        _logger.LogInformation("[SyncPrices] Synced {Count} menu item rows from recipes", updated);
        return updated;
    }
    
    #endregion

    #region MenuCategory Operations
    
    // Get all categories (cached)
    public async Task<List<MenuCategory>> GetCategoriesAsync(string? outletId = null)
    {
        var cacheKey = $"categories_{outletId ?? "all"}";
        if (_cache.TryGetValue(cacheKey, out List<MenuCategory>? cached) && cached != null)
            return cached;

        var notDeleted = Builders<MenuCategory>.Filter.Ne(x => x.IsDeleted, true);
        var filter = outletId != null 
            ? Builders<MenuCategory>.Filter.Eq(x => x.OutletId, outletId) & notDeleted
            : notDeleted;
        var result = await _categories.Find(filter).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    // Get single category by ID
    public async Task<MenuCategory?> GetCategoryAsync(string id, string? outletId = null)
    {
        var builder = Builders<MenuCategory>.Filter;
        var filter = builder.Eq(x => x.Id, id) & builder.Ne(x => x.IsDeleted, true);
        
        if (outletId != null)
        {
            filter &= builder.Eq(x => x.OutletId, outletId);
        }
        
        return await _categories.Find(filter).FirstOrDefaultAsync();
    }

    // Create new category
    public async Task<MenuCategory> CreateCategoryAsync(MenuCategory category)
    {
        var normalizedName = category.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedName))
            throw new InvalidOperationException("Category name is required.");

        category.Name = normalizedName;

        if (!category.IsVisibleToCustomers.HasValue)
            category.IsVisibleToCustomers = true;

        var escapedName = System.Text.RegularExpressions.Regex.Escape(normalizedName);
        var duplicateFilter = Builders<MenuCategory>.Filter.And(
            Builders<MenuCategory>.Filter.Eq(x => x.OutletId, category.OutletId),
            Builders<MenuCategory>.Filter.Regex(x => x.Name, new BsonRegularExpression($"^{escapedName}$", "i")),
            Builders<MenuCategory>.Filter.Ne(x => x.IsDeleted, true)
        );
        var duplicateExists = await _categories.Find(duplicateFilter).AnyAsync();
        if (duplicateExists)
            throw new InvalidOperationException($"Category '{category.Name}' already exists for this outlet.");

        // Generate ID if not already set
        if (string.IsNullOrEmpty(category.Id))
        {
            category.Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        }
        await _categories.InsertOneAsync(category);
        InvalidateCategoryCache(category.OutletId);
        return category;
    }

    // Update existing category
    public async Task<bool> UpdateCategoryAsync(string id, MenuCategory category, string? outletId = null)
    {
        var builder = Builders<MenuCategory>.Filter;
        var filter = builder.Eq(x => x.Id, id);
        
        if (outletId != null)
        {
            filter &= builder.Eq(x => x.OutletId, outletId);
        }
        
        var result = await _categories.ReplaceOneAsync(filter, category);
        InvalidateCategoryCache(outletId);
        return result.ModifiedCount > 0;
    }

    // Delete category (soft-delete with dependency check)
    public async Task<bool> DeleteCategoryAsync(string id, string? outletId = null)
    {
        // Check for menu items still using this category
        var hasMenuItems = await _menu.Find(m => m.CategoryId == id && m.IsDeleted != true).AnyAsync();
        if (hasMenuItems)
            throw new InvalidOperationException("Cannot delete category: it has active menu items. Move or delete them first.");

        // Check for subcategories under this category
        var hasSubCategories = await _subCategories.Find(s => s.CategoryId == id && s.IsDeleted != true).AnyAsync();
        if (hasSubCategories)
            throw new InvalidOperationException("Cannot delete category: it has active subcategories. Delete them first.");

        var builder = Builders<MenuCategory>.Filter;
        var filter = builder.Eq(x => x.Id, id) & builder.Ne(x => x.IsDeleted, true);
        
        if (outletId != null)
        {
            filter &= builder.Eq(x => x.OutletId, outletId);
        }
        
        var update = Builders<MenuCategory>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _categories.UpdateOneAsync(filter, update);
        InvalidateCategoryCache(outletId);
        return result.ModifiedCount > 0;
    }

    private void InvalidateCategoryCache(string? outletId = null)
    {
        _cache.Remove($"categories_{outletId ?? "all"}");
        _cache.Remove("categories_all");
    }
    
    #endregion

    #region MenuSubCategory Operations
    
    // Get all subcategories (cached)
    public async Task<List<MenuSubCategory>> GetSubCategoriesAsync(string? outletId = null)
    {
        var cacheKey = $"subcategories_{outletId ?? "all"}";
        if (_cache.TryGetValue(cacheKey, out List<MenuSubCategory>? cached) && cached != null)
            return cached;

        List<MenuSubCategory> result;
        if (string.IsNullOrEmpty(outletId))
            result = await _subCategories.Find(x => x.IsDeleted != true).ToListAsync();
        else
            result = await _subCategories.Find(x => x.OutletId == outletId && x.IsDeleted != true).ToListAsync();

        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    // Get subcategories by category ID
    public async Task<List<MenuSubCategory>> GetSubCategoriesByCategoryAsync(string categoryId, string? outletId = null)
    {
        if (string.IsNullOrEmpty(outletId))
            return await _subCategories.Find(x => x.CategoryId == categoryId && x.IsDeleted != true).ToListAsync();
        
        return await _subCategories.Find(x => x.CategoryId == categoryId && x.OutletId == outletId && x.IsDeleted != true).ToListAsync();
    }

    // Get single subcategory by ID
    public async Task<MenuSubCategory?> GetSubCategoryAsync(string id, string? outletId = null)
    {
        if (string.IsNullOrEmpty(outletId))
            return await _subCategories.Find(x => x.Id == id && x.IsDeleted != true).FirstOrDefaultAsync();
        
        return await _subCategories.Find(x => x.Id == id && x.OutletId == outletId && x.IsDeleted != true).FirstOrDefaultAsync();
    }

    // Create new subcategory
    public async Task<MenuSubCategory> CreateSubCategoryAsync(MenuSubCategory subCategory)
    {
        var normalizedName = subCategory.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedName))
            throw new InvalidOperationException("Subcategory name is required.");

        subCategory.Name = normalizedName;

        if (!subCategory.IsVisibleToCustomers.HasValue)
            subCategory.IsVisibleToCustomers = true;

        var escapedName = System.Text.RegularExpressions.Regex.Escape(normalizedName);
        var duplicateFilter = Builders<MenuSubCategory>.Filter.And(
            Builders<MenuSubCategory>.Filter.Eq(x => x.OutletId, subCategory.OutletId),
            Builders<MenuSubCategory>.Filter.Eq(x => x.CategoryId, subCategory.CategoryId),
            Builders<MenuSubCategory>.Filter.Regex(x => x.Name, new BsonRegularExpression($"^{escapedName}$", "i")),
            Builders<MenuSubCategory>.Filter.Ne(x => x.IsDeleted, true)
        );
        var duplicateExists = await _subCategories.Find(duplicateFilter).AnyAsync();
        if (duplicateExists)
            throw new InvalidOperationException($"Subcategory '{subCategory.Name}' already exists under this category for this outlet.");

        // Generate ID if not already set
        if (string.IsNullOrEmpty(subCategory.Id))
        {
            subCategory.Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        }
        await _subCategories.InsertOneAsync(subCategory);
        InvalidateSubCategoryCache(subCategory.OutletId);
        return subCategory;
    }

    // Update existing subcategory
    public async Task<bool> UpdateSubCategoryAsync(string id, MenuSubCategory subCategory, string? outletId = null)
    {
        FilterDefinition<MenuSubCategory> filter;
        if (string.IsNullOrEmpty(outletId))
            filter = Builders<MenuSubCategory>.Filter.Eq(x => x.Id, id);
        else
            filter = Builders<MenuSubCategory>.Filter.And(
                Builders<MenuSubCategory>.Filter.Eq(x => x.Id, id),
                Builders<MenuSubCategory>.Filter.Eq(x => x.OutletId, outletId)
            );
        
        var result = await _subCategories.ReplaceOneAsync(filter, subCategory);
        InvalidateSubCategoryCache(outletId);
        return result.ModifiedCount > 0;
    }

    // Delete subcategory (soft-delete with dependency check)
    public async Task<bool> DeleteSubCategoryAsync(string id, string? outletId = null)
    {
        // Check for menu items still using this subcategory
        var hasMenuItems = await _menu.Find(m => m.SubCategoryId == id && m.IsDeleted != true).AnyAsync();
        if (hasMenuItems)
            throw new InvalidOperationException("Cannot delete subcategory: it has active menu items. Move or delete them first.");

        FilterDefinition<MenuSubCategory> filter;
        if (string.IsNullOrEmpty(outletId))
            filter = Builders<MenuSubCategory>.Filter.Eq(x => x.Id, id) & Builders<MenuSubCategory>.Filter.Ne(x => x.IsDeleted, true);
        else
            filter = Builders<MenuSubCategory>.Filter.And(
                Builders<MenuSubCategory>.Filter.Eq(x => x.Id, id),
                Builders<MenuSubCategory>.Filter.Eq(x => x.OutletId, outletId),
                Builders<MenuSubCategory>.Filter.Ne(x => x.IsDeleted, true)
            );
        
        var update = Builders<MenuSubCategory>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _subCategories.UpdateOneAsync(filter, update);
        InvalidateSubCategoryCache(outletId);
        return result.ModifiedCount > 0;
    }

    private void InvalidateSubCategoryCache(string? outletId = null)
    {
        _cache.Remove($"subcategories_{outletId ?? "all"}");
        _cache.Remove("subcategories_all");
    }
    
// Clear all categories (soft-delete for schema migration)
    public async Task ClearCategoriesAsync()
    {
        var update = Builders<MenuCategory>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        await _categories.UpdateManyAsync(x => x.IsDeleted != true, update);
    }

    // Clear all subcategories (soft-delete for schema migration)
    public async Task ClearSubCategoriesAsync()
    {
        var update = Builders<MenuSubCategory>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        await _subCategories.UpdateManyAsync(x => x.IsDeleted != true, update);
    }
    
    #endregion

    #region User Operations

    // Get user by username
    public async Task<User?> GetUserByUsernameAsync(string username) =>
        await _users.Find(x => x.Username == username).FirstOrDefaultAsync();

    // Get user by email
    public async Task<User?> GetUserByEmailAsync(string email) =>
        await _users.Find(x => x.Email == email).FirstOrDefaultAsync();

    // Get user by ID
    public async Task<User?> GetUserByIdAsync(string id) =>
        await _users.Find(x => x.Id == id).FirstOrDefaultAsync();

    // Create new user
    public async Task<User> CreateUserAsync(User user)
    {
        await _users.InsertOneAsync(user);
        return user;
    }

    // Update user last login time
    public async Task UpdateUserLastLoginAsync(string userId)
    {
        var update = Builders<User>.Update.Set(x => x.LastLoginAt, GetIstNow());
        await _users.UpdateOneAsync(x => x.Id == userId, update);
    }

    // Update user role (replaces all roles with a single role)
    public async Task<bool> UpdateUserRoleAsync(string userId, string role)
    {
        var update = Builders<User>.Update
            .Set(x => x.Role, role)
            .Set(x => x.Roles, new List<string> { role });
        var result = await _users.UpdateOneAsync(x => x.Id == userId, update);
        return result.ModifiedCount > 0;
    }

    // Replace all roles; the highest-priority role becomes the primary role
    public async Task<bool> UpdateUserRolesAsync(string userId, List<string> roles)
    {
        var normalized = Helpers.RoleHelper.NormalizeRoles(roles);
        if (normalized.Count == 0) normalized.Add(Helpers.RoleHelper.User);
        var update = Builders<User>.Update
            .Set(x => x.Role, normalized[0])
            .Set(x => x.Roles, normalized);
        var result = await _users.UpdateOneAsync(x => x.Id == userId, update);
        return result.MatchedCount > 0;
    }

    // Get all users (excludes PasswordHash � use GetUserByIdAsync for full document)
    public async Task<List<User>> GetAllUsersAsync() =>
        await _users.Find(_ => true)
            .Project<User>(_userListProjection)
            .Limit(Helpers.PaginationHelper.SafetyLimit)
            .ToListAsync();

    // Update user active status
    public async Task<bool> UpdateUserActiveStatusAsync(string userId, bool isActive)
    {
        var update = Builders<User>.Update.Set(x => x.IsActive, isActive);
        var result = await _users.UpdateOneAsync(x => x.Id == userId, update);
        return result.ModifiedCount > 0;
    }

    // Update user profile
    public async Task<bool> UpdateUserProfileAsync(string userId, UpdateProfileRequest profile)
    {
        var updateBuilder = Builders<User>.Update;
        var updates = new List<UpdateDefinition<User>>();

        if (!string.IsNullOrWhiteSpace(profile.FirstName))
            updates.Add(updateBuilder.Set(x => x.FirstName, profile.FirstName));

        if (!string.IsNullOrWhiteSpace(profile.LastName))
            updates.Add(updateBuilder.Set(x => x.LastName, profile.LastName));

        if (!string.IsNullOrWhiteSpace(profile.Email))
            updates.Add(updateBuilder.Set(x => x.Email, profile.Email));

        if (!string.IsNullOrWhiteSpace(profile.PhoneNumber))
            updates.Add(updateBuilder.Set(x => x.PhoneNumber, profile.PhoneNumber));

        if (!string.IsNullOrWhiteSpace(profile.Gender))
            updates.Add(updateBuilder.Set(x => x.Gender, profile.Gender));

        if (profile.DateOfBirth.HasValue)
            updates.Add(updateBuilder.Set(x => x.DateOfBirth, profile.DateOfBirth.Value.Date));

        if (updates.Count == 0) return false;

        var combinedUpdate = updateBuilder.Combine(updates);
        var result = await _users.UpdateOneAsync(x => x.Id == userId, combinedUpdate);
        return result.MatchedCount > 0; // Return true if user was found, even if values didn't change
    }

    // Update user profile picture URL
    public async Task<bool> UpdateProfilePictureUrlAsync(string userId, string? profilePictureUrl)
    {
        var update = Builders<User>.Update.Set(x => x.ProfilePictureUrl, profilePictureUrl);
        var result = await _users.UpdateOneAsync(x => x.Id == userId, update);
        return result.ModifiedCount > 0;
    }

    // Update user password
    public async Task<bool> UpdateUserPasswordAsync(string userId, string newPasswordHash)
    {
        var update = Builders<User>.Update.Set(x => x.PasswordHash, newPasswordHash);
        var result = await _users.UpdateOneAsync(x => x.Id == userId, update);
        return result.ModifiedCount > 0;
    }

    // -- Delivery Addresses --

    public async Task<List<DeliveryAddress>> GetUserAddressesAsync(string userId)
    {
        var user = await _users.Find(x => x.Id == userId).FirstOrDefaultAsync();
        return user?.Addresses ?? new List<DeliveryAddress>();
    }

    public async Task<DeliveryAddress> AddUserAddressAsync(string userId, DeliveryAddress address)
    {
        // If this is the default address, unset others first
        if (address.IsDefault)
        {
            await _users.UpdateOneAsync(
                x => x.Id == userId,
                Builders<User>.Update.Set("addresses.$[].isDefault", false));
        }

        var update = Builders<User>.Update.Push(x => x.Addresses, address);
        await _users.UpdateOneAsync(x => x.Id == userId, update);
        return address;
    }

    public async Task<bool> UpdateUserAddressAsync(string userId, string addressId, UpdateDeliveryAddressRequest req)
    {
        var user = await _users.Find(x => x.Id == userId).FirstOrDefaultAsync();
        if (user == null) return false;

        var addrIndex = user.Addresses.FindIndex(a => a.Id == addressId);
        if (addrIndex < 0) return false;

        var addr = user.Addresses[addrIndex];
        if (req.Label != null) addr.Label = req.Label;
        if (req.FullAddress != null) addr.FullAddress = req.FullAddress;
        if (req.City != null) addr.City = req.City;
        if (req.PinCode != null) addr.PinCode = req.PinCode;
        if (req.CollectorName != null) addr.CollectorName = req.CollectorName;
        if (req.CollectorPhone != null) addr.CollectorPhone = req.CollectorPhone;

        if (req.IsDefault == true)
        {
            foreach (var a in user.Addresses) a.IsDefault = false;
            addr.IsDefault = true;
        }
        else if (req.IsDefault == false)
        {
            addr.IsDefault = false;
        }

        var update = Builders<User>.Update.Set(x => x.Addresses, user.Addresses);
        var result = await _users.UpdateOneAsync(x => x.Id == userId, update);
        return result.MatchedCount > 0;
    }

    public async Task<bool> DeleteUserAddressAsync(string userId, string addressId)
    {
        var update = Builders<User>.Update.PullFilter(x => x.Addresses, a => a.Id == addressId);
        var result = await _users.UpdateOneAsync(x => x.Id == userId, update);
        return result.ModifiedCount > 0;
    }

    // -- Favorite Menu Items --

    public async Task<List<string>> GetUserFavoritesAsync(string userId)
    {
        var user = await _users.Find(x => x.Id == userId).FirstOrDefaultAsync();
        return user?.FavoriteMenuItemIds ?? new List<string>();
    }

    public async Task<bool> ToggleFavoriteAsync(string userId, string menuItemId)
    {
        var user = await _users.Find(x => x.Id == userId).FirstOrDefaultAsync();
        if (user == null) return false;

        if (user.FavoriteMenuItemIds.Contains(menuItemId))
        {
            var update = Builders<User>.Update.Pull(x => x.FavoriteMenuItemIds, menuItemId);
            await _users.UpdateOneAsync(x => x.Id == userId, update);
            return false; // removed
        }
        else
        {
            var update = Builders<User>.Update.AddToSet(x => x.FavoriteMenuItemIds, menuItemId);
            await _users.UpdateOneAsync(x => x.Id == userId, update);
            return true; // added
        }
    }

    // Create password reset token
    public async Task<PasswordResetToken> CreatePasswordResetTokenAsync(string userId)
    {
        var token = new PasswordResetToken
        {
            UserId = userId,
            Token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), // 64-character token
            ExpiresAt = GetIstNow().AddHours(1), // Token expires in 1 hour
            CreatedAt = GetIstNow(),
            IsUsed = false
        };

        await _passwordResetTokens.InsertOneAsync(token);
        return token;
    }

    // Get password reset token
    public async Task<PasswordResetToken?> GetPasswordResetTokenAsync(string token) =>
        await _passwordResetTokens.Find(x => x.Token == token && !x.IsUsed && x.ExpiresAt > GetIstNow())
            .FirstOrDefaultAsync();

    // Mark password reset token as used
    public async Task<bool> MarkPasswordResetTokenAsUsedAsync(string tokenId)
    {
        var update = Builders<PasswordResetToken>.Update.Set(x => x.IsUsed, true);
        var result = await _passwordResetTokens.UpdateOneAsync(x => x.Id == tokenId, update);
        return result.ModifiedCount > 0;
    }

    // Delete expired password reset tokens
    public async Task DeleteExpiredPasswordResetTokensAsync()
    {
        await _passwordResetTokens.DeleteManyAsync(x => x.ExpiresAt < GetIstNow() || x.IsUsed);
    }

    // Ensure default admin user exists
    private async Task EnsureDefaultAdminAsync()
    {
        _logger.LogInformation("Checking for default admin user...");
        
        // Get default admin credentials from environment or use defaults
        var defaultAdminUsername = Environment.GetEnvironmentVariable("DefaultAdmin__Username") ?? "admin";
        var defaultAdminPassword = Environment.GetEnvironmentVariable("DefaultAdmin__Password");
        var defaultAdminEmail = Environment.GetEnvironmentVariable("DefaultAdmin__Email") ?? "admin@cafemaatara.com";

        if (string.IsNullOrWhiteSpace(defaultAdminPassword))
        {
            throw new InvalidOperationException("DefaultAdmin__Password must be configured before admin bootstrap can run.");
        }
        
        var adminExists = await _users.Find(x => x.Username == defaultAdminUsername).AnyAsync();
        if (!adminExists)
        {
            _logger.LogInformation("Admin user '{Username}' not found. Creating default admin...", defaultAdminUsername);
            var authService = new AuthService();
            var adminUser = new User
            {
                Username = defaultAdminUsername,
                Email = defaultAdminEmail,
                PasswordHash = authService.HashPassword(defaultAdminPassword),
                Role = "admin",
                FirstName = "System",
                LastName = "Administrator",
                IsActive = true,
                CreatedAt = GetIstNow()
            };

            await _users.InsertOneAsync(adminUser);
            _logger.LogInformation("Default admin user created successfully! Username: {Username}", defaultAdminUsername);
        }
        else
        {
            _logger.LogInformation("Admin user '{Username}' already exists", defaultAdminUsername);
        }
    }

    // Reset admin password (useful for password recovery)
    public async Task<bool> ResetAdminPasswordAsync(string newPassword)
    {
        var defaultAdminUsername = Environment.GetEnvironmentVariable("DefaultAdmin__Username") ?? "admin";
        var admin = await _users.Find(x => x.Username == defaultAdminUsername).FirstOrDefaultAsync();
        
        if (admin == null)
        {
            _logger.LogWarning("Admin user '{Username}' not found for password reset", defaultAdminUsername);
            return false;
        }

        var authService = new AuthService();
        var update = Builders<User>.Update.Set(x => x.PasswordHash, authService.HashPassword(newPassword));
        var result = await _users.UpdateOneAsync(x => x.Id == admin.Id, update);
        
        return result.ModifiedCount > 0;
    }

    #endregion

    #region Staff Operations

    // Get all staff members (excludes Documents � use GetStaffByIdAsync for full document)
    public async Task<List<Staff>> GetAllStaffAsync(int? page = null, int? pageSize = null)
    {
        var fluent = _staff.Find(_ => true)
            .SortByDescending(s => s.CreatedAt)
            .Project<Staff>(_staffListProjection);

        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<long> GetAllStaffCountAsync()
    {
        return await _staff.CountDocumentsAsync(_ => true);
    }

    // Get active staff members only (excludes Documents � use GetStaffByIdAsync for full document)
    public async Task<List<Staff>> GetActiveStaffAsync()
    {
        return await _staff.Find(s => s.IsActive)
            .SortByDescending(s => s.CreatedAt)
            .Project<Staff>(_staffListProjection)
            .ToListAsync();
    }

    // Get staff by ID
    public async Task<Staff?> GetStaffByIdAsync(string staffId)
    {
        return await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
    }

    // Get staff by Employee ID
    public async Task<Staff?> GetStaffByEmployeeIdAsync(string employeeId)
    {
        return await _staff.Find(s => s.EmployeeId == employeeId).FirstOrDefaultAsync();
    }

    // Get staff by Email
    public async Task<Staff?> GetStaffByEmailAsync(string email)
    {
        return await _staff.Find(s => s.Email == email).FirstOrDefaultAsync();
    }

    // Get staff by linked user account
    public async Task<Staff?> GetStaffByUserIdAsync(string userId)
    {
        return await _staff.Find(s => s.UserId == userId && s.IsActive).FirstOrDefaultAsync();
    }

    // Link a staff profile to a user account
    public async Task<bool> LinkStaffToUserAsync(string staffId, string userId)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.UserId, userId)
            .Set(s => s.UpdatedAt, GetIstNow());

        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Get staff by outlet (excludes Documents)
    public async Task<List<Staff>> GetStaffByOutletAsync(string outletId)
    {
        return await _staff.Find(s => 
            s.OutletIds.Contains(outletId) && s.IsActive)
            .SortBy(s => s.FirstName)
            .Project<Staff>(_staffListProjection)
            .ToListAsync();
    }

    // Get staff by position (excludes Documents)
    public async Task<List<Staff>> GetStaffByPositionAsync(string position)
    {
        return await _staff.Find(s => s.Position == position && s.IsActive)
            .SortBy(s => s.FirstName)
            .Project<Staff>(_staffListProjection)
            .ToListAsync();
    }

    // Get staff by department (excludes Documents)
    public async Task<List<Staff>> GetStaffByDepartmentAsync(string department)
    {
        return await _staff.Find(s => s.Department == department && s.IsActive)
            .SortBy(s => s.FirstName)
            .Project<Staff>(_staffListProjection)
            .ToListAsync();
    }

    // Create new staff member
    public async Task<Staff> CreateStaffAsync(Staff staff)
    {
        staff.CreatedAt = GetIstNow();
        
        // Clean up empty OutletId strings in Shifts (convert to null to avoid serialization errors)
        if (staff.Shifts != null && staff.Shifts.Any())
        {
            foreach (var shift in staff.Shifts)
            {
                if (string.IsNullOrWhiteSpace(shift.OutletId))
                {
                    shift.OutletId = null;
                }
            }
        }
        
        await _staff.InsertOneAsync(staff);
        return staff;
    }

    // Update staff member
    public async Task<bool> UpdateStaffAsync(string staffId, Staff updatedStaff)
    {
        updatedStaff.UpdatedAt = GetIstNow();
        
        // Clean up empty OutletId strings in Shifts (convert to null to avoid serialization errors)
        if (updatedStaff.Shifts != null && updatedStaff.Shifts.Any())
        {
            foreach (var shift in updatedStaff.Shifts)
            {
                if (string.IsNullOrWhiteSpace(shift.OutletId))
                {
                    shift.OutletId = null;
                }
            }
        }
        
        var result = await _staff.ReplaceOneAsync(s => s.Id == staffId, updatedStaff);
        return result.ModifiedCount > 0;
    }

    // Update staff active status
    public async Task<bool> UpdateStaffActiveStatusAsync(string staffId, bool isActive, string updatedBy)
    {
        var updateBuilder = Builders<Staff>.Update;
        var update = updateBuilder.Combine(
            updateBuilder.Set(s => s.IsActive, isActive),
            updateBuilder.Set(s => s.UpdatedAt, GetIstNow()),
            updateBuilder.Set(s => s.UpdatedBy, updatedBy)
        );
        
        if (!isActive)
        {
            update = updateBuilder.Combine(update, updateBuilder.Set(s => s.TerminationDate, GetIstNow()));
        }

        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Update staff salary
    public async Task<bool> UpdateStaffSalaryAsync(string staffId, decimal newSalary, string updatedBy)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.Salary, newSalary)
            .Set(s => s.UpdatedAt, GetIstNow())
            .Set(s => s.UpdatedBy, updatedBy);
        
        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Update staff outlet assignment
    public async Task<bool> UpdateStaffOutletAsync(string staffId, string outletId, string updatedBy)
    {
        var staff = await GetStaffByIdAsync(staffId);
        if (staff == null) return false;
        
        if (!staff.OutletIds.Contains(outletId))
        {
            staff.OutletIds.Add(outletId);
        }
        
        var update = Builders<Staff>.Update
            .Set(s => s.OutletIds, staff.OutletIds)
            .Set(s => s.UpdatedAt, GetIstNow())
            .Set(s => s.UpdatedBy, updatedBy);
        
        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Update staff position
    public async Task<bool> UpdateStaffPositionAsync(string staffId, string position, string updatedBy)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.Position, position)
            .Set(s => s.UpdatedAt, GetIstNow())
            .Set(s => s.UpdatedBy, updatedBy);
        
        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Update staff performance rating
    public async Task<bool> UpdateStaffPerformanceRatingAsync(string staffId, decimal rating, string updatedBy)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.PerformanceRating, rating)
            .Set(s => s.UpdatedAt, GetIstNow())
            .Set(s => s.UpdatedBy, updatedBy);
        
        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Add document to staff
    public async Task<bool> AddStaffDocumentAsync(string staffId, StaffDocument document)
    {
        var update = Builders<Staff>.Update
            .Push(s => s.Documents, document)
            .Set(s => s.UpdatedAt, GetIstNow());
        
        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Update staff leave balances
    public async Task<bool> UpdateStaffLeaveBalancesAsync(string staffId, double annual, double sick, double casual, string updatedBy)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.AnnualLeaveBalance, annual)
            .Set(s => s.SickLeaveBalance, sick)
            .Set(s => s.CasualLeaveBalance, casual)
            .Set(s => s.UpdatedAt, GetIstNow())
            .Set(s => s.UpdatedBy, updatedBy);
        
        var result = await _staff.UpdateOneAsync(s => s.Id == staffId, update);
        return result.ModifiedCount > 0;
    }

    // Delete staff member (soft delete - set inactive)
    public async Task<bool> DeleteStaffAsync(string staffId, string deletedBy)
    {
        return await UpdateStaffActiveStatusAsync(staffId, false, deletedBy);
    }

    // Hard delete staff member (permanent - use with caution)
    public async Task<bool> HardDeleteStaffAsync(string staffId)
    {
        var result = await _staff.DeleteOneAsync(s => s.Id == staffId);
        return result.DeletedCount > 0;
    }

    // Search staff by name or employee ID
    public async Task<List<Staff>> SearchStaffAsync(string searchTerm)
    {
        var filter = Builders<Staff>.Filter.Or(
            Builders<Staff>.Filter.Regex(s => s.FirstName, new MongoDB.Bson.BsonRegularExpression(searchTerm, "i")),
            Builders<Staff>.Filter.Regex(s => s.LastName, new MongoDB.Bson.BsonRegularExpression(searchTerm, "i")),
            Builders<Staff>.Filter.Regex(s => s.EmployeeId, new MongoDB.Bson.BsonRegularExpression(searchTerm, "i")),
            Builders<Staff>.Filter.Regex(s => s.Email, new MongoDB.Bson.BsonRegularExpression(searchTerm, "i"))
        );

        return await _staff.Find(filter)
            .SortBy(s => s.FirstName)
            .Project<Staff>(_staffListProjection)
            .ToListAsync();
    }

    // Get staff count by outlet
    public async Task<long> GetStaffCountByOutletAsync(string outletId)
    {
        return await _staff.CountDocumentsAsync(s => 
            s.OutletIds.Contains(outletId) && s.IsActive);
    }

    // Get staff statistics using MongoDB $facet aggregation (all computed server-side)
    public async Task<StaffStatistics> GetStaffStatisticsAsync()
    {
        var pipeline = new BsonDocument[]
        {
            new("$facet", new BsonDocument
            {
                { "counts", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", BsonNull.Value },
                            { "total", new BsonDocument("$sum", 1) },
                            { "active", new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray { "$isActive", 1, 0 })) },
                            { "inactive", new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray { "$isActive", 0, 1 })) },
                            { "fullTime", new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray
                                { new BsonDocument("$and", new BsonArray { new BsonDocument("$eq", new BsonArray { "$isActive", true }), new BsonDocument("$eq", new BsonArray { "$employmentType", "Full-Time" }) }), 1, 0 })) },
                            { "partTime", new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray
                                { new BsonDocument("$and", new BsonArray { new BsonDocument("$eq", new BsonArray { "$isActive", true }), new BsonDocument("$eq", new BsonArray { "$employmentType", "Part-Time" }) }), 1, 0 })) },
                            { "contract", new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray
                                { new BsonDocument("$and", new BsonArray { new BsonDocument("$eq", new BsonArray { "$isActive", true }), new BsonDocument("$eq", new BsonArray { "$employmentType", "Contract" }) }), 1, 0 })) }
                        })
                    }
                },
                { "byPosition", new BsonArray
                    {
                        new BsonDocument("$match", new BsonDocument("isActive", true)),
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", "$position" },
                            { "count", new BsonDocument("$sum", 1) }
                        })
                    }
                },
                { "byDepartment", new BsonArray
                    {
                        new BsonDocument("$match", new BsonDocument
                        {
                            { "isActive", true },
                            { "department", new BsonDocument("$nin", new BsonArray { BsonNull.Value, "" }) }
                        }),
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", "$department" },
                            { "count", new BsonDocument("$sum", 1) }
                        })
                    }
                }
            })
        };

        var result = await _staff.Aggregate<BsonDocument>(pipeline).FirstOrDefaultAsync();

        var counts = result?["counts"].AsBsonArray.FirstOrDefault()?.AsBsonDocument;
        var byPosition = result?["byPosition"].AsBsonArray ?? new BsonArray();
        var byDepartment = result?["byDepartment"].AsBsonArray ?? new BsonArray();

        return new StaffStatistics
        {
            TotalStaff = counts?["total"].ToInt32() ?? 0,
            ActiveStaff = counts?["active"].ToInt32() ?? 0,
            InactiveStaff = counts?["inactive"].ToInt32() ?? 0,
            FullTimeStaff = counts?["fullTime"].ToInt32() ?? 0,
            PartTimeStaff = counts?["partTime"].ToInt32() ?? 0,
            ContractStaff = counts?["contract"].ToInt32() ?? 0,
            StaffByPosition = byPosition
                .Select(b => b.AsBsonDocument)
                .Where(b => b["_id"] != BsonNull.Value)
                .ToDictionary(b => b["_id"].AsString, b => b["count"].ToInt32()),
            StaffByDepartment = byDepartment
                .Select(b => b.AsBsonDocument)
                .Where(b => b["_id"] != BsonNull.Value)
                .ToDictionary(b => b["_id"].AsString, b => b["count"].ToInt32())
        };
    }

    #endregion

    #region Order Operations

    // Create new order
    public async Task<Order> CreateOrderAsync(Order order)
    {
        if (WelcomeCouponPolicy.IsWelcome(order.CouponCode) && order.DiscountAmount > 0)
        {
            order.WelcomeCouponRedeemed = true;
            await WelcomeCouponPolicy.EnsureIndexAsync(_orders);
            try
            {
                await _orders.InsertOneAsync(order);
            }
            catch (MongoWriteException ex) when (WelcomeCouponPolicy.IsDuplicateRedemption(ex))
            {
                throw new WelcomeCouponAlreadyUsedException();
            }
        }
        else
        {
            await _orders.InsertOneAsync(order);
        }
        return order;
    }

    public async Task<bool> HasUsedWelcomeCouponAsync(string userId) =>
        await _orders.Find(WelcomeCouponPolicy.ActiveRedemptionFilter() &
            Builders<Order>.Filter.Eq(order => order.UserId, userId)).AnyAsync();

    // Get user's orders (excludes RazorpaySignature � use GetOrderByIdAsync for full document)
    public async Task<List<Order>> GetUserOrdersAsync(string userId, int? page = null, int? pageSize = null)
    {
        var fluent = _orders
            .Find(x => x.UserId == userId && x.IsDeleted != true)
            .SortByDescending(x => x.CreatedAt)
            .Project<Order>(_orderListProjection);

        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<long> GetUserOrdersCountAsync(string userId)
    {
        return await _orders.CountDocumentsAsync(x => x.UserId == userId && x.IsDeleted != true);
    }

    // Get all orders (admin) - optionally filtered by outlet (excludes RazorpaySignature)
    public async Task<List<Order>> GetAllOrdersAsync(string? outletId = null, int? page = null, int? pageSize = null, DateTime? startDate = null, DateTime? endExclusive = null)
    {
        var notDeleted = Builders<Order>.Filter.Ne(o => o.IsDeleted, true);
        var filter = outletId != null
            ? Builders<Order>.Filter.Eq(o => o.OutletId, outletId) & notDeleted
            : notDeleted;
        if (startDate.HasValue || endExclusive.HasValue)
            filter &= Helpers.OrderDateHelper.CreatedInRange(startDate, endExclusive);
        var fluent = _orders.Find(filter).SortByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Project<Order>(_orderListProjection);

        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<List<Order>> GetDashboardOrdersAsync(string outletId, DateTime startDate, DateTime endExclusive, int page, int pageSize)
    {
        var builder = Builders<Order>.Filter;
        var kitchen = builder.In(order => order.Status, new[] { "pending", "confirmed", "preparing", "ready" });
        var delivery = builder.Eq(order => order.OrderType, "delivery")
            & builder.Nin(order => order.Status, new[] { "delivered", "cancelled", "rejected" });
        var reconciliation = builder.Eq(order => order.PaymentStatus, "pending_verification")
            & builder.Nin(order => order.Status, new[] { "cancelled", "rejected" });
        var filter = builder.Eq(order => order.OutletId, outletId)
            & builder.Ne(order => order.IsDeleted, true)
            & (Helpers.OrderDateHelper.CreatedInRange(startDate, endExclusive) | kitchen | delivery | reconciliation);
        return await _orders.Find(filter).SortByDescending(order => order.CreatedAt).ThenByDescending(order => order.Id)
            .Project<Order>(_orderListProjection).Skip((page - 1) * pageSize).Limit(pageSize).ToListAsync();
    }

    public async Task<long> GetAllOrdersCountAsync(string? outletId = null, DateTime? startDate = null, DateTime? endExclusive = null)
    {
        var notDeleted = Builders<Order>.Filter.Ne(o => o.IsDeleted, true);
        var filter = outletId != null
            ? Builders<Order>.Filter.Eq(o => o.OutletId, outletId) & notDeleted
            : notDeleted;
        if (startDate.HasValue || endExclusive.HasValue)
            filter &= Helpers.OrderDateHelper.CreatedInRange(startDate, endExclusive);
        return await _orders.CountDocumentsAsync(filter);
    }

    // Get order by ID
    public async Task<Order?> GetOrderByIdAsync(string orderId)
    {
        return await _orders.Find(x => x.Id == orderId && x.IsDeleted != true).FirstOrDefaultAsync();
    }

    public async Task<List<Order>> GetOrdersByIdsAsync(IReadOnlyCollection<string> orderIds)
    {
        var filter = Builders<Order>.Filter.In(order => order.Id, orderIds)
            & Builders<Order>.Filter.Ne(order => order.IsDeleted, true);
        return await _orders.Find(filter).ToListAsync();
    }

    // Update order status
    public async Task<bool> UpdateOrderStatusAsync(string orderId, string status)
    {
        var update = Builders<Order>.Update
            .Set(x => x.Status, status)
            .Set(x => x.UpdatedAt, GetIstNow());

        // If status is delivered, set completedAt
        if (status == "delivered")
        {
            update = update.Set(x => x.CompletedAt, GetIstNow()).Set(x => x.CompletedAtIsUtc, false);
        }

        var result = await _orders.UpdateOneAsync(x => x.Id == orderId, update);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryUpdateOrderStatusAsync(
        string orderId,
        IReadOnlyCollection<string> expectedStatuses,
        string status)
    {
        if (expectedStatuses.Count == 0) return false;

        var update = Builders<Order>.Update
            .Set(x => x.Status, status)
            .Set(x => x.UpdatedAt, GetIstNow());
        if (status == "delivered")
        {
            update = update.Set(x => x.CompletedAt, GetIstNow()).Set(x => x.CompletedAtIsUtc, false);
        }

        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(x => x.Id, orderId),
            Builders<Order>.Filter.In(x => x.Status, expectedStatuses),
            Builders<Order>.Filter.Ne(x => x.IsDeleted, true));
        var result = await _orders.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }

    public async Task<string> GetNextDineInKotNumberAsync(string outletId)
    {
        var day = GetIstNow().ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var sequenceId = $"dine-in-kot:{outletId}:{day}";
        var counters = _database.GetCollection<BsonDocument>("SequenceCounters");
        var filter = Builders<BsonDocument>.Filter.Eq("_id", sequenceId);
        var update = Builders<BsonDocument>.Update
            .Inc("value", 1)
            .SetOnInsert("outletId", outletId)
            .SetOnInsert("businessDate", day);
        var options = new FindOneAndUpdateOptions<BsonDocument>
        {
            IsUpsert = true,
            ReturnDocument = ReturnDocument.After
        };

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var counter = await counters.FindOneAndUpdateAsync(filter, update, options);
                if (counter == null || !counter.TryGetValue("value", out var value))
                    throw new InvalidOperationException($"Could not allocate a KOT sequence for outlet {outletId}");

                return $"KOT-{day}-{outletId.ToUpperInvariant()}-{value.ToInt64():D4}";
            }
            catch (MongoWriteException ex) when (
                ex.WriteError?.Category == ServerErrorCategory.DuplicateKey && attempt < 2)
            {
                // A concurrent first use can race while MongoDB creates the upserted counter.
            }
        }

        throw new InvalidOperationException($"Could not allocate a KOT sequence for outlet {outletId}");
    }

    public async Task<bool> TryReviewQrDineInOrderAsync(
        string orderId,
        string outletId,
        string decision,
        string userId,
        string? reason,
        string? kotNumber)
    {
        var isApproval = string.Equals(decision, "approved", StringComparison.Ordinal);
        if (!isApproval && !string.Equals(decision, "rejected", StringComparison.Ordinal))
            throw new ArgumentException("Decision must be approved or rejected", nameof(decision));

        var now = GetIstNow();
        var update = Builders<Order>.Update
            .Set(x => x.Status, isApproval ? "pending" : "cancelled")
            .Set(x => x.ApprovalStatus, decision)
            .Set(x => x.UpdatedAt, now);

        if (isApproval)
        {
            update = update
                .Set(x => x.ApprovedByUserId, userId)
                .Set(x => x.ApprovedAt, now)
                .Set(x => x.KotNumber, kotNumber)
                .Unset(x => x.RejectedByUserId)
                .Unset(x => x.RejectedAt)
                .Unset(x => x.RejectionReason);
        }
        else
        {
            update = update
                .Set(x => x.RejectedByUserId, userId)
                .Set(x => x.RejectedAt, now)
                .Set(x => x.RejectionReason, reason);
        }

        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(x => x.Id, orderId),
            Builders<Order>.Filter.Eq(x => x.OutletId, outletId),
            Builders<Order>.Filter.Eq(x => x.OrderType, "dine-in"),
            Builders<Order>.Filter.Eq(x => x.DineInOrderSource, "qr"),
            Builders<Order>.Filter.Eq(x => x.ApprovalStatus, "pending"),
            Builders<Order>.Filter.Eq(x => x.Status, "awaiting_waiter_approval"),
            Builders<Order>.Filter.Ne(x => x.IsDeleted, true));
        var result = await _orders.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }

    public async Task<bool> TryEditPendingQrDineInOrderAsync(Order order)
    {
        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(x => x.Id, order.Id),
            Builders<Order>.Filter.Eq(x => x.OutletId, order.OutletId),
            Builders<Order>.Filter.Eq(x => x.OrderType, "dine-in"),
            Builders<Order>.Filter.Eq(x => x.DineInOrderSource, "qr"),
            Builders<Order>.Filter.Eq(x => x.ApprovalStatus, "pending"),
            Builders<Order>.Filter.Eq(x => x.Status, "awaiting_waiter_approval"),
            Builders<Order>.Filter.Ne(x => x.IsDeleted, true));
        var result = await _orders.ReplaceOneAsync(filter, order);
        return result.ModifiedCount == 1;
    }

    public async Task<bool> TryQueueDineInKotReprintAsync(string orderId, string outletId, string userId)
    {
        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(x => x.Id, orderId),
            Builders<Order>.Filter.Eq(x => x.OutletId, outletId),
            Builders<Order>.Filter.Eq(x => x.OrderType, "dine-in"),
            Builders<Order>.Filter.Ne(x => x.KotNumber, null),
            Builders<Order>.Filter.In(x => x.Status, new[] { "pending", "confirmed", "preparing", "ready", "served" }),
            Builders<Order>.Filter.Ne(x => x.IsDeleted, true));
        var now = GetIstNow();
        var update = Builders<Order>.Update
            .Inc(x => x.KotReprintCount, 1)
            .Set(x => x.LastKotReprintedAt, now)
            .Set(x => x.LastKotReprintedByUserId, userId)
            .Set(x => x.UpdatedAt, now);
        var result = await _orders.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }

    public async Task<bool> TryCancelDineInKotAsync(
        string orderId,
        string outletId,
        IReadOnlyCollection<string> expectedStatuses,
        string userId,
        string reason)
    {
        if (expectedStatuses.Count == 0) return false;
        var now = GetIstNow();
        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(x => x.Id, orderId),
            Builders<Order>.Filter.Eq(x => x.OutletId, outletId),
            Builders<Order>.Filter.Eq(x => x.OrderType, "dine-in"),
            Builders<Order>.Filter.Ne(x => x.KotNumber, null),
            Builders<Order>.Filter.In(x => x.Status, expectedStatuses),
            Builders<Order>.Filter.Ne(x => x.IsDeleted, true));
        var update = Builders<Order>.Update
            .Set(x => x.Status, "cancelled")
            .Set(x => x.KotCancelledAt, now)
            .Set(x => x.KotCancelledByUserId, userId)
            .Set(x => x.KotCancellationReason, reason)
            .Set(x => x.UpdatedAt, now);
        var result = await _orders.UpdateOneAsync(filter, update);
        return result.ModifiedCount == 1;
    }

    // Replace full order document
    public async Task<bool> UpdateOrderAsync(Order order)
    {
        var result = await _orders.ReplaceOneAsync(x => x.Id == order.Id, order);
        return result.ModifiedCount > 0;
    }

    // Update payment status after UPI or cash confirmation.
    public async Task<bool> UpdatePaymentStatusAsync(string orderId, string paymentStatus)
    {
        var update = Builders<Order>.Update
            .Set(x => x.PaymentStatus, paymentStatus)
            .Set(x => x.UpdatedAt, GetIstNow());

        var result = await _orders.UpdateOneAsync(x => x.Id == orderId, update);
        return result.ModifiedCount > 0;
    }

    // Update receipt image URL on order
    public async Task<bool> UpdateReceiptImageUrlAsync(string orderId, string? receiptImageUrl)
    {
        var update = Builders<Order>.Update
            .Set(x => x.ReceiptImageUrl, receiptImageUrl)
            .Set(x => x.UpdatedAt, GetIstNow());

        var result = await _orders.UpdateOneAsync(x => x.Id == orderId, update);
        return result.ModifiedCount > 0;
    }

    public async Task<OrderIssue> CreateOrderIssueAsync(OrderIssue issue)
    {
        await _orderIssues.InsertOneAsync(issue);
        return issue;
    }

    public async Task<List<OrderIssue>> GetOrderIssuesAsync(string orderId)
    {
        return await _orderIssues.Find(x => x.OrderId == orderId)
            .SortByDescending(x => x.CreatedAt)
            .ToListAsync();
    }

    public async Task<bool> UpdateOrderIssueStatusAsync(string orderId, string issueId, string status, string? resolutionNotes = null, bool refundProcessed = false)
    {
        var update = Builders<OrderIssue>.Update
            .Set(x => x.Status, status)
            .Set(x => x.ResolutionNotes, resolutionNotes)
            .Set(x => x.RefundProcessed, refundProcessed)
            .Set(x => x.UpdatedAt, GetIstNow());

        if (status == "resolved" || status == "closed")
        {
            update = update.Set(x => x.ResolvedAt, GetIstNow());
        }

        var result = await _orderIssues.UpdateOneAsync(
            x => x.Id == issueId && x.OrderId == orderId,
            update);

        return result.ModifiedCount > 0;
    }

    #endregion

    #region Loyalty Operations

    // Get or create loyalty account for user
    public async Task<LoyaltyAccount> GetOrCreateLoyaltyAccountAsync(string userId, string username)
    {
        var account = await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
        var user = await _users.Find(x => x.Id == userId).FirstOrDefaultAsync();
        
        if (account == null)
        {
            account = new LoyaltyAccount
            {
                UserId = userId,
                Username = username,
                CurrentPoints = 0,
                TotalPointsEarned = 0,
                TotalPointsRedeemed = 0,
                Tier = "Bronze",
                ReferralCode = await GenerateUniqueReferralCodeAsync(),
                LoyaltyCardNumber = GenerateLoyaltyCardNumber(),
                DateOfBirth = user?.DateOfBirth?.Date,
                CreatedAt = GetIstNow(),
                UpdatedAt = GetIstNow()
            };
            await _loyaltyAccounts.InsertOneAsync(account);
        }
        else if (string.IsNullOrEmpty(account.ReferralCode) || string.IsNullOrEmpty(account.LoyaltyCardNumber) || (!account.DateOfBirth.HasValue && user?.DateOfBirth.HasValue == true))
        {
            // Backfill referral code and card number for existing accounts
            if (string.IsNullOrEmpty(account.ReferralCode))
                account.ReferralCode = await GenerateUniqueReferralCodeAsync();
            if (string.IsNullOrEmpty(account.LoyaltyCardNumber))
                account.LoyaltyCardNumber = GenerateLoyaltyCardNumber();
            if (!account.DateOfBirth.HasValue && user?.DateOfBirth.HasValue == true)
                account.DateOfBirth = user.DateOfBirth.Value.Date;
            account.UpdatedAt = GetIstNow();
            await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == account.Id, account);
        }
        
        return account;
    }

    // Get loyalty account by user ID
    public async Task<LoyaltyAccount?> GetLoyaltyAccountByUserIdAsync(string userId)
    {
        return await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
    }

    // Get all loyalty accounts (admin)
    public async Task<List<LoyaltyAccount>> GetAllLoyaltyAccountsAsync(int? page = null, int? pageSize = null)
    {
        var fluent = _loyaltyAccounts
            .Find(_ => true)
            .SortByDescending(x => x.CurrentPoints);
        
        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();
        
        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<long> GetAllLoyaltyAccountsCountAsync()
    {
        return await _loyaltyAccounts.CountDocumentsAsync(_ => true);
    }

    // Award points to user (with tier multiplier and expiry)
    public async Task<LoyaltyAccount?> AwardPointsAsync(string userId, int points, string description, string? orderId = null)
    {
        return await AwardPointsInternalAsync(userId, points, description, orderId, applyTierMultiplier: true);
    }

    // Award exact points to user (no tier multiplier)
    public async Task<LoyaltyAccount?> AwardExactPointsAsync(string userId, int points, string description, string? orderId = null)
    {
        return await AwardPointsInternalAsync(userId, points, description, orderId, applyTierMultiplier: false);
    }

    private async Task<LoyaltyAccount?> AwardPointsInternalAsync(string userId, int points, string description, string? orderId, bool applyTierMultiplier)
    {
        var account = await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
        if (account == null) return null;

        double multiplier = applyTierMultiplier ? GetTierMultiplier(account.Tier) : 1.0;
        int adjustedPoints = (int)Math.Floor(points * multiplier);
        if (adjustedPoints <= 0)
        {
            return account;
        }

        // Update account
        account.CurrentPoints += adjustedPoints;
        account.TotalPointsEarned += adjustedPoints;
        account.UpdatedAt = GetIstNow();

        // Update tier based on total points earned
        account.Tier = CalculateTier(account.TotalPointsEarned);

        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == account.Id, account);

        // Create transaction record with 1-year expiry
        var txDescription = multiplier > 1.0
            ? $"{description} (�{multiplier} {account.Tier} bonus)"
            : description;

        var transaction = new PointsTransaction
        {
            UserId = userId,
            Points = adjustedPoints,
            Type = "earned",
            Description = txDescription,
            OrderId = orderId,
            ExpiresAt = GetIstNow().AddYears(1),
            CreatedAt = GetIstNow()
        };
        await _transactions.InsertOneAsync(transaction);

        return account;
    }

    // Redeem points for reward
    public async Task<(bool Success, string Message, LoyaltyAccount? Account)> RedeemRewardAsync(string userId, string rewardId)
    {
        var account = await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
        if (account == null)
            return (false, "Loyalty account not found", null);

        var reward = await _rewards.Find(x => x.Id == rewardId && x.IsActive && x.IsDeleted != true).FirstOrDefaultAsync();
        if (reward == null)
            return (false, "Reward not found or inactive", null);

        if (reward.ExpiresAt.HasValue && reward.ExpiresAt.Value < GetIstNow())
            return (false, "Reward has expired", null);

        if (account.CurrentPoints < reward.PointsCost)
            return (false, $"Insufficient points. Need {reward.PointsCost}, have {account.CurrentPoints}", null);

        // Deduct points
        account.CurrentPoints -= reward.PointsCost;
        account.TotalPointsRedeemed += reward.PointsCost;
        account.UpdatedAt = GetIstNow();

        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == account.Id, account);

        // Create transaction record
        var transaction = new PointsTransaction
        {
            UserId = userId,
            Points = -reward.PointsCost,
            Type = "redeemed",
            Description = $"Redeemed: {reward.Name}",
            RewardId = rewardId,
            CreatedAt = GetIstNow()
        };
        await _transactions.InsertOneAsync(transaction);

        return (true, $"Successfully redeemed {reward.Name}", account);
    }

    // Get user's transaction history
    public async Task<List<PointsTransaction>> GetUserTransactionsAsync(string userId)
    {
        return await _transactions
            .Find(x => x.UserId == userId)
            .SortByDescending(x => x.CreatedAt)
            .ToListAsync();
    }

    // Get loyalty account by user ID (alias)
    public async Task<LoyaltyAccount?> GetLoyaltyAccountAsync(string userId)
    {
        return await GetLoyaltyAccountByUserIdAsync(userId);
    }

    // Deduct loyalty points for checkout
    public async Task<bool> DeductLoyaltyPointsAsync(string userId, int points, string description, string? orderId = null)
    {
        if (points <= 0) return false;

        var filter = Builders<LoyaltyAccount>.Filter.And(
            Builders<LoyaltyAccount>.Filter.Eq(x => x.UserId, userId),
            Builders<LoyaltyAccount>.Filter.Gte(x => x.CurrentPoints, points));
        var update = Builders<LoyaltyAccount>.Update
            .Inc(x => x.CurrentPoints, -points)
            .Inc(x => x.TotalPointsRedeemed, points)
            .Set(x => x.UpdatedAt, GetIstNow());

        var result = await _loyaltyAccounts.UpdateOneAsync(filter, update);
        if (result.ModifiedCount == 0) return false;

        var transaction = new PointsTransaction
        {
            UserId = userId,
            Points = -points,
            Type = "redeemed",
            Description = description,
            OrderId = orderId,
            CreatedAt = GetIstNow()
        };
        await _transactions.InsertOneAsync(transaction);

        return true;
    }

    public async Task<bool> RestoreLoyaltyPointsAsync(string userId, int points, string description, string? orderId = null)
    {
        if (points <= 0) return false;

        var update = Builders<LoyaltyAccount>.Update
            .Inc(x => x.CurrentPoints, points)
            .Inc(x => x.TotalPointsRedeemed, -points)
            .Set(x => x.UpdatedAt, GetIstNow());
        var result = await _loyaltyAccounts.UpdateOneAsync(x => x.UserId == userId, update);
        if (result.ModifiedCount == 0) return false;

        await _transactions.InsertOneAsync(new PointsTransaction
        {
            UserId = userId,
            Points = points,
            Type = "refund",
            Description = description,
            OrderId = orderId,
            CreatedAt = GetIstNow()
        });
        return true;
    }

    // Get all transactions (admin)
    public async Task<List<PointsTransaction>> GetAllTransactionsAsync()
    {
        return await _transactions
            .Find(_ => true)
            .SortByDescending(x => x.CreatedAt)
            .ToListAsync();
    }

    // Get all available rewards (cached)
    public async Task<List<Reward>> GetActiveRewardsAsync()
    {
        const string cacheKey = "active_rewards";
        if (_cache.TryGetValue(cacheKey, out List<Reward>? cached) && cached != null)
            return cached;

        var now = GetIstNow();
        var result = await _rewards
            .Find(x => x.IsActive && x.IsDeleted != true && (!x.ExpiresAt.HasValue || x.ExpiresAt.Value > now))
            .SortBy(x => x.PointsCost)
            .ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    // Get all rewards (admin)
    public async Task<List<Reward>> GetAllRewardsAsync()
    {
        return await _rewards
            .Find(r => r.IsDeleted != true)
            .SortBy(x => x.PointsCost)
            .ToListAsync();
    }

    // Create reward (admin)
    public async Task<Reward> CreateRewardAsync(Reward reward)
    {
        reward.CreatedAt = GetIstNow();
        await _rewards.InsertOneAsync(reward);
        _cache.Remove("active_rewards");
        return reward;
    }

    // Update reward (admin)
    public async Task<bool> UpdateRewardAsync(string id, Reward reward)
    {
        var update = Builders<Reward>.Update
            .Set(x => x.Name, reward.Name)
            .Set(x => x.Description, reward.Description)
            .Set(x => x.PointsCost, reward.PointsCost)
            .Set(x => x.Icon, reward.Icon)
            .Set(x => x.IsActive, reward.IsActive)
            .Set(x => x.ExpiresAt, reward.ExpiresAt);

        var result = await _rewards.UpdateOneAsync(x => x.Id == id && x.IsDeleted != true, update);
        _cache.Remove("active_rewards");
        return result.MatchedCount > 0;
    }

    // Delete reward (admin)
    public async Task<bool> DeleteRewardAsync(string id)
    {
        var update = Builders<Reward>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _rewards.UpdateOneAsync(x => x.Id == id && x.IsDeleted != true, update);
        _cache.Remove("active_rewards");
        return result.ModifiedCount > 0;
    }

    // --- Points Transfer ---
    public async Task<(bool Success, string Message)> TransferPointsAsync(string fromUserId, string toUsername, int points)
    {
        if (points < 10)
            return (false, "Minimum transfer is 10 points");

        var fromAccount = await _loyaltyAccounts.Find(x => x.UserId == fromUserId).FirstOrDefaultAsync();
        if (fromAccount == null)
            return (false, "Your loyalty account not found");

        if (fromAccount.CurrentPoints < points)
            return (false, $"Insufficient points. You have {fromAccount.CurrentPoints} points");

        // Find recipient by username
        var toUser = await _users.Find(x => x.Username == toUsername).FirstOrDefaultAsync();
        if (toUser == null)
            return (false, "Recipient user not found");

        if (toUser.Id == fromUserId)
            return (false, "Cannot transfer points to yourself");

        var toAccount = await _loyaltyAccounts.Find(x => x.UserId == toUser.Id).FirstOrDefaultAsync();
        if (toAccount == null)
            return (false, "Recipient has no loyalty account");

        var now = GetIstNow();

        // Deduct from sender
        fromAccount.CurrentPoints -= points;
        fromAccount.UpdatedAt = now;
        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == fromAccount.Id, fromAccount);

        // Add to recipient
        toAccount.CurrentPoints += points;
        toAccount.UpdatedAt = now;
        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == toAccount.Id, toAccount);

        // Create transaction records
        await _transactions.InsertOneAsync(new PointsTransaction
        {
            UserId = fromUserId,
            Points = -points,
            Type = "transferred",
            Description = $"Transferred {points} pts to {toUsername}",
            CreatedAt = now
        });

        await _transactions.InsertOneAsync(new PointsTransaction
        {
            UserId = toUser.Id!,
            Points = points,
            Type = "received",
            Description = $"Received {points} pts from {fromAccount.Username}",
            ExpiresAt = now.AddYears(1),
            CreatedAt = now
        });

        return (true, $"Successfully transferred {points} points to {toUsername}");
    }

    // --- Referral Program ---
    public async Task<LoyaltyAccount?> GetLoyaltyAccountByReferralCodeAsync(string referralCode)
    {
        return await _loyaltyAccounts.Find(x => x.ReferralCode == referralCode).FirstOrDefaultAsync();
    }

    public async Task<(bool Success, string Message)> ApplyReferralCodeAsync(string userId, string referralCode)
    {
        var account = await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
        if (account == null)
            return (false, "Loyalty account not found");

        if (!string.IsNullOrEmpty(account.ReferredBy))
            return (false, "You have already used a referral code");

        var referrer = await GetLoyaltyAccountByReferralCodeAsync(referralCode);
        if (referrer == null)
            return (false, "Invalid referral code");

        if (referrer.UserId == userId)
            return (false, "Cannot use your own referral code");

        var referralConfig = await GetReferralRewardConfigAsync();
        var refereeBonusPoints = referralConfig.IsActive ? Math.Max(0, referralConfig.RefereePoints) : 0;
        var referrerBonusPoints = referralConfig.IsActive ? Math.Max(0, referralConfig.ReferrerPoints) : 0;
        var now = GetIstNow();

        // Mark this user as referred and apply referee bonus.
        account.ReferredBy = referrer.UserId;
        account.CurrentPoints += refereeBonusPoints;
        account.TotalPointsEarned += refereeBonusPoints;
        account.Tier = CalculateTier(account.TotalPointsEarned);
        account.UpdatedAt = now;
        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == account.Id, account);

        if (refereeBonusPoints > 0)
        {
            await _transactions.InsertOneAsync(new PointsTransaction
            {
                UserId = userId,
                Points = refereeBonusPoints,
                Type = "earned",
                Description = $"Referral bonus - referred by {referrer.Username}",
                ExpiresAt = now.AddYears(1),
                CreatedAt = now
            });
        }

        // Award referrer bonus.
        referrer.CurrentPoints += referrerBonusPoints;
        referrer.TotalPointsEarned += referrerBonusPoints;
        referrer.TotalReferrals += 1;
        referrer.Tier = CalculateTier(referrer.TotalPointsEarned);
        referrer.UpdatedAt = now;
        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == referrer.Id, referrer);

        if (referrerBonusPoints > 0)
        {
            await _transactions.InsertOneAsync(new PointsTransaction
            {
                UserId = referrer.UserId,
                Points = referrerBonusPoints,
                Type = "earned",
                Description = $"Referral bonus - {account.Username} joined using your code",
                ExpiresAt = now.AddYears(1),
                CreatedAt = now
            });
        }

        if (!referralConfig.IsActive)
        {
            return (true, "Referral applied successfully.");
        }

        return (true, $"Referral applied! You earned {refereeBonusPoints} bonus points. {referrer.Username} earned {referrerBonusPoints} points.");
    }

    // --- Birthday Rewards ---
    public async Task<(bool Success, string Message)> SetBirthdayAsync(string userId, DateTime dateOfBirth)
    {
        var account = await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
        if (account == null)
            return (false, "Loyalty account not found");

        if (account.DateOfBirth.HasValue)
            return (false, "Birthday is already set and cannot be changed");

        // Basic validation
        var now = GetIstNow();
        var age = now.Year - dateOfBirth.Year;
        if (dateOfBirth > now.AddYears(-age)) age--;
        if (age < 5 || age > 120)
            return (false, "Please enter a valid date of birth");

        account.DateOfBirth = dateOfBirth.Date;
        account.UpdatedAt = now;
        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == account.Id, account);

        return (true, "Birthday set successfully!");
    }

    public async Task<(bool Awarded, int Points)> CheckAndAwardBirthdayBonusAsync(string userId)
    {
        var account = await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
        if (account == null || !account.DateOfBirth.HasValue)
            return (false, 0);

        var now = GetIstNow();
        var today = now.Date;
        var birthday = account.DateOfBirth.Value;

        // Check if today is user's birthday
        if (birthday.Month != today.Month || birthday.Day != today.Day)
            return (false, 0);

        // Check if already awarded this year
        if (account.LastBirthdayRewardYear.HasValue && account.LastBirthdayRewardYear.Value == today.Year)
            return (false, 0);

        // Tier-based birthday bonus
        int bonusPoints = GetBirthdayBonusPoints(account.Tier);

        account.CurrentPoints += bonusPoints;
        account.TotalPointsEarned += bonusPoints;
        account.LastBirthdayRewardYear = today.Year;
        account.Tier = CalculateTier(account.TotalPointsEarned);
        account.UpdatedAt = now;
        await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == account.Id, account);

        await _transactions.InsertOneAsync(new PointsTransaction
        {
            UserId = userId,
            Points = bonusPoints,
            Type = "earned",
            Description = $"?? Happy Birthday! {account.Tier} tier bonus",
            ExpiresAt = now.AddYears(1),
            CreatedAt = now
        });

        return (true, bonusPoints);
    }

    public bool IsBirthdayBonusAvailable(LoyaltyAccount account)
    {
        if (!account.DateOfBirth.HasValue) return false;
        var today = GetIstNow().Date;
        if (account.DateOfBirth.Value.Month != today.Month || account.DateOfBirth.Value.Day != today.Day)
            return false;
        if (account.LastBirthdayRewardYear.HasValue && account.LastBirthdayRewardYear.Value == today.Year)
            return false;
        return true;
    }

    public int GetBirthdayBonusPoints(string tier)
    {
        var normalized = NormalizeTierName(tier);
        return GetTierRulesSnapshot()
            .FirstOrDefault(r => NormalizeTierName(r.Tier) == normalized)?.BirthdayBonusPoints ?? 50;
    }

    public async Task<ReferralRewardConfig> GetReferralRewardConfigAsync()
    {
        if (_referralConfigCache != null)
        {
            return _referralConfigCache;
        }

        var config = await _referralRewardConfigs
            .Find(_ => true)
            .SortByDescending(x => x.UpdatedAt)
            .FirstOrDefaultAsync();

        if (config == null)
        {
            config = BuildDefaultReferralRewardConfig();
            await _referralRewardConfigs.InsertOneAsync(config);
        }
        else
        {
            config.ReferrerPoints = Math.Max(0, config.ReferrerPoints);
            config.RefereePoints = Math.Max(0, config.RefereePoints);
        }

        lock (_referralConfigLock)
        {
            _referralConfigCache = config;
        }

        return config;
    }

    public async Task<ReferralRewardConfig> UpdateReferralRewardConfigAsync(UpdateReferralRewardConfigRequest request)
    {
        var sanitized = new ReferralRewardConfig
        {
            ReferrerPoints = Math.Max(0, request.ReferrerPoints),
            RefereePoints = Math.Max(0, request.RefereePoints),
            IsActive = request.IsActive,
            UpdatedAt = GetIstNow()
        };

        var existing = await _referralRewardConfigs.Find(_ => true).FirstOrDefaultAsync();
        if (existing == null)
        {
            await _referralRewardConfigs.InsertOneAsync(sanitized);
        }
        else
        {
            sanitized.Id = existing.Id;
            await _referralRewardConfigs.ReplaceOneAsync(x => x.Id == existing.Id, sanitized);
        }

        lock (_referralConfigLock)
        {
            _referralConfigCache = sanitized;
        }

        return sanitized;
    }

    // --- Points Expiry ---
    public async Task<int> ProcessExpiredPointsAsync(string userId)
    {
        var now = GetIstNow();
        var expiredTransactions = await _transactions
            .Find(x => x.UserId == userId && x.Type == "earned" && !x.IsExpired
                && x.ExpiresAt.HasValue && x.ExpiresAt <= now)
            .ToListAsync();

        if (!expiredTransactions.Any()) return 0;

        int totalExpired = expiredTransactions.Sum(x => x.Points);

        // Mark each transaction as expired
        var expiredIds = expiredTransactions.Select(x => x.Id).ToList();
        await _transactions.UpdateManyAsync(
            x => expiredIds.Contains(x.Id),
            Builders<PointsTransaction>.Update.Set(x => x.IsExpired, true)
        );

        // Create expired transaction record
        await _transactions.InsertOneAsync(new PointsTransaction
        {
            UserId = userId,
            Points = -totalExpired,
            Type = "expired",
            Description = $"{totalExpired} points expired",
            CreatedAt = now
        });

        // Deduct from account
        var account = await _loyaltyAccounts.Find(x => x.UserId == userId).FirstOrDefaultAsync();
        if (account != null)
        {
            account.CurrentPoints = Math.Max(0, account.CurrentPoints - totalExpired);
            account.UpdatedAt = now;
            await _loyaltyAccounts.ReplaceOneAsync(x => x.Id == account.Id, account);
        }

        return totalExpired;
    }

    public async Task<(int ExpiringPoints, DateTime? NextExpiryDate)> GetExpiringPointsInfoAsync(string userId)
    {
        var now = GetIstNow();
        var thirtyDaysFromNow = now.AddDays(30);

        var expiringSoon = await _transactions
            .Find(x => x.UserId == userId && x.Type == "earned" && !x.IsExpired
                && x.ExpiresAt.HasValue && x.ExpiresAt > now && x.ExpiresAt <= thirtyDaysFromNow)
            .ToListAsync();

        if (!expiringSoon.Any()) return (0, null);

        return (expiringSoon.Sum(x => x.Points), expiringSoon.Min(x => x.ExpiresAt));
    }

    // --- Tier Helpers ---
    public double GetTierMultiplier(string tier)
    {
        var normalized = NormalizeTierName(tier);
        return GetTierRulesSnapshot()
            .FirstOrDefault(r => NormalizeTierName(r.Tier) == normalized)?.Multiplier ?? 1.0;
    }

    public string[] GetTierBenefits(string tier)
    {
        var normalized = NormalizeTierName(tier);
        return GetTierRulesSnapshot()
            .FirstOrDefault(r => NormalizeTierName(r.Tier) == normalized)?.Benefits?.ToArray()
            ?? Array.Empty<string>();
    }

    // --- Code Generation Helpers ---
    private async Task<string> GenerateUniqueReferralCodeAsync()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var random = new Random();
        string code;
        do
        {
            code = new string(Enumerable.Range(0, 8).Select(_ => chars[random.Next(chars.Length)]).ToArray());
        } while (await _loyaltyAccounts.Find(x => x.ReferralCode == code).AnyAsync());
        return code;
    }

    private string GenerateLoyaltyCardNumber()
    {
        return $"MTC-{Guid.NewGuid().ToString("N")[..8].ToUpper()}";
    }

    // Calculate tier based on total points earned
    private string CalculateTier(int totalPoints)
    {
        var rules = GetTierRulesSnapshot();
        var rule = rules
            .Where(r => r.IsActive && totalPoints >= r.MinPoints)
            .OrderByDescending(r => r.MinPoints)
            .ThenByDescending(r => r.DisplayOrder)
            .FirstOrDefault();

        return rule?.Tier ?? "Bronze";
    }

    public async Task<List<LoyaltyTierRule>> GetLoyaltyTierRulesAsync()
    {
        var defaults = BuildDefaultTierRules();
        var rules = await _loyaltyTierRules
            .Find(x => x.IsActive)
            .SortBy(x => x.MinPoints)
            .ThenBy(x => x.DisplayOrder)
            .ToListAsync();

        if (rules.Count == 0)
        {
            await _loyaltyTierRules.InsertManyAsync(defaults);
            rules = defaults;
        }

        lock (_tierRulesLock)
        {
            _tierRulesCache = rules
                .OrderBy(x => x.MinPoints)
                .ThenBy(x => x.DisplayOrder)
                .ToList();
        }

        return rules;
    }

    public async Task<bool> UpdateLoyaltyTierRulesAsync(List<LoyaltyTierRule> rules)
    {
        try
        {
            var sanitized = rules
                .Where(r => !string.IsNullOrWhiteSpace(r.Tier))
                .Select(r => new LoyaltyTierRule
                {
                    Tier = NormalizeTierName(r.Tier),
                    MinPoints = Math.Max(0, r.MinPoints),
                    Multiplier = Math.Max(1.0, Math.Round(r.Multiplier, 2)),
                    BirthdayBonusPoints = Math.Max(0, r.BirthdayBonusPoints),
                    Benefits = (r.Benefits ?? new List<string>())
                        .Select(b => (b ?? string.Empty).Trim())
                        .Where(b => !string.IsNullOrWhiteSpace(b))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    Color = string.IsNullOrWhiteSpace(r.Color) ? "#94a3b8" : r.Color.Trim(),
                    DisplayOrder = r.DisplayOrder,
                    IsActive = r.IsActive,
                    UpdatedAt = GetIstNow()
                })
                .OrderBy(r => r.MinPoints)
                .ThenBy(r => r.DisplayOrder)
                .ToList();

            if (sanitized.Count == 0)
            {
                return false;
            }

            await _loyaltyTierRules.DeleteManyAsync(FilterDefinition<LoyaltyTierRule>.Empty);
            await _loyaltyTierRules.InsertManyAsync(sanitized);

            lock (_tierRulesLock)
            {
                _tierRulesCache = sanitized;
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update loyalty tier rules");
            return false;
        }
    }

    public (string? NextTier, int? PointsToNextTier) GetNextTierInfo(int totalPoints)
    {
        var nextRule = GetTierRulesSnapshot()
            .Where(r => r.IsActive && r.MinPoints > totalPoints)
            .OrderBy(r => r.MinPoints)
            .ThenBy(r => r.DisplayOrder)
            .FirstOrDefault();

        if (nextRule == null)
        {
            return (null, null);
        }

        return (nextRule.Tier, Math.Max(0, nextRule.MinPoints - totalPoints));
    }

    private List<LoyaltyTierRule> GetTierRulesSnapshot()
    {
        if (_tierRulesCache != null && _tierRulesCache.Count > 0)
        {
            return _tierRulesCache;
        }

        lock (_tierRulesLock)
        {
            if (_tierRulesCache != null && _tierRulesCache.Count > 0)
            {
                return _tierRulesCache;
            }

            try
            {
                var rules = _loyaltyTierRules
                    .Find(x => x.IsActive)
                    .SortBy(x => x.MinPoints)
                    .ThenBy(x => x.DisplayOrder)
                    .ToList();

                _tierRulesCache = rules.Count > 0 ? rules : BuildDefaultTierRules();
            }
            catch
            {
                _tierRulesCache = BuildDefaultTierRules();
            }

            return _tierRulesCache;
        }
    }

    private static string NormalizeTierName(string tier)
    {
        var value = (tier ?? string.Empty).Trim();
        if (value.Equals("bronze", StringComparison.OrdinalIgnoreCase)) return "Bronze";
        if (value.Equals("silver", StringComparison.OrdinalIgnoreCase)) return "Silver";
        if (value.Equals("gold", StringComparison.OrdinalIgnoreCase)) return "Gold";
        if (value.Equals("platinum", StringComparison.OrdinalIgnoreCase)) return "Platinum";
        return value;
    }

    private static List<LoyaltyTierRule> BuildDefaultTierRules()
    {
        return new List<LoyaltyTierRule>
        {
            new LoyaltyTierRule
            {
                Tier = "Bronze",
                MinPoints = 0,
                Multiplier = 1.0,
                BirthdayBonusPoints = 50,
                Benefits = new List<string> { "1� points on every order", "Birthday 50 pts" },
                Color = "#cd7f32",
                DisplayOrder = 1,
                IsActive = true,
                UpdatedAt = GetIstNow()
            },
            new LoyaltyTierRule
            {
                Tier = "Silver",
                MinPoints = 500,
                Multiplier = 1.2,
                BirthdayBonusPoints = 100,
                Benefits = new List<string> { "1.2� points on every order", "Free packaging", "Birthday 100 pts" },
                Color = "#c0c0c0",
                DisplayOrder = 2,
                IsActive = true,
                UpdatedAt = GetIstNow()
            },
            new LoyaltyTierRule
            {
                Tier = "Gold",
                MinPoints = 1500,
                Multiplier = 1.5,
                BirthdayBonusPoints = 200,
                Benefits = new List<string> { "1.5� points on every order", "Free packaging", "Priority support", "Birthday 200 pts" },
                Color = "#ffd700",
                DisplayOrder = 3,
                IsActive = true,
                UpdatedAt = GetIstNow()
            },
            new LoyaltyTierRule
            {
                Tier = "Platinum",
                MinPoints = 3000,
                Multiplier = 2.0,
                BirthdayBonusPoints = 500,
                Benefits = new List<string> { "2� points on every order", "Free packaging", "Priority support", "Exclusive offers", "Birthday 500 pts" },
                Color = "#e5e4e2",
                DisplayOrder = 4,
                IsActive = true,
                UpdatedAt = GetIstNow()
            }
        };
    }

    private static ReferralRewardConfig BuildDefaultReferralRewardConfig()
    {
        return new ReferralRewardConfig
        {
            ReferrerPoints = 100,
            RefereePoints = 50,
            IsActive = true,
            UpdatedAt = GetIstNow()
        };
    }

    // Ensure database indexes for performance
    private async Task EnsureIndexesAsync()
    {
        _logger.LogInformation("Creating database indexes for performance optimization...");
        var indexCount = 0;

        // ========== Users Collection ==========
        try
        {
            // Username (unique)
            await _users.Indexes.CreateOneAsync(new CreateIndexModel<User>(
                Builders<User>.IndexKeys.Ascending(x => x.Username),
                new CreateIndexOptions { Name = "username_1", Unique = true, Background = true }
            ));
            indexCount++;

            // Email (unique)
            await _users.Indexes.CreateOneAsync(new CreateIndexModel<User>(
                Builders<User>.IndexKeys.Ascending(x => x.Email),
                new CreateIndexOptions { Name = "email_1", Unique = true, Background = true }
            ));
            indexCount++;

            // Phone number
            await _users.Indexes.CreateOneAsync(new CreateIndexModel<User>(
                Builders<User>.IndexKeys.Ascending(x => x.PhoneNumber),
                new CreateIndexOptions { Name = "phoneNumber_1", Background = true }
            ));
            indexCount++;

            // Role
            await _users.Indexes.CreateOneAsync(new CreateIndexModel<User>(
                Builders<User>.IndexKeys.Ascending(x => x.Role),
                new CreateIndexOptions { Name = "role_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ Users indexes: username, email, phoneNumber, role");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ Users indexes warning: {ex.Message}");
        }

        // ========== Orders Collection ==========
        try
        {
            // Compound index: userId + createdAt (most common query pattern)
            await _orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
                Builders<Order>.IndexKeys.Ascending(x => x.UserId).Descending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "userId_1_createdAt_-1", Background = true }
            ));
            indexCount++;

            // Status
            await _orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
                Builders<Order>.IndexKeys.Ascending(x => x.Status),
                new CreateIndexOptions { Name = "status_1", Background = true }
            ));
            indexCount++;

            // CreatedAt
            await _orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
                Builders<Order>.IndexKeys.Descending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "createdAt_-1", Background = true }
            ));
            indexCount++;

            // PaymentStatus
            await _orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
                Builders<Order>.IndexKeys.Ascending(x => x.PaymentStatus),
                new CreateIndexOptions { Name = "paymentStatus_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ Orders indexes: userId+createdAt, status, createdAt, paymentStatus");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ Orders indexes warning: {ex.Message}");
        }

        // ========== CafeMenu Collection ==========
        try
        {
            // CategoryId
            await _menu.Indexes.CreateOneAsync(new CreateIndexModel<CafeMenuItem>(
                Builders<CafeMenuItem>.IndexKeys.Ascending(x => x.CategoryId),
                new CreateIndexOptions { Name = "categoryId_1", Background = true }
            ));
            indexCount++;

            // SubCategoryId
            await _menu.Indexes.CreateOneAsync(new CreateIndexModel<CafeMenuItem>(
                Builders<CafeMenuItem>.IndexKeys.Ascending(x => x.SubCategoryId),
                new CreateIndexOptions { Name = "subCategoryId_1", Background = true }
            ));
            indexCount++;

            // Text index for name and description (full-text search)
            await _menu.Indexes.CreateOneAsync(new CreateIndexModel<CafeMenuItem>(
                Builders<CafeMenuItem>.IndexKeys.Text(x => x.Name).Text(x => x.Description),
                new CreateIndexOptions { Name = "name_text_description_text", Background = true }
            ));
            indexCount++;

            // OnlinePrice
            await _menu.Indexes.CreateOneAsync(new CreateIndexModel<CafeMenuItem>(
                Builders<CafeMenuItem>.IndexKeys.Ascending(x => x.OnlinePrice),
                new CreateIndexOptions { Name = "onlinePrice_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ CafeMenu indexes: categoryId, subCategoryId, text search, onlinePrice");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ CafeMenu indexes warning: {ex.Message}");
        }

        // ========== LoyaltyAccounts Collection ==========
        try
        {
            // UserId (unique)
            await _loyaltyAccounts.Indexes.CreateOneAsync(new CreateIndexModel<LoyaltyAccount>(
                Builders<LoyaltyAccount>.IndexKeys.Ascending(x => x.UserId),
                new CreateIndexOptions { Name = "userId_1", Unique = true, Background = true }
            ));
            indexCount++;

            // Tier
            await _loyaltyAccounts.Indexes.CreateOneAsync(new CreateIndexModel<LoyaltyAccount>(
                Builders<LoyaltyAccount>.IndexKeys.Ascending(x => x.Tier),
                new CreateIndexOptions { Name = "tier_1", Background = true }
            ));
            indexCount++;

            // CurrentPoints (descending for leaderboards)
            await _loyaltyAccounts.Indexes.CreateOneAsync(new CreateIndexModel<LoyaltyAccount>(
                Builders<LoyaltyAccount>.IndexKeys.Descending(x => x.CurrentPoints),
                new CreateIndexOptions { Name = "currentPoints_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ LoyaltyAccounts indexes: userId, tier, currentPoints");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ LoyaltyAccounts indexes warning: {ex.Message}");
        }

        // ========== Offers Collection ==========
        try
        {
            // Code (unique)
            await _offers.Indexes.CreateOneAsync(new CreateIndexModel<Offer>(
                Builders<Offer>.IndexKeys.Ascending(x => x.Code),
                new CreateIndexOptions { Name = "code_1", Unique = true, Background = true }
            ));
            indexCount++;

            // Compound index: isActive + validTill
            await _offers.Indexes.CreateOneAsync(new CreateIndexModel<Offer>(
                Builders<Offer>.IndexKeys.Ascending(x => x.IsActive).Ascending(x => x.ValidTill),
                new CreateIndexOptions { Name = "isActive_1_validTill_1", Background = true }
            ));
            indexCount++;

            // Compound index: validFrom + validTill
            await _offers.Indexes.CreateOneAsync(new CreateIndexModel<Offer>(
                Builders<Offer>.IndexKeys.Ascending(x => x.ValidFrom).Ascending(x => x.ValidTill),
                new CreateIndexOptions { Name = "validFrom_1_validTill_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ Offers indexes: code, isActive+validTill, validFrom+validTill");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ Offers indexes warning: {ex.Message}");
        }

        // ========== Sales Collection ==========
        try
        {
            // Date (descending)
            await _sales.Indexes.CreateOneAsync(new CreateIndexModel<Sales>(
                Builders<Sales>.IndexKeys.Descending(x => x.Date),
                new CreateIndexOptions { Name = "date_-1", Background = true }
            ));
            indexCount++;

            // RecordedBy
            await _sales.Indexes.CreateOneAsync(new CreateIndexModel<Sales>(
                Builders<Sales>.IndexKeys.Ascending(x => x.RecordedBy),
                new CreateIndexOptions { Name = "recordedBy_1", Background = true }
            ));
            indexCount++;

            // PaymentMethod
            await _sales.Indexes.CreateOneAsync(new CreateIndexModel<Sales>(
                Builders<Sales>.IndexKeys.Ascending(x => x.PaymentMethod),
                new CreateIndexOptions { Name = "paymentMethod_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ Sales indexes: date, recordedBy, paymentMethod");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ Sales indexes warning: {ex.Message}");
        }

        // ========== Expenses Collection ==========
        try
        {
            // Date (descending)
            await _expenses.Indexes.CreateOneAsync(new CreateIndexModel<Expense>(
                Builders<Expense>.IndexKeys.Descending(x => x.Date),
                new CreateIndexOptions { Name = "date_-1", Background = true }
            ));
            indexCount++;

            // ExpenseType
            await _expenses.Indexes.CreateOneAsync(new CreateIndexModel<Expense>(
                Builders<Expense>.IndexKeys.Ascending(x => x.ExpenseType),
                new CreateIndexOptions { Name = "expenseType_1", Background = true }
            ));
            indexCount++;

            // ExpenseSource
            await _expenses.Indexes.CreateOneAsync(new CreateIndexModel<Expense>(
                Builders<Expense>.IndexKeys.Ascending(x => x.ExpenseSource),
                new CreateIndexOptions { Name = "expenseSource_1", Background = true }
            ));
            indexCount++;

            // RecordedBy
            await _expenses.Indexes.CreateOneAsync(new CreateIndexModel<Expense>(
                Builders<Expense>.IndexKeys.Ascending(x => x.RecordedBy),
                new CreateIndexOptions { Name = "recordedBy_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ Expenses indexes: date, expenseType, expenseSource, recordedBy");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ Expenses indexes warning: {ex.Message}");
        }

        // ========== PointsTransactions Collection ==========
        try
        {
            // Compound index: userId + createdAt
            await _transactions.Indexes.CreateOneAsync(new CreateIndexModel<PointsTransaction>(
                Builders<PointsTransaction>.IndexKeys.Ascending(x => x.UserId).Descending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "userId_1_createdAt_-1", Background = true }
            ));
            indexCount++;

            // Type
            await _transactions.Indexes.CreateOneAsync(new CreateIndexModel<PointsTransaction>(
                Builders<PointsTransaction>.IndexKeys.Ascending(x => x.Type),
                new CreateIndexOptions { Name = "type_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ PointsTransactions indexes: userId+createdAt, type");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ PointsTransactions indexes warning: {ex.Message}");
        }

        // ========== Rewards Collection ==========
        try
        {
            // IsActive
            await _rewards.Indexes.CreateOneAsync(new CreateIndexModel<Reward>(
                Builders<Reward>.IndexKeys.Ascending(x => x.IsActive),
                new CreateIndexOptions { Name = "isActive_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ Rewards indexes: isActive");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ Rewards indexes warning: {ex.Message}");
        }

        // ========== PasswordResetTokens Collection ==========
        try
        {
            // Token (unique)
            await _passwordResetTokens.Indexes.CreateOneAsync(new CreateIndexModel<PasswordResetToken>(
                Builders<PasswordResetToken>.IndexKeys.Ascending(x => x.Token),
                new CreateIndexOptions { Name = "token_1", Unique = true, Background = true }
            ));
            indexCount++;

            // UserId
            await _passwordResetTokens.Indexes.CreateOneAsync(new CreateIndexModel<PasswordResetToken>(
                Builders<PasswordResetToken>.IndexKeys.Ascending(x => x.UserId),
                new CreateIndexOptions { Name = "userId_1", Background = true }
            ));
            indexCount++;

            // ExpiresAt (for cleanup of expired tokens)
            await _passwordResetTokens.Indexes.CreateOneAsync(new CreateIndexModel<PasswordResetToken>(
                Builders<PasswordResetToken>.IndexKeys.Ascending(x => x.ExpiresAt),
                new CreateIndexOptions { Name = "expiresAt_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ PasswordResetTokens indexes: token (unique), userId, expiresAt");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ PasswordResetTokens indexes warning: {ex.Message}");
        }

        // ========== OnlineSales Collection ==========
        try
        {
            // Platform index - for filtering Zomato vs Swiggy
            await _onlineSales.Indexes.CreateOneAsync(new CreateIndexModel<OnlineSale>(
                Builders<OnlineSale>.IndexKeys.Ascending(x => x.Platform),
                new CreateIndexOptions { Name = "platform_1", Background = true }
            ));
            indexCount++;

            // OrderAt (descending) - for date-based queries
            await _onlineSales.Indexes.CreateOneAsync(new CreateIndexModel<OnlineSale>(
                Builders<OnlineSale>.IndexKeys.Descending(x => x.OrderAt),
                new CreateIndexOptions { Name = "orderAt_-1", Background = true }
            ));
            indexCount++;

            // Compound index: Platform + OrderAt - for filtered date queries
            await _onlineSales.Indexes.CreateOneAsync(new CreateIndexModel<OnlineSale>(
                Builders<OnlineSale>.IndexKeys.Ascending(x => x.Platform).Descending(x => x.OrderAt),
                new CreateIndexOptions { Name = "platform_1_orderAt_-1", Background = true }
            ));
            indexCount++;

            // OrderId - for quick order lookups
            await _onlineSales.Indexes.CreateOneAsync(new CreateIndexModel<OnlineSale>(
                Builders<OnlineSale>.IndexKeys.Ascending(x => x.OrderId),
                new CreateIndexOptions { Name = "orderId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("  ✓ OnlineSales indexes: platform, orderAt, platform+orderAt compound, orderId");
        }
        catch (Exception ex)
        {
            _logger.LogInformation($"  ⚠ OnlineSales indexes warning: {ex.Message}");
        }

        _logger.LogInformation($"✓ Database indexing completed! Created {indexCount} indexes across 10 collections");
        _logger.LogInformation("Expected performance improvement: 50-70% for most queries");

        // ========== DailyPerformanceEntries Collection (CRITICAL for performance) ==========
        try
        {
            await _dailyPerformanceEntries.Indexes.CreateOneAsync(new CreateIndexModel<DailyPerformanceEntry>(
                Builders<DailyPerformanceEntry>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.Date),
                new CreateIndexOptions { Name = "outletId_1_date_1", Background = true }
            ));
            indexCount++;

            await _dailyPerformanceEntries.Indexes.CreateOneAsync(new CreateIndexModel<DailyPerformanceEntry>(
                Builders<DailyPerformanceEntry>.IndexKeys.Ascending(x => x.StaffId).Ascending(x => x.Date),
                new CreateIndexOptions { Name = "staffId_1_date_1", Background = true }
            ));
            indexCount++;

            await _dailyPerformanceEntries.Indexes.CreateOneAsync(new CreateIndexModel<DailyPerformanceEntry>(
                Builders<DailyPerformanceEntry>.IndexKeys
                    .Ascending(x => x.StaffId)
                    .Ascending(x => x.Date)
                    .Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "staffId_1_date_1_outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("DailyPerformanceEntries indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DailyPerformanceEntries indexes warning");
        }

        // ========== Inventory Collection ==========
        try
        {
            await _inventory.Indexes.CreateOneAsync(new CreateIndexModel<Inventory>(
                Builders<Inventory>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.IsActive),
                new CreateIndexOptions { Name = "outletId_1_isActive_1", Background = true }
            ));
            indexCount++;

            await _inventory.Indexes.CreateOneAsync(new CreateIndexModel<Inventory>(
                Builders<Inventory>.IndexKeys.Ascending(x => x.Category),
                new CreateIndexOptions { Name = "category_1", Background = true }
            ));
            indexCount++;

            await _inventory.Indexes.CreateOneAsync(new CreateIndexModel<Inventory>(
                Builders<Inventory>.IndexKeys.Ascending(x => x.Status),
                new CreateIndexOptions { Name = "status_1", Background = true }
            ));
            indexCount++;

            await _inventory.Indexes.CreateOneAsync(new CreateIndexModel<Inventory>(
                Builders<Inventory>.IndexKeys.Ascending(x => x.IngredientId),
                new CreateIndexOptions { Name = "ingredientId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Inventory indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Inventory indexes warning");
        }

        // ========== InventoryCategories Collection ==========
        try
        {
            await _inventoryCategories.Indexes.CreateOneAsync(new CreateIndexModel<InventoryCategory>(
                Builders<InventoryCategory>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.IsDeleted),
                new CreateIndexOptions { Name = "outletId_1_isDeleted_1", Background = true }
            ));
            indexCount++;

            await _inventoryCategories.Indexes.CreateOneAsync(new CreateIndexModel<InventoryCategory>(
                Builders<InventoryCategory>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.Name),
                new CreateIndexOptions { Name = "outletId_1_name_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("InventoryCategories indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "InventoryCategories indexes warning");
        }

        // ========== FrozenItems Collection ==========
        try
        {
            await _frozenItems.Indexes.CreateOneAsync(new CreateIndexModel<FrozenItem>(
                Builders<FrozenItem>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.IsActive),
                new CreateIndexOptions { Name = "outletId_1_isActive_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("FrozenItems indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FrozenItems indexes warning");
        }

        // ========== Staff Collection ==========
        try
        {
            await _staff.Indexes.CreateOneAsync(new CreateIndexModel<Staff>(
                Builders<Staff>.IndexKeys.Ascending(x => x.IsActive),
                new CreateIndexOptions { Name = "isActive_1", Background = true }
            ));
            indexCount++;

            await _staff.Indexes.CreateOneAsync(new CreateIndexModel<Staff>(
                Builders<Staff>.IndexKeys.Ascending(x => x.OutletIds),
                new CreateIndexOptions { Name = "outletIds_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Staff indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Staff indexes warning");
        }

        // ========== Sales - OutletId compound ==========
        try
        {
            await _sales.Indexes.CreateOneAsync(new CreateIndexModel<Sales>(
                Builders<Sales>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.Date),
                new CreateIndexOptions { Name = "outletId_1_date_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Sales outletId+date index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Sales OutletId+Date index warning");
        }

        // ========== Expenses - OutletId compound ==========
        try
        {
            await _expenses.Indexes.CreateOneAsync(new CreateIndexModel<Expense>(
                Builders<Expense>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.Date),
                new CreateIndexOptions { Name = "outletId_1_date_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Expenses outletId+date index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Expenses OutletId+Date index warning");
        }

        // ========== Orders - OutletId compound ==========
        try
        {
            await _orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
                Builders<Order>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "outletId_1_createdAt_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Orders outletId+createdAt index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Orders OutletId+CreatedAt index warning");
        }

        // ========== CafeMenu - OutletId ==========
        try
        {
            await _menu.Indexes.CreateOneAsync(new CreateIndexModel<CafeMenuItem>(
                Builders<CafeMenuItem>.IndexKeys.Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("CafeMenu outletId index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CafeMenu OutletId index warning");
        }

        // ========== OverheadCosts ==========
        try
        {
            await _overheadCosts.Indexes.CreateOneAsync(new CreateIndexModel<OverheadCost>(
                Builders<OverheadCost>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.IsActive),
                new CreateIndexOptions { Name = "outletId_1_isActive_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("OverheadCosts outletId+isActive index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "OverheadCosts indexes warning");
        }

        // ========== BonusConfigurations ==========
        try
        {
            await _bonusConfigurations.Indexes.CreateOneAsync(new CreateIndexModel<BonusConfiguration>(
                Builders<BonusConfiguration>.IndexKeys.Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("BonusConfigurations outletId index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "BonusConfigurations indexes warning");
        }

        // ========== PriceForecasts ==========
        try
        {
            await _priceForecasts.Indexes.CreateOneAsync(new CreateIndexModel<PriceForecast>(
                Builders<PriceForecast>.IndexKeys.Ascending(x => x.MenuItemId).Descending(x => x.CreatedDate),
                new CreateIndexOptions { Name = "menuItemId_1_createdDate_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("PriceForecasts menuItemId+createdDate index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PriceForecasts indexes warning");
        }

        // ========== Notifications Collection ==========
        try
        {
            // Compound index: userId + createdAt (primary query pattern)
            await _notifications.Indexes.CreateOneAsync(new CreateIndexModel<AppNotification>(
                Builders<AppNotification>.IndexKeys.Ascending(x => x.UserId).Descending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "userId_1_createdAt_-1", Background = true }
            ));
            indexCount++;

            // userId + isRead (for unread count query)
            await _notifications.Indexes.CreateOneAsync(new CreateIndexModel<AppNotification>(
                Builders<AppNotification>.IndexKeys.Ascending(x => x.UserId).Ascending(x => x.IsRead),
                new CreateIndexOptions { Name = "userId_1_isRead_1", Background = true }
            ));
            indexCount++;

            // TTL index: auto-delete notifications older than 90 days
            await _notifications.Indexes.CreateOneAsync(new CreateIndexModel<AppNotification>(
                Builders<AppNotification>.IndexKeys.Ascending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "createdAt_ttl", ExpireAfter = TimeSpan.FromDays(90), Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Notifications indexes created (userId+createdAt, userId+isRead, TTL 90 days)");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Notifications indexes warning");
        }

        // ========== Categories Collection ==========
        try
        {
            await _categories.Indexes.CreateOneAsync(new CreateIndexModel<MenuCategory>(
                Builders<MenuCategory>.IndexKeys.Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Categories indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Categories indexes warning");
        }

        // ========== SubCategories Collection ==========
        try
        {
            await _subCategories.Indexes.CreateOneAsync(new CreateIndexModel<MenuSubCategory>(
                Builders<MenuSubCategory>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.CategoryId),
                new CreateIndexOptions { Name = "outletId_1_categoryId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("SubCategories indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SubCategories indexes warning");
        }

        // ========== CafeMenu � OutletId + CategoryId compound ==========
        try
        {
            await _menu.Indexes.CreateOneAsync(new CreateIndexModel<CafeMenuItem>(
                Builders<CafeMenuItem>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.CategoryId),
                new CreateIndexOptions { Name = "outletId_1_categoryId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("CafeMenu outletId+categoryId compound index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CafeMenu outletId+categoryId index warning");
        }

        // ========== Orders � UserId + Status compound ==========
        try
        {
            await _orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
                Builders<Order>.IndexKeys.Ascending(x => x.UserId).Ascending(x => x.Status),
                new CreateIndexOptions { Name = "userId_1_status_1", Background = true }
            ));
            indexCount++;

            await _orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
                Builders<Order>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.Status),
                new CreateIndexOptions { Name = "outletId_1_status_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Orders userId+status, outletId+status compound indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Orders compound indexes warning");
        }

        // ========== Ingredients Collection ==========
        try
        {
            await _ingredients.Indexes.CreateOneAsync(new CreateIndexModel<Ingredient>(
                Builders<Ingredient>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.IsActive),
                new CreateIndexOptions { Name = "outletId_1_isActive_1", Background = true }
            ));
            indexCount++;

            await _ingredients.Indexes.CreateOneAsync(new CreateIndexModel<Ingredient>(
                Builders<Ingredient>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.Category),
                new CreateIndexOptions { Name = "outletId_1_category_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Ingredients indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ingredients indexes warning");
        }

        // ========== Recipes Collection ==========
        try
        {
            await _recipes.Indexes.CreateOneAsync(new CreateIndexModel<MenuItemRecipe>(
                Builders<MenuItemRecipe>.IndexKeys.Ascending(x => x.MenuItemId),
                new CreateIndexOptions { Name = "menuItemId_1", Background = true }
            ));
            indexCount++;

            await _recipes.Indexes.CreateOneAsync(new CreateIndexModel<MenuItemRecipe>(
                Builders<MenuItemRecipe>.IndexKeys.Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Recipes indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Recipes indexes warning");
        }

        // ========== InventoryTransactions Collection ==========
        try
        {
            await _inventoryTransactions.Indexes.CreateOneAsync(new CreateIndexModel<InventoryTransaction>(
                Builders<InventoryTransaction>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.TransactionDate),
                new CreateIndexOptions { Name = "outletId_1_transactionDate_-1", Background = true }
            ));
            indexCount++;

            await _inventoryTransactions.Indexes.CreateOneAsync(new CreateIndexModel<InventoryTransaction>(
                Builders<InventoryTransaction>.IndexKeys.Ascending(x => x.InventoryId),
                new CreateIndexOptions { Name = "inventoryId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("InventoryTransactions indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "InventoryTransactions indexes warning");
        }

        // ========== StockAlerts Collection ==========
        try
        {
            await _stockAlerts.Indexes.CreateOneAsync(new CreateIndexModel<StockAlert>(
                Builders<StockAlert>.IndexKeys.Ascending(x => x.IsResolved),
                new CreateIndexOptions { Name = "isResolved_1", Background = true }
            ));
            indexCount++;

            await _stockAlerts.Indexes.CreateOneAsync(new CreateIndexModel<StockAlert>(
                Builders<StockAlert>.IndexKeys.Ascending(x => x.InventoryId),
                new CreateIndexOptions { Name = "inventoryId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("StockAlerts indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "StockAlerts indexes warning");
        }

        // ========== Attendance Collection ==========
        try
        {
            await _attendance.Indexes.CreateOneAsync(new CreateIndexModel<Attendance>(
                Builders<Attendance>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.Date),
                new CreateIndexOptions { Name = "outletId_1_date_1", Background = true }
            ));
            indexCount++;

            await _attendance.Indexes.CreateOneAsync(new CreateIndexModel<Attendance>(
                Builders<Attendance>.IndexKeys.Ascending(x => x.StaffId).Ascending(x => x.Date),
                new CreateIndexOptions { Name = "staffId_1_date_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Attendance indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Attendance indexes warning");
        }

        // ========== LeaveRequests Collection ==========
        try
        {
            await _leaveRequests.Indexes.CreateOneAsync(new CreateIndexModel<LeaveRequest>(
                Builders<LeaveRequest>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.Status),
                new CreateIndexOptions { Name = "outletId_1_status_1", Background = true }
            ));
            indexCount++;

            await _leaveRequests.Indexes.CreateOneAsync(new CreateIndexModel<LeaveRequest>(
                Builders<LeaveRequest>.IndexKeys.Ascending(x => x.StaffId),
                new CreateIndexOptions { Name = "staffId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("LeaveRequests indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LeaveRequests indexes warning");
        }

        // ========== CustomerReviews Collection ==========
        try
        {
            await _customerReviews.Indexes.CreateOneAsync(new CreateIndexModel<CustomerReview>(
                Builders<CustomerReview>.IndexKeys.Ascending(x => x.OrderId),
                new CreateIndexOptions { Name = "orderId_1", Background = true }
            ));
            indexCount++;

            await _customerReviews.Indexes.CreateOneAsync(new CreateIndexModel<CustomerReview>(
                Builders<CustomerReview>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "outletId_1_createdAt_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("CustomerReviews indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CustomerReviews indexes warning");
        }

        // ========== ExternalOrderClaims Collection ==========
        try
        {
            await _externalClaims.Indexes.CreateOneAsync(new CreateIndexModel<ExternalOrderClaim>(
                Builders<ExternalOrderClaim>.IndexKeys.Ascending(x => x.UserId),
                new CreateIndexOptions { Name = "userId_1", Background = true }
            ));
            indexCount++;

            await _externalClaims.Indexes.CreateOneAsync(new CreateIndexModel<ExternalOrderClaim>(
                Builders<ExternalOrderClaim>.IndexKeys.Ascending(x => x.Status),
                new CreateIndexOptions { Name = "status_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("ExternalOrderClaims indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ExternalOrderClaims indexes warning");
        }

        // ========== CashReconciliations Collection ==========
        try
        {
            await _cashReconciliations.Indexes.CreateOneAsync(new CreateIndexModel<DailyCashReconciliation>(
                Builders<DailyCashReconciliation>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.Date),
                new CreateIndexOptions { Name = "outletId_1_date_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("CashReconciliations indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CashReconciliations indexes warning");
        }

        // ========== OperationalExpenses Collection ==========
        try
        {
            await _operationalExpenses.Indexes.CreateOneAsync(new CreateIndexModel<OperationalExpense>(
                Builders<OperationalExpense>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.Year).Descending(x => x.Month),
                new CreateIndexOptions { Name = "outletId_1_year_-1_month_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("OperationalExpenses indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "OperationalExpenses indexes warning");
        }

        // ========== IngredientPriceHistory Collection ==========
        try
        {
            await _priceHistory.Indexes.CreateOneAsync(new CreateIndexModel<IngredientPriceHistory>(
                Builders<IngredientPriceHistory>.IndexKeys.Ascending(x => x.IngredientId).Descending(x => x.RecordedAt),
                new CreateIndexOptions { Name = "ingredientId_1_recordedAt_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("IngredientPriceHistory indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "IngredientPriceHistory indexes warning");
        }

        // ========== TableReservations Collection ==========
        try
        {
            await _tableReservations.Indexes.CreateOneAsync(new CreateIndexModel<TableReservation>(
                Builders<TableReservation>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.ReservationDate),
                new CreateIndexOptions { Name = "outletId_1_reservationDate_1", Background = true }
            ));
            indexCount++;

            await _tableReservations.Indexes.CreateOneAsync(new CreateIndexModel<TableReservation>(
                Builders<TableReservation>.IndexKeys.Ascending(x => x.UserId),
                new CreateIndexOptions { Name = "userId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("TableReservations indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "TableReservations indexes warning");
        }

        // ========== DineInSessions Collection ==========
        try
        {
            await _dineInSessions.Indexes.CreateOneAsync(new CreateIndexModel<DineInSession>(
                Builders<DineInSession>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.TableNumber).Ascending(x => x.Status),
                new CreateIndexOptions { Name = "outletId_1_tableNumber_1_status_1", Background = true }
            ));
            indexCount++;

            await _dineInSessions.Indexes.CreateOneAsync(new CreateIndexModel<DineInSession>(
                Builders<DineInSession>.IndexKeys.Ascending(x => x.UserId).Ascending(x => x.Status),
                new CreateIndexOptions { Name = "userId_1_status_1", Background = true }
            ));
            indexCount++;

            await _dineInSessions.Indexes.CreateOneAsync(new CreateIndexModel<DineInSession>(
                Builders<DineInSession>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.CreatedAt),
                new CreateIndexOptions { Name = "outletId_1_createdAt_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("DineInSessions indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DineInSessions indexes warning");
        }

        // ========== WastageRecords Collection ==========
        try
        {
            await _wastageRecords.Indexes.CreateOneAsync(new CreateIndexModel<WastageRecord>(
                Builders<WastageRecord>.IndexKeys.Ascending(x => x.OutletId).Descending(x => x.Date),
                new CreateIndexOptions { Name = "outletId_1_date_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("WastageRecords indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WastageRecords indexes warning");
        }

        // ========== ComboMeals Collection ==========
        try
        {
            await _comboMeals.Indexes.CreateOneAsync(new CreateIndexModel<ComboMeal>(
                Builders<ComboMeal>.IndexKeys.Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("ComboMeals indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ComboMeals indexes warning");
        }

        // ========== HappyHourRules Collection ==========
        try
        {
            await _happyHourRules.Indexes.CreateOneAsync(new CreateIndexModel<HappyHourRule>(
                Builders<HappyHourRule>.IndexKeys.Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("HappyHourRules indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "HappyHourRules indexes warning");
        }

        // ========== DeliveryZones Collection ==========
        try
        {
            await _deliveryZones.Indexes.CreateOneAsync(new CreateIndexModel<DeliveryZone>(
                Builders<DeliveryZone>.IndexKeys.Ascending(x => x.OutletId),
                new CreateIndexOptions { Name = "outletId_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("DeliveryZones indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DeliveryZones indexes warning");
        }

        // ========== StaffPerformanceRecords Collection ==========
        try
        {
            await _staffPerformanceRecords.Indexes.CreateOneAsync(new CreateIndexModel<StaffPerformanceRecord>(
                Builders<StaffPerformanceRecord>.IndexKeys.Ascending(x => x.StaffId).Descending(x => x.RecordDate),
                new CreateIndexOptions { Name = "staffId_1_recordDate_-1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("StaffPerformanceRecords indexes created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "StaffPerformanceRecords indexes warning");
        }

        // ========== Inventory � OutletId + Status compound (for filtered queries) ==========
        try
        {
            await _inventory.Indexes.CreateOneAsync(new CreateIndexModel<Inventory>(
                Builders<Inventory>.IndexKeys.Ascending(x => x.OutletId).Ascending(x => x.Status),
                new CreateIndexOptions { Name = "outletId_1_status_1", Background = true }
            ));
            indexCount++;

            _logger.LogInformation("Inventory outletId+status compound index created");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Inventory outletId+status index warning");
        }

        _logger.LogInformation($"Database indexing completed. Total indexes created/verified: {indexCount}");
    }

    // Ensure default rewards exist in database
    private async Task EnsureDefaultRewardsAsync()
    {
        var count = await _rewards.CountDocumentsAsync(_ => true);
        if (count > 0) return;

        var defaultRewards = new List<Reward>
        {
            new Reward
            {
                Name = "Free Coffee",
                Description = "Enjoy a complimentary coffee of your choice",
                PointsCost = 100,
                Icon = "\u2615",
                IsActive = true
            },
            new Reward
            {
                Name = "10% Off Next Order",
                Description = "Get 10% discount on your next order",
                PointsCost = 150,
                Icon = "\uD83C\uDF81",
                IsActive = true
            },
            new Reward
            {
                Name = "Free Dessert",
                Description = "Choose any dessert from our menu",
                PointsCost = 120,
                Icon = "\uD83C\uDF70",
                IsActive = true
            },
            new Reward
            {
                Name = "Free Burger",
                Description = "Get a burger of your choice on the house",
                PointsCost = 200,
                Icon = "\uD83C\uDF54",
                IsActive = true
            },
            new Reward
            {
                Name = "20% Off Next Order",
                Description = "Save 20% on your next order",
                PointsCost = 300,
                Icon = "\uD83D\uDCB0",
                IsActive = true
            }
        };

        await _rewards.InsertManyAsync(defaultRewards);
        _logger.LogInformation($"✓ Inserted {defaultRewards.Count} default rewards");
    }

    #endregion

    #region Offer Operations

    // Get all active offers (cached)
    public async Task<List<Offer>> GetActiveOffersAsync()
    {
        const string cacheKey = "active_offers";
        if (_cache.TryGetValue(cacheKey, out List<Offer>? cached) && cached != null)
            return cached;

        var now = GetIstNow();
        var result = await _offers.Find(o => 
            o.IsActive && 
            o.ValidFrom <= now && 
            o.ValidTill >= now &&
            o.IsDeleted != true
        ).ToListAsync();
        _cache.Set(cacheKey, result, TimeSpan.FromMinutes(5));
        return result;
    }

    // Get all offers (admin, cached)
    public async Task<List<Offer>> GetAllOffersAsync()
    {
        const string cacheKey = "all_offers";
        if (_cache.TryGetValue(cacheKey, out List<Offer>? cached) && cached != null)
            return cached;

        var result = await _offers.Find(o => o.IsDeleted != true).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    private void InvalidateOfferCache()
    {
        _cache.Remove("active_offers");
        _cache.Remove("all_offers");
    }

    // Get offer by ID
    public async Task<Offer?> GetOfferByIdAsync(string id) =>
        await _offers.Find(o => o.Id == id && o.IsDeleted != true).FirstOrDefaultAsync();

    // Get offer by code
    public async Task<Offer?> GetOfferByCodeAsync(string code) =>
        await _offers.Find(o => o.Code.ToLower() == code.ToLower() && o.IsDeleted != true).FirstOrDefaultAsync();

    // Create new offer
    public async Task<Offer> CreateOfferAsync(Offer offer)
    {
        offer.CreatedAt = GetIstNow();
        offer.UpdatedAt = GetIstNow();
        await _offers.InsertOneAsync(offer);
        InvalidateOfferCache();
        return offer;
    }

    // Update offer
    public async Task<bool> UpdateOfferAsync(string id, Offer offer)
    {
        offer.UpdatedAt = GetIstNow();
        var result = await _offers.ReplaceOneAsync(o => o.Id == id, offer);
        InvalidateOfferCache();
        return result.ModifiedCount > 0;
    }

    // Delete offer
    public async Task<bool> DeleteOfferAsync(string id)
    {
        var update = Builders<Offer>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _offers.UpdateOneAsync(o => o.Id == id && o.IsDeleted != true, update);
        InvalidateOfferCache();
        return result.ModifiedCount > 0;
    }

    // Increment offer usage count
    public async Task<bool> IncrementOfferUsageAsync(string id)
    {
        var filter = Builders<Offer>.Filter.And(
            Builders<Offer>.Filter.Eq(o => o.Id, id),
            Builders<Offer>.Filter.Eq(o => o.IsActive, true),
            Builders<Offer>.Filter.Ne(o => o.IsDeleted, true),
            Builders<Offer>.Filter.Or(
                Builders<Offer>.Filter.Eq(o => o.UsageLimit, null),
                new BsonDocumentFilterDefinition<Offer>(
                    new BsonDocument("$expr", new BsonDocument("$lt", new BsonArray { "$usageCount", "$usageLimit" })))));
        var update = Builders<Offer>.Update.Inc(o => o.UsageCount, 1);
        var result = await _offers.UpdateOneAsync(filter, update);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> DecrementOfferUsageAsync(string id)
    {
        var filter = Builders<Offer>.Filter.And(
            Builders<Offer>.Filter.Eq(o => o.Id, id),
            Builders<Offer>.Filter.Gt(o => o.UsageCount, 0));
        var update = Builders<Offer>.Update.Inc(o => o.UsageCount, -1);
        var result = await _offers.UpdateOneAsync(filter, update);
        return result.ModifiedCount > 0;
    }

    // Validate offer
    public async Task<OfferValidationResponse> ValidateOfferAsync(OfferValidationRequest request)
    {
        var offer = await GetOfferByCodeAsync(request.Code);

        if (offer == null)
        {
            return new OfferValidationResponse
            {
                IsValid = false,
                Message = "Invalid offer code"
            };
        }

        if (!offer.IsActive)
        {
            return new OfferValidationResponse
            {
                IsValid = false,
                Message = "This offer is no longer active"
            };
        }

        var now = GetIstNow();
        if (now < offer.ValidFrom)
        {
            return new OfferValidationResponse
            {
                IsValid = false,
                Message = "This offer is not yet valid"
            };
        }

        if (now > offer.ValidTill)
        {
            return new OfferValidationResponse
            {
                IsValid = false,
                Message = "This offer has expired"
            };
        }

        if (offer.UsageLimit.HasValue && offer.UsageCount >= offer.UsageLimit.Value)
        {
            return new OfferValidationResponse
            {
                IsValid = false,
                Message = "This offer has reached its usage limit"
            };
        }

        if (offer.MinOrderAmount.HasValue && request.OrderAmount < offer.MinOrderAmount.Value)
        {
            return new OfferValidationResponse
            {
                IsValid = false,
                Message = $"Minimum order amount of ₹{offer.MinOrderAmount.Value} required"
            };
        }

        // Calculate discount
        decimal discountAmount = 0;
        switch (offer.DiscountType.ToLower())
        {
            case "percentage":
                discountAmount = (request.OrderAmount * offer.DiscountValue) / 100;
                if (offer.MaxDiscount.HasValue && discountAmount > offer.MaxDiscount.Value)
                {
                    discountAmount = offer.MaxDiscount.Value;
                }
                break;
            case "flat":
                discountAmount = offer.DiscountValue;
                break;
            case "bogo":
                // For BOGO, discount is handled differently, set to 0 for now
                discountAmount = 0;
                break;
        }

        return new OfferValidationResponse
        {
            IsValid = true,
            Message = "Offer applied successfully",
            Offer = offer,
            DiscountAmount = discountAmount
        };
    }

    #endregion

    // Delete order (for testing/admin purposes)
    public async Task<bool> DeleteOrderAsync(string orderId)
    {
        var update = Builders<Order>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _orders.UpdateOneAsync(x => x.Id == orderId && x.IsDeleted != true, update);
        return result.ModifiedCount > 0;
    }

    public async Task<long> DeleteOrderHistoryBeforeDateAsync(string outletId, DateTime keepFromDate)
    {
        var cutoff = keepFromDate.Date;
        var now = GetIstNow();

        var filter = Builders<Order>.Filter.Eq(o => o.OutletId, outletId) &
                     Builders<Order>.Filter.Ne(o => o.IsDeleted, true) &
                     Builders<Order>.Filter.Lt(o => o.CreatedAt, cutoff);

        var update = Builders<Order>.Update
            .Set(o => o.IsDeleted, true)
            .Set(o => o.DeletedAt, now)
            .Set(o => o.UpdatedAt, now);

        var result = await _orders.UpdateManyAsync(filter, update);
        return result.ModifiedCount;
    }

    #region Sales Operations

    // Get all sales records
    public async Task<List<Sales>> GetAllSalesAsync(string? outletId = null, int? page = null, int? pageSize = null)
    {
        var notDeleted = Builders<Sales>.Filter.Ne(s => s.IsDeleted, true);
        var filter = outletId != null
            ? Builders<Sales>.Filter.Eq(s => s.OutletId, outletId) & notDeleted
            : notDeleted;
        var fluent = _sales.Find(filter).SortByDescending(s => s.Date);

        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<List<Sales>> GetDashboardSalesAsync(string outletId, DateTime startUtc, DateTime endUtc)
    {
        var builder = Builders<Sales>.Filter;
        var filter = builder.Eq(sale => sale.OutletId, outletId)
            & builder.Ne(sale => sale.IsDeleted, true)
            & builder.Gte(sale => sale.Date, startUtc) & builder.Lt(sale => sale.Date, endUtc);
        return await _sales.Find(filter).ToListAsync();
    }

    public async Task<long> GetAllSalesCountAsync(string? outletId = null)
    {
        var notDeleted = Builders<Sales>.Filter.Ne(s => s.IsDeleted, true);
        var filter = outletId != null
            ? Builders<Sales>.Filter.Eq(s => s.OutletId, outletId) & notDeleted
            : notDeleted;
        return await _sales.CountDocumentsAsync(filter);
    }

    // Get sales by date range
    public async Task<List<Sales>> GetSalesByDateRangeAsync(DateTime startDate, DateTime endDate, string? outletId = null, int? page = null, int? pageSize = null)
    {
        // Preserve the legacy unpaged range limit.
        if (!page.HasValue && (endDate - startDate).TotalDays > 366)
        {
            endDate = startDate.AddDays(366);
        }
        
        var filterBuilder = Builders<Sales>.Filter;
        var dateFilter = page.HasValue && pageSize.HasValue
            ? filterBuilder.Gte(s => s.Date, Helpers.IstDateHelper.IstWallTimeToUtc(startDate.Date))
                & filterBuilder.Lt(s => s.Date, Helpers.IstDateHelper.IstWallTimeToUtc(endDate.Date.AddDays(1)))
            : filterBuilder.Gte(s => s.Date, startDate) & filterBuilder.Lte(s => s.Date, endDate);
        var filters = new List<FilterDefinition<Sales>> { dateFilter, filterBuilder.Ne(s => s.IsDeleted, true) };

        if (outletId != null)
        {
            filters.Add(filterBuilder.Eq(s => s.OutletId, outletId));
        }

        var combinedFilter = filterBuilder.And(filters);
        var fluent = _sales.Find(combinedFilter).SortByDescending(s => s.Date).ThenByDescending(s => s.Id);
        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();
        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    // Get sales by ID
    public async Task<Sales?> GetSalesByIdAsync(string id) =>
        await _sales.Find(x => x.Id == id && x.IsDeleted != true).FirstOrDefaultAsync();

    // Create new sales record
    public async Task<Sales> CreateSalesAsync(Sales sales)
    {
        sales.CreatedAt = GetIstNow();
        sales.UpdatedAt = GetIstNow();
        await _sales.InsertOneAsync(sales);
        return sales;
    }

    // Update sales record
    public async Task<bool> UpdateSalesAsync(string id, Sales sales)
    {
        sales.UpdatedAt = GetIstNow();
        var result = await _sales.ReplaceOneAsync(x => x.Id == id, sales);
        return result.ModifiedCount > 0;
    }

    // Delete sales record
    public async Task<bool> DeleteSalesAsync(string id)
    {
        var update = Builders<Sales>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _sales.UpdateOneAsync(x => x.Id == id && x.IsDeleted != true, update);
        return result.ModifiedCount > 0;
    }

    // Get sales summary by date (optionally filtered by outlet)
    public async Task<SalesSummary> GetSalesSummaryByDateAsync(DateTime date, string? outletId = null)
    {
        var startOfDay = date.Date;
        var endOfDay = startOfDay.AddDays(1);

        var builder = Builders<Sales>.Filter;
        var filter = builder.And(
            builder.Gte(s => s.Date, startOfDay),
            builder.Lt(s => s.Date, endOfDay),
            builder.Ne(s => s.IsDeleted, true)
        );
        
        if (outletId != null)
        {
            filter = builder.And(filter, builder.Eq(s => s.OutletId, outletId));
        }

        // MongoDB aggregation: $match ? $facet (summary + payment breakdown)
        var facetStage = new BsonDocument("$facet", new BsonDocument
        {
            { "summary", new BsonArray
                {
                    new BsonDocument("$group", new BsonDocument
                    {
                        { "_id", BsonNull.Value },
                        { "totalSales", new BsonDocument("$sum", "$totalAmount") },
                        { "totalTransactions", new BsonDocument("$sum", 1) }
                    })
                }
            },
            { "byPayment", new BsonArray
                {
                    new BsonDocument("$group", new BsonDocument
                    {
                        { "_id", "$paymentMethod" },
                        { "total", new BsonDocument("$sum", "$totalAmount") }
                    })
                }
            }
        });

        var result = await _sales.Aggregate()
            .Match(filter)
            .AppendStage<BsonDocument>(facetStage)
            .FirstOrDefaultAsync();
        var summaryDoc = result?["summary"].AsBsonArray.FirstOrDefault()?.AsBsonDocument;
        var byPayment = result?["byPayment"].AsBsonArray ?? new BsonArray();

        return new SalesSummary
        {
            Date = date,
            TotalSales = summaryDoc?["totalSales"].ToDecimal() ?? 0,
            TotalTransactions = summaryDoc?["totalTransactions"].ToInt32() ?? 0,
            PaymentMethodBreakdown = byPayment
                .Select(b => b.AsBsonDocument)
                .Where(b => b["_id"] != BsonNull.Value)
                .ToDictionary(b => b["_id"].AsString, b => b["total"].ToDecimal())
        };
    }

    #endregion

    #region Expense Operations

    // Get all expenses (optionally filtered by outlet)
    public async Task<List<Expense>> GetAllExpensesAsync(string? outletId = null, int? page = null, int? pageSize = null)
    {
        var notDeleted = Builders<Expense>.Filter.Ne(e => e.IsDeleted, true);
        var filter = outletId != null 
            ? Builders<Expense>.Filter.Eq(e => e.OutletId, outletId) & notDeleted
            : notDeleted;
        var fluent = _expenses.Find(filter).SortByDescending(e => e.Date);

        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<List<Expense>> GetDashboardExpensesAsync(string outletId, DateTime startUtc, DateTime endUtc)
    {
        var builder = Builders<Expense>.Filter;
        var filter = builder.Eq(expense => expense.OutletId, outletId)
            & builder.Ne(expense => expense.IsDeleted, true)
            & builder.Gte(expense => expense.Date, startUtc) & builder.Lt(expense => expense.Date, endUtc);
        return await _expenses.Find(filter).ToListAsync();
    }

    public async Task<long> GetAllExpensesCountAsync(string? outletId = null)
    {
        var notDeleted = Builders<Expense>.Filter.Ne(e => e.IsDeleted, true);
        var filter = outletId != null 
            ? Builders<Expense>.Filter.Eq(e => e.OutletId, outletId) & notDeleted
            : notDeleted;
        return await _expenses.CountDocumentsAsync(filter);
    }

    // Get expenses by date range (optionally filtered by outlet)
    public async Task<List<Expense>> GetExpensesByDateRangeAsync(DateTime startDate, DateTime endDate, string? outletId = null, int? page = null, int? pageSize = null)
    {
        var builder = Builders<Expense>.Filter;
        var filter = builder.And(
            builder.Gte(e => e.Date, startDate),
            builder.Lte(e => e.Date, endDate),
            builder.Ne(e => e.IsDeleted, true)
        );
        
        if (outletId != null)
        {
            filter = builder.And(filter, builder.Eq(e => e.OutletId, outletId));
        }
        
        var fluent = _expenses.Find(filter).SortByDescending(e => e.Date).ThenByDescending(e => e.Id);

        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<long> GetExpensesByDateRangeCountAsync(DateTime startDate, DateTime endDate, string? outletId = null)
    {
        var builder = Builders<Expense>.Filter;
        var filter = builder.And(
            builder.Gte(e => e.Date, startDate),
            builder.Lte(e => e.Date, endDate),
            builder.Ne(e => e.IsDeleted, true)
        );
        if (outletId != null)
            filter = builder.And(filter, builder.Eq(e => e.OutletId, outletId));
        return await _expenses.CountDocumentsAsync(filter);
    }

    // Get expense by ID
    public async Task<Expense?> GetExpenseByIdAsync(string id) =>
        await _expenses.Find(x => x.Id == id && x.IsDeleted != true).FirstOrDefaultAsync();

    // Create new expense
    public async Task<Expense> CreateExpenseAsync(Expense expense)
    {
        expense.CreatedAt = GetIstNow();
        expense.UpdatedAt = GetIstNow();
        await _expenses.InsertOneAsync(expense);
        return expense;
    }

    // Update expense
    public async Task<bool> UpdateExpenseAsync(string id, Expense expense)
    {
        expense.UpdatedAt = GetIstNow();
        var result = await _expenses.ReplaceOneAsync(x => x.Id == id, expense);
        return result.ModifiedCount > 0;
    }

    // Delete expense
    public async Task<bool> DeleteExpenseAsync(string id)
    {
        var update = Builders<Expense>.Update
            .Set(x => x.IsDeleted, true)
            .Set(x => x.DeletedAt, GetIstNow());
        var result = await _expenses.UpdateOneAsync(x => x.Id == id && x.IsDeleted != true, update);
        return result.ModifiedCount > 0;
    }

    // Diagnose: return all expenses in a date range grouped by outletId + expenseSource (no filters)
    public async Task<List<ExpenseDiagnoseGroup>> DiagnoseExpensesAsync(DateTime startDate, DateTime endDate)
    {
        var pipeline = new[]
        {
            new BsonDocument("$match", new BsonDocument
            {
                { "date", new BsonDocument { { "$gte", startDate }, { "$lte", endDate } } },
                { "isDeleted", new BsonDocument("$ne", true) }
            }),
            new BsonDocument("$group", new BsonDocument
            {
                { "_id", new BsonDocument { { "outletId", "$outletId" }, { "expenseSource", "$expenseSource" } } },
                { "count", new BsonDocument("$sum", 1) },
                { "totalAmount", new BsonDocument("$sum", "$amount") }
            }),
            new BsonDocument("$sort", new BsonDocument
            {
                { "_id.outletId", 1 },
                { "_id.expenseSource", 1 }
            })
        };

        var raw = await _expenses.Aggregate<BsonDocument>(pipeline).ToListAsync();
        var groups = new List<ExpenseDiagnoseGroup>();

        foreach (var doc in raw)
        {
            try
            {
                var idDoc    = doc["_id"].AsBsonDocument;
                var oidValue = idDoc.GetValue("outletId", BsonNull.Value);
                var srcValue = idDoc.GetValue("expenseSource", BsonNull.Value);

                string? outletId      = (oidValue.IsBsonNull || oidValue == BsonNull.Value) ? null : oidValue.AsString;
                string  expenseSource = (srcValue.IsBsonNull || srcValue == BsonNull.Value) ? "Unknown" : srcValue.AsString;

                // count: MongoDB returns Int32 for $sum:1 but guard with ToInt64 in case
                int     count       = (int)doc["count"].ToInt64();
                // totalAmount: $sum on numeric fields returns Double
                decimal totalAmount = (decimal)doc["totalAmount"].ToDouble();

                groups.Add(new ExpenseDiagnoseGroup
                {
                    OutletId      = outletId,
                    ExpenseSource = expenseSource,
                    Count         = count,
                    TotalAmount   = totalAmount
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "DiagnoseExpensesAsync: skipping malformed group doc: {doc}", doc);
            }
        }

        return groups;
    }

    // Bulk repair: assign outletId and/or expenseSource to expenses in a date range
    public async Task<long> BulkRepairExpensesAsync(
        DateTime startDate, DateTime endDate, string targetOutletId,
        string? filterBySource = null, string? targetExpenseSource = null,
        bool forceAllOutlets = false)
    {
        var builder = Builders<Expense>.Filter;
        var filter = builder.And(
            builder.Gte(e => e.Date, startDate),
            builder.Lte(e => e.Date, endDate),
            builder.Ne(e => e.IsDeleted, true)
        );

        if (!forceAllOutlets)
        {
            // Default: only target expenses with null outletId OR the target outletId
            filter = builder.And(filter, builder.Or(
                builder.Eq(e => e.OutletId, (string?)null),
                builder.Eq(e => e.OutletId, targetOutletId)
            ));
        }

        if (!string.IsNullOrWhiteSpace(filterBySource))
            filter = builder.And(filter, builder.Eq(e => e.ExpenseSource, filterBySource));

        var updateDef = Builders<Expense>.Update
            .Set(e => e.OutletId, targetOutletId)
            .Set(e => e.UpdatedAt, GetIstNow());

        if (!string.IsNullOrWhiteSpace(targetExpenseSource))
            updateDef = updateDef.Set(e => e.ExpenseSource, targetExpenseSource);

        var result = await _expenses.UpdateManyAsync(filter, updateDef);
        return result.ModifiedCount;
    }

    // Get expense summary by date using MongoDB aggregation
    public async Task<ExpenseSummary> GetExpenseSummaryByDateAsync(DateTime date, string? outletId = null)
    {
        var startOfDay = date.Date;
        var endOfDay = startOfDay.AddDays(1);

        var builder = Builders<Expense>.Filter;
        var filter = builder.And(
            builder.Gte(e => e.Date, startOfDay),
            builder.Lt(e => e.Date, endOfDay),
            builder.Ne(e => e.IsDeleted, true)
        );

        if (!string.IsNullOrWhiteSpace(outletId))
            filter = builder.And(filter, builder.Eq(e => e.OutletId, outletId));

        // MongoDB aggregation: $match ? $facet (total + type breakdown)
        var facetStage = new BsonDocument("$facet", new BsonDocument
        {
            { "summary", new BsonArray
                {
                    new BsonDocument("$group", new BsonDocument
                    {
                        { "_id", BsonNull.Value },
                        { "totalExpenses", new BsonDocument("$sum", "$amount") }
                    })
                }
            },
            { "byType", new BsonArray
                {
                    new BsonDocument("$match", new BsonDocument("expenseType", new BsonDocument("$nin", new BsonArray { BsonNull.Value, "" }))),
                    new BsonDocument("$group", new BsonDocument
                    {
                        { "_id", "$expenseType" },
                        { "total", new BsonDocument("$sum", "$amount") }
                    })
                }
            }
        });

        var result = await _expenses.Aggregate()
            .Match(filter)
            .AppendStage<BsonDocument>(facetStage)
            .FirstOrDefaultAsync();
        var summaryDoc = result?["summary"].AsBsonArray.FirstOrDefault()?.AsBsonDocument;
        var byType = result?["byType"].AsBsonArray ?? new BsonArray();

        return new ExpenseSummary
        {
            Date = date,
            TotalExpenses = summaryDoc?["totalExpenses"].ToDecimal() ?? 0,
            ExpenseTypeBreakdown = byType
                .Select(b => b.AsBsonDocument)
                .Where(b => b["_id"] != BsonNull.Value)
                .ToDictionary(b => b["_id"].AsString, b => b["total"].ToDecimal())
        };
    }

    // Get expense analytics using MongoDB $facet aggregation (all breakdowns in single query)
    public async Task<BsonDocument?> GetExpenseAnalyticsAggregationAsync(DateTime startDate, DateTime endDate, string? source, string? outletId)
    {
        var filterDoc = new BsonDocument
        {
            { "date", new BsonDocument { { "$gte", startDate }, { "$lte", endDate } } },
            { "isDeleted", new BsonDocument("$ne", true) }
        };
        if (outletId != null)
            filterDoc.Add("outletId", new ObjectId(outletId));
        if (source != null && source != "All")
            filterDoc.Add("expenseSource", source);

        var pipeline = new BsonDocument[]
        {
            new("$match", filterDoc),
            new("$facet", new BsonDocument
            {
                { "summary", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", BsonNull.Value },
                            { "total", new BsonDocument("$sum", "$amount") },
                            { "count", new BsonDocument("$sum", 1) },
                            { "avg", new BsonDocument("$avg", "$amount") }
                        })
                    }
                },
                { "byType", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", "$expenseType" },
                            { "total", new BsonDocument("$sum", "$amount") },
                            { "count", new BsonDocument("$sum", 1) },
                            { "avg", new BsonDocument("$avg", "$amount") }
                        }),
                        new BsonDocument("$sort", new BsonDocument("total", -1)),
                        new BsonDocument("$limit", 10)
                    }
                },
                { "byPayment", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", "$paymentMethod" },
                            { "total", new BsonDocument("$sum", "$amount") },
                            { "count", new BsonDocument("$sum", 1) }
                        }),
                        new BsonDocument("$sort", new BsonDocument("total", -1))
                    }
                },
                { "bySource", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", "$expenseSource" },
                            { "total", new BsonDocument("$sum", "$amount") },
                            { "count", new BsonDocument("$sum", 1) }
                        }),
                        new BsonDocument("$sort", new BsonDocument("total", -1))
                    }
                },
                { "byMonth", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", new BsonDocument { { "year", new BsonDocument("$year", "$date") }, { "month", new BsonDocument("$month", "$date") } } },
                            { "total", new BsonDocument("$sum", "$amount") },
                            { "count", new BsonDocument("$sum", 1) },
                            { "avg", new BsonDocument("$avg", "$amount") }
                        }),
                        new BsonDocument("$sort", new BsonDocument { { "_id.year", -1 }, { "_id.month", -1 } }),
                        new BsonDocument("$limit", 12)
                    }
                },
                { "byDay", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", new BsonDocument("$dateToString", new BsonDocument { { "format", "%Y-%m-%d" }, { "date", "$date" } }) },
                            { "total", new BsonDocument("$sum", "$amount") },
                            { "count", new BsonDocument("$sum", 1) }
                        }),
                        new BsonDocument("$sort", new BsonDocument("total", -1)),
                        new BsonDocument("$limit", 10)
                    }
                },
                { "byWeek", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", new BsonDocument { { "year", new BsonDocument("$isoWeekYear", "$date") }, { "week", new BsonDocument("$isoWeek", "$date") } } },
                            { "total", new BsonDocument("$sum", "$amount") },
                            { "count", new BsonDocument("$sum", 1) }
                        }),
                        new BsonDocument("$sort", new BsonDocument { { "_id.year", -1 }, { "_id.week", -1 } }),
                        new BsonDocument("$limit", 8)
                    }
                },
                { "byTypeTrend", new BsonArray
                    {
                        new BsonDocument("$group", new BsonDocument
                        {
                            { "_id", new BsonDocument { { "type", "$expenseType" }, { "year", new BsonDocument("$year", "$date") }, { "month", new BsonDocument("$month", "$date") } } },
                            { "total", new BsonDocument("$sum", "$amount") }
                        }),
                        new BsonDocument("$sort", new BsonDocument { { "_id.type", 1 }, { "_id.year", 1 }, { "_id.month", 1 } })
                    }
                }
            })
        };

        return await _expenses.Aggregate<BsonDocument>(pipeline).FirstOrDefaultAsync();
    }

    #endregion

    #region OperationalExpense Operations

    // Get all operational expenses
    public async Task<List<OperationalExpense>> GetAllOperationalExpensesAsync(string? outletId = null)
    {
        var filter = outletId != null
            ? Builders<OperationalExpense>.Filter.Eq(e => e.OutletId, outletId)
            : Builders<OperationalExpense>.Filter.Empty;
        
        return await _operationalExpenses.Find(filter)
            .SortByDescending(e => e.Year)
            .ThenByDescending(e => e.Month)
            .ToListAsync();
    }

    // Get operational expense by month and year
    public async Task<OperationalExpense?> GetOperationalExpenseByMonthYearAsync(int month, int year, string? outletId = null)
    {
        var filter = outletId != null
            ? Builders<OperationalExpense>.Filter.And(
                Builders<OperationalExpense>.Filter.Eq(e => e.Month, month),
                Builders<OperationalExpense>.Filter.Eq(e => e.Year, year),
                Builders<OperationalExpense>.Filter.Eq(e => e.OutletId, outletId))
            : Builders<OperationalExpense>.Filter.And(
                Builders<OperationalExpense>.Filter.Eq(e => e.Month, month),
                Builders<OperationalExpense>.Filter.Eq(e => e.Year, year));
        
        return await _operationalExpenses.Find(filter).FirstOrDefaultAsync();
    }

    // Get operational expense by ID
    public async Task<OperationalExpense?> GetOperationalExpenseByIdAsync(string id) =>
        await _operationalExpenses.Find(x => x.Id == id).FirstOrDefaultAsync();

    // Create new operational expense
    public async Task<OperationalExpense> CreateOperationalExpenseAsync(OperationalExpense expense)
    {
        expense.CreatedAt = GetIstNow();
        expense.UpdatedAt = GetIstNow();
        expense.CostSchemaVersion = OperationalCostTypes.CurrentSchemaVersion;

        expense.TotalOperationalCost = CalculateOperationalExpenseTotal(expense);
        
        await _operationalExpenses.InsertOneAsync(expense);
        return expense;
    }

    // Update operational expense
    public async Task<bool> UpdateOperationalExpenseAsync(string id, OperationalExpense expense)
    {
        expense.UpdatedAt = GetIstNow();
        expense.CostSchemaVersion = OperationalCostTypes.CurrentSchemaVersion;
        expense.Rent = expense.CookSalary = expense.HelperSalary = expense.Electricity =
            expense.MachineMaintenance = expense.Misc = 0;

        expense.TotalOperationalCost = CalculateOperationalExpenseTotal(expense);
        
        var result = await _operationalExpenses.ReplaceOneAsync(x => x.Id == id, expense);
        return result.ModifiedCount > 0;
    }

    // Delete operational expense
    public async Task<bool> DeleteOperationalExpenseAsync(string id)
    {
        var result = await _operationalExpenses.DeleteOneAsync(x => x.Id == id);
        return result.DeletedCount > 0;
    }

    // Get operational expenses by year
    public async Task<List<OperationalExpense>> GetOperationalExpensesByYearAsync(int year, string? outletId = null)
    {
        var filter = outletId != null
            ? Builders<OperationalExpense>.Filter.And(
                Builders<OperationalExpense>.Filter.Eq(e => e.Year, year),
                Builders<OperationalExpense>.Filter.Eq(e => e.OutletId, outletId))
            : Builders<OperationalExpense>.Filter.Eq(e => e.Year, year);
        
        return await _operationalExpenses.Find(filter)
            .SortByDescending(e => e.Month)
            .ToListAsync();
    }

    private static decimal CalculateOperationalExpenseTotal(OperationalExpense expense)
    {
        if (expense.CostInputs != null && expense.CostInputs.Count > 0)
        {
            return expense.CostInputs.Sum(item => item.ActualValue);
        }

        return expense.Rent + expense.CookSalary +
               expense.HelperSalary + expense.Electricity +
               expense.MachineMaintenance + expense.Misc;
    }

    #endregion

    #region SalesItemType Methods

    public async Task<List<SalesItemType>> GetAllSalesItemTypesAsync()
    {
        const string cacheKey = "all_sales_item_types";
        if (_cache.TryGetValue(cacheKey, out List<SalesItemType>? cached) && cached != null)
            return cached;

        var result = await _salesItemTypes.Find(_ => true).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    public async Task<List<SalesItemType>> GetActiveSalesItemTypesAsync()
    {
        const string cacheKey = "active_sales_item_types";
        if (_cache.TryGetValue(cacheKey, out List<SalesItemType>? cached) && cached != null)
            return cached;

        var result = await _salesItemTypes.Find(s => s.IsActive).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    private void InvalidateSalesItemTypeCache()
    {
        _cache.Remove("all_sales_item_types");
        _cache.Remove("active_sales_item_types");
    }

    public async Task<SalesItemType?> GetSalesItemTypeByIdAsync(string id) =>
        await _salesItemTypes.Find(s => s.Id == id).FirstOrDefaultAsync();

    public async Task<SalesItemType> CreateSalesItemTypeAsync(SalesItemType itemType)
    {
        itemType.CreatedAt = GetIstNow();
        itemType.UpdatedAt = GetIstNow();
        await _salesItemTypes.InsertOneAsync(itemType);
        InvalidateSalesItemTypeCache();
        return itemType;
    }

    public async Task<SalesItemType?> UpdateSalesItemTypeAsync(string id, SalesItemType itemType)
    {
        itemType.UpdatedAt = GetIstNow();
        var result = await _salesItemTypes.ReplaceOneAsync(s => s.Id == id, itemType);
        InvalidateSalesItemTypeCache();
        return result.ModifiedCount > 0 ? itemType : null;
    }

    public async Task<bool> DeleteSalesItemTypeAsync(string id)
    {
        var result = await _salesItemTypes.DeleteOneAsync(s => s.Id == id);
        InvalidateSalesItemTypeCache();
        return result.DeletedCount > 0;
    }

    public async Task InitializeDefaultSalesItemTypesAsync()
    {
        var count = await _salesItemTypes.CountDocumentsAsync(_ => true);
        if (count == 0)
        {
            var defaultItems = new List<SalesItemType>
            {
                new() { ItemName = "Tea - 5", DefaultPrice = 5, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Tea - 10", DefaultPrice = 10, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Tea - 20", DefaultPrice = 20, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Tea - 30", DefaultPrice = 30, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Black Tea", DefaultPrice = 10, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Tea Parcel", DefaultPrice = 50, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Coffee", DefaultPrice = 20, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Biscuit", DefaultPrice = 10, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Cigarete", DefaultPrice = 20, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Snacks", DefaultPrice = 15, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Water", DefaultPrice = 20, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ItemName = "Campa", DefaultPrice = 30, IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() }
            };

            await _salesItemTypes.InsertManyAsync(defaultItems);
        }
    }

    #endregion

    #region OfflineExpenseType Methods

    public async Task<List<OfflineExpenseType>> GetAllOfflineExpenseTypesAsync()
    {
        const string cacheKey = "all_offline_expense_types";
        if (_cache.TryGetValue(cacheKey, out List<OfflineExpenseType>? cached) && cached != null)
            return cached;

        var result = await _offlineExpenseTypes.Find(_ => true).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    public async Task<List<OfflineExpenseType>> GetActiveOfflineExpenseTypesAsync()
    {
        const string cacheKey = "active_offline_expense_types";
        if (_cache.TryGetValue(cacheKey, out List<OfflineExpenseType>? cached) && cached != null)
            return cached;

        var result = await _offlineExpenseTypes.Find(e => e.IsActive).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    private void InvalidateOfflineExpenseTypeCache()
    {
        _cache.Remove("all_offline_expense_types");
        _cache.Remove("active_offline_expense_types");
    }

    public async Task<OfflineExpenseType?> GetOfflineExpenseTypeByIdAsync(string id)
    {
        return await _offlineExpenseTypes.Find(e => e.Id == id).FirstOrDefaultAsync();
    }

    public async Task<OfflineExpenseType> CreateOfflineExpenseTypeAsync(CreateOfflineExpenseTypeRequest request)
    {
        var expenseType = new OfflineExpenseType
        {
            ExpenseType = request.ExpenseType,
            IsActive = true,
            CreatedAt = GetIstNow(),
            UpdatedAt = GetIstNow()
        };

        await _offlineExpenseTypes.InsertOneAsync(expenseType);
        InvalidateOfflineExpenseTypeCache();
        return expenseType;
    }

    public async Task<bool> UpdateOfflineExpenseTypeAsync(string id, CreateOfflineExpenseTypeRequest request)
    {
        var update = Builders<OfflineExpenseType>.Update
            .Set(e => e.ExpenseType, request.ExpenseType)
            .Set(e => e.UpdatedAt, GetIstNow());

        var result = await _offlineExpenseTypes.UpdateOneAsync(e => e.Id == id, update);
        InvalidateOfflineExpenseTypeCache();
        return result.ModifiedCount > 0;
    }

    public async Task<bool> DeleteOfflineExpenseTypeAsync(string id)
    {
        var result = await _offlineExpenseTypes.DeleteOneAsync(e => e.Id == id);
        InvalidateOfflineExpenseTypeCache();
        return result.DeletedCount > 0;
    }

    public async Task InitializeDefaultOfflineExpenseTypesAsync()
    {
        var count = await _offlineExpenseTypes.CountDocumentsAsync(_ => true);
        if (count == 0)
        {
            var defaultExpenseTypes = new List<OfflineExpenseType>
            {
                new() { ExpenseType = "Milk", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Cup", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Cigarete", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Biscuit", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Rent", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Grocerry", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Misc", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Tea", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Water", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Chicken", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Cold Drinks", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Packaging", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Utensils", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Kitkat/Oreo", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Egg", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Veggie", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Sugar", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Paneer", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Bread", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Fund (Save)", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
                new() { ExpenseType = "Ice cream", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() }
            };

            await _offlineExpenseTypes.InsertManyAsync(defaultExpenseTypes);
        }
    }

    #endregion

    #region OnlineExpenseType Methods

    public async Task<List<OnlineExpenseType>> GetAllOnlineExpenseTypesAsync()
    {
        const string cacheKey = "all_online_expense_types";
        if (_cache.TryGetValue(cacheKey, out List<OnlineExpenseType>? cached) && cached != null)
            return cached;

        var result = await _onlineExpenseTypes.Find(_ => true).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    public async Task<List<OnlineExpenseType>> GetActiveOnlineExpenseTypesAsync()
    {
        const string cacheKey = "active_online_expense_types";
        if (_cache.TryGetValue(cacheKey, out List<OnlineExpenseType>? cached) && cached != null)
            return cached;

        var result = await _onlineExpenseTypes.Find(t => t.IsActive).ToListAsync();
        _cache.Set(cacheKey, result, CacheDuration);
        return result;
    }

    private void InvalidateOnlineExpenseTypeCache()
    {
        _cache.Remove("all_online_expense_types");
        _cache.Remove("active_online_expense_types");
    }

    public async Task<OnlineExpenseType?> GetOnlineExpenseTypeByIdAsync(string id)
    {
        return await _onlineExpenseTypes.Find(t => t.Id == id).FirstOrDefaultAsync();
    }

    public async Task<OnlineExpenseType> CreateOnlineExpenseTypeAsync(CreateOnlineExpenseTypeRequest request)
    {
        var expenseType = new OnlineExpenseType
        {
            ExpenseType = request.ExpenseType,
            IsActive = true,
            CreatedAt = GetIstNow(),
            UpdatedAt = GetIstNow()
        };

        await _onlineExpenseTypes.InsertOneAsync(expenseType);
        InvalidateOnlineExpenseTypeCache();
        return expenseType;
    }

    public async Task UpdateOnlineExpenseTypeAsync(string id, CreateOnlineExpenseTypeRequest request)
    {
        var update = Builders<OnlineExpenseType>.Update
            .Set(t => t.ExpenseType, request.ExpenseType)
            .Set(t => t.UpdatedAt, GetIstNow());

        await _onlineExpenseTypes.UpdateOneAsync(t => t.Id == id, update);
        InvalidateOnlineExpenseTypeCache();
    }

    public async Task DeleteOnlineExpenseTypeAsync(string id)
    {
        await _onlineExpenseTypes.DeleteOneAsync(t => t.Id == id);
        InvalidateOnlineExpenseTypeCache();
    }

    public async Task InitializeDefaultOnlineExpenseTypesAsync()
    {
        var existingCount = await _onlineExpenseTypes.CountDocumentsAsync(_ => true);
        if (existingCount > 0)
        {
            return; // Already initialized
        }

        var defaultExpenseTypes = new List<OnlineExpenseType>
        {
            new() { ExpenseType = "Grocerry", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Tea", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Buiscuit", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Snacks", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Sabji & Plate", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Print", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Cigarette", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Water & Cold Drinks", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Sabji", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Bread & Banner", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Vishal Megamart", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Bread", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Bread & Others", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Foils & Others", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Grocerry & Chicken", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Misc", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Campa", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Milk", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Chicken", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Hyperpure", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Coffee", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Piu Salary", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Packaging", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Sabji & Others", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Ice Cube", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Blinkit", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() },
            new() { ExpenseType = "Printing", IsActive = true, CreatedAt = GetIstNow(), UpdatedAt = GetIstNow() }
        };

        await _onlineExpenseTypes.InsertManyAsync(defaultExpenseTypes);
    }

    #endregion

    #region Daily Cash Reconciliation Methods

    private static string NormalizePaymentMethod(string? paymentMethod)
    {
        if (string.IsNullOrWhiteSpace(paymentMethod))
        {
            return string.Empty;
        }

        var chars = paymentMethod.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit);
        return new string(chars.ToArray());
    }

    private static bool IsOnlineExpensePaymentMethod(string? paymentMethod)
    {
        var normalized = NormalizePaymentMethod(paymentMethod);
        return normalized == "online" ||
               normalized == "card" ||
               normalized == "upi" ||
               normalized == "banktransfer";
    }

    private static bool IsOnlineOrderPaymentMethod(string? paymentMethod)
    {
        var normalized = NormalizePaymentMethod(paymentMethod);
        return normalized == "online" ||
               normalized == "card" ||
               normalized == "upi" ||
               normalized == "upiqr" ||
               normalized == "razorpay" ||
               normalized == "prepaid";
    }

    private async Task<decimal> GetOnlineExpensesForDateAsync(DateTime date, string? outletId)
    {
        var (startOfDay, endOfDay) = GetStorageRangeForIstDay(date);
        var filter = Builders<Expense>.Filter.And(
            Builders<Expense>.Filter.Gte(e => e.Date, startOfDay),
            Builders<Expense>.Filter.Lt(e => e.Date, endOfDay),
            Builders<Expense>.Filter.Ne(e => e.IsDeleted, true)
        );

        if (!string.IsNullOrEmpty(outletId))
        {
            filter &= Builders<Expense>.Filter.Eq(e => e.OutletId, outletId);
        }

        var expenses = await _expenses.Find(filter).ToListAsync();
        return expenses.Where(e => IsOnlineExpensePaymentMethod(e.PaymentMethod)).Sum(e => e.Amount);
    }

    private static decimal ReadSummaryDecimal(object? summary, string propertyName)
    {
        if (summary == null)
        {
            return 0;
        }

        var property = summary.GetType().GetProperty(propertyName);
        if (property == null)
        {
            return 0;
        }

        var value = property.GetValue(summary);
        return value switch
        {
            decimal d => d,
            double d => (decimal)d,
            float f => (decimal)f,
            int i => i,
            long l => l,
            _ => 0
        };
    }

    // Create a new cash reconciliation record
    public async Task<DailyCashReconciliation> CreateCashReconciliationAsync(DailyCashReconciliation reconciliation, string userId)
    {
        reconciliation.Date = NormalizeToIstCalendarDate(reconciliation.Date);
        reconciliation.ReconciledBy = userId;
        reconciliation.CreatedAt = GetIstNow();
        reconciliation.UpdatedAt = GetIstNow();
        
        // Get previous day's closing balance as today's opening balance
        var previousDay = reconciliation.Date.AddDays(-1);
        var previousReconciliation = await GetCashReconciliationByDateAsync(previousDay, reconciliation.OutletId);
        
        if (previousReconciliation != null)
        {
            reconciliation.OpeningCashBalance = previousReconciliation.ClosingCashBalance;
            reconciliation.OpeningCoinBalance = previousReconciliation.ClosingCoinBalance;
            reconciliation.OpeningOnlineBalance = previousReconciliation.ClosingOnlineBalance;
        }
        else
        {
            // First reconciliation - use provided opening balances or zero
            // Opening balances should be set by the caller if this is the first entry
        }

        // Always use outlet-scoped summary as source of truth for expected values
        var salesSummary = await GetDailySalesSummaryForReconciliationAsync(reconciliation.Date, reconciliation.OutletId);
        reconciliation.ExpectedCash = ReadSummaryDecimal(salesSummary, "ExpectedCash");
        reconciliation.ExpectedCoins = 0; // user splits counted cash into notes/coins
        reconciliation.ExpectedOnline = ReadSummaryDecimal(salesSummary, "ExpectedOnline");
        
        var onlineExpenses = await GetOnlineExpensesForDateAsync(reconciliation.Date, reconciliation.OutletId);
        
        // Calculate totals and deficits
        reconciliation.ExpectedTotal = reconciliation.ExpectedCash + reconciliation.ExpectedCoins + reconciliation.ExpectedOnline;
        reconciliation.CountedTotal = reconciliation.CountedCash + reconciliation.CountedCoins + reconciliation.ActualOnline;
        reconciliation.CashDeficit = reconciliation.ExpectedCash - reconciliation.CountedCash;
        reconciliation.CoinDeficit = reconciliation.ExpectedCoins - reconciliation.CountedCoins;
        reconciliation.OnlineDeficit = reconciliation.ExpectedOnline - reconciliation.ActualOnline;
        reconciliation.TotalDeficit = reconciliation.ExpectedTotal - reconciliation.CountedTotal;
        
        // Closing balances
        // Cash & Coins = Today's collected amounts minus savings transferred out
        reconciliation.ClosingCashBalance = reconciliation.CountedCash - reconciliation.SavingsAmount;
        reconciliation.ClosingCoinBalance = reconciliation.CountedCoins;
        // Online = Previous online balance + today's online collection - online expenses
        reconciliation.ClosingOnlineBalance = reconciliation.OpeningOnlineBalance + reconciliation.ActualOnline - onlineExpenses;
        
        await _cashReconciliations.InsertOneAsync(reconciliation);
        return reconciliation;
    }

    // Get reconciliation for a specific date
    public async Task<DailyCashReconciliation?> GetCashReconciliationByDateAsync(DateTime date, string? outletId = null)
    {
        date = NormalizeToIstCalendarDate(date);
        var (startOfDay, endOfDay) = GetStorageRangeForIstDay(date);
        
        var filterBuilder = Builders<DailyCashReconciliation>.Filter;
        var filter = filterBuilder.Gte(r => r.Date, startOfDay) & filterBuilder.Lt(r => r.Date, endOfDay);
        
        if (!string.IsNullOrEmpty(outletId))
            filter &= filterBuilder.Eq(r => r.OutletId, outletId);
        
        return await _cashReconciliations
            .Find(filter)
            .FirstOrDefaultAsync();
    }

    // Get all reconciliations within date range
    public async Task<List<DailyCashReconciliation>> GetCashReconciliationsAsync(DateTime? startDate = null, DateTime? endDate = null, string? outletId = null)
    {
        var filter = Builders<DailyCashReconciliation>.Filter.Empty;
        
        if (startDate.HasValue)
        {
            var normalizedStart = NormalizeToIstCalendarDate(startDate.Value);
            var (start, _) = GetStorageRangeForIstDay(normalizedStart);
            filter &= Builders<DailyCashReconciliation>.Filter.Gte(r => r.Date, start);
        }
        
        if (endDate.HasValue)
        {
            var normalizedEnd = NormalizeToIstCalendarDate(endDate.Value);
            var (_, endExclusive) = GetStorageRangeForIstDay(normalizedEnd);
            filter &= Builders<DailyCashReconciliation>.Filter.Lt(r => r.Date, endExclusive);
        }
        
        if (!string.IsNullOrEmpty(outletId))
        {
            filter &= Builders<DailyCashReconciliation>.Filter.Eq(r => r.OutletId, outletId);
        }
        
        return await _cashReconciliations
            .Find(filter)
            .SortByDescending(r => r.Date)
            .ToListAsync();
    }

    // Update a cash reconciliation record
    public async Task<DailyCashReconciliation?> UpdateCashReconciliationAsync(string id, DailyCashReconciliation reconciliation)
    {
        reconciliation.Date = NormalizeToIstCalendarDate(reconciliation.Date);
        reconciliation.UpdatedAt = GetIstNow();
        
        // Get previous day's closing balance for opening balance
        var previousDay = reconciliation.Date.AddDays(-1);
        var previousReconciliation = await GetCashReconciliationByDateAsync(previousDay, reconciliation.OutletId);
        
        if (previousReconciliation != null)
        {
            reconciliation.OpeningCashBalance = previousReconciliation.ClosingCashBalance;
            reconciliation.OpeningCoinBalance = previousReconciliation.ClosingCoinBalance;
            reconciliation.OpeningOnlineBalance = previousReconciliation.ClosingOnlineBalance;
        }

        // Always use outlet-scoped summary as source of truth for expected values
        var salesSummary = await GetDailySalesSummaryForReconciliationAsync(reconciliation.Date, reconciliation.OutletId);
        reconciliation.ExpectedCash = ReadSummaryDecimal(salesSummary, "ExpectedCash");
        reconciliation.ExpectedCoins = 0; // user splits counted cash into notes/coins
        reconciliation.ExpectedOnline = ReadSummaryDecimal(salesSummary, "ExpectedOnline");
        
        var onlineExpenses = await GetOnlineExpensesForDateAsync(reconciliation.Date, reconciliation.OutletId);
        
        // Recalculate totals and deficits
        reconciliation.ExpectedTotal = reconciliation.ExpectedCash + reconciliation.ExpectedCoins + reconciliation.ExpectedOnline;
        reconciliation.CountedTotal = reconciliation.CountedCash + reconciliation.CountedCoins + reconciliation.ActualOnline;
        reconciliation.CashDeficit = reconciliation.ExpectedCash - reconciliation.CountedCash;
        reconciliation.CoinDeficit = reconciliation.ExpectedCoins - reconciliation.CountedCoins;
        reconciliation.OnlineDeficit = reconciliation.ExpectedOnline - reconciliation.ActualOnline;
        reconciliation.TotalDeficit = reconciliation.ExpectedTotal - reconciliation.CountedTotal;
        
        // Closing balances
        // Cash & Coins = Today's collected amounts minus savings transferred out
        reconciliation.ClosingCashBalance = reconciliation.CountedCash - reconciliation.SavingsAmount;
        reconciliation.ClosingCoinBalance = reconciliation.CountedCoins;
        // Online = Previous online balance + today's online collection - online expenses
        reconciliation.ClosingOnlineBalance = reconciliation.OpeningOnlineBalance + reconciliation.ActualOnline - onlineExpenses;
        
        var result = await _cashReconciliations.ReplaceOneAsync(r => r.Id == id, reconciliation);
        return result.ModifiedCount > 0 ? reconciliation : null;
    }

    // Bulk create cash reconciliations
    public async Task<List<DailyCashReconciliation>> BulkCreateCashReconciliationsAsync(List<DailyCashReconciliation> reconciliations, string userId)
    {
        reconciliations.ForEach(r => r.Date = NormalizeToIstCalendarDate(r.Date));

        // Sort by date to process in chronological order
        reconciliations = reconciliations.OrderBy(r => r.Date).ToList();
        
        // Get the first date's previous day closing balance from database
        decimal openingCashBalance = 0;
        decimal openingCoinBalance = 0;
        decimal openingOnlineBalance = 0;
        
        if (reconciliations.Any())
        {
            var firstDate = reconciliations.First().Date;
            var previousDay = firstDate.AddDays(-1);
            var firstOutletId = reconciliations.First().OutletId;
            var previousReconciliation = await GetCashReconciliationByDateAsync(previousDay, firstOutletId);
            
            if (previousReconciliation != null)
            {
                openingCashBalance = previousReconciliation.ClosingCashBalance;
                openingCoinBalance = previousReconciliation.ClosingCoinBalance;
                openingOnlineBalance = previousReconciliation.ClosingOnlineBalance;
            }
        }
        
        foreach (var reconciliation in reconciliations)
        {
            reconciliation.ReconciledBy = userId;
            reconciliation.CreatedAt = GetIstNow();
            reconciliation.UpdatedAt = GetIstNow();
            
            // Get sales summary to auto-calculate expected values
            var salesSummary = await GetDailySalesSummaryForReconciliationAsync(reconciliation.Date, reconciliation.OutletId);
            if (salesSummary != null)
            {
                reconciliation.ExpectedCash = ReadSummaryDecimal(salesSummary, "ExpectedCash");
                reconciliation.ExpectedCoins = 0; // Part of cash, user splits during counting
                reconciliation.ExpectedOnline = ReadSummaryDecimal(salesSummary, "ExpectedOnline");
            }
            
            // Use the running balance (from previous reconciliation in the batch)
            reconciliation.OpeningCashBalance = openingCashBalance;
            reconciliation.OpeningCoinBalance = openingCoinBalance;
            reconciliation.OpeningOnlineBalance = openingOnlineBalance;
            
            var onlineExpenses = await GetOnlineExpensesForDateAsync(reconciliation.Date, reconciliation.OutletId);
            
            // Calculate totals and deficits
            reconciliation.ExpectedTotal = reconciliation.ExpectedCash + reconciliation.ExpectedCoins + reconciliation.ExpectedOnline;
            reconciliation.CountedTotal = reconciliation.CountedCash + reconciliation.CountedCoins + reconciliation.ActualOnline;
            reconciliation.CashDeficit = reconciliation.ExpectedCash - reconciliation.CountedCash;
            reconciliation.CoinDeficit = reconciliation.ExpectedCoins - reconciliation.CountedCoins;
            reconciliation.OnlineDeficit = reconciliation.ExpectedOnline - reconciliation.ActualOnline;
            reconciliation.TotalDeficit = reconciliation.ExpectedTotal - reconciliation.CountedTotal;
            
            // Closing balances
            // Cash & Coins = Today's collected amounts minus savings transferred out
            reconciliation.ClosingCashBalance = reconciliation.CountedCash - reconciliation.SavingsAmount;
            reconciliation.ClosingCoinBalance = reconciliation.CountedCoins;
            // Online = Previous online balance + today's online collection - online expenses
            reconciliation.ClosingOnlineBalance = reconciliation.OpeningOnlineBalance + reconciliation.ActualOnline - onlineExpenses;
            
            // Update running balance for next iteration
            openingCashBalance = reconciliation.ClosingCashBalance;
            openingCoinBalance = reconciliation.ClosingCoinBalance;
            openingOnlineBalance = reconciliation.ClosingOnlineBalance;
        }
        
        await _cashReconciliations.InsertManyAsync(reconciliations);
        return reconciliations;
    }

    // Delete a cash reconciliation record
    public async Task<bool> DeleteCashReconciliationAsync(string id)
    {
        var result = await _cashReconciliations.DeleteOneAsync(r => r.Id == id);
        return result.DeletedCount > 0;
    }

    // Get reconciliation summary for a date range
    public async Task<object> GetCashReconciliationSummaryAsync(DateTime startDate, DateTime endDate, string? outletId = null)
    {
        var reconciliations = await GetCashReconciliationsAsync(startDate, endDate, outletId);
        
        return new
        {
            TotalDays = reconciliations.Count,
            TotalExpectedCash = reconciliations.Sum(r => r.ExpectedCash),
            TotalExpectedCoins = reconciliations.Sum(r => r.ExpectedCoins),
            TotalExpectedOnline = reconciliations.Sum(r => r.ExpectedOnline),
            TotalExpected = reconciliations.Sum(r => r.ExpectedTotal),
            TotalCountedCash = reconciliations.Sum(r => r.CountedCash),
            TotalCountedCoins = reconciliations.Sum(r => r.CountedCoins),
            TotalActualOnline = reconciliations.Sum(r => r.ActualOnline),
            TotalCounted = reconciliations.Sum(r => r.CountedTotal),
            TotalCashDeficit = reconciliations.Sum(r => r.CashDeficit),
            TotalCoinDeficit = reconciliations.Sum(r => r.CoinDeficit),
            TotalOnlineDeficit = reconciliations.Sum(r => r.OnlineDeficit),
            TotalDeficit = reconciliations.Sum(r => r.TotalDeficit),
            TotalSavings = reconciliations.Sum(r => r.SavingsAmount),
            ReconciledDays = reconciliations.Count(r => r.IsReconciled),
            UnreconciledDays = reconciliations.Count(r => !r.IsReconciled)
        };
    }

    // Get sales summary for expected values calculation
    public async Task<object> GetDailySalesSummaryForReconciliationAsync(DateTime date, string? outletId = null)
    {
        var (startOfDay, endOfDay) = GetStorageRangeForIstDay(date);
        
        // Build filters with outlet ID
        var filterBuilder = Builders<Sales>.Filter;
        var filter = filterBuilder.Gte(s => s.Date, startOfDay) & 
                     filterBuilder.Lt(s => s.Date, endOfDay) &
                     filterBuilder.Ne(s => s.IsDeleted, true);
        
        if (!string.IsNullOrEmpty(outletId))
        {
            filter &= filterBuilder.Eq(s => s.OutletId, outletId);
        }
        
        var sales = await _sales.Find(filter).ToListAsync();
        
        var cashSales = sales.Where(s => s.PaymentMethod.Equals("Cash", StringComparison.OrdinalIgnoreCase)).Sum(s => s.TotalAmount);
        var cardSales = sales.Where(s => s.PaymentMethod.Equals("Card", StringComparison.OrdinalIgnoreCase) || 
                                         s.PaymentMethod.Equals("UPI", StringComparison.OrdinalIgnoreCase)).Sum(s => s.TotalAmount);
        var onlineSales = sales.Where(s => s.PaymentMethod.Equals("Online", StringComparison.OrdinalIgnoreCase)).Sum(s => s.TotalAmount);
        
        // Get online orders for the date
        var ordersFilter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Gte(o => o.CreatedAt, startOfDay),
            Builders<Order>.Filter.Lt(o => o.CreatedAt, endOfDay),
            Builders<Order>.Filter.Ne(o => o.Status, "cancelled"),
            Builders<Order>.Filter.Ne(o => o.Status, "rejected"),
            Builders<Order>.Filter.Ne(o => o.IsDeleted, true)
        );
        if (!string.IsNullOrEmpty(outletId))
        {
            ordersFilter &= Builders<Order>.Filter.Eq(o => o.OutletId, outletId);
        }
        
        var orders = await _orders.Find(ordersFilter).ToListAsync();
        
        var onlineOrderTotal = orders
            .Where(o => IsOnlineOrderPaymentMethod(o.PaymentMethod))
            .Sum(o => o.Total);
        
        // Get expenses for the date
        var expensesFilter = Builders<Expense>.Filter.And(
            Builders<Expense>.Filter.Gte(e => e.Date, startOfDay),
            Builders<Expense>.Filter.Lt(e => e.Date, endOfDay),
            Builders<Expense>.Filter.Ne(e => e.IsDeleted, true)
        );
        if (!string.IsNullOrEmpty(outletId))
        {
            expensesFilter &= Builders<Expense>.Filter.Eq(e => e.OutletId, outletId);
        }
        
        var expenses = await _expenses.Find(expensesFilter).ToListAsync();
        
        var cashExpenses = expenses.Where(e => e.PaymentMethod.Equals("Cash", StringComparison.OrdinalIgnoreCase)).Sum(e => e.Amount);
        var onlineExpenses = expenses.Where(e => IsOnlineExpensePaymentMethod(e.PaymentMethod)).Sum(e => e.Amount);
        
        // Get previous day's closing balance to calculate expected cash
        var previousDay = date.AddDays(-1);
        var previousReconciliation = await GetCashReconciliationByDateAsync(previousDay, outletId);
        
        var openingCashBalance = previousReconciliation?.ClosingCashBalance ?? 0;
        var openingCoinBalance = previousReconciliation?.ClosingCoinBalance ?? 0;
        var openingOnlineBalance = previousReconciliation?.ClosingOnlineBalance ?? 0;
        
        // Expected cash = Opening balance + Today's cash sales - Today's cash expenses
        var expectedCash = openingCashBalance + openingCoinBalance + cashSales - cashExpenses;
        
        // Expected online = Opening online balance + Today's online collection - Today's online expenses
        var expectedOnline = openingOnlineBalance + cardSales + onlineSales + onlineOrderTotal - onlineExpenses;
        
        return new
        {
            Date = date,
            CashSales = cashSales,
            CardSales = cardSales,
            OnlineSales = onlineSales,
            OnlineOrderTotal = onlineOrderTotal,
            TotalSales = cashSales + cardSales + onlineSales,
            TotalWithOrders = cashSales + cardSales + onlineSales + onlineOrderTotal,
            CashExpenses = cashExpenses,
            OnlineExpenses = onlineExpenses,
            OpeningCashBalance = openingCashBalance,
            OpeningCoinBalance = openingCoinBalance,
            OpeningOnlineBalance = openingOnlineBalance,
            NetCash = cashSales - cashExpenses,
            NetOnline = cardSales + onlineSales + onlineOrderTotal - onlineExpenses,
            ExpectedCash = expectedCash,
            ExpectedOnline = expectedOnline
        };
    }

    #endregion

    #region Online Sales Management

    private static bool IsWebSalesPlatform(string? platform)
        => string.Equals(platform?.Trim(), "Web Sales", StringComparison.OrdinalIgnoreCase);

    private static OnlineSale MapOrderToWebSale(Order order)
    {
        var totalDiscount = (order.DiscountAmount) + (order.LoyaltyDiscountAmount);
        var packagingLikeCharges = (order.Tax) + (order.PlatformCharge) + (order.DeliveryFee);

        return new OnlineSale
        {
            Id = null,
            OutletId = order.OutletId,
            Platform = "Web Sales",
            OrderId = order.Id ?? string.Empty,
            CustomerName = order.Username,
            OrderAt = Helpers.OrderDateHelper.ToIstCreatedAt(order),
            OrderedItems = order.Items?.Select(i => new OrderedItem
            {
                Quantity = i.Quantity,
                ItemName = i.Name,
                MenuItemId = i.MenuItemId
            }).ToList() ?? new List<OrderedItem>(),
            BillSubTotal = order.Subtotal,
            PackagingCharges = packagingLikeCharges,
            DiscountAmount = totalDiscount,
            TotalCommissionable = order.Subtotal,
            Payout = order.Total,
            PlatformDeduction = 0,
            Distance = 0,
            Freebies = 0,
            UploadedBy = order.Username,
            CreatedAt = order.CreatedAt,
            UpdatedAt = order.UpdatedAt
        };
    }

    private async Task<List<OnlineSale>> GetWebSalesFromOrdersAsync(DateTime? startOfDay = null, DateTime? endOfDay = null, string? outletId = null, int? limit = Helpers.PaginationHelper.SafetyLimit, bool webChannelOnly = false)
    {
        var orderFilters = new List<FilterDefinition<Order>>
        {
            Builders<Order>.Filter.Ne(o => o.Status, "cancelled"),
            Builders<Order>.Filter.Ne(o => o.Status, "rejected"),
            Builders<Order>.Filter.Ne(o => o.IsDeleted, true)
        };

        if (startOfDay.HasValue || endOfDay.HasValue)
            orderFilters.Add(Helpers.OrderDateHelper.CreatedInRange(startOfDay, endOfDay?.Date.AddDays(1)));
        if (!string.IsNullOrWhiteSpace(outletId))
            orderFilters.Add(Builders<Order>.Filter.Eq(o => o.OutletId, outletId));

        var orderFilter = Builders<Order>.Filter.And(orderFilters);
        var marker = Builders<Order>.Filter;
        IFindFluent<Order, Order> markedQuery = _orders.Find(orderFilter & marker.Eq(o => o.CreatedAtIsUtc, true))
            .SortByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id);
        IFindFluent<Order, Order> legacyQuery = _orders.Find(orderFilter & marker.Ne(o => o.CreatedAtIsUtc, true))
            .SortByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id);
        if (limit.HasValue) { markedQuery = markedQuery.Limit(limit.Value); legacyQuery = legacyQuery.Limit(limit.Value); }
        var marked = markedQuery.ToListAsync();
        var legacy = legacyQuery.ToListAsync();
        await Task.WhenAll(marked, legacy);
        var combined = marked.Result.Concat(legacy.Result);
        var orders = limit.HasValue
            ? Helpers.OrderDateHelper.TakeLatest(combined, limit.Value)
            : combined.OrderByDescending(Helpers.OrderDateHelper.ToIstCreatedAt)
                .ThenByDescending(order => order.Id, StringComparer.Ordinal).ToList();

        return orders.Where(order => !webChannelOnly || Helpers.OrderChannelHelper.IsWebOrder(order))
            .Select(MapOrderToWebSale).ToList();
    }

    public async Task<List<OnlineSale>> GetAnalyticsOnlineSalesByDateRangeAsync(
        string? platform, DateTime startDate, DateTime endDate, string? outletId, bool includeWebSales,
        bool includeAllOrderTypes = false)
    {
        var webOnly = includeWebSales && IsWebSalesPlatform(platform);
        var sales = webOnly
            ? new List<OnlineSale>()
            : await GetOnlineSalesByDateRangeAsync(platform, startDate, endDate, outletId);
        if (includeWebSales && (string.IsNullOrWhiteSpace(platform) || webOnly))
        {
            var web = await GetWebSalesFromOrdersAsync(startDate.Date, endDate.Date, outletId, limit: null, webChannelOnly: !includeAllOrderTypes);
            sales.AddRange(web);
        }
        return sales;
    }

    public async Task<List<OnlineSale>> GetDashboardOnlineSalesAsync(string outletId, DateTime startDate, DateTime endExclusive)
    {
        var builder = Builders<OnlineSale>.Filter;
        var filter = builder.Eq(sale => sale.OutletId, outletId)
            & builder.Gte(sale => sale.OrderAt, Helpers.IstDateHelper.IstWallTimeToUtc(startDate))
            & builder.Lt(sale => sale.OrderAt, Helpers.IstDateHelper.IstWallTimeToUtc(endExclusive));
        var recorded = _onlineSales.Find(filter).Project<OnlineSale>(_onlineSaleListProjection).ToListAsync();
        var web = GetWebSalesFromOrdersAsync(startDate, endExclusive.AddDays(-1), outletId, limit: null);
        await Task.WhenAll(recorded, web);
        return recorded.Result.Concat(web.Result).ToList();
    }

    public async Task<List<OnlineSale>> GetOnlineSalesAsync(string? platform = null, string? outletId = null, int? page = null, int? pageSize = null, bool includeWebSales = false)
    {
        var webOnly = IsWebSalesPlatform(platform);

        if (!includeWebSales || webOnly)
        {
            if (includeWebSales && webOnly)
            {
                var webSales = await GetWebSalesFromOrdersAsync(outletId: outletId);
                if (page.HasValue && pageSize.HasValue)
                    return webSales.Skip((page.Value - 1) * pageSize.Value).Take(pageSize.Value).ToList();

                return webSales;
            }

        var filterBuilder = Builders<OnlineSale>.Filter;
        var filters = new List<FilterDefinition<OnlineSale>>();
        
        if (!string.IsNullOrEmpty(platform))
            filters.Add(filterBuilder.Eq(s => s.Platform, platform));
            
        if (!string.IsNullOrEmpty(outletId))
            filters.Add(filterBuilder.Eq(s => s.OutletId, outletId));

        var filter = filters.Count > 0 
            ? filterBuilder.And(filters) 
            : filterBuilder.Empty;

        var fluent = _onlineSales.Find(filter)
            .SortByDescending(s => s.OrderAt)
            .Project<OnlineSale>(_onlineSaleListProjection);

            if (page.HasValue && pageSize.HasValue)
                return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

            return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
        }

        var dbSales = await GetOnlineSalesAsync(platform, outletId, null, null, includeWebSales: false);
        var webOnlyFilter = string.IsNullOrWhiteSpace(platform) || IsWebSalesPlatform(platform);
        var webSalesMerged = webOnlyFilter
            ? await GetWebSalesFromOrdersAsync(outletId: outletId)
            : new List<OnlineSale>();

        var merged = dbSales
            .Concat(webSalesMerged)
            .OrderByDescending(s => s.OrderAt)
            .ToList();

        if (page.HasValue && pageSize.HasValue)
            return merged.Skip((page.Value - 1) * pageSize.Value).Take(pageSize.Value).ToList();

        return merged.Take(Helpers.PaginationHelper.SafetyLimit).ToList();
    }

    public async Task<long> GetOnlineSalesCountAsync(string? platform = null, string? outletId = null, bool includeWebSales = false)
    {
        var webOnly = IsWebSalesPlatform(platform);

        if (includeWebSales && webOnly)
        {
            var webCount = await GetWebSalesFromOrdersAsync(outletId: outletId);
            return webCount.Count;
        }

        var filterBuilder = Builders<OnlineSale>.Filter;
        var filters = new List<FilterDefinition<OnlineSale>>();
        if (!string.IsNullOrEmpty(platform))
            filters.Add(filterBuilder.Eq(s => s.Platform, platform));
        if (!string.IsNullOrEmpty(outletId))
            filters.Add(filterBuilder.Eq(s => s.OutletId, outletId));
        var filter = filters.Count > 0 ? filterBuilder.And(filters) : filterBuilder.Empty;
        var dbCount = await _onlineSales.CountDocumentsAsync(filter);

        if (!includeWebSales)
            return dbCount;

        if (!string.IsNullOrWhiteSpace(platform) && !IsWebSalesPlatform(platform))
            return dbCount;

        var webCountAll = await GetWebSalesFromOrdersAsync(outletId: outletId);
        return dbCount + webCountAll.Count;
    }

    public async Task<List<OnlineSale>> GetOnlineSalesByDateRangeAsync(string? platform, DateTime startDate, DateTime endDate, string? outletId = null, bool includeWebSales = false)
    {
        // Dates are received as IST dates (YYYY-MM-DD), treat them as IST for filtering
        var startOfDay = startDate.Date;
        var endOfDay = endDate.Date.AddDays(1).AddTicks(-1);

        if (includeWebSales && IsWebSalesPlatform(platform))
        {
            return await GetWebSalesFromOrdersAsync(startOfDay, endOfDay, outletId);
        }

        var filterBuilder = Builders<OnlineSale>.Filter;
        var filters = new List<FilterDefinition<OnlineSale>>
        {
            filterBuilder.Gte(s => s.OrderAt, startOfDay),
            filterBuilder.Lte(s => s.OrderAt, endOfDay)
        };

        if (!string.IsNullOrEmpty(platform))
            filters.Add(filterBuilder.Eq(s => s.Platform, platform));
            
        if (!string.IsNullOrEmpty(outletId))
            filters.Add(filterBuilder.Eq(s => s.OutletId, outletId));

        var filter = filterBuilder.And(filters);

        var dbSales = await _onlineSales.Find(filter)
            .SortByDescending(s => s.OrderAt)
            .Project<OnlineSale>(_onlineSaleListProjection)
            .ToListAsync();

        if (!includeWebSales)
            return dbSales;

        if (!string.IsNullOrWhiteSpace(platform) && !IsWebSalesPlatform(platform))
            return dbSales;

        var webSales = await GetWebSalesFromOrdersAsync(startOfDay, endOfDay, outletId);
        return dbSales
            .Concat(webSales)
            .OrderByDescending(s => s.OrderAt)
            .ToList();
    }

    public async Task<List<DailyOnlineIncomeResponse>> GetDailyOnlineIncomeAsync(DateTime startDate, DateTime endDate, string? outletId = null, bool includeWebSales = false)
    {
        // Dates are received as IST dates (YYYY-MM-DD), treat them as IST for filtering
        var startOfDay = startDate.Date;
        var endOfDay = endDate.Date.AddDays(1).AddTicks(-1);

        if (includeWebSales)
        {
            var combinedSales = await GetOnlineSalesByDateRangeAsync(null, startDate, endDate, outletId, includeWebSales: true);
            return combinedSales
                .GroupBy(s => new { Date = s.OrderAt.Date, Platform = s.Platform })
                .OrderBy(g => g.Key.Date)
                .ThenBy(g => g.Key.Platform)
                .Select(g =>
                {
                    var ratingRows = g.Where(x => x.Rating.HasValue && x.Rating.Value > 0).ToList();
                    return new DailyOnlineIncomeResponse
                    {
                        Date = g.Key.Date,
                        Platform = g.Key.Platform,
                        TotalPayout = g.Sum(x => x.Payout),
                        TotalOrders = g.Count(),
                        TotalDeduction = g.Sum(x => x.PlatformDeduction),
                        TotalDiscount = g.Sum(x => x.DiscountAmount),
                        TotalPackaging = g.Sum(x => x.PackagingCharges),
                        TotalFreebies = g.Sum(x => x.Freebies),
                        AverageRating = ratingRows.Count > 0 ? ratingRows.Average(x => x.Rating!.Value) : 0m
                    };
                })
                .ToList();
        }

        var filter = Builders<OnlineSale>.Filter.Gte(s => s.OrderAt, startOfDay) &
                     Builders<OnlineSale>.Filter.Lte(s => s.OrderAt, endOfDay);
        
        if (!string.IsNullOrEmpty(outletId))
        {
            filter &= Builders<OnlineSale>.Filter.Eq(s => s.OutletId, outletId);
        }

        // MongoDB aggregation: $match ? $group by (date, platform) ? $sort
        var groupStage = new BsonDocument("$group", new BsonDocument
        {
            { "_id", new BsonDocument { { "date", new BsonDocument("$dateToString", new BsonDocument { { "format", "%Y-%m-%d" }, { "date", "$orderAt" } }) }, { "platform", "$platform" } } },
            { "totalPayout", new BsonDocument("$sum", "$payout") },
            { "totalOrders", new BsonDocument("$sum", 1) },
            { "totalDeduction", new BsonDocument("$sum", "$platformDeduction") },
            { "totalDiscount", new BsonDocument("$sum", "$discountAmount") },
            { "totalPackaging", new BsonDocument("$sum", "$packagingCharges") },
            { "totalFreebies", new BsonDocument("$sum", "$freebies") },
            { "ratingSum", new BsonDocument("$sum", new BsonDocument("$ifNull", new BsonArray { "$rating", 0 })) },
            { "ratingCount", new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray { new BsonDocument("$ifNull", new BsonArray { "$rating", false }), 1, 0 })) }
        });
        var sortStage = new BsonDocument("$sort", new BsonDocument { { "_id.date", 1 }, { "_id.platform", 1 } });

        var results = await _onlineSales.Aggregate()
            .Match(filter)
            .AppendStage<BsonDocument>(groupStage)
            .AppendStage<BsonDocument>(sortStage)
            .ToListAsync();

        return results.Select(r =>
        {
            var ratingCount = r["ratingCount"].ToInt32();
            return new DailyOnlineIncomeResponse
            {
                Date = DateTime.Parse(r["_id"].AsBsonDocument["date"].AsString),
                Platform = r["_id"].AsBsonDocument["platform"].AsString,
                TotalPayout = r["totalPayout"].ToDecimal(),
                TotalOrders = r["totalOrders"].ToInt32(),
                TotalDeduction = r["totalDeduction"].ToDecimal(),
                TotalDiscount = r["totalDiscount"].ToDecimal(),
                TotalPackaging = r["totalPackaging"].ToDecimal(),
                TotalFreebies = r["totalFreebies"].ToDecimal(),
                AverageRating = ratingCount > 0 ? r["ratingSum"].ToDecimal() / ratingCount : 0m
            };
        }).ToList();
    }

    public async Task<List<OnlineSaleResponse>> GetFiveStarReviewsAsync(int limit = 10, string? outletId = null, bool includeWebSales = false)
    {
        var safeLimit = limit <= 0 ? 10 : Math.Min(limit, 100);

        var filterBuilder = Builders<OnlineSale>.Filter;
        var filters = new List<FilterDefinition<OnlineSale>>
        {
            filterBuilder.Eq(s => s.Rating, 5m)
        };

        if (!string.IsNullOrWhiteSpace(outletId))
            filters.Add(filterBuilder.Eq(s => s.OutletId, outletId));

        var dbFilter = filters.Count > 0 ? filterBuilder.And(filters) : filterBuilder.Empty;

        var dbFiveStar = await _onlineSales.Find(dbFilter)
            .SortByDescending(s => s.OrderAt)
            .Limit(safeLimit)
            .ToListAsync();

        var topFiveStarReviews = new List<OnlineSaleResponse>();

        topFiveStarReviews.AddRange(dbFiveStar.Select(s => new OnlineSaleResponse
        {
            Id = s.Id?.ToString() ?? string.Empty,
            Platform = s.Platform,
            OrderId = s.OrderId,
            CustomerName = !string.IsNullOrWhiteSpace(s.CustomerName)
                ? s.CustomerName
                : "Anonymous",
            OrderAt = s.OrderAt,
            Distance = s.Distance,
            OrderedItems = (s.OrderedItems ?? new List<OrderedItem>()).Select(item => new OrderedItem
            {
                Quantity = item.Quantity,
                ItemName = item.ItemName,
                MenuItemId = item.MenuItemId
            }).ToList(),
            Instructions = s.Instructions,
            DiscountCoupon = s.DiscountCoupon,
            BillSubTotal = s.BillSubTotal,
            PackagingCharges = s.PackagingCharges,
            DiscountAmount = s.DiscountAmount,
            TotalCommissionable = s.TotalCommissionable,
            Payout = s.Payout,
            PlatformDeduction = s.PlatformDeduction,
            Rating = s.Rating,
            Review = s.Review,
            Investment = s.Investment,
            MiscCharges = s.MiscCharges,
            KPT = s.KPT,
            RWT = s.RWT,
            OrderMarking = s.OrderMarking,
            Complain = s.Complain,
            CreatedAt = s.CreatedAt,
            UpdatedAt = s.UpdatedAt,
            UploadedBy = s.UploadedBy
        }));

        if (includeWebSales)
        {
            var reviewFilterBuilder = Builders<CustomerReview>.Filter;
            var reviewFilters = new List<FilterDefinition<CustomerReview>>
            {
                reviewFilterBuilder.Eq(r => r.Rating, 5)
            };

            if (!string.IsNullOrWhiteSpace(outletId))
                reviewFilters.Add(reviewFilterBuilder.Eq(r => r.OutletId, outletId));

            var customerReviewFilter = reviewFilters.Count > 0
                ? reviewFilterBuilder.And(reviewFilters)
                : reviewFilterBuilder.Empty;

            var customerFiveStar = await _customerReviews.Find(customerReviewFilter)
                .SortByDescending(r => r.CreatedAt)
                .Limit(safeLimit)
                .ToListAsync();

            var reviewOrderIds = customerFiveStar
                .Select(r => r.OrderId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct()
                .ToList();

            var ordersById = reviewOrderIds.Count > 0
                ? (await _orders.Find(Builders<Order>.Filter.In(o => o.Id, reviewOrderIds)).ToListAsync())
                    .Where(o => !string.IsNullOrWhiteSpace(o.Id))
                    .ToDictionary(o => o.Id!, o => o)
                : new Dictionary<string, Order>();

            foreach (var review in customerFiveStar)
            {
                ordersById.TryGetValue(review.OrderId, out var matchedOrder);

                topFiveStarReviews.Add(new OnlineSaleResponse
                {
                    Id = review.Id ?? string.Empty,
                    Platform = "Web Sales",
                    OrderId = review.OrderId,
                    CustomerName = !string.IsNullOrWhiteSpace(review.Username)
                        ? review.Username
                        : (!string.IsNullOrWhiteSpace(matchedOrder?.Username) ? matchedOrder!.Username : "Anonymous"),
                    OrderAt = matchedOrder?.CreatedAt ?? review.CreatedAt,
                    OrderedItems = matchedOrder?.Items?.Select(i => new OrderedItem
                    {
                        Quantity = i.Quantity,
                        ItemName = i.Name,
                        MenuItemId = i.MenuItemId
                    }).ToList() ?? new List<OrderedItem>(),
                    Rating = review.Rating,
                    Review = string.IsNullOrWhiteSpace(review.Comment) ? null : review.Comment,
                    BillSubTotal = matchedOrder?.Subtotal ?? 0,
                    PackagingCharges = (matchedOrder?.Tax ?? 0) + (matchedOrder?.PlatformCharge ?? 0) + (matchedOrder?.DeliveryFee ?? 0),
                    DiscountAmount = (matchedOrder?.DiscountAmount ?? 0) + (matchedOrder?.LoyaltyDiscountAmount ?? 0),
                    TotalCommissionable = matchedOrder?.Subtotal ?? 0,
                    Payout = matchedOrder?.Total ?? 0,
                    PlatformDeduction = 0,
                    Distance = 0,
                    Investment = 0,
                    MiscCharges = 0,
                    KPT = null,
                    RWT = null,
                    OrderMarking = null,
                    Complain = null,
                    CreatedAt = review.CreatedAt,
                    UpdatedAt = review.UpdatedAt,
                    UploadedBy = review.Username
                });
            }
        }

        return topFiveStarReviews
            .OrderByDescending(s => s.OrderAt)
            .Take(safeLimit)
            .ToList();
    }

    public async Task<List<DiscountCouponResponse>> GetUniqueDiscountCouponsAsync(string? outletId = null, bool includeWebSales = false)
    {
        // Get all discount coupon management records
        var couponManagement = await _discountCoupons.Find(_ => true).ToListAsync();
        var couponStatusMap = couponManagement.ToDictionary(
            c => $"{c.CouponCode}|{c.Platform}",
            c => new { c.IsActive, c.Id, c.MaxValue, c.DiscountPercentage }
        );

        var sales = await GetOnlineSalesAsync(outletId: outletId, includeWebSales: includeWebSales);

        var couponRows = sales
            .Where(s => !string.IsNullOrWhiteSpace(s.DiscountCoupon))
            .GroupBy(s => new
            {
                Coupon = s.DiscountCoupon!.Trim(),
                Platform = string.IsNullOrWhiteSpace(s.Platform) ? "Unknown" : s.Platform.Trim()
            })
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.OrderAt).ToList();
                var key = $"{g.Key.Coupon}|{g.Key.Platform}";
                var hasStatus = couponStatusMap.ContainsKey(key);

                var totalDiscount = g.Sum(x => x.DiscountAmount);
                return new DiscountCouponResponse
                {
                    Id = hasStatus ? couponStatusMap[key].Id : null,
                    CouponCode = g.Key.Coupon,
                    Platform = g.Key.Platform,
                    UsageCount = g.Count(),
                    TotalDiscountAmount = totalDiscount,
                    AverageDiscountAmount = g.Any() ? totalDiscount / g.Count() : 0,
                    FirstUsed = ConvertToUtc(ordered.First().OrderAt),
                    LastUsed = ConvertToUtc(ordered.Last().OrderAt),
                    IsActive = hasStatus ? couponStatusMap[key].IsActive : true,
                    MaxValue = hasStatus ? couponStatusMap[key].MaxValue : null,
                    DiscountPercentage = hasStatus ? couponStatusMap[key].DiscountPercentage : null
                };
            })
            .OrderBy(r => r.Platform)
            .ThenByDescending(r => r.UsageCount)
            .ToList();

        return couponRows;
    }

    public async Task<List<DiscountCouponResponse>> GetActiveDiscountCouponsAsync()
    {
        // Get only active discount coupons
        var filter = Builders<DiscountCoupon>.Filter.Eq(c => c.IsActive, true);
        var activeCoupons = await _discountCoupons.Find(filter).ToListAsync();

        return activeCoupons.Select(c => new DiscountCouponResponse
        {
            Id = c.Id,
            CouponCode = c.CouponCode,
            Platform = c.Platform,
            IsActive = c.IsActive,
            MaxValue = c.MaxValue,
            DiscountPercentage = c.DiscountPercentage,
            UsageCount = 0,
            TotalDiscountAmount = 0,
            AverageDiscountAmount = 0,
            FirstUsed = DateTime.MinValue,
            LastUsed = DateTime.MinValue
        })
        .OrderBy(c => c.Platform)
        .ThenBy(c => c.CouponCode)
        .ToList();
    }

    public async Task<OnlineSale?> GetOnlineSaleByIdAsync(string id)
    {
        return await _onlineSales.Find(s => s.Id == id).FirstOrDefaultAsync();
    }

    public async Task<OnlineSale> CreateOnlineSaleAsync(OnlineSale sale, string userId)
    {
        sale.CreatedAt = GetIstNow();
        sale.UpdatedAt = GetIstNow();
        sale.UploadedBy = userId;

        await _onlineSales.InsertOneAsync(sale);
        return sale;
    }

    public async Task<BulkInsertResult> BulkCreateOnlineSalesAsync(List<OnlineSale> sales)
    {
        var result = new BulkInsertResult();
        
        if (!sales.Any())
            return result;

        static string NormalizeOutletKey(string? outletId) =>
            string.IsNullOrWhiteSpace(outletId) ? "__NO_OUTLET__" : outletId.Trim();

        // Get all existing order IDs with their dates for the same platform+outlet to check for duplicates.
        // We check based on OutletId + Platform + OrderId + OrderAt(date only) combination.
        var platforms = sales.Select(s => s.Platform).Distinct();
        var existingOrderKeys = new HashSet<string>();
        
        foreach (var platform in platforms)
        {
            var filter = Builders<OnlineSale>.Filter.Eq(s => s.Platform, platform);
            var existingOrders = await _onlineSales.Find(filter)
                .Project(s => new { s.OrderId, s.OrderAt, s.OutletId })
                .ToListAsync();
            
            foreach (var order in existingOrders)
            {
                // Use OutletId:Platform:OrderId:Date as the unique key
                var dateKey = order.OrderAt.Date.ToString("yyyy-MM-dd");
                var outletKey = NormalizeOutletKey(order.OutletId);
                existingOrderKeys.Add($"{outletKey}:{platform}:{order.OrderId}:{dateKey}");
            }
        }

        // Separate new sales from duplicates
        var newSales = new List<OnlineSale>();
        var duplicates = new List<string>();
        var seenInCurrentBatch = new HashSet<string>();

        foreach (var sale in sales)
        {
            // Use OutletId:Platform:OrderId:Date as the unique key
            var dateKey = sale.OrderAt.Date.ToString("yyyy-MM-dd");
            var outletKey = NormalizeOutletKey(sale.OutletId);
            var key = $"{outletKey}:{sale.Platform}:{sale.OrderId}:{dateKey}";
            
            // Check if already exists in database
            if (existingOrderKeys.Contains(key))
            {
                duplicates.Add($"Order {sale.OrderId} ({sale.Platform}) on {dateKey} for outlet {outletKey} - already exists in database");
                result.SkippedCount++;
                continue;
            }
            
            // Check if duplicate within current batch
            if (seenInCurrentBatch.Contains(key))
            {
                duplicates.Add($"Order {sale.OrderId} ({sale.Platform}) on {dateKey} for outlet {outletKey} - duplicate in upload file");
                result.SkippedCount++;
                continue;
            }
            
            seenInCurrentBatch.Add(key);
            newSales.Add(sale);
        }

        // Insert only new sales
        if (newSales.Any())
        {
            try
            {
                await _onlineSales.InsertManyAsync(newSales);
                result.InsertedCount = newSales.Count;
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
            }
        }
        else
        {
            result.Success = true; // No error, just nothing to insert
        }

        result.Duplicates = duplicates;
        return result;
    }

    public async Task<OnlineSale?> UpdateOnlineSaleAsync(string id, UpdateOnlineSaleRequest request)
    {
        var updateBuilder = Builders<OnlineSale>.Update;
        var updates = new List<UpdateDefinition<OnlineSale>>
        {
            updateBuilder.Set(s => s.UpdatedAt, GetIstNow())
        };

        if (request.CustomerName != null)
            updates.Add(updateBuilder.Set(s => s.CustomerName, request.CustomerName));

        if (request.OrderedItems != null)
        {
            var items = request.OrderedItems.Select(i => new OrderedItem
            {
                Quantity = i.Quantity,
                ItemName = i.ItemName,
                MenuItemId = i.MenuItemId
            }).ToList();
            updates.Add(updateBuilder.Set(s => s.OrderedItems, items));
        }

        if (request.Instructions != null)
            updates.Add(updateBuilder.Set(s => s.Instructions, request.Instructions));

        if (request.Review != null)
            updates.Add(updateBuilder.Set(s => s.Review, request.Review));

        if (request.OrderMarking != null)
            updates.Add(updateBuilder.Set(s => s.OrderMarking, request.OrderMarking));

        if (request.Complain != null)
            updates.Add(updateBuilder.Set(s => s.Complain, request.Complain));

        var update = updateBuilder.Combine(updates);

        return await _onlineSales.FindOneAndUpdateAsync(
            s => s.Id == id,
            update,
            new FindOneAndUpdateOptions<OnlineSale> { ReturnDocument = ReturnDocument.After }
        );
    }

    public async Task<bool> DeleteOnlineSaleAsync(string id)
    {
        var result = await _onlineSales.DeleteOneAsync(s => s.Id == id);
        return result.DeletedCount > 0;
    }

    public async Task<long> BulkDeleteOnlineSalesAsync(string? platform, DateTime? startDate, DateTime? endDate)
    {
        var filterBuilder = Builders<OnlineSale>.Filter;
        var filters = new List<FilterDefinition<OnlineSale>>();

        if (!string.IsNullOrEmpty(platform))
        {
            filters.Add(filterBuilder.Eq(s => s.Platform, platform));
        }

        // Dates are received as IST dates (YYYY-MM-DD), treat them as IST for filtering
        if (startDate.HasValue)
        {
            var startOfDay = startDate.Value.Date;
            filters.Add(filterBuilder.Gte(s => s.OrderAt, startOfDay));
        }

        if (endDate.HasValue)
        {
            var endOfDay = endDate.Value.Date.AddDays(1).AddTicks(-1);
            filters.Add(filterBuilder.Lte(s => s.OrderAt, endOfDay));
        }

        var filter = filters.Any() ? filterBuilder.And(filters) : filterBuilder.Empty;
        var result = await _onlineSales.DeleteManyAsync(filter);
        return result.DeletedCount;
    }

    // Match menu items by name (fuzzy matching)
    public async Task<string?> FindMenuItemIdByNameAsync(string itemName)
    {
        var cleanName = itemName.Trim().ToLower();

        // Try exact match first
        var exactMatch = await _menu.Find(m => m.Name.ToLower() == cleanName && m.IsDeleted != true).FirstOrDefaultAsync();
        if (exactMatch != null)
            return exactMatch.Id;

        // Try contains match
        var containsMatch = await _menu.Find(m => m.Name.ToLower().Contains(cleanName) && m.IsDeleted != true).FirstOrDefaultAsync();
        if (containsMatch != null)
            return containsMatch.Id;

        return null;
    }

    #endregion

    #region Platform Charges Methods

    public async Task<List<PlatformCharge>> GetAllPlatformChargesAsync(string? outletId = null)
    {
        var filter = outletId != null
            ? Builders<PlatformCharge>.Filter.Eq(c => c.OutletId, outletId)
            : Builders<PlatformCharge>.Filter.Empty;
        
        return await _platformCharges.Find(filter)
            .SortByDescending(c => c.Year)
            .ThenByDescending(c => c.Month)
            .ToListAsync();
    }

    public async Task<PlatformCharge?> GetPlatformChargeByKeyAsync(string platform, int year, int month, string? outletId = null)
    {
        var filter = Builders<PlatformCharge>.Filter.Where(c =>
            c.Platform == platform &&
            c.Year == year &&
            c.Month == month);

        if (!string.IsNullOrEmpty(outletId))
            filter &= Builders<PlatformCharge>.Filter.Eq(c => c.OutletId, outletId);

        return await _platformCharges.Find(filter).FirstOrDefaultAsync();
    }

    public async Task<List<PlatformCharge>> GetPlatformChargesByPlatformAsync(string platform, string? outletId = null)
    {
        var filter = Builders<PlatformCharge>.Filter.Eq(c => c.Platform, platform);

        if (!string.IsNullOrEmpty(outletId))
            filter &= Builders<PlatformCharge>.Filter.Eq(c => c.OutletId, outletId);

        return await _platformCharges.Find(filter)
            .SortByDescending(c => c.Year)
            .ThenByDescending(c => c.Month)
            .ToListAsync();
    }

    public async Task CreatePlatformChargeAsync(PlatformCharge charge)
    {
        await _platformCharges.InsertOneAsync(charge);
    }

    public async Task<bool> UpdatePlatformChargeAsync(string id, UpdatePlatformChargeRequest request)
    {
        var updates = new List<UpdateDefinition<PlatformCharge>>();

        if (request.Charges.HasValue)
            updates.Add(Builders<PlatformCharge>.Update.Set(c => c.Charges, request.Charges.Value));

        if (request.ChargeType != null)
            updates.Add(Builders<PlatformCharge>.Update.Set(c => c.ChargeType, request.ChargeType));

        if (request.Notes != null)
            updates.Add(Builders<PlatformCharge>.Update.Set(c => c.Notes, request.Notes));

        updates.Add(Builders<PlatformCharge>.Update.Set(c => c.UpdatedAt, GetIstNow()));

        if (!updates.Any())
            return false;

        var result = await _platformCharges.UpdateOneAsync(
            c => c.Id == id,
            Builders<PlatformCharge>.Update.Combine(updates)
        );

        return result.ModifiedCount > 0;
    }

    public async Task<bool> DeletePlatformChargeAsync(string id)
    {
        var result = await _platformCharges.DeleteOneAsync(c => c.Id == id);
        return result.DeletedCount > 0;
    }

    #endregion

    #region PriceForecast Operations

    // Get all price forecasts (global - not outlet-specific)
    public async Task<List<PriceForecast>> GetPriceForecastsAsync(string? outletId = null)
    {
        // Price forecasts are now global - return all forecasts regardless of outlet
        return await _priceForecasts.Find(_ => true).SortByDescending(p => p.CreatedDate).ToListAsync();
    }

    // Get price forecasts by menu item ID
    public async Task<List<PriceForecast>> GetPriceForecastsByMenuItemAsync(string menuItemId) =>
        await _priceForecasts.Find(p => p.MenuItemId == menuItemId).SortByDescending(p => p.CreatedDate).ToListAsync();

    // Get latest active (non-finalized) price forecast by menu item ID
    public async Task<PriceForecast?> GetLatestActivePriceForecastByMenuItemAsync(string menuItemId) =>
        await _priceForecasts.Find(p => p.MenuItemId == menuItemId && !p.IsFinalized)
            .SortByDescending(p => p.CreatedDate)
            .FirstOrDefaultAsync();

    // Get single price forecast by ID
    public async Task<PriceForecast?> GetPriceForecastAsync(string id) =>
        await _priceForecasts.Find(x => x.Id == id).FirstOrDefaultAsync();

    // Create new price forecast
    public async Task<PriceForecast> CreatePriceForecastAsync(PriceForecast forecast)
    {
        forecast.CreatedDate = GetIstNow();
        forecast.LastUpdated = GetIstNow();
        await _priceForecasts.InsertOneAsync(forecast);
        return forecast;
    }

    // Update existing price forecast
    public async Task<bool> UpdatePriceForecastAsync(string id, PriceForecast forecast)
    {
        forecast.LastUpdated = GetIstNow();
        var result = await _priceForecasts.ReplaceOneAsync(x => x.Id == id, forecast);
        return result.ModifiedCount > 0;
    }

    // Delete price forecast
    public async Task<bool> DeletePriceForecastAsync(string id)
    {
        var result = await _priceForecasts.DeleteOneAsync(x => x.Id == id);
        return result.DeletedCount > 0;
    }

    // Finalize price forecast and update menu item across ALL outlets
    public async Task<bool> FinalizePriceForecastAsync(string forecastId, string userId)
    {
        var forecast = await GetPriceForecastAsync(forecastId);
        if (forecast == null || forecast.IsFinalized)
            return false;

        // Get all menu items with the same name across ALL outlets
        var filter = Builders<CafeMenuItem>.Filter.Eq(m => m.Name, forecast.MenuItemName) & Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true);
        var menuItems = await _menu.Find(filter).ToListAsync();

        if (menuItems == null || menuItems.Count == 0)
        {
            // If no menu items found by name, try to find by MenuItemId if available
            if (!string.IsNullOrEmpty(forecast.MenuItemId))
            {
                var menuItem = await GetMenuItemAsync(forecast.MenuItemId);
                if (menuItem != null)
                    menuItems = new List<CafeMenuItem> { menuItem };
            }
            
            if (menuItems == null || menuItems.Count == 0)
                return false;
        }

        // Update ALL menu items with the same name across all outlets
        foreach (var menuItem in menuItems)
        {
            menuItem.MakingPrice = forecast.MakePrice;
            menuItem.PackagingCharge = forecast.PackagingCost;
            menuItem.ShopSellingPrice = forecast.ShopPrice;
            menuItem.OnlinePrice = forecast.OnlinePrice;
            decimal? explicitWebPrice = forecast.WebPrice > 0 ? (decimal?)forecast.WebPrice : null;
            menuItem.WebPrice = forecast.FutureWebPrice
                ?? explicitWebPrice
                ?? forecast.FutureShopPrice
                ?? forecast.ShopPrice;
            menuItem.LastUpdatedBy = userId;
            menuItem.LastUpdated = GetIstNow();
            
            // Update future prices if set in forecast
            if (forecast.FutureShopPrice.HasValue)
                menuItem.FutureShopPrice = forecast.FutureShopPrice;
            if (forecast.FutureOnlinePrice.HasValue)
                menuItem.FutureOnlinePrice = forecast.FutureOnlinePrice;

            if (!string.IsNullOrEmpty(menuItem.Id))
            {
                await UpdateMenuItemAsync(menuItem.Id, menuItem);
            }
        }

        // Mark forecast as finalized
        forecast.IsFinalized = true;
        forecast.FinalizedDate = GetIstNow();
        forecast.FinalizedBy = userId;
        forecast.LastUpdatedBy = userId;
        forecast.LastUpdated = GetIstNow();

        return await UpdatePriceForecastAsync(forecastId, forecast);
    }

    #endregion

    #region Discount Coupon Management

    public async Task<DiscountCoupon?> GetDiscountCouponAsync(string couponCode, string platform)
    {
        var filter = Builders<DiscountCoupon>.Filter.And(
            Builders<DiscountCoupon>.Filter.Eq(c => c.CouponCode, couponCode),
            Builders<DiscountCoupon>.Filter.Eq(c => c.Platform, platform)
        );
        return await _discountCoupons.Find(filter).FirstOrDefaultAsync();
    }

    public async Task<DiscountCoupon> CreateOrUpdateDiscountCouponAsync(string couponCode, string platform, bool isActive, string userId)
    {
        var existing = await GetDiscountCouponAsync(couponCode, platform);
        
        if (existing != null)
        {
            existing.IsActive = isActive;
            existing.UpdatedAt = GetIstNow();
            
            var filter = Builders<DiscountCoupon>.Filter.Eq(c => c.Id, existing.Id);
            await _discountCoupons.ReplaceOneAsync(filter, existing);
            return existing;
        }

        var newCoupon = new DiscountCoupon
        {
            CouponCode = couponCode,
            Platform = platform,
            IsActive = isActive,
            CreatedBy = userId,
            CreatedAt = GetIstNow(),
            UpdatedAt = GetIstNow()
        };

        await _discountCoupons.InsertOneAsync(newCoupon);
        return newCoupon;
    }

    public async Task<bool> UpdateDiscountCouponStatusAsync(string id, bool isActive)
    {
        var filter = Builders<DiscountCoupon>.Filter.Eq(c => c.Id, id);
        var update = Builders<DiscountCoupon>.Update
            .Set(c => c.IsActive, isActive)
            .Set(c => c.UpdatedAt, GetIstNow());

        var result = await _discountCoupons.UpdateOneAsync(filter, update);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> UpdateDiscountCouponMaxValueAsync(string id, decimal? maxValue)
    {
        var filter = Builders<DiscountCoupon>.Filter.Eq(c => c.Id, id);
        var update = Builders<DiscountCoupon>.Update
            .Set(c => c.MaxValue, maxValue)
            .Set(c => c.UpdatedAt, GetIstNow());

        var result = await _discountCoupons.UpdateOneAsync(filter, update);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> UpdateDiscountCouponPercentageAsync(string id, decimal? discountPercentage)
    {
        var filter = Builders<DiscountCoupon>.Filter.Eq(c => c.Id, id);
        var update = Builders<DiscountCoupon>.Update
            .Set(c => c.DiscountPercentage, discountPercentage)
            .Set(c => c.UpdatedAt, GetIstNow());

        var result = await _discountCoupons.UpdateOneAsync(filter, update);
        return result.ModifiedCount > 0;
    }

    #endregion

    #region Ingredient Methods

    public async Task<List<Ingredient>> GetIngredientsAsync(string? outletId = null)
    {
        var isValidOutlet = !string.IsNullOrWhiteSpace(outletId) && ObjectId.TryParse(outletId, out _);
        
        FilterDefinition<Ingredient> filter;
        if (isValidOutlet)
        {
            filter = Builders<Ingredient>.Filter.And(
                Builders<Ingredient>.Filter.Ne(i => i.IsDeleted, true),
                Builders<Ingredient>.Filter.Or(
                    Builders<Ingredient>.Filter.Eq(i => i.OutletId, outletId),
                    Builders<Ingredient>.Filter.Eq(i => i.OutletId, (string?)null)
                )
            );
        }
        else
        {
            filter = Builders<Ingredient>.Filter.Ne(i => i.IsDeleted, true);
        }

        var ingredients = await _ingredients.Find(filter).ToListAsync();

        // Also query active items from the Inventory collection and merge them into ingredients
        try
        {
            FilterDefinition<Inventory> invFilter;
            if (isValidOutlet)
            {
                invFilter = Builders<Inventory>.Filter.And(
                    Builders<Inventory>.Filter.Eq(i => i.IsActive, true),
                    Builders<Inventory>.Filter.Or(
                        Builders<Inventory>.Filter.Eq(i => i.OutletId, outletId),
                        Builders<Inventory>.Filter.Eq(i => i.OutletId, (string?)null)
                    )
                );
            }
            else
            {
                invFilter = Builders<Inventory>.Filter.Eq(i => i.IsActive, true);
            }

            var inventoryItems = await _inventory.Find(invFilter).ToListAsync();
            var existingNames = new HashSet<string>(ingredients.Select(i => (i.Name ?? string.Empty).Trim().ToLowerInvariant()));

            foreach (var inv in inventoryItems)
            {
                var normName = (inv.IngredientName ?? string.Empty).Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(normName)) continue;

                var price = inv.CostPerUnit > 0 ? inv.CostPerUnit : (inv.LastPurchasePrice ?? 0);

                if (!existingNames.Contains(normName))
                {
                    ingredients.Add(new Ingredient
                    {
                        Id = inv.IngredientId ?? inv.Id,
                        Name = inv.IngredientName ?? string.Empty,
                        Category = !string.IsNullOrEmpty(inv.Category) ? inv.Category : "others",
                        Unit = !string.IsNullOrEmpty(inv.Unit) ? inv.Unit : "kg",
                        MarketPrice = price,
                        OutletId = inv.OutletId,
                        IsActive = inv.IsActive,
                        PriceSource = "inventory",
                        CreatedAt = inv.CreatedAt,
                        UpdatedAt = inv.UpdatedAt,
                        LastUpdated = inv.UpdatedAt
                    });
                    existingNames.Add(normName);
                }
                else
                {
                    var existing = ingredients.FirstOrDefault(i => (i.Name ?? string.Empty).Trim().ToLowerInvariant() == normName);
                    if (existing != null && price > 0)
                    {
                        existing.MarketPrice = price;
                        existing.PriceSource = "inventory";
                        if (!string.IsNullOrEmpty(inv.Unit))
                        {
                            existing.Unit = inv.Unit;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to merge inventory items into GetIngredientsAsync");
        }

        var result = ingredients
            .GroupBy(i => (i.Name ?? string.Empty).Trim().ToLowerInvariant())
            .Select(g => g.OrderByDescending(i => isValidOutlet && i.OutletId == outletId ? 1 : 0)
                          .ThenByDescending(i => i.UpdatedAt)
                          .First())
            .OrderBy(i => i.Category)
            .ThenBy(i => i.Name)
            .ToList();

        return result;
    }

    public async Task<List<Ingredient>> GetAllIngredientsAsync(int? page = null, int? pageSize = null)
    {
        var fluent = _ingredients.Find(i => i.IsDeleted != true);

        if (page.HasValue && pageSize.HasValue)
            return await fluent.Skip((page.Value - 1) * pageSize.Value).Limit(pageSize.Value).ToListAsync();

        return await fluent.Limit(Helpers.PaginationHelper.SafetyLimit).ToListAsync();
    }

    public async Task<long> GetAllIngredientsCountAsync()
    {
        return await _ingredients.CountDocumentsAsync(i => i.IsDeleted != true);
    }

    public async Task<Ingredient?> GetIngredientByIdAsync(string id, string? outletId = null)
    {
        if (string.IsNullOrEmpty(outletId))
            return await _ingredients.Find(i => i.Id == id && i.IsDeleted != true).FirstOrDefaultAsync();
        
        return await _ingredients.Find(i => i.Id == id && i.OutletId == outletId && i.IsDeleted != true).FirstOrDefaultAsync();
    }

    // Raw lookup ignoring soft-delete and outlet � used for update pre-check
    public async Task<Ingredient?> GetIngredientByIdRawAsync(string id)
    {
        return await _ingredients.Find(i => i.Id == id).FirstOrDefaultAsync();
    }

    public async Task<List<Ingredient>> GetIngredientsByCategoryAsync(string category, string? outletId = null)
    {
        if (string.IsNullOrEmpty(outletId))
            return await _ingredients.Find(i => i.Category == category && i.IsActive && i.IsDeleted != true).ToListAsync();
        
        return await _ingredients.Find(i => i.Category == category && i.IsActive && i.OutletId == outletId && i.IsDeleted != true).ToListAsync();
    }

    public async Task<List<Ingredient>> SearchIngredientsAsync(string searchTerm, string? outletId = null)
    {
        var filterBuilder = Builders<Ingredient>.Filter;
        var filters = new List<FilterDefinition<Ingredient>>
        {
            filterBuilder.Regex(i => i.Name, new MongoDB.Bson.BsonRegularExpression(searchTerm, "i")),
            filterBuilder.Eq(i => i.IsActive, true),
            filterBuilder.Ne(i => i.IsDeleted, true)
        };
        
        if (!string.IsNullOrEmpty(outletId))
            filters.Add(filterBuilder.Eq(i => i.OutletId, outletId));
        
        var filter = filterBuilder.And(filters);
        return await _ingredients.Find(filter).ToListAsync();
    }

    public async Task<Ingredient> CreateIngredientAsync(Ingredient ingredient)
    {
        await _ingredients.InsertOneAsync(ingredient);
        return ingredient;
    }

    public async Task<bool> UpdateIngredientAsync(string id, Ingredient ingredient, string? outletId = null)
    {
        // Ingredients are global � upsert by ID so localStorage-only ingredients get persisted
        var filter = Builders<Ingredient>.Filter.Eq(i => i.Id, id);
        var options = new ReplaceOptions { IsUpsert = true };
        var result = await _ingredients.ReplaceOneAsync(filter, ingredient, options);
        return result.ModifiedCount > 0 || result.UpsertedId != null;
    }

    public async Task<bool> DeleteIngredientAsync(string id, string? outletId = null)
    {
        // Check for recipes referencing this ingredient
        var hasRecipes = await _recipes.Find(r => r.Ingredients.Any(i => i.IngredientId == id)).AnyAsync();
        if (hasRecipes)
            throw new InvalidOperationException("Cannot delete ingredient: it is used in one or more recipes. Remove it from recipes first.");

        FilterDefinition<Ingredient> filter;
        if (string.IsNullOrEmpty(outletId))
            filter = Builders<Ingredient>.Filter.Eq(i => i.Id, id) & Builders<Ingredient>.Filter.Ne(i => i.IsDeleted, true);
        else
            filter = Builders<Ingredient>.Filter.And(
                Builders<Ingredient>.Filter.Eq(i => i.Id, id),
                Builders<Ingredient>.Filter.Eq(i => i.OutletId, outletId),
                Builders<Ingredient>.Filter.Ne(i => i.IsDeleted, true)
            );
        
        var update = Builders<Ingredient>.Update
            .Set(i => i.IsDeleted, true)
            .Set(i => i.DeletedAt, GetIstNow());
        var result = await _ingredients.UpdateOneAsync(filter, update);
        return result.ModifiedCount > 0;
    }

    #endregion

    #region Recipe Methods

    // Helper method to ensure overhead costs have required properties
    private void EnsureOverheadCostsDefaults(MenuItemRecipe recipe)
    {
        if (recipe.OverheadCosts == null)
        {
            // Initialize with default values if null
            recipe.OverheadCosts = new OverheadCosts
            {
                LabourCharge = 10,
                RentAllocation = 5,
                ElectricityCharge = 3,
                WastagePercentage = 5,
                Miscellaneous = 2,
                OperationalHoursPerDay = 11,
                WorkingDaysPerMonth = 30
            };
        }
        else
        {
            // Ensure default values for properties that might not exist in older recipes
            if (recipe.OverheadCosts.OperationalHoursPerDay == 0)
            {
                recipe.OverheadCosts.OperationalHoursPerDay = 11;
            }
            if (recipe.OverheadCosts.WorkingDaysPerMonth == 0)
            {
                recipe.OverheadCosts.WorkingDaysPerMonth = 30;
            }
        }
    }

    public async Task<List<MenuItemRecipe>> GetRecipesAsync(string? outletId = null)
    {
        var isValidOutlet = !string.IsNullOrWhiteSpace(outletId) && ObjectId.TryParse(outletId, out _);
        List<MenuItemRecipe> recipes;
        if (isValidOutlet)
        {
            var filter = Builders<MenuItemRecipe>.Filter.Or(
                Builders<MenuItemRecipe>.Filter.Eq(r => r.OutletId, outletId),
                Builders<MenuItemRecipe>.Filter.Eq(r => r.OutletId, (string?)null)
            );
            recipes = await _recipes.Find(filter).ToListAsync();
        }
        else
        {
            recipes = await _recipes.Find(_ => true).ToListAsync();
        }
        
        // Ensure all recipes have default overhead cost properties
        foreach (var recipe in recipes)
        {
            EnsureOverheadCostsDefaults(recipe);
        }

        // Deduplicate per menu item name, prioritizing the recipe specifically saved for this outlet
        var deduped = recipes
            .GroupBy(r => (r.MenuItemName ?? string.Empty).Trim().ToLowerInvariant())
            .Select(group => group
                .OrderByDescending(r => isValidOutlet && r.OutletId == outletId ? 1 : 0)
                .ThenByDescending(r => r.UpdatedAt)
                .ThenByDescending(r => r.CreatedAt)
                .First())
            .OrderBy(r => r.MenuItemName)
            .ToList();

        return deduped;
    }

    public async Task<MenuItemRecipe?> GetRecipeByIdAsync(string id)
    {
        var recipe = await _recipes.Find(r => r.Id == id).FirstOrDefaultAsync();
        if (recipe != null)
        {
            EnsureOverheadCostsDefaults(recipe);
        }
        return recipe;
    }

    public async Task<MenuItemRecipe?> GetRecipeByMenuItemNameAsync(string menuItemName, string? outletId = null)
    {
        if (!string.IsNullOrWhiteSpace(outletId) && ObjectId.TryParse(outletId, out _))
        {
            var outletRecipe = await GetRecipeByMenuItemNameAndOutletAsync(menuItemName, outletId);
            if (outletRecipe != null) return outletRecipe;
        }

        var normalizedName = (menuItemName ?? string.Empty).Trim();
        var escapedName = System.Text.RegularExpressions.Regex.Escape(normalizedName);
        var filter = Builders<MenuItemRecipe>.Filter.Regex(
            r => r.MenuItemName, 
            new MongoDB.Bson.BsonRegularExpression($"^{escapedName}$", "i")
        );
        var recipe = await _recipes.Find(filter).FirstOrDefaultAsync();
        if (recipe != null)
        {
            EnsureOverheadCostsDefaults(recipe);
        }
        return recipe;
    }

    public async Task<MenuItemRecipe?> GetRecipeByMenuItemNameAndOutletAsync(string menuItemName, string outletId)
    {
        if (string.IsNullOrWhiteSpace(outletId) || !ObjectId.TryParse(outletId, out _))
        {
            return await GetRecipeByMenuItemNameAsync(menuItemName);
        }

        var normalizedName = (menuItemName ?? string.Empty).Trim();
        var escapedName = System.Text.RegularExpressions.Regex.Escape(normalizedName);
        var filter = Builders<MenuItemRecipe>.Filter.And(
            Builders<MenuItemRecipe>.Filter.Regex(
                r => r.MenuItemName, 
                new MongoDB.Bson.BsonRegularExpression($"^{escapedName}$", "i")
            ),
            Builders<MenuItemRecipe>.Filter.Eq(r => r.OutletId, outletId)
        );
        var recipe = await _recipes.Find(filter).FirstOrDefaultAsync();
        if (recipe != null)
        {
            EnsureOverheadCostsDefaults(recipe);
        }
        return recipe;
    }

    public async Task<MenuItemRecipe> CreateRecipeAsync(MenuItemRecipe recipe)
    {
        recipe.DietaryType = NormalizeDietaryType(recipe.DietaryType);

        if (string.IsNullOrWhiteSpace(recipe.OutletId) || !ObjectId.TryParse(recipe.OutletId, out _))
        {
            recipe.OutletId = null;
        }

        // Check if recipe already exists for this menu item IN THIS OUTLET
        if (!string.IsNullOrWhiteSpace(recipe.MenuItemName))
        {
            MenuItemRecipe? existing = null;
            if (!string.IsNullOrEmpty(recipe.OutletId))
            {
                existing = await GetRecipeByMenuItemNameAndOutletAsync(recipe.MenuItemName, recipe.OutletId);
            }
            else
            {
                existing = await GetRecipeByMenuItemNameAsync(recipe.MenuItemName);
            }

            if (existing != null)
            {
                recipe.Id = existing.Id;
                recipe.CreatedAt = existing.CreatedAt;
                recipe.UpdatedAt = GetIstNow();

                await _recipes.ReplaceOneAsync(r => r.Id == existing.Id, recipe);

                return recipe;
            }
        }

        await _recipes.InsertOneAsync(recipe);
        
        return recipe;
    }

    public async Task<bool> UpdateRecipeAsync(string id, MenuItemRecipe recipe)
    {
        recipe.DietaryType = NormalizeDietaryType(recipe.DietaryType);

        if (string.IsNullOrWhiteSpace(recipe.OutletId) || !ObjectId.TryParse(recipe.OutletId, out _))
        {
            recipe.OutletId = null;
        }

        var result = await _recipes.ReplaceOneAsync(r => r.Id == id, recipe);
        
        return result.ModifiedCount > 0;
    }

    public async Task<BulkUploadRecipeResult> BulkUploadRecipesAsync(List<RecipeRowUpload> rows, string outletId, string performedBy)
    {
        var result = new BulkUploadRecipeResult
        {
            TotalRows = rows?.Count ?? 0
        };

        if (rows == null || rows.Count == 0)
        {
            result.Message = "No recipe rows found in upload file";
            return result;
        }

        var groups = rows
            .Where(r => !string.IsNullOrWhiteSpace(r.MenuItemName))
            .GroupBy(r => r.MenuItemName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToList();

        result.TotalRecipes = groups.Count;

        // Preload active overhead costs for this outlet (or default)
        var overheadCosts = await GetActiveOverheadCostsAsync(outletId);
        decimal baseOverhead = 20; // default ₹20
        if (overheadCosts.Any())
        {
            var calculated = overheadCosts.Sum(o => o.CostPerDay > 0 ? o.CostPerDay : (o.MonthlyCost > 0 ? o.MonthlyCost / (o.WorkingDaysPerMonth > 0 ? o.WorkingDaysPerMonth : 30) : 0));
            if (calculated > 0 && calculated <= 100)
            {
                baseOverhead = calculated;
            }
        }

        // Preload ingredients and menu items for this outlet
        var existingIngredients = await GetIngredientsAsync(outletId);
        var menuItems = await GetMenuAsync(outletId);

        foreach (var group in groups)
        {
            try
            {
                var menuItemName = group.Key;
                var firstRow = group.First();
                var dietaryType = NormalizeDietaryType(firstRow.DietaryType);
                var notes = firstRow.Notes?.Trim();
                decimal profitMargin = firstRow.ProfitMargin.HasValue && firstRow.ProfitMargin.Value > 0 ? firstRow.ProfitMargin.Value : 30;
                decimal packagingCost = firstRow.PackagingCost.HasValue && firstRow.PackagingCost.Value >= 0 ? firstRow.PackagingCost.Value : 0;
                decimal? explicitShopPrice = firstRow.ShopPrice.HasValue && firstRow.ShopPrice.Value > 0 ? firstRow.ShopPrice.Value : (decimal?)null;
                decimal? explicitOnlinePrice = firstRow.OnlinePrice.HasValue && firstRow.OnlinePrice.Value > 0 ? firstRow.OnlinePrice.Value : (decimal?)null;

                var ingredientUsages = new List<IngredientUsage>();

                foreach (var row in group)
                {
                    if (string.IsNullOrWhiteSpace(row.IngredientName) || row.Quantity <= 0)
                    {
                        continue;
                    }

                    var ingName = row.IngredientName.Trim();
                    var unit = !string.IsNullOrWhiteSpace(row.Unit) ? row.Unit.Trim().ToLowerInvariant() : "kg";
                    decimal unitPrice = row.UnitPrice.HasValue && row.UnitPrice.Value >= 0 ? row.UnitPrice.Value : 0;

                    var matchingIng = existingIngredients.FirstOrDefault(i =>
                        string.Equals(i.Name?.Trim(), ingName, StringComparison.OrdinalIgnoreCase));

                    if (matchingIng == null)
                    {
                        matchingIng = new Ingredient
                        {
                            Name = ingName,
                            Category = "others",
                            Unit = unit,
                            MarketPrice = unitPrice,
                            OutletId = outletId,
                            IsActive = true,
                            CreatedAt = GetIstNow(),
                            UpdatedAt = GetIstNow()
                        };
                        matchingIng = await CreateIngredientAsync(matchingIng);
                        existingIngredients.Add(matchingIng);
                    }
                    else if (unitPrice == 0 && matchingIng.MarketPrice > 0)
                    {
                        unitPrice = matchingIng.MarketPrice;
                    }

                    var totalIngCost = Math.Round(row.Quantity * unitPrice, 2);

                    ingredientUsages.Add(new IngredientUsage
                    {
                        IngredientId = matchingIng.Id ?? string.Empty,
                        IngredientName = matchingIng.Name,
                        Quantity = row.Quantity,
                        Unit = unit,
                        UnitPrice = unitPrice,
                        TotalCost = totalIngCost
                    });
                }

                if (ingredientUsages.Count == 0)
                {
                    result.Errors.Add($"Menu Item '{menuItemName}' has no valid ingredient rows with quantity > 0");
                    result.FailedRows += group.Count();
                    continue;
                }

                decimal totalIngredientCost = ingredientUsages.Sum(i => i.TotalCost!.Value);
                decimal wastageCost = Math.Round((totalIngredientCost * 5) / 100, 2); // 5% wastage
                decimal totalOverheadCost = baseOverhead + wastageCost;
                decimal totalMakingCost = totalIngredientCost + totalOverheadCost;

                decimal suggestedSellingPrice = profitMargin < 100
                    ? Math.Round(totalMakingCost / (1 - (profitMargin / 100)), 2)
                    : Math.Round(totalMakingCost * 1.5m, 2);

                decimal shopPrice = explicitShopPrice ?? Math.Ceiling(suggestedSellingPrice);
                decimal onlinePrice = explicitOnlinePrice ?? Math.Ceiling(shopPrice / 0.56m);
                decimal onlinePayout = Math.Round(onlinePrice * 0.56m, 2);
                decimal onlineProfit = Math.Round(onlinePayout - totalMakingCost - packagingCost, 2);
                decimal offlineProfit = Math.Round(shopPrice - totalMakingCost, 2);
                decimal webProfit = Math.Round(shopPrice - totalMakingCost - packagingCost, 2);

                var matchingMenu = menuItems.FirstOrDefault(m =>
                    string.Equals(m.Name?.Trim(), menuItemName, StringComparison.OrdinalIgnoreCase));

                var recipe = new MenuItemRecipe
                {
                    MenuItemName = menuItemName,
                    MenuItemId = matchingMenu?.Id,
                    DietaryType = dietaryType,
                    OutletId = outletId,
                    Ingredients = ingredientUsages,
                    OverheadCosts = new OverheadCosts
                    {
                        LabourCharge = 10,
                        RentAllocation = 5,
                        ElectricityCharge = 3,
                        WastagePercentage = 5,
                        Miscellaneous = 2,
                        OperationalHoursPerDay = 11,
                        WorkingDaysPerMonth = 30
                    },
                    TotalIngredientCost = totalIngredientCost,
                    TotalOverheadCost = totalOverheadCost,
                    TotalMakingCost = totalMakingCost,
                    ProfitMargin = profitMargin,
                    SuggestedSellingPrice = suggestedSellingPrice,
                    ActualSellingPrice = shopPrice,
                    Notes = notes,
                    PriceForecast = new PriceForecastData
                    {
                        PackagingCost = packagingCost,
                        OnlineDeduction = 44,
                        OnlineDiscount = 0,
                        ShopPrice = shopPrice,
                        ShopDeliveryPrice = shopPrice + 10,
                        OnlinePrice = onlinePrice,
                        WebPrice = shopPrice,
                        OnlinePayout = onlinePayout,
                        OnlineProfit = onlineProfit,
                        OfflineProfit = offlineProfit,
                        TakeawayProfit = shopPrice - totalMakingCost,
                        WebProfit = webProfit,
                        FutureShopPrice = shopPrice,
                        FutureOnlinePrice = onlinePrice,
                        FutureWebPrice = shopPrice,
                        FutureShopProfit = offlineProfit,
                        FutureOnlineProfit = onlineProfit,
                        FutureWebProfit = webProfit
                    },
                    CreatedAt = GetIstNow(),
                    UpdatedAt = GetIstNow()
                };

                var existingRecipe = await GetRecipeByMenuItemNameAndOutletAsync(menuItemName, outletId);
                if (existingRecipe != null)
                {
                    recipe.Id = existingRecipe.Id;
                    recipe.PricingAssumptions = existingRecipe.PricingAssumptions;
                    await UpdateRecipeAsync(existingRecipe.Id!, recipe);
                    result.RecipesUpdated++;
                }
                else
                {
                    await CreateRecipeAsync(recipe);
                    result.RecipesCreated++;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing bulk recipe upload for {ItemName}", group.Key);
                result.Errors.Add($"Recipe '{group.Key}': {ex.Message}");
                result.FailedRows += group.Count();
            }
        }

        result.Message = $"Successfully processed {result.TotalRecipes} recipes ({result.TotalRows} rows): {result.RecipesCreated} created, {result.RecipesUpdated} updated, {result.FailedRows} failed rows.";
        return result;
    }

    public async Task<bool> DeleteRecipeAsync(string id)
    {
        var result = await _recipes.DeleteOneAsync(r => r.Id == id);
        return result.DeletedCount > 0;
    }

    public async Task<MenuItemRecipe?> CopyRecipeFromOutletAsync(string menuItemName, string sourceOutletId, string targetOutletId)
    {
        var sourceRecipe = await GetRecipeByMenuItemNameAndOutletAsync(menuItemName, sourceOutletId);
        if (sourceRecipe == null) return null;

        var targetRecipe = new MenuItemRecipe
        {
            MenuItemName = sourceRecipe.MenuItemName,
            MenuItemId = sourceRecipe.MenuItemId,
            OutletId = targetOutletId,
            Ingredients = sourceRecipe.Ingredients,
            OverheadCosts = sourceRecipe.OverheadCosts,
            TotalIngredientCost = sourceRecipe.TotalIngredientCost,
            TotalOverheadCost = sourceRecipe.TotalOverheadCost,
            TotalMakingCost = sourceRecipe.TotalMakingCost,
            ProfitMargin = sourceRecipe.ProfitMargin,
            SuggestedSellingPrice = sourceRecipe.SuggestedSellingPrice,
            ActualSellingPrice = sourceRecipe.ActualSellingPrice,
            Notes = sourceRecipe.Notes,
            OilUsage = sourceRecipe.OilUsage != null ? new OilUsage
            {
                FryingTimeMinutes = sourceRecipe.OilUsage.FryingTimeMinutes,
                OilCapacityLiters = sourceRecipe.OilUsage.OilCapacityLiters,
                OilPricePer750ml = sourceRecipe.OilUsage.OilPricePer750ml,
                OilUsageDays = sourceRecipe.OilUsage.OilUsageDays,
                OilUsageHoursPerDay = sourceRecipe.OilUsage.OilUsageHoursPerDay,
                CalculatedOilCost = sourceRecipe.OilUsage.CalculatedOilCost
            } : null,
            PriceForecast = sourceRecipe.PriceForecast != null ? new PriceForecastData
            {
                PackagingCost = sourceRecipe.PriceForecast.PackagingCost,
                OnlineDeduction = sourceRecipe.PriceForecast.OnlineDeduction,
                OnlineDiscount = sourceRecipe.PriceForecast.OnlineDiscount,
                ShopPrice = sourceRecipe.PriceForecast.ShopPrice,
                ShopDeliveryPrice = sourceRecipe.PriceForecast.ShopDeliveryPrice,
                OnlinePrice = sourceRecipe.PriceForecast.OnlinePrice,
                WebPrice = sourceRecipe.PriceForecast.WebPrice,
                OnlinePayout = sourceRecipe.PriceForecast.OnlinePayout,
                OnlineProfit = sourceRecipe.PriceForecast.OnlineProfit,
                OfflineProfit = sourceRecipe.PriceForecast.OfflineProfit,
                TakeawayProfit = sourceRecipe.PriceForecast.TakeawayProfit,
                WebProfit = sourceRecipe.PriceForecast.WebProfit,
                FutureShopPrice = sourceRecipe.PriceForecast.FutureShopPrice,
                FutureOnlinePrice = sourceRecipe.PriceForecast.FutureOnlinePrice,
                FutureWebPrice = sourceRecipe.PriceForecast.FutureWebPrice,
                FutureShopProfit = sourceRecipe.PriceForecast.FutureShopProfit,
                FutureOnlineProfit = sourceRecipe.PriceForecast.FutureOnlineProfit,
                FutureWebProfit = sourceRecipe.PriceForecast.FutureWebProfit
            } : null,
            PreparationTimeMinutes = sourceRecipe.PreparationTimeMinutes,
            KptAnalysis = sourceRecipe.KptAnalysis,
            CreatedAt = GetIstNow(),
            UpdatedAt = GetIstNow()
        };

        await _recipes.InsertOneAsync(targetRecipe);
        return targetRecipe;
    }

    public async Task<PriceForecast?> CopyPriceForecastFromOutletAsync(string menuItemName, string sourceOutletId, string targetOutletId)
    {
        var sourceForecast = await _priceForecasts
            .Find(pf => pf.MenuItemName == menuItemName)
            .FirstOrDefaultAsync();
        
        if (sourceForecast == null) return null;

        var targetForecast = new PriceForecast
        {
            MenuItemId = sourceForecast.MenuItemId,
            MenuItemName = sourceForecast.MenuItemName,
            // OutletId is deprecated - price forecasts are global
            MakePrice = sourceForecast.MakePrice,
            PackagingCost = sourceForecast.PackagingCost,
            ShopPrice = sourceForecast.ShopPrice,
            ShopDeliveryPrice = sourceForecast.ShopDeliveryPrice,
            OnlinePrice = sourceForecast.OnlinePrice,
            WebPrice = sourceForecast.WebPrice,
            UpdatedShopPrice = sourceForecast.UpdatedShopPrice,
            UpdatedOnlinePrice = sourceForecast.UpdatedOnlinePrice,
            OnlineDeduction = sourceForecast.OnlineDeduction,
            OnlineDiscount = sourceForecast.OnlineDiscount,
            PayoutCalculation = sourceForecast.PayoutCalculation,
            OnlinePayout = sourceForecast.OnlinePayout,
            OnlineProfit = sourceForecast.OnlineProfit,
            OfflineProfit = sourceForecast.OfflineProfit,
            TakeawayProfit = sourceForecast.TakeawayProfit,
            WebProfit = sourceForecast.WebProfit,
            FutureShopPrice = sourceForecast.FutureShopPrice,
            FutureOnlinePrice = sourceForecast.FutureOnlinePrice,
            FutureWebPrice = sourceForecast.FutureWebPrice,
            FutureWebProfit = sourceForecast.FutureWebProfit,
            IsFinalized = false,
            CreatedBy = "System - Copied",
            CreatedDate = GetIstNow(),
            LastUpdatedBy = "System - Copied",
            LastUpdated = GetIstNow()
        };

        await _priceForecasts.InsertOneAsync(targetForecast);
        return targetForecast;
    }

    public async Task<bool> UpdateMenuItemFuturePricesAsync(string menuItemId, decimal? futureShopPrice, decimal? futureOnlinePrice, decimal? futureWebPrice)
    {
        var update = Builders<CafeMenuItem>.Update
            .Set(m => m.FutureShopPrice, futureShopPrice)
            .Set(m => m.FutureOnlinePrice, futureOnlinePrice)
            .Set(m => m.FutureWebPrice, futureWebPrice ?? futureShopPrice)
            .Set(m => m.LastUpdated, GetIstNow());

        var result = await _menu.UpdateOneAsync(m => m.Id == menuItemId, update);
        return result.ModifiedCount > 0;
    }

    // Copy recipe to other outlets with the same menu item name
    // isUpdate: if true, only updates existing recipes; if false, creates new recipes in outlets that don't have them
    private async Task CopyRecipeToOtherOutletsAsync(MenuItemRecipe sourceRecipe, bool isUpdate = false)
    {
        if (string.IsNullOrEmpty(sourceRecipe.MenuItemName))
        {
            _logger.LogDebug("[Recipe Copy] Skipping copy - MenuItemName is missing");
            return;
        }

        // Resolve outlet/menu context so copy still works when the client doesn't send outletId.
        var allOutlets = await GetAllOutletsAsync();
        var sourceOutletId = sourceRecipe.OutletId;

        _logger.LogDebug("[Recipe Copy] Starting automatic {Action} for recipe: {RecipeName} from outlet: {OutletId}", 
            isUpdate ? "update" : "copy", sourceRecipe.MenuItemName, sourceOutletId);

        // Get source menu item to copy its details
        CafeMenuItem? sourceMenuItem = null;
        if (!string.IsNullOrEmpty(sourceRecipe.MenuItemId))
        {
            sourceMenuItem = await GetMenuItemAsync(sourceRecipe.MenuItemId);
            if (sourceMenuItem != null && string.IsNullOrEmpty(sourceOutletId))
            {
                sourceOutletId = sourceMenuItem.OutletId;
            }
        }

        if (sourceMenuItem == null && !string.IsNullOrEmpty(sourceOutletId))
        {
            sourceMenuItem = await GetMenuItemsByNameAndOutletAsync(sourceRecipe.MenuItemName, sourceOutletId);
        }

        if (sourceMenuItem == null)
        {
            var escapedName = System.Text.RegularExpressions.Regex.Escape(sourceRecipe.MenuItemName.Trim());
            var activeOutletIds = allOutlets
                .Where(o => o.IsActive && !string.IsNullOrEmpty(o.Id))
                .Select(o => o.Id!)
                .ToList();

            if (activeOutletIds.Any())
            {
                var sourceFilter = Builders<CafeMenuItem>.Filter.And(
                    Builders<CafeMenuItem>.Filter.Regex(
                        m => m.Name,
                        new MongoDB.Bson.BsonRegularExpression($"^{escapedName}$", "i")
                    ),
                    Builders<CafeMenuItem>.Filter.In(m => m.OutletId, activeOutletIds),
                    Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true)
                );

                sourceMenuItem = await _menu.Find(sourceFilter).FirstOrDefaultAsync();
                if (sourceMenuItem != null)
                {
                    sourceOutletId = sourceMenuItem.OutletId;
                }
            }
        }

        if (string.IsNullOrEmpty(sourceOutletId))
        {
            sourceOutletId = allOutlets.FirstOrDefault(o => o.IsActive && !string.IsNullOrEmpty(o.Id))?.Id;
        }

        if (string.IsNullOrEmpty(sourceOutletId))
        {
            _logger.LogDebug("[Recipe Copy] Skipping copy - unable to resolve source outlet for recipe: {RecipeName}", sourceRecipe.MenuItemName);
            return;
        }

        // Persist resolved context for downstream logic.
        sourceRecipe.OutletId = sourceOutletId;
        if (string.IsNullOrEmpty(sourceRecipe.MenuItemId) && !string.IsNullOrEmpty(sourceMenuItem?.Id))
        {
            sourceRecipe.MenuItemId = sourceMenuItem.Id;
        }

        if (sourceMenuItem == null)
        {
            _logger.LogDebug("[Recipe Copy] Source menu item not found for recipe: {sourceRecipe.MenuItemName}. Creating base menu item in source outlet.");

            var fallbackSellingPrice = sourceRecipe.PriceForecast?.ShopPrice
                ?? sourceRecipe.ActualSellingPrice
                ?? sourceRecipe.SuggestedSellingPrice;

            var newSourceMenuItem = new CafeMenuItem
            {
                Name = sourceRecipe.MenuItemName,
                Description = sourceRecipe.Notes ?? string.Empty,
                Category = "General",
                DietaryType = NormalizeDietaryType(sourceRecipe.DietaryType),
                OutletId = sourceRecipe.OutletId!,
                MakingPrice = sourceRecipe.TotalMakingCost,
                OnlinePrice = sourceRecipe.PriceForecast?.OnlinePrice ?? fallbackSellingPrice,
                WebPrice = sourceRecipe.PriceForecast?.FutureWebPrice
                    ?? sourceRecipe.PriceForecast?.WebPrice
                    ?? sourceRecipe.PriceForecast?.FutureShopPrice
                    ?? sourceRecipe.PriceForecast?.ShopPrice
                    ?? fallbackSellingPrice,
                DineInPrice = fallbackSellingPrice,
                ShopSellingPrice = fallbackSellingPrice,
                PackagingCharge = sourceRecipe.PriceForecast?.PackagingCost ?? 0,
                IsAvailable = true,
                FutureShopPrice = sourceRecipe.PriceForecast?.FutureShopPrice,
                FutureOnlinePrice = sourceRecipe.PriceForecast?.FutureOnlinePrice,
                CreatedBy = "System - Auto Create",
                LastUpdatedBy = "System - Auto Create"
            };

            sourceMenuItem = await CreateMenuItemAsync(newSourceMenuItem);
            sourceRecipe.MenuItemId = sourceMenuItem.Id;
            _logger.LogDebug("[Recipe Copy] Created source menu item for recipe: {RecipeName}, MenuItemId: {MenuItemId}", sourceRecipe.MenuItemName, sourceMenuItem.Id);

            // Keep the source recipe linked to the newly created menu item.
            if (!string.IsNullOrEmpty(sourceRecipe.Id) && !string.IsNullOrEmpty(sourceRecipe.MenuItemId))
            {
                var linkUpdate = Builders<MenuItemRecipe>.Update
                    .Set(r => r.MenuItemId, sourceRecipe.MenuItemId)
                    .Set(r => r.UpdatedAt, GetIstNow());
                await _recipes.UpdateOneAsync(r => r.Id == sourceRecipe.Id, linkUpdate);
            }
        }

        // Get all active outlets except the source outlet
        var targetOutlets = allOutlets.Where(o => o.IsActive && o.Id != sourceRecipe.OutletId).ToList();

        _logger.LogDebug("[Recipe Copy] Found {targetOutlets.Count} target outlets to copy to");

        if (!targetOutlets.Any())
        {
            _logger.LogDebug("[Recipe Copy] No other active outlets found");
            return;
        }

        // Get the default outlet (first active outlet) for fallback KPT data
        var defaultOutlet = allOutlets.FirstOrDefault(o => o.IsActive);

        foreach (var outlet in targetOutlets)
        {
            try
            {
                _logger.LogDebug("[Recipe Copy] Processing outlet: {outlet.OutletName} (ID: {outlet.Id})");
                
                // Check if menu item exists in target outlet by name
                var menuItem = await GetMenuItemsByNameAndOutletAsync(sourceRecipe.MenuItemName, outlet.Id!);
                
                // If menu item not found but recipe has a MenuItemId, try to find by ID and outlet
                if (menuItem == null && !string.IsNullOrEmpty(sourceRecipe.MenuItemId))
                {
                    var menuItemById = await GetMenuItemAsync(sourceRecipe.MenuItemId);
                    if (menuItemById != null && menuItemById.OutletId == outlet.Id)
                    {
                        menuItem = menuItemById;
                        _logger.LogDebug("[Recipe Copy] Found existing menu item by ID in {outlet.OutletName}, MenuItemId: {menuItem.Id}");
                    }
                }
                
                if (menuItem == null && sourceMenuItem != null)
                {
                    _logger.LogDebug("[Recipe Copy] Menu item '{sourceRecipe.MenuItemName}' not found in {outlet.OutletName}, creating it...");
                    
                    // Create menu item in target outlet based on source menu item
                    var newMenuItem = new CafeMenuItem
                    {
                        Name = sourceMenuItem.Name,
                        Description = sourceMenuItem.Description,
                        Category = sourceMenuItem.Category,
                        CategoryId = sourceMenuItem.CategoryId,
                        SubCategoryId = sourceMenuItem.SubCategoryId,
                        DietaryType = NormalizeDietaryType(sourceRecipe.DietaryType),
                        ImageUrl = sourceMenuItem.ImageUrl,
                        ImageThumbnailUrl = sourceMenuItem.ImageThumbnailUrl,
                        MakingPrice = sourceMenuItem.MakingPrice,
                        OnlinePrice = sourceMenuItem.OnlinePrice,
                        DineInPrice = sourceMenuItem.DineInPrice,
                        ShopSellingPrice = sourceMenuItem.ShopSellingPrice,
                        PackagingCharge = sourceMenuItem.PackagingCharge,
                        IsAvailable = sourceMenuItem.IsAvailable,
                        FutureShopPrice = sourceMenuItem.FutureShopPrice,
                        FutureOnlinePrice = sourceMenuItem.FutureOnlinePrice,
                        OutletId = outlet.Id!,
                        Variants = sourceMenuItem.Variants,
                        CreatedBy = "System - Auto Copy",
                        CreatedDate = GetIstNow(),
                        LastUpdatedBy = "System - Auto Copy",
                        LastUpdated = GetIstNow()
                    };
                    
                    menuItem = await CreateMenuItemAsync(newMenuItem);
                    _logger.LogDebug("[Recipe Copy] Created menu item in {outlet.OutletName}, MenuItemId: {menuItem.Id}");
                }
                else if (menuItem == null)
                {
                    _logger.LogDebug("[Recipe Copy] Cannot create menu item - source menu item not found");
                    continue;
                }
                else if (menuItem != null)
                {
                    _logger.LogDebug("[Recipe Copy] Found existing menu item in {outlet.OutletName}, MenuItemId: {menuItem.Id}");
                    
                    // Update existing menu item with latest data from source (except outlet-specific fields)
                    if (sourceMenuItem != null)
                    {
                        menuItem.Name = sourceMenuItem.Name;
                        menuItem.Description = sourceMenuItem.Description;
                        menuItem.Category = sourceMenuItem.Category;
                        menuItem.CategoryId = sourceMenuItem.CategoryId;
                        menuItem.SubCategoryId = sourceMenuItem.SubCategoryId;
                        menuItem.DietaryType = NormalizeDietaryType(sourceRecipe.DietaryType);
                        menuItem.ImageUrl = sourceMenuItem.ImageUrl;
                        menuItem.ImageThumbnailUrl = sourceMenuItem.ImageThumbnailUrl;
                        menuItem.Variants = sourceMenuItem.Variants;
                        menuItem.LastUpdatedBy = "System - Auto Copy";
                        menuItem.LastUpdated = GetIstNow();
                        
                        await UpdateMenuItemAsync(menuItem.Id, menuItem);
                        await UpdateMenuItemImageUrlsAsync(
                            menuItem.Id,
                            sourceMenuItem.ImageUrl,
                            sourceMenuItem.ImageThumbnailUrl,
                            "System - Auto Copy"
                        );
                        _logger.LogDebug("[Recipe Copy] Updated existing menu item in {outlet.OutletName}");
                    }
                }

                // Check if a recipe already exists for this outlet
                var existingRecipe = await GetRecipeByMenuItemNameAndOutletAsync(sourceRecipe.MenuItemName, outlet.Id!);

                // Calculate outlet-specific overhead costs
                // Priority: Target outlet's overhead costs > Source outlet's overhead costs
                var overheadCosts = new OverheadCosts();
                
                if (sourceRecipe.PreparationTimeMinutes.HasValue)
                {
                    _logger.LogDebug("[Recipe Copy] Checking overhead costs for outlet {outlet.OutletName} with prep time {sourceRecipe.PreparationTimeMinutes.Value} minutes");
                    
                    // Try to get outlet-specific overhead costs
                    var overheadAllocation = await CalculateOverheadAllocationAsync((int)sourceRecipe.PreparationTimeMinutes.Value, outlet.Id);
                    
                    // Check if outlet has configured overhead costs
                    if (overheadAllocation.Costs != null && overheadAllocation.Costs.Any())
                    {
                        _logger.LogDebug("[Recipe Copy] ✅ Using outlet-specific overhead costs for {outlet.OutletName}");
                        _logger.LogDebug("[Recipe Copy]    Found {overheadAllocation.Costs.Count} configured overhead cost types");
                        
                        // Map the overhead allocation to OverheadCosts structure
                        decimal totalLabour = 0, totalRent = 0, totalElectricity = 0, totalMisc = 0;
                        
                        foreach (var cost in overheadAllocation.Costs)
                        {
                            _logger.LogDebug("[Recipe Copy]    - {cost.CostType}: ₹{cost.AllocatedCost:F2}");
                            switch (cost.CostType.ToLower())
                            {
                                case "rent":
                                    totalRent += cost.AllocatedCost;
                                    break;
                                case "electricity":
                                    totalElectricity += cost.AllocatedCost;
                                    break;
                                case "staff":
                                case "labor":
                                case "labour":
                                    totalLabour += cost.AllocatedCost;
                                    break;
                                default:
                                    totalMisc += cost.AllocatedCost;
                                    break;
                            }
                        }
                        
                        overheadCosts.LabourCharge = totalLabour;
                        overheadCosts.RentAllocation = totalRent;
                        overheadCosts.ElectricityCharge = totalElectricity;
                        overheadCosts.Miscellaneous = totalMisc > 0 ? totalMisc : sourceRecipe.OverheadCosts.Miscellaneous; // Use calculated misc or source value
                        overheadCosts.WastagePercentage = sourceRecipe.OverheadCosts.WastagePercentage;
                        overheadCosts.OperationalHoursPerDay = sourceRecipe.OverheadCosts.OperationalHoursPerDay;
                        overheadCosts.WorkingDaysPerMonth = sourceRecipe.OverheadCosts.WorkingDaysPerMonth;
                        
                        _logger.LogDebug("[Recipe Copy]    Total overhead: ₹{totalLabour + totalRent + totalElectricity + totalMisc:F2} (Misc: ₹{overheadCosts.Miscellaneous:F2})");
                    }
                    else
                    {
                        _logger.LogDebug("[Recipe Copy] ⚠️ No overhead costs configured for outlet {outlet.OutletName}");
                        _logger.LogDebug("[Recipe Copy] ⚠️ Falling back to source outlet's overhead costs");
                        
                        // Fallback to source overhead costs if target outlet has no configuration
                        overheadCosts = new OverheadCosts
                        {
                            LabourCharge = sourceRecipe.OverheadCosts.LabourCharge,
                            RentAllocation = sourceRecipe.OverheadCosts.RentAllocation,
                            ElectricityCharge = sourceRecipe.OverheadCosts.ElectricityCharge,
                            WastagePercentage = sourceRecipe.OverheadCosts.WastagePercentage,
                            Miscellaneous = sourceRecipe.OverheadCosts.Miscellaneous,
                            OperationalHoursPerDay = sourceRecipe.OverheadCosts.OperationalHoursPerDay,
                            WorkingDaysPerMonth = sourceRecipe.OverheadCosts.WorkingDaysPerMonth
                        };
                        
                        _logger.LogDebug("[Recipe Copy]    Labour: ₹{overheadCosts.LabourCharge:F2}, Rent: ₹{overheadCosts.RentAllocation:F2}, Electricity: ₹{overheadCosts.ElectricityCharge:F2}, Misc: ₹{overheadCosts.Miscellaneous:F2}");
                    }
                }
                else
                {
                    _logger.LogDebug("[Recipe Copy] No preparation time available, using source overhead costs");
                    
                    // Create a copy of source overhead costs if no preparation time available
                    overheadCosts = new OverheadCosts
                    {
                        LabourCharge = sourceRecipe.OverheadCosts.LabourCharge,
                        RentAllocation = sourceRecipe.OverheadCosts.RentAllocation,
                        ElectricityCharge = sourceRecipe.OverheadCosts.ElectricityCharge,
                        WastagePercentage = sourceRecipe.OverheadCosts.WastagePercentage,
                        Miscellaneous = sourceRecipe.OverheadCosts.Miscellaneous,
                        OperationalHoursPerDay = sourceRecipe.OverheadCosts.OperationalHoursPerDay,
                        WorkingDaysPerMonth = sourceRecipe.OverheadCosts.WorkingDaysPerMonth
                    };
                }

                // Use KPT analysis - priority: target outlet -> default outlet -> source recipe (editable)
                // The KPT value stored in the recipe is editable from the frontend
                KptAnalysis? kptAnalysis = null;
                if (!string.IsNullOrEmpty(menuItem?.Id))
                {
                    // Try to get target outlet-specific KPT data from online sales
                    var targetKptData = await GetKptAnalysisForMenuItem(menuItem.Id!, outlet.Id!);
                    
                    if (targetKptData != null)
                    {
                        _logger.LogDebug("[Recipe Copy] Using target outlet's KPT data for {outlet.OutletName}");
                        kptAnalysis = targetKptData;
                    }
                    else if (defaultOutlet != null && !string.IsNullOrEmpty(defaultOutlet.Id))
                    {
                        // Fallback to default outlet's KPT data
                        var defaultMenuItem = await GetMenuItemsByNameAndOutletAsync(sourceRecipe.MenuItemName, defaultOutlet.Id);
                        if (defaultMenuItem != null && !string.IsNullOrEmpty(defaultMenuItem.Id))
                        {
                            var defaultKptData = await GetKptAnalysisForMenuItem(defaultMenuItem.Id, defaultOutlet.Id);
                            if (defaultKptData != null)
                            {
                                _logger.LogDebug("[Recipe Copy] Using default outlet's KPT data for {outlet.OutletName}");
                                kptAnalysis = defaultKptData;
                            }
                            else
                            {
                                _logger.LogDebug("[Recipe Copy] Using source recipe's KPT data (editable) for {outlet.OutletName}");
                                kptAnalysis = sourceRecipe.KptAnalysis;
                            }
                        }
                        else
                        {
                            _logger.LogDebug("[Recipe Copy] Using source recipe's KPT data (editable) for {outlet.OutletName}");
                            kptAnalysis = sourceRecipe.KptAnalysis;
                        }
                    }
                    else
                    {
                        _logger.LogDebug("[Recipe Copy] Using source recipe's KPT data (editable) for {outlet.OutletName}");
                        kptAnalysis = sourceRecipe.KptAnalysis;
                    }
                }
                else
                {
                    _logger.LogDebug("[Recipe Copy] Using source recipe's KPT data (editable) for {outlet.OutletName}");
                    kptAnalysis = sourceRecipe.KptAnalysis;
                }

                // Recalculate totals with new overhead costs
                var totalOverheadCost = overheadCosts.LabourCharge + overheadCosts.RentAllocation + 
                                       overheadCosts.ElectricityCharge + overheadCosts.Miscellaneous;
                var totalMakingCost = sourceRecipe.TotalIngredientCost + totalOverheadCost;

                // Recalculate suggested selling price with profit margin
                var suggestedSellingPrice = totalMakingCost * (1 + sourceRecipe.ProfitMargin / 100);

                // Recalculate price forecast if available
                PriceForecastData? priceForecast = null;
                if (sourceRecipe.PriceForecast != null)
                {
                    var shopProfit = sourceRecipe.PriceForecast.ShopPrice - totalMakingCost - sourceRecipe.PriceForecast.PackagingCost;
                    var onlinePayout = sourceRecipe.PriceForecast.OnlinePrice - sourceRecipe.PriceForecast.OnlineDeduction - sourceRecipe.PriceForecast.OnlineDiscount;
                    var onlineProfit = onlinePayout - totalMakingCost - sourceRecipe.PriceForecast.PackagingCost;
                    decimal? explicitWebPrice = sourceRecipe.PriceForecast.WebPrice > 0 ? (decimal?)sourceRecipe.PriceForecast.WebPrice : null;
                    var defaultWebPrice = sourceRecipe.PriceForecast.FutureWebPrice
                        ?? explicitWebPrice
                        ?? sourceRecipe.PriceForecast.FutureShopPrice
                        ?? sourceRecipe.PriceForecast.ShopPrice;
                    var webProfit = defaultWebPrice - totalMakingCost;

                    priceForecast = new PriceForecastData
                    {
                        PackagingCost = sourceRecipe.PriceForecast.PackagingCost,
                        OnlineDeduction = sourceRecipe.PriceForecast.OnlineDeduction,
                        OnlineDiscount = sourceRecipe.PriceForecast.OnlineDiscount,
                        ShopPrice = sourceRecipe.PriceForecast.ShopPrice,
                        ShopDeliveryPrice = sourceRecipe.PriceForecast.ShopDeliveryPrice,
                        OnlinePrice = sourceRecipe.PriceForecast.OnlinePrice,
                        WebPrice = defaultWebPrice,
                        OnlinePayout = onlinePayout,
                        OnlineProfit = onlineProfit,
                        OfflineProfit = shopProfit,
                        TakeawayProfit = shopProfit, // Same as offline profit
                        WebProfit = webProfit,
                        FutureShopPrice = sourceRecipe.PriceForecast.FutureShopPrice,
                        FutureOnlinePrice = sourceRecipe.PriceForecast.FutureOnlinePrice,
                        FutureWebPrice = sourceRecipe.PriceForecast.FutureWebPrice ?? sourceRecipe.PriceForecast.FutureShopPrice,
                        FutureShopProfit = sourceRecipe.PriceForecast.FutureShopProfit,
                        FutureOnlineProfit = sourceRecipe.PriceForecast.FutureOnlineProfit,
                        FutureWebProfit = sourceRecipe.PriceForecast.FutureWebProfit
                    };
                }

                if (existingRecipe != null)
                {
                    _logger.LogDebug("[Recipe Copy] Updating existing recipe in outlet {outlet.OutletName}");
                    _logger.LogDebug("[Recipe Copy] Copying {sourceRecipe.Ingredients.Count} ingredients");
                    
                    // Update existing recipe with all data from source
                    existingRecipe.Ingredients = sourceRecipe.Ingredients; // Copy all ingredients
                    existingRecipe.OverheadCosts = overheadCosts; // Outlet-specific overhead costs
                    existingRecipe.TotalIngredientCost = sourceRecipe.TotalIngredientCost;
                    existingRecipe.TotalOverheadCost = totalOverheadCost;
                    existingRecipe.TotalMakingCost = totalMakingCost;
                    existingRecipe.ProfitMargin = sourceRecipe.ProfitMargin;
                    existingRecipe.SuggestedSellingPrice = suggestedSellingPrice;
                    existingRecipe.ActualSellingPrice = sourceRecipe.ActualSellingPrice;
                    existingRecipe.Notes = sourceRecipe.Notes;
                    existingRecipe.OilUsage = sourceRecipe.OilUsage; // Copy oil usage data
                    existingRecipe.PriceForecast = priceForecast;
                    existingRecipe.PreparationTimeMinutes = sourceRecipe.PreparationTimeMinutes;
                    existingRecipe.KptAnalysis = kptAnalysis; // KPT from target/default/source (editable)
                    existingRecipe.UpdatedAt = GetIstNow();

                    await _recipes.ReplaceOneAsync(r => r.Id == existingRecipe.Id, existingRecipe);
                    
                    _logger.LogDebug("[Recipe Copy] ✅ Successfully updated recipe in outlet {outlet.OutletName}");
                    _logger.LogDebug("[Recipe Copy]    - Ingredients: {sourceRecipe.Ingredients.Count}");
                    _logger.LogDebug("[Recipe Copy]    - Total Making Cost: ₹{totalMakingCost}");
                    _logger.LogDebug("[Recipe Copy]    - Overhead Costs: ₹{totalOverheadCost}");
                    
                    // Update all recipe pricing fields for this outlet
                    if (!string.IsNullOrEmpty(menuItem?.Id))
                    {
                        await UpdateMenuItemRecipePricingAsync(menuItem.Id!, priceForecast, totalMakingCost);
                        _logger.LogDebug("[Recipe Copy]    - Updated menu item full pricing from recipe (making/shop/online/packaging/future)");
                    }
                }
                else
                {
                    // Skip creating new recipes if this is an update operation
                    if (isUpdate)
                    {
                        if (!string.IsNullOrEmpty(menuItem?.Id))
                        {
                            await UpdateMenuItemRecipePricingAsync(menuItem.Id!, priceForecast, totalMakingCost);
                            _logger.LogDebug("[Recipe Copy] Updated menu pricing only in outlet {outlet.OutletName} (global recipe mode)");
                        }
                        _logger.LogDebug("[Recipe Copy] Skipping outlet {outlet.OutletName} - no existing recipe found (update mode)");
                        continue;
                    }
                    
                    _logger.LogDebug("[Recipe Copy] Creating new recipe in outlet {outlet.OutletName}");
                    _logger.LogDebug("[Recipe Copy] Copying {sourceRecipe.Ingredients.Count} ingredients");
                    
                    // Create new recipe for this outlet with all data from source
                    var newRecipe = new MenuItemRecipe
                    {
                        MenuItemName = sourceRecipe.MenuItemName,
                        MenuItemId = menuItem?.Id,
                        OutletId = outlet.Id,
                        Ingredients = sourceRecipe.Ingredients,
                        OverheadCosts = overheadCosts,
                        TotalIngredientCost = sourceRecipe.TotalIngredientCost,
                        TotalOverheadCost = totalOverheadCost,
                        TotalMakingCost = totalMakingCost,
                        ProfitMargin = sourceRecipe.ProfitMargin,
                        SuggestedSellingPrice = suggestedSellingPrice,
                        ActualSellingPrice = sourceRecipe.ActualSellingPrice,
                        Notes = sourceRecipe.Notes,
                        OilUsage = sourceRecipe.OilUsage,
                        PriceForecast = priceForecast,
                        PreparationTimeMinutes = sourceRecipe.PreparationTimeMinutes,
                        KptAnalysis = kptAnalysis,
                        CreatedAt = GetIstNow(),
                        UpdatedAt = GetIstNow()
                    };

                    await _recipes.InsertOneAsync(newRecipe);
                    
                    _logger.LogDebug("[Recipe Copy] ✅ Successfully created recipe in outlet {outlet.OutletName}");
                    _logger.LogDebug("[Recipe Copy]    - Ingredients: {sourceRecipe.Ingredients.Count}");
                    _logger.LogDebug("[Recipe Copy]    - Total Making Cost: ₹{totalMakingCost}");
                    _logger.LogDebug("[Recipe Copy]    - Overhead Costs: ₹{totalOverheadCost}");
                    
                    // Update all recipe pricing fields for this outlet
                    if (!string.IsNullOrEmpty(menuItem?.Id))
                    {
                        await UpdateMenuItemRecipePricingAsync(menuItem.Id!, priceForecast, totalMakingCost);
                        _logger.LogDebug("[Recipe Copy]    - Updated menu item full pricing from recipe (making/shop/online/packaging/future)");
                    }
                }
            }
            catch (Exception ex)
            {
                // Log error but continue with other outlets
                _logger.LogDebug(ex, "[Recipe Copy] Error copying recipe to outlet {OutletName}", outlet.OutletName);
            }
        }
        
        _logger.LogDebug("[Recipe Copy] ========================================");
        _logger.LogDebug("[Recipe Copy] Finished automatic copy to all outlets");
        _logger.LogDebug("[Recipe Copy] ========================================");
    }

    private async Task<bool> UpdateMenuItemRecipePricingAsync(string menuItemId, PriceForecastData? priceForecast, decimal totalMakingCost)
    {
        var updates = new List<UpdateDefinition<CafeMenuItem>>
        {
            Builders<CafeMenuItem>.Update.Set(m => m.MakingPrice, totalMakingCost),
            Builders<CafeMenuItem>.Update.Set(m => m.LastUpdated, GetIstNow())
        };

        if (priceForecast != null)
        {
            decimal? explicitWebPrice = priceForecast.WebPrice > 0 ? (decimal?)priceForecast.WebPrice : null;
            var resolvedWebPrice = priceForecast.FutureWebPrice
                ?? explicitWebPrice
                ?? priceForecast.FutureShopPrice
                ?? priceForecast.ShopPrice;

            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.ShopSellingPrice, priceForecast.ShopPrice));
            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.DineInPrice, priceForecast.ShopPrice));
            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.OnlinePrice, priceForecast.OnlinePrice));
            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.WebPrice, resolvedWebPrice));
            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.PackagingCharge, priceForecast.PackagingCost));
            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.FutureShopPrice, priceForecast.FutureShopPrice));
            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.FutureOnlinePrice, priceForecast.FutureOnlinePrice));
            updates.Add(Builders<CafeMenuItem>.Update.Set(m => m.FutureWebPrice, priceForecast.FutureWebPrice ?? priceForecast.FutureShopPrice));
        }

        var result = await _menu.UpdateOneAsync(
            m => m.Id == menuItemId && m.CafePrice == null && m.PricingDraft == null,
            Builders<CafeMenuItem>.Update.Combine(updates)
        );

        return result.ModifiedCount > 0;
    }

    private static void EnsureRecipeForecastDefaults(MenuItemRecipe recipe)
    {
        if (recipe.PriceForecast == null)
            return;

        var forecast = recipe.PriceForecast;
        var defaultFutureWebPrice = forecast.FutureWebPrice
            ?? forecast.FutureShopPrice
            ?? forecast.ShopPrice;

        forecast.FutureWebPrice = defaultFutureWebPrice;
        forecast.WebPrice = forecast.WebPrice > 0 ? forecast.WebPrice : defaultFutureWebPrice;
        forecast.WebProfit = forecast.WebPrice - recipe.TotalMakingCost;

        if (forecast.FutureWebPrice.HasValue)
            forecast.FutureWebProfit = forecast.FutureWebPrice.Value - recipe.TotalMakingCost;
    }

    private static string NormalizeDietaryType(string? value)
    {
        var normalized = (value ?? "veg").Trim().ToLowerInvariant();
        if (normalized == "nonveg" || normalized == "non-veg") return "non-veg";
        if (normalized == "egg") return "egg";
        if (normalized == "vegan") return "vegan";
        return "veg";
    }

    private async Task<long> UpdateDietaryForMenuItemsByNameAsync(string menuItemName, string dietaryType)
    {
        var normalizedName = (menuItemName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(normalizedName)) return 0;

        var escapedName = System.Text.RegularExpressions.Regex.Escape(normalizedName);
        var filter = Builders<CafeMenuItem>.Filter.And(
            Builders<CafeMenuItem>.Filter.Regex(m => m.Name, new MongoDB.Bson.BsonRegularExpression($"^{escapedName}$", "i")),
            Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true)
        );

        var update = Builders<CafeMenuItem>.Update
            .Set(m => m.DietaryType, NormalizeDietaryType(dietaryType))
            .Set(m => m.LastUpdated, GetIstNow())
            .Set(m => m.LastUpdatedBy, "System - Recipe Sync");

        var result = await _menu.UpdateManyAsync(filter, update);
        return result.ModifiedCount;
    }

    private async Task<long> DeleteDuplicateRecipesByNameAsync(string menuItemName, string? keepRecipeId)
    {
        var normalizedName = (menuItemName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(normalizedName)) return 0;

        var escapedName = System.Text.RegularExpressions.Regex.Escape(normalizedName);
        var filter = Builders<MenuItemRecipe>.Filter.Regex(
            r => r.MenuItemName,
            new MongoDB.Bson.BsonRegularExpression($"^{escapedName}$", "i")
        );

        var duplicates = await _recipes
            .Find(filter)
            .SortByDescending(r => r.UpdatedAt)
            .ThenByDescending(r => r.CreatedAt)
            .ToListAsync();

        if (!duplicates.Any()) return 0;

        var idToKeep = keepRecipeId;
        if (string.IsNullOrWhiteSpace(idToKeep))
        {
            idToKeep = duplicates.First().Id;
        }

        var idsToDelete = duplicates
            .Where(r => !string.IsNullOrWhiteSpace(r.Id) && !string.Equals(r.Id, idToKeep, StringComparison.Ordinal))
            .Select(r => r.Id!)
            .Distinct()
            .ToList();

        if (!idsToDelete.Any()) return 0;

        var deleteFilter = Builders<MenuItemRecipe>.Filter.In(r => r.Id, idsToDelete);
        var deleteResult = await _recipes.DeleteManyAsync(deleteFilter);
        return deleteResult.DeletedCount;
    }

    // Helper method to get KPT analysis for a menu item from online sales
    private async Task<KptAnalysis?> GetKptAnalysisForMenuItem(string menuItemId, string outletId)
    {
        try
        {
            var filter = Builders<OnlineSale>.Filter.And(
                Builders<OnlineSale>.Filter.Eq(s => s.OutletId, outletId),
                Builders<OnlineSale>.Filter.ElemMatch(s => s.OrderedItems, 
                    Builders<OrderedItem>.Filter.Eq(item => item.MenuItemId, menuItemId)),
                Builders<OnlineSale>.Filter.Ne(s => s.KPT, null)
            );

            var sales = await _onlineSales.Find(filter).ToListAsync();
            if (!sales.Any())
                return null;

            var kptValues = sales.Where(s => s.KPT.HasValue).Select(s => s.KPT!.Value).ToList();
            if (!kptValues.Any())
                return null;

            var avg = kptValues.Average();
            var min = kptValues.Min();
            var max = kptValues.Max();
            var median = kptValues.OrderBy(x => x).ElementAt(kptValues.Count / 2);
            
            // Calculate standard deviation
            var variance = kptValues.Select(x => Math.Pow((double)(x - avg), 2)).Average();
            var stdDev = (decimal)Math.Sqrt(variance);

            return new KptAnalysis
            {
                AvgPreparationTime = avg,
                MinPreparationTime = min,
                MaxPreparationTime = max,
                MedianPreparationTime = median,
                StdDeviation = stdDev,
                OrderCount = kptValues.Count
            };
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region Price History Methods

    public async Task<List<IngredientPriceHistory>> GetPriceHistoryAsync(string ingredientId, int days = 30)
    {
        var startDate = GetIstNow().AddDays(-days);
        return await _priceHistory
            .Find(h => h.IngredientId == ingredientId && h.RecordedAt >= startDate)
            .SortByDescending(h => h.RecordedAt)
            .ToListAsync();
    }

    public async Task<List<IngredientPriceHistory>> GetAllPriceHistoryAsync()
    {
        return await _priceHistory
            .Find(_ => true)
            .SortByDescending(h => h.RecordedAt)
            .Limit(1000)
            .ToListAsync();
    }

    public async Task<IngredientPriceHistory?> GetLatestPriceHistoryAsync(string ingredientId)
    {
        return await _priceHistory
            .Find(h => h.IngredientId == ingredientId)
            .SortByDescending(h => h.RecordedAt)
            .FirstOrDefaultAsync();
    }

    public async Task<IngredientPriceHistory> SavePriceHistoryAsync(IngredientPriceHistory history)
    {
        await _priceHistory.InsertOneAsync(history);
        return history;
    }

    public async Task<bool> UpdateIngredientPriceAsync(string ingredientId, decimal newPrice, string source, string? marketName = null)
    {
        var ingredient = await GetIngredientByIdAsync(ingredientId);
        if (ingredient == null) return false;

        // Calculate price change
        decimal? changePercentage = null;
        if (ingredient.MarketPrice > 0)
        {
            changePercentage = ((newPrice - ingredient.MarketPrice) / ingredient.MarketPrice) * 100;
        }

        // Save to price history
        var history = new IngredientPriceHistory
        {
            IngredientId = ingredientId,
            IngredientName = ingredient.Name,
            Price = newPrice,
            Unit = ingredient.Unit,
            Source = source,
            MarketName = marketName,
            RecordedAt = GetIstNow(),
            ChangePercentage = changePercentage
        };
        await SavePriceHistoryAsync(history);

        // Update ingredient
        ingredient.PreviousPrice = ingredient.MarketPrice;
        ingredient.MarketPrice = newPrice;
        ingredient.PriceChangePercentage = changePercentage;
        ingredient.PriceSource = source;
        ingredient.LastPriceFetch = GetIstNow();
        ingredient.LastUpdated = GetIstNow();
        ingredient.UpdatedAt = GetIstNow();

        return await UpdateIngredientAsync(ingredientId, ingredient);
    }

    public async Task<Dictionary<string, decimal>> GetPriceTrendsAsync(string ingredientId, int days = 30)
    {
        var history = await GetPriceHistoryAsync(ingredientId, days);
        return history
            .OrderBy(h => h.RecordedAt)
            .ToDictionary(h => h.RecordedAt.ToString("yyyy-MM-dd"), h => h.Price);
    }

    #endregion

    #region Price Update Settings Methods

    public async Task<RecipeSettings?> GetRecipeSettingsAsync() =>
        await _recipeSettings.Find(s => s.Id == "global").FirstOrDefaultAsync();

    public async Task<RecipeSettings> SaveRecipeSettingsAsync(RecipeSettings settings)
    {
        settings.Id = "global";
        await _recipeSettings.ReplaceOneAsync(s => s.Id == "global", settings, new ReplaceOptions { IsUpsert = true });
        return settings;
    }

    public async Task<PriceUpdateSettings?> GetPriceUpdateSettingsAsync()
    {
        return await _priceSettings.Find(_ => true).FirstOrDefaultAsync();
    }

    public async Task<PriceUpdateSettings> SavePriceUpdateSettingsAsync(PriceUpdateSettings settings)
    {
        var existing = await GetPriceUpdateSettingsAsync();
        if (existing != null)
        {
            settings.Id = existing.Id;
            settings.UpdatedAt = GetIstNow();
            await _priceSettings.ReplaceOneAsync(s => s.Id == existing.Id, settings);
        }
        else
        {
            settings.CreatedAt = GetIstNow();
            settings.UpdatedAt = GetIstNow();
            await _priceSettings.InsertOneAsync(settings);
        }
        return settings;
    }

    public async Task<List<Ingredient>> GetIngredientsForAutoUpdateAsync()
    {
        var settings = await GetPriceUpdateSettingsAsync();
        if (settings == null || !settings.AutoUpdateEnabled || settings.EnabledCategories.Count == 0)
        {
            return new List<Ingredient>();
        }

        return await _ingredients
            .Find(i => i.AutoUpdateEnabled && 
                      i.IsActive && 
                      settings.EnabledCategories.Contains(i.Category))
            .ToListAsync();
    }

    #endregion

    #region Inventory Dashboard Methods

    public async Task<List<InventoryTransaction>> GetRecentTransactionsAsync(int limit, string? outletId = null)
    {
        var filterBuilder = Builders<InventoryTransaction>.Filter;
        var filter = filterBuilder.Empty;
        
        if (!string.IsNullOrEmpty(outletId))
            filter = filterBuilder.Eq(t => t.OutletId, outletId);
        
        var transactions = await _inventoryTransactions
            .Find(filter)
            .SortByDescending(t => t.TransactionDate)
            .Limit(limit)
            .ToListAsync();
        
        // Debug logging
        var totalCount = await _inventoryTransactions.CountDocumentsAsync(filterBuilder.Empty);
        var outletCount = string.IsNullOrEmpty(outletId) ? 0 : await _inventoryTransactions.CountDocumentsAsync(filter);
        _logger.LogInformation($"[GetRecentTransactionsAsync] Total transactions in DB: {totalCount}, For outlet {outletId}: {outletCount}, Returning: {transactions.Count}");
        
        return transactions;
    }

    public async Task<List<StockAlert>> GetAllAlertsAsync(string? outletId = null)
    {
        var filterBuilder = Builders<StockAlert>.Filter;
        var filter = filterBuilder.Eq(a => a.IsResolved, false);
        
        // Note: StockAlert doesn't have OutletId, but we can join with Inventory to filter
        var alerts = await _stockAlerts
            .Find(filter)
            .SortByDescending(a => a.CreatedAt)
            .ToListAsync();
        
        // If outlet filtering is needed, filter by checking inventory items
        if (!string.IsNullOrEmpty(outletId))
        {
            var inventoryIds = await _inventory
                .Find(i => i.OutletId == outletId)
                .Project(i => i.Id)
                .ToListAsync();
            
            var inventoryIdSet = new HashSet<string>(inventoryIds.Where(id => id != null).Select(id => id!));
            alerts = alerts.Where(a => inventoryIdSet.Contains(a.InventoryId)).ToList();
        }
        
        return alerts;
    }

    public async Task<int> MigrateInventoryTransactionOutletIdsAsync(string? defaultOutletId = null)
    {
        // Get all transactions without outlet ID
        // Use FilterDefinition to avoid ObjectId serialization issues with empty strings
        var filter = Builders<InventoryTransaction>.Filter.Or(
            Builders<InventoryTransaction>.Filter.Eq(t => t.OutletId, null),
            Builders<InventoryTransaction>.Filter.Exists(t => t.OutletId, false)
        );
        
        var transactionsWithoutOutlet = await _inventoryTransactions
            .Find(filter)
            .ToListAsync();
        
        if (transactionsWithoutOutlet.Count == 0)
        {
            _logger.LogInformation("[MigrateInventoryTransactionOutletIds] No transactions need migration");
            return 0;
        }
        
        _logger.LogInformation($"[MigrateInventoryTransactionOutletIds] Found {transactionsWithoutOutlet.Count} transactions without outlet IDs");
        
        // If no default outlet ID provided, try to get the first outlet from database
        if (string.IsNullOrEmpty(defaultOutletId))
        {
            var firstOutlet = await _outlets.Find(_ => true).FirstOrDefaultAsync();
            if (firstOutlet != null)
            {
                defaultOutletId = firstOutlet.Id;
                _logger.LogInformation($"[MigrateInventoryTransactionOutletIds] Using first outlet as default: {firstOutlet.OutletName} ({defaultOutletId})");
            }
            else
            {
                _logger.LogInformation("[MigrateInventoryTransactionOutletIds] ERROR: No outlets found in database and no default provided");
                return 0;
            }
        }
        
        var updateCount = 0;
        
        // Update all transactions with the default outlet ID
        foreach (var transaction in transactionsWithoutOutlet)
        {
            var update = Builders<InventoryTransaction>.Update
                .Set(t => t.OutletId, defaultOutletId);
            
            await _inventoryTransactions.UpdateOneAsync(
                t => t.Id == transaction.Id,
                update
            );
            
            updateCount++;
        }
        
        _logger.LogInformation($"[MigrateInventoryTransactionOutletIds] Updated {updateCount} transactions with outlet ID: {defaultOutletId}");
        return updateCount;
    }

    public async Task<int> MigratePlatformChargeOutletIdsAsync(string? defaultOutletId = null)
    {
        // Get all platform charges without outlet ID
        var filter = Builders<PlatformCharge>.Filter.Or(
            Builders<PlatformCharge>.Filter.Eq(c => c.OutletId, null),
            Builders<PlatformCharge>.Filter.Exists(c => c.OutletId, false)
        );
        
        var chargesWithoutOutlet = await _platformCharges
            .Find(filter)
            .ToListAsync();
        
        if (chargesWithoutOutlet.Count == 0)
        {
            _logger.LogInformation("[MigratePlatformChargeOutletIds] No platform charges need migration");
            return 0;
        }
        
        _logger.LogInformation($"[MigratePlatformChargeOutletIds] Found {chargesWithoutOutlet.Count} platform charges without outlet IDs");
        
        // If no default outlet ID provided, try to get the first outlet from database
        if (string.IsNullOrEmpty(defaultOutletId))
        {
            var firstOutlet = await _outlets.Find(_ => true).FirstOrDefaultAsync();
            if (firstOutlet != null)
            {
                defaultOutletId = firstOutlet.Id;
                _logger.LogInformation($"[MigratePlatformChargeOutletIds] Using first outlet as default: {firstOutlet.OutletName} ({defaultOutletId})");
            }
            else
            {
                _logger.LogInformation("[MigratePlatformChargeOutletIds] ERROR: No outlets found in database and no default provided");
                return 0;
            }
        }
        
        var updateCount = 0;
        
        // Update all platform charges with the default outlet ID
        foreach (var charge in chargesWithoutOutlet)
        {
            var update = Builders<PlatformCharge>.Update
                .Set(c => c.OutletId, defaultOutletId);
            
            await _platformCharges.UpdateOneAsync(
                c => c.Id == charge.Id,
                update
            );
            
            updateCount++;
        }
        
        _logger.LogInformation($"[MigratePlatformChargeOutletIds] Updated {updateCount} platform charges with outlet ID: {defaultOutletId}");
        return updateCount;
    }

    public async Task<int> MigrateRecipeOutletIdsAsync(string? defaultOutletId = null)
    {
        // Get all recipes without outlet ID
        var filter = Builders<MenuItemRecipe>.Filter.Or(
            Builders<MenuItemRecipe>.Filter.Eq(r => r.OutletId, null),
            Builders<MenuItemRecipe>.Filter.Exists(r => r.OutletId, false)
        );
        
        var recipesWithoutOutlet = await _recipes
            .Find(filter)
            .ToListAsync();
        
        if (recipesWithoutOutlet.Count == 0)
        {
            _logger.LogInformation("[MigrateRecipeOutletIds] No recipes need migration");
            return 0;
        }
        
        _logger.LogInformation($"[MigrateRecipeOutletIds] Found {recipesWithoutOutlet.Count} recipes without outlet IDs");
        
        // If no default outlet ID provided, try to get the first outlet from database
        if (string.IsNullOrEmpty(defaultOutletId))
        {
            var firstOutlet = await _outlets.Find(_ => true).FirstOrDefaultAsync();
            if (firstOutlet != null)
            {
                defaultOutletId = firstOutlet.Id;
                _logger.LogInformation($"[MigrateRecipeOutletIds] Using first outlet as default: {firstOutlet.OutletName} ({defaultOutletId})");
            }
            else
            {
                _logger.LogInformation("[MigrateRecipeOutletIds] ERROR: No outlets found in database and no default provided");
                return 0;
            }
        }
        
        var updateCount = 0;
        
        // Update all recipes with the default outlet ID
        foreach (var recipe in recipesWithoutOutlet)
        {
            var update = Builders<MenuItemRecipe>.Update
                .Set(r => r.OutletId, defaultOutletId);
            
            await _recipes.UpdateOneAsync(
                r => r.Id == recipe.Id,
                update
            );
            
            updateCount++;
        }
        
        _logger.LogInformation($"[MigrateRecipeOutletIds] Updated {updateCount} recipes with outlet ID: {defaultOutletId}");
        return updateCount;
    }

    #endregion

    #region Public Stats

    public async Task<PublicStats> GetPublicStatsAsync()
    {
        // Run all count queries in parallel for performance
        // Online orders served = total Zomato + Swiggy orders across all outlets
        var onlineOrdersTask = _onlineSales.CountDocumentsAsync(Builders<OnlineSale>.Filter.Empty);
        // Count unique menu items by name (deduplicate across outlets)
        var uniqueMenuTask = _menu.Aggregate()
            .Match(Builders<CafeMenuItem>.Filter.Ne(m => m.IsDeleted, true))
            .Group(new MongoDB.Bson.BsonDocument("_id", "$Name"))
            .ToListAsync();
        var fiveStarTask = _onlineSales.CountDocumentsAsync(
            Builders<OnlineSale>.Filter.Eq(s => s.Rating, 5) &
            Builders<OnlineSale>.Filter.Ne(s => s.Review, null) &
            Builders<OnlineSale>.Filter.Ne(s => s.Review, ""));

        // Average rating via aggregation
        var ratingPipeline = _onlineSales.Aggregate()
            .Match(Builders<OnlineSale>.Filter.Ne(s => s.Rating, null) &
                   Builders<OnlineSale>.Filter.Gt(s => s.Rating, 0))
            .Group(new MongoDB.Bson.BsonDocument
            {
                { "_id", MongoDB.Bson.BsonNull.Value },
                { "avg", new MongoDB.Bson.BsonDocument("$avg", "$rating") }
            })
            .ToListAsync();

        // Active outlets
        var outletsTask = _outlets.CountDocumentsAsync(
            Builders<Outlet>.Filter.Eq(o => o.IsActive, true) & Builders<Outlet>.Filter.Ne(o => o.IsDeleted, true));

        await Task.WhenAll(onlineOrdersTask, uniqueMenuTask, fiveStarTask, ratingPipeline, outletsTask);

        var ratingDocs = await ratingPipeline;
        var avgRating = ratingDocs.Count > 0 ? ratingDocs[0]["avg"].ToDouble() : 0;
        var uniqueMenuItems = await uniqueMenuTask;

        return new PublicStats
        {
            TotalOrders = await onlineOrdersTask,
            MenuItemCount = uniqueMenuItems.Count,
            OutletCount = (int)(await outletsTask),
            AverageRating = Math.Round(avgRating, 1),
            FiveStarReviewCount = await fiveStarTask,
            YearsServing = 1
        };
    }

    #endregion

    #region Notifications

    public async Task<List<string>> GetAdminUserIdsAsync()
    {
        var admins = await _users.Find(u => u.Role == "admin" && u.IsActive)
            .Project(u => u.Id!)
            .ToListAsync();
        return admins.Where(id => !string.IsNullOrEmpty(id)).ToList();
    }

    public async Task<List<string>> GetKitchenUserIdsAsync()
    {
        var kitchenRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "admin",
            "manager",
            "cook",
            "chef",
            "sous-chef",
            "kitchen"
        };

        var users = await _users.Find(u => u.IsActive)
            .Project(u => new { u.Id, u.Role, u.Roles })
            .ToListAsync();

        return users
            .Where(u => !string.IsNullOrWhiteSpace(u.Id)
                && Helpers.RoleHelper.HasAnyRole((u.Roles ?? new List<string>()).Append(u.Role ?? string.Empty), kitchenRoles))
            .Select(u => u.Id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public async Task CreateNotificationAsync(AppNotification notification)
    {
        await _notifications.InsertOneAsync(notification);
    }

    public async Task<List<AppNotification>> GetUserNotificationsAsync(string userId, int page = 1, int pageSize = 20)
    {
        return await _notifications
            .Find(n => n.UserId == userId)
            .SortByDescending(n => n.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync();
    }

    public async Task<long> GetUnreadNotificationCountAsync(string userId)
    {
        return await _notifications.CountDocumentsAsync(n => n.UserId == userId && !n.IsRead);
    }

    public async Task<long> GetTotalNotificationCountAsync(string userId)
    {
        return await _notifications.CountDocumentsAsync(n => n.UserId == userId);
    }

    public async Task<bool> MarkNotificationAsReadAsync(string notificationId, string userId)
    {
        var result = await _notifications.UpdateOneAsync(
            n => n.Id == notificationId && n.UserId == userId,
            Builders<AppNotification>.Update.Set(n => n.IsRead, true));
        return result.ModifiedCount > 0;
    }

    public async Task<long> MarkAllNotificationsAsReadAsync(string userId)
    {
        var result = await _notifications.UpdateManyAsync(
            n => n.UserId == userId && !n.IsRead,
            Builders<AppNotification>.Update.Set(n => n.IsRead, true));
        return result.ModifiedCount;
    }

    public async Task<bool> DeleteNotificationAsync(string notificationId, string userId)
    {
        var result = await _notifications.DeleteOneAsync(n => n.Id == notificationId && n.UserId == userId);
        return result.DeletedCount > 0;
    }

    public async Task<long> DeleteAllNotificationsAsync(string userId)
    {
        var result = await _notifications.DeleteManyAsync(n => n.UserId == userId);
        return result.DeletedCount;
    }

    public async Task<NotificationPreferences> GetNotificationPreferencesAsync(string userId)
    {
        var user = await _users.Find(u => u.Id == userId).FirstOrDefaultAsync();
        return user?.NotificationPreferences ?? new NotificationPreferences();
    }

    public async Task<bool> UpdateNotificationPreferencesAsync(string userId, NotificationPreferences preferences)
    {
        var result = await _users.UpdateOneAsync(
            u => u.Id == userId,
            Builders<User>.Update.Set(u => u.NotificationPreferences, preferences));
        return result.ModifiedCount > 0;
    }

    #endregion

    #region External Order Claims

    public async Task CreateExternalClaimAsync(ExternalOrderClaim claim)
    {
        await _externalClaims.InsertOneAsync(claim);
    }

    public async Task<ExternalOrderClaim?> GetExternalClaimByIdAsync(string id)
    {
        return await _externalClaims.Find(c => c.Id == id).FirstOrDefaultAsync();
    }

    public async Task<List<ExternalOrderClaim>> GetUserExternalClaimsAsync(string userId)
    {
        return await _externalClaims
            .Find(c => c.UserId == userId)
            .SortByDescending(c => c.CreatedAt)
            .ToListAsync();
    }

    public async Task<List<ExternalOrderClaim>> GetPendingExternalClaimsAsync()
    {
        return await _externalClaims
            .Find(c => c.Status == "pending")
            .SortBy(c => c.CreatedAt)
            .ToListAsync();
    }

    public async Task<List<ExternalOrderClaim>> GetAllExternalClaimsAsync(string? status = null, int page = 1, int pageSize = 20)
    {
        var filter = status != null
            ? Builders<ExternalOrderClaim>.Filter.Eq(c => c.Status, status)
            : Builders<ExternalOrderClaim>.Filter.Empty;

        return await _externalClaims
            .Find(filter)
            .SortByDescending(c => c.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync();
    }

    public async Task<long> CountExternalClaimsAsync(string? status = null)
    {
        var filter = status != null
            ? Builders<ExternalOrderClaim>.Filter.Eq(c => c.Status, status)
            : Builders<ExternalOrderClaim>.Filter.Empty;
        return await _externalClaims.CountDocumentsAsync(filter);
    }

    public async Task<bool> UpdateExternalClaimStatusAsync(string id, string status, string? adminNotes, string? reviewedBy, int? overridePoints = null)
    {
        var update = Builders<ExternalOrderClaim>.Update
            .Set(c => c.Status, status)
            .Set(c => c.AdminNotes, adminNotes)
            .Set(c => c.ReviewedBy, reviewedBy)
            .Set(c => c.ReviewedAt, GetIstNow())
            .Set(c => c.UpdatedAt, GetIstNow());

        if (overridePoints.HasValue)
            update = update.Set(c => c.CalculatedPoints, overridePoints.Value);

        var result = await _externalClaims.UpdateOneAsync(c => c.Id == id, update);
        return result.ModifiedCount > 0;
    }

    #endregion

    #region Customer Reviews

    public async Task<CustomerReview> CreateReviewAsync(CustomerReview review)
    {
        await _customerReviews.InsertOneAsync(review);
        return review;
    }

    public async Task<CustomerReview?> GetReviewByOrderIdAsync(string orderId)
    {
        return await _customerReviews.Find(r => r.OrderId == orderId).FirstOrDefaultAsync();
    }

    public async Task<List<CustomerReview>> GetReviewsByUserIdAsync(string userId)
    {
        return await _customerReviews.Find(r => r.UserId == userId)
            .SortByDescending(r => r.CreatedAt)
            .ToListAsync();
    }

    public async Task<List<CustomerReview>> GetAllReviewsAsync(string? outletId = null, int page = 1, int pageSize = 50)
    {
        var filter = outletId != null
            ? Builders<CustomerReview>.Filter.Eq(r => r.OutletId, outletId)
            : Builders<CustomerReview>.Filter.Empty;

        return await _customerReviews.Find(filter)
            .SortByDescending(r => r.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync();
    }

    public async Task<double> GetAverageRatingAsync(string? outletId = null)
    {
        var filter = outletId != null
            ? Builders<CustomerReview>.Filter.Eq(r => r.OutletId, outletId)
            : Builders<CustomerReview>.Filter.Empty;

        var reviews = await _customerReviews.Find(filter).ToListAsync();
        return reviews.Count > 0 ? reviews.Average(r => r.Rating) : 0;
    }

    #endregion
}
