using Cafe.Api.Helpers;
using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

if (args.Any(arg => arg is not "--apply" and not "--confirm-backup") ||
    (args.Contains("--apply") != args.Contains("--confirm-backup")))
{
    Console.Error.WriteLine("Use no arguments for a dry run, or --apply --confirm-backup to migrate after backing up.");
    return 1;
}

var connectionString = Environment.GetEnvironmentVariable("Mongo__ConnectionString");
var databaseName = Environment.GetEnvironmentVariable("Mongo__Database");
if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(databaseName))
{
    Console.Error.WriteLine("Set Mongo__ConnectionString and Mongo__Database in the environment.");
    return 1;
}

var updated = 0;
try
{
    var collection = new MongoClient(connectionString).GetDatabase(databaseName)
        .GetCollection<BsonDocument>("OperationalExpenses");
    var documents = await collection.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
    var candidates = new List<(BsonDocument Original, BsonDocument Replacement)>();
    decimal oldTotal = 0;
    decimal newTotal = 0;

    foreach (var document in documents)
    {
        var expense = BsonSerializer.Deserialize<OperationalExpense>(document);
        if (expense.CostSchemaVersion >= OperationalCostTypes.CurrentSchemaVersion) continue;

        expense.CostInputs = OperationalCostTypes.Migrate(expense);
        oldTotal += expense.TotalOperationalCost;
        expense.TotalOperationalCost = expense.CostInputs.Sum(input => input.ActualValue);
        newTotal += expense.TotalOperationalCost;
        expense.CostSchemaVersion = OperationalCostTypes.CurrentSchemaVersion;
        candidates.Add((document, expense.ToBsonDocument()));
    }

    Console.WriteLine($"Records to migrate: {candidates.Count}; old total: {oldTotal}; new total: {newTotal}.");
    if (!args.Contains("--apply"))
    {
        Console.WriteLine("Dry run only. No records changed.");
        return 0;
    }

    var fields = new[] { "costInputs", "costSchemaVersion", "totalOperationalCost", "updatedAt",
        "rent", "cookSalary", "helperSalary", "electricity", "machineMaintenance", "misc" };
    var filters = Builders<BsonDocument>.Filter;
    var updates = Builders<BsonDocument>.Update;
    var conflicts = 0;
    foreach (var (original, replacement) in candidates)
    {
        var conditions = new List<FilterDefinition<BsonDocument>> { filters.Eq("_id", original["_id"]) };
        foreach (var field in fields)
            conditions.Add(original.TryGetValue(field, out var value)
                ? filters.Eq(field, value)
                : filters.Exists(field, false));

        var changes = updates.Combine(
            updates.Set("costInputs", replacement["costInputs"]),
            updates.Set("totalOperationalCost", replacement["totalOperationalCost"]),
            updates.Set("costSchemaVersion", replacement["costSchemaVersion"]),
            updates.Unset("rent"), updates.Unset("cookSalary"), updates.Unset("helperSalary"),
            updates.Unset("electricity"), updates.Unset("machineMaintenance"), updates.Unset("misc"));
        var result = await collection.UpdateOneAsync(filters.And(conditions), changes);
        if (result.MatchedCount == 1) updated++;
        else conflicts++;
    }

    Console.WriteLine($"Migrated: {updated}; concurrent changes skipped: {conflicts}.");
    if (conflicts > 0)
    {
        Console.Error.WriteLine("Some records changed during migration. Review and rerun the dry run.");
        return 1;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Migration failed: {ex.Message}");
    if (args.Contains("--apply"))
        Console.Error.WriteLine($"Records updated before failure: {updated}. Rerun the dry run before continuing.");
    return 1;
}
