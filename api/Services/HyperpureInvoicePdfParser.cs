using System.Globalization;
using System.Text.RegularExpressions;
using Cafe.Api.Models;

namespace Cafe.Api.Services;

/// <summary>
/// Parses Hyperpure supplier invoices (TAX INVOICE / BILL OF SUPPLY), used when the
/// delivery challan is unavailable. A combined PDF may contain several invoices for
/// one order; their sections are reconciled separately and merged into one document.
/// </summary>
public static class HyperpureInvoicePdfParser
{
    private static readonly TimeSpan RegexTimeout = HyperpurePdfParser.RegexTimeout;

    public static HyperpureDocument Parse(byte[] bytes)
    {
        var (text, pageCount) = HyperpurePdfParser.Extract(bytes);
        return ParseText(text, pageCount);
    }

    internal static bool HasInvoiceHeading(string text) =>
        Regex.IsMatch(text, @"^(?:TAX INVOICE|BILL OF SUPPLY)\b", RegexOptions.Multiline, RegexTimeout);

    public static HyperpureDocument ParseText(string text, int pageCount)
    {
        if (text.Length > 500_000)
            throw new ArgumentException("PDF text exceeds the supported size.");
        // The challan heading is a capitalized line; invoice declarations only mention it in lowercase prose.
        if (Regex.IsMatch(text, @"^DELIVERY CHALLAN\b", RegexOptions.Multiline, RegexTimeout))
            throw new ArgumentException("This file is a delivery challan, not a supplier invoice. Use the challan import option.");
        var headings = Regex.Matches(text, @"^(?:TAX INVOICE|BILL OF SUPPLY)\b", RegexOptions.Multiline, RegexTimeout);
        if (!text.Contains("Hyperpure", StringComparison.OrdinalIgnoreCase) || headings.Count == 0)
            throw new ArgumentException("Only text-based Hyperpure tax invoices or bills of supply are supported.");

        // Group consecutive sections sharing an invoice number, so one invoice spanning pages stays whole.
        var sections = new List<(string InvoiceNumber, string Text)>();
        for (var i = 0; i < headings.Count; i++)
        {
            var start = headings[i].Index;
            var end = i + 1 < headings.Count ? headings[i + 1].Index : text.Length;
            var sectionText = text[start..end];
            var invoiceNumber = Regex.Match(sectionText, @"Invoice\s+Number\s*:?\s*(?<v>[A-Z0-9-]+)",
                RegexOptions.IgnoreCase | RegexOptions.Multiline, RegexTimeout).Groups["v"].Value;
            if (invoiceNumber.Length == 0)
                throw new ArgumentException("Could not verify: invoice number. Use the original text-based Hyperpure invoice. No stock was changed.");
            if (sections.Count > 0 && sections[^1].InvoiceNumber == invoiceNumber)
                sections[^1] = (invoiceNumber, sections[^1].Text + "\n" + sectionText);
            else
                sections.Add((invoiceNumber, sectionText));
        }

        var n = HyperpurePdfParser.Number;
        var pattern = $@"^[ \t]*(?<line>[1-9]\d{{0,2}})\s+(?<name>[^\r\n]+?(?:\r?\n[^\r\n]+?){{0,3}}?)\s+(?<hsn>\d{{8}})\s+" +
                      $@"(?<qty>{n})\s+(?<price>{n})\s+(?<unit>{HyperpurePdfParser.InvoiceUnit}|Per\s+piece)\s+(?<taxable>{n})\s+" +
                      $@"(?<rates>{n}\s*\+\s*{n}\s*\+\s*{n})\s+(?<cgst>{n})\s*\+\s*(?<sgst>{n})\s*\+\s*(?<igst>{n})\s+(?<total>{n})(?=\s|$)";
        var rowRegex = new Regex(pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase, RegexTimeout);

        string order = "", gstin = "", dateText = "";
        var lines = new List<HyperpureDocumentLine>();
        decimal taxableTotal = 0, taxTotal = 0, payableTotal = 0, cgstTotal = 0, sgstTotal = 0;
        var valid = true;
        var warnings = new List<HyperpureWarning>
        {
            new("TAX_INVOICE", "This import uses the supplier invoice; quantities are invoiced amounts, not delivery-checked receipts. Verify received stock against the delivery.")
        };
        void Block(string code, string message)
        {
            valid = false;
            if (warnings.All(w => w.Code != code)) warnings.Add(new(code, message));
        }

        foreach (var (_, sectionText) in sections)
        {
            Match Find(string find) => Regex.Match(sectionText, find,
                RegexOptions.IgnoreCase | RegexOptions.Multiline, RegexTimeout);
            var sectionOrder = Find(@"Order\s+No\.?:?\s*(?<v>[A-Z0-9-]+)").Groups["v"].Value;
            var sectionGstin = Find(@"GSTIN\s*:\s*(?<v>\d{2}[A-Z0-9]{13})").Groups["v"].Value;
            var sectionDate = Find(@"Invoice\s+Date\s*:?\s*(?<v>\d{1,2}\s+[A-Za-z]{3}\s+\d{4})").Groups["v"].Value;
            var missing = new List<string>();
            if (sectionOrder.Length == 0) missing.Add("order number (Order No)");
            if (sectionGstin.Length == 0) missing.Add("supplier GSTIN");
            if (sectionDate.Length == 0) missing.Add("invoice date (day month year)");
            if (missing.Count > 0)
                throw new ArgumentException($"Could not verify: {string.Join(", ", missing)}. Use the original text-based Hyperpure invoice. No stock was changed.");
            if (order.Length == 0) (order, gstin, dateText) = (sectionOrder, sectionGstin, sectionDate);
            else if (sectionOrder != order || sectionGstin != gstin)
                throw new ArgumentException("This file combines invoices from different orders or suppliers. Import one order at a time. No stock was changed.");

            var rows = new List<HyperpureDocumentLine>();
            foreach (var match in HyperpurePdfParser.CollectRows(sectionText, rowRegex))
            {
                decimal Value(string key) => HyperpurePdfParser.Money(match.Groups[key].Value);
                var tax = Value("cgst") + Value("sgst") + Value("igst");
                rows.Add(new HyperpureDocumentLine(
                    int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture),
                    Regex.Replace(match.Groups["name"].Value, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim(),
                    match.Groups["hsn"].Value,
                    Value("qty"), Regex.Replace(match.Groups["unit"].Value, @"\s+", " "),
                    Value("price"), Value("taxable"), 0m, Value("taxable"), tax, Value("total")));
                cgstTotal += Value("cgst");
                sgstTotal += Value("sgst");
            }
            var totals = Regex.Matches(sectionText, $@"^Total\s+(?<taxable>{n})\s+(?<tax>{n})\s+(?<total>{n})\s*$",
                RegexOptions.IgnoreCase | RegexOptions.Multiline, RegexTimeout);
            if (rows.Count == 0 || totals.Count != 1)
                throw new ArgumentException("The invoice table or totals could not be extracted completely. No stock was changed.");

            if (lines.Count + rows.Count > 200 ||
                !rows.Select(r => r.LineNumber).SequenceEqual(Enumerable.Range(1, rows.Count)))
                Block("INCOMPLETE_LINES", "Line numbers are missing, repeated or out of sequence. Import is blocked.");
            decimal Total(string key) => HyperpurePdfParser.Money(totals[0].Groups[key].Value);
            // As on challans, per-line tax is rounded after the total, so cross-footed
            // figures may drift by up to one paisa per line; stated sums must match exactly.
            const decimal lineRounding = 0.01m;
            if (rows.Any(r => r.InvoiceQuantity <= 0 ||
                              Math.Abs(r.InvoiceQuantity * r.UnitPrice - r.TaxableAmount) > 0.02m ||
                              Math.Abs(r.TaxableAmount + r.TaxAmount - r.TotalAmount) > lineRounding) ||
                rows.Sum(r => r.TaxableAmount) != Total("taxable") ||
                rows.Sum(r => r.TaxAmount) != Total("tax") ||
                rows.Sum(r => r.TotalAmount) != Total("total") ||
                Math.Abs(Total("taxable") + Total("tax") - Total("total")) > lineRounding * rows.Count)
                Block("TOTALS_MISMATCH", "Extracted line totals do not reconcile with the document. Import is blocked.");

            var offset = lines.Count;
            lines.AddRange(rows.Select(r => r with { LineNumber = offset + r.LineNumber }));
            taxableTotal += Total("taxable");
            taxTotal += Total("tax");
            payableTotal += Total("total");
        }

        var statedCount = Regex.Match(text, @"Invoice\s+Count\s*:\s*(?<v>\d{1,3})",
            RegexOptions.IgnoreCase, RegexTimeout);
        if (statedCount.Success &&
            int.Parse(statedCount.Groups["v"].Value, CultureInfo.InvariantCulture) != sections.Count)
            Block("INVOICE_COUNT_MISMATCH",
                $"The file states {statedCount.Groups["v"].Value} invoices but {sections.Count} were extracted. Import is blocked.");

        if (!DateTime.TryParseExact(Regex.Replace(dateText, @"\s+", " "),
                ["d MMM yyyy", "dd MMM yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var invoiceDate))
            throw new ArgumentException("Could not verify: invoice date (day month year). Use the original text-based Hyperpure invoice. No stock was changed.");

        return new HyperpureDocument(order.ToUpperInvariant(), invoiceDate.ToString("yyyy-MM-dd"),
            gstin.ToUpperInvariant(), pageCount, taxableTotal, taxTotal, payableTotal,
            cgstTotal, sgstTotal, lines, warnings, valid);
    }
}
