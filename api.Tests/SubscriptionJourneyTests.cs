using System.Reflection;
using System.Runtime.CompilerServices;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Xunit;
using static Cafe.Api.Services.SubscriptionMealPolicy;

namespace Cafe.Api.Tests;

public sealed class SubscriptionJourneyTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0);
    private static CustomerSubscription Subscriber() => new()
    {
        Id = "111111111111111111111111", OutletId = "222222222222222222222222", UserId = "333333333333333333333333",
        CustomerName = "Customer", PlanName = "Lunch plan", Status = "active", PaymentStatus = "paid",
        StartDate = Now.Date.AddDays(-1), EndDate = Now.Date.AddDays(30),
        DeliveryTimeSlot = "3.00 PM to 4.30 PM (Pre Workout Punch)",
        Items = new()
        {
            new() { MenuItemId = "a", MenuItemName = "Meal A", DailyQuantity = 2, ServingDays = new() { "Mon", "Wed", "Fri" } },
            new() { MenuItemId = "b", MenuItemName = "Meal B", DailyQuantity = 1, ServingDays = new() { "Tue", "Thu", "Sat", "Sun" } }
        }
    };

    [Fact]
    public void JourneyCountsActualDeliveriesAndFeedbackAndRetainsKnownChangesWithoutInventingLegacyActions()
    {
        var sub = Subscriber();
        sub.MealDays.Add(new() { Date = "2026-11-30", Items = BaseItems(sub, Now.AddDays(-1)), DeliveredAtUtc = DateTime.UtcNow,
            Rating = 4, Feedback = "Fresh", FeedbackTags = new() { "Fresh" } });
        sub.MealDays.Add(new() { Date = "2026-12-01", Items = BaseItems(sub, Now), Rating = 5, Feedback = "Unconfirmed",
            DeliveryTimeSlot = "7:30 PM - 9:00 PM (Dinner)",
            DeliveryTimeChanges = new() { new(sub.DeliveryTimeSlot, "7:30 PM - 9:00 PM (Dinner)", new DateTimeOffset(IstDateHelper.IstWallTimeToUtc(Now))) } });
        sub.MealDays.Add(new() { Date = "2026-12-08", Items = new() { Copy(sub.Items[0]) } });
        sub.MealPausedDates.Add("2026-12-02");
        sub.MealSwapWeeks.Add("2026-11-30");
        sub.WeekRatings.Add(new("2026-11-30", 5));
        SubscriptionPausePolicy.Pause(sub, 2, Now);

        var journey = SubscriptionJourneyPolicy.Journey(sub, Now);
        Assert.Equal(1, journey.Summary.DeliveredCount);
        Assert.Equal(Schedule(sub).Count, journey.Summary.ScheduledCount);
        Assert.Equal(1, journey.Summary.FeedbackCount);
        Assert.Equal(4, journey.Summary.AverageMealRating);
        Assert.Equal(1, journey.Summary.RescheduleCount);
        Assert.Equal(1, journey.Summary.SwapsUsed);
        Assert.Equal(1, journey.Summary.PausesUsed);
        Assert.Equal(1, journey.Summary.NextWeekChangedDays);
        Assert.Equal(5, Assert.Single(journey.WeeklyRatings).Rating);
        Assert.Single(journey.PauseStarts);
        Assert.Equal(new DateTimeOffset(IstDateHelper.IstWallTimeToUtc(Now.AddDays(2))), journey.PauseEndsAt);
        Assert.True(journey.Days.Single(day => day.Date == "2026-12-02").Paused);
        var today = journey.Days.Single(day => day.Date == "2026-12-01");
        Assert.Null(today.DeliveredAt);
        Assert.Null(today.Rating);
        Assert.Null(today.Feedback);
        Assert.Contains("Dinner", today.TimeSlot);
        var legacy = journey.Days.Single(day => day.Date == "2026-12-08");
        Assert.True(legacy.LegacyBasketChange);
        Assert.Empty(legacy.BasketChanges);
    }

    [Fact]
    public void SwapsAndRepeatedCustomizationsKeepBeforeAfterHistoryAndDoNotRecordNoOpCustomization()
    {
        var sub = Subscriber();
        Swap(sub, new() { Date = "2026-12-01", FromMenuItemId = "b", ToMenuItemId = "a" }, Now);
        var swap = Assert.Single(Meal(sub, "2026-12-01").BasketChanges);
        Assert.Equal("swap", swap.Kind);
        Assert.Equal("b", Assert.Single(swap.PreviousItems).MenuItemId);
        Assert.Equal("a", Assert.Single(swap.Items).MenuItemId);
        Customize(sub, new() { Days = new() { new("2026-12-07", new() { "b" }), new("2026-12-08", new() { "a" }) } }, Now);
        Customize(sub, new() { Days = new() { new("2026-12-07", new() { "a" }), new("2026-12-08", new() { "b" }) } }, Now.AddMinutes(1));
        Customize(sub, new() { Days = new() { new("2026-12-07", new() { "a" }), new("2026-12-08", new() { "b" }) } }, Now.AddMinutes(2));
        var restored = BsonSerializer.Deserialize<CustomerSubscription>(sub.ToBson());
        Assert.Equal(2, Meal(restored, "2026-12-07").BasketChanges.Count);
        var journey = SubscriptionJourneyPolicy.Journey(restored, Now);
        Assert.Equal(2, journey.Summary.NextWeekChangedDays);
        var changes = journey.Days.Single(day => day.Date == "2026-12-07").BasketChanges;
        Assert.All(changes, change => Assert.Equal("customize", change.Kind));
        Assert.Equal("Meal B", Assert.Single(changes[0].Items).Name);
        Assert.Equal("Meal A", Assert.Single(changes[1].Items).Name);
        Assert.Equal(2, Assert.Single(changes[1].Items).Quantity);
        Assert.False(journey.Days.Single(day => day.Date == "2026-12-07").LegacyBasketChange);
        Assert.Empty(journey.Days.Single(day => day.Date == "2026-12-09").BasketChanges);
    }

    [Fact]
    public void NewSubscriberDoesNotHaveInventedDeliveryRatingsOrChangeHistory()
    {
        var journey = SubscriptionJourneyPolicy.Journey(Subscriber(), Now.AddDays(5));
        Assert.Equal(0, journey.Summary.DeliveredCount);
        Assert.Equal(0, journey.Summary.FeedbackCount);
        Assert.Null(journey.Summary.AverageMealRating);
        Assert.Empty(journey.PauseStarts);
        Assert.Empty(journey.WeeklyRatings);
        Assert.All(journey.Days, day => { Assert.Null(day.DeliveredAt); Assert.False(day.LegacyBasketChange); Assert.Empty(day.BasketChanges); });
    }

    [Fact]
    public async Task SubscriberPageUsesBoundedStablePaginationAndEscapedOutletScopedSearch()
    {
        var collection = new Mock<IMongoCollection<CustomerSubscription>>();
        FilterDefinition<CustomerSubscription>? countFilter = null;
        FindOptions<CustomerSubscription, CustomerSubscription>? options = null;
        collection.Setup(c => c.CountDocumentsAsync(It.IsAny<FilterDefinition<CustomerSubscription>>(),
                It.IsAny<CountOptions>(), It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<CustomerSubscription>, CountOptions, CancellationToken>((filter, _, _) => countFilter = filter)
            .ReturnsAsync(42);
        collection.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<CustomerSubscription>>(),
                It.IsAny<FindOptions<CustomerSubscription, CustomerSubscription>>(), It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<CustomerSubscription>, FindOptions<CustomerSubscription, CustomerSubscription>, CancellationToken>(
                (_, findOptions, _) => options = findOptions)
            .ReturnsAsync(() => Cursor(new[] { Subscriber() }));
        var mongo = (MongoService)RuntimeHelpers.GetUninitializedObject(typeof(MongoService));
        typeof(MongoService).GetField("_customerSubscriptions", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(mongo, collection.Object);
        var page = await mongo.GetSubscriptionJourneyPageAsync(Subscriber().OutletId, 2, 20, "A.*", "paused", Now);
        Assert.Equal(42, page.Total);
        Assert.Equal(2, page.Page);
        Assert.Single(page.Subscribers);
        Assert.Equal(20, options!.Skip);
        Assert.Equal(20, options.Limit);
        var registry = BsonSerializer.SerializerRegistry;
        var filter = countFilter!.Render(new RenderArgs<CustomerSubscription>(registry.GetSerializer<CustomerSubscription>(), registry)).ToJson();
        Assert.Contains(Subscriber().OutletId, filter);
        Assert.Contains("paid", filter);
        Assert.Contains("paused", filter);
        Assert.Contains("A\\\\.\\\\*", filter);
        var sort = options.Sort.Render(new RenderArgs<CustomerSubscription>(registry.GetSerializer<CustomerSubscription>(), registry));
        Assert.Equal(-1, sort["createdAt"].AsInt32);
        Assert.Equal(1, sort["_id"].AsInt32);
    }

    private static IAsyncCursor<T> Cursor<T>(IEnumerable<T> values)
    {
        var cursor = new Mock<IAsyncCursor<T>>();
        cursor.SetupGet(c => c.Current).Returns(values);
        cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
        return cursor.Object;
    }
}
