using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Services;

public sealed class HyperpureItemReviewException(string message) : Exception(message);

public static class HyperpureItemNamingPolicy
{
    public static bool ValidText(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);

    public static (string Supplier, string Product) Split(string description)
    {
        var match = Regex.Match(description, @"^([^,()]+?)\s+[-–]\s+(.+)$",
            RegexOptions.None, TimeSpan.FromSeconds(1));
        return match.Success ? (match.Groups[1].Value.Trim(), match.Groups[2].Value.Trim())
            : ("Hyperpure", description.Trim());
    }

    public static HyperpureItemProposal Proposal(Inventory source, AiInventoryName generated)
    {
        var (supplier, _) = Split(source.IngredientName);
        return new(source.Id!, source.IngredientName, source.Unit, generated.Name.Trim(),
            generated.Category.Trim(), supplier, generated.Reason.Trim());
    }

    public static Inventory NewItem(string id, Inventory source, HyperpureItemProposal proposal, string user, DateTime now) =>
        new() { Id = id, OutletId = source.OutletId, IngredientName = proposal.Name, Category = proposal.Category,
            SupplierName = proposal.Supplier, Unit = source.Unit, Status = StockStatus.OutOfStock,
            CreatedBy = user, LastUpdatedBy = user, CreatedAt = now, UpdatedAt = now };
}

public sealed partial class HyperpurePurchaseService
{
    public async Task<HyperpureItemPreviewResponse> PreviewItemsAsync(HyperpureItemPreviewRequest request, string outletId, CancellationToken ct)
    {
        if (request.SourceIds is not { Count: > 0 and <= 200 } ||
            request.SourceIds.Distinct().Count() != request.SourceIds.Count ||
            request.SourceIds.Any(id => !ObjectId.TryParse(id, out _)))
            throw new ArgumentException("Select 1-200 distinct Hyperpure inventory items.");
        var sources = await _inventory.Find(i => i.OutletId == outletId && i.IsActive &&
            i.MergedIntoId == null && request.SourceIds.Contains(i.Id!)).ToListAsync(ct);
        if (sources.Count != request.SourceIds.Count) throw new HyperpureConflictException("Some selected Hyperpure items are unavailable. Refresh stock.");
        if (sources.Any(i => !HyperpureItemNamingPolicy.ValidText(i.IngredientName, 1000)))
            throw new ArgumentException("Selected product descriptions must be 1-1000 characters without control characters.");
        var naming = _naming ?? throw new HyperpureUnavailableException("Inventory AI is not configured.");
        var result = new List<HyperpureItemProposal>();
        foreach (var batch in sources.OrderBy(i => i.Id).Chunk(20))
        {
            var generated = await naming.GenerateAsync(batch.Select(i => HyperpureItemNamingPolicy.Split(i.IngredientName).Product).ToList(), ct);
            result.AddRange(batch.Select((source, index) => HyperpureItemNamingPolicy.Proposal(source, generated[index])));
        }
        return new(result);
    }

    public async Task<HyperpureItemCreationResponse?> GetItemCreationAsync(string key, string outletId, CancellationToken ct) =>
        (await _itemCreations.Find(a => a.Id == TransferId(key, outletId) && a.OutletId == outletId).FirstOrDefaultAsync(ct))?.Result;

