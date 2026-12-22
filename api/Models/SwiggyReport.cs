using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Cafe.Api.Models;

public sealed class SwiggyReportRecord
{
    [BsonId, BsonRepresentation(BsonType.ObjectId)] public string? Id { get; set; }
    [BsonElement("outletId"), BsonRepresentation(BsonType.ObjectId)] public string OutletId { get; set; } = "";
    [BsonElement("periodStartDate")] public DateTime PeriodStartDate { get; set; }
    [BsonElement("periodEndDate")] public DateTime PeriodEndDate { get; set; }
    [BsonElement("data")] public BsonDocument Data { get; set; } = new();
    [BsonElement("updatedAt")] public DateTime UpdatedAt { get; set; }
    [BsonElement("parsedBy")] public string ParsedBy { get; set; } = "";
}

public sealed class SwiggyReport
{
    public string StartDate { get; set; } = "";
    public string EndDate { get; set; } = "";
    public string RestaurantId { get; set; } = "";
    public string? SettlementDate { get; set; }
    public string? Utr { get; set; }
    public List<SwiggyOrder> Orders { get; set; } = [];
    public List<SwiggyItem> Items { get; set; } = [];
    public List<SwiggyAdjustment> Adjustments { get; set; } = [];
    public decimal? BankPayout { get; set; }
    public SwiggySummary Summary { get; set; } = new();
}

public sealed class SwiggyOrder
{
    public string OrderId { get; set; } = "";
    public string Date { get; set; } = "";
    public string Status { get; set; } = "";
    public string PaymentType { get; set; } = "";
    public string? AcceptanceTime { get; set; }
    public string? DeliveryTime { get; set; }
    public string? CancellationReason { get; set; }
    public decimal Distance { get; set; }
    public List<SwiggyItem> Items { get; set; } = [];
    public decimal ItemTotal { get; set; }
    public decimal Packaging { get; set; }
    public decimal Discount { get; set; }
    public decimal Tax { get; set; }
    public decimal CustomerPaid { get; set; }
    public decimal Commission { get; set; }
    public decimal Fees { get; set; }
    public decimal TaxesDeducted { get; set; }
    public decimal? Payout { get; set; }
    public decimal? CsvPayout { get; set; }
}

public sealed class SwiggyItem
{
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Price { get; set; }
    public int Orders { get; set; }
}

public sealed class SwiggyAdjustment
{
    public string Type { get; set; } = "";
    public string? PeriodStart { get; set; }
    public string? PeriodEnd { get; set; }
    public decimal Amount { get; set; }
    public decimal Settled { get; set; }
    public decimal Outstanding { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
}

public sealed class SwiggySummary
{
    public int Orders { get; set; }
    public int Delivered { get; set; }
    public int Cancelled { get; set; }
    public decimal ItemTotal { get; set; }
    public decimal Packaging { get; set; }
    public decimal Discount { get; set; }
    public decimal Tax { get; set; }
    public decimal CustomerPaid { get; set; }
    public decimal Commission { get; set; }
    public decimal Fees { get; set; }
    public decimal TaxesDeducted { get; set; }
    public decimal OrderPayout { get; set; }
    public decimal Deductions { get; set; }
    public decimal Additions { get; set; }
    public decimal? NetPayout { get; set; }
}
