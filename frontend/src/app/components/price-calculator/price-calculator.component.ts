import { Component, OnInit, OnDestroy, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Subject, Subscription, finalize, takeUntil } from 'rxjs';
import { distinctUntilChanged } from 'rxjs/operators';
import { PriceCalculatorService, BulkUploadRecipeResult } from '../../services/price-calculator.service';
import { MenuService, MenuItem, MenuPricingState } from '../../services/menu.service';
import { InventoryService, Inventory } from '../../services/inventory.service';
import { OverheadCostService, OverheadCost, OverheadAllocation } from '../../services/overhead-cost.service';
import { FrozenItemService } from '../../services/frozen-item.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { Outlet } from '../../models/outlet.model';
import { environment } from '../../../environments/environment';
import {
  Ingredient,
  MenuItemRecipe,
  IngredientUsage,
  PriceCalculation,
  RecipePricingAssumptions,
  RecipeSettings,
  RECIPE_NUTRIENTS,
  FrozenItem,
  INGREDIENT_CATEGORIES,
  MEASUREMENT_UNITS
} from '../../models/ingredient.model';
import { getIstInputDate, getIstIsoString } from '../../utils/date-utils';
import { AiRecipeStudioService } from '../../services/ai-recipe-studio.service';

type IngredientStock = 'in-stock' | 'low-stock' | 'out-of-stock' | 'not-tracked' | 'unknown';
interface IngredientTableRow {
  ingredient: Ingredient;
  managed: Ingredient | undefined;
  inventory: Inventory | undefined;
  stock: IngredientStock;
  priceAvailable: boolean;
}
interface SavedRecipeRow {
  recipe: MenuItemRecipe;
  category: string;
  image: string | undefined;
  cafePrice: number | null;
  suggestedPrice: number | null;
  profit: number | null;
  margin: number | null;
  needsPricing: boolean;
}

@Component({
  selector: 'app-price-calculator',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink],
  templateUrl: './price-calculator.component.html',
  styleUrls: ['./price-calculator.component.scss']
})
export class PriceCalculatorComponent implements OnInit, OnDestroy {
  readonly nutrients = RECIPE_NUTRIENTS;
  private readonly route = inject(ActivatedRoute);
  private readonly studio = inject(AiRecipeStudioService);
  private studioHandoffSubscription?: Subscription;
  private studioRecipeRequested = false;
  private uiStore = inject(UIStore);
  private inventoryService = inject(InventoryService);
  private destroy$ = new Subject<void>();
  private inventoryOutletChange$ = new Subject<void>();
  private pricingSubscription?: Subscription;
  private menuSubscription?: Subscription;

  // Data
  ingredients: Ingredient[] = [];
  inventoryItems: Inventory[] = [];
  recipes: MenuItemRecipe[] = [];
  menuItems: MenuItem[] = [];
  frozenItems: FrozenItem[] = [];

  // UI State
  activeTab: 'calculator' | 'ingredients' | 'recipes' | 'settings' | 'overhead' | 'frozen' = 'calculator';
  recipeViewMode: 'grid' | 'table' = 'table';
  recipeSearchTerm = '';
  recipeSortBy: 'name' | 'price' | 'category' = 'name';
  recipeSortDir: 'asc' | 'desc' = 'asc';
  recipeCategoryFilter = '';
  recipePricingFilter = '';
  recipeTagFilter = '';
  recipePage = 1;
  recipePageSize = 10;
  menuLoadError = false;
  menuAvailable = false;

  // Recipe Bulk Upload Management
  showRecipeUploadModal = false;
  selectedRecipeUploadFile: File | null = null;
  recipeUploading = false;
  recipeUploadResult: BulkUploadRecipeResult | null = null;
  recipeIsDragging = false;

  // Ingredient Management
  showIngredientModal = false;
  editingIngredient: Ingredient | null = null;
  ingredientForm: Ingredient = this.getEmptyIngredient();
  ingredientSearchTerm = '';
  selectedCategory = '';
  ingredientStatusFilter = '';
  ingredientStockFilter = '';
  ingredientPage = 1;
  ingredientPageSize = 10;
  inventoryStatus: 'loading' | 'ready' | 'error' | 'unavailable' = 'unavailable';

  // Overhead Cost Management
  showOverheadModal = false;
  editingOverheadCost: OverheadCost | null = null;
  overheadCosts: OverheadCost[] = [];
  overheadForm: OverheadCost = this.getEmptyOverheadCost();
  overheadAllocation: OverheadAllocation | null = null;

  // Frozen Items Management
  showFrozenModal = false;
  editingFrozenItem: FrozenItem | null = null;
  frozenForm: FrozenItem = this.getEmptyFrozenItem();
  selectedFile: File | null = null;
  uploadProgress = false;
  uploadResult: { success: number; failed: number; errors: string[] } | null = null;

  // Inline editing
  editingInlineId: string | null = null;
  inlineEditForm: {price: number, unit: string} = {price: 0, unit: 'kg'};

  // Price Tracking
  showPriceHistoryModal = false;
  selectedIngredientForHistory: Ingredient | null = null;
  priceHistory: any[] = [];
  priceTrends: any = {};
  isRefreshingPrice = false;
  refreshingIngredientId: string | null = null;
  autoUpdatePendingId: string | null = null;
  priceAlerts: Array<{message: string, type: 'success' | 'warning' | 'error', timestamp: Date}> = [];

  // Recipe/Calculator
  currentRecipe: MenuItemRecipe = this.getEmptyRecipe();
  pricingState: MenuPricingState | null = null;
  pricingOutletId: string | null = null;
  pricingBusy = false;
  pricingError: string | null = null;
  recipeSettings: RecipeSettings | null = null;
  recipeSettingsForm: RecipeSettings | null = null;
  recipeSettingsLoading = false;
  recipeSettingsError: string | null = null;
  draftCafePrice: number | null = null;
  draftAggregatorPrice: number | null = null;
  selectedIngredient: Ingredient | null = null;
  showMenuItemSuggestions = false;
  isCalculatingOverhead = false;
  selectedIngredientId: string = '';
  ingredientQuantity = 0;
  ingredientUnit: 'kg' | 'gm' | 'ml' | 'pc' | 'ltr' = 'gm';
  customIngredientPrice: number | null = null;
  ingredientPriceUnit = '';
  calculation: PriceCalculation | null = null;
  targetQuantity: number | null = 1;
  recipeDetailsTab: 'ingredients' | 'instructions' | 'notes' | 'nutrition' = 'ingredients';
  recipeSection: 'basic' | 'ingredients' | 'instructions' | 'pricing' | null = 'ingredients';
  recipeImageFile: File | null = null;
  recipeImageUploading = false;
  recipeImagePreview: string | null = null;
  preparationTimeMinutes = 0; // Preparation time for overhead calculation

  // Oil Usage Calculation
  fryingTimeMinutes = 0; // Optional frying time for items that use oil
  oilCapacityLiters = 7; // Oil capacity in liters
  oilPricePer750ml = 130; // Price for 750ml oil bottle
  oilUsageDays = 7; // Number of days oil is used
  oilUsageHoursPerDay = 12; // Operating hours per day
  calculatedOilCost = 0; // Calculated oil cost for this item

  // KPT Analysis Integration
  kptData: {
    avgPreparationTime: number;
    minPreparationTime: number;
    maxPreparationTime: number;
    medianPreparationTime: number;
    orderCount: number;
    stdDeviation: number;
  } | null = null;
  isLoadingKpt = false;
  kptMessage = '';

  // Copy Recipe Modal
  showCopyRecipeModal = false;
  selectedRecipeToCopy: MenuItemRecipe | null = null;
  copyRecipeSearchTerm = '';

  // Constants for templates
  categories = INGREDIENT_CATEGORIES;
  units = MEASUREMENT_UNITS;
  measurementUnits = MEASUREMENT_UNITS;
  Math = Math; // Expose Math for template

  // Copy Menu Data from Another Outlet
  showCopyMenuModal = false;
  copyMenuForm = {
    menuItemName: '',
    sourceOutletId: '',
    targetOutletId: ''
  };
  availableOutlets: Outlet[] = [];
  currentOutlet: Outlet | null = null;
  isCopying = false;
  copyResult: any = null;

  constructor(
    private priceCalculatorService: PriceCalculatorService,
    private menuService: MenuService,
    private overheadCostService: OverheadCostService,
    private frozenItemService: FrozenItemService,
    private outletService: OutletService,
    private http: HttpClient
  ) {}

  ngOnInit(): void {
    if (this.route.snapshot.queryParamMap.get('tab') === 'settings') this.activeTab = 'settings';
    this.loadRecipeSettings();
    this.loadIngredients();
    this.loadRecipes();
    this.loadOutlets();
    this.loadCurrentOutlet();

    // Subscribe to outlet changes and reload data
    this.outletService.selectedOutlet$
      .pipe(
        distinctUntilChanged((previous, current) =>
          (previous?._id || previous?.id || null) === (current?._id || current?.id || null)),
        takeUntil(this.destroy$))
      .subscribe(outlet => {
        // Reset data before loading new outlet data
        this.inventoryOutletChange$.next();
        this.ingredients = [];
        this.inventoryItems = [];
        this.inventoryStatus = outlet ? 'loading' : 'unavailable';
        this.ingredientPage = 1;
        this.recipePage = 1;
        this.menuLoadError = false;
        this.menuAvailable = false;
        this.recipes = [];
        this.menuItems = [];
        this.overheadCosts = [];
        this.frozenItems = [];
        this.currentRecipe = this.getEmptyRecipe();
        this.clearPricingState();
        this.menuSubscription?.unsubscribe();
        this.studioHandoffSubscription?.unsubscribe();
        if (!outlet) return;

        // Reload data from API with new outlet context
        this.priceCalculatorService.reloadData();

        this.loadInventoryItems();
        this.loadMenuItems();
        this.loadOverheadCosts();
        this.loadFrozenItems();
        const studioId = this.route.snapshot.queryParamMap.get('studioRecipe');
        if (studioId && !this.studioRecipeRequested) {
          this.studioRecipeRequested = true;
          this.studioHandoffSubscription = this.studio.calculator(studioId)
            .pipe(takeUntil(this.destroy$))
            .subscribe({
              next: recipe => this.loadRecipe(recipe),
              error: error => {
                console.error('Unable to load Studio recipe', error);
                this.showAlert('Unable to open the Studio recipe. Check this outlet and ingredient prices.', 'error');
              }
            });
        }
      });
  }

  ngOnDestroy(): void {
    this.studioHandoffSubscription?.unsubscribe();
    this.pricingSubscription?.unsubscribe();
    this.menuSubscription?.unsubscribe();
    this.destroy$.next();
    this.destroy$.complete();
    this.inventoryOutletChange$.complete();
  }

  // ===== DATA LOADING =====

  loadRecipeSettings(): void {
    this.recipeSettingsLoading = true;
    this.recipeSettingsError = null;
    this.priceCalculatorService.getRecipeSettings().pipe(takeUntil(this.destroy$)).subscribe({
      next: settings => {
        this.recipeSettings = { ...settings, aggregatorDeductionPercentage: settings.aggregatorDeductionPercentage ?? null };
        this.recipeSettingsForm = { ...this.recipeSettings };
        this.recipeSettingsLoading = false;
      },
      error: error => {
        console.error('Unable to load recipe settings', error);
        this.recipeSettingsLoading = false;
        this.recipeSettingsError = 'Unable to load Recipe Settings. Retry to use target margins and thresholds.';
      }
    });
  }

  get recipeSettingsValid(): boolean {
    const form = this.recipeSettingsForm;
    return !!form && this.validPercentage(form.cafeTargetMargin) &&
      this.validPercentage(form.aggregatorTargetMargin) &&
      this.validPercentage(form.aggregatorDeductionPercentage) &&
      (form.foodCostThreshold == null || (Number.isFinite(form.foodCostThreshold) &&
        form.foodCostThreshold >= 0 && form.foodCostThreshold <= 100)) &&
      this.validPercentage(form.opexThreshold) &&
      [form.cafeTargetMargin, form.aggregatorTargetMargin].every(margin =>
        margin == null || form.opexThreshold == null || margin + form.opexThreshold < 100);
  }

