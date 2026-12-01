import { TestBed } from '@angular/core/testing';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, ReplaySubject, Subject, throwError } from 'rxjs';
import { Ingredient, MenuItemRecipe } from '../../models/ingredient.model';
import { Outlet } from '../../models/outlet.model';
import { FrozenItemService } from '../../services/frozen-item.service';
import { Inventory, InventoryService } from '../../services/inventory.service';
import { MenuPricingState, MenuService } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { OperationalExpenseService } from '../../services/operational-expense.service';
import { OrderService } from '../../services/order.service';
import { OverheadCostService } from '../../services/overhead-cost.service';
import { PriceCalculatorService } from '../../services/price-calculator.service';
import { PriceForecastService } from '../../services/price-forecast.service';
import { UIStore } from '../../store/ui.store';
import { PriceCalculatorComponent } from './price-calculator.component';
import { AiRecipeStudioService } from '../../services/ai-recipe-studio.service';

describe('recipe cost calculation', () => {
  let service: PriceCalculatorService;
  let component: PriceCalculatorComponent;
  let warnings: jasmine.Spy;
  let menu: jasmine.SpyObj<MenuService>;
  let outletChanges: ReplaySubject<Outlet | null>;
  let studio: jasmine.SpyObj<AiRecipeStudioService>;
  let routeSnapshot: { queryParamMap: ReturnType<typeof convertToParamMap> };
  const ingredient = (unit: Ingredient['unit'], marketPrice: number): Ingredient => ({
    id: 'ingredient', name: 'Ingredient', category: 'others', unit, marketPrice
  });

  beforeEach(() => {
    warnings = jasmine.createSpy('warning');
    menu = jasmine.createSpyObj<MenuService>('MenuService', ['getMenuItems', 'getPricingState', 'savePricingDraft', 'publishPricingDraft']);
    menu.getMenuItems.and.returnValue(of([]));
    outletChanges = new ReplaySubject<Outlet | null>(1);
    studio = jasmine.createSpyObj<AiRecipeStudioService>('Studio', ['calculator']);
    routeSnapshot = { queryParamMap: convertToParamMap({}) };
    TestBed.configureTestingModule({
      imports: [PriceCalculatorComponent],
      providers: [
        provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: routeSnapshot } },
        { provide: AiRecipeStudioService, useValue: studio },
        { provide: HttpClient, useValue: { get: () => of([]), put: jasmine.createSpy('put') } },
        { provide: OutletService, useValue: { getSelectedOutletId: () => 'recipe-cost-test', selectedOutlet$: outletChanges } },
        { provide: UIStore, useValue: { warning: warnings } },
        { provide: InventoryService, useValue: {} },
        { provide: OperationalExpenseService, useValue: { getOperationalExpensesByYear: () => of([]) } },
        { provide: OrderService, useValue: { getDashboardOrders: () => of([]) } },
        { provide: MenuService, useValue: menu },
        { provide: OverheadCostService, useValue: {} },
        { provide: FrozenItemService, useValue: {} },
        { provide: PriceForecastService, useValue: { calculateProfits: () => ({
          onlinePayout: 0, onlineProfit: 0, offlineProfit: 0, takeawayProfit: 0, webProfit: 0
        }) } }
      ]
    });
    service = TestBed.inject(PriceCalculatorService);
    component = TestBed.createComponent(PriceCalculatorComponent).componentInstance;
  });

    it('requires a saved draft and explicit confirmation before publishing', () => {
      const state: MenuPricingState = {
        menuItemId: 'tea', menuItemName: 'Tea',
        current: { shopSellingPrice: 70, webPrice: 80, dineInPrice: 60, onlinePrice: 100, cafePrice: null, aggregatorPrice: null },
        draft: null
      };
      const draft: MenuPricingState = { ...state, draft: { version: 'v1', cafePrice: 90, aggregatorPrice: 120, snapshot: state.current } };
      component.menuItems = [{ id: 'tea', name: 'Tea', categoryId: 'c', onlinePrice: 100 }];
      component.currentRecipe.menuItemName = 'Tea';
      menu.getPricingState.and.returnValue(of(state));
      menu.savePricingDraft.and.returnValue(of(draft));
      menu.publishPricingDraft.and.returnValue(of({ ...draft, draft: null }));
      spyOn(component, 'showAlert');
      const confirmation = spyOn(window, 'confirm').and.returnValue(false);
      component.loadPricingState();
      expect(component.draftCafePrice).toBeNull();
      expect(component.canPublishPricingDraft).toBeFalse();
      component.draftCafePrice = 90;
      component.draftAggregatorPrice = 120;
      component.savePricingDraft();
      expect(menu.savePricingDraft).toHaveBeenCalledWith('tea', 'recipe-cost-test', state, 90, 120);
      component.publishPricingDraft();
      expect(menu.publishPricingDraft).not.toHaveBeenCalled();
      confirmation.and.returnValue(true);
      component.publishPricingDraft();
      expect(menu.publishPricingDraft).toHaveBeenCalledOnceWith('tea', 'recipe-cost-test', 'v1');
    });

    it('clears stale pricing when the name changes and reports conflicting saves', () => {
      const state: MenuPricingState = {
        menuItemId: 'tea', menuItemName: 'Tea',
        current: { shopSellingPrice: 70, webPrice: 80, dineInPrice: 60, onlinePrice: 100, cafePrice: null, aggregatorPrice: null },
        draft: null
      };
      component.menuItems = [{ id: 'tea', name: 'Tea', categoryId: 'c', onlinePrice: 100 }];
      component.currentRecipe.menuItemName = 'Tea';
      menu.getPricingState.and.returnValue(of(state));
      menu.savePricingDraft.and.returnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
      component.loadPricingState();
      component.draftCafePrice = 90;
      component.draftAggregatorPrice = 120;
      component.savePricingDraft();
      expect(component.pricingError).toContain('changed');
      component.onMenuItemNameInput();
      expect(component.pricingState).toBeNull();
      expect(component.canPublishPricingDraft).toBeFalse();
    });
  afterEach(() => {
    localStorage.removeItem('cafe_ingredients_recipe-cost-test');
    localStorage.removeItem('cafe_recipes_recipe-cost-test');
  });

  const studioSource = (): NonNullable<MenuItemRecipe['studioSource']> => ({
    sessionId: 'studio-one', model: 'test',
    request: {
      concept: '', cuisine: '', category: '', servings: 1, yieldUnit: 'Plate', cafeTargetMargin: 40,
      dietaryTags: [], useInventory: false, maxPrepMinutes: 20, cookingMethod: 'Grill', equipment: [],
      wastagePercentage: 3, packagingCost: 0, fuelCost: 0, otherDirectCost: 0
    },
    recipe: {
      name: 'Paneer', description: '', dietaryType: 'veg', yieldDescription: 'One plate', preparationMinutes: 15,
      confidence: 80, tags: [], ingredients: [], steps: [], allergens: [], substitutions: [], nutrition: {}
    }
  });

  it('keeps unmapped model prices editable and optional mapping replaces the estimate', () => {
    component.currentRecipe.studioSource = studioSource();
    component.currentRecipe.ingredients = [{
      ingredientId: '', ingredientName: 'Paneer', quantity: 100, unit: 'gm',
      unitPrice: 0.4, priceUnit: 'gm', totalCost: 40, priceSource: 'model'
    }];
    const price = document.createElement('input');
    price.value = '0.5';
    price.addEventListener('change', event => component.updateRecipeIngredient(0, 'unitPrice', event));
    price.dispatchEvent(new Event('change'));
    const line = component.currentRecipe.ingredients[0];
    expect(line.totalCost).toBe(50);
    expect(line.needsPricing).toBeFalse();
    expect(line.priceSource).toBe('manual');
    expect(component.recipeNeedsPricing(component.currentRecipe)).toBeFalse();
    expect(component.currentRecipe.studioSource.nutritionStale).toBeFalsy();
    component.ingredients = [{ ...ingredient('kg', 400), id: 'paneer', name: 'Paneer' }];
    const select = document.createElement('select');
    select.add(new Option('Paneer', 'paneer'));
    select.value = 'paneer';
    select.addEventListener('change', event => component.resolveRecipeIngredient(0, event));
    select.dispatchEvent(new Event('change'));
    expect(line.ingredientId).toBe('paneer');
    expect(line.priceSource).toBe('local');
    expect(line.priceUnit).toBe('kg');
    expect(line.totalCost).toBe(40);
    const quantity = document.createElement('input');
    quantity.value = '150';
    quantity.addEventListener('change', event => component.updateRecipeIngredient(0, 'quantity', event));
    quantity.dispatchEvent(new Event('change'));
    expect(line.totalCost).toBe(60);
    expect(component.currentRecipe.studioSource.nutritionStale).toBeTrue();
    expect(component.currentRecipe.studioSource.sopStale).toBeTrue();
  });

  it('routes linked saves through Studio, upserts returned identity and propagates synchronization failures', () => {
    const recipe = { ...component.currentRecipe, studioSource: studioSource() };
    const saved = { ...recipe, id: 'stable-id' };
    const http = TestBed.inject(HttpClient);
    const put = http.put as jasmine.Spy;
    put.and.returnValue(of(saved));
    service.saveRecipe(recipe).subscribe(result => expect(result.id).toBe('stable-id'));
    service.saveRecipe(saved).subscribe();
    expect(put.calls.first().args[0]).toContain('/ai-recipes/studio-one/calculator');
    const cached: MenuItemRecipe[] = JSON.parse(localStorage.getItem('cafe_recipes_recipe-cost-test')!);
    expect(cached.filter(item => item.id === 'stable-id').length).toBe(1);
    put.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503, error: { error: 'Sync failed' } })));
    let status = 0;
    service.saveRecipe(saved).subscribe({ error: error => { status = error.status; } });
    expect(status).toBe(503);
    expect(localStorage.getItem('cafe_recipes_recipe-cost-test')).toBe(JSON.stringify(cached));
  });

  it('detaches duplicated and cross-outlet recipes from their original Studio entry', () => {
    const recipe = { ...component.currentRecipe, id: 'original', outletId: 'recipe-cost-test',
      menuItemName: 'Original', studioSource: studioSource() };
    spyOn(component, 'showAlert');
    component.duplicateSavedRecipe(recipe);
    expect(component.currentRecipe.id).toBeUndefined();
    expect(component.currentRecipe.studioSource).toBeUndefined();
    component.loadRecipe({ ...recipe, outletId: 'other-outlet' });
    expect(component.currentRecipe.id).toBeUndefined();
    expect(component.currentRecipe.studioSource).toBeUndefined();
    expect(recipe.studioSource.sessionId).toBe('studio-one');
  });

  it('shows accurate stock summaries, unknown matches and filters without changing calculator ingredients', () => {
    component.ingredients = [
      { ...ingredient('kg', 0), id: 'a', name: 'Apple' },
      { ...ingredient('kg', 40), id: 'b', name: 'Beans', isActive: false },
      { ...ingredient('kg', 20), id: 'c', name: 'Carrot' },
      { ...ingredient('kg', 10), id: 'd', name: 'Dates' }
    ];
    const stock = (ingredientId: string, ingredientName: string, currentStock: number): Inventory => ({
      ingredientId, ingredientName, category: 'others', unit: 'kg', currentStock, minimumStock: 5,
      maximumStock: 100, reorderQuantity: 10, costPerUnit: 0, totalValue: 0, status: 'InStock', isActive: true
    });
    component.inventoryItems = [stock('a', 'Apple', 2), stock('b', 'Beans', 0),
      stock('c', 'Carrot', 10), stock('c', 'Carrot', 12)];
    component.inventoryStatus = 'ready';
    const dashboard = component.ingredientDashboard;
    expect(dashboard.low).toBe(1);
    expect(dashboard.out).toBe(1);
    expect(dashboard.unpriced).toBe(0);
    expect(dashboard.rows.find(row => row.ingredient.name === 'Carrot')!.stock).toBe('unknown');
    expect(dashboard.rows.find(row => row.ingredient.name === 'Dates')!.stock).toBe('not-tracked');
    component.ingredientStatusFilter = 'inactive';
    expect(component.ingredientDashboard.rows.map(row => row.ingredient.name)).toEqual(['Beans']);
    expect(component.filteredIngredients.some(item => item.name === 'Apple')).toBeTrue();
    component.ingredientStatusFilter = '';
    component.ingredientStockFilter = 'low-stock';
    expect(component.ingredientDashboard.rows.map(row => row.ingredient.name)).toEqual(['Apple']);
    component.inventoryStatus = 'error';
    expect(component.ingredientDashboard.totalFiltered).toBe(0);
  });

  it('renders the redesigned table, paginates and keeps actions tied to managed ingredients', () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    const editor = fixture.componentInstance;
    spyOn(editor, 'loadRecipeSettings');
    spyOn(editor, 'loadIngredients');
    spyOn(editor, 'loadInventoryItems');
    spyOn(editor, 'loadRecipes');
    spyOn(editor, 'loadOverheadCosts');
    spyOn(editor, 'loadFrozenItems');
    spyOn(editor, 'loadOutlets');
    spyOn(editor, 'loadCurrentOutlet');
    editor.activeTab = 'ingredients';
    editor.inventoryStatus = 'ready';
    editor.ingredients = Array.from({ length: 11 }, (_, i) => ({
      ...ingredient('kg', 10), id: `id-${i}`, name: `Item ${String(i).padStart(2, '0')}`
    }));
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    expect(root.querySelectorAll('.ingredient-table tbody tr').length).toBe(10);
    expect(getComputedStyle(root.querySelector('.ingredient-stats')!).display).toBe('grid');
    expect(root.querySelector('.ingredient-pagination')!.textContent).toContain('1–10 of 11');
    (root.querySelector('[aria-label="Next page"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(root.querySelectorAll('.ingredient-table tbody tr').length).toBe(1);
    expect(root.querySelector('.ingredient-pagination')!.textContent).toContain('11–11 of 11');
    const edit = spyOn(editor, 'openIngredientModal');
    (root.querySelector('.ingredient-row-actions button') as HTMLButtonElement).click();
    expect(edit).toHaveBeenCalledWith(editor.ingredients[10]);
  });

  it('updates auto-update state on the stored ingredient when a displayed row is a merged inventory copy', () => {
    const stored = { ...ingredient('kg', 10), autoUpdateEnabled: false };
    const displayed = { ...stored, priceSource: 'inventory' };
    component.ingredients = [stored];
    spyOn(component, 'showAlert');
    spyOn(service, 'toggleAutoUpdate').and.returnValue(of({ success: true, autoUpdateEnabled: true, message: 'Updated' }));
    component.toggleAutoUpdate(displayed);
    expect(stored.autoUpdateEnabled).toBeTrue();
    expect(component.ingredientDashboard.autoUpdate).toBe(1);
  });

  it('only calculates cafe profit from an unambiguous linked price and a priced recipe', () => {
    component.menuAvailable = true;
    component.menuItems = [
      { id: 'one', name: 'Tea', categoryId: 'c', category: 'Drinks', onlinePrice: 100, cafePrice: 80 },
      { id: 'two', name: 'Tea', categoryId: 'd', category: 'Other', onlinePrice: 100, cafePrice: 120 }
    ];
    const recipe = { ...component.currentRecipe, id: 'r1', menuItemId: 'two', menuItemName: 'Tea',
      totalMakingCost: 60, suggestedSellingPrice: 90 };
    const unresolved = { ...recipe, id: 'r2', ingredients: [{
      ingredientId: 'missing', ingredientName: 'Milk', quantity: 1, unit: 'ltr' as const,
      unitPrice: null, totalCost: null, needsPricing: true
    }] };
    component.recipes = [recipe, unresolved, { ...recipe, id: 'r3', menuItemId: undefined }];
    const rows = component.savedRecipeDashboard.rows;
    expect(rows.find(row => row.recipe.id === 'r1')!.profit).toBe(60);
    expect(rows.find(row => row.recipe.id === 'r1')!.margin).toBe(50);
    expect(rows.find(row => row.recipe.id === 'r1')!.category).toBe('Other');
    expect(rows.find(row => row.recipe.id === 'r2')!.profit).toBeNull();
    expect(rows.find(row => row.recipe.id === 'r3')!.cafePrice).toBeNull();
    component.recipePricingFilter = 'needs-pricing';
    expect(component.savedRecipeDashboard.rows.map(row => row.recipe.id)).toEqual(['r2']);
    component.recipePricingFilter = '';
    component.recipeCategoryFilter = 'Other';
    expect(component.savedRecipeDashboard.rows.length).toBe(2);
    component.menuAvailable = false;
    expect(component.savedRecipeDashboard.rows.length).toBe(0);
  });

  it('renders saved recipes in both views and paginates without modifying the saved recipe when duplicated', () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    const editor = fixture.componentInstance;
    spyOn(editor, 'loadRecipeSettings');
    spyOn(editor, 'loadIngredients');
    spyOn(editor, 'loadInventoryItems');
    spyOn(editor, 'loadRecipes');
    spyOn(editor, 'loadOverheadCosts');
    spyOn(editor, 'loadFrozenItems');
    spyOn(editor, 'loadOutlets');
    spyOn(editor, 'loadCurrentOutlet');
    editor.activeTab = 'recipes';
    editor.recipes = Array.from({ length: 11 }, (_, i) => ({
      ...editor.currentRecipe, id: `r-${i}`, menuItemName: `Recipe ${String(i).padStart(2, '0')}`,
      ingredients: [], totalMakingCost: 20, suggestedSellingPrice: 30
    }));
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    expect(getComputedStyle(root.querySelector('.saved-recipe-stats')!).display).toBe('grid');
    expect(root.querySelectorAll('.saved-table tbody tr').length).toBe(10);
    (root.querySelector('[aria-label="Next recipe page"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(root.querySelector('.saved-pagination')!.textContent).toContain('11–11 of 11');
    (root.querySelector('[aria-label="Grid view"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(root.querySelectorAll('.saved-card').length).toBe(1);
    const load = spyOn(editor, 'loadRecipe');
    spyOn(editor, 'showAlert');
    (root.querySelectorAll<HTMLButtonElement>('.saved-card .saved-actions button')[1]).click();
    const copy = load.calls.mostRecent().args[0];
    expect(copy.id).toBeUndefined();
    expect(copy.menuItemName).toBe('Recipe 10 (Copy)');
    expect(editor.recipes[10].id).toBe('r-10');
  });

  it('navigates to each section and keeps the editor tabs and active indicator in sync', () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    spyOn(fixture.componentInstance, 'loadRecipeSettings');
    spyOn(fixture.componentInstance, 'loadIngredients');
    spyOn(fixture.componentInstance, 'loadInventoryItems');
    spyOn(fixture.componentInstance, 'loadRecipes');
    spyOn(fixture.componentInstance, 'loadOverheadCosts');
    spyOn(fixture.componentInstance, 'loadFrozenItems');
    spyOn(fixture.componentInstance, 'loadOutlets');
    spyOn(fixture.componentInstance, 'loadCurrentOutlet');
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const buttons = root.querySelectorAll<HTMLButtonElement>('.recipe-steps button');
    const identity = root.querySelector<HTMLElement>('.recipe-identity-card')!;
    const editor = root.querySelector<HTMLElement>('.recipe-editor-card')!;
    const pricing = root.querySelector<HTMLElement>('.pricing-card')!;
    const identityScroll = spyOn(identity, 'scrollIntoView');
    const editorScroll = spyOn(editor, 'scrollIntoView');
    const pricingScroll = spyOn(pricing, 'scrollIntoView');

    expect(buttons[1].textContent).toContain('Ingredients');
    expect(buttons[1].textContent).not.toContain('Cost');
    buttons[0].click();
    fixture.detectChanges();
    expect(identityScroll).toHaveBeenCalled();
    expect(buttons[0].getAttribute('aria-current')).toBe('location');
    buttons[2].click();
    fixture.detectChanges();
    expect(editorScroll).toHaveBeenCalled();
    expect(root.querySelector('#recipe-instructions')).not.toBeNull();
    expect(buttons[2].getAttribute('aria-current')).toBe('location');
    buttons[3].click();
    fixture.detectChanges();
    expect(pricingScroll).toHaveBeenCalled();
    expect(buttons[3].getAttribute('aria-current')).toBe('location');
    buttons[1].click();
    fixture.detectChanges();
    expect(root.querySelector('.ingredient-add')).not.toBeNull();
    expect(buttons[1].getAttribute('aria-current')).toBe('location');
    root.querySelectorAll<HTMLButtonElement>('.recipe-detail-tabs button')[1].click();
    fixture.detectChanges();
    expect(buttons[2].getAttribute('aria-current')).toBe('location');
  });

  it('keeps the dietary selector enabled and directs missing contribution settings to Recipe Settings', () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    const editor = fixture.componentInstance;
    spyOn(editor, 'loadRecipeSettings');
    spyOn(editor, 'loadIngredients');
    spyOn(editor, 'loadInventoryItems');
    spyOn(editor, 'loadRecipes');
    spyOn(editor, 'loadOverheadCosts');
    spyOn(editor, 'loadFrozenItems');
    spyOn(editor, 'loadOutlets');
    spyOn(editor, 'loadCurrentOutlet');
    fixture.detectChanges();
    editor.recipeSettings = { cafeTargetMargin: 40, aggregatorTargetMargin: 20, aggregatorDeductionPercentage: 50, foodCostThreshold: 35, opexThreshold: null };
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const dietary = root.querySelector<HTMLSelectElement>('#recipe-dietary-type')!;
    expect(dietary.disabled).toBeFalse();
    expect(getComputedStyle(dietary).opacity).toBe('1');
    expect(getComputedStyle(dietary).cursor).not.toBe('not-allowed');
    expect(root.querySelector('.monthly-opex')).toBeNull();
    const alert = root.querySelector<HTMLElement>('.pricing-card [role="alert"]')!;
    expect(alert.textContent).toContain('Set an Opex contribution percentage');
    alert.querySelector('button')!.click();
    expect(editor.activeTab).toBe('settings');
  });

  it('ends the calculator with profitability instead of the detailed suggested-price breakdown', () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    const editor = fixture.componentInstance;
    spyOn(editor, 'loadRecipeSettings');
    spyOn(editor, 'loadIngredients');
    spyOn(editor, 'loadInventoryItems');
    spyOn(editor, 'loadRecipes');
    spyOn(editor, 'loadOverheadCosts');
    spyOn(editor, 'loadFrozenItems');
    spyOn(editor, 'loadOutlets');
    spyOn(editor, 'loadCurrentOutlet');
    fixture.detectChanges();
    editor.calculation = service.calculateRecipePrice(editor.currentRecipe);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    expect(root.querySelector('.pricing-card')).not.toBeNull();
    expect(root.querySelector('.profitability-card')).not.toBeNull();
    expect(root.querySelector('.profitability-card')!.nextElementSibling).toBeNull();
    expect(root.querySelector('.breakdown-content')).toBeNull();
    expect(root.textContent).not.toContain('Detailed cost analysis and suggested price');
    expect(root.textContent).not.toContain('Final Selling Price:');
    fixture.destroy();
  });

  it('converts ingredient prices correctly in both directions', () => {
    expect(service.calculateIngredientCost(500, 'gm', ingredient('kg', 200))).toBe(100);
    expect(service.calculateIngredientCost(2, 'kg', ingredient('gm', 0.2))).toBe(400);
    expect(service.calculateIngredientCost(250, 'ml', ingredient('ltr', 100))).toBe(25);
    expect(service.calculateIngredientCost(2, 'ltr', ingredient('ml', 0.1))).toBe(200);
    expect(service.calculateIngredientCost(3, 'pc', ingredient('pc', 5))).toBe(15);
  });

  it('rejects incompatible units without adding a misleading ingredient cost', () => {
    component.selectedIngredient = ingredient('kg', 200);
    component.ingredientQuantity = 2;
    component.ingredientUnit = 'ml';
    component.addIngredientToRecipe();
    expect(component.currentRecipe.ingredients).toEqual([]);
    expect(warnings).toHaveBeenCalledWith('Cannot convert ml to kg');
  });

  it('lets a recipe price Maggi per piece without converting from a kilogram price', async () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    const editor = fixture.componentInstance;
    spyOn(editor, 'loadRecipeSettings');
    spyOn(editor, 'loadIngredients');
    spyOn(editor, 'loadInventoryItems');
    spyOn(editor, 'loadRecipes');
    spyOn(editor, 'loadOverheadCosts');
    spyOn(editor, 'loadFrozenItems');
    spyOn(editor, 'loadOutlets');
    spyOn(editor, 'loadCurrentOutlet');
    fixture.detectChanges();
    editor.ingredients = [{ ...ingredient('kg', 200), name: 'Maggi' }];
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const select = root.querySelector<HTMLSelectElement>('.ingredient-add select')!;
    select.value = 'ingredient';
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    const priceUnit = root.querySelector<HTMLSelectElement>('#ingredient-price-unit')!;
    priceUnit.value = 'pc';
    priceUnit.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const usageUnit = root.querySelector<HTMLSelectElement>('#ingredient-usage-unit')!;
    expect(usageUnit.value).toBe('pc');
    expect(Array.from(usageUnit.options).map(option => option.value)).toEqual(['pc']);
    expect(editor.customIngredientPrice).toBeNull();
    editor.ingredientQuantity = 1;
    editor.addIngredientToRecipe();
    expect(editor.currentRecipe.ingredients).toEqual([]);
    expect(warnings).toHaveBeenCalledWith('Enter a valid non-negative ingredient price.');
    editor.customIngredientPrice = 13;
    editor.addIngredientToRecipe();
    expect(editor.currentRecipe.ingredients[0]).toEqual(jasmine.objectContaining({
      quantity: 1, unit: 'pc', unitPrice: 13, priceUnit: 'pc', totalCost: 13
    }));
    expect(editor.ingredients[0].marketPrice).toBe(200);
    expect(editor.ingredients[0].unit).toBe('kg');
  });

  it('uses an explicitly entered zero price rather than restoring the market price', () => {
    component.selectedIngredient = ingredient('kg', 200);
    component.ingredientQuantity = 1;
    component.ingredientUnit = 'kg';
    component.customIngredientPrice = 0;
    component.addIngredientToRecipe();
    expect(component.currentRecipe.ingredients[0].totalCost).toBe(0);
  });

  it('uses the price unit in the saved line and includes oil in every cost total', () => {
    component.selectedIngredient = ingredient('kg', 200);
    component.ingredientQuantity = 500;
    component.ingredientUnit = 'gm';
    component.addIngredientToRecipe();
    expect(component.currentRecipe.ingredients[0]).toEqual(jasmine.objectContaining({
      quantity: 500, unit: 'gm', unitPrice: 200, priceUnit: 'kg', totalCost: 100
    }));

    component.fryingTimeMinutes = 60;
    component.oilCapacityLiters = 0.75;
    component.oilPricePer750ml = 120;
    component.oilUsageDays = 1;
    component.oilUsageHoursPerDay = 1;
    component.calculatePrice();
    expect(component.calculation!.breakdown.oil).toBe(120);
    expect(component.calculation!.breakdown.ingredientSubtotal).toBe(100);
    expect(component.calculation!.breakdown.overheadSubtotal).toBe(145);
    expect(component.calculation!.breakdown.makingCost).toBe(245);
    expect(component.currentRecipe.totalMakingCost).toBe(245);
    expect(component.currentRecipe.suggestedSellingPrice).toBeCloseTo(318.5, 2);
    expect(service.calculateRecipePrice(component.currentRecipe).breakdown.makingCost).toBe(245);
  });

  it('blocks saving and calculation when oil usage duration is invalid', () => {
    component.fryingTimeMinutes = 1;
    component.oilUsageDays = 0;
    component.calculatePrice();
    expect(component.calculation).toBeNull();
    component.saveCurrentRecipe();
    expect(warnings).toHaveBeenCalledWith('Enter a valid oil capacity, price, usage days and hours before calculating.');
  });

  it('scales ingredient quantities and costs without modifying the recipe', async () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    const editor = fixture.componentInstance;
    spyOn(editor, 'loadIngredients');
    spyOn(editor, 'loadInventoryItems');
    spyOn(editor, 'loadRecipes');
    spyOn(editor, 'loadMenuItems');
    spyOn(editor, 'loadOverheadCosts');
    spyOn(editor, 'loadFrozenItems');
    spyOn(editor, 'loadOutlets');
    spyOn(editor, 'loadCurrentOutlet');
    editor.selectedIngredient = ingredient('kg', 200);
    editor.ingredientQuantity = 500;
    editor.ingredientUnit = 'gm';
    editor.addIngredientToRecipe();
    editor.targetQuantity = 3;
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const preview: HTMLElement = fixture.nativeElement.querySelector('.scaled-preview');
    expect(getComputedStyle(fixture.nativeElement.querySelector('.advanced-costs')).display).toBe('none');
    expect(preview.textContent).toContain('1,500 gm');
    expect(preview.textContent).toContain('300.00');
    expect(editor.currentRecipe.ingredients[0].quantity).toBe(500);
    expect(fixture.nativeElement.querySelector('.ingredient-table select').value).toBe('gm');
    expect(editor.currentRecipe.totalIngredientCost).toBe(100);

    editor.targetQuantity = 1.5;
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.scaled-preview')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Enter a whole number');
  });

  it('retains hidden cost inputs when loading and saving a recipe', () => {
    const saved = component.getEmptyRecipe();
    saved.outletId = 'recipe-cost-test';
    saved.menuItemName = 'Tea';
    saved.ingredients = [{
      ingredientId: 'tea', ingredientName: 'Tea', quantity: 1, unit: 'pc',
      unitPrice: 100, priceUnit: 'pc', totalCost: 100
    }];
    saved.overheadCosts = { labourCharge: 11, rentAllocation: 6, electricityCharge: 4, wastagePercentage: 10, miscellaneous: 3 };
    saved.profitMargin = 25;
    saved.oilUsage = {
      fryingTimeMinutes: 60, oilCapacityLiters: 0.75, oilPricePer750ml: 120,
      oilUsageDays: 1, oilUsageHoursPerDay: 1, calculatedOilCost: 120
    };
    component.loadRecipe(saved);
    expect(component.calculation!.breakdown.makingCost).toBe(254);
    expect(component.calculation!.breakdown.sellingPrice).toBe(317.5);
    const save = spyOn(service, 'saveRecipe').and.callFake(recipe => of(recipe));
    spyOn(component, 'showAlert');
    component.saveCurrentRecipe();
    expect(save).toHaveBeenCalled();
    expect(save.calls.mostRecent().args[0].overheadCosts).toEqual(saved.overheadCosts);
    expect(save.calls.mostRecent().args[0].oilUsage).toEqual(saved.oilUsage);
    expect(save.calls.mostRecent().args[0].profitMargin).toBe(25);
  });

  it('keeps unsaved nutrition and ingredient edits separate from the saved recipe', () => {
    const saved = component.getEmptyRecipe();
    saved.menuItemName = 'Tea';
    saved.ingredients = [{
      ingredientId: 'tea', ingredientName: 'Tea', quantity: 1, unit: 'pc',
      unitPrice: 5, totalCost: 5
    }];
    saved.nutrition = { calories: 20 };
    component.loadRecipe(saved);
    component.currentRecipe.ingredients[0].quantity = 2;
    component.currentRecipe.nutrition!.calories = 30;
    expect(saved.ingredients[0].quantity).toBe(1);
    expect(saved.nutrition.calories).toBe(20);
  });

  it('updates ingredient line costs when quantity or price changes and rejects incompatible units', () => {
    component.selectedIngredient = ingredient('kg', 200);
    component.ingredientQuantity = 500;
    component.ingredientUnit = 'gm';
    component.addIngredientToRecipe();
    const input = document.createElement('input');
    input.addEventListener('change', event => component.updateRecipeIngredient(0, 'quantity', event));
    input.value = '250';
    input.dispatchEvent(new Event('change'));
    expect(component.currentRecipe.ingredients[0].totalCost).toBe(50);
    expect(component.currentRecipe.totalIngredientCost).toBe(50);

    const price = document.createElement('input');
    price.addEventListener('change', event => component.updateRecipeIngredient(0, 'unitPrice', event));
    price.value = '100';
    price.dispatchEvent(new Event('change'));
    expect(component.currentRecipe.ingredients[0].totalCost).toBe(25);

    const unit = document.createElement('input');
    unit.addEventListener('change', event => component.updateRecipeIngredient(0, 'unit', event));
    unit.value = 'ml';
    unit.dispatchEvent(new Event('change'));
    expect(component.currentRecipe.ingredients[0].unit).toBe('gm');
    expect(component.currentRecipe.ingredients[0].totalCost).toBe(25);
    expect(unit.value).toBe('gm');
    expect(warnings).toHaveBeenCalledWith('Cannot convert ml to kg');
  });

  it('does not infer the original price unit for legacy recipe lines', () => {
    const line = {
      ingredientId: 'legacy', ingredientName: 'Legacy', quantity: 500, unit: 'gm' as const,
      unitPrice: 200, totalCost: 100
    };
    component.currentRecipe.ingredients = [line];
    expect(component.canEditRecipeIngredient(line)).toBeFalse();
    const input = document.createElement('input');
    input.addEventListener('change', event => component.updateRecipeIngredient(0, 'quantity', event));
    input.value = '250';
    input.dispatchEvent(new Event('change'));
    expect(line.quantity).toBe(500);
    expect(line.totalCost).toBe(100);
  });

  it('supports recorded dozen prices when editing a count-based line', () => {
    component.currentRecipe.ingredients = [{
      ingredientId: 'egg', ingredientName: 'Egg', quantity: 3, unit: 'pc',
      unitPrice: 120, priceUnit: 'dozen', totalCost: 30
    }];
    const input = document.createElement('input');
    input.addEventListener('change', event => component.updateRecipeIngredient(0, 'quantity', event));
    input.value = '6';
    input.dispatchEvent(new Event('change'));
    expect(component.currentRecipe.ingredients[0].totalCost).toBe(60);
  });

  it('rejects invalid manual nutrition before saving', () => {
    component.currentRecipe.menuItemName = 'Tea';
    component.currentRecipe.ingredients = [{
      ingredientId: 'tea', ingredientName: 'Tea', quantity: 1, unit: 'pc',
      unitPrice: 5, totalCost: 5
    }];
    component.currentRecipe.nutrition = { calories: -1 };
    const save = spyOn(service, 'saveRecipe');
    component.saveCurrentRecipe();
    expect(save).not.toHaveBeenCalled();
    expect(warnings).toHaveBeenCalledWith('Nutrition values must be numbers from 0 to 100000.');
  });

  it('keeps the selected menu item ID when saving a recipe with duplicate menu names', () => {
    component.menuItems = [
      { id: 'first', name: 'Tea', categoryId: 'c', onlinePrice: 100 },
      { id: 'second', name: 'Tea', categoryId: 'other', onlinePrice: 100 }
    ];
    component.currentRecipe.menuItemName = 'Tea';
    component.currentRecipe.menuItemId = 'second';
    component.currentRecipe.ingredients = [{
      ingredientId: 'tea', ingredientName: 'Tea', quantity: 1, unit: 'pc',
      unitPrice: 5, totalCost: 5
    }];
    const save = spyOn(service, 'saveRecipe').and.callFake(recipe => of(recipe));
    spyOn(component, 'loadRecipes');
    spyOn(component, 'showAlert');
    component.saveCurrentRecipe();
    expect(save).toHaveBeenCalled();
    expect(save.calls.mostRecent().args[0].menuItemId).toBe('second');
  });

  it('estimates platform payout and target price without double-counting recipe overheads', () => {
    component.selectedIngredient = ingredient('kg', 200);
    component.ingredientQuantity = 500;
    component.ingredientUnit = 'gm';
    component.addIngredientToRecipe();
    component.draftAggregatorPrice = 300;
    component.recipeSettings = { cafeTargetMargin: 30, aggregatorTargetMargin: 20, aggregatorDeductionPercentage: 25, foodCostThreshold: 40, opexThreshold: 10 };
    component.pricingAssumptions.aggregator.deductionPercentage = 50;
    component.pricingAssumptions.aggregator.fixedDeduction = 10;

    expect(component.aggregatorEstimate).toEqual({ payout: 225, opexContribution: 22.5, profit: 97.5, targetPrice: 200 });
    component.pricingAssumptions.aggregator.fixedDeduction = null;
    expect(component.aggregatorEstimate).toEqual({ payout: 225, opexContribution: 22.5, profit: 97.5, targetPrice: 200 });
    expect(component.cafeTargetPrice).toBe(175);
    component.draftAggregatorPrice = null;
    expect(component.aggregatorEstimate!.targetPrice).toBe(200);
    component.recipeSettings.opexThreshold = null;
    expect(component.aggregatorEstimate!.targetPrice).toBeNull();
    component.recipeSettings.aggregatorTargetMargin = 75;
    component.recipeSettings.opexThreshold = 10;
    expect(component.aggregatorEstimate!.targetPrice).toBe(933.34);
    component.recipeSettings.aggregatorDeductionPercentage = null;
    expect(component.aggregatorEstimate).toBeNull();
    component.recipeSettings.aggregatorDeductionPercentage = 0;
    expect(component.aggregatorEstimate!.targetPrice).toBe(700);
    component.recipeSettings.aggregatorTargetMargin = 90;
    expect(component.aggregatorEstimate!.targetPrice).toBeNull();
    expect(component.contributionSettingsError).toContain('less than 100%');
    component.recipeSettings.opexThreshold = 0;
    component.draftCafePrice = 200;
    expect(component.cafeEstimate.opexContribution).toBe(0);
    expect(component.cafeEstimate.profit).toBe(95);
  });

  it('shows aggregator contributions and warnings relative to positive payout', () => {
    const fixture = TestBed.createComponent(PriceCalculatorComponent);
    const view = fixture.componentInstance;
    spyOn(view, 'loadRecipeSettings');
    spyOn(view, 'loadIngredients');
    spyOn(view, 'loadInventoryItems');
    spyOn(view, 'loadRecipes');
    spyOn(view, 'loadOverheadCosts');
    spyOn(view, 'loadFrozenItems');
    spyOn(view, 'loadOutlets');
    spyOn(view, 'loadCurrentOutlet');
    fixture.detectChanges();
    view.selectedIngredient = ingredient('kg', 200);
    view.ingredientQuantity = 500;
    view.ingredientUnit = 'gm';
    view.addIngredientToRecipe();
    view.draftAggregatorPrice = 300;
    view.recipeSettings = { cafeTargetMargin: 30, aggregatorTargetMargin: 20, aggregatorDeductionPercentage: 25, foodCostThreshold: 40, opexThreshold: 15 };
    view.pricingAssumptions.aggregator.fixedDeduction = 10;
    fixture.detectChanges();
    const card = fixture.nativeElement.querySelector('.aggregator-estimate') as HTMLElement;
    const text = card.textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Food cost / payout46.7%');
    expect(text).toContain('₹33.75');
    expect(text).toContain('15% of payout');
    expect(text).toContain('Margin / payout38.3%');
    expect(card.querySelector('input[aria-label*="fixed deduction"]')).toBeNull();
    expect(card.querySelectorAll('.threshold-warning').length).toBe(1);
    view.draftAggregatorPrice = 0;
    fixture.detectChanges();
    expect(card.querySelectorAll('.metric-unavailable').length).toBe(5);
    expect(card.querySelectorAll('.threshold-warning').length).toBe(0);
  });

  it('uses shared deductions only when legacy platform values match', () => {
    component.pricingAssumptions.zomato = { deductionPercentage: 25, fixedDeduction: 5 };
    component.pricingAssumptions.swiggy = { deductionPercentage: 30, fixedDeduction: 5 };
    const oldRecipe = structuredClone(component.currentRecipe);
    delete (oldRecipe.pricingAssumptions as Partial<typeof component.pricingAssumptions>).aggregator;
    component.loadRecipe(oldRecipe);
    expect(component.hasLegacyPlatformDifferences).toBeTrue();
    expect(component.pricingAssumptions.aggregator.deductionPercentage).toBeNull();
    expect(component.pricingAssumptions.zomato.deductionPercentage).toBe(25);
    oldRecipe.pricingAssumptions!.swiggy.deductionPercentage = 25;
    component.loadRecipe(oldRecipe);
    expect(component.pricingAssumptions.aggregator).toEqual({ deductionPercentage: 25, fixedDeduction: 5 });
  });

  it('warns only when a configured threshold is exceeded', () => {
    expect(component.exceedsThreshold(40, 100, 40)).toBeFalse();
    expect(component.exceedsThreshold(40.01, 100, 40)).toBeTrue();
    expect(component.exceedsThreshold(40, 0, 40)).toBeFalse();
    expect(component.exceedsThreshold(null, 100, 40)).toBeFalse();
    expect(component.exceedsThreshold(40, 100, null)).toBeFalse();
  });

  it('applies global settings only after a successful save', () => {
    const original = { cafeTargetMargin: 20, aggregatorTargetMargin: 30, aggregatorDeductionPercentage: null, foodCostThreshold: 40, opexThreshold: 10 };
    spyOn(service, 'getRecipeSettings').and.returnValue(of(original));
    const save = spyOn(service, 'saveRecipeSettings').and.returnValue(throwError(() => new Error('offline')));
    component.loadRecipeSettings();
    component.recipeSettingsForm!.cafeTargetMargin = 35;
    component.saveRecipeSettings();
    expect(component.recipeSettings!.cafeTargetMargin).toBe(20);
    expect(component.recipeSettingsError).toContain('not been applied');
    save.and.returnValue(of({ ...original, cafeTargetMargin: 35 }));
    spyOn(component, 'showAlert');
    component.saveRecipeSettings();
    expect(component.recipeSettings!.cafeTargetMargin).toBe(35);
  });

  it('validates the global deduction and reports an API that did not persist it', () => {
    const original = { cafeTargetMargin: 20, aggregatorTargetMargin: 30, aggregatorDeductionPercentage: null, foodCostThreshold: 40, opexThreshold: 10 };
    component.recipeSettings = { ...original };
    component.recipeSettingsForm = { ...original, aggregatorDeductionPercentage: 100 };
    expect(component.recipeSettingsValid).toBeFalse();
    component.recipeSettingsForm.aggregatorDeductionPercentage = -1;
    expect(component.recipeSettingsValid).toBeFalse();
    component.recipeSettingsForm.aggregatorDeductionPercentage = 0;
    expect(component.recipeSettingsValid).toBeTrue();
    component.recipeSettingsForm.aggregatorDeductionPercentage = 25;
    const save = spyOn(service, 'saveRecipeSettings').and.returnValue(of(original));
    const alert = spyOn(component, 'showAlert');
    component.saveRecipeSettings();
    expect(component.recipeSettingsError).toContain('did not save');
    expect(component.recipeSettings!.aggregatorDeductionPercentage).toBeNull();
    expect(component.recipeSettingsForm!.aggregatorDeductionPercentage).toBe(25);
    expect(alert).not.toHaveBeenCalled();
    save.and.returnValue(of({ ...original, aggregatorDeductionPercentage: 25 }));
    component.saveRecipeSettings();
    expect(component.recipeSettings!.aggregatorDeductionPercentage).toBe(25);
    expect(component.recipeSettingsError).toBeNull();
    expect(alert).toHaveBeenCalledWith('Recipe Settings saved for all outlets.', 'success');
  });
  it('preserves independent platform assumptions and rejects invalid values on save', () => {
    component.currentRecipe.menuItemName = 'Tea';
    component.currentRecipe.ingredients = [{
      ingredientId: 'tea', ingredientName: 'Tea', quantity: 1, unit: 'pc',
      unitPrice: 5, totalCost: 5
    }];
    component.pricingAssumptions.zomato.deductionPercentage = 25;
    component.pricingAssumptions.zomato.fixedDeduction = 5;
    component.pricingAssumptions.swiggy.deductionPercentage = 30;
    const saved = structuredClone(component.currentRecipe);
    component.loadRecipe(saved);
    component.pricingAssumptions.zomato.fixedDeduction = 8;
    expect(saved.pricingAssumptions!.zomato.fixedDeduction).toBe(5);
    expect(component.pricingAssumptions.swiggy.deductionPercentage).toBe(30);
    component.pricingAssumptions.swiggy.deductionPercentage = 100;
    const save = spyOn(service, 'saveRecipe');
    component.saveCurrentRecipe();
    expect(save).not.toHaveBeenCalled();
    expect(warnings).toHaveBeenCalledWith('Enter percentages from 0 to less than 100 and non-negative fixed deductions.');
  });

  it('warns and retains assumptions when an older API does not save them', () => {
    component.currentRecipe.menuItemName = 'Tea';
    component.currentRecipe.ingredients = [{
      ingredientId: 'tea', ingredientName: 'Tea', quantity: 1, unit: 'pc',
      unitPrice: 5, totalCost: 5
    }];
    component.pricingAssumptions.zomato.deductionPercentage = 25;
    const response = { ...component.currentRecipe, pricingAssumptions: undefined };
    spyOn(service, 'saveRecipe').and.returnValue(of(response));
    const alert = spyOn(component, 'showAlert');
    component.saveCurrentRecipe();
    expect(alert).toHaveBeenCalledWith(jasmine.stringMatching('pricing assumptions were not saved'), 'error');
    expect(component.pricingAssumptions.zomato.deductionPercentage).toBe(25);
  });

  it('loads once for an outlet and preserves edits when its metadata is refreshed', () => {
    const outlet: Outlet = {
      id: 'recipe-cost-test', outletCode: 'TEST', outletName: 'Test Cafe',
      address: '', city: '', state: '', isActive: true,
      settings: {
        openingTime: '', closingTime: '', acceptsOnlineOrders: true,
        acceptsDineIn: true, acceptsTakeaway: true, acceptsCounterSales: true, taxPercentage: 0
      }
    };
    outletChanges.next(outlet);
    spyOn(component, 'loadRecipeSettings');
    const ingredients = spyOn(component, 'loadIngredients');
    const recipes = spyOn(component, 'loadRecipes');
    spyOn(component, 'loadOutlets');
    const inventory = spyOn(component, 'loadInventoryItems');
    const overhead = spyOn(component, 'loadOverheadCosts');
    const frozen = spyOn(component, 'loadFrozenItems');
    const menuLoad = spyOn(component, 'loadMenuItems');
    const expenses = spyOn(TestBed.inject(OperationalExpenseService), 'getOperationalExpensesByYear');
    const orders = spyOn(TestBed.inject(OrderService), 'getDashboardOrders');
    const dashboard = spyOn(TestBed.inject(HttpClient), 'get');
    const reload = spyOn(service, 'reloadData');
    component.ngOnInit();
    component.currentRecipe.menuItemName = 'Unsaved recipe';
    outletChanges.next({ ...outlet, outletName: 'Updated Cafe' });
    expect(component.currentOutlet!.outletName).toBe('Updated Cafe');
    expect(component.currentRecipe.menuItemName).toBe('Unsaved recipe');
    for (const load of [ingredients, recipes, inventory, overhead, frozen, menuLoad, reload]) {
      expect(load).toHaveBeenCalledTimes(1);
    }
    outletChanges.next({ ...outlet, id: 'another-outlet' });
    expect(component.currentRecipe.menuItemName).toBe('');
    expect(menuLoad).toHaveBeenCalledTimes(2);
    expect(expenses).not.toHaveBeenCalled();
    expect(orders).not.toHaveBeenCalled();
    expect(dashboard).not.toHaveBeenCalled();
    expect(reload).toHaveBeenCalledTimes(2);
    expect(ingredients).toHaveBeenCalledTimes(1);
    expect(recipes).toHaveBeenCalledTimes(1);
    component.ngOnDestroy();
  });

  it('includes imported Studio direct costs once in Cafe and Aggregator estimates', () => {
    component.currentRecipe.ingredients = [{
      ingredientId: 'paneer', ingredientName: 'Paneer', quantity: 100, unit: 'gm',
      unitPrice: 1000, priceUnit: 'kg', totalCost: 100
    }];
    component.currentRecipe.overheadCosts = {
      labourCharge: 0, rentAllocation: 0, electricityCharge: 0, wastagePercentage: 3, miscellaneous: 0
    };
    component.currentRecipe.studioDirectCosts = { packagingCost: 10, fuelCost: 2, otherCost: 3 };
    component.recipeSettings = {
      cafeTargetMargin: 40, aggregatorTargetMargin: 20, aggregatorDeductionPercentage: 50,
      foodCostThreshold: null, opexThreshold: 20
    };
    component.calculatePrice();
    expect(component.calculation!.breakdown.makingCost).toBe(118);
    expect(component.foodCost).toBe(103);
    expect(component.directCost).toBe(118);
    expect(component.cafeTargetPrice).toBe(295);
    expect(component.aggregatorEstimate!.targetPrice).toBe(393.34);
  });

  it('loads all handoff fields and keeps unresolved lines unavailable until linked', () => {
    const recipe = {
      ...component.getEmptyRecipe(), menuItemName: 'AI paneer bites',
      instructions: '1. Grill paneer.', notes: 'AI-assisted.', preparationTimeMinutes: 15,
      imageUrl: 'https://example.invalid/recipe.webp', nutrition: { calories: 300 },
      studioDirectCosts: { packagingCost: 10, fuelCost: 2, otherCost: 3 },
      ingredients: [{ ingredientId: '', ingredientName: 'Paneer', quantity: 100, unit: 'gm' as const,
        unitPrice: null, totalCost: null, needsPricing: true, pricingWarning: 'No local price found.' }]
    };
    routeSnapshot.queryParamMap = convertToParamMap({ studioRecipe: 'studio-one' });
    studio.calculator.and.returnValue(of(recipe));
    outletChanges.next({
      id: 'recipe-cost-test', outletCode: 'TEST', outletName: 'Test Cafe', address: '', city: '', state: '', isActive: true,
      settings: { openingTime: '', closingTime: '', acceptsOnlineOrders: true, acceptsDineIn: true,
        acceptsTakeaway: true, acceptsCounterSales: true, taxPercentage: 0 }
    });
    for (const method of ['loadRecipeSettings', 'loadIngredients', 'loadRecipes', 'loadOutlets',
      'loadInventoryItems', 'loadOverheadCosts', 'loadFrozenItems', 'loadMenuItems'] as const) {
      spyOn(component, method);
    }
    spyOn(service, 'reloadData');
    component.ngOnInit();
    expect(studio.calculator).toHaveBeenCalledOnceWith('studio-one');
    expect(component.currentRecipe.instructions).toBe(recipe.instructions);
    expect(component.currentRecipe.nutrition?.calories).toBe(300);
    expect(component.preparationTimeMinutes).toBe(15);
    expect(component.currentRecipe.imageUrl).toBe(recipe.imageUrl);
    expect(component.currentRecipe.studioDirectCosts).toEqual(recipe.studioDirectCosts);
    expect(component.currentRecipe.ingredients[0].quantity).toBe(100);
    expect(component.calculation).toBeNull();
    expect(component.recipePricingError).toContain('Needs pricing');
    expect(() => service.calculateRecipePrice(component.currentRecipe)).toThrowError(/Needs pricing/);
    component.ingredients = [{ ...ingredient('kg', 1000), id: 'paneer', name: 'Paneer' }];
    const select = document.createElement('select');
    select.add(new Option('Paneer', 'paneer'));
    select.addEventListener('change', event => component.resolveRecipeIngredient(0, event));
    select.dispatchEvent(new Event('change'));
    expect(component.currentRecipe.ingredients[0].needsPricing).toBeFalse();
    expect(component.currentRecipe.ingredients[0].totalCost).toBe(100);
    expect(component.calculation).not.toBeNull();
    component.ngOnDestroy();
  });

  it('identifies expected categories supplied by normalization as defaults', () => {
    spyOn(TestBed.inject(HttpClient), 'get').and.returnValue(of({
      id: 'one', year: 2026, month: 10, costSchemaVersion: 1,
      costInputs: [{ key: 'rent', label: 'Rent', actualValue: 0, expectedValue: 123 }]
    }));
    const expenseService = new OperationalExpenseService(TestBed.inject(HttpClient));
    expenseService.getOperationalExpenseByMonthYear(2026, 10).subscribe(expense => {
      expect(expense.costInputs.find(input => input.key === 'rent')!.expectedIsDefault).toBeFalse();
      expect(expense.costInputs.find(input => input.key === 'staffSalaries')!.expectedIsDefault).toBeTrue();
    });
  });
});
