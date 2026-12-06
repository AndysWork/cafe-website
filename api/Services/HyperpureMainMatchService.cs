using System.Text;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public sealed partial class HyperpurePurchaseService
{
    public async Task<HyperpureMainMatchResponse> MainMatchesAsync(string outletId, CancellationToken ct)
    {
        var sources = await _inventory.Find(i => i.OutletId == outletId && i.IsActive && i.MergedIntoId == null).ToListAsync(ct);
        var targets = await _mainInventory.Find(i => i.OutletId == outletId && i.IsActive).ToListAsync(ct);
        var matches = await _mainMatches.Find(m => m.OutletId == outletId).ToListAsync(ct);
        return HyperpureMainMatchPolicy.Analyze(sources, targets, matches);
    }

    public async Task SaveMainMatchAsync(string sourceId, string targetId, string outletId, string userId, CancellationToken ct)
    {
        if (!ObjectId.TryParse(sourceId, out _) || !ObjectId.TryParse(targetId, out _))
            throw new ArgumentException("Choose valid source and main inventory IDs.");
        var source = await _inventory.Find(i => i.Id == sourceId && i.OutletId == outletId && i.IsActive && i.MergedIntoId == null)
            .FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        var target = await _mainInventory.Find(i => i.Id == targetId && i.OutletId == outletId && i.IsActive)
            .FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        HyperpureMainMatchPolicy.Validate(source, target);
        var match = new HyperpureMainMatch
        {
            Id = MainMatchId(outletId, sourceId), OutletId = outletId, SourceId = sourceId, TargetId = targetId,
            SourceName = source.IngredientName, TargetName = target.IngredientName, Unit = source.Unit,
            ApprovedBy = userId, ApprovedAt = DateTimeOffset.UtcNow
        };
        await _mainMatches.ReplaceOneAsync(m => m.Id == match.Id && m.OutletId == outletId, match,
            new ReplaceOptions { IsUpsert = true }, ct);
    }

    public async Task ClearMainMatchAsync(string sourceId, string outletId, CancellationToken ct)
    {
        if (!ObjectId.TryParse(sourceId, out _))
            throw new ArgumentException("Choose a valid source inventory ID.");
        await _mainMatches.DeleteOneAsync(m => m.Id == MainMatchId(outletId, sourceId) && m.OutletId == outletId, ct);
    }

    private static string MainMatchId(string outletId, string sourceId) =>
        Hash(Encoding.UTF8.GetBytes($"{outletId}|{sourceId}"));
}

public static class HyperpureMainMatchPolicy
{
    public static void Validate(Inventory source, Inventory target)
    {
        if (!source.IsActive || source.MergedIntoId != null || !target.IsActive ||
            source.OutletId != target.OutletId || string.IsNullOrWhiteSpace(source.Unit) || source.Unit != target.Unit)
            throw new ArgumentException("Matches require active items in the same outlet with exactly matching units. No conversion is inferred.");
    }

    public static HyperpureMainMatchResponse Analyze(IReadOnlyCollection<Inventory> sources,
        IReadOnlyCollection<Inventory> targets, IReadOnlyCollection<HyperpureMainMatch> matches) =>
        new(sources.Where(s => s.IsActive && s.MergedIntoId == null).Select(source =>
        {
            var compatible = targets.Where(t => t.IsActive && t.OutletId == source.OutletId &&
                !string.IsNullOrWhiteSpace(source.Unit) && t.Unit == source.Unit).ToList();
            var saved = matches.FirstOrDefault(m => m.SourceId == source.Id && m.OutletId == source.OutletId &&
                m.SourceName == source.IngredientName && m.Unit == source.Unit &&
                compatible.Any(t => t.Id == m.TargetId && t.IngredientName == m.TargetName));
            var name = HyperpureMergePolicy.Normalize(source);
            var candidates = compatible.Where(t => name.Length > 0 && HyperpureMergePolicy.Normalize(t) == name)
                .OrderBy(t => t.IngredientName, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id)
                .Select(t => new HyperpureMainMatchCandidate(t.Id!, t.IngredientName,
                    string.Equals(source.IngredientName.Trim(), t.IngredientName.Trim(), StringComparison.OrdinalIgnoreCase)
                        ? "Exact name and stock unit match. Confirm the ingredient and variety."
                        : "Same normalized product name and stock unit; brand prefixes, 'new' and single fixed weight/volume packs may differ. Check ingredient, variety and quality."))
                .ToList();
            return new HyperpureMainMatchItem(source.Id!, source.IngredientName, source.Unit, saved?.TargetId, candidates);
        }).ToList());
}