  saveRecipeSettings(): void {
    if (!this.recipeSettingsForm || !this.recipeSettingsValid || this.recipeSettingsLoading) return;
    const requested = { ...this.recipeSettingsForm };
    this.recipeSettingsLoading = true;
    this.recipeSettingsError = null;
    this.priceCalculatorService.saveRecipeSettings(requested).pipe(takeUntil(this.destroy$)).subscribe({
      next: settings => {
        this.recipeSettings = { ...settings, aggregatorDeductionPercentage: settings.aggregatorDeductionPercentage ?? null };
        this.recipeSettingsLoading = false;
        if (requested.aggregatorDeductionPercentage !== this.recipeSettings.aggregatorDeductionPercentage) {
          this.recipeSettingsError = 'The API did not save the aggregator deduction. Update or restart the API, then save again.';
          return;
        }
        this.recipeSettingsForm = { ...this.recipeSettings };
        this.showAlert('Recipe Settings saved for all outlets.', 'success');
      },
      error: error => {
        console.error('Unable to save recipe settings', error);
        this.recipeSettingsLoading = false;
        this.recipeSettingsError = 'Unable to save Recipe Settings. Your changes have not been applied.';
      }
    });
  }

  loadInventoryItems(): void {
    this.inventoryStatus = 'loading';
    this.inventoryService.getActiveInventory()
      .pipe(takeUntil(this.destroy$), takeUntil(this.inventoryOutletChange$))
      .subscribe({
        next: (items) => {
          this.inventoryItems = items || [];
          this.inventoryStatus = 'ready';
        },
        error: (err) => {
          console.error('Error loading inventory items in Price Calculator:', err);
          this.inventoryStatus = 'error';
        }
      });
  }

  loadIngredients(): void {
    this.priceCalculatorService.getIngredients()
      .pipe(takeUntil(this.destroy$))
      .subscribe(ingredients => {
        this.ingredients = ingredients;
      });
  }