    public async Task<HyperpureItemCreationResponse> CreateItemsAsync(HyperpureItemCreationRequest request, string outletId, string userId, CancellationToken ct)
    {
        var id = TransferId(request.IdempotencyKey, outletId);
        if (request.Items is not { Count: > 0 and <= 200 } ||
            request.Items.Any(p => p == null || !ObjectId.TryParse(p.SourceId, out _) ||
                !HyperpureItemNamingPolicy.ValidText(p.SourceName, 1000) ||
                !HyperpureItemNamingPolicy.ValidText(p.Name, 255) || !HyperpureItemNamingPolicy.ValidText(p.Category, 100) ||
                !HyperpureItemNamingPolicy.ValidText(p.Supplier, 255) || !HyperpureItemNamingPolicy.ValidText(p.Reason, 1000)) ||
            request.Items.Select(p => p.SourceId).Distinct().Count() != request.Items.Count)
            throw new ArgumentException("Approve 1-200 distinct items with valid names, categories and suppliers.");
        request = request with { IdempotencyKey = Guid.Parse(request.IdempotencyKey).ToString("D"),
            Items = request.Items.OrderBy(p => p.SourceId).Select(p => p with { Name = p.Name.Trim(), Category = p.Category.Trim(), Supplier = p.Supplier.Trim() }).ToList() };
        var hash = Hash(JsonSerializer.SerializeToUtf8Bytes(request));
        using var session = await _client.StartSessionAsync(cancellationToken: ct);
        try
        {
            return await session.WithTransactionAsync(async (s, token) =>
            {
                var existing = await _itemCreations.Find(s, a => a.Id == id && a.OutletId == outletId).FirstOrDefaultAsync(token);
                if (existing != null)
                {
                    if (existing.RequestHash != hash) throw new HyperpureConflictException("This item creation key was used with different decisions.");
                    return existing.Result;
                }
                var results = new List<HyperpureCreatedItem>();
                var now = MongoService.GetIstNow();
                foreach (var proposal in request.Items)
                {
                    var source = await _inventory.Find(s, i => i.Id == proposal.SourceId && i.OutletId == outletId &&
                        i.IsActive && i.MergedIntoId == null).FirstOrDefaultAsync(token) ?? throw new HyperpureItemReviewException("A source item is no longer active. Refresh the AI preview.");
                    if (source.IngredientName != proposal.SourceName || source.Unit != proposal.Unit ||
                        HyperpureItemNamingPolicy.Split(source.IngredientName).Supplier != proposal.Supplier)
                        throw new HyperpureItemReviewException("A source name, unit or supplier changed. Refresh the AI preview.");
                    var categoryName = proposal.Category.ToLowerInvariant();
                    var category = await _mainCategories.Find(s, c => c.OutletId == outletId && !c.IsDeleted &&
                        c.IsActive && c.Name.ToLower() == categoryName).FirstOrDefaultAsync(token);
                    if (category == null)
                    {
                        category = new InventoryCategory { Id = DefinitionId(outletId, "category", categoryName),
                            OutletId = outletId, Name = proposal.Category, CreatedBy = userId, LastUpdatedBy = userId,
                            CreatedAt = now, UpdatedAt = now };
                        await _mainCategories.InsertOneAsync(s, category, cancellationToken: token);
                    }
                    var name = proposal.Name.ToLowerInvariant();
                    var target = await _mainInventory.Find(s, i => i.OutletId == outletId && i.IsActive &&
                        i.IngredientName.ToLower() == name && i.Category.ToLower() == categoryName && i.Unit == source.Unit)
                        .SortBy(i => i.Id).FirstOrDefaultAsync(token);
                    var created = target == null;
                    if (target == null)
                    {
                        target = HyperpureItemNamingPolicy.NewItem(DefinitionId(outletId, "item", $"{categoryName}|{name}|{source.Unit}"), source,
                            proposal with { Category = category.Name }, userId, now);
                        var ingredient = await _ingredients.Find(s, i => i.OutletId == outletId && !i.IsDeleted &&
                            i.Name.ToLower() == name && i.Unit == source.Unit).FirstOrDefaultAsync(token);
                        if (ingredient == null)
                        {
                            ingredient = new Ingredient { Id = ObjectId.GenerateNewId().ToString(), OutletId = outletId,
                                Name = target.IngredientName, Category = target.Category, Unit = target.Unit,
                                PriceSource = "inventory", CreatedAt = now, UpdatedAt = now, LastUpdated = now };
                            await _ingredients.InsertOneAsync(s, ingredient, cancellationToken: token);
                        }
                        target.IngredientId = ingredient.Id;
                        await _mainInventory.InsertOneAsync(s, target, cancellationToken: token);
                    }
                    var match = new HyperpureMainMatch { Id = MainMatchId(outletId, source.Id!), OutletId = outletId,
                        SourceId = source.Id!, TargetId = target.Id!, SourceName = source.IngredientName,
                        TargetName = target.IngredientName, Unit = source.Unit, ApprovedBy = userId, ApprovedAt = DateTimeOffset.UtcNow };
                    await _mainMatches.ReplaceOneAsync(s, m => m.Id == match.Id, match, new ReplaceOptions { IsUpsert = true }, token);
                    results.Add(new(source.Id!, target.Id!, target.IngredientName, target.Category, target.SupplierName ?? "Hyperpure", created));
                }
                var result = new HyperpureItemCreationResponse(id, results);
                await _itemCreations.InsertOneAsync(s, new HyperpureItemCreationAudit { Id = id, OutletId = outletId,
                    RequestHash = hash, Request = request, Result = result, ApprovedBy = userId, ApprovedAt = DateTimeOffset.UtcNow }, cancellationToken: token);
                return result;
            }, new TransactionOptions(readConcern: ReadConcern.Snapshot, writeConcern: WriteConcern.WMajority), ct);
        }
        catch (MongoCommandException ex) when (ex.Code is 20 or 303 || ex.CodeName == "IllegalOperation")
        { throw new HyperpureUnavailableException("Item creation requires MongoDB transactions. No items were created."); }
        catch (NotSupportedException)
        { throw new HyperpureUnavailableException("Atomic item creation is unsupported. No items were created."); }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var audit = await _itemCreations.Find(a => a.Id == id && a.OutletId == outletId).FirstOrDefaultAsync(ct);
            if (audit?.RequestHash == hash) return audit.Result;
            throw new HyperpureConflictException("An inventory definition or creation key already exists. Check creation status before retrying.");
        }
    }

    private static string DefinitionId(string outlet, string type, string value) =>
        Hash(Encoding.UTF8.GetBytes($"{outlet}|{type}|{value}"))[..24];
}
