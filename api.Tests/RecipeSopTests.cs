using System.Net;
using System.Text;
using System.Text.Json;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class RecipeSopTests
{
    private static AiRecipeSession Session() => new()
    {
        OutletId = "test-outlet", Status = "approved",
        Request = new() { CookingMethod = "Oven", MaxPrepMinutes = 20 },
        Recipe = new()
        {
            Name = "Chicken bites", PreparationMinutes = 15,
            Ingredients = [new() { Name = "Chicken", Quantity = 100.123456m, Unit = "gm" }],
            Steps = ["Preheat the oven.", "Cook until the centre reaches 74°C."]
        }
    };

    private static RecipeSopRequest Settings() => new()
    {
        MaxPrepMinutes = 20, CookingMethod = "Oven", OvenTemperatureCelsius = 200,
        OvenMode = "Convection", OvenPreheatMinutes = 5, OvenCookingMinutes = 10
    };

    private static RecipeSopTranslation Translation() => new()
    {
        RecipeNameBengali = "চিকেন বাইটস", CookingMethodBengali = "ওভেন",
        OvenModeBengali = "কনভেকশন", IngredientNamesBengali = ["চিকেন"],
        StepsBengali = ["ওভেন আগে গরম করুন।", "মাঝের অংশ 74°C হওয়া পর্যন্ত রান্না করুন।"]
    };

    private static (RecipeSopService Service, Mock<IAiRecipeStudioRepository> Store, Mock<IAiRecipeSopGenerator> Generator)
        Create(AiRecipeSession session, RecipeSopTranslation? translation = null)
    {
        var store = new Mock<IAiRecipeStudioRepository>();
        store.Setup(repo => repo.GetAsync(session.OutletId, session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        var generator = new Mock<IAiRecipeSopGenerator>();
        generator.SetupGet(item => item.Model).Returns("gpt-6.1-terra");
        generator.Setup(item => item.GenerateAsync(session.Recipe, It.IsAny<RecipeSopRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(translation ?? Translation());
        return (new(store.Object, generator.Object), store, generator);
    }

    [Fact]
    public async Task SavesBilingualSopWithExactSourceQuantitiesStepsAndBsonRoundtrip()
    {
        var session = Session();
        var (service, store, _) = Create(session);
        store.Setup(repo => repo.SaveSopAsync(session.OutletId, session.Id, It.IsAny<RecipeSopResponse>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, RecipeSopResponse, CancellationToken>((_, _, sop, _) =>
            {
                session.Sop = sop;
                session.Sop = BsonSerializer.Deserialize<AiRecipeSession>(session.ToBsonDocument()).Sop;
            }).Returns(Task.CompletedTask);
        var result = await service.GenerateAsync(session.OutletId, session.Id, Settings(), CancellationToken.None);
        Assert.Equal("gpt-6.1-terra", result.Model);
        Assert.Equal(100.123456m, result.Ingredients[0].Quantity);
        Assert.Equal("gm", result.Ingredients[0].Unit);
        Assert.Equal(session.Recipe.Steps, result.Steps.Select(step => step.English));
        Assert.Equal(Translation().StepsBengali, result.Steps.Select(step => step.Bengali));
        Assert.Equal(200, session.Sop!.Settings.OvenTemperatureCelsius);
        Assert.Equal(result.GeneratedAt, session.Sop.GeneratedAt);
        Assert.Equal("approved", session.Status);
        Assert.Equal(100.123456m, session.Recipe.Ingredients[0].Quantity);
        store.Verify(repo => repo.ApproveAsync(It.IsAny<AiRecipeSession>(), It.IsAny<MenuItemRecipe>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("missing-oven")]
    [InlineData("changed-max")]
    [InlineData("changed-method")]
    [InlineData("exceeds-time")]
    public async Task RejectsMissingOrChangedConstraintsBeforeCallingAi(string scenario)
    {
        var session = Session();
        var (service, store, generator) = Create(session);
        var settings = scenario switch
        {
            "missing-oven" => new RecipeSopRequest { MaxPrepMinutes = 20, CookingMethod = "Oven" },
            "changed-max" => Settings() with { MaxPrepMinutes = 21 },
            "changed-method" => Settings() with { CookingMethod = "Deep Fry" },
            _ => Settings() with { OvenCookingMinutes = 20 }
        };
        Assert.Equal(400, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.GenerateAsync(session.OutletId, session.Id, settings, CancellationToken.None))).StatusCode);
        generator.Verify(item => item.GenerateAsync(It.IsAny<AiRecipeContent>(), It.IsAny<RecipeSopRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        store.Verify(repo => repo.SaveSopAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RecipeSopResponse>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("changed-temperature")]
    [InlineData("missing-ingredient")]
    [InlineData("not-bengali")]
    [InlineData("invented-oven-number")]
    public async Task RejectsAlteredOrIncompleteTranslationWithoutSaving(string scenario)
    {
        var session = Session();
        var translated = scenario switch
        {
            "changed-temperature" => Translation() with { StepsBengali = ["ওভেন আগে গরম করুন।", "মাঝের অংশ 75°C হওয়া পর্যন্ত রান্না করুন।"] },
            "missing-ingredient" => Translation() with { IngredientNamesBengali = [] },
            "invented-oven-number" => Translation() with { OvenModeBengali = "কনভেকশন 180°C" },
            _ => Translation() with { RecipeNameBengali = "Chicken bites" }
        };
        var (service, store, _) = Create(session, translated);
        Assert.Equal(502, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.GenerateAsync(session.OutletId, session.Id, Settings(), CancellationToken.None))).StatusCode);
        store.Verify(repo => repo.SaveSopAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RecipeSopResponse>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task NonOvenRecipeNeedsNoOvenFieldsAndSavedReadsRemainOutletScoped()
    {
        var session = Session();
        session.Request = session.Request with { CookingMethod = "Grill" };
        session.Recipe.Steps[0] = "Prepare the grill.";
        var translated = Translation() with
        {
            CookingMethodBengali = "গ্রিল", OvenModeBengali = null,
            StepsBengali = ["গ্রিল প্রস্তুত করুন।", Translation().StepsBengali[1]]
        };
        var (service, store, generator) = Create(session, translated);
        store.Setup(repo => repo.SaveSopAsync(session.OutletId, session.Id, It.IsAny<RecipeSopResponse>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, RecipeSopResponse, CancellationToken>((_, _, sop, _) => session.Sop = sop).Returns(Task.CompletedTask);
        var result = await service.GenerateAsync(session.OutletId, session.Id,
            new() { MaxPrepMinutes = 20, CookingMethod = "Grill" }, CancellationToken.None);
        Assert.Null(result.Settings.OvenMode);
        Assert.Equal(result, await service.GetAsync(session.OutletId, session.Id, CancellationToken.None));
        Assert.Equal(404, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.GetAsync("other-outlet", session.Id, CancellationToken.None))).StatusCode);
        generator.Verify(item => item.GenerateAsync(It.IsAny<AiRecipeContent>(), It.IsAny<RecipeSopRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SopUsesTerraAndSharesCredentialsWithoutSendingPricesOrAuditData()
    {
        var json = JsonSerializer.Serialize(Translation(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var handler = new ResponseHandler(JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = "stop", message = new { content = json } } }
        }));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenAI:ApiKey"] = "test-key", ["OpenAI:RecipeModel"] = "gpt-6-luna"
        }).Build();
        var provider = new OpenAiRecipeGenerator(new HttpClient(handler), configuration);
        var result = await provider.GenerateAsync(Session().Recipe, Settings(), CancellationToken.None);
        Assert.Equal(Translation().RecipeNameBengali, result.RecipeNameBengali);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("gpt-6.1-terra", body.RootElement.GetProperty("model").GetString());
        var input = body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        Assert.Contains("200", input);
        Assert.DoesNotContain("test-key", input);
        Assert.DoesNotContain("outlet", input, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cost", input, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ResponseHandler(string json) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
