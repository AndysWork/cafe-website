using System.Net;
using System.Text.Json;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Attributes;
using Microsoft.Azure.WebJobs.Extensions.OpenApi.Core.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi.Models;

namespace Cafe.Api.Functions;

public sealed class AiRecipeStudioFunction(IAiRecipeStudioService studio, IRecipeSopService sops, AuthService auth,
    IOutletRepository outlets, ILogger<AiRecipeStudioFunction> logger)
{
    [Function("GetAiRecipeConfiguration")]
    [OpenApiOperation("GetAiRecipeConfiguration", ["AI Recipe Studio"], Summary = "Get Studio settings and Opex coverage")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeConfigurationResponse))]
    public Task<HttpResponseData> Configuration(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "ai-recipes/configuration")] HttpRequestData req, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => (await studio.ConfigurationAsync(outlet, ct)) with { SopModel = sops.Model });

    [Function("GenerateRecipeSop")]
    [OpenApiOperation("GenerateRecipeSop", ["AI Recipe Studio"], Summary = "Generate and save an English/Bengali SOP without changing the recipe")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(RecipeSopRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(RecipeSopResponse))]
    [OpenApiResponseWithoutBody(HttpStatusCode.BadRequest, Description = "Missing oven settings or changed source constraints")]
    [OpenApiResponseWithoutBody(HttpStatusCode.NotFound, Description = "Recipe not found in the selected outlet")]
    [OpenApiResponseWithoutBody(HttpStatusCode.BadGateway, Description = "Provider error or invalid Bengali translation")]
    public Task<HttpResponseData> GenerateSop(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "ai-recipes/{id}/sop")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => await sops.GenerateAsync(outlet, id, await ReadBody<RecipeSopRequest>(req, ct), ct));

    [Function("GetRecipeSop")]
    [OpenApiOperation("GetRecipeSop", ["AI Recipe Studio"], Summary = "Get the saved bilingual SOP for an outlet's Studio recipe")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(RecipeSopResponse))]
    [OpenApiResponseWithoutBody(HttpStatusCode.NotFound, Description = "Recipe or saved SOP not found in the selected outlet")]
    public Task<HttpResponseData> GetSop(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "ai-recipes/{id}/sop")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => await sops.GetAsync(outlet, id, ct));

    [Function("GenerateAiRecipe")]
    [OpenApiOperation("GenerateAiRecipe", ["AI Recipe Studio"], Summary = "Generate a recipe with model-estimated INR prices and nutrition")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(AiRecipeRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.Created, "application/json", typeof(AiRecipeSessionResponse))]
    public Task<HttpResponseData> Generate(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "ai-recipes/generate")] HttpRequestData req, CancellationToken ct) =>
        Run(req, ct, async (outlet, user) => AiRecipeSessionResponse.From(
            await studio.GenerateAsync(outlet, user, await ReadBody<AiRecipeRequest>(req, ct), ct)), true);

    [Function("ListAiRecipes")]
    [OpenApiOperation("ListAiRecipes", ["AI Recipe Studio"], Summary = "Get paged outlet generation history or saved recipes")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeSessionResponse[]))]
    public Task<HttpResponseData> List(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "ai-recipes")] HttpRequestData req, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) =>
        {
            var rawPage = req.Query["page"];
            var page = rawPage == null ? 1 : int.TryParse(rawPage, out var parsed) ? parsed :
                throw new RecipeStudioException(400, "Invalid history page.");
            if (req.Query["savedOnly"] is not (null or "true" or "false"))
                throw new RecipeStudioException(400, "savedOnly must be true or false.");
            var records = await studio.ListAsync(outlet, page, req.Query["savedOnly"] == "true", ct);
            return records.Select(AiRecipeSessionResponse.From).ToArray();
        });

    [Function("GetAiRecipe")]
    [OpenApiOperation("GetAiRecipe", ["AI Recipe Studio"], Summary = "Get one generated recipe in the selected outlet")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeSessionResponse))]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "ai-recipes/{id:length(24)}")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => AiRecipeSessionResponse.From(await studio.GetAsync(outlet, id, ct)));

    [Function("DeleteAiRecipe")]
    [OpenApiOperation("DeleteAiRecipe", ["AI Recipe Studio"], Summary = "Delete a Studio entry without deleting its saved Calculator recipe")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithoutBody(HttpStatusCode.NoContent, Description = "Studio entry deleted")]
    [OpenApiResponseWithoutBody(HttpStatusCode.BadRequest, Description = "Invalid Studio recipe ID")]
    [OpenApiResponseWithoutBody(HttpStatusCode.NotFound, Description = "Studio recipe not found in the selected outlet")]
    public Task<HttpResponseData> Delete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "ai-recipes/{id}")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => { await studio.DeleteAsync(outlet, id, ct); return new object(); }, noContent: true);

    [Function("SaveAiRecipeDraft")]
    [OpenApiOperation("SaveAiRecipeDraft", ["AI Recipe Studio"], Summary = "Save a generated recipe as a Studio draft")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeSessionResponse))]
    public Task<HttpResponseData> Draft(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "ai-recipes/{id}/draft")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => AiRecipeSessionResponse.From(await studio.SaveDraftAsync(outlet, id, ct)));

    [Function("GetAiRecipeForCalculator")]
    [OpenApiOperation("GetAiRecipeForCalculator", ["AI Recipe Studio"], Summary = "Load a priced recipe into the existing calculator without publishing")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(MenuItemRecipe))]
    public Task<HttpResponseData> Calculator(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "ai-recipes/{id}/calculator")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => await studio.CalculatorAsync(outlet, id, ct));

    [Function("SaveAiRecipeFromCalculator")]
    [OpenApiOperation("SaveAiRecipeFromCalculator", ["AI Recipe Studio"], Summary = "Save Calculator corrections to the same Studio recipe and Saved Recipes")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(MenuItemRecipe), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(MenuItemRecipe))]
    [OpenApiResponseWithoutBody(HttpStatusCode.BadRequest, Description = "Invalid recipe")]
    [OpenApiResponseWithoutBody(HttpStatusCode.NotFound, Description = "Studio entry not found in this outlet")]
    [OpenApiResponseWithoutBody(HttpStatusCode.Conflict, Description = "Recipe identity or name conflict")]
    public Task<HttpResponseData> SaveCalculator(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "ai-recipes/{id}/calculator")] HttpRequestData req,
        string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => await studio.SaveCalculatorAsync(outlet, id, await ReadBody<MenuItemRecipe>(req, ct), ct));

    [Function("RefreshAiRecipeNutrition")]
    [OpenApiOperation("RefreshAiRecipeNutrition", ["AI Recipe Studio"], Summary = "Explicitly regenerate estimated nutrition for the current saved recipe without changing costs or ingredients")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeSessionResponse))]
    [OpenApiResponseWithoutBody(HttpStatusCode.NotFound, Description = "Studio entry not found in this outlet")]
    [OpenApiResponseWithoutBody(HttpStatusCode.BadGateway, Description = "Invalid provider response")]
    public Task<HttpResponseData> RefreshNutrition(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "ai-recipes/{id}/nutrition")] HttpRequestData req,
        string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => AiRecipeSessionResponse.From(await studio.RefreshNutritionAsync(outlet, id, ct)));

    [Function("ApproveAiRecipe")]
    [OpenApiOperation("ApproveAiRecipe", ["AI Recipe Studio"], Summary = "Save a reviewed recipe; never publish a menu item or price")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(AiRecipeReviewRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeSessionResponse))]
    public Task<HttpResponseData> Approve(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "ai-recipes/{id}/approve")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => AiRecipeSessionResponse.From(await studio.ApproveAsync(outlet, id,
            (await ReadBody<AiRecipeReviewRequest>(req, ct)).ReviewConfirmed, ct)));

    [Function("SetAiRecipeMenuImage")]
    [OpenApiOperation("SetAiRecipeMenuImage", ["AI Recipe Studio"], Summary = "Attach an existing outlet menu photo to a Studio draft")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiRequestBody("application/json", typeof(AiRecipeImageRequest), Required = true)]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeSessionResponse))]
    public Task<HttpResponseData> MenuImage(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "ai-recipes/{id}/image")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) => AiRecipeSessionResponse.From(await studio.UseMenuImageAsync(outlet, id,
            (await ReadBody<AiRecipeImageRequest>(req, ct)).MenuItemId, ct)));

    [Function("UploadAiRecipeImage")]
    [OpenApiOperation("UploadAiRecipeImage", ["AI Recipe Studio"], Summary = "Upload a recipe photo, maximum 5 MB")]
    [OpenApiSecurity("Bearer", SecuritySchemeType.Http, Scheme = OpenApiSecuritySchemeType.Bearer, BearerFormat = "JWT")]
    [OpenApiResponseWithBody(HttpStatusCode.OK, "application/json", typeof(AiRecipeSessionResponse))]
    public Task<HttpResponseData> Upload(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "ai-recipes/{id}/image")] HttpRequestData req, string id, CancellationToken ct) =>
        Run(req, ct, async (outlet, _) =>
        {
            using var stream = await ReadLimited(req.Body, 5 * 1024 * 1024, ct);
            var fileName = req.Headers.TryGetValues("X-File-Name", out var names) ? Uri.UnescapeDataString(names.First()) : "recipe.jpg";
            var contentType = req.Headers.TryGetValues("Content-Type", out var types) ? types.First() : "";
            return AiRecipeSessionResponse.From(await studio.UploadImageAsync(outlet, id, stream, fileName, contentType, ct));
        });

    private async Task<HttpResponseData> Run(HttpRequestData req, CancellationToken ct,
        Func<string, string, Task<object>> action, bool created = false, bool noContent = false)
    {
        var (authorized, user, _, authError) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!authorized) return authError!;
        try
        {
            var outletId = OutletHelper.GetOutletIdFromRequest(req, auth);
            if (string.IsNullOrWhiteSpace(outletId) || !MongoDB.Bson.ObjectId.TryParse(outletId, out _))
                throw new RecipeStudioException(400, "Select a valid outlet to use AI Recipe Studio.");
            if (await outlets.GetOutletByIdAsync(outletId).WaitAsync(ct) == null)
                throw new RecipeStudioException(404, "Selected outlet not found.");
            var result = await action(outletId, user ?? "");
            if (noContent) return req.CreateResponse(HttpStatusCode.NoContent);
            var response = req.CreateResponse(created ? HttpStatusCode.Created : HttpStatusCode.OK);
            if (created && result is AiRecipeSessionResponse session)
                response.Headers.Add("Location", $"/api/ai-recipes/{session.Id}");
            await response.WriteAsJsonAsync(result, cancellationToken: ct);
            return response;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (RecipeStudioException ex)
        {
            logger.LogWarning(ex, "AI Recipe Studio request rejected: {Reason}", ex.Message);
            return await Error(req, (HttpStatusCode)ex.StatusCode, ex.Message, ct);
        }
        catch (JsonException)
        {
            logger.LogWarning("Invalid JSON in AI Recipe Studio request");
            return await Error(req, HttpStatusCode.BadRequest, "Invalid JSON request.", ct);
        }
        catch (Exception ex) when (ex is ArgumentException or ImageMagick.MagickCorruptImageErrorException or ImageMagick.MagickMissingDelegateErrorException or ImageMagick.MagickCoderErrorException)
        {
            logger.LogWarning(ex, "Invalid AI Recipe Studio image upload");
            return await Error(req, HttpStatusCode.BadRequest, "Upload a valid JPEG, PNG, WebP or GIF image up to 5 MB.", ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            logger.LogError(ex, "AI Recipe Studio provider unavailable");
            return await Error(req, HttpStatusCode.BadGateway, "AI provider is unavailable or timed out. Try again.", ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "AI Recipe Studio request failed");
            return await Error(req, HttpStatusCode.InternalServerError, "Unable to complete the Studio request. Try again.", ct);
        }
    }

    private static async Task<T> ReadBody<T>(HttpRequestData req, CancellationToken ct)
    {
        using var body = await ReadLimited(req.Body, 64 * 1024, ct);
        return await JsonSerializer.DeserializeAsync<T>(body,
            new JsonSerializerOptions(JsonSerializerDefaults.Web), ct) ?? throw new RecipeStudioException(400, "Request body is required.");
    }

    private static async Task<MemoryStream> ReadLimited(Stream input, int limit, CancellationToken ct)
    {
        var output = new MemoryStream();
        var buffer = new byte[8192];
        try
        {
            int count;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            {
                if (output.Length + count > limit) throw new RecipeStudioException(413, "Request body exceeds the size limit.");
                await output.WriteAsync(buffer.AsMemory(0, count), ct);
            }
            output.Position = 0;
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private static async Task<HttpResponseData> Error(HttpRequestData req, HttpStatusCode status, string message, CancellationToken ct)
    {
        var response = req.CreateResponse(status);
        await response.WriteAsJsonAsync(new { error = message }, cancellationToken: ct);
        return response;
    }
}
