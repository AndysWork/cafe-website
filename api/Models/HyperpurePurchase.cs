using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System.Text.Json.Serialization;

namespace Cafe.Api.Models;

/// <summary>A locally processed, text-based Hyperpure PDF. DocumentType is "challan" (default) or "invoice".</summary>
public sealed record CreateHyperpurePreviewRequest(string FileName, string PdfBase64, string? DocumentType = null);

/// <summary>One whole-document approval, with optional overrides for held rows and warning acknowledgments.</summary>
public sealed record ConfirmHyperpurePurchaseRequest(
    List<string> AcknowledgedWarningCodes = null!, List<HyperpureReceiptLineRequest> Lines = null!);

/// <summary>A corrected row conversion. Received quantity must equal the checked challan's quantity.</summary>
public sealed record HyperpureReceiptLineRequest(
    [property: JsonRequired] int LineNumber, string? InventoryId, string? InventoryUnit,
    [property: JsonRequired] decimal ReceivedInvoiceQuantity,
    [property: JsonRequired] decimal InventoryUnitsPerInvoiceUnit,
    [property: JsonRequired] bool QuantityVerified,
    [property: JsonRequired] bool ConversionVerified, DateTimeOffset? ExpiryDate, string? Notes);

/// <summary>An extraction or reconciliation issue that must be reviewed.</summary>
public sealed record HyperpureWarning(string Code, string Message);

/// <summary>An immutable invoice row; amounts include the supplier's discounts.</summary>
public sealed record HyperpureDocumentLine(
    int LineNumber, string Description, string Hsn, decimal InvoiceQuantity, string InvoiceUnit,
    decimal UnitPrice, decimal PreTaxTotal, decimal Discount, decimal TaxableAmount,
    decimal TaxAmount, decimal TotalAmount);

/// <summary>Extracted checked delivery quantities and document validation results.</summary>
public sealed record HyperpureDocument(
    string OrderNumber, string InvoiceDate, string SupplierGstin, int PageCount,
    decimal TaxableAmount, decimal TotalTaxAmount, decimal PayableAmount,
    decimal CgstAmount, decimal SgstAmount, List<HyperpureDocumentLine> Lines,
    List<HyperpureWarning> Warnings, bool CanConfirm);

/// <summary>An available, outlet-scoped inventory mapping target.</summary>
public sealed record HyperpureInventoryOption(string Id, string Name, string Unit);

/// <summary>Selected Hyperpure items to analyze, without changing stock.</summary>
public sealed record HyperpureItemPreviewRequest(List<string> SourceIds);
/// <summary>An editable AI naming/category proposal; supplier is derived from the original label.</summary>
public sealed record HyperpureItemProposal(string SourceId, string SourceName, string Unit,
    string Name, string Category, string Supplier, string Reason);
/// <summary>AI proposals that require explicit approval before main items are created.</summary>
public sealed record HyperpureItemPreviewResponse(List<HyperpureItemProposal> Items);
/// <summary>Reviewed item definitions. Identical retries use the same key.</summary>
public sealed record HyperpureItemCreationRequest(string IdempotencyKey, List<HyperpureItemProposal> Items);
/// <summary>Created or reused zero-stock main item and its approved source match.</summary>
public sealed record HyperpureCreatedItem(string SourceId, string TargetId, string Name,
    string Category, string Supplier, bool Created);
