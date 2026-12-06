using System.Text.RegularExpressions;
using Cafe.Api.Models;

namespace Cafe.Api.Services;

public static class HyperpureMergePolicy
{
    private static string ProductName(Inventory item)
    {
        var value = item.IngredientName;
        var weightUnit = item.Unit switch
        {
            "kg" => @"kg|gm|g",
            "litre" => @"litre|litres|l|ml",
            _ => null
        };
        // Remove only a single fixed trailing pack size. Piece-based and ambiguous
        // multipacks must not lose their quantity distinction.
        if (weightUnit != null && HyperpureApprovalPolicy.CanRememberDescription(value) &&
            !Regex.IsMatch(value, @"\bpack\s+of\b|\d\s*[x×*]\s*\d",
                RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
        {
            var sizes = Regex.Matches(value, $@"(?<![\d.])\d+(?:\.\d+)?\s*(?:{weightUnit})\b",
                RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            if (sizes.Count == 1)
                value = Regex.Replace(value, $@",\s*\d+(?:\.\d+)?\s*(?:{weightUnit})\s*$", "",
                    RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }
        // Hyperpure branded descriptions use "Brand - Product". This is a
        // suggestion heuristic, never permission to merge automatically.
        value = Regex.Replace(value, @"^[^,]+?\s+[-–]\s+", "",
            RegexOptions.None, TimeSpan.FromSeconds(1));
        value = Regex.Replace(value, @"\bnew\b", "",
            RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)).Trim();
        if (item.Unit == "kg")
        {
            const string number = @"\d+(?:\.\d+)?";
            var weight = $@"(?:{number}\s*(?:(?:kg|gm|g)\s*)?[-–]\s*)?{number}\s*(?:kg|gm|g)";
            var capsicum = Regex.Match(value,
                $@"^(?<colour>Red|Yellow)\s+Capsicum(?:\s*\((?:Big|Mixed\s+Size(?:\s*/\s*Shape)?)\))?(?:,\s*{weight})?$",
                RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            // These labels describe packs, not a new ingredient; quantities are already tracked in kg.
            if (capsicum.Success)
                return capsicum.Groups["colour"].Value.Equals("Red", StringComparison.OrdinalIgnoreCase)
                    ? "Red Capsicum" : "Yellow Capsicum";
        }
        return value;
    }

    public static string Normalize(Inventory item)
    {
        var value = ProductName(item).ToLowerInvariant();
        return Regex.Replace(value, @"[^\p{L}\p{N}.]+", " ",
            RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
    }

    public static HyperpureMergeAnalysis Analyze(IEnumerable<Inventory> items) =>
        new(items.Where(i => i.IsActive && i.MergedIntoId == null && !string.IsNullOrWhiteSpace(i.IngredientName))
            .GroupBy(i => new { i.OutletId, i.Unit, Name = Normalize(i) })
            .Where(g => g.Key.Name.Length > 0 && g.Count() > 1)
            .Select(g => new HyperpureMergeSuggestion(
                ProductName(g.OrderBy(i => i.IngredientName.Length).First()),
                g.Key.Unit == "kg" && (g.Key.Name is "red capsicum" or "yellow capsicum")
                    ? "Same capsicum colour, already tracked in kg. Pack weights and Big/Mixed Size/Shape labels may differ; red and yellow remain separate. Review variety and quality before approving. No pack-weight conversion is inferred."
                    : "Product names match after normalizing case/punctuation, ignoring 'new' and supplier brand prefixes. Single fixed pack sizes may differ when stock is already tracked in the same weight/volume unit. Check ingredients, variety and quality; brand equivalence is not guaranteed.",
                g.Select(Snapshot).OrderBy(i => i.Name).ToList())).ToList());

    public static HyperpureMergeCandidate Snapshot(Inventory item) =>
        new(item.Id!, item.IngredientName, item.Unit, item.CurrentStock, item.TotalValue);

    public static Inventory Resolve(string id, string outlet, IReadOnlyCollection<Inventory> items)
    {
        var visited = new HashSet<string>();
        while (visited.Add(id))
        {
            var item = items.SingleOrDefault(i => i.Id == id && i.OutletId == outlet)
                ?? throw new HyperpureConflictException("The merged inventory target is missing. Reconcile inventory.");
            if (item.MergedIntoId == null) return item;
            id = item.MergedIntoId;
        }
        throw new HyperpureConflictException("Inventory aliases contain a cycle. Reconcile inventory.");
    }

    public static void Apply(Inventory target, IReadOnlyCollection<Inventory> sources, string name)
    {
        var all = sources.Append(target).ToList();
        if (sources.Count == 0 || string.IsNullOrWhiteSpace(target.Unit) || all.Select(i => i.Id).Distinct().Count() != all.Count ||
            all.Any(i => !i.IsActive || i.MergedIntoId != null || i.Unit != target.Unit || i.OutletId != target.OutletId))
            throw new HyperpureConflictException("Merge requires distinct active items in one outlet with exactly matching units.");
        if (all.Any(i => i.Batches == null || i.CurrentStock < 0 ||
            i.CurrentStock != i.Batches.Sum(b => b.RemainingQuantity) ||
            i.TotalValue != i.Batches.Sum(b => b.RemainingQuantity == b.InitialQuantity && b.PurchasePrice.HasValue
                ? b.PurchasePrice.Value : b.RemainingQuantity * b.CostPerUnit) ||
            i.Batches.Any(b => b.InitialQuantity <= 0 || b.RemainingQuantity < 0 ||
                b.RemainingQuantity > b.InitialQuantity || b.CostPerUnit < 0 || b.PurchasePrice < 0)) ||
            all.SelectMany(i => i.Batches).Select(b => b.Id).Distinct().Count() != all.Sum(i => i.Batches.Count))
            throw new HyperpureConflictException("Reconcile inconsistent or duplicate stock batches before merging.");
        foreach (var source in sources)
        {
            target.Batches.AddRange(source.Batches);
            source.Batches = [];
            source.MergedIntoId = target.Id;
            source.IsActive = false;
            HyperpureTransferPolicy.Revalue(source);
        }
        target.IngredientName = name;
        HyperpureTransferPolicy.Revalue(target);
    }
}