  loadRecipes(): void {
    this.priceCalculatorService.getRecipes()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (recipes) => {
          this.recipes = recipes;
        },
        error: (err) => {
          console.error('Error loading recipes:', err);
          this.showAlert('Failed to load recipes', 'error');
        }
      });
  }

  loadMenuItems(): void {
    this.menuSubscription?.unsubscribe();
    this.menuSubscription = this.menuService.getMenuItems()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: items => {
          this.menuItems = items;
          this.menuLoadError = false;
          this.menuAvailable = true;
          if (!this.pricingState && !this.pricingBusy && !this.pricingError) this.loadPricingState();
        },
        error: error => {
          console.error('Unable to load menu items', error);
          this.menuLoadError = true;
          this.menuAvailable = false;
          this.pricingError = 'Unable to load menu items. Retry before saving pricing.';
        }
      });
  }

  onMenuItemNameInput(): void {
    this.showMenuItemSuggestions = true;
    this.currentRecipe.menuItemId = undefined;
    this.clearPricingState();
  }

  onMenuItemNameFocus(): void {
    this.showMenuItemSuggestions = true;
  }

  hideMenuItemSuggestions(): void {
    setTimeout(() => {
      this.showMenuItemSuggestions = false;
    }, 150);
  }

  selectMenuItemSuggestion(name: string, event?: Event): void {
    event?.preventDefault();
    this.currentRecipe.menuItemName = name;
    this.showMenuItemSuggestions = false;
    this.onMenuItemNameChange();
  }

  get currentLinkedMenuItem(): MenuItem | null {
    const recipeMenuItemId = this.currentRecipe.menuItemId;
    if (recipeMenuItemId) {
      const byId = this.menuItems.find(m => m.id === recipeMenuItemId);
      if (byId && byId.name.trim().toLowerCase() === this.currentRecipe.menuItemName.trim().toLowerCase()) return byId;
    }

    const name = (this.currentRecipe.menuItemName || '').trim().toLowerCase();
    if (!name) return null;

    const matches = this.menuItems.filter(m => (m.name || '').trim().toLowerCase() === name);
    return matches.length === 1 ? matches[0] : null;
  }

  clearPricingState(): void {
    this.pricingSubscription?.unsubscribe();
    this.pricingState = null;
    this.pricingOutletId = null;
    this.draftCafePrice = null;
    this.draftAggregatorPrice = null;
    this.pricingBusy = false;
    this.pricingError = null;
  }

  get hasSelectedPricingOutlet(): boolean {
    return !!this.outletService.getSelectedOutletId();
  }

  loadPricingState(): void {
    this.clearPricingState();
    const outletId = this.outletService.getSelectedOutletId();
    const menuItem = this.currentLinkedMenuItem;
    if (!outletId || !menuItem) return;
    this.pricingOutletId = outletId;
    this.pricingBusy = true;
    this.pricingSubscription = this.menuService.getPricingState(menuItem.id, outletId)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: state => {
          this.pricingState = state;
          this.draftCafePrice = state.draft?.cafePrice ?? state.current.cafePrice;
          this.draftAggregatorPrice = state.draft?.aggregatorPrice ?? state.current.aggregatorPrice;
          this.pricingBusy = false;
        },
        error: error => {
          console.error('Unable to load menu pricing', error);
          this.pricingBusy = false;
          this.pricingError = 'Unable to load pricing for this outlet. Retry before saving.';
        }
      });
  }

  get canSavePricingDraft(): boolean {
    return !!this.pricingState && !!this.pricingOutletId && !this.pricingBusy && !this.pricingError &&
      this.draftCafePrice !== null && Number.isFinite(this.draftCafePrice) &&
      this.draftCafePrice > 0 && this.draftCafePrice <= 100000 &&
      this.draftAggregatorPrice !== null && Number.isFinite(this.draftAggregatorPrice) &&
      this.draftAggregatorPrice > 0 && this.draftAggregatorPrice <= 100000;
  }

  private emptyPricingAssumptions(): RecipePricingAssumptions {
    return {
      targetMarginPercentage: null,
      zomato: { deductionPercentage: null, fixedDeduction: null },
      swiggy: { deductionPercentage: null, fixedDeduction: null },
      aggregator: { deductionPercentage: null, fixedDeduction: null }
    };
  }

  private normalizePricingAssumptions(value?: RecipePricingAssumptions | null): RecipePricingAssumptions {
    const zomato = value?.zomato;
    const swiggy = value?.swiggy;
    const matchingLegacy = zomato && swiggy &&
      zomato.deductionPercentage === swiggy.deductionPercentage &&
      zomato.fixedDeduction === swiggy.fixedDeduction ? zomato : null;
    const aggregator = value?.aggregator ?? matchingLegacy;
    return {
      targetMarginPercentage: value?.targetMarginPercentage ?? null,
      zomato: {
        deductionPercentage: value?.zomato?.deductionPercentage ?? null,
        fixedDeduction: value?.zomato?.fixedDeduction ?? null
      },
      swiggy: {
        deductionPercentage: value?.swiggy?.deductionPercentage ?? null,
        fixedDeduction: value?.swiggy?.fixedDeduction ?? null
      },
      aggregator: {
        deductionPercentage: aggregator?.deductionPercentage ?? null,
        fixedDeduction: aggregator?.fixedDeduction ?? null
      }
    };
  }

  get pricingAssumptions(): RecipePricingAssumptions {
    return this.currentRecipe.pricingAssumptions!;
  }

  private validPercentage(value: number | null | undefined): boolean {
    return value == null || (Number.isFinite(value) && value >= 0 && value < 100);
  }

  get pricingAssumptionsValid(): boolean {
    const assumptions = this.pricingAssumptions;
    return this.validPercentage(assumptions.targetMarginPercentage) &&
      [assumptions.zomato, assumptions.swiggy, assumptions.aggregator].every(platform =>
        this.validPercentage(platform.deductionPercentage) &&
        (platform.fixedDeduction == null ||
          (Number.isFinite(platform.fixedDeduction) && platform.fixedDeduction >= 0)));
  }

  get aggregatorEstimate(): { payout: number | null; opexContribution: number | null; profit: number | null; targetPrice: number | null } | null {
    const rate = this.recipeSettings?.aggregatorDeductionPercentage;
    if (rate == null || !this.validPercentage(rate)) return null;
    return this.channelEstimate(this.draftAggregatorPrice, this.recipeSettings?.aggregatorTargetMargin, rate);
  }

  get cafeEstimate(): { payout: number | null; opexContribution: number | null; profit: number | null; targetPrice: number | null } {
    return this.channelEstimate(this.draftCafePrice, this.recipeSettings?.cafeTargetMargin, 0);
  }

  get opexContributionPercentage(): number | null {
    const rate = this.recipeSettings?.opexThreshold;
    return rate != null && this.validPercentage(rate) ? rate : null;
  }

  get contributionSettingsError(): string | null {
    if (this.recipeSettingsLoading || !this.recipeSettings) return null;
    const rate = this.opexContributionPercentage;
    if (rate == null) return 'Set an Opex contribution percentage in Recipe Settings (zero is valid).';
    if ([this.recipeSettings.cafeTargetMargin, this.recipeSettings.aggregatorTargetMargin]
        .some(margin => margin != null && margin + rate >= 100)) {
      return 'Each target margin plus Opex contribution must be less than 100%.';
    }
    return null;
  }

  private channelEstimate(price: number | null, target: number | null | undefined, deduction: number) {
    const payout = price != null && Number.isFinite(price) && price > 0
      ? price * (1 - deduction / 100) : null;
    const rate = this.opexContributionPercentage;
    const opexContribution = payout == null || rate == null ? null : payout * rate / 100;
    const cost = this.directCost;
    return {
      payout, opexContribution,
      profit: cost == null || payout == null || opexContribution == null ? null : payout - cost - opexContribution,
      targetPrice: cost == null || cost <= 0 || target == null || !this.validPercentage(target) ||
        rate == null || target + rate >= 100 ? null :
        Math.ceil((cost / (1 - (target + rate) / 100) / (1 - deduction / 100)) * 100 - 1e-9) / 100
    };
  }

  get foodCost(): number | null {
    const cost = this.calculation?.breakdown;
    return cost ? cost.ingredientSubtotal + cost.wastage + cost.oil : null;
  }

  get directCost(): number | null {
    return this.foodCost == null ? null : this.foodCost + (this.calculation?.breakdown.studioDirectCosts ?? 0);
  }

  get cafeTargetPrice(): number | null {
    return this.cafeEstimate.targetPrice;
  }

  exceedsThreshold(cost: number | null, price: number | null, threshold: number | null | undefined): boolean {
    return cost !== null && price !== null && Number.isFinite(price) && price > 0 &&
      threshold != null && cost / price * 100 > threshold;
  }

  get hasLegacyPlatformDifferences(): boolean {
    const { zomato, swiggy } = this.pricingAssumptions;
    return (zomato.deductionPercentage != null || zomato.fixedDeduction != null ||
      swiggy.deductionPercentage != null || swiggy.fixedDeduction != null) &&
      (zomato.deductionPercentage !== swiggy.deductionPercentage || zomato.fixedDeduction !== swiggy.fixedDeduction);
  }

  retryPricing(): void {
    if (this.currentLinkedMenuItem) {
      this.loadPricingState();
    } else {
      this.pricingError = null;
      this.loadMenuItems();
    }
  }

  get canPublishPricingDraft(): boolean {
    const draft = this.pricingState?.draft;
    return !!draft && this.canSavePricingDraft &&
      this.draftCafePrice === draft.cafePrice && this.draftAggregatorPrice === draft.aggregatorPrice;
  }

  savePricingDraft(): void {
    if (!this.canSavePricingDraft || !this.pricingState || !this.pricingOutletId ||
        this.draftCafePrice === null || this.draftAggregatorPrice === null) return;
    this.pricingBusy = true;
    this.pricingError = null;
    this.pricingSubscription = this.menuService.savePricingDraft(
      this.pricingState.menuItemId, this.pricingOutletId, this.pricingState,
      this.draftCafePrice, this.draftAggregatorPrice
    ).pipe(takeUntil(this.destroy$)).subscribe({
      next: state => {
        this.pricingState = state;
        this.pricingBusy = false;
        this.showAlert('Pricing draft saved. Live prices have not changed.', 'success');
      },
      error: error => this.handlePricingError(error)
    });
  }

  publishPricingDraft(): void {
    const state = this.pricingState;
    const outletId = this.pricingOutletId;
    const draft = state?.draft;
    if (!this.canPublishPricingDraft || !state || !outletId || !draft) return;
    if (!confirm(`Publish Cafe Price ₹${draft.cafePrice} and Aggregator Price ₹${draft.aggregatorPrice} for ${state.menuItemName} at this outlet? Cafe Price will apply to website and cafe orders. Aggregator Price is a reference only.`)) return;
    this.pricingBusy = true;
    this.pricingError = null;
    this.pricingSubscription = this.menuService.publishPricingDraft(state.menuItemId, outletId, draft.version)
      .pipe(takeUntil(this.destroy$)).subscribe({
        next: published => {
          this.pricingState = published;
          this.pricingBusy = false;
          this.loadMenuItems();
          this.showAlert('Prices published for this outlet.', 'success');
        },
        error: error => this.handlePricingError(error)
      });
  }

  private handlePricingError(error: unknown): void {
    console.error('Unable to save or publish pricing', error);
    this.pricingBusy = false;
    this.pricingError = error instanceof HttpErrorResponse && error.status === 409
      ? 'Prices or the draft changed. Reload and review them before trying again.'
      : 'Unable to save or publish pricing. Please try again.';
  }

  get currentRecipeImageUrl(): string {
    const menuItem = this.currentLinkedMenuItem;
    return menuItem?.imageThumbnailUrl || menuItem?.imageUrl ||
      this.currentRecipe.imageThumbnailUrl || this.currentRecipe.imageUrl || '';
  }

  onRecipeImageSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input?.files?.[0];
    if (!file) return;

    const validTypes = ['image/jpeg', 'image/png', 'image/webp', 'image/gif'];
    if (!validTypes.includes(file.type)) {
      this.showAlert('Please select a valid image file (JPEG, PNG, WebP, or GIF).', 'error');
      input.value = '';
      return;
    }

    if (file.size > 5 * 1024 * 1024) {
      this.showAlert('Image must be less than 5MB.', 'error');
      input.value = '';
      return;
    }

    this.recipeImageFile = file;
    const reader = new FileReader();
    reader.onload = (e) => {
      this.recipeImagePreview = (e.target?.result as string) || null;
    };
    reader.readAsDataURL(file);
  }

  clearRecipeImageSelection(): void {
    this.recipeImageFile = null;
    this.recipeImagePreview = null;
  }

  uploadRecipeImage(): void {
    this.uploadRecipeImageInternal();
  }

  uploadAndSaveRecipe(): void {
    if (!this.recipeImageFile) {
      this.showAlert('Please choose an image first.', 'error');
      return;
    }

    const menuItem = this.currentLinkedMenuItem;
    if (!menuItem?.id) {
      this.showAlert('Save recipe/menu item first, then use Upload + Save.', 'warning');
      return;
    }

    this.uploadRecipeImageInternal(() => {
      this.saveCurrentRecipe();
    });
  }

  private uploadRecipeImageInternal(onSuccess?: () => void): void {
    if (!this.recipeImageFile) {
      this.showAlert('Please choose an image first.', 'error');
      return;
    }

    const menuItem = this.currentLinkedMenuItem;
    if (!menuItem?.id) {
      this.showAlert('Save recipe/menu item first, then upload image.', 'warning');
      return;
    }

    this.recipeImageUploading = true;

    const formData = new FormData();
    formData.append('file', this.recipeImageFile);

    this.http.post<{ imageUrl?: string; thumbnailUrl?: string }>(`${environment.apiUrl}/menu/${menuItem.id}/image`, formData)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (response) => {
          this.recipeImageUploading = false;
          this.recipeImageFile = null;
          this.recipeImagePreview = null;

          if (response?.imageUrl) {
            menuItem.imageUrl = response.imageUrl;
          }
          if (response?.thumbnailUrl) {
            menuItem.imageThumbnailUrl = response.thumbnailUrl;
          }

          this.loadMenuItems();
          this.showAlert('Menu image uploaded successfully.', 'success');
          onSuccess?.();
        },
        error: (error) => {
          this.recipeImageUploading = false;
          console.error('Error uploading recipe image:', error);
          this.showAlert(error?.error?.error || 'Failed to upload image.', 'error');
        }
      });
  }

  loadOverheadCosts(): void {
    this.overheadCostService.getAllOverheadCosts()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (costs) => {
          this.overheadCosts = costs;
          // Trigger change detection
          setTimeout(() => {
          }, 0);
        },
        error: (err) => {
          console.error('[Price Calculator] Error loading overhead costs:', err);
          this.showAlert('Failed to load overhead costs', 'error');
        }
      });
  }

  // ===== OVERHEAD COST MANAGEMENT =====

  getTotalPerDayOverheadCost(): number {
    return this.overheadCosts.reduce((total, cost) => {
      const perDay = cost.costPerDay ?? (cost.monthlyCost / cost.workingDaysPerMonth);
      return total + perDay;
    }, 0);
  }

  getEmptyOverheadCost(): OverheadCost {
    return {
      costType: '',
      monthlyCost: 0,
      operationalHoursPerDay: 11,
      workingDaysPerMonth: 30,
      isActive: true,
      description: ''
    };
  }

  openOverheadModal(overheadCost?: OverheadCost): void {
    if (overheadCost) {
      this.editingOverheadCost = overheadCost;
      this.overheadForm = { ...overheadCost };
    } else {
      this.editingOverheadCost = null;
      this.overheadForm = this.getEmptyOverheadCost();
    }
    this.showOverheadModal = true;
  }

  closeOverheadModal(): void {
    this.showOverheadModal = false;
    this.editingOverheadCost = null;
    this.overheadForm = this.getEmptyOverheadCost();
  }

  saveOverheadCost(): void {
    if (!this.overheadForm.costType || this.overheadForm.monthlyCost <= 0) {
      this.uiStore.warning('Please fill in all required fields with valid values.');
      return;
    }

    if (this.editingOverheadCost?.id) {
      this.overheadCostService.updateOverheadCost(this.editingOverheadCost.id, this.overheadForm)
        .subscribe({
          next: () => {
            this.closeOverheadModal();
            this.loadOverheadCosts();
            this.showAlert('Overhead cost updated successfully', 'success');
            // Recalculate if preparation time is set
            if (this.preparationTimeMinutes > 0) {
              this.calculateOverheadCosts();
            }
          },
          error: (err) => {
            console.error('Error updating overhead cost:', err);
            this.showAlert('Failed to update overhead cost', 'error');
          }
        });
    } else {
      this.overheadCostService.createOverheadCost(this.overheadForm)
        .subscribe({
          next: () => {
            this.closeOverheadModal();
            this.loadOverheadCosts();
            this.showAlert('Overhead cost added successfully', 'success');
          },
          error: (err) => {
            console.error('Error adding overhead cost:', err);
            this.showAlert('Failed to add overhead cost', 'error');
          }
        });
    }
  }

  deleteOverheadCost(id?: string): void {
    if (!id) return;
    if (confirm('Are you sure you want to delete this overhead cost?')) {
      this.overheadCostService.deleteOverheadCost(id).subscribe({
        next: () => {
          this.loadOverheadCosts();
          this.showAlert('Overhead cost deleted successfully', 'success');
          // Recalculate if preparation time is set
          if (this.preparationTimeMinutes > 0) {
            this.calculateOverheadCosts();
          }
        },
        error: (err) => {
          console.error('Error deleting overhead cost:', err);
          this.showAlert('Failed to delete overhead cost', 'error');
        }
      });
    }
  }

  calculateOverheadCosts(): void {
    if (this.preparationTimeMinutes <= 0) {
      this.overheadAllocation = null;
      return;
    }

    if (this.isCalculatingOverhead) {
      return; // Already calculating, prevent duplicate calls
    }

    this.isCalculatingOverhead = true;
    this.overheadCostService.calculateOverheadAllocation(this.preparationTimeMinutes)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (allocation) => {
          this.overheadAllocation = allocation;
          // Update recipe overhead costs
          if (allocation && allocation.costs) {
            this.currentRecipe.overheadCosts.labourCharge =
              allocation.costs.find(c => c.costType.toLowerCase() === 'labour')?.allocatedCost || 10;
            this.currentRecipe.overheadCosts.rentAllocation =
              allocation.costs.find(c => c.costType.toLowerCase() === 'rent')?.allocatedCost || 5;
            this.currentRecipe.overheadCosts.electricityCharge =
              allocation.costs.find(c => c.costType.toLowerCase() === 'electricity')?.allocatedCost || 3;
          }
          this.isCalculatingOverhead = false;
          // Reload overhead costs from database to reflect any updates
          this.loadOverheadCosts();
          this.calculatePrice(); // Now recalculate with updated overhead costs
        },
        error: (err) => {
          console.error('Error calculating overhead costs:', err);
          this.showAlert('Failed to calculate overhead costs', 'error');
          this.isCalculatingOverhead = false;
        }
      });
  }

  initializeDefaultOverheadCosts(): void {
    if (confirm('This will create default overhead costs (Rent, Labour, Electricity). Continue?')) {
      this.overheadCostService.initializeDefaultOverheadCosts()
        .subscribe({
          next: () => {
            this.loadOverheadCosts();
            this.showAlert('Default overhead costs initialized successfully', 'success');
          },
          error: (err) => {
            console.error('Error initializing default overhead costs:', err);
            this.showAlert('Failed to initialize default overhead costs', 'error');
          }
        });
    }
  }

  // ===== INGREDIENT MANAGEMENT =====

  getEmptyIngredient(): Ingredient {
    return {
      name: '',
      category: 'others',
      marketPrice: 0,
      unit: 'kg',
      isActive: true
    };
  }

  openIngredientModal(ingredient?: Ingredient): void {
    if (ingredient) {
      this.editingIngredient = ingredient;
      this.ingredientForm = { ...ingredient };
    } else {
      this.editingIngredient = null;
      this.ingredientForm = this.getEmptyIngredient();
    }
    this.showIngredientModal = true;
  }

  closeIngredientModal(): void {
    this.showIngredientModal = false;
    this.editingIngredient = null;
    this.ingredientForm = this.getEmptyIngredient();
  }

  saveIngredient(): void {
    if (!this.ingredientForm.name || this.ingredientForm.marketPrice <= 0) {
      this.uiStore.warning('Please fill in all required fields with valid values.');
      return;
    }

    if (this.editingIngredient?.id) {
      this.priceCalculatorService.updateIngredient(this.editingIngredient.id, this.ingredientForm)
        .subscribe({
          next: (response: any) => {
            // Update the ingredient in-place to maintain object reference
            const index = this.ingredients.findIndex(i => i.id === this.editingIngredient?.id);
            if (index !== -1) {
              // Update properties individually instead of replacing the object
              Object.assign(this.ingredients[index], {
                ...this.ingredientForm,
                ...response,
                isActive: response?.isActive ?? this.ingredientForm.isActive ?? true
              });
            }

            this.closeIngredientModal();

            // Check for price change alert
            if (response?.priceChangeAlert) {
              this.showAlert(
                response.priceChangeAlert.message,
                Math.abs(response.priceChangeAlert.percentage) >= 20 ? 'error' : 'warning',
                8000
              );
            } else {
              this.showAlert('Ingredient updated successfully', 'success');
            }
          },
          error: (err) => {
            console.error('Error updating ingredient:', err);
            this.showAlert('Failed to update ingredient', 'error');
          }
        });
    } else {
      this.priceCalculatorService.addIngredient(this.ingredientForm)
        .subscribe({
          next: (newIngredient: any) => {
            // Add the new ingredient to the local array
            if (newIngredient) {
              this.ingredients.push({
                ...this.ingredientForm,
                ...newIngredient,
                isActive: newIngredient.isActive ?? true
              });
            } else {
              // Fallback to full reload if no response
              this.loadIngredients();
            }

            this.closeIngredientModal();
            this.showAlert('Ingredient added successfully', 'success');
          },
          error: (err) => {
            console.error('Error adding ingredient:', err);
            this.showAlert('Failed to add ingredient', 'error');
          }
        });
    }
  }

  // Inline editing methods
  startInlineEdit(ingredient: Ingredient): void {
    this.editingInlineId = ingredient.id || null;
    this.inlineEditForm = {
      price: ingredient.marketPrice || 0,
      unit: ingredient.unit || 'kg'
    };
  }

  cancelInlineEdit(): void {
    this.editingInlineId = null;
  }

  saveInlineEdit(ingredient: Ingredient): void {
    if (!ingredient.id || this.inlineEditForm.price <= 0) {
      this.showAlert('Invalid price value', 'error');
      return;
    }

    // Store original values for rollback if needed
    const originalPrice = ingredient.marketPrice;
    const originalUnit = ingredient.unit;

    const updatedIngredient: Partial<Ingredient> = {
      ...ingredient,
      marketPrice: this.inlineEditForm.price,
      unit: this.inlineEditForm.unit as any,
      isActive: ingredient.isActive ?? true // Preserve or default to true
    };

    this.priceCalculatorService.updateIngredient(ingredient.id, updatedIngredient)
      .subscribe({
        next: (response: any) => {
          // Update properties in-place to maintain object reference
          const index = this.ingredients.findIndex(i => i.id === ingredient.id);
          if (index !== -1) {
            // Update properties individually instead of replacing the object
            const existingIng = this.ingredients[index];

            if (response) {
              // Apply all response properties to the existing object
              Object.assign(existingIng, {
                ...response,
                isActive: response.isActive ?? existingIng.isActive ?? true
              });
            } else {
              // If no response, just update the price and unit
              existingIng.marketPrice = this.inlineEditForm.price;
              existingIng.unit = this.inlineEditForm.unit as any;
            }
          }

          // Close edit mode after successful update
          this.editingInlineId = null;

          // Check for major price change alert
          if (response?.priceChangeAlert) {
            const alert = response.priceChangeAlert;
            this.showAlert(
              `⚠️ ${ingredient.name}: ${alert.message}`,
              Math.abs(alert.percentage) >= 20 ? 'error' : 'warning',
              10000
            );
          } else {
            this.showAlert(`${ingredient.name} price updated`, 'success', 3000);
          }
        },
        error: (err) => {
          console.error('Error updating price:', err);
          // Rollback optimistic update on error
          const index = this.ingredients.findIndex(i => i.id === ingredient.id);
          if (index !== -1) {
            this.ingredients[index].marketPrice = originalPrice;
            this.ingredients[index].unit = originalUnit;
          }
          this.showAlert('Failed to update price', 'error');
          this.editingInlineId = null;
        }
      });
  }

  isEditingInline(ingredient: Ingredient): boolean {
    return this.editingInlineId === ingredient.id;
  }

  deleteIngredient(id?: string): void {
    if (!id) return;
    if (confirm('Are you sure you want to delete this ingredient?')) {
      this.priceCalculatorService.deleteIngredient(id).subscribe({
        next: () => {
          // Remove from local array instead of reloading all
          this.ingredients = this.ingredients.filter(ing => ing.id !== id);
          this.showAlert('Ingredient deleted successfully', 'success');
        },
        error: (err) => {
          console.error('Error deleting ingredient:', err);
          this.showAlert('Failed to delete ingredient', 'error');
        }
      });
    }
  }

  get allAvailableIngredients(): Ingredient[] {
    // Convert inventory items to ingredient format with live cost per unit
    const inventoryAsIngredients: Ingredient[] = this.inventoryItems
      .filter(item => item.isActive)
      .map(item => ({
        id: item.ingredientId || item.id,
        name: item.ingredientName,
        category: item.category,
        marketPrice: item.costPerUnit > 0 ? item.costPerUnit : (item.lastPurchasePrice || 0),
        unit: (item.unit as any) || 'kg',
        isActive: item.isActive,
        priceSource: 'inventory',
        lastUpdated: item.updatedAt
      }));

    // Convert frozen items to ingredient format
    const frozenAsIngredients: Ingredient[] = this.frozenItems
      .filter(item => item.isActive)
      .map(item => ({
        id: item.id,
        name: item.itemName,
        category: 'frozen',
        marketPrice: item.perPiecePrice,
        unit: 'pc' as const,
        isActive: item.isActive,
        priceSource: 'frozen',
        lastUpdated: item.updatedAt
      }));

    // Combine regular ingredients, inventory items, and frozen items (deduped by name)
    const ingredientMap = new Map<string, Ingredient>();

    // 1. Regular database/defaults ingredients
    for (const ing of this.ingredients) {
      if (ing?.name) {
        ingredientMap.set(ing.name.trim().toLowerCase(), ing);
      }
    }

    // 2. Inventory items (override market price with live inventory cost if present)
    for (const inv of inventoryAsIngredients) {
      if (inv?.name) {
        const key = inv.name.trim().toLowerCase();
        const existing = ingredientMap.get(key);
        if (existing) {
          ingredientMap.set(key, {
            ...existing,
            id: existing.id || inv.id,
            marketPrice: inv.marketPrice > 0 ? inv.marketPrice : existing.marketPrice,
            unit: inv.unit || existing.unit,
            priceSource: 'inventory'
          });
        } else {
          ingredientMap.set(key, inv);
        }
      }
    }

    // 3. Frozen items
    for (const frozen of frozenAsIngredients) {
      if (frozen?.name) {
        ingredientMap.set(frozen.name.trim().toLowerCase(), frozen);
      }
    }

    return Array.from(ingredientMap.values());
  }

  get filteredIngredients(): Ingredient[] {
    const allIngredients = this.allAvailableIngredients;

    const filtered = allIngredients.filter(ing => {
      const matchesSearch = !this.ingredientSearchTerm ||
        ing.name.toLowerCase().includes(this.ingredientSearchTerm.toLowerCase());
      const matchesCategory = !this.selectedCategory || ing.category?.toLowerCase() === this.selectedCategory.toLowerCase();
      // Show ingredient if isActive is true or undefined (default to active)
      const isActiveOrUndefined = ing.isActive !== false;
      return matchesSearch && matchesCategory && isActiveOrUndefined;
    });

    // Sort alphabetically by name (case-insensitive)
    return filtered.sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));
  }

  get ingredientDashboard() {
    const managedById = new Map(this.ingredients.filter(item => !!item.id).map(item => [item.id, item]));
    const inventoryById = new Map<string, Inventory[]>();
    const inventoryByName = new Map<string, Inventory[]>();
    for (const item of this.inventoryItems.filter(item => item.isActive)) {
      if (item.ingredientId) {
        const matches = inventoryById.get(item.ingredientId) ?? [];
        matches.push(item);
        inventoryById.set(item.ingredientId, matches);
      }
      const name = item.ingredientName.trim().toLowerCase();
      const matches = inventoryByName.get(name) ?? [];
      matches.push(item);
      inventoryByName.set(name, matches);
    }
    const rows: IngredientTableRow[] = this.allAvailableIngredients.map(ingredient => {
      const managed = ingredient.id ? managedById.get(ingredient.id) : undefined;
      const byId = managed?.id ? inventoryById.get(managed.id) ?? [] : [];
      const byName = inventoryByName.get(ingredient.name.trim().toLowerCase()) ?? [];
      const matches = byId.length ? byId : byName;
      const item = matches.length === 1 ? matches[0] : undefined;
      let stock: IngredientStock = 'unknown';
      if (this.inventoryStatus === 'ready') {
        if (matches.length > 1) stock = 'unknown';
        else if (!item) stock = 'not-tracked';
        else if (item.currentStock <= 0) stock = 'out-of-stock';
        else if (item.currentStock <= item.minimumStock) stock = 'low-stock';
        else stock = 'in-stock';
      }
      return { ingredient, managed, inventory: item, stock,
        priceAvailable: ingredient.marketPrice != null && Number.isFinite(ingredient.marketPrice) };
    });
    const search = this.ingredientSearchTerm.trim().toLowerCase();
    const filtered = rows.filter(row =>
      (!search || row.ingredient.name.toLowerCase().includes(search)) &&
      (!this.selectedCategory || row.ingredient.category?.toLowerCase() === this.selectedCategory.toLowerCase()) &&
      (!this.ingredientStatusFilter || (this.ingredientStatusFilter === 'active' ? row.ingredient.isActive !== false : row.ingredient.isActive === false)) &&
      (!this.ingredientStockFilter || row.stock === this.ingredientStockFilter)
    ).sort((a, b) => a.ingredient.name.localeCompare(b.ingredient.name, undefined, { sensitivity: 'base' }));
    const pageCount = Math.max(1, Math.ceil(filtered.length / this.ingredientPageSize));
    const page = Math.min(this.ingredientPage, pageCount);
    const start = (page - 1) * this.ingredientPageSize;
    return {
      total: rows.length,
      active: rows.filter(row => row.ingredient.isActive !== false).length,
      low: rows.filter(row => row.stock === 'low-stock').length,
      out: rows.filter(row => row.stock === 'out-of-stock').length,
      unpriced: rows.filter(row => !row.priceAvailable).length,
      autoUpdate: rows.filter(row => row.managed?.autoUpdateEnabled).length,
      totalFiltered: filtered.length, page, pageCount, start,
      rows: filtered.slice(start, start + this.ingredientPageSize)
    };
  }

  // ===== PRICE TRACKING METHODS =====

  refreshIngredientPrice(ingredient: Ingredient): void {
    if (!ingredient.id || this.isRefreshingPrice) return;

    this.isRefreshingPrice = true;
    this.refreshingIngredientId = ingredient.id;

    this.priceCalculatorService.refreshIngredientPrice(ingredient.id)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (result) => {
          this.isRefreshingPrice = false;
          this.refreshingIngredientId = null;

          if (result.success) {
            const changePercent = result.data?.priceChange || 0;
            const alertType = Math.abs(changePercent) > 15 ? 'warning' : 'success';

            this.showAlert(
              `✅ ${ingredient.name}: Price updated to ₹${result.data?.ingredient?.marketPrice || 0} (${changePercent > 0 ? '+' : ''}${changePercent.toFixed(2)}%)`,
              alertType
            );
            this.loadIngredients(); // Reload to get updated data
          } else {
            this.showAlert(`❌ Failed to refresh price for ${ingredient.name}: ${result.error || 'Unknown error'}`, 'error');
          }
        },
        error: (err) => {
          this.isRefreshingPrice = false;
          this.refreshingIngredientId = null;
          this.showAlert(`❌ Error refreshing price for ${ingredient.name}`, 'error');
        }
      });
  }

  bulkRefreshPrices(): void {
    if (this.isRefreshingPrice) return;

    this.isRefreshingPrice = true;
    this.showAlert('🔄 Starting bulk price refresh...', 'success');

    this.priceCalculatorService.bulkRefreshPrices()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (result) => {
          this.isRefreshingPrice = false;

          if (result.success) {
            this.showAlert(
              `✅ Bulk refresh completed: ${result.updated} updated, ${result.failed} failed`,
              result.failed > 0 ? 'warning' : 'success'
            );
            this.loadIngredients();
          } else {
            this.showAlert(`❌ Bulk refresh failed: ${result.error}`, 'error');
          }
        },
        error: (err) => {
          this.isRefreshingPrice = false;
          this.showAlert('❌ Error during bulk refresh', 'error');
        }
      });
  }

  toggleAutoUpdate(ingredient: Ingredient): void {
    if (!ingredient.id || this.autoUpdatePendingId) return;

    this.autoUpdatePendingId = ingredient.id;
    this.priceCalculatorService.toggleAutoUpdate(ingredient.id)
      .pipe(takeUntil(this.destroy$), finalize(() => { this.autoUpdatePendingId = null; }))
      .subscribe({
        next: (result) => {
          if (result.success) {
            ingredient.autoUpdateEnabled = result.autoUpdateEnabled;
            const stored = this.ingredients.find(item => item.id === ingredient.id);
            if (stored) stored.autoUpdateEnabled = result.autoUpdateEnabled;
            this.showAlert(result.message, 'success');
          } else {
            this.showAlert(`Failed to toggle auto-update: ${result.error}`, 'error');
          }
        },
        error: (err) => {
          this.showAlert('Error toggling auto-update', 'error');
        }
      });
  }

  onIngredientAutoUpdateChange(ingredient: Ingredient, event: Event): void {
    if (event.target instanceof HTMLInputElement) event.target.checked = !!ingredient.autoUpdateEnabled;
    this.toggleAutoUpdate(ingredient);
  }

  openPriceHistory(ingredient: Ingredient): void {
    if (!ingredient.id) return;

    this.selectedIngredientForHistory = ingredient;
    this.showPriceHistoryModal = true;
    this.priceHistory = [];
    this.priceTrends = {};

    // Load price history
    this.priceCalculatorService.getPriceHistory(ingredient.id, 30)
      .pipe(takeUntil(this.destroy$))
      .subscribe(history => {
        this.priceHistory = history;
      });

    // Load price trends for chart
    this.priceCalculatorService.getPriceTrends(ingredient.id, 30)
      .pipe(takeUntil(this.destroy$))
      .subscribe(trends => {
        this.priceTrends = trends;
      });
  }

  closePriceHistory(): void {
    this.showPriceHistoryModal = false;
    this.selectedIngredientForHistory = null;
    this.priceHistory = [];
    this.priceTrends = {};
  }

  getPriceSourceBadge(source?: string): { label: string; class: string } {
    switch (source?.toLowerCase()) {
      case 'inventory':
        return { label: '📦 Inventory', class: 'badge-inventory' };
      case 'frozen':
        return { label: '🧊 Frozen', class: 'badge-frozen' };
      case 'agmarknet':
        return { label: '🌾 AGMARKNET', class: 'badge-agri' };
      case 'scraped':
        return { label: '🌐 Web', class: 'badge-web' };
      case 'api':
        return { label: '🔌 API', class: 'badge-api' };
      case 'manual':
      default:
        return { label: '✏️ Manual', class: 'badge-manual' };
    }
  }

  getPriceChangeClass(changePercent?: number): string {
    if (!changePercent) return '';
    if (changePercent > 0) return 'price-increase';
    if (changePercent < 0) return 'price-decrease';
    return '';
  }

  showAlert(message: string, type: 'success' | 'warning' | 'error', duration: number = 5000): void {
    this.priceAlerts.push({ message, type, timestamp: new Date() });

    // Auto-remove after specified duration
    setTimeout(() => {
      this.priceAlerts = this.priceAlerts.filter(a => a.message !== message);
    }, duration);
  }

  dismissAlert(alert: any): void {
    this.priceAlerts = this.priceAlerts.filter(a => a !== alert);
  }

  getChartData(): { labels: string[], values: number[] } {
    if (!this.priceTrends || Object.keys(this.priceTrends).length === 0) {
      return { labels: [], values: [] };
    }

    const entries = Object.entries(this.priceTrends).sort((a, b) => a[0].localeCompare(b[0]));
    return {
      labels: entries.map(([date]) => date),
      values: entries.map(([, price]) => price as number)
    };
  }

  // ===== RECIPE/CALCULATOR MANAGEMENT =====

  getEmptyRecipe(): MenuItemRecipe {
    return {
      menuItemName: '',
      dietaryType: 'veg',
      ingredients: [],
      overheadCosts: {
        labourCharge: 10,
        rentAllocation: 5,
        electricityCharge: 3,
        wastagePercentage: 5,
        miscellaneous: 2
      },
      totalIngredientCost: 0,
      totalOverheadCost: 0,
      totalMakingCost: 0,
      profitMargin: 30,
      suggestedSellingPrice: 0,
      nutrition: {},
      pricingAssumptions: this.emptyPricingAssumptions()
    };
  }

  loadRecipe(recipe: MenuItemRecipe): void {
    const outletId = this.outletService.getSelectedOutletId();
    this.currentRecipe = {
      ...recipe,
      id: recipe.outletId === outletId ? recipe.id : undefined,
      studioSource: recipe.outletId === outletId ? recipe.studioSource : undefined,
      outletId: outletId || undefined,
      dietaryType: this.normalizeDietaryType(recipe.dietaryType),
      ingredients: recipe.ingredients.map(ingredient => ({ ...ingredient })),
      overheadCosts: { ...recipe.overheadCosts },
      nutrition: { ...recipe.nutrition },
      pricingAssumptions: this.normalizePricingAssumptions(recipe.pricingAssumptions)
    };
    this.targetQuantity = 1;

    // Load preparation time if available
    if (recipe.preparationTimeMinutes !== undefined && recipe.preparationTimeMinutes !== null) {
      this.preparationTimeMinutes = recipe.preparationTimeMinutes;
    } else {
      this.preparationTimeMinutes = 0;
    }

    // Load oil usage data if available
    if (recipe.oilUsage) {
      this.fryingTimeMinutes = recipe.oilUsage.fryingTimeMinutes || 0;
      this.oilCapacityLiters = recipe.oilUsage.oilCapacityLiters || 7;
      this.oilPricePer750ml = recipe.oilUsage.oilPricePer750ml || 130;
      this.oilUsageDays = recipe.oilUsage.oilUsageDays || 7;
      this.oilUsageHoursPerDay = recipe.oilUsage.oilUsageHoursPerDay || 12;
      this.calculatedOilCost = recipe.oilUsage.calculatedOilCost || 0;
    } else {
      // Reset oil usage to defaults
      this.fryingTimeMinutes = 0;
      this.oilCapacityLiters = 7;
      this.oilPricePer750ml = 130;
      this.oilUsageDays = 7;
      this.oilUsageHoursPerDay = 12;
      this.calculatedOilCost = 0;
    }

    // Load KPT data if available
    if (recipe.kptAnalysis) {
      this.kptData = { ...recipe.kptAnalysis };
    }

    this.calculatePrice();
    this.loadPricingState();
    this.activeTab = 'calculator';
  }

  onMenuItemNameChange(): void {
    this.showMenuItemSuggestions = false;
    this.clearRecipeImageSelection();

    const matches = this.menuItems.filter(m =>
      (m.name || '').trim().toLowerCase() === (this.currentRecipe.menuItemName || '').trim().toLowerCase()
    );
    const matchingMenuItem = matches.length === 1 ? matches[0] : undefined;
    if (matchingMenuItem?.dietaryType) {
      this.currentRecipe.dietaryType = this.normalizeDietaryType(matchingMenuItem.dietaryType);
    }
    this.currentRecipe.menuItemId = matchingMenuItem?.id;

    // Check if a recipe exists for this menu item
    const existingRecipe = this.recipes.find(
      r => r.menuItemName.toLowerCase() === this.currentRecipe.menuItemName.toLowerCase()
    );

    if (existingRecipe) {
      const confirmLoad = confirm(
        `A recipe for "${existingRecipe.menuItemName}" already exists. Do you want to load it?`
      );
      if (confirmLoad) {
        this.loadRecipe(existingRecipe);
      }
    }

    // Fetch KPT data for this menu item
    this.fetchKptDataForMenuItem();
    this.loadPricingState();
  }

  fetchKptDataForMenuItem(): void {
    if (!this.currentRecipe.menuItemName || this.currentRecipe.menuItemName.trim() === '') {
      this.kptData = null;
      this.kptMessage = '';
      return;
    }

    this.isLoadingKpt = true;
    this.kptMessage = '';

    // Get last 90 days of data
    const endDate = new Date();
    const startDate = new Date();
    startDate.setDate(startDate.getDate() - 90);

    const params = new URLSearchParams();
    params.append('startDate', getIstInputDate(startDate));
    params.append('endDate', getIstInputDate(endDate));
    params.append('includeWebSales', 'true');

    this.http.get<any>(`${environment.apiUrl}/online-sales/kpt-analysis?${params.toString()}`)
      .subscribe({
        next: (response) => {
          if (response.success && response.menuItems) {
            // Find the matching menu item (case-insensitive)
            const menuItemName = this.currentRecipe.menuItemName.toLowerCase().trim();
            const matchingItem = response.menuItems.find((item: any) =>
              item.itemName.toLowerCase().trim() === menuItemName
            );

            if (matchingItem) {
              this.kptData = {
                avgPreparationTime: matchingItem.avgPreparationTime,
                minPreparationTime: matchingItem.minPreparationTime,
                maxPreparationTime: matchingItem.maxPreparationTime,
                medianPreparationTime: matchingItem.medianPreparationTime,
                orderCount: matchingItem.orderCount,
                stdDeviation: matchingItem.stdDeviation
              };

              // Auto-populate preparation time with the average (rounded to nearest minute)
              this.preparationTimeMinutes = Math.round(matchingItem.avgPreparationTime);

              // Calculate overhead costs with the new time
              if (this.preparationTimeMinutes > 0) {
                this.calculateOverheadCosts();
              }

              this.kptMessage = `✅ KPT data loaded from ${matchingItem.orderCount} orders (last 90 days)`;
            } else {
              this.kptData = null;
              this.kptMessage = '⚠️ No KPT data found for this item. Using manual input.';
            }
          }
          this.isLoadingKpt = false;
        },
        error: (error) => {
          console.error('Error fetching KPT data:', error);
          this.kptData = null;
          this.kptMessage = '⚠️ Could not load KPT data. Using manual input.';
          this.isLoadingKpt = false;
        }
      });
  }

  useKptValue(type: 'avg' | 'min' | 'max' | 'median'): void {
    if (!this.kptData) return;

    switch(type) {
      case 'avg':
        this.preparationTimeMinutes = Math.round(this.kptData.avgPreparationTime);
        break;
      case 'min':
        this.preparationTimeMinutes = Math.round(this.kptData.minPreparationTime);
        break;
      case 'max':
        this.preparationTimeMinutes = Math.round(this.kptData.maxPreparationTime);
        break;
      case 'median':
        this.preparationTimeMinutes = Math.round(this.kptData.medianPreparationTime);
        break;
    }

    // Recalculate overhead with the new time
    if (this.preparationTimeMinutes > 0) {
      this.calculateOverheadCosts();
    }
  }

  newRecipe(): void {
    this.currentRecipe = this.getEmptyRecipe();
    this.calculation = null;
    this.targetQuantity = 1;
    this.clearPricingState();
    this.clearRecipeImageSelection();
    this.activeTab = 'calculator';
  }

  openCopyRecipeModal(): void {
    this.showCopyRecipeModal = true;
    this.selectedRecipeToCopy = null;
    this.copyRecipeSearchTerm = '';
  }

  closeCopyRecipeModal(): void {
    this.showCopyRecipeModal = false;
    this.selectedRecipeToCopy = null;
    this.copyRecipeSearchTerm = '';
  }

  get filteredRecipesForCopy(): MenuItemRecipe[] {
    if (!this.copyRecipeSearchTerm) {
      return this.recipes;
    }
    return this.recipes.filter(recipe =>
      recipe.menuItemName.toLowerCase().includes(this.copyRecipeSearchTerm.toLowerCase())
    );
  }

  getMenuItemCategory(recipe: MenuItemRecipe): string {
    const match = this.getRecipeMenuItem(recipe);
    if (!match) return '—';
    return match.categoryName || match.category || '—';
  }

  private getRecipeMenuItem(recipe: MenuItemRecipe): MenuItem | undefined {
    if (!this.menuAvailable) return undefined;
    if (recipe.menuItemId) return this.menuItems.find(item => item.id === recipe.menuItemId);
    const name = recipe.menuItemName.trim().toLowerCase();
    const matches = this.menuItems.filter(item => item.name.trim().toLowerCase() === name);
    return matches.length === 1 ? matches[0] : undefined;
  }

  get filteredRecipes(): MenuItemRecipe[] {
    const search = this.recipeSearchTerm.toLowerCase().trim();
    const filtered = search
      ? this.recipes.filter(recipe => recipe.menuItemName.toLowerCase().includes(search))
      : [...this.recipes];

    const dir = this.recipeSortDir === 'asc' ? 1 : -1;
    filtered.sort((a, b) => {
      if (this.recipeSortBy === 'name') {
        return dir * a.menuItemName.localeCompare(b.menuItemName);
      } else if (this.recipeSortBy === 'category') {
        const catA = this.getMenuItemCategory(a);
        const catB = this.getMenuItemCategory(b);
        return dir * catA.localeCompare(catB);
      } else {
        const priceA = a.totalMakingCost ?? 0;
        const priceB = b.totalMakingCost ?? 0;
        return dir * (priceA - priceB);
      }
    });

    return filtered;
  }

  get savedRecipeDashboard() {
    const rows: SavedRecipeRow[] = this.filteredRecipes.map(recipe => {
      const menuItem = this.getRecipeMenuItem(recipe);
      const needsPricing = this.recipeNeedsPricing(recipe) || !Number.isFinite(recipe.totalMakingCost);
      const cafePrice = menuItem?.cafePrice != null && Number.isFinite(menuItem.cafePrice) ? menuItem.cafePrice : null;
      const profit = !needsPricing && cafePrice != null ? cafePrice - recipe.totalMakingCost : null;
      return {
        recipe, category: menuItem?.categoryName || menuItem?.category || '—',
        image: recipe.imageThumbnailUrl || recipe.imageUrl || menuItem?.imageThumbnailUrl || menuItem?.imageUrl,
        cafePrice, suggestedPrice: !needsPricing && Number.isFinite(recipe.suggestedSellingPrice) ? recipe.suggestedSellingPrice : null,
        needsPricing, profit, margin: profit != null && cafePrice != null && cafePrice > 0 ? profit / cafePrice * 100 : null
      };
    });
    const filtered = rows.filter(row =>
      (!this.recipeCategoryFilter || row.category === this.recipeCategoryFilter) &&
      (!this.recipePricingFilter || (this.recipePricingFilter === 'needs-pricing' ? row.needsPricing : !row.needsPricing)) &&
      (!this.recipeTagFilter || (row.recipe.studioSource?.recipe?.tags ?? []).includes(this.recipeTagFilter))
    );
    const pageCount = Math.max(1, Math.ceil(filtered.length / this.recipePageSize));
    const page = Math.min(this.recipePage, pageCount);
    const start = (page - 1) * this.recipePageSize;
    return { rows: filtered.slice(start, start + this.recipePageSize), totalFiltered: filtered.length,
      page, pageCount, start };
  }

  get recipeCategories(): string[] {
    return [...new Set(this.recipes.map(recipe => this.getMenuItemCategory(recipe)))].sort((a, b) => a.localeCompare(b));
  }

  get recipeTags(): string[] {
    return [...new Set(this.recipes.flatMap(recipe => recipe.studioSource?.recipe?.tags ?? []).filter(Boolean))]
      .sort((a, b) => a.localeCompare(b));
  }

  get pricedRecipeCount(): number {
    return this.recipes.filter(recipe => !this.recipeNeedsPricing(recipe) && Number.isFinite(recipe.totalMakingCost)).length;
  }

  get savedRecipeSummary() {
    const costed = this.pricedRecipeCount;
    return {
      total: this.recipes.length, costed, needsPricing: this.recipes.length - costed,
      cafePrice: this.recipes.filter(recipe => {
        const price = this.getRecipeMenuItem(recipe)?.cafePrice;
        return price != null && Number.isFinite(price);
      }).length,
      withPhoto: this.recipes.filter(recipe => !!(recipe.imageThumbnailUrl || recipe.imageUrl ||
        this.getRecipeMenuItem(recipe)?.imageThumbnailUrl || this.getRecipeMenuItem(recipe)?.imageUrl)).length
    };
  }

  hideBrokenRecipeImage(event: Event): void {
    if (event.target instanceof HTMLImageElement) event.target.hidden = true;
  }

  duplicateSavedRecipe(recipe: MenuItemRecipe): void {
    this.selectedRecipeToCopy = recipe;
    this.copyFromRecipe();
  }

  copyFromRecipe(): void {
    if (!this.selectedRecipeToCopy) {
      this.showAlert('Please select a recipe to copy', 'error');
      return;
    }

    // Deep clone the recipe to avoid reference issues
    const sourceName = this.selectedRecipeToCopy.menuItemName;
    const copiedRecipe: MenuItemRecipe = JSON.parse(JSON.stringify(this.selectedRecipeToCopy));

    // Clear the ID and modify the name to indicate it's a copy
    delete copiedRecipe.id;
    delete copiedRecipe.menuItemId;
    delete copiedRecipe.priceForecast;
    delete copiedRecipe.studioSource;
    copiedRecipe.menuItemName = copiedRecipe.menuItemName + ' (Copy)';

    // Set as current recipe
    this.currentRecipe = copiedRecipe;

    // Load the recipe data properly
    this.loadRecipe(copiedRecipe);

    // Close modal
    this.closeCopyRecipeModal();

    // Show success message
    this.showAlert(`Recipe copied: ${sourceName}`, 'success');

    // Switch to calculator tab
    this.activeTab = 'calculator';
  }

  addIngredientToRecipe(): void {
    if (!this.selectedIngredient || this.ingredientQuantity <= 0) {
      this.uiStore.warning('Please select an ingredient and enter a valid quantity.');
      return;
    }
    const priceUnit = this.ingredientPriceUnit || this.selectedIngredient.unit;
    const priceToUse = this.customIngredientPrice ??
      (priceUnit === this.selectedIngredient.unit ? this.selectedIngredient.marketPrice : null);
    if (priceToUse === null || !Number.isFinite(priceToUse) || priceToUse < 0) {
      this.uiStore.warning('Enter a valid non-negative ingredient price.');
      return;
    }

    const ingredientForCalc = {
      ...this.selectedIngredient,
      marketPrice: priceToUse,
      unit: priceUnit
    };

    let cost: number;
    try {
      cost = this.priceCalculatorService.calculateIngredientCost(
        this.ingredientQuantity, this.ingredientUnit, ingredientForCalc
      );
    } catch (error) {
      if (!(error instanceof RangeError)) throw error;
      this.uiStore.warning(error.message);
      return;
    }

    const usage: IngredientUsage = {
      ingredientId: this.selectedIngredient.id!,
      ingredientName: this.selectedIngredient.name,
      quantity: this.ingredientQuantity,
      unit: this.ingredientUnit,
      unitPrice: priceToUse, // Store the custom price used
      priceUnit,
      totalCost: cost
    };

    this.currentRecipe.ingredients.push(usage);
    this.markStudioRecipeChanged();

    // Reset form
    this.selectedIngredient = null;
    this.selectedIngredientId = '';
    this.ingredientQuantity = 0;
    this.ingredientUnit = 'gm';
    this.customIngredientPrice = null;
    this.ingredientPriceUnit = '';

    this.calculatePrice();
  }

  removeIngredientFromRecipe(index: number): void {
    this.currentRecipe.ingredients.splice(index, 1);
    this.markStudioRecipeChanged();
    this.calculatePrice();
  }

  canEditRecipeIngredient(ingredient: IngredientUsage): boolean {
    return ['kg', 'gm', 'g', 'ml', 'ltr', 'l', 'pc', 'pcs', 'dozen']
      .includes((ingredient.priceUnit || '').trim().toLowerCase());
  }

  markStudioRecipeChanged(): void {
    if (this.currentRecipe.studioSource) {
      this.currentRecipe.studioSource = { ...this.currentRecipe.studioSource, nutritionStale: true, sopStale: true };
    }
  }

  recipeNeedsPricing(recipe: MenuItemRecipe): boolean {
    return recipe.ingredients.some(ingredient =>
      ingredient.needsPricing || ingredient.unitPrice == null || ingredient.totalCost == null);
  }

  get recipePricingError(): string | null {
    return this.recipeNeedsPricing(this.currentRecipe)
      ? 'Enter valid prices or map ingredients marked Needs pricing before totals and recommendations are available. You can still save this recipe.'
      : null;
  }

  resolveRecipeIngredient(index: number, event: Event): void {
    const input = event.target;
    if (!(input instanceof HTMLSelectElement)) return;
    const ingredient = this.currentRecipe.ingredients[index];
    const linked = this.allAvailableIngredients.find(item => item.id === input.value);
    if (!ingredient || !linked?.id) {
      this.uiStore.warning('Choose an ingredient to link this recipe line.');
      return;
    }
    if (ingredient.ingredientName !== linked.name) this.markStudioRecipeChanged();
    Object.assign(ingredient, {
      ingredientId: linked.id, ingredientName: linked.name,
      unitPrice: linked.marketPrice, priceUnit: linked.unit, totalCost: null, needsPricing: true,
      priceSource: 'local'
    });
    try {
      ingredient.totalCost = this.priceCalculatorService.calculateIngredientCost(ingredient.quantity, ingredient.unit, linked);
      ingredient.needsPricing = false;
      ingredient.pricingWarning = undefined;
    } catch (error) {
      if (!(error instanceof RangeError)) throw error;
      ingredient.pricingWarning = error.message;
      this.uiStore.warning(error.message);
    }
    this.calculatePrice();
  }

  updateRecipeIngredient(index: number, field: 'quantity' | 'unit' | 'unitPrice', event: Event): void {
    const input = event.target as HTMLInputElement | HTMLSelectElement;
    const ingredient = this.currentRecipe.ingredients[index];
    if (!ingredient || !this.canEditRecipeIngredient(ingredient)) return;

    const quantity = field === 'quantity' ? Number(input.value) : ingredient.quantity;
    let unit = ingredient.unit;
    const unitPrice = field === 'unitPrice' ? Number(input.value) : ingredient.unitPrice;

    try {
      if (!input.value.trim()) throw new RangeError('Enter a valid quantity and price.');
      if (unitPrice == null) throw new RangeError('Enter a known unit price before calculating this ingredient.');
      if (field === 'unit') {
        const selected = input.value;
        if (selected !== 'kg' && selected !== 'gm' && selected !== 'ml' &&
            selected !== 'ltr' && selected !== 'pc') {
          throw new RangeError('Choose a valid ingredient unit.');
        }
        unit = selected;
      }
      const totalCost = this.priceCalculatorService.calculateIngredientCost(quantity, unit, {
        marketPrice: unitPrice,
        unit: ingredient.priceUnit || ''
      });
      if (quantity !== ingredient.quantity || unit !== ingredient.unit) this.markStudioRecipeChanged();
      Object.assign(ingredient, {
        quantity, unit, unitPrice, totalCost, needsPricing: false, pricingWarning: undefined,
        ...(field === 'unitPrice' ? { priceSource: 'manual' } : {})
      });
      this.calculatePrice();
    } catch (error) {
      if (!(error instanceof RangeError)) throw error;
      input.value = String(ingredient[field]);
      this.uiStore.warning(error.message);
    }
  }

  get costChartGradient(): string {
    const breakdown = this.calculation?.breakdown;
    if (!breakdown || breakdown.makingCost <= 0) return '#e2e8f0';
    const ingredients = breakdown.ingredientSubtotal / breakdown.makingCost * 100;
    const waste = ingredients + breakdown.wastage / breakdown.makingCost * 100;
    const oil = waste + breakdown.oil / breakdown.makingCost * 100;
    return `conic-gradient(#009af1 0% ${ingredients}%, #ffc900 ${ingredients}% ${waste}%, #ff7b13 ${waste}% ${oil}%, #8744ef ${oil}% 100%)`;
  }

  calculatePrice(): void {
    if (this.oilConfigurationError || this.recipePricingError) {
      this.calculation = null;
      return;
    }
    if (this.fryingTimeMinutes > 0) {
      this.calculateOilCost();
      this.currentRecipe.oilUsage = {
        fryingTimeMinutes: this.fryingTimeMinutes,
        oilCapacityLiters: this.oilCapacityLiters,
        oilPricePer750ml: this.oilPricePer750ml,
        oilUsageDays: this.oilUsageDays,
        oilUsageHoursPerDay: this.oilUsageHoursPerDay,
        calculatedOilCost: this.calculatedOilCost
      };
    } else {
      this.calculatedOilCost = 0;
      this.currentRecipe.oilUsage = undefined;
    }

    this.calculation = this.priceCalculatorService.calculateRecipePrice(this.currentRecipe);
    this.currentRecipe.totalIngredientCost = this.calculation.breakdown.ingredientSubtotal;
    this.currentRecipe.totalOverheadCost = this.calculation.breakdown.overheadSubtotal;
    this.currentRecipe.totalMakingCost = this.calculation.breakdown.makingCost;
    this.currentRecipe.suggestedSellingPrice = this.calculation.breakdown.sellingPrice;

  }

  get oilConfigurationError(): string | null {
    if (!Number.isFinite(this.fryingTimeMinutes) || this.fryingTimeMinutes < 0) {
      return 'Enter a valid non-negative frying time.';
    }
    if (this.fryingTimeMinutes > 0 && (
      !Number.isFinite(this.oilCapacityLiters) || this.oilCapacityLiters <= 0 ||
      !Number.isFinite(this.oilPricePer750ml) || this.oilPricePer750ml < 0 ||
      !Number.isFinite(this.oilUsageDays) || this.oilUsageDays <= 0 ||
      !Number.isFinite(this.oilUsageHoursPerDay) || this.oilUsageHoursPerDay <= 0
    )) {
      return 'Enter a valid oil capacity, price, usage days and hours before calculating.';
    }
    return null;
  }

  calculateOilCost(): void {
    // Formula:
    // 1. Total oil cost = (oilCapacityLiters / 0.75) * oilPricePer750ml
    // 2. Total usage minutes = oilUsageDays * oilUsageHoursPerDay * 60
    // 3. Cost per minute = Total oil cost / Total usage minutes
    // 4. Item oil cost = Cost per minute * fryingTimeMinutes

    const totalOilCost = (this.oilCapacityLiters / 0.75) * this.oilPricePer750ml;
    const totalUsageMinutes = this.oilUsageDays * this.oilUsageHoursPerDay * 60;
    const costPerMinute = totalOilCost / totalUsageMinutes;
    this.calculatedOilCost = costPerMinute * this.fryingTimeMinutes;

  }

  saveCurrentRecipe(): void {
    if (this.oilConfigurationError) {
      this.uiStore.warning(this.oilConfigurationError);
      return;
    }
    if (!this.currentRecipe.menuItemName) {
      this.uiStore.warning('Please enter a menu item name.');
      return;
    }

    if (!this.pricingAssumptionsValid) {
      this.uiStore.warning('Enter percentages from 0 to less than 100 and non-negative fixed deductions.');
      return;
    }

    if (this.currentRecipe.ingredients.length === 0) {
      this.uiStore.warning('Please add at least one ingredient.');
      return;
    }

    const outletId = this.outletService.getSelectedOutletId();
    if (!outletId) {
      this.uiStore.warning('Select an outlet before saving a recipe.');
      return;
    }

    const nutrition = this.currentRecipe.nutrition;
    if (nutrition && Object.values(nutrition).some(value =>
      value !== null && value !== undefined && (!Number.isFinite(value) || value < 0 || value > 100000)
    )) {
      this.uiStore.warning('Nutrition values must be numbers from 0 to 100000.');
      return;
    }

    // Set menuItemId if the menu item exists
    const matchingMenuItem = this.currentLinkedMenuItem;
    if (matchingMenuItem) {
      this.currentRecipe.menuItemId = matchingMenuItem.id;
      this.currentRecipe.dietaryType = this.normalizeDietaryType(this.currentRecipe.dietaryType || matchingMenuItem.dietaryType);
    } else {
      // Clear menuItemId if no matching menu item
      this.currentRecipe.menuItemId = undefined;
      this.currentRecipe.dietaryType = this.normalizeDietaryType(this.currentRecipe.dietaryType);
    }

    this.currentRecipe.outletId = outletId;

    // Add oil usage data to recipe if frying time is specified
    if (this.fryingTimeMinutes > 0) {
      this.currentRecipe.oilUsage = {
        fryingTimeMinutes: this.fryingTimeMinutes,
        oilCapacityLiters: this.oilCapacityLiters,
        oilPricePer750ml: this.oilPricePer750ml,
        oilUsageDays: this.oilUsageDays,
        oilUsageHoursPerDay: this.oilUsageHoursPerDay,
        calculatedOilCost: this.calculatedOilCost
      };
    } else {
      // Clear oil usage if frying time is 0
      this.currentRecipe.oilUsage = undefined;
    }

    // Add preparation time to recipe
    this.currentRecipe.preparationTimeMinutes = this.preparationTimeMinutes;

    // Add KPT data if available
    if (this.kptData) {
      this.currentRecipe.kptAnalysis = {
        avgPreparationTime: this.kptData.avgPreparationTime,
        minPreparationTime: this.kptData.minPreparationTime,
        maxPreparationTime: this.kptData.maxPreparationTime,
        medianPreparationTime: this.kptData.medianPreparationTime,
        stdDeviation: this.kptData.stdDeviation,
        orderCount: this.kptData.orderCount
      };
    }


    const savedAssumptions = this.normalizePricingAssumptions(this.currentRecipe.pricingAssumptions);
    this.priceCalculatorService.saveRecipe(this.currentRecipe)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (savedRecipe) => {
          const returnedAssumptions = this.normalizePricingAssumptions(savedRecipe.pricingAssumptions);
          this.currentRecipe = {
            ...savedRecipe,
            pricingAssumptions: returnedAssumptions
          };

          // Reload recipes to update the list
          this.loadRecipes();

          if (JSON.stringify(savedAssumptions) !== JSON.stringify(returnedAssumptions)) {
            this.currentRecipe.pricingAssumptions = savedAssumptions;
            this.showAlert('Recipe saved, but pricing assumptions were not saved by the API. Update or restart the API and save again.', 'error');
          } else {
            this.showAlert(savedRecipe.studioSource
              ? 'Recipe saved in Saved Recipes and My AI Recipes. Live menu prices were not changed.'
              : 'Recipe saved. Live menu prices were not changed.', 'success');
          }
        },
        error: (err) => {
          console.error('Error saving recipe:', err);
          this.showAlert(err instanceof HttpErrorResponse && typeof err.error?.error === 'string'
            ? err.error.error : 'Failed to save recipe. Retry to finish saving both Calculator and Studio.', 'error');
        }
      });
  }

  deleteRecipe(id?: string): void {
    if (!id) return;
    if (confirm('Are you sure you want to delete this recipe?')) {
      this.priceCalculatorService.deleteRecipe(id).subscribe(() => {
        if (this.currentRecipe.id === id) {
          this.newRecipe();
        }
      });
    }
  }

  // ===== UTILITY METHODS =====

  hasRecipeForMenuItem(menuItemName: string): boolean {
    const normalizedName = menuItemName.trim().toLowerCase();
    if (!normalizedName) return false;

    return this.recipes.some(recipe =>
      recipe.menuItemName.trim().toLowerCase() === normalizedName
    );
  }

  isMenuItemLinked(): boolean {
    if (!this.currentRecipe.menuItemName) return false;
    return this.menuItems.some(m =>
      m.name.toLowerCase() === this.currentRecipe.menuItemName.toLowerCase()
    );
  }

  isRecipeNotInMenu(recipe: MenuItemRecipe): boolean {
    if (!recipe.menuItemName) return false;
    return !this.menuItems.some(m =>
      m.name.toLowerCase() === recipe.menuItemName.toLowerCase()
    );
  }

  get menuItemSuggestions(): Array<{ name: string; source: 'menu' | 'recipe'; recipeExists: boolean }> {
    const searchTerm = this.currentRecipe.menuItemName.trim().toLowerCase();
    const suggestions: Array<{ name: string; source: 'menu' | 'recipe'; recipeExists: boolean }> = [];
    const seen = new Set<string>();

    for (const item of this.menuItems) {
      const normalizedName = item.name.trim().toLowerCase();
      if (!normalizedName || seen.has(normalizedName)) {
        continue;
      }

      if (!searchTerm || normalizedName.includes(searchTerm)) {
        suggestions.push({
          name: item.name,
          source: 'menu',
          recipeExists: this.hasRecipeForMenuItem(item.name)
        });
        seen.add(normalizedName);
      }
    }

    for (const recipe of this.recipes) {
      const normalizedName = recipe.menuItemName.trim().toLowerCase();
      if (!normalizedName || seen.has(normalizedName)) {
        continue;
      }

      if (!searchTerm || normalizedName.includes(searchTerm)) {
        suggestions.push({
          name: recipe.menuItemName,
          source: 'recipe',
          recipeExists: true
        });
        seen.add(normalizedName);
      }
    }

    return suggestions.sort((left, right) => left.name.localeCompare(right.name));
  }

  getCategoryLabel(value: string): string {
    if (!value) return 'Uncategorized';
    const category = this.categories.find(c => c.value === value);
    return category ? category.label : value;
  }

  getUnitLabel(value: string): string {
    if (!value) return 'kg';
    const unit = this.units.find(u => u.value === value);
    return unit ? unit.label : value;
  }

  exportRecipe(): void {
    if (!this.currentRecipe.id) {
      this.uiStore.warning('Please save the recipe first.');
      return;
    }

    const json = this.priceCalculatorService.exportRecipe(this.currentRecipe);
    const blob = new Blob([json], { type: 'application/json' });
    const url = window.URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `${this.currentRecipe.menuItemName.replace(/\s+/g, '_')}_recipe.json`;
    a.click();
    window.URL.revokeObjectURL(url);
  }

  resetIngredients(): void {
    if (confirm('This will reset all ingredients to default values. Are you sure?')) {
      this.priceCalculatorService.resetToDefaultIngredients().subscribe();
    }
  }

  onIngredientSelect(event: Event): void {
    const selectElement = event.target as HTMLSelectElement;
    const ingredientId = selectElement.value;
    // Search in both regular ingredients and frozen items (converted to ingredients)
    this.selectedIngredient = this.filteredIngredients.find(ing => ing.id === ingredientId) || null;

    if (this.selectedIngredient) {
      this.ingredientPriceUnit = this.selectedIngredient.unit;
      this.customIngredientPrice = this.selectedIngredient.marketPrice;
      this.setCompatibleIngredientUnit();
    } else {
      this.ingredientPriceUnit = '';
      this.customIngredientPrice = null;
    }
  }

  get compatibleIngredientUnits(): typeof MEASUREMENT_UNITS {
    if (!this.ingredientPriceUnit) return this.units;
    return this.units.filter(unit =>
      this.priceCalculatorService.areIngredientUnitsCompatible(unit.value, this.ingredientPriceUnit));
  }

  isStandardIngredientUnit(unit: string): boolean {
    return this.units.some(option => option.value === unit);
  }

  onIngredientPriceUnitChange(unit: string): void {
    if (unit === this.ingredientPriceUnit) return;
    this.ingredientPriceUnit = unit;
    this.customIngredientPrice = null;
    this.setCompatibleIngredientUnit();
  }

  private setCompatibleIngredientUnit(): void {
    const units = this.compatibleIngredientUnits;
    const aliases: Record<string, string> = { g: 'gm', l: 'ltr', pcs: 'pc', dozen: 'pc' };
    const priceUnit = this.ingredientPriceUnit.trim().toLowerCase();
    const unit = units.find(option => option.value === (aliases[priceUnit] ?? priceUnit)) ?? units[0];
    if (unit && (unit.value === 'kg' || unit.value === 'gm' || unit.value === 'ml' ||
        unit.value === 'ltr' || unit.value === 'pc')) {
      this.ingredientUnit = unit.value;
    }
  }

  // TrackBy function for better change detection
  trackByIngredientId(index: number, ingredient: Ingredient): string | undefined {
    return ingredient.id;
  }

  // Helper methods for chart calculations
  getChartAverage(): number {
    const data = this.getChartData();
    if (data.values.length === 0) return 0;
    const sum = data.values.reduce((a, b) => a + b, 0);
    return sum / data.values.length;
  }

  getChartPoints(): string {
    const data = this.getChartData();
    if (data.values.length === 0) return '';

    const max = Math.max(...data.values);
    const min = Math.min(...data.values);
    const range = max - min || 1;

    return data.values.map((val, idx) => {
      const x = (idx / (data.values.length - 1)) * 780 + 10;
      const y = 280 - ((val - min) / range) * 260;
      return `${x},${y}`;
    }).join(' ');
  }

  getChartPointX(index: number): number {
    const data = this.getChartData();
    if (data.values.length === 0) return 0;
    return (index / (data.values.length - 1)) * 780 + 10;
  }

  getChartPointY(value: number): number {
    const data = this.getChartData();
    if (data.values.length === 0) return 280;

    const max = Math.max(...data.values);
    const min = Math.min(...data.values);
    const range = max - min || 1;

    return 280 - ((value - min) / range) * 260;
  }

  getChartMidLabel(): string {
    const data = this.getChartData();
    if (data.labels.length === 0) return '';
    return data.labels[Math.floor(data.labels.length / 2)];
  }

  // ===== FROZEN ITEMS MANAGEMENT =====

  loadFrozenItems(): void {
    this.frozenItemService.getAllFrozenItems()
      .pipe(takeUntil(this.destroy$))
      .subscribe(items => {
        this.frozenItems = items;
      });
  }

  getEmptyFrozenItem(): FrozenItem {
    return {
      itemName: '',
      quantity: 0,
      packetWeight: 0,
      buyPrice: 0,
      perPiecePrice: 0,
      perPieceWeight: 0,
      vendor: '',
      expiryDate: undefined,
      category: 'frozen',
      isActive: true
    };
  }

  openFrozenModal(item?: FrozenItem): void {
    if (item) {
      this.editingFrozenItem = item;
      this.frozenForm = { ...item };
    } else {
      this.editingFrozenItem = null;
      this.frozenForm = this.getEmptyFrozenItem();
    }
    this.showFrozenModal = true;
  }

  closeFrozenModal(): void {
    this.showFrozenModal = false;
    this.editingFrozenItem = null;
    this.frozenForm = this.getEmptyFrozenItem();
  }

  saveFrozenItem(): void {
    if (!this.frozenForm.itemName || !this.frozenForm.vendor || this.frozenForm.buyPrice <= 0 || this.frozenForm.quantity <= 0) {
      this.showAlert('Please fill in all required fields with valid values.', 'error');
      return;
    }

    if (this.editingFrozenItem?.id) {
      this.frozenItemService.updateFrozenItem(this.editingFrozenItem.id, this.frozenForm)
        .subscribe({
          next: () => {
            this.closeFrozenModal();
            this.loadFrozenItems();
            this.showAlert('Frozen item updated successfully', 'success');
          },
          error: (err) => {
            console.error('Error updating frozen item:', err);
            this.showAlert('Failed to update frozen item', 'error');
          }
        });
    } else {
      this.frozenItemService.createFrozenItem(this.frozenForm)
        .subscribe({
          next: () => {
            this.closeFrozenModal();
            this.loadFrozenItems();
            this.showAlert('Frozen item added successfully', 'success');
          },
          error: (err) => {
            console.error('Error adding frozen item:', err);
            this.showAlert('Failed to add frozen item', 'error');
          }
        });
    }
  }

  deleteFrozenItem(id?: string): void {
    if (!id) return;
    if (confirm('Are you sure you want to delete this frozen item?')) {
      this.frozenItemService.deleteFrozenItem(id).subscribe({
        next: () => {
          this.loadFrozenItems();
          this.showAlert('Frozen item deleted successfully', 'success');
        },
        error: (err) => {
          console.error('Error deleting frozen item:', err);
          this.showAlert('Failed to delete frozen item', 'error');
        }
      });
    }
  }

  calculateFrozenPrices(): void {
    if (this.frozenForm.quantity > 0 && this.frozenForm.packetWeight > 0 && this.frozenForm.buyPrice > 0) {
      // Calculate per piece price: total price divided by quantity
      this.frozenForm.perPiecePrice = this.frozenForm.buyPrice / this.frozenForm.quantity;

      // Calculate per piece weight: convert packet weight (kg) to grams and divide by quantity
      this.frozenForm.perPieceWeight = (this.frozenForm.packetWeight * 1000) / this.frozenForm.quantity;
    }
  }

  onFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0) {
      this.selectedFile = input.files[0];
    }
  }

  uploadExcelFile(): void {
    if (!this.selectedFile) {
      this.uiStore.warning('Please select an Excel file first.');
      return;
    }

    // Validate file extension
    const fileName = this.selectedFile.name.toLowerCase();
    if (!fileName.endsWith('.xlsx') && !fileName.endsWith('.xls')) {
      this.uiStore.warning('Please select a valid Excel file (.xlsx or .xls)');
      return;
    }

    this.uploadProgress = true;
    this.uploadResult = null;

    this.frozenItemService.uploadExcel(this.selectedFile)
      .subscribe({
        next: (result) => {
          this.uploadProgress = false;
          this.uploadResult = result;
          this.loadFrozenItems();

          if (result.failed === 0) {
            this.showAlert(`✅ Successfully uploaded ${result.success} frozen items`, 'success');
          } else {
            this.showAlert(`⚠️ Uploaded ${result.success} items, ${result.failed} failed. Check details below.`, 'warning', 10000);
          }

          // Reset file input
          this.selectedFile = null;
          const fileInput = document.querySelector('input[type="file"]') as HTMLInputElement;
          if (fileInput) fileInput.value = '';
        },
        error: (err) => {
          this.uploadProgress = false;
          console.error('Error uploading Excel:', err);
          this.showAlert('Failed to upload Excel file', 'error');
        }
      });
  }

  downloadExcelTemplate(): void {
    // Create a simple CSV template
    const headers = 'ItemName,Quantity,PacketWeight,BuyPrice,PerPiecePrice,PerPieceWeight,Vendor,ExpiryDate\n';
    const example = 'Frozen Chicken Wings,10,1000,500,50,100,ABC Suppliers,2026-12-31\n';
    const csvContent = headers + example;

    const blob = new Blob([csvContent], { type: 'text/csv' });
    const url = window.URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = 'frozen_items_template.csv';
    a.click();
    window.URL.revokeObjectURL(url);
  }

  // ===== RECIPE BULK UPLOAD MANAGEMENT =====

  openRecipeUploadModal(): void {
    this.showRecipeUploadModal = true;
    this.selectedRecipeUploadFile = null;
    this.recipeUploadResult = null;
    this.recipeUploading = false;
  }

  closeRecipeUploadModal(): void {
    this.showRecipeUploadModal = false;
    this.selectedRecipeUploadFile = null;
    this.recipeUploadResult = null;
    this.recipeUploading = false;
  }

  onRecipeFileSelected(event: any): void {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0) {
      this.handleRecipeFile(input.files[0]);
    }
  }

  onRecipeDragOver(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.recipeIsDragging = true;
  }

  onRecipeDragLeave(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.recipeIsDragging = false;
  }

  onRecipeDrop(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.recipeIsDragging = false;
    if (event.dataTransfer && event.dataTransfer.files.length > 0) {
      this.handleRecipeFile(event.dataTransfer.files[0]);
    }
  }

  private handleRecipeFile(file: File): void {
    const lowerName = file.name.toLowerCase();
    if (!lowerName.endsWith('.xlsx') && !lowerName.endsWith('.xls')) {
      this.uiStore.warning('Please select a valid Excel file (.xlsx or .xls)');
      return;
    }
    this.selectedRecipeUploadFile = file;
    this.recipeUploadResult = null;
  }

  removeSelectedRecipeFile(): void {
    this.selectedRecipeUploadFile = null;
    this.recipeUploadResult = null;
    const fileInput = document.getElementById('recipeExcelFileInput') as HTMLInputElement;
    if (fileInput) fileInput.value = '';
  }

  downloadRecipeTemplate(): void {
    this.priceCalculatorService.downloadRecipeTemplate().subscribe({
      next: (blob) => {
        const url = window.URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'recipes_template.xlsx';
        a.click();
        window.URL.revokeObjectURL(url);
      },
      error: (err) => {
        console.error('Error downloading recipe template:', err);
        const headers = 'MenuItemName,DietaryType,IngredientName,Quantity,Unit,UnitPrice,ProfitMargin,PackagingCost,ShopPrice,OnlinePrice,Notes\n';
        const sample1 = 'Chicken Biryani,non-veg,Chicken Breast,0.25,kg,240,30,10,250,290,Signature Dum Biryani\n';
        const sample2 = 'Chicken Biryani,non-veg,Basmati Rice,0.20,kg,80,,,,,\n';
        const sample3 = 'Classic Cold Coffee,veg,Fresh Milk,0.25,ltr,56,35,5,90,120,Thick chilled coffee\n';
        const sample4 = 'Classic Cold Coffee,veg,Coffee Decoction,0.05,ltr,150,,,,,\n';
        const blob = new Blob([headers + sample1 + sample2 + sample3 + sample4], { type: 'text/csv' });
        const url = window.URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'recipes_template.csv';
        a.click();
        window.URL.revokeObjectURL(url);
      }
    });
  }

  uploadRecipeExcelFile(): void {
    if (!this.selectedRecipeUploadFile) {
      this.uiStore.warning('Please select an Excel file to upload');
      return;
    }

    this.recipeUploading = true;
    this.recipeUploadResult = null;

    this.priceCalculatorService.uploadRecipesExcel(this.selectedRecipeUploadFile)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (res) => {
          this.recipeUploading = false;
          this.recipeUploadResult = res;

          if (res.recipesCreated > 0 || res.recipesUpdated > 0) {
            this.showAlert(`✅ ${res.recipesCreated} recipes created, ${res.recipesUpdated} updated!`, 'success');
            this.loadRecipes();
            this.loadIngredients();
            this.loadMenuItems();
          } else {
            this.showAlert(`⚠️ Upload completed with 0 recipes processed. Check details below.`, 'warning');
          }

          this.selectedRecipeUploadFile = null;
          const fileInput = document.getElementById('recipeExcelFileInput') as HTMLInputElement;
          if (fileInput) fileInput.value = '';
        },
        error: (err) => {
          this.recipeUploading = false;
          console.error('Error uploading recipe Excel:', err);
          const errorMsg = err.error?.error || err.error?.message || 'Failed to upload recipe Excel spreadsheet.';
          this.showAlert(errorMsg, 'error');
        }
      });
  }

  // ===== COPY MENU DATA FROM ANOTHER OUTLET =====

  loadOutlets(): void {
    this.outletService.getAllOutlets()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (outlets) => {
          this.availableOutlets = outlets;
        },
        error: (err) => {
          console.error('Error loading outlets:', err);
        }
      });
  }

  loadCurrentOutlet(): void {
    this.outletService.selectedOutlet$
      .pipe(takeUntil(this.destroy$))
      .subscribe(outlet => {
        this.currentOutlet = outlet;
        if (outlet) {
          this.copyMenuForm.targetOutletId = outlet.id || '';
        }
      });
  }

  openCopyMenuModal(): void {
    this.showCopyMenuModal = true;
    this.copyMenuForm = {
      menuItemName: this.currentRecipe.menuItemName || '',
      sourceOutletId: '',
      targetOutletId: this.currentOutlet?.id || ''
    };
    this.copyResult = null;
  }

  closeCopyMenuModal(): void {
    this.showCopyMenuModal = false;
    this.copyMenuForm = {
      menuItemName: '',
      sourceOutletId: '',
      targetOutletId: this.currentOutlet?.id || ''
    };
    this.copyResult = null;
  }

  copyMenuDataFromOutlet(): void {
    if (!this.copyMenuForm.menuItemName || !this.copyMenuForm.sourceOutletId || !this.copyMenuForm.targetOutletId) {
      this.showAlert('Please fill in all fields', 'error');
      return;
    }

    if (this.copyMenuForm.sourceOutletId === this.copyMenuForm.targetOutletId) {
      this.showAlert('Source and target outlets must be different', 'error');
      return;
    }

    this.isCopying = true;
    this.copyResult = null;

    this.menuService.copyMenuItemFromOutlet(
      this.copyMenuForm.menuItemName,
      this.copyMenuForm.sourceOutletId,
      this.copyMenuForm.targetOutletId
    ).pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (response) => {
          this.isCopying = false;
          this.copyResult = response;

          const copiedItems = [];
          if (response.data.recipeCopied) copiedItems.push('Recipe');
          if (response.data.priceForecastCopied) copiedItems.push('Price Forecast');
          if (response.data.futurePricesUpdated) copiedItems.push('Future Prices');

          const message = `Successfully copied: ${copiedItems.join(', ')}`;
          this.showAlert(message, 'success');

          // Reload data
          this.loadRecipes();
          this.loadMenuItems();

          // Auto-close after 3 seconds
          setTimeout(() => {
            this.closeCopyMenuModal();
          }, 3000);
        },
        error: (err) => {
          this.isCopying = false;
          console.error('Error copying menu data:', err);
          const errorMsg = err.error?.error || 'Failed to copy menu data';
          this.showAlert(errorMsg, 'error');
        }
      });
  }

  getOutletName(outletId: string): string {
    const outlet = this.availableOutlets.find(o => o.id === outletId);
    return outlet?.outletName || outletId;
  }

  trackByObjId(index: number, item: any): string { return item.id; }

  trackByIndex(index: number): number { return index; }

  normalizeDietaryType(value?: string): 'veg' | 'non-veg' | 'egg' | 'vegan' {
    const normalized = (value || 'veg').trim().toLowerCase();
    if (normalized === 'nonveg' || normalized === 'non-veg') return 'non-veg';
    if (normalized === 'egg') return 'egg';
    if (normalized === 'vegan') return 'vegan';
    return 'veg';
  }
}
