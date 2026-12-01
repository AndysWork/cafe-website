using Cafe.Api.Helpers;
using Cafe.Api.Functions;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using System.Reflection;
using Xunit;

namespace Cafe.Api.Tests;

public sealed class OperationalCostTypesTests
{
    [Fact]
    public void MigrationReplacesTargetsAndRemovesObsoleteTypesWithoutLosingRetainedActuals()
    {
        var expense = new OperationalExpense
        {
            CostInputs =
            [
                new() { Key = "staffSalaries", Label = "Staff Salaries", ExpectedValue = 70000, ActualValue = 41000 },
                new() { Key = "cleaningSupplies", Label = "Cleaning supplies", ExpectedValue = 3000, ActualValue = 1200 },
                new() { Key = "water", Label = "Water", ExpectedValue = 1000, ActualValue = 200 }
            ]
        };

        var result = OperationalCostTypes.Migrate(expense);

        Assert.Equal(new[] { "staffSalaries", "rent", "electricity", "internetCctv", "cleaningSupplies", "localMarketing", "emi" },
            result.Select(item => item.Key));
        Assert.Equal(160000m, result.Sum(item => item.ExpectedValue));
        Assert.Equal(42200m, result.Sum(item => item.ActualValue));
        Assert.Equal("Staff Salary", result[0].Label);
        Assert.Equal("Cleaning", result[4].Label);
    }

    [Fact]
    public void MigrationMapsRetainedLegacyFieldsAndDropsRemovedLegacyFields()
    {
        var expense = new OperationalExpense
        {
            CookSalary = 100m, HelperSalary = 30m, Rent = 50m, Electricity = 20m,
            MachineMaintenance = 500m, Misc = 700m
        };
        var inputs = OperationalCostTypes.Migrate(expense);
        Assert.Equal(200m, inputs.Sum(item => item.ActualValue));

        expense.CostInputs = inputs;
        expense.CostSchemaVersion = OperationalCostTypes.CurrentSchemaVersion;
        expense.Rent = expense.CookSalary = expense.HelperSalary = expense.Electricity =
            expense.MachineMaintenance = expense.Misc = 0;
        var bson = expense.ToBsonDocument();
        Assert.False(bson.Contains("machineMaintenance"));
        Assert.Equal(1, bson["costSchemaVersion"].AsInt32);
        var roundTrip = BsonSerializer.Deserialize<OperationalExpense>(bson);
        Assert.Equal(200m, roundTrip.CostInputs.Sum(item => item.ActualValue));
    }

    [Fact]
    public void MigrationRejectsDuplicateKeysInsteadOfDiscardingAmounts()
    {
        var expense = new OperationalExpense
        {
            CostInputs = [new() { Key = "rent" }, new() { Key = "rent" }]
        };
        Assert.Throws<InvalidOperationException>(() => OperationalCostTypes.Migrate(expense));
    }

    [Fact]
    public void ApiRejectsRemovedOrDuplicateTypesAndUsesCanonicalLabels()
    {
        var validate = typeof(OperationalExpenseFunction).GetMethod("ValidateCostInputs",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var removed = new List<OperationalCostInput> { new() { Key = "water", Label = "Water" } };
        Assert.NotNull(validate.Invoke(null, new object[] { removed }));

        var duplicate = new List<OperationalCostInput>
        {
            new() { Key = "rent", Label = "Rent" }, new() { Key = "rent", Label = "Rent" }
        };
        Assert.NotNull(validate.Invoke(null, new object[] { duplicate }));

        var valid = new List<OperationalCostInput> { new() { Key = "cleaningSupplies", Label = "Old name" } };
        Assert.Null(validate.Invoke(null, new object[] { valid }));
        Assert.Equal("Cleaning", valid[0].Label);
    }
}
