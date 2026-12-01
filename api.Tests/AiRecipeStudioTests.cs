using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Storage.Blobs;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class AiRecipeStudioTests
{
    private static AiRecipeContent Content() => new()
    {
        Name = "Paneer bites", Description = "Grilled paneer bites.", DietaryType = "veg",
        YieldDescription = "100 g", PreparationMinutes = 15, Confidence = 80,
        Ingredients = [new() { Name = "Paneer", Quantity = 100, Unit = "gm", EstimatedUnitPrice = 0.4m }],
        Steps = ["Grill until cooked."], Allergens = ["Milk"],
        Nutrition = new() { Calories = 300, ProteinGrams = 20, CarbohydratesGrams = 5, FatGrams = 15 }
    };

    private static RecipeSettings Settings() => new()
    {
        CafeTargetMargin = 40, AggregatorTargetMargin = 20, AggregatorDeductionPercentage = 50, OpexThreshold = 20
    };

    private static Ingredient Paneer() => new()
    {
        Id = ObjectId.GenerateNewId().ToString(), Name = "Paneer", Category = "dairy", Unit = "kg", MarketPrice = 1000
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoredClassificationLoadsFromStudioAndCalculatorWithoutLosingSubcategory(bool hasSubcategory)
    {
        var request = new BsonDocument { { "Category", "Starters" }, { "Servings", 2 } };
        if (hasSubcategory) request.Add("SubCategory", "Paneer starters");
        var document = new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { "Request", request } };

        var session = BsonSerializer.Deserialize<AiRecipeSession>(document);
        Assert.Equal("Starters", session.Request.Category);
        Assert.Equal(hasSubcategory ? "Paneer starters" : null, session.Request.SubCategory);
        Assert.Equal(2, session.Request.Servings);

        var calculator = new MenuItemRecipe { MenuItemName = "Paneer bites", StudioSource = new() { Request = session.Request } };
        var restored = BsonSerializer.Deserialize<MenuItemRecipe>(calculator.ToBson());
        Assert.Equal(session.Request.SubCategory, restored.StudioSource!.Request.SubCategory);
        Assert.Equal("Starters", restored.StudioSource.Request.Category);
    }

    [Fact]
    public void ModelPricesProvideEditableCostsWithoutAnyLocalIngredientMapping()
    {
        var session = new AiRecipeSession { Recipe = Content(), Request = new() { Servings = 20 } };
        session.Estimate = RecipeStudioCosting.EstimateModel(session.Recipe, session.Request, [], Settings());
        Assert.Equal(40m, session.Estimate.IngredientCost);
        Assert.Equal(41.2m, session.Estimate.DirectCost);
        Assert.Equal(103m, session.Estimate.Channels[0].SellingPrice);
        Assert.Contains(session.Estimate.Warnings, warning => warning.Contains("not live quotes"));
        var calculator = AiRecipeStudioService.CalculatorRecipe(session);
        var line = calculator.Ingredients.Single();
        Assert.Equal("", line.IngredientId);
        Assert.Equal("model", line.PriceSource);
        Assert.Equal("gm", line.PriceUnit);
        Assert.Equal(0.4m, line.UnitPrice);
        Assert.Equal(100m, line.Quantity);
        Assert.False(line.NeedsPricing);
        Assert.False(session.Estimate.Lines.Single().InStock);
    }

    [Fact]
    public void ModelPricesMustBePresentAndNutritionRejectsInvalidMicronutrients()
    {
        var content = Content();
        Assert.True(OpenAiRecipeGenerator.IsValid(content, new()));
        Assert.Null(content.Nutrition.VitaminDMcg);
        content.Nutrition.SodiumMg = -1;
        Assert.False(OpenAiRecipeGenerator.IsValid(content, new()));
        content.Nutrition.SodiumMg = 40;
        content.Ingredients[0].EstimatedUnitPrice = null;
        Assert.False(OpenAiRecipeGenerator.IsValid(content, new()));
        Assert.Equal(502, Assert.Throws<RecipeStudioException>(() =>
            RecipeStudioCosting.EstimateModel(content, new(), [], Settings())).StatusCode);
        content.Ingredients[0].EstimatedUnitPrice = -1;
        Assert.False(OpenAiRecipeGenerator.IsValid(content, new()));
    }

    [Theory]
    [InlineData("price", false)]
    [InlineData("quantity", true)]
    [InlineData("mapping", true)]
    [InlineData("instructions", true)]
    [InlineData("decimal-instructions", true)]
    public async Task CalculatorSaveUpdatesTheSameStudioRecipeAndMarksOnlyChangedFoodOutdated(string edit, bool stale)
    {
        var session = new AiRecipeSession { OutletId = "outlet", Recipe = Content() };
        session.Estimate = RecipeStudioCosting.EstimateModel(session.Recipe, session.Request, [], Settings());
        var store = new Mock<IAiRecipeStudioRepository>();
        var pricing = new Mock<IPricingRepository>();
        var inventory = new Mock<IInventoryRepository>();
        var generator = new Mock<IAiRecipeGenerator>(MockBehavior.Strict);
        MenuItemRecipe? persisted = null;
        store.Setup(repo => repo.GetAsync("outlet", session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => session);
        store.Setup(repo => repo.ListAsync("outlet", 1, true, It.IsAny<CancellationToken>())).ReturnsAsync(() => [session]);
        pricing.Setup(repo => repo.GetRecipeSettingsAsync()).ReturnsAsync(Settings());
        pricing.Setup(repo => repo.GetRecipeByIdAsync(session.Id)).ReturnsAsync(() => persisted);
        inventory.Setup(repo => repo.GetActiveInventoryAsync("outlet", null, null)).ReturnsAsync([]);
        store.Setup(repo => repo.SaveCalculatorAsync(It.IsAny<AiRecipeSession>(), It.IsAny<MenuItemRecipe>(), It.IsAny<CancellationToken>()))
            .Callback<AiRecipeSession, MenuItemRecipe, CancellationToken>((updated, recipe, _) =>
            {
                session = updated;
                session.RecipeId = recipe.Id;
                session.Status = "approved";
                persisted = recipe;
            }).Returns(Task.CompletedTask);
        var service = StudioService(store, pricing, inventory, generator);
        var recipe = await service.CalculatorAsync("outlet", session.Id, CancellationToken.None);
        switch (edit)
        {
            case "price": recipe.Ingredients[0].UnitPrice = 0.6m; recipe.Ingredients[0].PriceSource = "manual"; break;
            case "quantity": recipe.Ingredients[0].Quantity = 150; break;
            case "mapping": recipe.Ingredients[0].IngredientName = "Tofu"; recipe.Ingredients[0].IngredientId = "tofu"; break;
            case "instructions": recipe.Instructions = "Steam until cooked."; break;
            case "decimal-instructions": recipe.Instructions = "1.5 gm salt goes in first.\n \nGrill."; break;
        }
        var saved = await service.SaveCalculatorAsync("outlet", session.Id, recipe, CancellationToken.None);
        Assert.Equal(session.Id, saved.Id);
        Assert.Equal(stale, session.NutritionStale);
        Assert.Equal(stale, session.SopStale);
        Assert.Equal(stale, saved.StudioSource!.NutritionStale);
        Assert.Equal(recipe.Ingredients[0].Quantity, session.Recipe.Ingredients[0].Quantity);
        Assert.Equal(recipe.Ingredients[0].IngredientName, session.Recipe.Ingredients[0].Name);
        Assert.Equal(300, session.Recipe.Nutrition.Calories);
        if (edit == "decimal-instructions")
            Assert.Equal(new[] { "1.5 gm salt goes in first.", "Grill." }, session.Recipe.Steps);
        Assert.Equal(recipe.Ingredients[0].UnitPrice * recipe.Ingredients[0].Quantity, session.Estimate.IngredientCost);
        Assert.Equal(session.Id, (await service.ListAsync("outlet", 1, true, CancellationToken.None)).Single().RecipeId);
        Assert.Same(saved, await service.CalculatorAsync("outlet", session.Id, CancellationToken.None));
        await service.SaveCalculatorAsync("outlet", session.Id, saved, CancellationToken.None);
        Assert.Equal(session.Id, persisted!.Id);
        Assert.Equal(stale, session.NutritionStale);
        generator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CalculatorSaveRejectsIdentityAndOutletMismatchesAndPropagatesWriteFailures()
    {
        var session = new AiRecipeSession { OutletId = "outlet", Recipe = Content() };
        session.Estimate = RecipeStudioCosting.EstimateModel(session.Recipe, session.Request, [], Settings());
        var store = new Mock<IAiRecipeStudioRepository>();
        var pricing = new Mock<IPricingRepository>();
        var inventory = new Mock<IInventoryRepository>();
        store.Setup(repo => repo.GetAsync("outlet", session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        pricing.Setup(repo => repo.GetRecipeSettingsAsync()).ReturnsAsync(Settings());
        inventory.Setup(repo => repo.GetActiveInventoryAsync("outlet", null, null)).ReturnsAsync([]);
        var service = StudioService(store, pricing, inventory);
        var recipe = AiRecipeStudioService.CalculatorRecipe(session);
        recipe.OutletId = "other";
        Assert.Equal(409, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.SaveCalculatorAsync("outlet", session.Id, recipe, CancellationToken.None))).StatusCode);
        recipe.OutletId = "outlet";
        recipe.Id = ObjectId.GenerateNewId().ToString();
        Assert.Equal(409, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.SaveCalculatorAsync("outlet", session.Id, recipe, CancellationToken.None))).StatusCode);
        recipe.Id = null;
        recipe.Nutrition!.IronMg = -1;
        Assert.Equal(400, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.SaveCalculatorAsync("outlet", session.Id, recipe, CancellationToken.None))).StatusCode);
        recipe.Nutrition.IronMg = null;
        store.Setup(repo => repo.SaveCalculatorAsync(It.IsAny<AiRecipeSession>(), It.IsAny<MenuItemRecipe>(),
            It.IsAny<CancellationToken>())).ThrowsAsync(new RecipeStudioException(503, "Studio synchronization failed."));
        Assert.Equal(503, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.SaveCalculatorAsync("outlet", session.Id, recipe, CancellationToken.None))).StatusCode);
    }

    [Fact]
    public async Task ExplicitNutritionRegenerationUsesCorrectedIngredientsAndKeepsPricesAndSopOutdated()
    {
        var session = new AiRecipeSession { OutletId = "outlet", Recipe = Content(), NutritionStale = true, SopStale = true };
        session.Recipe.Ingredients[0].Quantity = 150;
        session.Estimate = RecipeStudioCosting.EstimateModel(session.Recipe, session.Request, [], Settings());
        var costs = session.Estimate;
        var store = new Mock<IAiRecipeStudioRepository>();
        var pricing = new Mock<IPricingRepository>();
        var generator = new Mock<IAiRecipeGenerator>();
        store.Setup(repo => repo.GetAsync("outlet", session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        pricing.Setup(repo => repo.GetRecipeSettingsAsync()).ReturnsAsync(Settings());
        generator.Setup(item => item.GenerateNutritionAsync(It.Is<AiRecipeContent>(content => content.Ingredients[0].Quantity == 150),
            It.IsAny<CancellationToken>())).ReturnsAsync(new RecipeNutrition
            { Calories = 450, ProteinGrams = 30, CarbohydratesGrams = 8, FatGrams = 23, SodiumMg = 70, CalciumMg = 200 });
        store.Setup(repo => repo.SaveNutritionAsync(session, It.IsAny<CancellationToken>()))
            .Callback(() => session.NutritionStale = false).Returns(Task.CompletedTask);
        var result = await StudioService(store, pricing, generator: generator)
            .RefreshNutritionAsync("outlet", session.Id, CancellationToken.None);
        Assert.False(result.NutritionStale);
        Assert.True(result.SopStale);
        Assert.Equal(450, result.Recipe.Nutrition.Calories);
        Assert.Equal(200, result.Recipe.Nutrition.CalciumMg);
        Assert.Null(result.Recipe.Nutrition.VitaminB12Mcg);
        Assert.Same(costs, result.Estimate);
        Assert.Equal(0.4m, result.Recipe.Ingredients[0].EstimatedUnitPrice);
        Assert.Equal(150, result.Recipe.Ingredients[0].Quantity);
        generator.Verify(item => item.GenerateAsync(It.IsAny<AiRecipeRequest>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InterruptedStudioWriteIsExplicitAndRetryUsesTheSameCalculatorIdentity()
    {
        var outletId = ObjectId.GenerateNewId().ToString();
        var records = new Mock<IMongoCollection<AiRecipeSession>>();
        var recipes = new Mock<IMongoCollection<MenuItemRecipe>>();
        var database = new Mock<IMongoDatabase>();
        database.Setup(db => db.GetCollection<AiRecipeSession>("AiRecipeSessions", null)).Returns(records.Object);
        database.Setup(db => db.GetCollection<MenuItemRecipe>("Recipes", null)).Returns(recipes.Object);
        recipes.Setup(collection => collection.FindAsync(It.IsAny<FilterDefinition<MenuItemRecipe>>(),
            It.IsAny<FindOptions<MenuItemRecipe, BsonDocument>>(), It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            {
                var cursor = new Mock<IAsyncCursor<BsonDocument>>();
                cursor.SetupGet(value => value.Current).Returns([]);
                cursor.Setup(value => value.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
                return cursor.Object;
            });
        var writes = new List<string>();
        recipes.Setup(collection => collection.ReplaceOneAsync(It.IsAny<FilterDefinition<MenuItemRecipe>>(),
            It.IsAny<MenuItemRecipe>(), It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<MenuItemRecipe>, MenuItemRecipe, ReplaceOptions, CancellationToken>((filter, recipe, options, _) =>
            {
                Assert.True(options.IsUpsert);
                var registry = BsonSerializer.SerializerRegistry;
                var document = filter.Render(new RenderArgs<MenuItemRecipe>(registry.GetSerializer<MenuItemRecipe>(), registry));
                Assert.Equal(ObjectId.Parse(outletId), document["outletId"].AsObjectId);
                Assert.Equal(ObjectId.Parse(recipe.Id), document["_id"].AsObjectId);
                writes.Add(recipe.Id!);
            }).ReturnsAsync(new ReplaceOneResult.Acknowledged(1, 1, null));
        records.SetupSequence(collection => collection.UpdateOneAsync(It.IsAny<FilterDefinition<AiRecipeSession>>(),
            It.IsAny<UpdateDefinition<AiRecipeSession>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new MongoException("Write interrupted"))
            .ReturnsAsync(new UpdateResult.Acknowledged(1, 1, null));
        var repository = new AiRecipeStudioRepository(database.Object);
        var session = new AiRecipeSession { OutletId = outletId, Recipe = Content() };
        var recipe = AiRecipeStudioService.CalculatorRecipe(session);
        var failure = await Assert.ThrowsAsync<RecipeStudioException>(() => repository.SaveCalculatorAsync(session, recipe, CancellationToken.None));
        Assert.Equal(503, failure.StatusCode);
        Assert.Contains("Calculator recipe was saved", failure.Message);
        Assert.IsType<MongoException>(failure.InnerException);
        await repository.SaveCalculatorAsync(session, recipe, CancellationToken.None);
        Assert.Equal(new[] { session.Id, session.Id }, writes);
        Assert.Equal(session.Id, session.RecipeId);
        Assert.Equal("approved", session.Status);
    }

    [Fact]
    public async Task NutritionProviderReceivesOnlyCurrentFoodAndPreservesUnknownMicronutrients()
    {
        var nutrition = new RecipeNutrition { Calories = 300, ProteinGrams = 20, CarbohydratesGrams = 5, FatGrams = 15, CalciumMg = 200 };
        var handler = new ResponseHandler(JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = "stop", message = new
            { content = JsonSerializer.Serialize(nutrition, new JsonSerializerOptions(JsonSerializerDefaults.Web)) } } }
        }));
        var generator = new OpenAiRecipeGenerator(new HttpClient(handler), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenAI:ApiKey"] = "not-a-real-key" }).Build());
        var content = Content();
        content.Ingredients[0].EstimatedUnitPrice = 12345;
        var result = await generator.GenerateNutritionAsync(content, CancellationToken.None);
        Assert.Equal(200, result.CalciumMg);
        Assert.Null(result.VitaminDMcg);
        Assert.Contains("Paneer", handler.Body);
        Assert.DoesNotContain("estimatedUnitPrice", handler.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("12345", handler.Body);
    }

    [Theory]
    [InlineData("length", null, "output token limit")]
    [InlineData("content_filter", null, "declined")]
    [InlineData("stop", "Request refused.", "declined")]
    [InlineData("tool_calls", null, "unexpected completion status")]
    public async Task IncompleteNutritionExplainsTheProviderFailureAndPreservesSavedEstimates(
        string finishReason, string? refusal, string expectedMessage)
    {
        var handler = new ResponseHandler(JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = finishReason, message = new { content = "", refusal } } }
        }));
        var generator = new OpenAiRecipeGenerator(new HttpClient(handler), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenAI:ApiKey"] = "not-a-real-key" }).Build());
        var session = new AiRecipeSession { OutletId = "outlet", Recipe = Content(), NutritionStale = true };
        var savedNutrition = session.Recipe.Nutrition;
        var store = new Mock<IAiRecipeStudioRepository>();
        store.Setup(repo => repo.GetAsync("outlet", session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        var service = new AiRecipeStudioService(generator, store.Object, Mock.Of<IPricingRepository>(),
            Mock.Of<IInventoryRepository>(), Mock.Of<IMenuRepository>(),
            new BlobStorageService(new BlobServiceClient("UseDevelopmentStorage=true"), NullLogger<BlobStorageService>.Instance));

        var error = await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.RefreshNutritionAsync("outlet", session.Id, CancellationToken.None));

        Assert.Equal(502, error.StatusCode);
        Assert.Contains(expectedMessage, error.Message);
        Assert.Same(savedNutrition, session.Recipe.Nutrition);
        Assert.True(session.NutritionStale);
        store.Verify(repo => repo.SaveNutritionAsync(It.IsAny<AiRecipeSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static AiRecipeStudioService StudioService(Mock<IAiRecipeStudioRepository> store,
        Mock<IPricingRepository> pricing, Mock<IInventoryRepository>? inventory = null, Mock<IAiRecipeGenerator>? generator = null) =>
        new(generator?.Object ?? Mock.Of<IAiRecipeGenerator>(), store.Object, pricing.Object,
            inventory?.Object ?? Mock.Of<IInventoryRepository>(), Mock.Of<IMenuRepository>(),
            new BlobStorageService(new BlobServiceClient("UseDevelopmentStorage=true"), NullLogger<BlobStorageService>.Instance));

    [Fact]
    public void UsesLocalUnitsAndPayoutMarginsIncludingExplicitDirectCosts()
    {
        var ingredient = Paneer();
        var estimate = RecipeStudioCosting.Estimate(Content(), new()
        {
            Concept = "Paneer bites", PackagingCost = 10, FuelCost = 2, OtherDirectCost = 3
        }, [ingredient], [new Inventory
        {
            IngredientId = ingredient.Id, IngredientName = ingredient.Name, Unit = "kg",
            CurrentStock = 1, CostPerUnit = 1000
        }], Settings());
        Assert.Equal(100, estimate.IngredientCost);
        Assert.Equal(118, estimate.DirectCost);
        Assert.Equal(177, estimate.TotalCost);
        Assert.True(estimate.Lines.Single().InStock);
        Assert.Equal(295, estimate.Channels[0].SellingPrice);
        Assert.Equal(59, estimate.Channels[0].OpexContribution);
        var aggregator = estimate.Channels[1];
        Assert.Equal(393.34m, aggregator.SellingPrice);
        Assert.Equal(196.67m, aggregator.NetPayout);
        Assert.Equal(39.33m, aggregator.OpexContribution);
        Assert.Equal(39.34m, aggregator.Profit);
        Assert.Equal(20, aggregator.Margin);
    }

    [Fact]
    public void PieceWeightCannotBeInventedAndUnknownPricesAreNotZero()
    {
        var content = Content();
        content.Ingredients = [new() { Name = "Maggi", Quantity = 0.1m, Unit = "kg" }];
        var estimate = RecipeStudioCosting.Estimate(content, new(), [new Ingredient
        {
            Id = ObjectId.GenerateNewId().ToString(), Name = "Maggi", Category = "grains", Unit = "pc", MarketPrice = 13
        }], [], Settings());
        Assert.Null(estimate.IngredientCost);
        Assert.Null(estimate.TotalCost);
        Assert.Null(estimate.Channels[0].SellingPrice);
        Assert.Contains("Cannot convert", estimate.Lines[0].Warning);
        content.Ingredients[0].Name = "Unknown ingredient";
        estimate = RecipeStudioCosting.Estimate(content, new(), [], [], Settings());
        Assert.Null(estimate.Lines[0].Cost);
        Assert.Contains("No local price", estimate.Lines[0].Warning);
    }

    [Fact]
    public void ExplicitZeroPriceAndRequestedBatchStockAreRespected()
    {
        var ingredient = Paneer();
        var result = RecipeStudioCosting.Estimate(Content(), new() { Servings = 20 }, [ingredient],
            [new Inventory { IngredientId = ingredient.Id, IngredientName = "Paneer", Unit = "kg", CurrentStock = 1, CostPerUnit = 0 }],
            Settings());
        Assert.Equal(0, result.IngredientCost);
        Assert.False(result.Lines[0].InStock);
    }

    [Fact]
    public void ZeroAndMissingContributionSettingsAreNotInterchangeable()
    {
        var settings = Settings();
        settings.OpexThreshold = 0;
        var result = RecipeStudioCosting.Estimate(Content(), new(), [Paneer()], [], settings);
        Assert.Equal(0, result.Channels[0].OpexContribution);
        Assert.Equal(171.67m, result.Channels[0].SellingPrice);
        settings.OpexThreshold = null;
        RecipeStudioCosting.ApplyPricing(result, new(), settings);
        Assert.Null(result.Channels[0].SellingPrice);
        Assert.Null(result.Channels[0].OpexContribution);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void InvalidMarginContributionTotalsCannotProduceRecommendations()
    {
        var settings = Settings();
        settings.OpexThreshold = 60;
        var result = RecipeStudioCosting.Estimate(Content(), new(), [Paneer()], [], settings);
        Assert.Null(result.Channels[0].SellingPrice);
        Assert.NotNull(result.Channels[1].SellingPrice);
        Assert.Contains("less than 100%", result.Warnings.Single());
        settings.OpexThreshold = 100;
        RecipeStudioCosting.ApplyPricing(result, new(), settings);
        Assert.All(result.Channels, channel => Assert.Null(channel.SellingPrice));
    }

    [Fact]
    public void RejectsContradictoryDietAndIncompleteAiOutput()
    {
        Assert.Equal(400, Assert.Throws<RecipeStudioException>(() => AiRecipeStudioService.Validate(new()
        {
            MenuItemId = ObjectId.GenerateNewId().ToString(), Concept = "Paneer",
            DietaryTags = ["Vegetarian", "Non-Vegetarian"]
        })).StatusCode);
        var content = Content();
        Assert.False(OpenAiRecipeGenerator.IsValid(content, new() { MaxPrepMinutes = 10 }));
        content.Nutrition.Calories = null;
        Assert.False(OpenAiRecipeGenerator.IsValid(content, new()));
    }

    [Fact]
    public void AllowsMenuClassificationWithoutCuisineAndRejectsOversizedSubcategories()
    {
        var request = new AiRecipeRequest
        {
            MenuItemId = ObjectId.GenerateNewId().ToString(), Category = "Bowls",
            SubCategory = "Chicken bowls", Cuisine = ""
        };
        AiRecipeStudioService.Validate(request);
        AiRecipeStudioService.Validate(request with { SubCategory = null });
        Assert.Equal(400, Assert.Throws<RecipeStudioException>(() =>
            AiRecipeStudioService.Validate(request with { SubCategory = new string('a', 81) })).StatusCode);
    }

    [Fact]
    public async Task SendsOnlyCulinaryInputsToOpenAiAndValidatesItsResponse()
    {
        var handler = new ResponseHandler(JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = "stop", message = new
            {
                content = JsonSerializer.Serialize(Content(), new JsonSerializerOptions(JsonSerializerDefaults.Web))
            } } }
        }));
        var generator = new OpenAiRecipeGenerator(new HttpClient(handler), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenAI:ApiKey"] = "not-a-real-key" }).Build());
        var result = await generator.GenerateAsync(new()
        {
            MenuItemId = "selected-menu-id", MenuItemName = "Paneer bites", Concept = "",
            Category = "Starters", SubCategory = "Paneer starters", PackagingCost = 12345, CafeTargetMargin = 35
        }, ["Paneer"], CancellationToken.None);
        Assert.Equal("Paneer bites", result.Name);
        Assert.Contains("availableIngredientNames", handler.Body);
        Assert.Contains("menuItemName", handler.Body);
        Assert.Contains("subCategory", handler.Body);
        Assert.Contains("Paneer starters", handler.Body);
        Assert.DoesNotContain("selected-menu-id", handler.Body);
        Assert.DoesNotContain("12345", handler.Body);
        Assert.DoesNotContain("cafeTargetMargin", handler.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GenerationRequiresOutletMenuItemAndUsesItsTrustedNameAndIdentity()
    {
        var outlet = ObjectId.GenerateNewId().ToString();
        var id = ObjectId.GenerateNewId().ToString();
        var menu = new Mock<IMenuRepository>();
        menu.Setup(repo => repo.GetMenuAsync(outlet, null, null)).ReturnsAsync([
            new CafeMenuItem { Id = id, Name = "Paneer bites", ImageUrl = "https://example.invalid/menu.webp" }
        ]);
        var pricing = new Mock<IPricingRepository>();
        pricing.Setup(repo => repo.GetIngredientsAsync(outlet)).ReturnsAsync([Paneer()]);
        pricing.Setup(repo => repo.GetRecipeSettingsAsync()).ReturnsAsync(Settings());
        var inventory = new Mock<IInventoryRepository>();
        inventory.Setup(repo => repo.GetActiveInventoryAsync(outlet, null, null)).ReturnsAsync([]);
        var generator = new Mock<IAiRecipeGenerator>();
        generator.SetupGet(item => item.IsConfigured).Returns(true);
        generator.SetupGet(item => item.Model).Returns("test");
        generator.Setup(item => item.GenerateAsync(It.IsAny<AiRecipeRequest>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            {
                var content = Content();
                content.Name = "AI invented another name";
                return content;
            });
        var store = new Mock<IAiRecipeStudioRepository>();
        store.Setup(repo => repo.InsertAsync(It.IsAny<AiRecipeSession>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var service = new AiRecipeStudioService(generator.Object, store.Object, pricing.Object, inventory.Object,
            menu.Object, new BlobStorageService(new BlobServiceClient("UseDevelopmentStorage=true"),
                NullLogger<BlobStorageService>.Instance));

        var session = await service.GenerateAsync(outlet, "user", new()
        {
            MenuItemId = id, MenuItemName = "Untrusted name", Concept = " "
        }, CancellationToken.None);
        Assert.Equal("Paneer bites", session.Recipe.Name);
        Assert.Equal("Paneer bites", session.Request.MenuItemName);
        Assert.Equal("", session.Request.Concept);
        Assert.Equal("https://example.invalid/menu.webp", session.ImageUrl);
        var recipe = AiRecipeStudioService.CalculatorRecipe(session);
        Assert.Equal(id, recipe.MenuItemId);
        Assert.Equal(id, BsonSerializer.Deserialize<MenuItemRecipe>(recipe.ToBsonDocument()).MenuItemId);
        generator.Verify(item => item.GenerateAsync(It.Is<AiRecipeRequest>(request =>
            request.MenuItemId == id && request.MenuItemName == "Paneer bites" && request.Concept == ""),
            It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Once);

        Assert.Equal(400, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.GenerateAsync(outlet, "user", new(), CancellationToken.None))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.GenerateAsync(outlet, "user", new() { MenuItemId = ObjectId.GenerateNewId().ToString() }, CancellationToken.None))).StatusCode);
        generator.Verify(item => item.GenerateAsync(It.IsAny<AiRecipeRequest>(), It.IsAny<IReadOnlyList<string>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnconfiguredAiIsAnExplicitErrorNotADemoRecipe()
    {
        var handler = new ResponseHandler("{}");
        var generator = new OpenAiRecipeGenerator(new HttpClient(handler), new ConfigurationBuilder().Build());
        Assert.Equal(503, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            generator.GenerateAsync(new(), [], CancellationToken.None))).StatusCode);
        Assert.Null(handler.Body);
    }

    [Fact]
    public void CalculatorHandoffPreservesCostsImagesAndPerServingQuantities()
    {
        var ingredient = Paneer();
        var session = new AiRecipeSession
        {
            OutletId = ObjectId.GenerateNewId().ToString(), Recipe = Content(), Request = new() { PackagingCost = 10 },
            ImageUrl = "https://example.invalid/recipe.webp"
        };
        session.Estimate = RecipeStudioCosting.Estimate(session.Recipe, session.Request, [ingredient], [], Settings());
        var recipe = AiRecipeStudioService.CalculatorRecipe(session);
        Assert.Null(recipe.Id);
        Assert.Null(recipe.MenuItemId);
        Assert.Equal(100, recipe.Ingredients[0].Quantity);
        Assert.Equal("kg", recipe.Ingredients[0].PriceUnit);
        Assert.Equal(10, recipe.StudioDirectCosts!.PackagingCost);
        Assert.Equal(session.Model, recipe.StudioSource!.Model);
        Assert.Equal(session.Recipe.Allergens, recipe.StudioSource.Recipe.Allergens);
        Assert.Equal(session.Request.Servings, recipe.StudioSource.Request.Servings);
        var roundtrip = BsonSerializer.Deserialize<MenuItemRecipe>(recipe.ToBsonDocument());
        Assert.Equal(recipe.ImageUrl, roundtrip.ImageUrl);
        Assert.Equal(10, roundtrip.StudioDirectCosts!.PackagingCost);
        Assert.Equal(session.Recipe.Steps, roundtrip.StudioSource!.Recipe.Steps);
    }

    [Fact]
    public async Task ApprovalIsScopedReviewRequiredAndDoesNotPublishMenuPrices()
    {
        var outletId = ObjectId.GenerateNewId().ToString();
        var store = new Mock<IAiRecipeStudioRepository>();
        var menu = new Mock<IMenuRepository>(MockBehavior.Strict);
        var pricing = new Mock<IPricingRepository>(MockBehavior.Strict);
        var ingredient = Paneer();
        var session = new AiRecipeSession { OutletId = outletId, Recipe = Content() };
        session.Recipe.Ingredients.Add(new() { Name = "Unlinked oil", Quantity = 5, Unit = "ml" });
        session.Estimate = RecipeStudioCosting.Estimate(session.Recipe, session.Request, [ingredient], [], Settings());
        pricing.Setup(repo => repo.GetRecipeSettingsAsync()).ReturnsAsync(Settings());
        store.Setup(repo => repo.GetAsync(outletId, session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        store.Setup(repo => repo.ApproveAsync(session, It.IsAny<MenuItemRecipe>(), It.IsAny<CancellationToken>()))
            .Callback<AiRecipeSession, MenuItemRecipe, CancellationToken>((record, recipe, _) =>
            {
                Assert.Null(recipe.MenuItemId);
                Assert.Equal(outletId, recipe.OutletId);
                Assert.Equal(2, recipe.Ingredients.Count);
                var unresolved = recipe.Ingredients[1];
                Assert.Equal("Unlinked oil", unresolved.IngredientName);
                Assert.Equal(5, unresolved.Quantity);
                Assert.True(unresolved.NeedsPricing);
                Assert.Null(unresolved.UnitPrice);
                Assert.Null(unresolved.TotalCost);
                Assert.Equal("Unlinked oil", BsonSerializer.Deserialize<MenuItemRecipe>(recipe.ToBsonDocument())
                    .StudioSource!.Recipe.Ingredients[1].Name);
                record.Status = "approved";
                record.RecipeId = record.Id;
            }).Returns(Task.CompletedTask);
        var service = new AiRecipeStudioService(Mock.Of<IAiRecipeGenerator>(), store.Object, pricing.Object,
            Mock.Of<IInventoryRepository>(), menu.Object,
            new BlobStorageService(new BlobServiceClient("UseDevelopmentStorage=true"), NullLogger<BlobStorageService>.Instance));
        Assert.Equal(400, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.ApproveAsync(outletId, session.Id, false, CancellationToken.None))).StatusCode);
        var approved = await service.ApproveAsync(outletId, session.Id, true, CancellationToken.None);
        Assert.Equal("approved", approved.Status);
        await service.ApproveAsync(outletId, session.Id, true, CancellationToken.None);
        store.Verify(repo => repo.ApproveAsync(session, It.IsAny<MenuItemRecipe>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(404, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.GetAsync("other-outlet", session.Id, CancellationToken.None))).StatusCode);
        menu.VerifyNoOtherCalls();
        pricing.Verify(repo => repo.GetRecipeSettingsAsync(), Times.AtLeastOnce);
        pricing.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CalculatorReopensTheSavedApprovedRecipeWithoutOverwritingEdits()
    {
        var session = new AiRecipeSession { OutletId = "outlet", RecipeId = ObjectId.GenerateNewId().ToString(), Status = "approved" };
        var saved = new MenuItemRecipe { Id = session.RecipeId, OutletId = "outlet", MenuItemName = "Edited recipe", Instructions = "Updated steps." };
        var store = new Mock<IAiRecipeStudioRepository>();
        var pricing = new Mock<IPricingRepository>();
        store.Setup(repo => repo.GetAsync("outlet", session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        pricing.Setup(repo => repo.GetRecipeSettingsAsync()).ReturnsAsync(Settings());
        pricing.Setup(repo => repo.GetRecipeByIdAsync(saved.Id!)).ReturnsAsync(saved);
        var service = new AiRecipeStudioService(Mock.Of<IAiRecipeGenerator>(), store.Object, pricing.Object,
            Mock.Of<IInventoryRepository>(), Mock.Of<IMenuRepository>(),
            new BlobStorageService(new BlobServiceClient("UseDevelopmentStorage=true"), NullLogger<BlobStorageService>.Instance));
        Assert.Same(saved, await service.CalculatorAsync("outlet", session.Id, CancellationToken.None));
        saved.OutletId = "different-outlet";
        Assert.Equal(404, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.CalculatorAsync("outlet", session.Id, CancellationToken.None))).StatusCode);
    }

    [Fact]
    public async Task DeleteIsOutletScopedAndDoesNotDeleteTheCalculatorRecipe()
    {
        var id = ObjectId.GenerateNewId().ToString();
        var store = new Mock<IAiRecipeStudioRepository>(MockBehavior.Strict);
        var pricing = new Mock<IPricingRepository>(MockBehavior.Strict);
        store.Setup(repo => repo.DeleteAsync("outlet", id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        store.Setup(repo => repo.DeleteAsync("other-outlet", id, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var service = new AiRecipeStudioService(Mock.Of<IAiRecipeGenerator>(), store.Object, pricing.Object,
            Mock.Of<IInventoryRepository>(), Mock.Of<IMenuRepository>(),
            new BlobStorageService(new BlobServiceClient("UseDevelopmentStorage=true"), NullLogger<BlobStorageService>.Instance));

        await service.DeleteAsync("outlet", id, CancellationToken.None);
        Assert.Equal(404, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.DeleteAsync("other-outlet", id, CancellationToken.None))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<RecipeStudioException>(() =>
            service.DeleteAsync("outlet", "invalid", CancellationToken.None))).StatusCode);
        store.Verify(repo => repo.DeleteAsync("outlet", id, It.IsAny<CancellationToken>()), Times.Once);
        store.Verify(repo => repo.DeleteAsync("other-outlet", id, It.IsAny<CancellationToken>()), Times.Once);
        store.VerifyNoOtherCalls();
        pricing.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExistingHistoryUsesCurrentContributionSettingsWithoutAnotherAiCall()
    {
        var store = new Mock<IAiRecipeStudioRepository>();
        var pricing = new Mock<IPricingRepository>();
        var generator = new Mock<IAiRecipeGenerator>(MockBehavior.Strict);
        var session = new AiRecipeSession
        {
            Estimate = new()
            {
                DirectCost = 120, OpexPerItem = null, OpexError = "Missing sales quantities", OpexPeriod = "2026-10",
                Lines = [new() { Warning = "No local price found. Add this ingredient and regenerate before approving." }]
            }
        };
        store.Setup(repo => repo.GetAsync("outlet", session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        pricing.Setup(repo => repo.GetRecipeSettingsAsync()).ReturnsAsync(Settings());
        var service = new AiRecipeStudioService(generator.Object, store.Object, pricing.Object,
            Mock.Of<IInventoryRepository>(), Mock.Of<IMenuRepository>(),
            new BlobStorageService(new BlobServiceClient("UseDevelopmentStorage=true"), NullLogger<BlobStorageService>.Instance));
        var result = await service.GetAsync("outlet", session.Id, CancellationToken.None);
        Assert.Equal(300, result.Estimate.Channels[0].SellingPrice);
        Assert.Equal(60, result.Estimate.Channels[0].OpexContribution);
        Assert.Null(result.Estimate.OpexError);
        Assert.Equal("No local price found. Link and price this ingredient in Recipe Calculator.", result.Estimate.Lines[0].Warning);
        generator.VerifyNoOtherCalls();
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
