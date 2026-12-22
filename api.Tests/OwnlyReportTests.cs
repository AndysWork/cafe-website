using System.Text.Json;
using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Bson;
using OfficeOpenXml;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class OwnlyReportTests
{
    [Fact]
    public void PastOrdersUseItemGrossAsPayoutAndRetainItemsCustomersAndDates()
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        using var package = new ExcelPackage();
        var sheet = package.Workbook.Worksheets.Add("Past Orders");
        string[] headers = ["Order Number", "Order Date", "Status", "Customer Name", "Customer Phone", "Items",
            "Item Gross Value (₹)", "Restaurant Sponsored Discount (₹)", "Packaging Charge (₹)", "Platform Fee (₹)", "Total Tax (₹)", "Total (₹)"];
        for (var col = 0; col < headers.Length; col++) sheet.Cells[1, col + 1].Value = headers[col];
        sheet.Cells[2, 1].Value = "123"; sheet.Cells[2, 2].Value = "21 Dec 2026, 05:02 PM"; sheet.Cells[2, 3].Value = "Delivered";
        sheet.Cells[2, 4].Value = "Customer A"; sheet.Cells[2, 6].Value = "Peri Peri Chicken Bowl x2, Tea x1";
        sheet.Cells[2, 7].Value = "218.00"; sheet.Cells[2, 8].Value = "5.00"; sheet.Cells[2, 10].Value = "20.00";
        sheet.Cells[2, 11].Value = "10.90"; sheet.Cells[2, 12].Value = "228.90";
        sheet.Cells[3, 1].Value = "124"; sheet.Cells[3, 2].Value = "15 Dec 2026, 04:11 PM"; sheet.Cells[3, 3].Value = "Delivered";
        sheet.Cells[3, 4].Value = "Customer B"; sheet.Cells[3, 6].Value = "Tea x1"; sheet.Cells[3, 7].Value = "169.00";
        sheet.Cells[4, 1].Value = "125"; sheet.Cells[4, 2].Value = "16 Dec 2026, 04:11 PM"; sheet.Cells[4, 3].Value = "Cancelled";
        sheet.Cells[4, 7].Value = "100.00";
        using var stream = new MemoryStream(package.GetAsByteArray());
        var result = new OwnlySalesPayoutInsightService().Parse(stream, "past_orders_15Dec_22Dec (2).xlsx");
        Assert.Equal("2026-12-15", result.StartDate);
        Assert.Equal("2026-12-22", result.EndDate);
        Assert.Equal(387m, result.Summary.Payout);
        Assert.Equal(387m, result.Summary.Gross);
        Assert.Equal(2, result.Summary.Delivered);
        Assert.Equal(1, result.Summary.Cancelled);
        Assert.Equal(218m, result.Orders[0].Payout);
        Assert.Equal("Customer A", result.Orders[0].Customer);
        Assert.Equal(2, result.Orders[0].Items[0].Quantity);
        Assert.Equal(2, result.Items.Single(i => i.Name == "Tea").Quantity);
        Assert.Equal(result.Summary.Payout, result.Items.Sum(i => i.Revenue));
        Assert.Equal(2, result.Customers.Count);
    }

    [Fact]
    public void RangesDeduplicateLatestUploadsAndDoNotProrateMissingCoverage()
    {
        var service = new OwnlySalesPayoutInsightService();
        OwnlyReportRecord Record(string id, int updated, params OwnlyOrder[] orders) => new()
        {
            Id = id, UpdatedAt = new DateTime(2026, 12, updated), PeriodStartDate = new DateTime(2026, 12, 15),
            PeriodEndDate = new DateTime(2026, 12, 22),
            Data = BsonDocument.Parse(JsonSerializer.Serialize(new OwnlyReport { Orders = orders.ToList() }))
        };
        OwnlyOrder Order(string id, int day, int payout) => new() { OrderId = id, Date = $"2026-12-{day} 12:00:00", ItemGross = payout, Status = "Delivered" };
        var older = Record("a", 1, Order("same", 20, 100));
        var latest = Record("b", 2, Order("same", 21, 200), Order("other", 22, 50));
        var range = service.Range([older, latest], new DateTime(2026, 12, 20), new DateTime(2026, 12, 22));
        Assert.Equal(250m, range.Summary.Payout);
        Assert.Equal(2, range.Summary.Orders);
        Assert.Throws<InvalidOperationException>(() => service.Range([], new DateTime(2026, 12, 15), new DateTime(2026, 12, 22)));
    }
}
