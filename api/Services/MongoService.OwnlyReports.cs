using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public partial class MongoService
{
    public async Task<OwnlyReportRecord> SaveOwnlyReportAsync(string outlet, OwnlyReport report, string user)
    {
        var start = DateTime.Parse(report.StartDate);
        var end = DateTime.Parse(report.EndDate);
        var filter = Builders<OwnlyReportRecord>.Filter.Eq(r => r.OutletId, outlet)
            & Builders<OwnlyReportRecord>.Filter.Eq(r => r.PeriodStartDate, start)
            & Builders<OwnlyReportRecord>.Filter.Eq(r => r.PeriodEndDate, end);
        var existing = await _ownlyReportRecords.Find(filter).FirstOrDefaultAsync();
        var record = new OwnlyReportRecord { Id = existing?.Id, OutletId = outlet, PeriodStartDate = start,
            PeriodEndDate = end, ParsedBy = user, UpdatedAt = GetUtcNow(),
            Data = BsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(report)) };
        if (existing == null) await _ownlyReportRecords.InsertOneAsync(record);
        else await _ownlyReportRecords.ReplaceOneAsync(filter, record);
        return record;
    }

    public Task<List<OwnlyReportRecord>> GetOwnlyReportsAsync(string outlet, DateTime? start = null, DateTime? end = null, CancellationToken token = default)
    {
        var filter = Builders<OwnlyReportRecord>.Filter.Eq(r => r.OutletId, outlet);
        if (start.HasValue) filter &= Builders<OwnlyReportRecord>.Filter.Gte(r => r.PeriodEndDate, start.Value.Date);
        if (end.HasValue) filter &= Builders<OwnlyReportRecord>.Filter.Lte(r => r.PeriodStartDate, end.Value.Date);
        return _ownlyReportRecords.Find(filter).SortByDescending(r => r.PeriodStartDate).ToListAsync(token);
    }

    public async Task<long> DeleteOwnlyReportsAsync(string outlet, DateTime start, DateTime end)
    {
        var filter = Builders<OwnlyReportRecord>.Filter.Eq(r => r.OutletId, outlet)
            & Builders<OwnlyReportRecord>.Filter.Lte(r => r.PeriodStartDate, end.Date)
            & Builders<OwnlyReportRecord>.Filter.Gte(r => r.PeriodEndDate, start.Date);
        return (await _ownlyReportRecords.DeleteManyAsync(filter)).DeletedCount;
    }
}
