using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class HyperpureMainMatchTests
{
    private const string Outlet = "507f1f77bcf86cd799439011";
    private static Inventory Item(string id, string name, string unit = "kg") =>
        new() { Id = id, OutletId = Outlet, IngredientName = name, Unit = unit };

    [Theory]
    [InlineData("Onion New Big, 5 Kg", "Onion Big")]
    [InlineData("Mayurank - Corn Flour, 1 Kg", "Yoka - Corn Flour, 500 gm")]
    [InlineData("Red Capsicum (Big), 400 - 600 gm", "Red Capsicum")]
    [InlineData("Yellow Capsicum (Mixed Size/Shape), 900 gm - 1100 gm", "Yellow Capsicum")]
    public void SuggestsNormalizedSameUnitProductsWithoutApproving(string sourceName, string targetName)
    {
        var source = Item("source", sourceName);
        var target = Item("target", targetName);
        var result = Assert.Single(HyperpureMainMatchPolicy.Analyze([source], [target], []).Items);
        Assert.Equal("target", Assert.Single(result.Candidates).TargetId);
        Assert.Null(result.ApprovedTargetId);
        Assert.Equal(0, source.CurrentStock);
        Assert.Empty(target.Batches);
    }

    [Fact]
    public void KeepsVarietiesAmbiguousPacksDifferentUnitsAndOutletsSeparate()
    {
        var source = Item("source", "Corn Flour");
        var targets = new[] { Item("variety", "Corn Flour White"), Item("pack", "Corn Flour, 2 x 500 gm"),
            Item("unit", "Corn Flour", "pc"), Item("inactive", "Corn Flour"), Item("other", "Corn Flour") };
        targets[3].IsActive = false;
        targets[4].OutletId = "other";
        Assert.Empty(Assert.Single(HyperpureMainMatchPolicy.Analyze([source], targets, []).Items).Candidates);
    }

    [Fact]
    public void RestoresExplicitManualMatchAndInvalidatesChangedItems()
    {
        var source = Item("source", "Flour");
        var target = Item("target", "Kitchen flour");
        var saved = new HyperpureMainMatch { SourceId = "source", TargetId = "target", OutletId = Outlet,
            SourceName = "Flour", TargetName = "Kitchen flour", Unit = "kg" };
        string? Approved() => Assert.Single(HyperpureMainMatchPolicy.Analyze([source], [target], [saved]).Items).ApprovedTargetId;
        Assert.Equal("target", Approved());
        Assert.Empty(Assert.Single(HyperpureMainMatchPolicy.Analyze([source], [target], [saved]).Items).Candidates);
        target.IngredientName = "Changed";
        Assert.Null(Approved());
        target.IngredientName = saved.TargetName;
        target.Unit = "pc";
        Assert.Null(Approved());
        target.Unit = "kg";
        target.IsActive = false;
        Assert.Null(Approved());
        target.IsActive = true;
        source.IngredientName = "Changed";
        Assert.Null(Approved());
        source.MergedIntoId = "canonical";
        Assert.Empty(HyperpureMainMatchPolicy.Analyze([source], [target], [saved]).Items);
    }

    [Fact]
    public async Task ApprovalPersistsOneOutletScopedSelectionWithAuditAndRejectsIncompatibleUnits()
    {
        var source = Item("507f1f77bcf86cd799439012", "Corn Flour");
        var target = Item("507f1f77bcf86cd799439013", "Kitchen flour");
        var sources = Collection(source);
        var targets = Collection(target);
        var matches = new Mock<IMongoCollection<HyperpureMainMatch>>();
        HyperpureMainMatch? written = null;
        matches.Setup(c => c.ReplaceOneAsync(It.IsAny<FilterDefinition<HyperpureMainMatch>>(),
                It.IsAny<HyperpureMainMatch>(), It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<HyperpureMainMatch>, HyperpureMainMatch, ReplaceOptions, CancellationToken>(
                (_, match, options, _) => { Assert.True(options.IsUpsert); written = match; })
            .ReturnsAsync(new ReplaceOneResult.Acknowledged(1, 1, null));
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.GetCollection<Inventory>("HyperpureInventory", null)).Returns(sources.Object);
        database.Setup(d => d.GetCollection<Inventory>("Inventory", null)).Returns(targets.Object);
        database.Setup(d => d.GetCollection<HyperpureMainMatch>("HyperpureMainMatches", null)).Returns(matches.Object);
        var service = new HyperpurePurchaseService(database.Object, Mock.Of<IMongoClient>());
        await service.SaveMainMatchAsync(source.Id!, target.Id!, Outlet, "admin", CancellationToken.None);
        Assert.NotNull(written);
        Assert.Equal(Outlet, written.OutletId);
        Assert.Equal(source.Id, written.SourceId);
        Assert.Equal(target.Id, written.TargetId);
        Assert.Equal("admin", written.ApprovedBy);
        Assert.Equal("Kitchen flour", written.TargetName);
        var id = written.Id;
        await service.SaveMainMatchAsync(source.Id!, target.Id!, Outlet, "admin", CancellationToken.None);
        Assert.Equal(id, written.Id);
        target.Unit = "pc";
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.SaveMainMatchAsync(source.Id!, target.Id!, Outlet, "admin", CancellationToken.None));
        matches.Verify(c => c.ReplaceOneAsync(It.IsAny<FilterDefinition<HyperpureMainMatch>>(),
            It.IsAny<HyperpureMainMatch>(), It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        sources.Verify(c => c.ReplaceOneAsync(It.IsAny<FilterDefinition<Inventory>>(), It.IsAny<Inventory>(),
            It.IsAny<ReplaceOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Mock<IMongoCollection<Inventory>> Collection(Inventory item)
    {
        var collection = new Mock<IMongoCollection<Inventory>>();
        collection.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<Inventory>>(),
                It.IsAny<FindOptions<Inventory, Inventory>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var cursor = new Mock<IAsyncCursor<Inventory>>();
                cursor.SetupGet(c => c.Current).Returns(new[] { item });
                cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
                return cursor.Object;
            });
        return collection;
    }
}
