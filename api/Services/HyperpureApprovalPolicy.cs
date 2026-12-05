using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Cafe.Api.Models;

namespace Cafe.Api.Services;

public static class HyperpureApprovalPolicy
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    public static string Key(string outlet, string supplier, HyperpureDocumentLine line) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{outlet}|{supplier}|{line.Hsn}|{Normalize(line.Description)}|{Normalize(line.InvoiceUnit)}"))).ToLowerInvariant();
    private static string Normalize(string value) =>
        Regex.Replace(value.Trim().ToLowerInvariant(), @"\s+", " ", RegexOptions.None, Timeout);

    public static HyperpureApproval Build(HyperpureDocument document, string outlet,
        IReadOnlyCollection<Inventory> inventory, IReadOnlyCollection<HyperpureMapping> mappings)
    {
        var proposed = new List<HyperpureInventoryOption>();
        var lines = new List<HyperpureApprovalLine>();
        foreach (var line in document.Lines)
        {
            var key = Key(outlet, document.SupplierGstin, line);
            var mapping = mappings.SingleOrDefault(m => m.Id == key);
            var unit = Normalize(line.InvoiceUnit);
            decimal factor = 1;
            string? reason = null;
            var variable = !CanRemember(line);
            if (unit == "kg") unit = "kg";
            else if (unit == "litre") unit = "litre";
            else
            {
                var weights = Regex.Matches(line.Description, @"(?<![\d.])(?<n>\d+(?:\.\d+)?)\s*(?<u>kg|gm|g|ml|litre|litres|l)\b",
                    RegexOptions.IgnoreCase, Timeout);
                var counts = Regex.Matches(line.Description, @"\bpack\s+of\s+(?<n>[1-9]\d*)(?![\d.])\b", RegexOptions.IgnoreCase, Timeout);
                var count = counts.Count == 1 ? counts[0] : Match.Empty;
                var multipack = counts.Count > 1 || Regex.IsMatch(line.Description, @"\d\s*[x×*]\s*\d", RegexOptions.IgnoreCase, Timeout);
                if (!variable && !multipack && weights.Count == 1)
                {
                    var weight = weights[0];
                    factor = decimal.Parse(weight.Groups["n"].Value, CultureInfo.InvariantCulture);
                    var weightUnit = weight.Groups["u"].Value.ToLowerInvariant();
                    unit = weightUnit is "ml" or "l" or "litre" or "litres" ? "litre" : "kg";
                    if (weightUnit is "gm" or "g" or "ml") factor /= 1000;
                    if (count.Success)
                        factor *= decimal.Parse(count.Groups["n"].Value, CultureInfo.InvariantCulture);
                }
                else if (!variable && !multipack && weights.Count == 0 && count.Success)
                {
                    unit = "pc";
                    factor = decimal.Parse(count.Groups["n"].Value, CultureInfo.InvariantCulture);
                }
                else
                {
                    unit = "pc";
                    reason = "Specify the stock unit and exact units per invoice unit; pack size or variable weight is uncertain.";
                }
            }
            var id = key[..24];
            // Exact source identity only, never fuzzy name matching or a global supplier mapping.
            if (mapping != null && !variable)
            {
                var target = inventory.SingleOrDefault(i => i.Id == mapping.InventoryId && i.OutletId == outlet &&
                    i.IsActive && i.Unit == mapping.Unit);
                if (target != null) { id = target.Id!; unit = target.Unit; factor = mapping.Factor; reason = null; }
                else reason = "The remembered mapping is inactive or its stock unit changed. Choose a valid mapping.";
            }
            var existing = inventory.SingleOrDefault(i => i.Id == id && i.OutletId == outlet);
            if (existing?.MergedIntoId != null)
            {
                existing = HyperpureMergePolicy.Resolve(id, outlet, inventory);
                id = existing.Id!;
            }
            if (existing != null && (!existing.IsActive || existing.Unit != unit))
                reason = "The stock item is inactive or its unit changed. Review the mapping.";
            if (factor <= 0 || factor > 1_000_000) reason = "Conversion is outside the supported range.";
            if (existing == null) proposed.Add(new(id, line.Description, unit));
            var quantity = line.InvoiceQuantity * factor;
            lines.Add(new(line.LineNumber, id, unit, factor, quantity,
                quantity > 0 ? line.TotalAmount / quantity : 0, reason != null, reason));
        }
        var reasons = lines.Where(l => l.RequiresReview).Select(l => $"Line {l.LineNumber}: {l.Reason}").ToList();
        if (!document.CanConfirm) reasons.Add("Extraction has blocking validation errors; upload a corrected document.");
        // The document kind itself is informational, not another per-row acknowledgment.
        reasons.AddRange(document.Warnings.Where(w => w.Code is not ("DELIVERY_CHALLAN" or "TAX_INVOICE")).Select(w => w.Message));
        return new(document.CanConfirm && reasons.Count == 0, lines, proposed.DistinctBy(i => i.Id).ToList(), reasons);
    }

    public static bool CanRemember(HyperpureDocumentLine line) => CanRememberDescription(line.Description);

    internal static bool CanRememberDescription(string description) =>
        !Regex.IsMatch(description, @"\b(approx|approximately|variable|average|avg|about)\b|~|\b\d+(?:\.\d+)?\s*(?:(?:kg|gm|g|ml|l|litre)\s*)?(?:[-–]|\bto\b)\s*\d",
            RegexOptions.IgnoreCase, Timeout);
}
