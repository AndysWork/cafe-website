using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using System.Net;
using static Cafe.Api.Services.SubscriptionMealPolicy;

namespace Cafe.Api.Services;

public interface ISubscriptionMealService
{
    Task<SubscriptionMealDashboard> Dashboard(CustomerSubscription sub);
    Task Swap(CustomerSubscription sub, SwapSubscriptionMealRequest request);
    Task Customize(CustomerSubscription sub, CustomizeSubscriptionWeekRequest request);
    Task Confirm(CustomerSubscription sub, ConfirmSubscriptionMealRequest request, string staffId);
    Task Feedback(CustomerSubscription sub, SubscriptionMealFeedbackRequest request);
    Task RateWeek(CustomerSubscription sub, RateSubscriptionWeekRequest request);
    Task<SubscriptionMealDashboard> RescheduleDelivery(CustomerSubscription sub,
        RescheduleSubscriptionDeliveryRequest request, CancellationToken cancellationToken = default);
}

public sealed class SubscriptionMealService(IOperationsRepository subscriptions, IPricingRepository pricing) : ISubscriptionMealService
{
    public async Task<SubscriptionMealDashboard> Dashboard(CustomerSubscription sub)
    {
        var now = MongoService.GetIstNow();
        var meals = Schedule(sub);
        var recipes = await pricing.GetRecipesAsync(sub.OutletId);
        foreach (var day in meals.Where(day => day.DeliveredAtUtc == null))
            day.Nutrition = Nutrition(sub, day, recipes);
        var week = DateKey(WeekStart(now));
        return new(DateKey(now), week, DateKey(WeekStart(now).AddDays(7)),
            sub.MealSwapWeeks.Contains(week) ? 0 : 1, meals,
            sub.WeekRatings.FirstOrDefault(rating => rating.WeekStart == week)?.Rating, sub.Revision,
            SubscriptionDeliveryPolicy.Availability(sub, now));
    }

    public async Task<SubscriptionMealDashboard> RescheduleDelivery(CustomerSubscription sub,
        RescheduleSubscriptionDeliveryRequest request, CancellationToken cancellationToken = default) =>
        await Dashboard(await subscriptions.RescheduleSubscriptionDeliveryAsync(sub, request, cancellationToken));

    private static SubscriptionMealNutrition Nutrition(CustomerSubscription sub, SubscriptionMealDay day, List<MenuItemRecipe> recipes)
    {
        var nutrients = day.Items.Select(item =>
        {
            var recipe = recipes.Where(recipe => recipe.MenuItemId == item.MenuItemId
                && (recipe.OutletId == sub.OutletId || string.IsNullOrWhiteSpace(recipe.OutletId)))
                .OrderByDescending(recipe => recipe.OutletId == sub.OutletId).FirstOrDefault();
            return (item.DailyQuantity, Nutrition: recipe?.StudioSource?.NutritionStale == true ? null : recipe?.Nutrition);
        }).ToList();
        decimal? Sum(Func<RecipeNutrition, decimal?> value) =>
            nutrients.All(item => item.Nutrition != null && value(item.Nutrition) != null)
                ? nutrients.Sum(item => value(item.Nutrition!)!.Value * item.DailyQuantity) : null;
        return new(Sum(n => n.Calories), Sum(n => n.ProteinGrams), Sum(n => n.CarbohydratesGrams),
            Sum(n => n.FatGrams), Sum(n => n.FibreGrams));
    }

    private async Task Change(CustomerSubscription sub, Func<DateTime, Task> change)
    {
        await change(MongoService.GetIstNow());
        if (!await subscriptions.UpdateCustomerSubscriptionAsync(sub.Id!, sub))
            throw new SubscriptionMealException(HttpStatusCode.Conflict, "This subscription changed. Refresh and try again.");
    }

    public Task Swap(CustomerSubscription sub, SwapSubscriptionMealRequest request) =>
        Change(sub, now => { SubscriptionMealPolicy.Swap(sub, request, now); return Task.CompletedTask; });

    public Task Customize(CustomerSubscription sub, CustomizeSubscriptionWeekRequest request) =>
        Change(sub, now => { SubscriptionMealPolicy.Customize(sub, request, now); return Task.CompletedTask; });

    public Task Confirm(CustomerSubscription sub, ConfirmSubscriptionMealRequest request, string staffId) => Change(sub, async now =>
    {
        RequireActive(sub, now);
        if (request.Date != DateKey(now)) throw Invalid("Only today's scheduled meal can be confirmed as delivered.");
        var day = Meal(sub, request.Date);
        if (day.DeliveredAtUtc != null) throw Invalid("This meal has already been confirmed as delivered.");
        if (sub.Revision != request.Revision)
            throw new SubscriptionMealException(HttpStatusCode.Conflict, "The meal basket changed. Refresh before confirming delivery.");
        day.Nutrition = Nutrition(sub, day, await pricing.GetRecipesAsync(sub.OutletId));
        day.DeliveredAtUtc = DateTime.UtcNow;
        day.DeliveredBy = staffId;
        SaveDay(sub, day);
    });

    public Task Feedback(CustomerSubscription sub, SubscriptionMealFeedbackRequest request) => Change(sub, now =>
    {
        var day = Meal(sub, request.Date);
        if (day.DeliveredAtUtc == null) throw Invalid("Feedback is available after staff confirms delivery.");
        var allowed = new[] { "Tasty", "Well-portioned", "Fresh", "Healthy", "Satisfying", "Light" };
        if (request.Rating is < 1 or > 5 || request.Tags == null || request.Tags.Any(tag => !allowed.Contains(tag))
            || request.Comment?.Length > 500) throw Invalid("Choose a rating from 1 to 5, valid feedback tags and a comment of up to 500 characters.");
        day.Rating = request.Rating;
        day.FeedbackTags = request.Tags.Distinct().ToList();
        day.Feedback = InputSanitizer.Sanitize(request.Comment?.Trim() ?? string.Empty);
        SaveDay(sub, day);
        return Task.CompletedTask;
    });

    public Task RateWeek(CustomerSubscription sub, RateSubscriptionWeekRequest request) => Change(sub, now =>
    {
        var week = DateKey(WeekStart(now));
        if (request.WeekStart != week || request.Rating is < 1 or > 5)
            throw Invalid("Choose a rating from 1 to 5 for the current IST week.");
        if (!sub.MealDays.Any(day => day.DeliveredAtUtc != null && DateKey(WeekStart(ParseDate(day.Date))) == week))
            throw Invalid("Weekly ratings are available after at least one confirmed meal delivery this week.");
        sub.WeekRatings.RemoveAll(rating => rating.WeekStart == week);
        sub.WeekRatings.Add(new(week, request.Rating));
        return Task.CompletedTask;
    });
}
