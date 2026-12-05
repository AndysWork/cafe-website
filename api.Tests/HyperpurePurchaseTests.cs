using System.Net;
using System.Reflection;
using Azure.Core.Serialization;
using Cafe.Api.Functions;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Moq;
using System.Text.Json;
using Xunit;

namespace Cafe.Api.Tests;

public class HyperpurePurchaseTests
{
    private const string Outlet = "507f1f77bcf86cd799439011";
    private const string InventoryId = "507f1f77bcf86cd799439012";
    internal const string Text = """
        Order No: TEST-ORDER-001
        DELIVERY CHALLAN
        Shipped From: Zomato Hyperpure Private Limited
        GSTIN : 19AAAAA0000A1Z5
        Invoice Date
        01 Dec 2026
        1 Corn Flour, 500 gm 110812
        00 4 49 Count 196 4 192 2.5+2.5+0
        +0 9.6 201.6
        Packaging Material
        2 Wooden Fork (Pack of
        100) 441990
        90 4 53.26 Pack 213.04 17.04 196 2.5+2.5+0
        +0 9.8 205.8
        Total 409.04 21.04 388 19.4 407.4
        Total Taxable Amount(in
        Rs) IGST Amount CESS Amount CGST Amount SGST Amount Total Tax Amount
        388 0 0 9.71 9.71 19.4
        """;

