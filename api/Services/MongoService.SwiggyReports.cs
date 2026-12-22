using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public partial class MongoService
{
    public async Task<SwiggyReportRecord> SaveSwiggyReportAsync(string outlet, SwiggyReport report, string user)
    {
        var start = DateTime.Parse(report.StartDate); var end = DateTime.Parse(report.EndDate);
        var filter = Builders<SwiggyReportRecord>.Filter.Eq(r => r.OutletId, outlet)
            & Builders<SwiggyReportRecord>.Filter.Eq(r => r.PeriodStartDate, start)
            & Builders<SwiggyReportRecord>.Filter.Eq(r => r.PeriodEndDate, end);
        var existing = await _swiggyReportRecords.Find(filter).FirstOrDefaultAsync();
        var record = new SwiggyReportRecord { Id = existing?.Id, OutletId = outlet, PeriodStartDate = start,
            PeriodEndDate = end, ParsedBy = user, UpdatedAt = GetUtcNow(),
            Data = BsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(report)) };
        if (existing == null) await _swiggyReportRecords.InsertOneAsync(record);
        else await _swiggyReportRecords.ReplaceOneAsync(filter, record);
        return record;
    }

    public Task<List<SwiggyReportRecord>> GetSwiggyReportsAsync(string? outlet, DateTime? start = null, DateTime? end = null, CancellationToken token = default)
    {
        var filter = Builders<SwiggyReportRecord>.Filter.Empty;
        if (!string.IsNullOrWhiteSpace(outlet)) filter &= Builders<SwiggyReportRecord>.Filter.Eq(r => r.OutletId, outlet);
        if (start.HasValue) filter &= Builders<SwiggyReportRecord>.Filter.Gte(r => r.PeriodEndDate, start.Value.Date);
        if (end.HasValue) filter &= Builders<SwiggyReportRecord>.Filter.Lte(r => r.PeriodStartDate, end.Value.Date);
        return _swiggyReportRecords.Find(filter).SortByDescending(r => r.PeriodStartDate).ToListAsync(token);
    }

    public async Task<long> DeleteSwiggyReportsAsync(string outlet, DateTime start, DateTime end)
    {
        var filter = Builders<SwiggyReportRecord>.Filter.Eq(r => r.OutletId, outlet)
            & Builders<SwiggyReportRecord>.Filter.Lte(r => r.PeriodStartDate, end.Date)
            & Builders<SwiggyReportRecord>.Filter.Gte(r => r.PeriodEndDate, start.Date);
        return (await _swiggyReportRecords.DeleteManyAsync(filter)).DeletedCount;
    }
}