/// <summary>Durable, outlet-scoped item creation result. No stock is transferred.</summary>
public sealed record HyperpureItemCreationResponse(string Id, List<HyperpureCreatedItem> Items);
public sealed class HyperpureItemCreationAudit
{
    [BsonId] public string Id { get; set; } = "";
    public string OutletId { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public HyperpureItemCreationRequest Request { get; set; } = null!;
    public HyperpureItemCreationResponse Result { get; set; } = null!;
    public string ApprovedBy { get; set; } = "";
    public DateTimeOffset ApprovedAt { get; set; }
}

/// <summary>A same-unit main inventory candidate requiring human review.</summary>
public sealed record HyperpureMainMatchCandidate(string TargetId, string Name, string Reason);
/// <summary>Suggestions and a previously approved, still-valid main inventory match.</summary>
public sealed record HyperpureMainMatchItem(string SourceId, string Name, string Unit,
    string? ApprovedTargetId, List<HyperpureMainMatchCandidate> Candidates);
/// <summary>Outlet-scoped local matching analysis; no stock is changed.</summary>
public sealed record HyperpureMainMatchResponse(List<HyperpureMainMatchItem> Items);
/// <summary>Explicit approval of one main inventory target.</summary>
public sealed record UpdateHyperpureMainMatchRequest(string TargetId);

public sealed class HyperpureMainMatch
{
    [BsonId] public string Id { get; set; } = "";
    public string OutletId { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string Unit { get; set; } = "";
    public string ApprovedBy { get; set; } = "";
    public DateTimeOffset ApprovedAt { get; set; }
}

/// <summary>An outlet inventory snapshot shown during merge review.</summary>
public sealed record HyperpureMergeCandidate(string Id, string Name, string Unit,
    decimal CurrentStock, decimal TotalValue);
/// <summary>A local naming match requiring explicit human review.</summary>
public sealed record HyperpureMergeSuggestion(string CanonicalName, string Reason,
    List<HyperpureMergeCandidate> Items);
/// <summary>Read-only local inventory similarity suggestions.</summary>
public sealed record HyperpureMergeAnalysis(List<HyperpureMergeSuggestion> Suggestions);
/// <summary>One approved same-unit merge; reuse the exact request after uncertainty.</summary>
public sealed record HyperpureMergeRequest(string IdempotencyKey, string TargetId,
    List<string> SourceIds, string CanonicalName);
/// <summary>The committed merge audit, excluding internal request hashes.</summary>
public sealed record HyperpureMergeResponse(string Id, string OutletId, HyperpureMergeRequest Request,
    string PerformedBy, DateTimeOffset CreatedAt, List<HyperpureMergeCandidate> Before)
{
    public static HyperpureMergeResponse From(HyperpureMergeAudit audit) =>
        new(audit.Id, audit.OutletId, audit.Request, audit.PerformedBy, audit.CreatedAt, audit.Before);
}
public sealed class HyperpureMergeAudit
{
    [BsonId] public string Id { get; set; } = "";
    public string OutletId { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public HyperpureMergeRequest Request { get; set; } = null!;
    public string PerformedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public List<HyperpureMergeCandidate> Before { get; set; } = [];
}

/// <summary>The reviewed receipt calculation retained as the purchase audit.</summary>
public sealed record HyperpureReceivedLine(
    int LineNumber, string? InventoryId, string? InventoryUnit, decimal ReceivedInvoiceQuantity,
    decimal InventoryUnitsPerInvoiceUnit, decimal InventoryQuantity, decimal ReceivedCost,
    decimal CostPerInventoryUnit, DateTimeOffset? ExpiryDate, string? Notes);

/// <summary>Committed receipt audit. Receipt amounts are tax-inclusive and proportionate to received quantity.</summary>
public sealed record HyperpureConfirmation(
    string ConfirmedBy, DateTimeOffset ConfirmedAt, decimal ReceivedTotal, List<HyperpureReceivedLine> Lines);

/// <summary>A durable preview or committed purchase receipt.</summary>
public sealed record HyperpurePreviewResponse(
    string Id, string OutletId, string Status, string FileName, string DocumentHash,
    HyperpureDocument Document, List<HyperpureInventoryOption> InventoryOptions,
    HyperpureConfirmation? Confirmation, string StockDestination = "main", HyperpureApproval? Approval = null);

/// <summary>Automatic full-receipt decisions; only held rows need explicit overrides.</summary>
public sealed record HyperpureApproval(bool CanApprove, List<HyperpureApprovalLine> Lines,
    List<HyperpureInventoryOption> ProposedItems, List<string> ReviewReasons);

/// <summary>A proposed conversion; a held conversion must be explicitly resolved before approval.</summary>
public sealed record HyperpureApprovalLine(int LineNumber, string InventoryId, string InventoryUnit,
    decimal InventoryUnitsPerInvoiceUnit, decimal InventoryQuantity, decimal CostPerInventoryUnit,
    bool RequiresReview, string? Reason);

/// <summary>Separate supplier stock and existing main-inventory transfer targets.</summary>
public sealed record HyperpureStockResponse(List<HyperpureStockItem> Items, List<HyperpureInventoryOption> MainInventoryOptions);
/// <summary>Supplier stock valued at tax-inclusive batch costs.</summary>
public sealed record HyperpureStockItem(string Id, string Name, string Unit, decimal CurrentStock,
    decimal CostPerUnit, decimal TotalValue, List<HyperpureStockBatch> Batches);
/// <summary>A supplier lot, including depleted stock. ReceivedDate is its purchase document date (yyyy-MM-dd), or the recorded stock-in date for unlinked legacy lots.</summary>
public sealed record HyperpureStockBatch(string Id, string? BatchNumber, decimal RemainingQuantity,
    decimal CostPerUnit, DateTimeOffset? ExpiryDate, decimal InitialQuantity, string ReceivedDate,
    string? ReferenceNumber);
/// <summary>Transfer matching units from one optional source lot, or FIFO when omitted. Persist the complete request before sending.</summary>
public sealed record CreateHyperpureTransferRequest(string IdempotencyKey, string SourceInventoryId,
    string TargetInventoryId, decimal Quantity, string? Notes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceBatchId = null);
/// <summary>A committed atomic transfer; identical retries return this original audit.</summary>
public sealed record HyperpureTransferResponse(string Id, string IdempotencyKey, string OutletId,
    string SourceInventoryId, string TargetInventoryId, decimal Quantity, string Unit, decimal TotalCost,
    string PerformedBy, DateTimeOffset CreatedAt, List<HyperpureTransferLine> Lines);
/// <summary>Cost-preserving allocation from one source batch.</summary>
public sealed record HyperpureTransferLine(string SourceBatchId, string TargetBatchId, decimal Quantity,
    decimal CostPerUnit, decimal TotalCost);

/// <summary>Completed transfers for the selected outlet, newest first.</summary>
public sealed record HyperpureTransferHistoryResponse(List<HyperpureTransferResponse> Items, long Total, int Page, int PageSize);

/// <summary>Actual unit costs from the latest two distinct purchases of an item.</summary>
public sealed record HyperpurePriceInsight(string InventoryId, string StockDestination, string Name, string Unit,
    string LatestDate, string LatestOrderNumber, decimal LatestCost, string? PreviousDate,
    string? PreviousOrderNumber, decimal? PreviousCost);

/// <summary>Purchase cost comparisons for the selected outlet.</summary>
public sealed record HyperpurePriceInsightsResponse(List<HyperpurePriceInsight> Items);

public sealed class HyperpureMapping
{
    [BsonId] public string Id { get; set; } = "";
    public string OutletId { get; set; } = "";
    public string InventoryId { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Factor { get; set; }
}

public sealed class HyperpureTransfer
{
    [BsonId] public string Id { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public HyperpureTransferResponse Receipt { get; set; } = null!;
}

/// <summary>Previously committed, outlet-scoped purchases, newest first.</summary>
public sealed record HyperpurePurchaseHistoryResponse(
    List<HyperpurePurchaseHistoryItem> Items, long Total, int Page, int PageSize);

/// <summary>A committed purchase with original document rows and received quantities and costs.</summary>
public sealed record HyperpurePurchaseHistoryItem(
    string Id, string OutletId, string Status, string FileName, string DocumentHash,
    HyperpureDocument Document, HyperpureConfirmation? Confirmation, string StockDestination = "main");

public sealed class HyperpurePurchaseImport
{
    [BsonId] public string Id { get; set; } = "";
    public string OutletId { get; set; } = "";
    public string Status { get; set; } = "preview";
    public string FileName { get; set; } = "";
    public string DocumentHash { get; set; } = "";
    public byte[] OriginalPdf { get; set; } = [];
    public HyperpureDocument Document { get; set; } = null!;
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ConfirmedAtUtc { get; set; }
    public string? ConfirmationHash { get; set; }
    public ConfirmHyperpurePurchaseRequest? Review { get; set; }
    public HyperpureConfirmation? Confirmation { get; set; }
    // Missing on historical confirmed imports: those receipts remain in main inventory.
    public string StockDestination { get; set; } = "main";
}
