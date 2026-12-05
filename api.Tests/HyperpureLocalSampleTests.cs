using Cafe.Api.Services;
using Xunit;
using Xunit.Abstractions;

namespace Cafe.Api.Tests;

public sealed class LocalHyperpureSampleFactAttribute : FactAttribute
{
    public LocalHyperpureSampleFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYPERPURE_SAMPLE_PDF")))
            Skip = "Set HYPERPURE_SAMPLE_PDF to a local original PDF for optional regression validation.";
    }
}

public sealed class LocalHyperpureInvoiceSampleFactAttribute : FactAttribute
{
    public LocalHyperpureInvoiceSampleFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYPERPURE_SAMPLE_INVOICE_PDF")))
            Skip = "Set HYPERPURE_SAMPLE_INVOICE_PDF to a local original invoice PDF for optional regression validation.";
    }
}

public sealed class HyperpureLocalSampleTests(ITestOutputHelper output)
{
    [LocalHyperpureSampleFact]
    public void OriginalLocalPdf_ParsesAndProducesSafeApprovalPlan()
    {
        var path = Environment.GetEnvironmentVariable("HYPERPURE_SAMPLE_PDF")!;
        Assert.False(path.StartsWith(@"\\", StringComparison.Ordinal));
        var document = HyperpurePdfParser.Parse(File.ReadAllBytes(path));
        Assert.True(document.CanConfirm);
        Assert.NotEmpty(document.Lines);
        var approval = HyperpureApprovalPolicy.Build(document, "507f1f77bcf86cd799439011", [], []);
        output.WriteLine($"Parsed rows: {document.Lines.Count}; automatic: {approval.Lines.Count(l => !l.RequiresReview)}; held: {approval.Lines.Count(l => l.RequiresReview)}");
        foreach (var line in approval.Lines)
            output.WriteLine($"Line {line.LineNumber}: {document.Lines.Single(l => l.LineNumber == line.LineNumber).Description}; unit={line.InventoryUnit}; factor={line.InventoryUnitsPerInvoiceUnit}; quantity={line.InventoryQuantity}; held={line.RequiresReview}; reason={line.Reason ?? "exact document pack/unit"}");
        foreach (var warning in document.Warnings) output.WriteLine($"Warning: {warning.Code}");
    }

    [LocalHyperpureInvoiceSampleFact]
    public void OriginalLocalInvoicePdf_ParsesAndProducesSafeApprovalPlan()
    {
        var path = Environment.GetEnvironmentVariable("HYPERPURE_SAMPLE_INVOICE_PDF")!;
        Assert.False(path.StartsWith(@"\\", StringComparison.Ordinal));
        var document = HyperpureInvoicePdfParser.Parse(File.ReadAllBytes(path));
        Assert.True(document.CanConfirm);
        Assert.NotEmpty(document.Lines);
        var approval = HyperpureApprovalPolicy.Build(document, "507f1f77bcf86cd799439011", [], []);
        output.WriteLine($"Parsed rows: {document.Lines.Count}; automatic: {approval.Lines.Count(l => !l.RequiresReview)}; held: {approval.Lines.Count(l => l.RequiresReview)}");
        foreach (var line in approval.Lines)
            output.WriteLine($"Line {line.LineNumber}: {document.Lines.Single(l => l.LineNumber == line.LineNumber).Description}; unit={line.InventoryUnit}; factor={line.InventoryUnitsPerInvoiceUnit}; quantity={line.InventoryQuantity}; held={line.RequiresReview}; reason={line.Reason ?? "exact document pack/unit"}");
        foreach (var warning in document.Warnings) output.WriteLine($"Warning: {warning.Code}");
    }
}
