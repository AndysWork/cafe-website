using Cafe.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Cafe.Api.Helpers;

public static class WelcomeCouponPolicy
{
    public const string Code = "WELCOME15";
    public const string IndexName = "one_active_welcome_coupon_per_user";
    public const string AlreadyUsedMessage = "WELCOME15 has already been used on an order. Cancel that order before using it again.";
    public const string WebOnlyMessage = "WELCOME15 is available only through website checkout.";

    public static bool IsWelcome(string? code) =>
        string.Equals(code?.Trim(), Code, StringComparison.OrdinalIgnoreCase);

    public static bool IsDuplicateRedemption(MongoWriteException exception) =>
        exception.WriteError.Category == ServerErrorCategory.DuplicateKey &&
        exception.WriteError.Message.Contains(IndexName, StringComparison.Ordinal);

    public static Task<string> EnsureIndexAsync(IMongoCollection<Order> orders) =>
        orders.Indexes.CreateOneAsync(new CreateIndexModel<Order>(
            Builders<Order>.IndexKeys.Ascending(order => order.UserId),
            new CreateIndexOptions<Order>
            {
                Name = IndexName,
                Unique = true,
                PartialFilterExpression = ActiveRedemptionFilter()
            }));

    public static FilterDefinition<Order> ActiveRedemptionFilter() =>
        new BsonDocumentFilterDefinition<Order>(new BsonDocument
        {
            { "$and", new BsonArray
                {
                    new BsonDocument("$or", new BsonArray
                    {
                        new BsonDocument("welcomeCouponRedeemed", true),
                        new BsonDocument { { "couponCode", Code }, { "discountAmount", new BsonDocument("$gt", 0) } }
                    }),
                    new BsonDocument("$or", new BsonArray
                    {
                        new BsonDocument("status", new BsonDocument("$lt", "cancelled")),
                        new BsonDocument("status", new BsonDocument("$gt", "cancelled"))
                    })
                }
            }
        });
}

public sealed class WelcomeCouponAlreadyUsedException : Exception
{
    public WelcomeCouponAlreadyUsedException() : base(WelcomeCouponPolicy.AlreadyUsedMessage) { }
}
