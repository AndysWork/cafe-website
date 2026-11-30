import type { AiRecipeRequest, AiRecipeSession } from '../services/ai-recipe-studio.service';

export interface Ingredient {
  id?: string;
  outletId?: string;
  name: string;
  category: string; // 'vegetables', 'spices', 'dairy', 'meat', 'grains', 'oils', 'others'
  marketPrice: number; // Price per unit
  unit: 'kg' | 'gm' | 'ml' | 'pc' | 'ltr'; // Measurement unit
  lastUpdated?: Date;
  isActive?: boolean;
  // Price tracking fields
  priceSource?: string; // 'manual', 'agmarknet', 'scraped', 'api'
  lastPriceFetch?: Date;
  priceChangePercentage?: number;
  previousPrice?: number;
  autoUpdateEnabled?: boolean;
  createdAt?: Date;
  updatedAt?: Date;
}

export interface PriceHistory {
  id?: string;
  ingredientId: string;
  ingredientName: string;
  price: number;
  unit: string;
  source: string;
  marketName?: string;
  recordedAt: Date;
  changePercentage?: number;
  notes?: string;
}

export interface PriceUpdateSettings {
  id?: string;
  autoUpdateEnabled: boolean;
  updateFrequencyHours: number;
  minChangePercentageToRecord: number;
  alertThresholdPercentage: number;
  enabledCategories: string[];
  lastUpdateRun?: Date;
  createdAt?: Date;
  updatedAt?: Date;
}

export interface IngredientUsage {
  priceSource?: 'model' | 'local' | 'manual';
  ingredientId: string;
  ingredientName: string;
  quantity: number; // Amount used
  unit: 'kg' | 'gm' | 'ml' | 'pc' | 'ltr';
  unitPrice: number | null; // Unknown prices remain unresolved, not zero
  priceUnit?: string;
  totalCost: number | null; // quantity * unitPrice (converted)
  needsPricing?: boolean;
  pricingWarning?: string;
}

export interface PlatformPricingAssumptions {
  deductionPercentage: number | null;
  fixedDeduction: number | null;
}

export interface RecipePricingAssumptions {
  targetMarginPercentage: number | null;
  zomato: PlatformPricingAssumptions;
  swiggy: PlatformPricingAssumptions;
  aggregator: PlatformPricingAssumptions;
}

export interface RecipeSettings {
  cafeTargetMargin: number | null;
  aggregatorTargetMargin: number | null;
  aggregatorDeductionPercentage: number | null;
  foodCostThreshold: number | null;
  opexThreshold: number | null;
}

export interface MenuItemRecipe {
  id?: string;
  outletId?: string;
  menuItemId?: string;
  menuItemName: string;
  imageUrl?: string;
  imageThumbnailUrl?: string;
  studioDirectCosts?: { packagingCost: number; fuelCost: number; otherCost: number };
  studioSource?: { sessionId: string; model: string; request: AiRecipeRequest; recipe: AiRecipeSession['recipe'];
    nutritionStale?: boolean; sopStale?: boolean };
  dietaryType?: 'veg' | 'non-veg' | 'egg' | 'vegan' | string;
  ingredients: IngredientUsage[];
  overheadCosts: {
    labourCharge: number; // Per item labour cost
    rentAllocation: number; // Allocated rent per item
    electricityCharge: number; // Electricity cost per item
    wastagePercentage: number; // Wastage % (applied to ingredient cost)
    miscellaneous: number; // Other costs
  };
  totalIngredientCost: number;
  totalOverheadCost: number;
  totalMakingCost: number; // Ingredient + Overhead
  profitMargin: number; // Profit percentage
  suggestedSellingPrice: number; // Making cost + profit
  actualSellingPrice?: number; // User can override
  notes?: string;
  instructions?: string;
  nutrition?: {
    calories?: number | null;
    proteinGrams?: number | null;
    carbohydratesGrams?: number | null;
    fatGrams?: number | null;
    fibreGrams?: number | null;
    sugarGrams?: number | null;
    saturatedFatGrams?: number | null;
    sodiumMg?: number | null;
    cholesterolMg?: number | null;
    calciumMg?: number | null;
    ironMg?: number | null;
    potassiumMg?: number | null;
    vitaminAMcg?: number | null;
    vitaminCMg?: number | null;
    vitaminDMcg?: number | null;
    vitaminB12Mcg?: number | null;
  };
  pricingAssumptions?: RecipePricingAssumptions;
  oilUsage?: {
    fryingTimeMinutes: number;
    oilCapacityLiters: number;
    oilPricePer750ml: number;
    oilUsageDays: number;
    oilUsageHoursPerDay: number;
    calculatedOilCost: number;
  };
  priceForecast?: {
    packagingCost: number;
    onlineDeduction: number;
    onlineDiscount: number;
    shopPrice: number;
    shopDeliveryPrice: number;
    onlinePrice: number;
    webPrice: number;
    onlinePayout: number;
    onlineProfit: number;
    offlineProfit: number;
    takeawayProfit: number;
    webProfit: number;
    futureShopPrice?: number;
    futureOnlinePrice?: number;
    futureWebPrice?: number;
    futureShopProfit?: number;
    futureOnlineProfit?: number;
    futureWebProfit?: number;
  };
  preparationTimeMinutes?: number;
  kptAnalysis?: {
    avgPreparationTime: number;
    minPreparationTime: number;
    maxPreparationTime: number;
    medianPreparationTime: number;
    stdDeviation: number;
    orderCount: number;
  };
  createdAt?: Date;
  updatedAt?: Date;
}

