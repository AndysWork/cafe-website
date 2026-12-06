using System.Net;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Moq;
using Xunit;
using static Cafe.Api.Services.SubscriptionMealPolicy;

namespace Cafe.Api.Tests;

public sealed class SubscriptionMealTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0);
    private static CustomerSubscription Active(DateTime? now = null) => new()
    {
        Id = "111111111111111111111111", UserId = "customer", OutletId = "outlet",
        StartDate = (now ?? Now).Date, EndDate = (now ?? Now).Date.AddDays(30),
        Status = "active", PaymentStatus = "paid", DurationDays = 30,
        Items = new()
        {
            new() { MenuItemId = "a", MenuItemName = "Meal A", DailyQuantity = 2, ServingDays = new() { "Mon", "Tue", "Wed" } },
            new() { MenuItemId = "b", MenuItemName = "Meal B", DailyQuantity = 1, ServingDays = new() { "Thu", "Fri", "Sat", "Sun" } }
        }
    };

    [Fact]
    public void DeliveryReschedulingAcceptsTheExactTwoHourCutoffAndChangesOnlyToday()
    {
        var sub = Active();
        sub.DeliveryTimeSlot = "3.00 PM to 4.30 PM (Pre Workout Punch)";
        var cutoff = Now.Date.AddHours(13);
        var availability = SubscriptionDeliveryPolicy.Availability(sub, cutoff);
        Assert.Equal(new DateTimeOffset(cutoff, TimeSpan.FromHours(5.5)), availability.CutoffAt);
        Assert.DoesNotContain(availability.AvailableSlots, slot => slot.StartsAt <= availability.CutoffAt);
        Assert.DoesNotContain(availability.AvailableSlots, slot => slot.TimeSlot == sub.DeliveryTimeSlot);
        var change = SubscriptionDeliveryPolicy.Reschedule(sub,
            new() { Date = DateKey(Now), TimeSlot = "7:30 PM - 9:00 PM (Dinner)" }, cutoff);
        var restored = BsonSerializer.Deserialize<CustomerSubscription>(sub.ToBson());
        var today = Meal(restored, DateKey(Now));
        Assert.Equal("7:30 PM - 9:00 PM (Dinner)", SubscriptionDeliveryPolicy.EffectiveTimeSlot(restored, today));
        Assert.Equal(change, Assert.Single(today.DeliveryTimeChanges));
        Assert.Equal("a", Assert.Single(today.Items).MenuItemId);
        Assert.Null(today.DeliveredAtUtc);
        Assert.Equal(sub.DeliveryTimeSlot, SubscriptionDeliveryPolicy.EffectiveTimeSlot(restored, Meal(restored, DateKey(Now.AddDays(1)))));
        Assert.Equal("3.00 PM to 4.30 PM (Pre Workout Punch)", restored.DeliveryTimeSlot);

        var fresh = Active();
        fresh.DeliveryTimeSlot = sub.DeliveryTimeSlot;
        var error = Assert.Throws<SubscriptionMealException>(() => SubscriptionDeliveryPolicy.Reschedule(fresh,
            new() { Date = DateKey(Now), TimeSlot = "7:30 PM - 9:00 PM (Dinner)" }, cutoff.AddTicks(1)));
        Assert.Equal(HttpStatusCode.BadRequest, error.Status);
        Assert.Empty(fresh.MealDays);
    }

    [Fact]
    public void DeliveryCutoffUsesCurrentOverrideAndEarlierFutureWindowsNeedNotHaveTwoHoursNotice()
    {
        var sub = Active();
        sub.DeliveryTimeSlot = "3.00 PM to 4.30 PM (Pre Workout Punch)";
        SubscriptionDeliveryPolicy.Reschedule(sub,
            new() { Date = DateKey(Now), TimeSlot = "7:30 PM - 9:00 PM (Dinner)" }, Now);
        var later = Now.Date.AddHours(16);
        Assert.Equal(new DateTimeOffset(Now.Date.AddHours(17.5), TimeSpan.FromHours(5.5)),
            SubscriptionDeliveryPolicy.Availability(sub, later).CutoffAt);
        SubscriptionDeliveryPolicy.Reschedule(sub,
            new() { Date = DateKey(Now), TimeSlot = "4:30 PM - 6:00 PM (Evening Snacks)" }, later);
        Assert.Equal(2, Meal(sub, DateKey(Now)).DeliveryTimeChanges.Count);
        Assert.NotNull(SubscriptionDeliveryPolicy.Availability(sub, later).UnavailableReason);
    }

    [Theory]
    [InlineData("2026-12-02", "7:30 PM - 9:00 PM (Dinner)", 0)]
    [InlineData("2026-11-30", "7:30 PM - 9:00 PM (Dinner)", 0)]
    [InlineData("2026-12-01", "8:00 AM - 9:30 AM (Breakfast)", 0)]
    [InlineData("2026-12-01", "3.00 PM to 4.30 PM (Pre Workout Punch)", 0)]
    [InlineData("2026-12-01", "10:00 PM - 11:00 PM", 0)]
    [InlineData("2026-12-01", "7:30 PM - 9:00 PM (Dinner)", 1)]
    public void DeliveryReschedulingRejectsOtherDatesPastCurrentUnconfiguredWindowsAndStaleRevisions(string date, string slot, int revision)
    {
        var sub = Active();
        sub.DeliveryTimeSlot = "3.00 PM to 4.30 PM (Pre Workout Punch)";
        var before = sub.ToBson();
        Assert.Throws<SubscriptionMealException>(() => SubscriptionDeliveryPolicy.Reschedule(sub,
            new() { Date = date, TimeSlot = slot, Revision = revision }, Now));
        Assert.Equal(before, sub.ToBson());
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("unpaid")]
    [InlineData("delivered")]
    [InlineData("unscheduled")]
    [InlineData("invalid-window")]
    public void DeliveryReschedulingRejectsUnavailableMeals(string scenario)
    {
        var sub = Active();
        sub.DeliveryTimeSlot = "3.00 PM to 4.30 PM (Pre Workout Punch)";
        switch (scenario)
        {
            case "paused": sub.Status = "paused"; break;
            case "unpaid": sub.PaymentStatus = "pending"; break;
            case "delivered": sub.MealDays.Add(new() { Date = DateKey(Now), Items = BaseItems(sub, Now), DeliveredAtUtc = DateTime.UtcNow }); break;
            case "unscheduled": sub.MealPausedDates.Add(DateKey(Now)); break;
            case "invalid-window": sub.DeliveryTimeSlot = "Unknown"; break;
        }
        Assert.Empty(SubscriptionDeliveryPolicy.Availability(sub, Now).AvailableSlots);
        Assert.Throws<SubscriptionMealException>(() => SubscriptionDeliveryPolicy.Reschedule(sub,
            new() { Date = DateKey(Now), TimeSlot = "7:30 PM - 9:00 PM (Dinner)" }, Now));
    }

    [Fact]
    public void ScheduleHonoursBothDeliveryAndItemWeekdaysAndDoesNotInventDeliveryHistory()
    {
        var sub = Active();
        sub.DeliveryDays = new() { "Weekdays" };
        var days = Schedule(sub);
        Assert.All(days, day => Assert.DoesNotContain(ParseDate(day.Date).DayOfWeek, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }));
        Assert.Equal("a", Assert.Single(days[0].Items).MenuItemId);
        Assert.Equal(2, days[0].Items[0].DailyQuantity);
        Assert.All(days, day => Assert.Null(day.DeliveredAtUtc));
        Assert.DoesNotContain(days, day => day.Date == DateKey(sub.EndDate));
        SubscriptionPausePolicy.Pause(sub, 3, Now);
        SubscriptionPausePolicy.Resume(sub, Now.AddDays(3));
        Assert.DoesNotContain(Schedule(sub), day => day.Date == "2026-12-01");
        Assert.Contains(Schedule(sub), day => day.Date == "2027-01-01");
    }

    [Fact]
    public void OneSwapPerMondayBasedWeekPersistsAndCannotBeBypassedByChangingDateOrUsingUnpurchasedItems()
    {
        var sub = Active();
        Swap(sub, new() { Date = "2026-12-01", FromMenuItemId = "a", ToMenuItemId = "b" }, Now);
        Assert.Equal("b", Assert.Single(Meal(sub, "2026-12-01").Items).MenuItemId);
        Assert.Equal("a", sub.Items[0].MenuItemId);
        var restored = BsonSerializer.Deserialize<CustomerSubscription>(sub.ToBson());
        Assert.Equal(new[] { "2026-11-30" }, restored.MealSwapWeeks);
        Assert.Throws<SubscriptionMealException>(() => Swap(restored, new() { Date = "2026-12-02", FromMenuItemId = "a", ToMenuItemId = "b" }, Now));
        Assert.Throws<SubscriptionMealException>(() => Swap(restored, new() { Date = "2026-12-07", FromMenuItemId = "a", ToMenuItemId = "b" }, Now));
        Swap(restored, new() { Date = "2026-12-07", FromMenuItemId = "a", ToMenuItemId = "b" }, Now.AddDays(6));
        Assert.Equal(2, restored.MealSwapWeeks.Count);
        var fresh = Active();
        Assert.Throws<SubscriptionMealException>(() => Swap(fresh, new() { Date = "2026-12-01", FromMenuItemId = "a", ToMenuItemId = "unknown" }, Now));
        Assert.Empty(fresh.MealSwapWeeks);
        fresh.MealDays.Add(new() { Date = "2026-12-01", Items = BaseItems(fresh, Now), DeliveredAtUtc = DateTime.UtcNow });
        Assert.Throws<SubscriptionMealException>(() => Swap(fresh, new() { Date = "2026-12-01", FromMenuItemId = "a", ToMenuItemId = "b" }, Now));
    }

    [Theory]
    [InlineData("paused", "paid")]
    [InlineData("active", "pending")]
    [InlineData("cancelled", "paid")]
    [InlineData("expired", "paid")]
    public void IneligibleSubscriptionsCannotChangeMeals(string status, string payment)
    {
        var sub = Active();
        sub.Status = status;
        sub.PaymentStatus = payment;
        Assert.Throws<SubscriptionMealException>(() => Swap(sub, new() { Date = "2026-12-01", FromMenuItemId = "a", ToMenuItemId = "b" }, Now));
        Assert.Empty(sub.MealDays);
        Assert.Empty(sub.MealSwapWeeks);
    }

    [Fact]
    public void NextWeekCanBeRearrangedButNotUpsizedOrEditedOutsideNextWeek()
    {
        var sub = Active();
        Customize(sub, new() { Days = new() { new("2026-12-07", new() { "b" }), new("2026-12-10", new() { "a" }) } }, Now);
        Assert.Equal("b", Meal(sub, "2026-12-07").Items[0].MenuItemId);
        Assert.Equal(2, Meal(sub, "2026-12-10").Items[0].DailyQuantity);
        var originalState = sub.ToBson();
        Assert.Throws<SubscriptionMealException>(() => Customize(sub, new() { Days = new() { new("2026-12-08", new() { "b" }) } }, Now));
        Assert.Equal(originalState, sub.ToBson());
        Assert.Throws<SubscriptionMealException>(() => Customize(sub, new() { Days = new() { new("2026-12-01", new() { "b" }) } }, Now));
        Assert.Throws<SubscriptionMealException>(() => Customize(sub, new() { Days = new() { new("2026-12-08", new() { "unknown" }) } }, Now));
        Assert.Throws<SubscriptionMealException>(() => Customize(sub, new() { Days = new() { new("2026-12-08", new() { "a" }), new("2026-12-08", new() { "a" }) } }, Now));
    }

    [Fact]
    public async Task StaffDeliverySnapshotsQuantityAdjustedNutritionAndFeedbackSurvivesPersistence()
    {
        var now = MongoService.GetIstNow();
        var sub = Active(now);
        sub.Items[0].ServingDays = new() { "Everyday" };
        sub.Items.RemoveAt(1);
        var repository = new Mock<IOperationsRepository>();
        repository.Setup(r => r.UpdateCustomerSubscriptionAsync(sub.Id!, sub)).ReturnsAsync(true);
        var pricing = new Mock<IPricingRepository>();
        var recipe = new MenuItemRecipe { MenuItemId = "a", MenuItemName = "Meal A", OutletId = "outlet",
            Nutrition = new() { Calories = 300, ProteinGrams = 25, CarbohydratesGrams = 20, FatGrams = 9, FibreGrams = null } };
        pricing.Setup(r => r.GetRecipesAsync("outlet")).ReturnsAsync(new List<MenuItemRecipe>
        {
            new() { MenuItemId = "a", MenuItemName = "Other outlet", OutletId = "other", Nutrition = new() { Calories = 999 } }, recipe
        });
        var service = new SubscriptionMealService(repository.Object, pricing.Object);
        await Assert.ThrowsAsync<SubscriptionMealException>(() => service.Confirm(sub, new() { Date = DateKey(now.AddDays(1)), Revision = 0 }, "staff"));
        await Assert.ThrowsAsync<SubscriptionMealException>(() => service.Confirm(sub, new() { Date = DateKey(now), Revision = 1 }, "staff"));
        await Assert.ThrowsAsync<SubscriptionMealException>(() => service.Feedback(sub, new() { Date = DateKey(now), Rating = 5 }));
        await Assert.ThrowsAsync<SubscriptionMealException>(() => service.RateWeek(sub, new() { WeekStart = DateKey(WeekStart(now)), Rating = 5 }));
        await service.Confirm(sub, new() { Date = DateKey(now), Revision = 0 }, "staff");
        recipe.Nutrition.Calories = 999;
        var dashboard = await service.Dashboard(sub);
        var delivered = dashboard.Meals[0];
        Assert.NotNull(delivered.DeliveredAtUtc);
        Assert.Equal("staff", delivered.DeliveredBy);
        Assert.Equal(600, delivered.Nutrition!.Calories);
        Assert.Equal(50, delivered.Nutrition.ProteinGrams);
        Assert.Null(delivered.Nutrition.FibreGrams);
        await Assert.ThrowsAsync<SubscriptionMealException>(() => service.Confirm(sub, new() { Date = DateKey(now) }, "staff"));
        await service.Feedback(sub, new() { Date = DateKey(now), Rating = 5, Tags = new() { "Tasty", "Tasty" }, Comment = "Great meal" });
        await service.RateWeek(sub, new() { WeekStart = DateKey(WeekStart(now)), Rating = 4 });
        await service.RateWeek(sub, new() { WeekStart = DateKey(WeekStart(now)), Rating = 5 });
        var restored = BsonSerializer.Deserialize<CustomerSubscription>(sub.ToBson());
        Assert.Equal(5, restored.MealDays[0].Rating);
        Assert.Equal(new[] { "Tasty" }, restored.MealDays[0].FeedbackTags);
        Assert.Equal(600, restored.MealDays[0].Nutrition!.Calories);
        Assert.Equal(5, Assert.Single(restored.WeekRatings).Rating);
    }

    [Fact]
    public async Task MissingOrStaleNutritionIsUnknownAndConcurrentWritesReturnConflict()
    {
        var now = MongoService.GetIstNow();
        var sub = Active(now);
        sub.Items[0].ServingDays = new() { "Everyday" };
        sub.Items.RemoveAt(1);
        var repository = new Mock<IOperationsRepository>();
        repository.Setup(r => r.UpdateCustomerSubscriptionAsync(It.IsAny<string>(), It.IsAny<CustomerSubscription>())).ReturnsAsync(false);
        var pricing = new Mock<IPricingRepository>();
        pricing.Setup(r => r.GetRecipesAsync("outlet")).ReturnsAsync(new List<MenuItemRecipe>
        {
            new() { MenuItemId = "a", MenuItemName = "Meal A", OutletId = "outlet",
                StudioSource = new() { NutritionStale = true }, Nutrition = new() { Calories = 300 } }
        });
        var service = new SubscriptionMealService(repository.Object, pricing.Object);
        Assert.Null((await service.Dashboard(sub)).Meals[0].Nutrition!.Calories);
        pricing.Setup(r => r.GetRecipesAsync("outlet")).ReturnsAsync(new List<MenuItemRecipe>());
        Assert.Null((await service.Dashboard(sub)).Meals[0].Nutrition!.ProteinGrams);
        var error = await Assert.ThrowsAsync<SubscriptionMealException>(() =>
            service.Confirm(sub, new() { Date = DateKey(now), Revision = 0 }, "staff"));
        Assert.Equal(HttpStatusCode.Conflict, error.Status);
    }
}
