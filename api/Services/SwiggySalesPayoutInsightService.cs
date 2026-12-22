using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Cafe.Api.Models;
using CsvHelper;
using CsvHelper.Configuration;
using MongoDB.Bson;
using OfficeOpenXml;

namespace Cafe.Api.Services;

public sealed class SwiggySalesPayoutInsightService
{
    public SwiggyReport Parse(Stream csv, Stream annexure)
    {
        csv.Position = 0;
        using var reader = new StreamReader(csv, Encoding.UTF8, true, 1024, true);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture) { HasHeaderRecord = false, MissingFieldFound = null, BadDataFound = null };
        using var parser = new CsvParser(reader, config);
        var orders = new Dictionary<string, SwiggyOrder>(StringComparer.OrdinalIgnoreCase);
        var headers = new List<string>();
        DateTime? start = null, end = null;
        var restaurant = "";
        while (parser.Read())
        {
            var row = parser.Record!;
            if (row.Length == 0) continue;
            if (row[0].Trim().Equals("Duration :", StringComparison.OrdinalIgnoreCase) && row.Length >= 3)
            {
                start = Date(row[1]); end = Date(row[2]); continue;
            }
            if (row[0].Trim().Equals("Restaurant Id :", StringComparison.OrdinalIgnoreCase) && row.Length > 1)
            { restaurant = row[1].Trim(); continue; }
            if (Normalize(row[0]) == "orderid" && row.Any(x => Normalize(x) == "orderstatus"))
            { headers = row.ToList(); continue; }
            if (headers.Count == 0 || !Regex.IsMatch(row[0], @"^\d+$")) continue;
            string Field(string name) => headers.FindIndex(h => Normalize(h) == name) is var i && i >= 0 && i < row.Length ? row[i].Trim() : "";
            decimal Amount(string name) => Money(Field(name));
            var id = row[0].Trim();
            if (!orders.TryAdd(id, new SwiggyOrder
            {
                OrderId = id, Status = Field("orderstatus"), Date = Date(Field("orderrelaytimeorderedtime"))?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                AcceptanceTime = Date(Field("orderacceptancetimeplacedtime"))?.ToString("yyyy-MM-dd HH:mm:ss"),
                DeliveryTime = Date(Field("orderdeliverytime"))?.ToString("yyyy-MM-dd HH:mm:ss"),
                CancellationReason = Field("cancelledreason"), PaymentType = "",
                CustomerPaid = Amount("totalbillamountbill"), Tax = Amount("taxrestaurant"), Packaging = Amount("packingcharge"),
                Discount = Amount("restauranttradediscount") + Amount("restaurantcoupondiscountshare"),
                Items = ParseItems(row.Skip(headers.Count - 1).Where(x => x.Length > 0))
            })) throw new InvalidOperationException($"Duplicate Swiggy order {id}.");
            if (string.IsNullOrWhiteSpace(orders[id].Date)) throw new InvalidOperationException($"Swiggy order {id} has no valid order date.");
        }
        if (headers.Count == 0 || orders.Count == 0) throw new InvalidOperationException("The Swiggy order CSV has no order header or orders.");
        if (!start.HasValue || !end.HasValue || end < start) throw new InvalidOperationException("The Swiggy CSV must contain a valid Duration range.");
        var report = new SwiggyReport { StartDate = start.Value.ToString("yyyy-MM-dd"), EndDate = end.Value.ToString("yyyy-MM-dd"), RestaurantId = restaurant };
        ReadAnnexure(annexure, orders, report, start.Value.Year);
        if (report.RestaurantId.Length > 0 && restaurant.Length > 0 && report.RestaurantId != restaurant)
            throw new InvalidOperationException("The CSV and annexure belong to different Swiggy restaurants.");
        foreach (var order in orders.Values)
        {
            if (order.ItemTotal == 0) order.ItemTotal = order.Items.Sum(i => i.Price);
            order.CsvPayout = order.ItemTotal;
        }
        return Build(orders.Values, report, start.Value, end.Value);
    }

    private static void ReadAnnexure(Stream stream, Dictionary<string, SwiggyOrder> orders, SwiggyReport report, int year)
    {
        stream.Position = 0;
        using var package = new ExcelPackage(stream);
        var sheet = package.Workbook.Worksheets.FirstOrDefault(s => s.Name.Equals("Order Level", StringComparison.OrdinalIgnoreCase));
        if (sheet?.Dimension == null) throw new InvalidOperationException("The Swiggy annexure must contain an Order Level sheet.");
        var header = Enumerable.Range(1, Math.Min(20, sheet.Dimension.Rows)).Select(r => (Row: r, Map: Headers(sheet, r)))
            .FirstOrDefault(h => h.Map.ContainsKey("orderid") && h.Map.ContainsKey("netpayoutfororderaftertaxes"));
        if (header.Row == 0) throw new InvalidOperationException("Swiggy annexure order headers were not found.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var row = header.Row + 1; row <= sheet.Dimension.Rows; row++)
        {
            string Text(string key) => header.Map.TryGetValue(key, out var col) ? sheet.Cells[row, col].Text?.Trim() ?? "" : "";
            decimal Amount(string key) => Money(Text(key));
            var id = Text("orderid");
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!Regex.IsMatch(id, @"^\d+$")) continue;
            if (!seen.Add(id)) throw new InvalidOperationException($"Duplicate Swiggy annexure order {id}.");
            if (!orders.TryGetValue(id, out var order))
                throw new InvalidOperationException($"Swiggy annexure order {id} is missing from the order CSV.");
            order.Status = Text("orderstatus");
            order.PaymentType = Text("orderpaymenttype");
            order.Distance = Amount("lastmileinkm");
            order.ItemTotal = Amount("itemtotal");
            order.Packaging = Amount("packagingcharges");
            order.Discount = Amount("restaurantdiscountshare");
            order.Tax = Amount("gstcollected");
            order.CustomerPaid = Amount("totalcustomerpaid");
            order.Commission = Amount("commission");
            order.Fees = Amount("totalswiggyfees");
            order.TaxesDeducted = Amount("totaltaxes");
            order.Payout = Amount("netpayoutfororderaftertaxes");
        }
        if (seen.Count == 0) throw new InvalidOperationException("The Swiggy annexure contains no order payouts.");
        var missing = orders.Keys.Except(seen, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0) throw new InvalidOperationException($"Swiggy annexure is missing CSV order(s): {string.Join(", ", missing)}.");
        var summary = package.Workbook.Worksheets.FirstOrDefault(s => s.Name.Equals("Summary", StringComparison.OrdinalIgnoreCase));
        if (summary?.Dimension != null)
        {
            foreach (var row in Enumerable.Range(1, summary.Dimension.Rows))
            {
                var label = summary.Cells[row, 2].Text?.Trim() ?? "";
                var value = summary.Cells[row, 3].Text?.Trim() ?? "";
                if (label.StartsWith("Rest. ID", StringComparison.OrdinalIgnoreCase))
                    report.RestaurantId = Regex.Match(label, @"\d+").Value;
                if (label.Equals("Payout Period", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = value.Split('-', StringSplitOptions.TrimEntries);
                    if (parts.Length == 2)
                    {
                        var start = Date(parts[0] + " " + year); var end = Date(parts[1] + " " + year);
                        if (start.HasValue && start.Value.Month == 12 && end.HasValue && end.Value.Month == 1) end = end.Value.AddYears(1);
                        if (start.HasValue && end.HasValue && start.Value.Date == DateTime.Parse(report.StartDate) && end.Value.Date == DateTime.Parse(report.EndDate)) { }
                        else throw new InvalidOperationException("The Swiggy CSV and annexure payout periods do not match.");
                    }
                }
                if (label.Equals("Payout Settlement Date", StringComparison.OrdinalIgnoreCase))
                    report.SettlementDate = Date(value + " " + year)?.ToString("yyyy-MM-dd");
                if (label.Equals("Total Payout", StringComparison.OrdinalIgnoreCase)) report.BankPayout = Money(value);
                if (label.Equals("Bank UTR", StringComparison.OrdinalIgnoreCase)) report.Utr = value;
            }
        }
        var breakup = package.Workbook.Worksheets.FirstOrDefault(s => s.Name.Equals("Payout Breakup", StringComparison.OrdinalIgnoreCase));
        if (breakup?.Dimension != null)
        {
            foreach (var row in Enumerable.Range(1, breakup.Dimension.Rows))
            {
                var label = breakup.Cells[row, 3].Text?.Trim() ?? "";
                var amount = Money(breakup.Cells[row, 6].Text);
                if (label.StartsWith("Growth Investment In Ads", StringComparison.OrdinalIgnoreCase))
                    report.Adjustments.Add(new SwiggyAdjustment { Type = "Ads", Amount = amount, Settled = amount });
                if (label.StartsWith("Other Charges and Refunds", StringComparison.OrdinalIgnoreCase))
                    report.Adjustments.Add(new SwiggyAdjustment { Type = "Other charges and refunds", Amount = amount, Settled = amount });
            }
        }
        var adjustments = package.Workbook.Worksheets.FirstOrDefault(s => s.Name.StartsWith("Growth Investments", StringComparison.OrdinalIgnoreCase));
        if (adjustments?.Dimension != null)
        {
            var ads = false;
            foreach (var row in Enumerable.Range(1, adjustments.Dimension.Rows))
            {
                var label = adjustments.Cells[row, 1].Text?.Trim() ?? "";
                if (label.StartsWith("Ads Investments Details", StringComparison.OrdinalIgnoreCase)) ads = true;
                if (label.Length == 0 || label.StartsWith("Total ", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Adjustment Type", StringComparison.OrdinalIgnoreCase)
                    || label.StartsWith("Adjustments ", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Investments ", StringComparison.OrdinalIgnoreCase)
                    || label.StartsWith("How to ", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Recovery", StringComparison.OrdinalIgnoreCase)) continue;
                var offset = ads ? 2 : 0;
                var total = Money(adjustments.Cells[row, 2 + offset].Text);
                var settled = Money(adjustments.Cells[row, 3 + offset].Text);
                var outstanding = Money(adjustments.Cells[row, 4 + offset].Text);
                if (total == 0 && settled == 0 && outstanding == 0) continue;
                var type = ads ? "Ads" : "Other charges and refunds";
                var matching = report.Adjustments.FirstOrDefault(a => a.Type == type && a.Reference == null);
                if (matching != null) report.Adjustments.Remove(matching);
                report.Adjustments.Add(new SwiggyAdjustment { Type = type, Amount = total, Settled = settled, Outstanding = outstanding,
                    PeriodStart = Date(adjustments.Cells[row, 5 + offset].Text)?.ToString("yyyy-MM-dd"),
                    PeriodEnd = Date(adjustments.Cells[row, 6 + offset].Text)?.ToString("yyyy-MM-dd"),
                    Reference = adjustments.Cells[row, 7 + offset].Text?.Trim(), Notes = adjustments.Cells[row, 8 + offset].Text?.Trim() });
            }
        }
        if (report.BankPayout.HasValue && report.BankPayout != Round(orders.Values.Sum(o => o.Payout ?? 0) + report.Adjustments.Sum(a => a.Settled)))
            throw new InvalidOperationException("Swiggy bank payout does not reconcile with order payouts and settled adjustments.");
    }

    public SwiggyReport Range(IReadOnlyList<SwiggyReportRecord> records, DateTime start, DateTime end)
    {
        if (end < start) throw new ArgumentException("End date must be on or after start date.");
        var sources = records.Where(r => r.PeriodStartDate <= end.Date && r.PeriodEndDate >= start.Date)
            .OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id).ToList();
        var covered = start.Date.AddDays(-1);
        foreach (var source in sources.OrderBy(r => r.PeriodStartDate))
        {
            if (source.PeriodStartDate > covered.AddDays(1)) break;
            if (source.PeriodEndDate > covered) covered = source.PeriodEndDate;
        }
        if (covered < end.Date) throw new InvalidOperationException($"No Swiggy report coverage from {covered.AddDays(1):yyyy-MM-dd}. Upload both reports for these dates.");
        var parsed = sources.Select(r => System.Text.Json.JsonSerializer.Deserialize<SwiggyReport>(r.Data.ToJson(
            new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson })) ?? new SwiggyReport()).ToList();
        var orders = parsed.SelectMany(r => r.Orders).DistinctBy(o => o.OrderId, StringComparer.OrdinalIgnoreCase)
            .Where(o => DateTime.Parse(o.Date).Date >= start.Date && DateTime.Parse(o.Date).Date <= end.Date).ToList();
        var complete = sources.OrderBy(r => r.PeriodStartDate).ToList();
        var full = complete.All(r => r.PeriodStartDate >= start.Date && r.PeriodEndDate <= end.Date)
            && !complete.Zip(complete.Skip(1)).Any(p => p.First.PeriodEndDate >= p.Second.PeriodStartDate);
        var report = new SwiggyReport { Adjustments = full ? parsed.SelectMany(r => r.Adjustments).ToList() : [] };
        if (full && parsed.Count == 1) { report.BankPayout = parsed[0].BankPayout; report.Utr = parsed[0].Utr; report.SettlementDate = parsed[0].SettlementDate; }
        return Build(orders, report, start, end);
    }

    private static SwiggyReport Build(IEnumerable<SwiggyOrder> source, SwiggyReport report, DateTime start, DateTime end)
    {
        report.StartDate = start.ToString("yyyy-MM-dd"); report.EndDate = end.ToString("yyyy-MM-dd");
        report.Orders = source.OrderBy(o => o.Date).ToList();
        var delivered = report.Orders.Where(o => o.Status.Equals("delivered", StringComparison.OrdinalIgnoreCase)).ToList();
        var items = new Dictionary<string, SwiggyItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var order in delivered)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in order.Items)
            {
                if (!items.TryGetValue(item.Name, out var value)) items[item.Name] = value = new() { Name = item.Name };
                value.Quantity += item.Quantity; value.Price += item.Price; if (seen.Add(item.Name)) value.Orders++;
            }
        }
        report.Items = items.Values.OrderByDescending(i => i.Quantity).ThenBy(i => i.Name).ToList();
        var deductions = report.Adjustments.Where(a => a.Settled < 0).Sum(a => -a.Settled);
        var additions = report.Adjustments.Where(a => a.Settled > 0).Sum(a => a.Settled);
        report.Summary = new SwiggySummary { Orders = report.Orders.Count, Delivered = delivered.Count, Cancelled = report.Orders.Count - delivered.Count,
            ItemTotal = delivered.Sum(o => o.ItemTotal), Packaging = delivered.Sum(o => o.Packaging), Discount = delivered.Sum(o => o.Discount),
            Tax = delivered.Sum(o => o.Tax), CustomerPaid = delivered.Sum(o => o.CustomerPaid), Commission = delivered.Sum(o => o.Commission),
            Fees = delivered.Sum(o => o.Fees), TaxesDeducted = delivered.Sum(o => o.TaxesDeducted), OrderPayout = report.Orders.Sum(o => o.Payout ?? 0),
            Deductions = deductions, Additions = additions, NetPayout = report.BankPayout ?? (report.Adjustments.Count > 0 ? Round(report.Orders.Sum(o => o.Payout ?? 0) - deductions + additions) : null) };
        return report;
    }

    private static List<SwiggyItem> ParseItems(IEnumerable<string> raw)
    {
        var items = new List<SwiggyItem>();
        foreach (var value in raw)
        {
            var parts = value.Split('_');
            if (parts.Length < 4 || !int.TryParse(parts[2], out var quantity)) continue;
            items.Add(new SwiggyItem { Name = parts[0].Trim(), Quantity = quantity, Price = Money(parts[3].Split('+')[0]) });
        }
        return items;
    }
    private static Dictionary<string, int> Headers(ExcelWorksheet sheet, int row) => Enumerable.Range(1, sheet.Dimension!.Columns)
        .Select(col => (col, name: Normalize(sheet.Cells[row, col].Text))).Where(x => x.name.Length > 0)
        .GroupBy(x => x.name).ToDictionary(g => g.Key, g => g.First().col);
    private static string Normalize(string? value) => Regex.Replace((value ?? "").Split('[')[0], "[^A-Za-z0-9]", "").ToLowerInvariant();
    private static decimal Money(string? value) => decimal.TryParse((value ?? "").Replace(",", "").Replace("₹", "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) ? amount : 0;
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    private static DateTime? Date(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string[] formats = ["yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd-MM-yyyy", "d MMMM yyyy", "dd MMMM yyyy"];
        return DateTime.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date) ? date : null;
    }
}
