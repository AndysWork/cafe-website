using System.Text;
using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Bson;
using OfficeOpenXml;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class SwiggyReportTests
{
    private static readonly string[] CsvHeaders = ["Order ID","Order-status","Order-relay-time(ordered time)","Order-acceptance-time <placed_time>","Order-delivery-time","Total-bill-amount <bill>","Tax Restaurant","Restaurant Trade Discount","Restaurant Coupon Discount Share","Packing-charge","Item1-name_reward_type_quantity_price+Variants+Addons"];
    private static readonly string[] XlsxHeaders = ["Order ID","Order Status","Order Payment Type","Item Total","Packaging Charges","Restaurant Discount Share [3a+3b]","GST Collected","Total Customer Paid [4+5]","Commission","Total Swiggy Fees\n[6+7]","Total Taxes\n[20+21+22]","Net Payout for Order (after taxes)\n[A-B-C-D]","Last Mile (in km)"];

    [Fact]
    public void ParsesOrdersItemsPayoutsAndSettledAdjustmentsSeparately()
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        using var package = new ExcelPackage();
        var summary = package.Workbook.Worksheets.Add("Summary");
        summary.Cells[1, 2].Value = "Rest. ID - 1244250"; summary.Cells[2, 2].Value = "Payout Period"; summary.Cells[2, 3].Value = "01 November - 07 November";
        summary.Cells[3, 2].Value = "Total Payout"; summary.Cells[3, 3].Value = "₹253.28";
        summary.Cells[4, 2].Value = "Bank UTR"; summary.Cells[4, 3].Value = "UTR";
        var breakup = package.Workbook.Worksheets.Add("Payout Breakup");
        breakup.Cells[1, 3].Value = "Growth Investment In Ads"; breakup.Cells[1, 6].Value = -7.08m;
        breakup.Cells[2, 3].Value = "Other Charges and Refunds"; breakup.Cells[2, 6].Value = -1.25m;
        var sheet = package.Workbook.Worksheets.Add("Order Level");
        for (var col = 0; col < XlsxHeaders.Length; col++) sheet.Cells[1, col + 1].Value = XlsxHeaders[col];
        object[] first = ["1","delivered","prepaid",208m,14m,0m,11.1m,233.1m,51.28m,71.32m,11.32m,150.45m,1.051m];
        object[] second = ["2","delivered","prepaid",159m,7m,0m,8.3m,174.3m,38.35m,54.68m,8.47m,111.16m,4.007m];
        for (var col = 0; col < first.Length; col++) { sheet.Cells[2, col + 1].Value = first[col]; sheet.Cells[3, col + 1].Value = second[col]; }
        var csv = new StringBuilder("Swiggy Order Report\nDuration :,2026-11-01,2026-11-07\nRestaurant Id :,1244250\n");
        csv.AppendLine(string.Join(",", CsvHeaders));
        csv.AppendLine("1,delivered,2026-11-04 10:30:04,2026-11-04 10:30:39,2026-11-04 11:26:39,233,11.10,0,0,14,Butter Cheese Grilled Sandwich_NA_1_116,Cheese Grilled Sandwich_NA_1_106");
        csv.AppendLine("2,delivered,2026-11-04 13:57:15,2026-11-04 13:57:40,2026-11-04 14:47:12,174,8.32,0,0,7,Chicken Red Sauce Pasta_NA_1_166");
        using var csvStream = new MemoryStream(Encoding.UTF8.GetBytes(csv.ToString()));
        using var xlsx = new MemoryStream(package.GetAsByteArray());
        var report = new SwiggySalesPayoutInsightService().Parse(csvStream, xlsx);
        Assert.Equal("2026-11-01", report.StartDate); Assert.Equal("2026-11-07", report.EndDate);
        Assert.Equal("1244250", report.RestaurantId); Assert.Equal("UTR", report.Utr);
        Assert.Equal(2, report.Summary.Delivered); Assert.Equal(367m, report.Summary.ItemTotal);
        Assert.Equal(261.61m, report.Summary.OrderPayout); Assert.Equal(253.28m, report.Summary.NetPayout);
        Assert.Equal(8.33m, report.Summary.Deductions); Assert.Equal(3, report.Items.Count);
        Assert.Equal(2, report.Orders[0].Items.Count); Assert.Equal(1.051m, report.Orders[0].Distance);
        Assert.Equal(150.45m, report.Orders[0].Payout);
    }

    [Fact]
    public void RealAttachmentsMatchSwiggyPayoutWhenProvided()
    {
        var csv = Environment.GetEnvironmentVariable("SWIGGY_TEST_CSV"); var xlsx = Environment.GetEnvironmentVariable("SWIGGY_TEST_XLSX");
        if (csv == null || xlsx == null) return;
        using var orders = File.OpenRead(csv); using var annexure = File.OpenRead(xlsx);
        var report = new SwiggySalesPayoutInsightService().Parse(orders, annexure);
        Assert.Equal(2, report.Summary.Delivered); Assert.Equal(367m, report.Summary.ItemTotal);
        Assert.Equal(261.61m, report.Summary.OrderPayout); Assert.Equal(253.28m, report.Summary.NetPayout);
        Assert.Equal(8.33m, report.Summary.Deductions); Assert.Equal(3, report.Items.Count);
    }
}
