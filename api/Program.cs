using Cafe.Api.Services;
using Cafe.Api.Helpers;
using Cafe.Api.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Azure.Functions.Worker;
using System.Text.Json;
using System.Text.Json.Serialization;
using MongoDB.Driver;
using OfficeOpenXml;
using Polly;
using Polly.Extensions.Http;
using Azure.Storage.Blobs;

// Set EPPlus license context once at startup (thread-safe)
ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

var host = new HostBuilder()
    .ConfigureFunctionsWebApplication(builder =>
    {
        // Add security middleware
        builder.UseMiddleware<SecurityHeadersMiddleware>();
        builder.UseMiddleware<InputSanitizationMiddleware>();
        builder.UseMiddleware<RateLimitingMiddleware>();
        builder.UseMiddleware<AuthorizationMiddleware>();
        builder.UseMiddleware<CsrfValidationMiddleware>();
        builder.UseMiddleware<RequestLoggingMiddleware>();
        builder.UseMiddleware<ApiVersionMiddleware>();
    })
    .ConfigureServices(s =>
    {
        // Application Insights for distributed tracing and telemetry
        s.AddApplicationInsightsTelemetryWorkerService();
        s.ConfigureFunctionsApplicationInsights();
        s.AddSingleton<MongoService>();
        s.AddSingleton(sp => sp.GetRequiredService<MongoService>().Client);
        s.AddSingleton(sp => sp.GetRequiredService<MongoService>().Database);
        
        // Register domain-specific repository interfaces (all backed by MongoService)
        s.AddSingleton<IMenuRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IUserRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IOrderRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IPhoneDeliveryOrderRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<ILoyaltyRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IOfferRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IFinanceRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IPricingRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IAiRecipeStudioRepository, AiRecipeStudioRepository>();
        s.AddSingleton<IAiRecipeStudioService, AiRecipeStudioService>();
        s.AddHttpClient<IAiRecipeGenerator, OpenAiRecipeGenerator>(client => client.Timeout = TimeSpan.FromSeconds(90));
        s.AddHttpClient<IAiInventoryNaming, OpenAiRecipeGenerator>(client => client.Timeout = TimeSpan.FromSeconds(90));
        s.AddSingleton<IRecipeSopService, RecipeSopService>();
        s.AddHttpClient<IAiRecipeSopGenerator, OpenAiRecipeGenerator>(client => client.Timeout = TimeSpan.FromSeconds(90));
        s.AddSingleton<IInventoryRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IHyperpurePurchaseService, HyperpurePurchaseService>();
        s.AddSingleton<IStaffRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IOutletRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IOperationsRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<ISubscriptionMealService, SubscriptionMealService>();
        s.AddSingleton<INotificationRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<IAnalyticsRepository>(sp => sp.GetRequiredService<MongoService>());
        s.AddSingleton<ICustomerJourneyService, CustomerJourneyService>();
        
        s.AddSingleton<FileUploadService>();
        s.AddSingleton<ZomatoSalesPayoutInsightService>();
        s.AddSingleton<OwnlySalesPayoutInsightService>();
        s.AddSingleton<SwiggySalesPayoutInsightService>();
        s.AddSingleton<AuthService>();
        s.AddSingleton<CsrfTokenManager>();
        s.AddSingleton<IManagerDashboardService, ManagerDashboardService>();
        s.AddSingleton<IEmailService, EmailService>();
        s.AddSingleton<IWhatsAppService, WhatsAppService>();
        s.AddSingleton<MarketPriceService>();
        s.AddSingleton<NotificationService>();
        s.AddSingleton<DeliveryRoutingService>();
        s.AddSingleton<IdempotencyService>();
        s.AddSingleton<WebPushService>();
        s.AddSingleton<KotRenderService>();
        s.AddSingleton<InvoiceRenderService>();
        s.AddSingleton<ThermalPrinterService>();
        s.AddSingleton<CafeTableRepository>();
        
        // Event sourcing and outbox services (FLAWs 15 & 17)
        s.AddSingleton<EventLogService>();
        s.AddSingleton<OutboxService>();
        
        // Azure Blob Storage for file/image uploads
        var blobConnectionString = Environment.GetEnvironmentVariable("Blob__ConnectionString");
        if (string.IsNullOrWhiteSpace(blobConnectionString))
        {
            var env = Environment.GetEnvironmentVariable("AZURE_FUNCTIONS_ENVIRONMENT")
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                ?? "Production";

            if (env.Equals("Development", StringComparison.OrdinalIgnoreCase))
            {
                blobConnectionString = "UseDevelopmentStorage=true";
            }
            else
            {
                throw new InvalidOperationException("Blob__ConnectionString must be configured in non-development environments.");
            }
        }
        s.AddSingleton(new BlobServiceClient(blobConnectionString));
        s.AddSingleton<BlobStorageService>();
        
        // Resilience policies for external HTTP calls
        var retryPolicy = HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(3, retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)));
        
        var circuitBreakerPolicy = HttpPolicyExtensions
            .HandleTransientHttpError()
            .CircuitBreakerAsync(5, TimeSpan.FromSeconds(30));
        
        // Named HTTP clients with Polly policies
        s.AddHttpClient("WhatsApp")
            .AddPolicyHandler(retryPolicy)
            .AddPolicyHandler(circuitBreakerPolicy);
        
        // Default client for other uses
        s.AddHttpClient();
        
        // Async initialization (replaces blocking .Wait() calls)
        s.AddHostedService<MongoInitializationService>();
        
        // In-memory caching for frequently accessed data
        s.AddMemoryCache();
        
        // Configure JSON serialization to use camelCase for Azure Functions Worker
        s.Configure<WorkerOptions>(options =>
        {
            var jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                PropertyNameCaseInsensitive = true
            };
            jsonOptions.Converters.Add(new JsonStringEnumConverter());
            
            options.Serializer = new Azure.Core.Serialization.JsonObjectSerializer(jsonOptions);
        });
    })
    .Build();

host.Run();
