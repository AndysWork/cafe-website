using System.Net;
using System.Text;
using System.Text.Json;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class HyperpureItemCreationTests
{
    [Theory]
    [InlineData("Golden Crown - Salad Oil, 500 ml", "Golden Crown", "Salad Oil", "Oil")]
    [InlineData("Doctors' Choice - Refined Soyabean Oil, 1 L Pouch (Pack of 12)", "Doctors' Choice", "Refined Soyabean Oil", "Oil")]
    [InlineData("Kraft Paper Bag (SOS Pouch), 80 GSM (W: 18 X G: 12.5 X H: 27 cm) (Pack of 100)",
        "Hyperpure", "SOS Pouch, 80 GSM (W: 18 X G: 12.5 X H: 27 cm)", "Kraft Paper Bag")]
    public void ApprovedDefinitionsPreserveSupplierUnitAndPackagingDetailsButNeverCopyStock(
        string original, string supplier, string name, string category)
    {
        var source = new Inventory { Id = "source", OutletId = "outlet", IngredientName = original, Unit = "pc",
            CurrentStock = 100, CostPerUnit = 10, TotalValue = 1000 };
        var proposal = HyperpureItemNamingPolicy.Proposal(source, new(0, name, category, "Reviewed"));
        Assert.Equal(supplier, proposal.Supplier);
        var item = HyperpureItemNamingPolicy.NewItem("target", source, proposal, "admin", DateTime.UtcNow);
        Assert.Equal(name, item.IngredientName);
        Assert.Equal(category, item.Category);
        Assert.Equal(supplier, item.SupplierName);
        Assert.Equal(source.Unit, item.Unit);
        Assert.Equal(0, item.CurrentStock);
        Assert.Equal(0, item.TotalValue);
        Assert.Empty(item.Batches);
        Assert.Equal(100, source.CurrentStock);
    }

    [Fact]
    public async Task PreviewSendsOnlyProductDescriptionsAndDoesNotWriteInventory()
    {
        var source = new Inventory { Id = "507f1f77bcf86cd799439012", OutletId = "outlet",
            IngredientName = "Golden Crown - Salad Oil, 500 ml", Unit = "litre", CurrentStock = 12, CostPerUnit = 99 };
        var cursor = new Mock<IAsyncCursor<Inventory>>();
        cursor.SetupGet(c => c.Current).Returns(new[] { source });
        cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
        var inventory = new Mock<IMongoCollection<Inventory>>();
        inventory.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<Inventory>>(),
            It.IsAny<FindOptions<Inventory, Inventory>>(), It.IsAny<CancellationToken>())).ReturnsAsync(cursor.Object);
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.GetCollection<Inventory>("HyperpureInventory", null)).Returns(inventory.Object);
        var naming = new Mock<IAiInventoryNaming>();
        naming.Setup(n => n.GenerateAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<string>, CancellationToken>((descriptions, _) =>
                Assert.Equal(new[] { "Salad Oil, 500 ml" }, descriptions))
            .ReturnsAsync([new(0, "Salad Oil", "Oil", "Removed volume")]);
        var service = new HyperpurePurchaseService(database.Object, Mock.Of<IMongoClient>(), naming.Object);
        var result = Assert.Single((await service.PreviewItemsAsync(new([source.Id]), "outlet", default)).Items);
        Assert.Equal("Golden Crown", result.Supplier);
        Assert.Equal("Salad Oil", result.Name);
        inventory.Verify(c => c.InsertOneAsync(It.IsAny<Inventory>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("{\"items\":[]}")]
    [InlineData("{\"items\":[{\"index\":0,\"name\":\"Oil\",\"category\":\"Oil\",\"reason\":\"ok\"},{\"index\":0,\"name\":\"Oil\",\"category\":\"Oil\",\"reason\":\"ok\"}]}")]
    [InlineData("{\"items\":[{\"index\":0,\"name\":\"\",\"category\":\"Oil\",\"reason\":\"ok\"}]}")]
    public async Task ProviderRejectsIncompleteDuplicateAndInvalidNames(string content)
    {
        var response = JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content } } } });
        var handler = new ReplyHandler(response);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["OpenAI:ApiKey"] = "test-only", ["OpenAI:InventoryModel"] = "test-model" }).Build();
        IAiInventoryNaming naming = new OpenAiRecipeGenerator(new HttpClient(handler), configuration);
        var error = await Assert.ThrowsAsync<RecipeStudioException>(() => naming.GenerateAsync(["Salad Oil, 500 ml"], default));
        Assert.Equal(502, error.StatusCode);
    }

    private sealed class ReplyHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    [Fact]
    public async Task CreationTransactionCreatesOneDefinitionAcrossBrandsAndIdenticalRetriesReturnTheAudit()
    {
        const string outlet = "507f1f77bcf86cd799439011";
        var sources = new[] {
            new Inventory { Id = "507f1f77bcf86cd799439012", OutletId = outlet, IngredientName = "Golden Crown - Salad Oil, 500 ml", Unit = "litre" },
            new Inventory { Id = "507f1f77bcf86cd799439013", OutletId = outlet, IngredientName = "Other Brand - Salad Oil, 1 L", Unit = "litre" }
        };
        var proposals = sources.Select(s => HyperpureItemNamingPolicy.Proposal(s, new(0, "Salad Oil", "Oil", "Reviewed"))).ToList();
        var session = new Mock<IClientSessionHandle>();
        session.Setup(s => s.WithTransactionAsync(It.IsAny<Func<IClientSessionHandle, CancellationToken, Task<HyperpureItemCreationResponse>>>(),
                It.IsAny<TransactionOptions>(), It.IsAny<CancellationToken>()))
            .Returns((Func<IClientSessionHandle, CancellationToken, Task<HyperpureItemCreationResponse>> callback, TransactionOptions _, CancellationToken ct) =>
                callback(session.Object, ct));
        var client = new Mock<IMongoClient>();
        client.Setup(c => c.StartSessionAsync(It.IsAny<ClientSessionOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(session.Object);
        var sourceCollection = new Mock<IMongoCollection<Inventory>>();
        var index = 0;
        sourceCollection.Setup(c => c.FindAsync(session.Object, It.IsAny<FilterDefinition<Inventory>>(),
                It.IsAny<FindOptions<Inventory, Inventory>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(new[] { sources[index++] }));
        Inventory? created = null;
        InventoryCategory? category = null;
        HyperpureItemCreationAudit? audit = null;
        var main = new Mock<IMongoCollection<Inventory>>();
        main.Setup(c => c.FindAsync(session.Object, It.IsAny<FilterDefinition<Inventory>>(),
                It.IsAny<FindOptions<Inventory, Inventory>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(created == null ? [] : new[] { created }));
        main.Setup(c => c.InsertOneAsync(session.Object, It.IsAny<Inventory>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, Inventory, InsertOneOptions, CancellationToken>((_, item, _, _) => created = item)
            .Returns(Task.CompletedTask);
        var categories = new Mock<IMongoCollection<InventoryCategory>>();
        categories.Setup(c => c.FindAsync(session.Object, It.IsAny<FilterDefinition<InventoryCategory>>(),
                It.IsAny<FindOptions<InventoryCategory, InventoryCategory>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(category == null ? [] : new[] { category }));
        categories.Setup(c => c.InsertOneAsync(session.Object, It.IsAny<InventoryCategory>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, InventoryCategory, InsertOneOptions, CancellationToken>((_, item, _, _) => category = item)
            .Returns(Task.CompletedTask);
        var ingredients = new Mock<IMongoCollection<Ingredient>>();
        ingredients.Setup(c => c.FindAsync(session.Object, It.IsAny<FilterDefinition<Ingredient>>(),
            It.IsAny<FindOptions<Ingredient, Ingredient>>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => Cursor<Ingredient>([]));
        ingredients.Setup(c => c.InsertOneAsync(session.Object, It.IsAny<Ingredient>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var matches = new Mock<IMongoCollection<HyperpureMainMatch>>();
        matches.Setup(c => c.ReplaceOneAsync(session.Object, It.IsAny<FilterDefinition<HyperpureMainMatch>>(),
            It.IsAny<HyperpureMainMatch>(), It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReplaceOneResult.Acknowledged(1, 1, null));
        var audits = new Mock<IMongoCollection<HyperpureItemCreationAudit>>();
        audits.Setup(c => c.FindAsync(session.Object, It.IsAny<FilterDefinition<HyperpureItemCreationAudit>>(),
                It.IsAny<FindOptions<HyperpureItemCreationAudit, HyperpureItemCreationAudit>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(audit == null ? [] : new[] { audit }));
        audits.Setup(c => c.InsertOneAsync(session.Object, It.IsAny<HyperpureItemCreationAudit>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback<IClientSessionHandle, HyperpureItemCreationAudit, InsertOneOptions, CancellationToken>((_, item, _, _) => audit = item)
            .Returns(Task.CompletedTask);
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.GetCollection<Inventory>("HyperpureInventory", null)).Returns(sourceCollection.Object);
        database.Setup(d => d.GetCollection<Inventory>("Inventory", null)).Returns(main.Object);
        database.Setup(d => d.GetCollection<InventoryCategory>("InventoryCategories", null)).Returns(categories.Object);
        database.Setup(d => d.GetCollection<Ingredient>("Ingredients", null)).Returns(ingredients.Object);
        database.Setup(d => d.GetCollection<HyperpureMainMatch>("HyperpureMainMatches", null)).Returns(matches.Object);
        database.Setup(d => d.GetCollection<HyperpureItemCreationAudit>("HyperpureItemCreations", null)).Returns(audits.Object);
        var service = new HyperpurePurchaseService(database.Object, client.Object);
        var request = new HyperpureItemCreationRequest(Guid.NewGuid().ToString("D"), proposals);
        var result = await service.CreateItemsAsync(request, outlet, "admin", default);
        Assert.Equal(new[] { true, false }, result.Items.Select(i => i.Created));
        Assert.Equal(result.Items[0].TargetId, result.Items[1].TargetId);
        Assert.NotNull(created);
        Assert.Equal("Golden Crown", created.SupplierName);
        Assert.Equal("Oil", created.Category);
        Assert.Equal(0, created.CurrentStock);
        Assert.Empty(created.Batches);
        Assert.NotNull(created.IngredientId);
        Assert.Equal(result, await service.CreateItemsAsync(request, outlet, "admin", default));
        var changed = request with { Items = proposals.Select(p => p with { Name = "Changed" }).ToList() };
        await Assert.ThrowsAsync<HyperpureConflictException>(() => service.CreateItemsAsync(changed, outlet, "admin", default));
        main.Verify(c => c.InsertOneAsync(session.Object, It.IsAny<Inventory>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        categories.Verify(c => c.InsertOneAsync(session.Object, It.IsAny<InventoryCategory>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        sourceCollection.Verify(c => c.ReplaceOneAsync(It.IsAny<IClientSessionHandle>(), It.IsAny<FilterDefinition<Inventory>>(),
            It.IsAny<Inventory>(), It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static IAsyncCursor<T> Cursor<T>(IEnumerable<T> items)
    {
        var cursor = new Mock<IAsyncCursor<T>>();
        cursor.SetupGet(c => c.Current).Returns(items);
        cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
        return cursor.Object;
    }
}
