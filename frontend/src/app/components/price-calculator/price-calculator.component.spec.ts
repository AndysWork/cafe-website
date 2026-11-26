import { TestBed } from '@angular/core/testing';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { of, Subject, throwError } from 'rxjs';
import { Ingredient } from '../../models/ingredient.model';
import { FrozenItemService } from '../../services/frozen-item.service';
import { InventoryService } from '../../services/inventory.service';
import { MenuPricingState, MenuService } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { OperationalExpense, OperationalExpenseService } from '../../services/operational-expense.service';
import { OrderService } from '../../services/order.service';
import { OverheadCostService } from '../../services/overhead-cost.service';
import { PriceCalculatorService } from '../../services/price-calculator.service';
import { PriceForecastService } from '../../services/price-forecast.service';
import { UIStore } from '../../store/ui.store';
import { PriceCalculatorComponent } from './price-calculator.component';

describe('recipe cost calculation', () => {
  let service: PriceCalculatorService;
  let component: PriceCalculatorComponent;
  let warnings: jasmine.Spy;
  let menu: jasmine.SpyObj<MenuService>;
  const ingredient = (unit: Ingredient['unit'], marketPrice: number): Ingredient => ({
    id: 'ingredient', name: 'Ingredient', category: 'others', unit, marketPrice
  });

  beforeEach(() => {
    warnings = jasmine.createSpy('warning');
    menu = jasmine.createSpyObj<MenuService>('MenuService', ['getMenuItems', 'getPricingState', 'savePricingDraft', 'publishPricingDraft']);
    menu.getMenuItems.and.returnValue(of([]));
    TestBed.configureTestingModule({
      imports: [PriceCalculatorComponent],
      providers: [
        { provide: HttpClient, useValue: { get: () => of([]) } },
        { provide: OutletService, useValue: { getSelectedOutletId: () => 'recipe-cost-test', selectedOutlet$: new Subject() } },
        { provide: UIStore, useValue: { warning: warnings } },
        { provide: InventoryService, useValue: {} },
        { provide: OperationalExpenseService, useValue: { getOperationalExpenseByMonthYear: () => of(null) } },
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

  it('keeps the dietary selector enabled and reports Opex errors without a separate panel', () => {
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
    editor.monthlyOpexError = 'Sales quantities are missing.';
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const dietary = root.querySelector<HTMLSelectElement>('#recipe-dietary-type')!;
    expect(dietary.disabled).toBeFalse();
    expect(getComputedStyle(dietary).opacity).toBe('1');
    expect(getComputedStyle(dietary).cursor).not.toBe('not-allowed');
    expect(root.querySelector('.monthly-opex')).toBeNull();
    const retry = spyOn(editor, 'loadMonthlyOpex');
    const alert = root.querySelector<HTMLElement>('.pricing-card [role="alert"]')!;
    expect(alert.textContent).toContain('Sales quantities are missing.');
    alert.querySelector('button')!.click();
    expect(retry).toHaveBeenCalled();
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
    expect(warnings).toHaveBeenCalledWith('Nutrition values must be non-negative numbers.');
  });

  it('estimates platform payout and target price without double-counting recipe overheads', () => {
    component.selectedIngredient = ingredient('kg', 200);
    component.ingredientQuantity = 500;
    component.ingredientUnit = 'gm';
    component.addIngredientToRecipe();
    component.monthlyOpex = { perItem: 40, total: 400, units: 10, categories: [], usesExpected: false };
    component.draftAggregatorPrice = 300;
    component.recipeSettings = { cafeTargetMargin: 30, aggregatorTargetMargin: 20, aggregatorDeductionPercentage: 25, foodCostThreshold: 40, opexThreshold: 10 };
    component.pricingAssumptions.aggregator.deductionPercentage = 50;
    component.pricingAssumptions.aggregator.fixedDeduction = 10;

    expect(component.aggregatorEstimate).toEqual({ payout: 225, profit: 80, targetPrice: 241.67 });
    component.pricingAssumptions.aggregator.fixedDeduction = null;
    expect(component.aggregatorEstimate).toEqual({ payout: 225, profit: 80, targetPrice: 241.67 });
    expect(component.cafeTargetPrice).toBe(207.15);
    component.draftAggregatorPrice = null;
    expect(component.aggregatorEstimate!.targetPrice).toBe(241.67);
    component.monthlyOpex = null;
    expect(component.aggregatorEstimate!.targetPrice).toBeNull();
    component.recipeSettings.aggregatorTargetMargin = 75;
    component.monthlyOpex = { perItem: 40, total: 400, units: 10, categories: [], usesExpected: false };
    expect(component.aggregatorEstimate!.targetPrice).toBe(773.34);
    component.recipeSettings.aggregatorDeductionPercentage = null;
    expect(component.aggregatorEstimate).toBeNull();
    component.recipeSettings.aggregatorDeductionPercentage = 0;
    expect(component.aggregatorEstimate!.targetPrice).toBe(580);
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
    view.monthlyOpex = { perItem: 40, total: 400, units: 10, categories: [], usesExpected: false };
    view.draftAggregatorPrice = 300;
    view.recipeSettings = { cafeTargetMargin: 30, aggregatorTargetMargin: 20, aggregatorDeductionPercentage: 25, foodCostThreshold: 40, opexThreshold: 15 };
    view.pricingAssumptions.aggregator.fixedDeduction = 10;
    fixture.detectChanges();
    const card = fixture.nativeElement.querySelector('.aggregator-estimate') as HTMLElement;
    const text = card.textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Food cost / payout46.7%');
    expect(text).toContain('Opex / payout17.8%');
    expect(text).toContain('Margin / payout35.6%');
    expect(card.querySelector('input[aria-label*="fixed deduction"]')).toBeNull();
    expect(card.querySelectorAll('.threshold-warning').length).toBe(2);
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

  it('loads the last closed month and ignores a cancelled outlet request', () => {
    const keys = ['staffSalaries', 'rent', 'electricity', 'lpgCookingGas', 'water', 'internetCctv', 'localMarketing', 'emi'];
    const expense: OperationalExpense = {
      id: 'one', month: 1, year: 2026,
      costInputs: keys.map(key => ({ key, label: key, actualValue: 10, expectedValue: 0 })),
      totalOperationalCost: 80, notes: '', recordedBy: '', createdAt: '', updatedAt: '', transactionType: 'Cash'
    };
    const pending = new Subject<OperationalExpense>();
    const expenseRequest = spyOn(TestBed.inject(OperationalExpenseService), 'getOperationalExpenseByMonthYear')
      .and.returnValues(pending, of(expense));
    const orders = spyOn(TestBed.inject(OrderService), 'getDashboardOrders').and.returnValue(of([]));
    spyOn(TestBed.inject(HttpClient), 'get').and.returnValue(of({
      unavailableSources: [], offlineSales: [],
      onlineSales: [{ platform: 'Zomato', orderAt: '', payout: 0, orderedItems: [{ itemName: 'Tea', quantity: 2 }] }]
    }));

    component.loadMonthlyOpex();
    expect(component.monthlyOpexLoading).toBeTrue();
    component.loadMonthlyOpex();
    expect(component.monthlyOpex!.perItem).toBe(40);
    pending.next({ ...expense, costInputs: expense.costInputs.map(cost => ({ ...cost, actualValue: 100 })) });
    pending.complete();
    expect(component.monthlyOpex!.perItem).toBe(40);
    const dates = component.monthlyOpexPeriod.split(' to ');
    expect(dates[0].endsWith('-01')).toBeTrue();
    expect(expenseRequest.calls.mostRecent().args).toEqual([Number(dates[0].slice(0, 4)), Number(dates[0].slice(5, 7))]);
    expect(orders.calls.mostRecent().args).toEqual([dates[0], dates[1].replace(' IST', '')]);
  });

  it('uses default expected costs when the monthly expense record is missing', () => {
    spyOn(TestBed.inject(OperationalExpenseService), 'getOperationalExpenseByMonthYear')
      .and.returnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    spyOn(TestBed.inject(HttpClient), 'get').and.returnValue(of({
      unavailableSources: [], offlineSales: [],
      onlineSales: [{ platform: 'Zomato', orderAt: '', payout: 0, orderedItems: [{ itemName: 'Tea', quantity: 2 }] }]
    }));
    component.loadMonthlyOpex();
    expect(component.monthlyOpexError).toBeNull();
    expect(component.monthlyOpex!.perItem).toBe(73500);
    expect(component.monthlyOpex!.categories.every(category => category.source === 'default')).toBeTrue();
  });

  it('identifies expected categories supplied by normalization as defaults', () => {
    spyOn(TestBed.inject(HttpClient), 'get').and.returnValue(of({
      id: 'one', year: 2026, month: 10,
      costInputs: [{ key: 'rent', label: 'Rent', actualValue: 0, expectedValue: 123 }]
    }));
    const expenseService = new OperationalExpenseService(TestBed.inject(HttpClient));
    expenseService.getOperationalExpenseByMonthYear(2026, 10).subscribe(expense => {
      expect(expense.costInputs.find(input => input.key === 'rent')!.expectedIsDefault).toBeFalse();
      expect(expense.costInputs.find(input => input.key === 'staffSalaries')!.expectedIsDefault).toBeTrue();
    });
  });
});
