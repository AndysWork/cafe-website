using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Cafe.Api.Models;

public sealed class OwnlyReportRecord
{
    [BsonId, BsonRepresentation(BsonType.ObjectId)]
    public string? Id { get; set; }
    [BsonElement("outletId"), BsonRepresentation(BsonType.ObjectId)]
    public string OutletId { get; set; } = "";
    [BsonElement("periodStartDate")] public DateTime PeriodStartDate { get; set; }
    [BsonElement("periodEndDate")] public DateTime PeriodEndDate { get; set; }
    [BsonElement("data")] public BsonDocument Data { get; set; } = new();
    [BsonElement("updatedAt")] public DateTime UpdatedAt { get; set; }
    [BsonElement("parsedBy")] public string ParsedBy { get; set; } = "";
}

public sealed class OwnlyReport
{
    public string StartDate { get; set; } = "";
    public string EndDate { get; set; } = "";
    public List<OwnlyOrder> Orders { get; set; } = [];
    public List<OwnlyItem> Items { get; set; } = [];
    public List<OwnlyCustomer> Customers { get; set; } = [];
    public List<OwnlyDay> Daily { get; set; } = [];
    public OwnlySummary Summary { get; set; } = new();
}

public sealed class OwnlyOrder
{
    public string OrderId { get; set; } = "";
    public string Date { get; set; } = "";
    public string Status { get; set; } = "";
    public string Customer { get; set; } = "";
    public string Phone { get; set; } = "";
    public List<OwnlyItem> Items { get; set; } = [];
    public decimal ItemGross { get; set; }
    public decimal Discount { get; set; }
    public decimal Packaging { get; set; }
    public decimal PlatformFee { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public decimal Payout => ItemGross;
}

public sealed class OwnlyItem
{
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    public int Orders { get; set; }
    public decimal Revenue { get; set; }
}

public sealed class OwnlyCustomer
{
    public string Name { get; set; } = "";
    public int Orders { get; set; }
    public decimal Payout { get; set; }
}

public sealed class OwnlyDay
{
    public string Date { get; set; } = "";
    public int Orders { get; set; }
    public decimal Payout { get; set; }
}

public sealed class OwnlySummary
{
    public int Orders { get; set; }
    public int Delivered { get; set; }
    public int Cancelled { get; set; }
    public decimal Gross { get; set; }
    public decimal Payout { get; set; }
    public decimal Discount { get; set; }
    public decimal Packaging { get; set; }
    public decimal Tax { get; set; }
    public decimal CustomerTotal { get; set; }
}
