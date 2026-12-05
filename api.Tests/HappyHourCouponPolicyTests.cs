using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Repositories;
using Cafe.Api.Services;
using Moq;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class HappyHourCouponPolicyTests
{
    [Fact]
    public async Task DineInQuotesUseTablePricesAndIncludeVariantsAndActiveAddOns()
    {
        var menu = new Mock<IMenuRepository>();
        menu.Setup(repo => repo.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), "outlet"))
            .ReturnsAsync(new List<CafeMenuItem> { new() {
                Id = "tea", Name = "Tea", IsAvailable = true,
                DineInPrice = 100, WebPrice = 80, ShopSellingPrice = 60,
                Variants = new() { new() { VariantName = "Large", Price = 150 } },
                AddOns = new() { new() { Name = "Ginger", Price = 10, IsActive = true } }
            } });
        var (items, subtotal, error) = await ShopOrderItemBuilder.BuildAsync(menu.Object,
            new() {
                new() { MenuItemId = "tea", Quantity = 1 },
                new() { MenuItemId = "tea", Quantity = 2, SelectedVariantName = "Large", SelectedAddOnNames = new() { "Ginger" } }
            }, "outlet", dineInPricing: true);
        Assert.Null(error);
        Assert.Equal(420m, subtotal);
        Assert.Equal(100m, items[0].Price);
        Assert.Equal(160m, items[1].Price);
    }

    [Theory]
    [InlineData(6, 29, false)]
    [InlineData(6, 30, true)]
    [InlineData(10, 59, true)]
    [InlineData(11, 0, false)]
    public void AvailabilityUsesIstAndExcludesTheEndTime(int hour, int minute, bool available)
    {
        var utc = new DateTime(2026, 12, 4, hour, minute, 0, DateTimeKind.Utc);
        Assert.Equal(available, HappyHourCouponPolicy.IsAvailable(utc));
    }

    [Fact]
    public async Task DiscountExcludesComboSubcategoriesButIncludesOtherItems()
    {
        var menu = new Mock<IMenuRepository>();
        menu.Setup(repo => repo.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), "outlet"))
            .ReturnsAsync(new List<CafeMenuItem>
            {
                new() { Id = "ordinary", SubCategoryId = "food" },
                new() { Id = "combo", SubCategoryId = "combos" },
                new() { Id = "uncategorized" }
            });
        menu.Setup(repo => repo.GetSubCategoriesAsync("outlet"))
            .ReturnsAsync(new List<MenuSubCategory>
            {
                new() { Id = "food", Name = "Meals" },
                new() { Id = "combos", Name = "Chinese COMBOS" }
            });
        var items = new List<OrderItem>
        {
            new() { MenuItemId = "ordinary", Total = 125.05m },
            new() { MenuItemId = "combo", Total = 300m },
            new() { MenuItemId = "uncategorized", Total = 75m }
        };

        await HappyHourCouponPolicy.PopulateEligibilityAsync(menu.Object, "outlet", items);

        Assert.Equal(20.01m, HappyHourCouponPolicy.CalculateDiscount(items));
    }

    [Fact]
    public async Task MissingSubcategoryFailsInsteadOfDiscountingAnUnknownItem()
    {
        var menu = new Mock<IMenuRepository>();
        menu.Setup(repo => repo.GetMenuItemsByIdsAsync(It.IsAny<List<string>>(), "outlet"))
            .ReturnsAsync(new List<CafeMenuItem> { new() { Id = "item", SubCategoryId = "missing" } });
        menu.Setup(repo => repo.GetSubCategoriesAsync("outlet"))
            .ReturnsAsync(new List<MenuSubCategory>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HappyHourCouponPolicy.PopulateEligibilityAsync(menu.Object, "outlet",
                new List<OrderItem> { new() { MenuItemId = "item", Total = 100 } }));
    }

    [Fact]
    public void DineInRecalculatesFromSnapshotsAndExcludesStaffAndCancelledRounds()
    {
        var session = new DineInSession
        {
            CouponCode = "HAPPY10",
            HappyHourEligibility = new Dictionary<string, bool> {
                ["first:item"] = true, ["first:combo"] = false, ["second:item"] = false
            }
        };
        var rounds = new[]
        {
            new Order { Id = "first", Subtotal = 300, Total = 300, Items = new() {
                new() { MenuItemId = "item", Total = 100 },
                new() { MenuItemId = "combo", Total = 200 }
            } },
            new Order { Id = "second", Subtotal = 50, Total = 50, Items = new() {
                new() { MenuItemId = "item", Total = 50 }
            } },
            new Order { Subtotal = 100, Total = 80, IsStaffOrder = true,
                Items = new() { new() { MenuItemId = "item", Total = 100 } } },
            new Order { Subtotal = 100, Total = 100, Status = "cancelled",
                Items = new() { new() { MenuItemId = "item", Total = 100 } } }
        };

        DineInBillTotals.Apply(session, rounds);

        Assert.Equal(10m, session.DiscountAmount);
        Assert.Equal(420m, session.GrandTotal);
    }

    [Fact]
    public void DineInRejectsMissingEligibilityRatherThanDiscountingUnknownItems()
    {
        var session = new DineInSession { CouponCode = "HAPPY10", HappyHourEligibility = new() };
        var order = new Order { Id = "order", Items = new() { new() { MenuItemId = "missing", Total = 100 } } };
        Assert.Throws<InvalidOperationException>(() => DineInBillTotals.Apply(session, new[] { order }));
    }
}
