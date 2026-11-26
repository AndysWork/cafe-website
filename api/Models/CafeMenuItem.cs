using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using Cafe.Api.Services;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Cafe.Api.Models;

public class CafeMenuItem : ISoftDeletable
{
    [BsonId, BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;
    
    [Required(ErrorMessage = "Menu item name is required")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Name must be between 2 and 100 characters")]
    public string Name { get; set; } = string.Empty;
    
    [StringLength(500, ErrorMessage = "Description cannot exceed 500 characters")]
    public string Description { get; set; } = string.Empty;
    
    [Required(ErrorMessage = "Category is required")]
    [StringLength(100, ErrorMessage = "Category cannot exceed 100 characters")]
    public string Category { get; set; } = string.Empty;
    
    // Foreign key references
    [BsonRepresentation(BsonType.ObjectId)]
    public string? CategoryId { get; set; }
    
    [BsonRepresentation(BsonType.ObjectId)]
    public string? SubCategoryId { get; set; }
    
    [BsonElement("outletId")]
    [BsonRepresentation(BsonType.ObjectId)]
    public string OutletId { get; set; } = string.Empty; // Multi-outlet support
    
    [Range(0, int.MaxValue, ErrorMessage = "Quantity must be a positive number")]
    public int Quantity { get; set; }
    
    [Range(0, 100000, ErrorMessage = "Making price must be between 0 and 100,000")]
    public decimal MakingPrice { get; set; }
    
    [Range(0, 10000, ErrorMessage = "Packaging charge must be between 0 and 10,000")]
    public decimal PackagingCharge { get; set; }
    
    [Range(0, 100000, ErrorMessage = "Shop selling price must be between 0 and 100,000")]
    public decimal ShopSellingPrice { get; set; }
    
    [Range(0, 100000, ErrorMessage = "Online price must be between 0 and 100,000")]
    public decimal OnlinePrice { get; set; }

    [BsonElement("webPrice")]
    [Range(0, 100000, ErrorMessage = "Web price must be between 0 and 100,000")]
    public decimal WebPrice { get; set; }
    
    [Range(0, 100000, ErrorMessage = "Dine-in price must be between 0 and 100,000")]
    public decimal DineInPrice { get; set; }

    [BsonElement("cafePrice")]
    [BsonIgnoreIfNull]
    public decimal? CafePrice { get; set; }

    [BsonElement("aggregatorPrice")]
    [BsonIgnoreIfNull]
    [JsonIgnore]
    public decimal? AggregatorPrice { get; set; }

    [BsonElement("pricingDraft")]
    [BsonIgnoreIfNull]
    [JsonIgnore]
    public MenuPricingDraft? PricingDraft { get; set; }
    
    // Future pricing for planning
    [BsonElement("futureShopPrice")]
    public decimal? FutureShopPrice { get; set; }
    
    [BsonElement("futureOnlinePrice")]
    public decimal? FutureOnlinePrice { get; set; }

    [BsonElement("futureWebPrice")]
    public decimal? FutureWebPrice { get; set; }
    
    [StringLength(500, ErrorMessage = "Image URL cannot exceed 500 characters")]
    public string ImageUrl { get; set; } = string.Empty;

    [BsonElement("imageThumbnailUrl")]
    [StringLength(500, ErrorMessage = "Image thumbnail URL cannot exceed 500 characters")]
    public string ImageThumbnailUrl { get; set; } = string.Empty;

    [BsonElement("isVisibleToCustomers")]
    public bool? IsVisibleToCustomers { get; set; } = true;
    
    public bool IsAvailable { get; set; } = true;
    
    // Dietary type: veg, non-veg, egg, vegan
    public string DietaryType { get; set; } = "veg";
    
    // Variants for menu items (e.g., different sizes, quantities)
    public List<MenuItemVariant> Variants { get; set; } = new List<MenuItemVariant>();

    // Optional add-ons that can be selected by customers (e.g., extra cheese)
    public List<MenuItemAddOn> AddOns { get; set; } = new List<MenuItemAddOn>();

    // If true, item is used only as an add-on source and should not appear in customer main menu cards.
    [BsonElement("isAddOnOnly")]
    public bool IsAddOnOnly { get; set; } = false;
    
    public string CreatedBy { get; set; } = "System";
    public DateTime CreatedDate { get; set; } = MongoService.GetIstNow();
    public string LastUpdatedBy { get; set; } = "System";
    public DateTime LastUpdated { get; set; } = MongoService.GetIstNow();

    // Soft-delete support
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public string? DeletedBy { get; set; }
}

public class MenuPricingSnapshot
{
    public decimal ShopSellingPrice { get; set; }
    public decimal WebPrice { get; set; }
    public decimal DineInPrice { get; set; }
    public decimal OnlinePrice { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public decimal? CafePrice { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public decimal? AggregatorPrice { get; set; }
}

public class MenuPricingDraft
{
    public string Version { get; set; } = string.Empty;
    public decimal CafePrice { get; set; }
    public decimal AggregatorPrice { get; set; }
    public MenuPricingSnapshot Snapshot { get; set; } = new();
}

public class MenuPricingState
{
    public string MenuItemId { get; set; } = string.Empty;
    public string MenuItemName { get; set; } = string.Empty;
    public MenuPricingSnapshot Current { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public MenuPricingDraft? Draft { get; set; }
}

public class SaveMenuPricingDraftRequest
{
    public decimal? CafePrice { get; set; }
    public decimal? AggregatorPrice { get; set; }
    public string? ExpectedDraftVersion { get; set; }
    public MenuPricingSnapshot? ExpectedCurrent { get; set; }
}

public class PublishMenuPricingRequest
{
    public string? DraftVersion { get; set; }
}

public record AggregatorPriceReference(
    string MenuItemId,
    string MenuItemName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? AggregatorPrice);

public class MenuItemVariant
{
    [Required(ErrorMessage = "Variant name is required")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Variant name must be between 2 and 100 characters")]
    public string VariantName { get; set; } = string.Empty;
    
    [Range(0.01, 100000, ErrorMessage = "Price must be between 0.01 and 100,000")]
    public decimal Price { get; set; }
    
    [Range(0, int.MaxValue, ErrorMessage = "Quantity must be a positive number")]
    public int? Quantity { get; set; } // If variant name contains numeric value
}

public class MenuItemAddOn
{
    [Required(ErrorMessage = "Add-on name is required")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Add-on name must be between 2 and 100 characters")]
    public string Name { get; set; } = string.Empty;

    [Range(0.01, 100000, ErrorMessage = "Add-on price must be between 0.01 and 100,000")]
    public decimal Price { get; set; }

    public bool IsActive { get; set; } = true;
}
