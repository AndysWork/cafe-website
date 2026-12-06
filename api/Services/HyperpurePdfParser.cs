using System.Globalization;
using System.Text.RegularExpressions;
using Cafe.Api.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Cafe.Api.Services;

public static class HyperpurePdfParser
{
    public const int MaximumPdfBytes = 5 * 1024 * 1024;
    internal const string Number = @"[\d,]+(?:\.\d+)?";
    internal const string InvoiceUnit = @"Count|Box|Pack|Tray|Kg|Litre";
    internal static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    public static HyperpureDocument Parse(byte[] bytes)
    {
        var (text, pageCount) = Extract(bytes);
        return ParseText(text, pageCount);
    }

    internal static (string Text, int PageCount) Extract(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaximumPdfBytes ||
            !bytes.AsSpan().StartsWith("%PDF-"u8))
            throw new ArgumentException("Upload a PDF no larger than 5 MB.");

        try
        {
            using var pdf = PdfDocument.Open(bytes);
            if (pdf.NumberOfPages is < 1 or > 10)
                throw new ArgumentException("A Hyperpure document must contain 1–10 pages.");
            var pages = pdf.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)).ToArray();
            return (string.Join("\n\f\n", pages), pdf.NumberOfPages);
        }
        catch (ArgumentException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ArgumentException("This PDF could not be read locally. Use an unencrypted, text-based Hyperpure PDF.");
        }
    }

    public static HyperpureDocument ParseText(string text, int pageCount)
    {
        if (text.Length > 500_000)
            throw new ArgumentException("PDF text exceeds the supported size.");
        if (HyperpureInvoicePdfParser.HasInvoiceHeading(text))
            throw new ArgumentException("This file is a supplier invoice, not a delivery challan. Use the Import invoice option.");
        if (!text.Contains("Hyperpure", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains("DELIVERY CHALLAN", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only text-based Hyperpure delivery challans are supported.");

        Match Find(string pattern) => Regex.Match(text, pattern,
            RegexOptions.IgnoreCase | RegexOptions.Multiline, RegexTimeout);
        var order = Find(@"Order\s+No:\s*(?<v>[A-Z0-9-]+)").Groups["v"].Value;
        var gstin = Find(@"GSTIN\s*:\s*(?<v>\d{2}[A-Z0-9]{13})").Groups["v"].Value;
        var dateText = Find(@"Invoice\s+Date\s*:?\s*(?<v>\d{1,2}\s+[A-Za-z]{3}\s+\d{4})").Groups["v"].Value;
        var dateValid = DateTime.TryParseExact(Regex.Replace(dateText, @"\s+", " "),
            ["d MMM yyyy", "dd MMM yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var invoiceDate);
        var missing = new List<string>();
        if (order.Length == 0) missing.Add("order number (Order No)");
        if (gstin.Length == 0) missing.Add("supplier GSTIN");
        if (!dateValid) missing.Add("invoice date (day month year)");
        if (missing.Count > 0)
            throw new ArgumentException($"Could not verify: {string.Join(", ", missing)}. Use the original text-based Hyperpure delivery challan. No stock was changed.");

        var n = Number;
        var pattern = $@"^[ \t]*(?<line>[1-9]\d{{0,2}})\s+(?<name>[^\r\n]+?(?:\r?\n[^\r\n]+?){{0,3}}?)\s+(?<hsn>\d{{6}}\s*\d{{2}})\s+" +
                      $@"(?<qty>{n})\s+(?<price>{n})\s+(?<unit>{InvoiceUnit}|Per\s+piece)\s+" +
                      $@"(?<pre>{n})\s+(?<discount>{n})\s+(?<taxable>{n})\s+" +
                      $@"(?<rates>{n}\s*\+\s*{n}\s*\+\s*{n}\s*\+\s*{n})\s+(?<tax>{n})\s+(?<total>{n})(?=\s|$)";
        text = RepairSplitPageRow(text);
        text = RepairSplitPageHsn(text, pattern);
        var rowRegex = new Regex(pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase, RegexTimeout);
        var rows = new List<HyperpureDocumentLine>();
        foreach (var match in CollectRows(text, rowRegex))
        {
            decimal Value(string key) => Money(match.Groups[key].Value);
            rows.Add(new HyperpureDocumentLine(
                int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture),
                Regex.Replace(match.Groups["name"].Value, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim(),
                Regex.Replace(match.Groups["hsn"].Value, @"\s", "", RegexOptions.None, RegexTimeout),
                Value("qty"), Regex.Replace(match.Groups["unit"].Value, @"\s+", " "),
                Value("price"), Value("pre"), Value("discount"), Value("taxable"), Value("tax"), Value("total")));
        }

        var totals = Find($@"^Total\s+(?<pre>{n})\s+(?<discount>{n})\s+(?<taxable>{n})\s+(?<tax>{n})\s+(?<total>{n})\s*$");
        if (!totals.Success)
        {
            // Some PDFs split the final decimal digit of a totals cell onto the next line.
            var totalsText = Regex.Replace(text,
                @"(?m)^(?<prefix>Total[ \t]+[^\r\n]*\d\.\d)[ \t]*\r?\n[ \t]*(?<digit>\d)(?=[ \t])",
                "${prefix}${digit}", RegexOptions.IgnoreCase, RegexTimeout);
            totals = Regex.Match(totalsText,
                $@"^Total\s+(?<pre>{n})\s+(?<discount>{n})\s+(?<taxable>{n})\s+(?<tax>{n})\s+(?<total>{n})\s*$",
                RegexOptions.IgnoreCase | RegexOptions.Multiline, RegexTimeout);
        }
        var taxSummary = Find($@"^\s*(?<taxable>{n})\s+(?<igst>{n})\s+(?<cess>{n})\s+(?<cgst>{n})\s+(?<sgst>{n})\s+(?<tax>{n})\s*$");
        if (rows.Count == 0 || !totals.Success || !taxSummary.Success)
            throw new ArgumentException("The invoice table or totals could not be extracted completely. No stock was changed.");

        var warnings = new List<HyperpureWarning>
        {
            new("DELIVERY_CHALLAN", "This is a delivery challan, not a tax invoice. Retain the supplier's final tax invoice separately.")
        };
        var valid = rows.Count <= 200 && rows.Select(r => r.LineNumber).SequenceEqual(Enumerable.Range(1, rows.Count));
        if (!valid)
            warnings.Add(new("INCOMPLETE_LINES", "Line numbers are missing, repeated or out of sequence. Import is blocked."));
        decimal Total(string key) => Money(totals.Groups[key].Value);
        // Hyperpure rounds each line's tax after computing its total, so cross-footed
        // figures can drift by up to one paisa per line; stated sums must still match exactly.
        const decimal lineRounding = 0.01m;
        var totalRounding = lineRounding * Math.Max(rows.Count, 1);
        if (rows.Any(r => r.InvoiceQuantity <= 0 ||
                          Math.Abs(r.InvoiceQuantity * r.UnitPrice - r.PreTaxTotal) > 0.02m ||
                          r.PreTaxTotal - r.Discount != r.TaxableAmount ||
                          Math.Abs(r.TaxableAmount + r.TaxAmount - r.TotalAmount) > lineRounding) ||
            rows.Sum(r => r.PreTaxTotal) != Total("pre") ||
            rows.Sum(r => r.Discount) != Total("discount") ||
            rows.Sum(r => r.TaxableAmount) != Total("taxable") ||
            rows.Sum(r => r.TaxAmount) != Total("tax") ||
            rows.Sum(r => r.TotalAmount) != Total("total") ||
            Math.Abs(Total("taxable") + Total("tax") - Total("total")) > totalRounding)
        {
            valid = false;
            warnings.Add(new("TOTALS_MISMATCH", "Extracted line totals do not reconcile with the document. Import is blocked."));
        }
        var cgst = Money(taxSummary.Groups["cgst"].Value);
        var sgst = Money(taxSummary.Groups["sgst"].Value);
        var componentTax = cgst + sgst + Money(taxSummary.Groups["igst"].Value) + Money(taxSummary.Groups["cess"].Value);
        if (componentTax != Total("tax"))
            warnings.Add(new("TAX_COMPONENT_DISCREPANCY",
                $"Tax components total {componentTax:0.00}, but stated tax is {Total("tax"):0.00}. Tax-inclusive line totals are retained without adjustment."));
        if (Math.Abs(Money(taxSummary.Groups["taxable"].Value) - Total("taxable")) > totalRounding ||
            Math.Abs(Money(taxSummary.Groups["tax"].Value) - Total("tax")) > totalRounding)
        {
            valid = false;
            warnings.Add(new("TAX_SUMMARY_MISMATCH", "Tax summary does not match document totals. Import is blocked."));
        }
        return new HyperpureDocument(order.ToUpperInvariant(), invoiceDate.ToString("yyyy-MM-dd"),
            gstin.ToUpperInvariant(), pageCount, Total("taxable"), Total("tax"), Total("total"),
            cgst, sgst, rows, warnings, valid);
    }

    /// <summary>Walks table rows, re-anchoring when a wrapped description swallowed the next numbered row.</summary>
    internal static List<Match> CollectRows(string text, Regex rowRegex)
    {
        var matches = new List<Match>();
        for (var match = rowRegex.Match(text); match.Success;)
        {
            var lineNumber = int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture);
            var name = match.Groups["name"];
            Match? nextRow = null;
            foreach (Match candidate in Regex.Matches(name.Value, @"(?m)^[ \t]*(?<line>[1-9]\d{0,2})[ \t]+",
                         RegexOptions.None, RegexTimeout))
            {
                if (int.Parse(candidate.Groups["line"].Value, CultureInfo.InvariantCulture) != lineNumber + 1) continue;
                var index = name.Index + candidate.Index;
                // A wrapped pack size such as "6 Kg Pack" is not a new numbered row.
                if (Regex.IsMatch(name.Value[candidate.Index..], @"^[ \t]*[1-9]\d{0,2}[ \t]+(?:kg|gm|g|ml|l|litre|litres|pc|pcs)\b",
                    RegexOptions.IgnoreCase, RegexTimeout))
                    continue;
                var possibleRow = rowRegex.Match(text, index);
                if (possibleRow.Success && possibleRow.Index == index)
                {
                    nextRow = possibleRow;
                    break;
                }
            }
            if (nextRow != null)
            {
                match = nextRow;
                continue;
            }
            matches.Add(match);
            match = match.NextMatch();
        }
        return matches;
    }

    internal static decimal Money(string value) =>
        decimal.Parse(value.Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    private static string RepairSplitPageRow(string text)
    {
        var pages = text.Split('\f');
        var n = Number;
        var pattern = $@"^[ \t]*(?<line>[1-9]\d{{0,2}})[ \t]+(?<name>[^\r\n]+?)[ \t]+(?<hsn>\d{{6}})[ \t]+" +
                      $@"(?<values>{n}[ \t]+{n}[ \t]+(?:{InvoiceUnit}|Per[ \t]+piece)[ \t]+{n}[ \t]+{n}[ \t]+{n})[ \t]+" +
                      $@"(?<rates>{n}[ \t]*\+[ \t]*{n}[ \t]*\+[ \t]*{n})[ \t]+(?<tax>{n})[ \t]+(?<total>{n})[ \t]*" +
                      @"(?=\r?\n(?:INVOICE NOT PRINTED[ \t]*\r?\n)?Pg[ \t]+\d+[ \t]+of[ \t]+\d+\s*\z)";
        for (var i = 0; i + 1 < pages.Length; i++)
        {
            var row = Regex.Match(pages[i], pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase, RegexTimeout);
            var continuation = Regex.Match(pages[i + 1],
                $@"\A\s*(?<name>[^\r\n]+?)[ \t]+(?<hsn>\d{{2}})[ \t]+\+(?<cess>{n})[ \t]*(?:\r?\n|$)",
                RegexOptions.IgnoreCase, RegexTimeout);
            if (!row.Success || !continuation.Success) continue;
            var next = Regex.Match(pages[i + 1][continuation.Length..], @"(?m)^[ \t]*(?<line>[1-9]\d{0,2})[ \t]+",
                RegexOptions.None, RegexTimeout);
            if (!next.Success || int.Parse(next.Groups["line"].Value, CultureInfo.InvariantCulture) !=
                int.Parse(row.Groups["line"].Value, CultureInfo.InvariantCulture) + 1)
                continue;
            // The PDF moved the description tail, last two HSN digits and fourth tax rate onto the next page.
            var repaired = $"{row.Groups["line"].Value} {row.Groups["name"].Value} {continuation.Groups["name"].Value} " +
                           $"{row.Groups["hsn"].Value}{continuation.Groups["hsn"].Value} {row.Groups["values"].Value} " +
                           $"{row.Groups["rates"].Value}+{continuation.Groups["cess"].Value} {row.Groups["tax"].Value} {row.Groups["total"].Value}";
            pages[i] = pages[i].Remove(row.Index, row.Length).Insert(row.Index, repaired);
            pages[i + 1] = pages[i + 1].Remove(0, continuation.Length);
        }
        return string.Join("\f", pages);
    }

    private static string RepairSplitPageHsn(string text, string rowPattern)
    {
        var pages = text.Split('\f');
        for (var i = 0; i + 1 < pages.Length; i++)
        {
            var prefixes = Regex.Matches(pages[i], @"(?m)^[ \t]*(?:(?<description>[^\r\n]+?)[ \t]+)?(?<hsn>\d{6})[ \t]*\r?\n(?=Order[ \t]+No:)",
                RegexOptions.IgnoreCase, RegexTimeout);
            if (prefixes.Count != 1) continue;
            var prefix = prefixes[0];
            var previous = Regex.Matches(pages[i][..prefix.Index], rowPattern,
                RegexOptions.Multiline | RegexOptions.IgnoreCase, RegexTimeout).Cast<Match>().LastOrDefault();
            var next = Regex.Match(pages[i + 1],
                $@"\A\s*(?<line>[1-9]\d{{0,2}})[ \t]+(?<name>[^\r\n]+?)[ \t]+(?<suffix>\d{{2}})(?=[ \t]+{Number}[ \t]+{Number}[ \t]+(?:{InvoiceUnit}|Per[ \t]+piece)\b)",
                RegexOptions.IgnoreCase, RegexTimeout);
            if (previous == null || !next.Success ||
                !string.IsNullOrWhiteSpace(pages[i][(previous.Index + previous.Length)..prefix.Index]) ||
                Regex.IsMatch(prefix.Groups["description"].Value, @"^[1-9]\d{0,2}[ \t]+", RegexOptions.None, RegexTimeout) ||
                int.Parse(next.Groups["line"].Value, CultureInfo.InvariantCulture) !=
                int.Parse(previous.Groups["line"].Value, CultureInfo.InvariantCulture) + 1)
                continue;
            var suffixIndex = next.Groups["suffix"].Index;
            pages[i + 1] = pages[i + 1].Insert(suffixIndex, prefix.Groups["hsn"].Value);
            if (prefix.Groups["description"].Success)
                pages[i + 1] = pages[i + 1].Insert(next.Groups["name"].Index, prefix.Groups["description"].Value.Trim() + " ");
            pages[i] = pages[i].Remove(prefix.Index, prefix.Length);
        }
        return string.Join("\n", pages);
    }
}