export const RECIPE_NUTRIENTS: ReadonlyArray<{
  key: keyof NonNullable<MenuItemRecipe['nutrition']>; label: string; unit: string;
}> = [
  { key: 'calories', label: 'Calories', unit: 'kcal' },
  { key: 'proteinGrams', label: 'Protein', unit: 'g' },
  { key: 'carbohydratesGrams', label: 'Carbohydrates', unit: 'g' },
  { key: 'fatGrams', label: 'Fat', unit: 'g' },
  { key: 'fibreGrams', label: 'Fibre', unit: 'g' },
  { key: 'sugarGrams', label: 'Sugar', unit: 'g' },
  { key: 'saturatedFatGrams', label: 'Saturated fat', unit: 'g' },
  { key: 'sodiumMg', label: 'Sodium', unit: 'mg' },
  { key: 'cholesterolMg', label: 'Cholesterol', unit: 'mg' },
  { key: 'calciumMg', label: 'Calcium', unit: 'mg' },
  { key: 'ironMg', label: 'Iron', unit: 'mg' },
  { key: 'potassiumMg', label: 'Potassium', unit: 'mg' },
  { key: 'vitaminAMcg', label: 'Vitamin A', unit: 'mcg' },
  { key: 'vitaminCMg', label: 'Vitamin C', unit: 'mg' },
  { key: 'vitaminDMcg', label: 'Vitamin D', unit: 'mcg' },
  { key: 'vitaminB12Mcg', label: 'Vitamin B12', unit: 'mcg' }
];

export interface PriceCalculation {
  recipeId: string;
  recipeName: string;
  breakdown: {
    ingredients: IngredientUsage[];
    ingredientSubtotal: number;
    labour: number;
    rent: number;
    electricity: number;
    wastage: number;
    oil: number;
    studioDirectCosts?: number;
    miscellaneous: number;
    overheadSubtotal: number;
    makingCost: number;
    profitAmount: number;
    profitPercentage: number;
    sellingPrice: number;
  };
  calculatedAt: Date;
}

export const INGREDIENT_CATEGORIES = [
  { value: 'vegetables', label: 'Vegetables' },
  { value: 'spices', label: 'Spices & Condiments' },
  { value: 'dairy', label: 'Dairy Products' },
  { value: 'meat', label: 'Meat & Seafood' },
  { value: 'grains', label: 'Grains & Pulses' },
  { value: 'oils', label: 'Oils & Fats' },
  { value: 'beverages', label: 'Beverages' },
  { value: 'frozen', label: 'Frozen Items' },
  { value: 'others', label: 'Others' }
];

export const MEASUREMENT_UNITS = [
  { value: 'kg', label: 'Kilogram (kg)' },
  { value: 'gm', label: 'Gram (gm)' },
  { value: 'ltr', label: 'Liter (ltr)' },
  { value: 'ml', label: 'Milliliter (ml)' },
  { value: 'pc', label: 'Piece (pc)' }
];

