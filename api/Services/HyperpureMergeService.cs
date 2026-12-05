using System.Text.Json;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public sealed partial class HyperpurePurchaseService
{
    public async Task<HyperpureMergeAnalysis> AnalyzeMergesAsync(string outletId, CancellationToken ct) =>
        HyperpureMergePolicy.Analyze(await _inventory.Find(i => i.OutletId == outletId && i.IsActive).ToListAsync(ct));

    public async Task<HyperpureMergeAudit?> GetMergeAsync(string key, string outletId, CancellationToken ct)
    {
        var id = TransferId(key, outletId);
        return await _merges.Find(m => m.Id == id && m.OutletId == outletId).FirstOrDefaultAsync(ct);
    }

    public async Task<HyperpureMergeAudit> MergeAsync(HyperpureMergeRequest request, string outletId,
        string userId, CancellationToken ct)
    {
        var id = TransferId(request.IdempotencyKey, outletId);
        if (!ObjectId.TryParse(request.TargetId, out _) || request.SourceIds is not { Count: > 0 and <= 50 } ||
            request.SourceIds.Any(s => !ObjectId.TryParse(s, out _) || s == request.TargetId) ||
            request.SourceIds.Distinct().Count() != request.SourceIds.Count ||
            string.IsNullOrWhiteSpace(request.CanonicalName) || request.CanonicalName.Length > 255)
            throw new ArgumentException("Select distinct inventory items, a target, and a canonical name up to 255 characters.");
        request = request with { IdempotencyKey = Guid.Parse(request.IdempotencyKey).ToString("D"),
            SourceIds = request.SourceIds.Order().ToList(), CanonicalName = request.CanonicalName.Trim() };
        var requestHash = Hash(JsonSerializer.SerializeToUtf8Bytes(request));
        using var session = await _client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(async (s, token) =>
            {
                var existing = await _merges.Find(s, m => m.Id == id && m.OutletId == outletId).FirstOrDefaultAsync(token);
                if (existing != null)
                {
                    if (existing.RequestHash != requestHash)
                        throw new HyperpureConflictException("This merge key was used with different decisions.");
                    return existing;
                }
                var ids = request.SourceIds.Append(request.TargetId).ToList();
                var items = await _inventory.Find(s, i => i.OutletId == outletId && ids.Contains(i.Id!)).ToListAsync(token);
                if (items.Count != ids.Count)
                    throw new HyperpureConflictException("Merge items are missing in this outlet. Refresh inventory.");
                var target = items.Single(i => i.Id == request.TargetId);
                var sources = items.Where(i => i.Id != request.TargetId).ToList();
                var audit = new HyperpureMergeAudit { Id = id, OutletId = outletId, RequestHash = requestHash,
                    Request = request, PerformedBy = userId, CreatedAt = DateTimeOffset.UtcNow,
                    Before = items.Select(HyperpureMergePolicy.Snapshot).ToList() };
                HyperpureMergePolicy.Apply(target, sources, request.CanonicalName);
                var now = MongoService.GetIstNow();
                foreach (var item in items)
                {
                    item.LastUpdatedBy = userId;
                    item.UpdatedAt = now;
                    await _inventory.ReplaceOneAsync(s, i => i.Id == item.Id && i.OutletId == outletId,
                        item, cancellationToken: token);
                }
                var aliases = await _mappings.Find(s, m => m.OutletId == outletId &&
                    request.SourceIds.Contains(m.InventoryId)).ToListAsync(token);
                foreach (var alias in aliases)
                    await _mappings.UpdateOneAsync(s, m => m.Id == alias.Id && m.OutletId == outletId,
                        Builders<HyperpureMapping>.Update.Set(m => m.InventoryId, target.Id!), cancellationToken: token);
                await _merges.InsertOneAsync(s, audit, cancellationToken: token);
                return audit;
            }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoCommandException ex) when (ex.Code is 20 or 303 || ex.CodeName == "IllegalOperation")
        {
            throw new HyperpureUnavailableException("Merging inventory requires MongoDB transactions. No stock was changed.");
        }
        catch (NotSupportedException)
        {
            throw new HyperpureUnavailableException("Atomic inventory merging is unsupported. No stock was changed.");
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var existing = await GetMergeAsync(request.IdempotencyKey, outletId, ct);
            if (existing?.RequestHash == requestHash) return existing;
            throw new HyperpureConflictException("This merge key already exists. Check merge status.");
        }
    }
}