    [Fact]
    public void Parser_ExtractsWrappedRowsAndFlagsTaxComponentDiscrepancy()
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        Assert.True(doc.CanConfirm);
        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal("Corn Flour, 500 gm", doc.Lines[0].Description);
        Assert.Equal("11081200", doc.Lines[0].Hsn);
        Assert.Equal(4m, doc.Lines[0].InvoiceQuantity);
        Assert.Equal(407.4m, doc.PayableAmount);
        Assert.Equal("2026-12-01", doc.InvoiceDate);
        Assert.Contains(doc.Warnings, w => w.Code == "TAX_COMPONENT_DISCREPANCY");
    }

    [Fact]
    public void PriceInsights_CompareDistinctPurchasesByDocumentDateAndKeepUnitsSeparate()
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        HyperpurePurchaseHistoryItem Purchase(string id, string date, decimal cost, string unit = "kg", string destination = "hyperpure") =>
            new(id, Outlet, "confirmed", "test.pdf", id, doc with { InvoiceDate = date, OrderNumber = id },
                new("actor", DateTimeOffset.Parse("2026-12-01T00:00:00Z"), cost,
                    [new(1, InventoryId, unit, 4, .5m, 2, cost, cost / 2, null, null)]), destination);
        var result = HyperpurePurchaseService.BuildPriceInsights([
            Purchase("new", "2026-12-01", 220), Purchase("old", "2026-11-01", 200),
            Purchase("different-unit", "2026-12-02", 300, "pc"),
            Purchase("legacy", "2026-12-03", 400, "kg", "main")
        ]);
        var comparison = Assert.Single(result.Items, i => i.Unit == "kg" && i.StockDestination == "hyperpure");
        Assert.Equal(110m, comparison.LatestCost);
        Assert.Equal(100m, comparison.PreviousCost);
        Assert.Equal("new", comparison.LatestOrderNumber);
        Assert.Equal("old", comparison.PreviousOrderNumber);
        Assert.Null(Assert.Single(result.Items, i => i.Unit == "pc").PreviousCost);
        Assert.Null(Assert.Single(result.Items, i => i.StockDestination == "main").PreviousCost);
    }

    [Fact]
    public void Parser_ReconcilesWrappedDecimalDigitInTotals()
    {
        var text = Text.Replace("Total 409.04 21.04 388 19.4 407.4",
            "Total 409.04 21.0\n4 388 19.4 407.4");
        var doc = HyperpurePdfParser.ParseText(text, 2);
        Assert.True(doc.CanConfirm);
        Assert.Equal(407.4m, doc.PayableAmount);
        Assert.Equal(2, doc.Lines.Count);
        Assert.False(HyperpurePdfParser.ParseText(text.Replace("21.0\n4", "21.0\n5"), 2).CanConfirm);
    }

    [Fact]
    public void Parser_ReassemblesHsnSplitAcrossPageBoundaryWithoutMergingItems()
    {
        var text = Text.Replace("\r\n", "\n").Replace(
            "Packaging Material\n2 Wooden Fork (Pack of\n100) 441990\n90 4 53.26 Pack",
            "441990\nOrder No: TEST-ORDER-001\nPg 1 of 2\n\f\n2 Wooden Fork (Pack of 100) 90 4 53.26 Pack");
        Assert.Contains("\f", text);
        var doc = HyperpurePdfParser.ParseText(text, 2);
        Assert.True(doc.CanConfirm);
        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal("Wooden Fork (Pack of 100)", doc.Lines[1].Description);
        Assert.Equal("44199090", doc.Lines[1].Hsn);
        Assert.Equal(205.8m, doc.Lines[1].TotalAmount);
    }

    [Fact]
    public void Parser_ReassemblesDescriptionAndHsnSplitAcrossPageBoundary()
    {
        var text = Text.Replace("\r\n", "\n").Replace(
            "Packaging Material\n2 Wooden Fork (Pack of\n100) 441990\n90 4 53.26 Pack",
            "Mixed Peppers, 1.9 - 070960\nOrder No: TEST-ORDER-001\nPg 1 of 2\n\f\n2 2.1 Kg 90 4 53.26 Pack");
        var doc = HyperpurePdfParser.ParseText(text, 2);
        Assert.True(doc.CanConfirm);
        var line = doc.Lines[1];
        Assert.Equal("Mixed Peppers, 1.9 - 2.1 Kg", line.Description);
        Assert.Equal("07096090", line.Hsn);
        Assert.Equal(205.8m, line.TotalAmount);
        Assert.False(HyperpureApprovalPolicy.CanRemember(line));
    }

    [Fact]
    public void Parser_DoesNotRepairPageBoundaryWithAmbiguousDescription()
    {
        var text = Text.Replace("\r\n", "\n").Replace(
            "Packaging Material\n2 Wooden Fork (Pack of\n100) 441990\n90 4 53.26 Pack",
            "Category\nMixed Peppers, 1.9 - 070960\nOrder No: TEST-ORDER-001\nPg 1 of 2\n\f\n2 2.1 Kg 90 4 53.26 Pack");
        Assert.False(HyperpurePdfParser.ParseText(text, 2).CanConfirm);
    }

    [Fact]
    public void Parser_DoesNotMergeNumberedRowsWhenHsnIsMissing()
    {
        var text = Text.Replace("\r\n", "\n").Replace("110812\n00 4 49 Count", "00 4 49 Count");
        Assert.DoesNotContain("110812", text);
        var doc = HyperpurePdfParser.ParseText(text, 2);
        Assert.False(doc.CanConfirm);
        Assert.DoesNotContain(doc.Lines, line => line.Description.Contains("2 Wooden", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_RejectsAmbiguousPageBoundary()
    {
        var text = Text.Replace("\r\n", "\n").Replace(
            "Packaging Material\n2 Wooden Fork (Pack of\n100) 441990\n90 4 53.26 Pack",
            "441990\nOrder No: TEST-ORDER-001\n123456\nOrder No: TEST-ORDER-001\n\f\n2 Wooden Fork (Pack of 100) 90 4 53.26 Pack");
        Assert.Contains("\f", text);
        var doc = HyperpurePdfParser.ParseText(text, 2);
        Assert.False(doc.CanConfirm);
    }

    [Theory]
    [InlineData("196 4 192", "196 4 191")]
    [InlineData("2 Wooden", "3 Wooden")]
    [InlineData("Total 409.04 21.04 388 19.4 407.4", "Total 409.04 21.04 388 19.4 408.4")]
    public void Parser_BlocksIncompleteOrUnreconciledExtraction(string from, string to)
    {
        Assert.False(HyperpurePdfParser.ParseText(Text.Replace(from, to), 2).CanConfirm);
    }

    [Fact]
    public void Parser_RejectsScannedUnsupportedAndMalformedFiles()
    {
        Assert.Throws<ArgumentException>(() => HyperpurePdfParser.Parse([1, 2, 3]));
        Assert.Throws<ArgumentException>(() => HyperpurePdfParser.ParseText("scanned image", 1));
        Assert.Throws<ArgumentException>(() => HyperpurePdfParser.ParseText(Text.Replace("Order No:", "Reference:"), 2));
    }

    [Fact]
    public void ReceiptJson_CannotTreatOmittedQuantityAsAnExplicitZeroReceipt()
    {
        const string json = """
            {"lineNumber":1,"inventoryUnitsPerInvoiceUnit":0,"quantityVerified":true,
             "conversionVerified":false,"notes":"Not delivered"}
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HyperpureReceiptLineRequest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }));
    }

    [Fact]
    public void PartialReceipt_ProrizatesTaxInclusiveCostBeforeUnitConversion()
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        var lines = Calculate(doc, Request(doc));
        Assert.Equal(1m, lines[0].InventoryQuantity); // two 500g invoice units
        Assert.Equal(100.80m, lines[0].ReceivedCost);
        Assert.Equal(100.80m, lines[0].CostPerInventoryUnit);
        Assert.Equal(0m, lines[1].ReceivedCost);
        Assert.Equal(201.6m, doc.Lines[0].TotalAmount);
    }

    [Theory]
    [InlineData(false, true, 0.5, 2)]
    [InlineData(true, false, 0.5, 2)]
    [InlineData(true, true, 0, 2)]
    [InlineData(true, true, 0.5, 5)]
    [InlineData(true, true, 0.5, -1)]
    public void Receipt_RequiresVerifiedQuantityAndConversion(bool quantityVerified, bool conversionVerified, double factor, double quantity)
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        var req = Request(doc);
        req.Lines[0] = req.Lines[0] with
        {
            QuantityVerified = quantityVerified, ConversionVerified = conversionVerified,
            InventoryUnitsPerInvoiceUnit = (decimal)factor, ReceivedInvoiceQuantity = (decimal)quantity
        };
        Assert.Throws<ArgumentException>(() => Calculate(doc, req));
    }

    [Fact]
    public void Receipt_RejectsWrongOutletUnitMissingRowsAndUnacknowledgedWarnings()
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        var req = Request(doc);
        var foreignTarget = Target();
        foreignTarget.OutletId = "507f1f77bcf86cd799439099";
        Assert.Throws<ArgumentException>(() => HyperpureReceiptPolicy.ValidateAndCalculate(doc, req,
            [foreignTarget], Outlet));
        req.Lines[0] = req.Lines[0] with { InventoryUnit = "gm" };
        Assert.Throws<ArgumentException>(() => Calculate(doc, req));
        req = Request(doc);
        req.Lines.RemoveAt(1);
        Assert.Throws<ArgumentException>(() => Calculate(doc, req));
        req = Request(doc) with { AcknowledgedWarningCodes = [] };
        Assert.Throws<ArgumentException>(() => Calculate(doc, req));
    }

    [Fact]
    public void Receipt_RequiresExplanationForUnreceivedLinesAndAtLeastOneReceipt()
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        var req = Request(doc);
        req.Lines[1] = req.Lines[1] with { Notes = null };
        Assert.Throws<ArgumentException>(() => Calculate(doc, req));
        req = Request(doc);
        req.Lines[0] = req.Lines[0] with { ReceivedInvoiceQuantity = 0, Notes = "Rejected" };
        Assert.Throws<ArgumentException>(() => Calculate(doc, req));
    }

    [Fact]
    public void StockUpdate_PreservesInitialStockAndExactBatchPurchaseAmount()
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        var received = Calculate(doc, Request(doc))[0];
        var target = Target();
        target.CurrentStock = 2m;
        target.CostPerUnit = 80m;
        target.TotalValue = 160m;
        var transaction = HyperpureReceiptPolicy.ApplyReceipt(target, received, doc.OrderNumber, "actor", DateTime.UtcNow);
        Assert.Equal(3m, target.CurrentStock);
        Assert.Equal(260.80m, target.TotalValue);
        Assert.Equal(2, target.Batches.Count);
        Assert.Equal(100.80m, target.Batches[1].PurchasePrice);
        Assert.Equal(100.80m, transaction.TotalCost);
        Assert.Equal(Outlet, transaction.OutletId);
        Assert.Equal("actor", transaction.PerformedBy);
    }

    [Fact]
    public void ImportAudit_RoundTripsExactDecimalAndOriginalReviewThroughBson()
    {
        var doc = HyperpurePdfParser.ParseText(Text, 2);
        var req = Request(doc);
        var record = new HyperpurePurchaseImport
        {
            Id = "stable-id", OutletId = Outlet, OriginalPdf = [1, 2, 3], Document = doc,
            Review = req, ConfirmationHash = "receipt-hash",
            Confirmation = new("actor", DateTimeOffset.UtcNow, 100.80m, Calculate(doc, req))
        };
        var restored = BsonSerializer.Deserialize<HyperpurePurchaseImport>(record.ToBson());
        Assert.Equal(201.6m, restored.Document.Lines[0].TotalAmount);
        Assert.Equal(100.80m, restored.Confirmation!.ReceivedTotal);
        Assert.Equal(0.5m, restored.Review!.Lines[0].InventoryUnitsPerInvoiceUnit);
        Assert.Equal(record.OriginalPdf, restored.OriginalPdf);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.Created, "/api/inventory/hyperpure/imports/123")]
    [InlineData(HttpStatusCode.NotFound, null)]
    public async Task JsonResponse_SetsStatusAndHeadersBeforeBodyStarts(HttpStatusCode status, string? location)
    {
        var services = new ServiceCollection();
        services.AddOptions<WorkerOptions>().Configure(options =>
            options.Serializer = new JsonObjectSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var context = new Mock<FunctionContext>();
        context.SetupProperty(value => value.InstanceServices, services.BuildServiceProvider());
        var response = new Mock<HttpResponseData>(context.Object);
        var headers = new HttpHeadersCollection();
        var body = new ResponseStartedStream();
        var actualStatus = HttpStatusCode.OK;
        response.SetupGet(value => value.StatusCode).Returns(() => actualStatus);
        response.SetupSet(value => value.StatusCode = It.IsAny<HttpStatusCode>())
            .Callback<HttpStatusCode>(value =>
            {
                if (body.Started) throw new InvalidOperationException("Response has already started.");
                actualStatus = value;
            });
        response.SetupGet(value => value.Headers).Returns(() =>
        {
            if (body.Started) throw new InvalidOperationException("Response has already started.");
            return headers;
        });
        response.SetupGet(value => value.Body).Returns(body);
        var request = new Mock<HttpRequestData>(context.Object);
        request.Setup(value => value.CreateResponse()).Returns(response.Object);

        var method = typeof(HyperpurePurchaseFunction).GetMethod("Json", BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = (Task<HttpResponseData>)method.Invoke(null,
            [request.Object, status, new { message = "ok" }, CancellationToken.None, location])!;
        await result;

        Assert.True(body.Started);
        Assert.Equal(status, actualStatus);
        Assert.Equal("no-store", Assert.Single(headers.GetValues("Cache-Control")));
        if (location != null) Assert.Equal(location, Assert.Single(headers.GetValues("Location")));
        else Assert.False(headers.Contains("Location"));
        body.Position = 0;
        using var json = await JsonDocument.ParseAsync(body);
        Assert.Equal("ok", json.RootElement.GetProperty("message").GetString());
    }

    private sealed class ResponseStartedStream : MemoryStream
    {
        public bool Started { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count > 0) Started = true;
            base.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (count > 0) Started = true;
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!buffer.IsEmpty) Started = true;
            return base.WriteAsync(buffer, cancellationToken);
        }
    }

    private static ConfirmHyperpurePurchaseRequest Request(HyperpureDocument document) => new(
        document.Warnings.Select(w => w.Code).ToList(),
        [
            new(1, InventoryId, "kg", 2m, 0.5m, true, true, null, "Weighed on receipt"),
            new(2, null, null, 0m, 0m, true, false, null, "Not delivered")
        ]);
    private static List<HyperpureReceivedLine> Calculate(HyperpureDocument doc, ConfirmHyperpurePurchaseRequest req) =>
        HyperpureReceiptPolicy.ValidateAndCalculate(doc, req, [Target()], Outlet);
    private static Inventory Target() => new()
    {
        Id = InventoryId, OutletId = Outlet, IngredientName = "Corn flour", Unit = "kg", IsActive = true
    };
}