// Predefined common ingredients with typical prices (in INR)
export const COMMON_INGREDIENTS: Ingredient[] = [
  // Vegetables
  { name: 'Onion', category: 'vegetables', marketPrice: 40, unit: 'kg', isActive: true },
  { name: 'Tomato', category: 'vegetables', marketPrice: 50, unit: 'kg', isActive: true },
  { name: 'Potato', category: 'vegetables', marketPrice: 30, unit: 'kg', isActive: true },
  { name: 'Green Chilli', category: 'vegetables', marketPrice: 80, unit: 'kg', isActive: true },
  { name: 'Ginger', category: 'vegetables', marketPrice: 120, unit: 'kg', isActive: true },
  { name: 'Garlic', category: 'vegetables', marketPrice: 100, unit: 'kg', isActive: true },
  { name: 'Capsicum', category: 'vegetables', marketPrice: 60, unit: 'kg', isActive: true },
  { name: 'Carrot', category: 'vegetables', marketPrice: 45, unit: 'kg', isActive: true },

  // Spices
  { name: 'Turmeric Powder', category: 'spices', marketPrice: 200, unit: 'kg', isActive: true },
  { name: 'Red Chilli Powder', category: 'spices', marketPrice: 250, unit: 'kg', isActive: true },
  { name: 'Coriander Powder', category: 'spices', marketPrice: 180, unit: 'kg', isActive: true },
  { name: 'Cumin Seeds', category: 'spices', marketPrice: 400, unit: 'kg', isActive: true },
  { name: 'Garam Masala', category: 'spices', marketPrice: 500, unit: 'kg', isActive: true },
  { name: 'Salt', category: 'spices', marketPrice: 20, unit: 'kg', isActive: true },
  { name: 'Black Pepper', category: 'spices', marketPrice: 600, unit: 'kg', isActive: true },

  // Dairy
  { name: 'Milk', category: 'dairy', marketPrice: 60, unit: 'ltr', isActive: true },
  { name: 'Butter', category: 'dairy', marketPrice: 500, unit: 'kg', isActive: true },
  { name: 'Ghee', category: 'dairy', marketPrice: 550, unit: 'kg', isActive: true },
  { name: 'Paneer', category: 'dairy', marketPrice: 350, unit: 'kg', isActive: true },
  { name: 'Curd', category: 'dairy', marketPrice: 70, unit: 'kg', isActive: true },
  { name: 'Cheese', category: 'dairy', marketPrice: 400, unit: 'kg', isActive: true },

  // Meat & Seafood
  { name: 'Chicken', category: 'meat', marketPrice: 180, unit: 'kg', isActive: true },
  { name: 'Mutton', category: 'meat', marketPrice: 600, unit: 'kg', isActive: true },
  { name: 'Fish', category: 'meat', marketPrice: 300, unit: 'kg', isActive: true },
  { name: 'Prawns', category: 'meat', marketPrice: 500, unit: 'kg', isActive: true },
  { name: 'Eggs', category: 'meat', marketPrice: 6, unit: 'pc', isActive: true },

  // Grains & Pulses
  { name: 'Rice', category: 'grains', marketPrice: 50, unit: 'kg', isActive: true },
  { name: 'Wheat Flour', category: 'grains', marketPrice: 40, unit: 'kg', isActive: true },
  { name: 'Chickpeas', category: 'grains', marketPrice: 80, unit: 'kg', isActive: true },
  { name: 'Lentils (Dal)', category: 'grains', marketPrice: 100, unit: 'kg', isActive: true },
  { name: 'Bread', category: 'grains', marketPrice: 40, unit: 'kg', isActive: true },

  // Oils
  { name: 'Cooking Oil', category: 'oils', marketPrice: 150, unit: 'ltr', isActive: true },
  { name: 'Olive Oil', category: 'oils', marketPrice: 600, unit: 'ltr', isActive: true },

  // Beverages
  { name: 'Tea Powder', category: 'beverages', marketPrice: 400, unit: 'kg', isActive: true },
  { name: 'Coffee Powder', category: 'beverages', marketPrice: 500, unit: 'kg', isActive: true },
  { name: 'Sugar', category: 'beverages', marketPrice: 45, unit: 'kg', isActive: true },

  // Others
  { name: 'Vinegar', category: 'others', marketPrice: 80, unit: 'ltr', isActive: true },
  { name: 'Soy Sauce', category: 'others', marketPrice: 120, unit: 'ltr', isActive: true },
  { name: 'Tomato Ketchup', category: 'others', marketPrice: 150, unit: 'kg', isActive: true }
];

// Frozen Items Interface
export interface FrozenItem {
  id?: string;
  itemName: string;
  quantity: number; // Number of packets/units
  packetWeight: number; // Weight of each packet in grams/kg
  buyPrice: number; // Total purchase price
  perPiecePrice: number; // Price per individual piece
  perPieceWeight: number; // Weight per individual piece
  vendor: string; // Vendor/supplier name
  category: 'frozen'; // Always frozen category
  isActive?: boolean;
  createdAt?: Date;
  updatedAt?: Date;
  notes?: string;
  expiryDate?: Date | string;
}

export interface FrozenItemUpload {
  itemName: string;
  quantity: number;
  packetWeight: number;
  buyPrice: number;
  perPiecePrice: number;
  perPieceWeight: number;
  vendor: string;
  expiryDate?: Date | string;
}
