using Cafe.Api.Models;
using Cafe.Api.Services;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Repositories;

public interface IAiRecipeStudioRepository
{
    Task InsertAsync(AiRecipeSession session, CancellationToken ct);
    Task<AiRecipeSession?> GetAsync(string outletId, string id, CancellationToken ct);
    Task<List<AiRecipeSession>> ListAsync(string outletId, int page, bool savedOnly, CancellationToken ct);
    Task<bool> DeleteAsync(string outletId, string id, CancellationToken ct);
    Task SaveDraftAsync(string outletId, string id, CancellationToken ct);
    Task SaveImageAsync(string outletId, string id, string url, string thumbnail, CancellationToken ct);
    Task ApproveAsync(AiRecipeSession session, MenuItemRecipe recipe, CancellationToken ct);
    Task SaveSopAsync(string outletId, string id, RecipeSopResponse sop, CancellationToken ct);
}

public sealed class AiRecipeStudioRepository(IMongoDatabase database) : IAiRecipeStudioRepository
{
    private readonly IMongoCollection<AiRecipeSession> sessions = database.GetCollection<AiRecipeSession>("AiRecipeSessions");
    private readonly IMongoCollection<MenuItemRecipe> recipes = database.GetCollection<MenuItemRecipe>("Recipes");

    private FilterDefinition<AiRecipeSession> SessionFilter(string outletId, string id) =>
        Builders<AiRecipeSession>.Filter.And(
            Builders<AiRecipeSession>.Filter.Eq("_id", ObjectId.Parse(id)),
            Builders<AiRecipeSession>.Filter.Eq(session => session.OutletId, outletId));

    public Task InsertAsync(AiRecipeSession session, CancellationToken ct) =>
        sessions.InsertOneAsync(session, cancellationToken: ct);

    public Task<AiRecipeSession?> GetAsync(string outletId, string id, CancellationToken ct)
    {
        var filter = SessionFilter(outletId, id);
        return sessions.Find(filter).FirstOrDefaultAsync(ct)!;
    }

    public Task<List<AiRecipeSession>> ListAsync(string outletId, int page, bool savedOnly, CancellationToken ct)
    {
        var filter = Builders<AiRecipeSession>.Filter.Eq(session => session.OutletId, outletId);
        if (savedOnly) filter &= Builders<AiRecipeSession>.Filter.In(session => session.Status, ["draft", "approved"]);
        return sessions.Find(filter).SortByDescending(session => session.CreatedAt).ThenByDescending(session => session.Id)
            .Skip((page - 1) * 20).Limit(20).ToListAsync(ct);
    }

    public async Task<bool> DeleteAsync(string outletId, string id, CancellationToken ct)
    {
        var result = await sessions.DeleteOneAsync(SessionFilter(outletId, id), ct);
        return result.DeletedCount > 0;
    }

    public async Task SaveDraftAsync(string outletId, string id, CancellationToken ct)
    {
        var filter = Builders<AiRecipeSession>.Filter.And(
            SessionFilter(outletId, id),
            Builders<AiRecipeSession>.Filter.Eq(session => session.Status, "generated"));
        await sessions.UpdateOneAsync(filter, Builders<AiRecipeSession>.Update.Set(session => session.Status, "draft")
            .Set(session => session.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);
    }

    public async Task SaveSopAsync(string outletId, string id, RecipeSopResponse sop, CancellationToken ct)
    {
        var result = await sessions.UpdateOneAsync(SessionFilter(outletId, id),
            Builders<AiRecipeSession>.Update.Set(session => session.Sop, sop)
                .Set(session => session.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);
        if (result.MatchedCount == 0)
            throw new RecipeStudioException(404, "Studio recipe not found in this outlet.");
    }

    public async Task SaveImageAsync(string outletId, string id, string url, string thumbnail, CancellationToken ct)
    {
        var filter = Builders<AiRecipeSession>.Filter.And(
            SessionFilter(outletId, id),
            Builders<AiRecipeSession>.Filter.Ne(session => session.Status, "approved"));
        var result = await sessions.UpdateOneAsync(filter, Builders<AiRecipeSession>.Update.Set(session => session.ImageUrl, url)
            .Set(session => session.ImageThumbnailUrl, thumbnail).Set(session => session.UpdatedAt, DateTime.UtcNow),
            cancellationToken: ct);
        if (result.MatchedCount == 0)
            throw new RecipeStudioException(409, "The recipe was approved while the image was being uploaded.");
    }

    public async Task ApproveAsync(AiRecipeSession session, MenuItemRecipe recipe, CancellationToken ct)
    {
        // A stable ID makes approval retry-safe, including a failure between recipe insertion and session update.
        recipe.Id = session.Id;
        var duplicate = await recipes.Find(item => item.OutletId == session.OutletId &&
            item.MenuItemName == recipe.MenuItemName && item.Id != recipe.Id).AnyAsync(ct);
        if (duplicate)
            throw new RecipeStudioException(409, "A recipe with this name already exists. Review it in Recipe Calculator instead of overwriting it.");
        try
        {
            await recipes.UpdateOneAsync(item => item.Id == recipe.Id && item.OutletId == session.OutletId,
                new BsonDocument("$setOnInsert", recipe.ToBsonDocument()),
                new UpdateOptions { IsUpsert = true }, ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            if (!await recipes.Find(item => item.Id == recipe.Id && item.OutletId == session.OutletId).AnyAsync(ct))
                throw;
        }
        await sessions.UpdateOneAsync(SessionFilter(session.OutletId, session.Id),
            Builders<AiRecipeSession>.Update.Set(item => item.Status, "approved")
                .Set(item => item.RecipeId, recipe.Id).Set(item => item.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);
    }
}
