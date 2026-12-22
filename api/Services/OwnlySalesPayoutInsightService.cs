using System.Globalization;
using System.Text.RegularExpressions;
using Cafe.Api.Models;
using MongoDB.Bson;
using OfficeOpenXml;

namespace Cafe.Api.Services;

public sealed class OwnlySalesPayoutInsightService
{
    public OwnlyReport Parse(Stream stream, string? fileName = null)
    {
        stream.Position = 0;
        using var package = new ExcelPackage(stream);
        var sheet = package.Workbook.Worksheets.FirstOrDefault(s => s.Name.Equals("Past Orders", StringComparison.OrdinalIgnoreCase));
        if (sheet?.Dimension == null) throw new InvalidOperationException("Upload an Ownly Past Orders workbook containing the Past Orders sheet.");
        var header = Enumerable.Range(1, Math.Min(20, sheet.Dimension.Rows))
            .Select(row => (Row: row, Columns: Enumerable.Range(1, sheet.Dimension.Columns)
                .ToDictionary(col => col, col => Normalize(sheet.Cells[row, col].Text))))
            .FirstOrDefault(h => h.Columns.ContainsValue("ordernumber") && h.Columns.ContainsValue("orderdate") && h.Columns.ContainsValue("itemgrossvalue"));
        if (header.Row == 0) throw new InvalidOperationException("Ownly order headers were not found (Order Number, Order Date, Item Gross Value).");
        var columns = header.Columns.GroupBy(c => c.Value).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.First().Key);
        var orders = new List<OwnlyOrder>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var row = header.Row + 1; row <= sheet.Dimension.Rows; row++)
        {
            string Text(string key) => columns.TryGetValue(key, out var col) ? sheet.Cells[row, col].Text?.Trim() ?? "" : "";
            decimal Amount(string key) => Decimal(Text(key));
            var id = Text("ordernumber");
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!ids.Add(id)) throw new InvalidOperationException($"Ownly workbook contains duplicate order {id}.");
            var dateText = Text("orderdate");
            if (!DateTime.TryParseExact(dateText, ["d MMM yyyy, hh:mm tt", "d MMM yyyy, h:mm tt", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"],
                    CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date))
                throw new InvalidOperationException($"Ownly order {id} has an invalid Order Date.");
            var status = Text("status");
            if (string.IsNullOrWhiteSpace(status)) throw new InvalidOperationException($"Ownly order {id} has no status.");
            orders.Add(new OwnlyOrder
            {
                OrderId = id, Date = date.ToString("yyyy-MM-dd HH:mm:ss"), Status = status,
                Customer = Text("customername"), Phone = Text("customerphone"), Items = ParseItems(Text("items")),
                ItemGross = Amount("itemgrossvalue"), Discount = Amount("restaurantsponsoreddiscount"),
                Packaging = Amount("packagingcharge"), PlatformFee = Amount("platformfee"), Tax = Amount("totaltax"), Total = Amount("total")
            });
        }
        if (orders.Count == 0) throw new InvalidOperationException("The Ownly workbook contains no orders.");
        var start = orders.Min(o => DateTime.Parse(o.Date).Date);
        var end = orders.Max(o => DateTime.Parse(o.Date).Date);
        var filename = fileName == null ? null : Regex.Match(fileName, @"(\d{1,2})([A-Za-z]{3})_(\d{1,2})([A-Za-z]{3})");
        if (filename?.Success == true &&
            DateTime.TryParseExact($"{filename.Groups[1].Value} {filename.Groups[2].Value} {start.Year}", "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fileStart) &&
            DateTime.TryParseExact($"{filename.Groups[3].Value} {filename.Groups[4].Value} {end.Year}", "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fileEnd) &&
            fileStart <= start && fileEnd >= end)
        {
            start = fileStart; end = fileEnd;
        }
        return Build(orders, start, end);
    }

    public OwnlyReport Range(IReadOnlyList<OwnlyReportRecord> records, DateTime start, DateTime end)
    {
        if (end < start) throw new ArgumentException("End date must be on or after start date.");
        var sources = records.Where(r => r.PeriodStartDate.Date <= end.Date && r.PeriodEndDate.Date >= start.Date)
            .OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id).ToList();
        var covered = start.Date.AddDays(-1);
        foreach (var source in sources.OrderBy(r => r.PeriodStartDate))
        {
            if (source.PeriodStartDate.Date > covered.AddDays(1)) break;
            if (source.PeriodEndDate.Date > covered) covered = source.PeriodEndDate.Date;
        }
        if (covered < end.Date) throw new InvalidOperationException($"No Ownly order coverage from {covered.AddDays(1):yyyy-MM-dd}. Upload an Ownly Past Orders workbook for these dates.");
        var orders = sources.SelectMany(r => System.Text.Json.JsonSerializer.Deserialize<OwnlyReport>(r.Data.ToJson(
                new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson }))?.Orders
            ?? throw new InvalidOperationException("Saved Ownly report is unreadable. Re-upload it."))
            .DistinctBy(o => o.OrderId, StringComparer.OrdinalIgnoreCase)
            .Where(o => DateTime.Parse(o.Date).Date >= start.Date && DateTime.Parse(o.Date).Date <= end.Date).ToList();
        return Build(orders, start, end);
    }

    public static OwnlyReport Build(IEnumerable<OwnlyOrder> orders, DateTime start, DateTime end)
    {
        var all = orders.ToList();
        var delivered = all.Where(o => o.Status.Equals("Delivered", StringComparison.OrdinalIgnoreCase)).ToList();
        var items = new Dictionary<string, OwnlyItem>(StringComparer.OrdinalIgnoreCase);
        var customers = new Dictionary<string, OwnlyCustomer>(StringComparer.OrdinalIgnoreCase);
        foreach (var order in delivered)
        {
            var quantity = order.Items.Sum(i => i.Quantity);
            var allocated = 0m;
            var runningQuantity = 0;
            var seenItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in order.Items)
            {
                if (!items.TryGetValue(item.Name, out var value)) items[item.Name] = value = new() { Name = item.Name };
                value.Quantity += item.Quantity;
                if (seenItems.Add(item.Name)) value.Orders++;
                if (quantity > 0)
                {
                    runningQuantity += item.Quantity;
                    var cumulative = runningQuantity == quantity ? order.Payout
                        : Math.Round(order.Payout * runningQuantity / quantity, 2, MidpointRounding.AwayFromZero);
                    value.Revenue += cumulative - allocated;
                    allocated = cumulative;
                }
            }
            if (!string.IsNullOrWhiteSpace(order.Customer))
            {
                if (!customers.TryGetValue(order.Customer, out var customer)) customers[order.Customer] = customer = new() { Name = order.Customer };
                customer.Orders++; customer.Payout += order.Payout;
            }
        }
        return new OwnlyReport
        {
            StartDate = start.ToString("yyyy-MM-dd"), EndDate = end.ToString("yyyy-MM-dd"), Orders = all,
            Items = items.Values.OrderByDescending(i => i.Quantity).ThenBy(i => i.Name).ToList(),
            Customers = customers.Values.OrderByDescending(c => c.Orders).ThenByDescending(c => c.Payout).ThenBy(c => c.Name).ToList(),
            Daily = delivered.GroupBy(o => DateTime.Parse(o.Date).Date).OrderBy(g => g.Key).Select(g => new OwnlyDay
                { Date = g.Key.ToString("yyyy-MM-dd"), Orders = g.Count(), Payout = g.Sum(o => o.Payout) }).ToList(),
            Summary = new OwnlySummary
            {
                Orders = all.Count, Delivered = delivered.Count, Cancelled = all.Count - delivered.Count,
                Gross = delivered.Sum(o => o.ItemGross), Payout = delivered.Sum(o => o.Payout),
                Discount = delivered.Sum(o => o.Discount), Packaging = delivered.Sum(o => o.Packaging),
                Tax = delivered.Sum(o => o.Tax), CustomerTotal = delivered.Sum(o => o.Total)
            }
        };
    }

    public static List<OwnlyItem> ParseItems(string raw)
    {
        var result = new List<OwnlyItem>();
        foreach (Match match in Regex.Matches(raw, @"(?:^|,\s*)(.+?)\s+x(\d+)(?=,|$)", RegexOptions.IgnoreCase))
        {
            var name = match.Groups[1].Value.Trim();
            if (name.Length > 0 && int.TryParse(match.Groups[2].Value, out var quantity) && quantity > 0)
                result.Add(new OwnlyItem { Name = name, Quantity = quantity });
        }
        return result;
    }

    private static string Normalize(string? value) => Regex.Replace(value ?? "", "[^A-Za-z0-9]", "").ToLowerInvariant();
    private static decimal Decimal(string? value) => decimal.TryParse((value ?? "").Replace(",", "").Replace("₹", ""),
        NumberStyles.Any, CultureInfo.InvariantCulture, out var number) ? number : 0m;
}
