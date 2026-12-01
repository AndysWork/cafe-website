using Cafe.Api.Models;

namespace Cafe.Api.Helpers;

public static class OperationalCostTypes
{
    public const int CurrentSchemaVersion = 1;

    public static readonly IReadOnlyList<(string Key, string Label, decimal Expected)> Defaults =
    [
        ("staffSalaries", "Staff Salary", 80000m),
        ("rent", "Rent", 32000m),
        ("electricity", "Electricity", 10000m),
        ("internetCctv", "Internet + CCTV", 2000m),
        ("cleaningSupplies", "Cleaning", 10000m),
        ("localMarketing", "Promotions", 4000m),
        ("emi", "EMI", 22000m)
    ];

    public static List<OperationalCostInput> Migrate(OperationalExpense expense)
    {
        var existing = expense.CostInputs ?? [];
        var duplicates = existing.GroupBy(input => input.Key, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicates != null)
            throw new InvalidOperationException($"Duplicate operational cost key: {duplicates.Key}");

        var byKey = existing.ToDictionary(input => input.Key, StringComparer.Ordinal);
        var legacy = existing.Count == 0;
        var result = new List<OperationalCostInput>();
        foreach (var (key, label, expected) in Defaults)
        {
            var actual = byKey.TryGetValue(key, out var input) ? input.ActualValue : legacy
                ? key switch
                {
                    "staffSalaries" => expense.CookSalary + expense.HelperSalary,
                    "rent" => expense.Rent,
                    "electricity" => expense.Electricity,
                    _ => 0m
                }
                : 0m;
            if (actual < 0)
                throw new InvalidOperationException($"Negative actual value for operational cost key: {key}");
            result.Add(new OperationalCostInput { Key = key, Label = label, ExpectedValue = expected, ActualValue = actual });
        }
        return result;
    }
}
