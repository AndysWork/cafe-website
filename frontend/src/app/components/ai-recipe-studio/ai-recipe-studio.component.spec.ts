import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { ReplaySubject, Subject, of, throwError } from 'rxjs';
import { By } from '@angular/platform-browser';
import { Outlet } from '../../models/outlet.model';
import { AiRecipeSession, AiRecipeStudioService, RecipeSop } from '../../services/ai-recipe-studio.service';
import { MenuService } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { AiRecipeStudioComponent } from './ai-recipe-studio.component';
import { RecipeSopComponent } from './recipe-sop.component';

describe('AI Recipe Studio', () => {
  let fixture: ComponentFixture<AiRecipeStudioComponent>;
  let component: AiRecipeStudioComponent;
  let api: jasmine.SpyObj<AiRecipeStudioService>;
  let outletChanges: ReplaySubject<Outlet | null>;
  const outlet: Outlet = {
    id: 'outlet-one', outletCode: 'TEST', outletName: 'Test Cafe', address: '', city: '', state: '', isActive: true,
    settings: { openingTime: '', closingTime: '', acceptsOnlineOrders: true, acceptsDineIn: true,
      acceptsTakeaway: true, acceptsCounterSales: true, taxPercentage: 0 }
  };
  const menuItems = [
    { id: 'paneer-one', name: 'Paneer bites', categoryId: 'c', subCategoryId: 'veg', onlinePrice: 100, dietaryType: 'veg' },
    { id: 'chicken-two', name: 'Chicken bites', categoryId: 'c', onlinePrice: 100, dietaryType: 'non-veg' }
  ];
  const result = (): AiRecipeSession => ({
    id: 'studio-one', status: 'generated', createdAt: '2026-11-27T00:00:00Z', model: 'test-model',
    generationMilliseconds: 8400, request: {
      menuItemId: 'paneer-one', menuItemName: 'Paneer bites', concept: 'Paneer bites', cuisine: 'Indian', category: 'Snacks & Starters', servings: 1, yieldUnit: 'Plate',
      cafeTargetMargin: 40, dietaryTags: ['Vegetarian'], useInventory: true, maxPrepMinutes: 20,
      cookingMethod: 'Grill', equipment: ['Grill'], wastagePercentage: 3, packagingCost: 10, fuelCost: 0, otherDirectCost: 0
    },
    recipe: {
      name: 'Paneer bites', description: 'Grilled paneer bites.', dietaryType: 'veg', yieldDescription: '100 g',
      preparationMinutes: 15, confidence: 80, tags: ['Cafe Special'],
      ingredients: [{ name: 'Paneer', quantity: 100, unit: 'gm' }], steps: ['Grill until cooked.'],
      allergens: ['Milk'], substitutions: [],
      nutrition: { calories: 300, proteinGrams: 20, carbohydratesGrams: 5, fatGrams: 15 }
    },
    estimate: {
      lines: [{ ingredientId: 'paneer', name: 'Paneer', quantity: 100, unit: 'gm', unitPrice: 1000,
        priceUnit: 'kg', cost: 100, inStock: true }],
      ingredientCost: 100, wastageCost: 3, directCost: 113, opexPerItem: 37.67, opexContributionPercentage: 15,
      totalCost: 150.67, warnings: [],
      channels: [{ channel: 'Dine-in / Direct', sellingPrice: 251.12, netPayout: 251.12, profit: 100.45,
        margin: 40, deductionPercentage: 0, opexContribution: 37.67 }]
    }
  });

  beforeEach(async () => {
    api = jasmine.createSpyObj<AiRecipeStudioService>('Studio', ['configuration', 'generate', 'get', 'list', 'delete', 'draft', 'approve', 'uploadImage', 'useMenuImage', 'generateSop', 'getSop', 'refreshNutrition']);
    api.configuration.and.returnValue(of({
      settings: { cafeTargetMargin: 40, aggregatorTargetMargin: 20, aggregatorDeductionPercentage: 50,
        foodCostThreshold: 35, opexThreshold: 15 },
      aiConfigured: true, model: 'test-model'
    }));
    api.generate.and.returnValue(of(result()));
    api.list.and.returnValue(of([]));
    outletChanges = new ReplaySubject<Outlet | null>(1);
    outletChanges.next(outlet);
    await TestBed.configureTestingModule({
      imports: [AiRecipeStudioComponent],
      providers: [
        provideRouter([]),
        { provide: AiRecipeStudioService, useValue: api },
        { provide: OutletService, useValue: { selectedOutlet$: outletChanges } },
        { provide: MenuService, useValue: {
          getMenuItems: () => of(menuItems),
          getCategories: () => of([{ id: 'c', name: 'Starters' }, { id: 'drinks', name: 'Drinks' }]),
          getSubCategories: () => of([
            { id: 'veg', categoryId: 'c', name: 'Vegetarian' },
            { id: 'cold', categoryId: 'drinks', name: 'Cold drinks' }
          ])
        } },
        { provide: UIStore, useValue: { success: jasmine.createSpy(), error: jasmine.createSpy() } }
      ]
    }).compileComponents();
    fixture = TestBed.createComponent(AiRecipeStudioComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('uses live settings and preserves the form on same-ID metadata refresh', () => {
    expect(component.form.cafeTargetMargin).toBe(40);
    component.form.concept = 'Unsaved idea';
    outletChanges.next({ ...outlet, outletName: 'Renamed Cafe' });
    expect(api.configuration).toHaveBeenCalledTimes(1);
    expect(component.form.concept).toBe('Unsaved idea');
    expect(component.outletName).toBe('Renamed Cafe');
  });

  it('shows expanded nutrition, unknown nutrients and outdated warnings without regenerating automatically', () => {
    component.session = { ...result(), nutritionStale: true, sopStale: true };
    component.session.recipe.nutrition = { ...component.session.recipe.nutrition, fibreGrams: 2, sodiumMg: 80, calciumMg: 250 };
    fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Fibre');
    expect(text).toContain('Sodium');
    expect(text).toContain('250 mg');
    expect(text).toContain('Vitamin D');
    expect(text).toContain('Unknown');
    expect(text).toContain('Outdated');
    expect(api.refreshNutrition).not.toHaveBeenCalled();
    const refreshed = { ...component.session, nutritionStale: false };
    api.refreshNutrition.and.returnValue(of(refreshed));
    component.refreshNutrition();
    expect(api.refreshNutrition).toHaveBeenCalledOnceWith('studio-one');
    expect(component.session!.nutritionStale).toBeFalse();
    expect(component.session!.sopStale).toBeTrue();
    expect(api.generate).not.toHaveBeenCalled();
  });

  it('keeps nutrition labels above their values without overlap or overflow in narrow and wide panels', () => {
    component.session = result();
    component.session.recipe.nutrition = {
      ...component.session.recipe.nutrition, carbohydratesGrams: 100000, vitaminB12Mcg: 100000
    };
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const panel = root.querySelector<HTMLElement>('.nutrition-block')!;
    const grid = panel.querySelector<HTMLElement>('.nutrition-grid')!;
    const cards = Array.from(grid.querySelectorAll<HTMLElement>(':scope > div'));

    for (const width of [180, 260, 480]) {
      panel.style.width = `${width}px`;
      panel.style.boxSizing = 'border-box';
      const bounds = grid.getBoundingClientRect();
      expect(grid.scrollWidth).toBeLessThanOrEqual(grid.clientWidth + 1);
      for (const card of cards) {
        const label = card.querySelector('small')!.getBoundingClientRect();
        const value = card.querySelector('strong')!.getBoundingClientRect();
        expect(label.bottom).toBeLessThanOrEqual(value.top);
        expect(value.left).toBeGreaterThanOrEqual(bounds.left);
        expect(value.right).toBeLessThanOrEqual(bounds.right);
        expect(card.scrollWidth).toBeLessThanOrEqual(card.clientWidth + 1);
      }
    }
  });

  it('cancels an old outlet generation and never installs its late result', () => {
    const pending = new Subject<AiRecipeSession>();
    api.generate.and.returnValue(pending);
    component.form.concept = 'Paneer bites';
    component.form.menuItemId = 'paneer-one';
    component.selectMenuItem();
    component.generate();
    expect(component.busy).toBe('generate');
    outletChanges.next({ ...outlet, id: 'outlet-two' });
    pending.next(result());
    pending.complete();
    expect(component.session).toBeNull();
    expect(component.busy).toBeNull();
    expect(api.configuration).toHaveBeenCalledTimes(2);
  });

  it('renders generated ingredients, costs and insights without auto-approving', () => {
    component.form.concept = 'Paneer bites';
    component.form.menuItemId = 'paneer-one';
    component.selectMenuItem();
    component.generate();
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector('.recipe-intro')!.textContent).toContain('Paneer bites');
    expect(element.querySelector('.ingredient-table')!.textContent).toContain('100.00');
    expect(element.querySelector('.allergen-tags')!.textContent).toContain('Milk');
    expect(element.querySelector('.profitability')!.textContent).toContain('100.45');
    expect(element.querySelector('.opex-row')!.textContent).toContain('37.67');
    expect(element.querySelector('.pricing-table')!.textContent).toContain('Opex Share');
    expect(element.textContent).not.toContain('monthly Opex');
    expect(api.approve).not.toHaveBeenCalled();
  });

  it('saves on Approve even with unresolved prices, without a separate review checkbox', () => {
    component.session = result();
    component.session.estimate.lines[0].cost = null;
    component.session.estimate.lines[0].ingredientId = undefined;
    api.approve.and.returnValue(of({ ...result(), status: 'approved', recipeId: 'approved-one' }));
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.review-check')).toBeNull();
    const button = fixture.nativeElement.querySelector('.studio-actions .primary') as HTMLButtonElement;
    expect(button.disabled).toBeFalse();
    button.click();
    expect(api.approve).toHaveBeenCalledOnceWith('studio-one');
    expect(component.session!.status).toBe('approved');
    component.approve();
    expect(api.approve).toHaveBeenCalledTimes(1);
  });

  it('opens the generated recipe in Calculator even before approval or complete pricing', () => {
    component.session = result();
    component.session.estimate.lines[0].cost = null;
    const navigate = spyOn(TestBed.inject(Router), 'navigate').and.returnValue(Promise.resolve(true));
    fixture.detectChanges();
    const button = fixture.nativeElement.querySelector('.studio-actions .outline') as HTMLButtonElement;
    expect(button.disabled).toBeFalse();
    button.click();
    expect(navigate).toHaveBeenCalledOnceWith(['/admin/price-calculator'], { queryParams: { studioRecipe: 'studio-one' } });
    expect(api.approve).not.toHaveBeenCalled();
  });

  it('retains an existing result and shows provider errors instead of a demo fallback', () => {
    component.session = result();
    component.form.concept = 'Paneer bites';
    component.form.menuItemId = 'paneer-one';
    component.selectMenuItem();
    api.generate.and.returnValue(throwError(() => new HttpErrorResponse({
      status: 503, error: { error: 'OpenAI is not configured.' }
    })));
    component.generate();
    expect(component.error).toBe('OpenAI is not configured.');
    expect(component.session!.id).toBe('studio-one');
    expect(component.busy).toBeNull();
  });

  it('saves drafts and loads saved-only history from the API', () => {
    component.session = result();
    api.draft.and.returnValue(of({ ...result(), status: 'draft' }));
    component.saveDraft();
    expect(api.draft).toHaveBeenCalledOnceWith('studio-one');
    expect(component.session!.status).toBe('draft');
    component.openHistory('saved');
    expect(api.list).toHaveBeenCalledOnceWith(1, true);
  });

  it('confirms and deletes an approved Studio entry without opening it', () => {
    const approved: AiRecipeSession = { ...result(), status: 'approved', recipeId: 'approved-one' };
    api.list.and.returnValues(of([approved]), of([]));
    api.delete.and.returnValue(of(void 0));
    const confirmation = spyOn(window, 'confirm').and.returnValue(true);
    component.session = approved;
    component.openHistory('saved');
    fixture.detectChanges();
    (fixture.nativeElement.querySelector('.history-delete') as HTMLButtonElement).click();
    expect(confirmation).toHaveBeenCalledWith(jasmine.stringMatching('Recipe Calculator copy will not be deleted'));
    expect(api.delete).toHaveBeenCalledOnceWith(approved.id);
    expect(api.get).not.toHaveBeenCalled();
    expect(component.session).toBeNull();
    expect(component.history).toEqual([]);
    expect(api.list).toHaveBeenCalledTimes(2);
  });

  it('keeps the entry on cancellation or deletion failure', () => {
    const recipe = result();
    api.list.and.returnValue(of([recipe]));
    const confirmation = spyOn(window, 'confirm').and.returnValue(false);
    component.openHistory('history');
    component.deleteRecipe(recipe);
    expect(api.delete).not.toHaveBeenCalled();
    confirmation.and.returnValue(true);
    api.delete.and.returnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    component.deleteRecipe(recipe);
    expect(component.history).toEqual([recipe]);
    expect(component.historyError).toBe('Unable to delete the Studio recipe.');
    expect(component.deletingId).toBeNull();
  });

  it('reloads the previous page after deleting its last entry', () => {
    const recipe = result();
    api.list.and.returnValue(of([]));
    api.delete.and.returnValue(of(void 0));
    spyOn(window, 'confirm').and.returnValue(true);
    component.historyMode = 'history';
    component.historyPage = 2;
    component.history = [recipe];
    component.deleteRecipe(recipe);
    expect(api.list).toHaveBeenCalledOnceWith(1, false);
  });

  it('requires an outlet menu item but allows an empty concept and applies its dietary type', () => {
    expect(component.canGenerate).toBeFalse();
    component.form.menuItemId = 'not-in-outlet';
    expect(component.canGenerate).toBeFalse();
    component.form.menuItemId = 'paneer-one';
    component.selectMenuItem();
    expect(component.form.dietaryTags).toContain('Vegetarian');
    expect(component.form.dietaryTags).not.toContain('Non-Vegetarian');
    expect(component.canGenerate).toBeTrue();
    component.generate();
    expect(api.generate).toHaveBeenCalledWith(jasmine.objectContaining({ menuItemId: 'paneer-one', concept: '' }));
    fixture.detectChanges();
    const fields = Array.from(fixture.nativeElement.querySelectorAll('#studio-menu-item, #studio-concept')) as HTMLElement[];
    expect(fields.map(field => field.id)).toEqual(['studio-menu-item', 'studio-concept']);
    expect((fields[1] as HTMLTextAreaElement).required).toBeFalse();
  });

  it('reopens older history without inventing a menu selection', () => {
    const old = result();
    delete old.request.menuItemId;
    delete old.request.menuItemName;
    api.get.and.returnValue(of(old));
    component.reopen(old.id);
    expect(component.form.concept).toBe('Paneer bites');
    expect(component.canGenerate).toBeFalse();
    component.form.menuItemId = 'chicken-two';
    component.selectMenuItem();
    expect(component.form.dietaryTags).toContain('Non-Vegetarian');
    expect(component.form.dietaryTags).not.toContain('Vegetarian');
  });

  it('uses the menu classification instead of cuisine and sends the selected category and subcategory', async () => {
    component.form.menuItemId = 'paneer-one';
    component.selectMenuItem();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector('select[name="cuisine"]')).toBeNull();
    const category = element.querySelector<HTMLSelectElement>('select[name="category"]')!;
    const subCategory = element.querySelector<HTMLSelectElement>('select[name="subCategory"]')!;
    expect(Array.from(category.options).map(option => option.text)).toEqual(['Choose a category', 'Starters', 'Drinks']);
    expect(category.value).toBe('Starters');
    expect(subCategory.value).toBe('Vegetarian');
    expect(Array.from(subCategory.options).map(option => option.text)).toEqual(['No subcategory', 'Vegetarian']);
    component.generate();
    expect(api.generate).toHaveBeenCalledWith(jasmine.objectContaining({
      category: 'Starters', subCategory: 'Vegetarian', cuisine: ''
    }));
    component.form.menuItemId = 'chicken-two';
    component.selectMenuItem();
    expect(component.form.subCategory).toBe('');
    expect(component.canGenerate).toBeTrue();
  });

  it('clears a stale subcategory when the category changes and filters children by their parent', async () => {
    component.form.menuItemId = 'paneer-one';
    component.selectMenuItem();
    fixture.detectChanges();
    await fixture.whenStable();
    const category = fixture.nativeElement.querySelector('select[name="category"]') as HTMLSelectElement;
    category.value = 'Drinks';
    category.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    await fixture.whenStable();
    expect(component.form.category).toBe('Drinks');
    expect(component.form.subCategory).toBe('');
    expect(component.filteredSubCategories.map(item => item.name)).toEqual(['Cold drinks']);
    component.form.subCategory = 'Vegetarian';
    expect(component.canGenerate).toBeFalse();
    component.form.menuItemId = 'missing';
    component.selectMenuItem();
    expect(component.form.category).toBe('');
    expect(component.form.subCategory).toBe('');
  });

  const savedSop = (): RecipeSop => ({
    model: 'gpt-6.1-terra', generatedAt: '2026-11-27T00:00:00Z',
    recipeNameEnglish: 'Paneer bites', recipeNameBengali: 'পনির বাইটস', preparationMinutes: 15, yieldUnit: 'Plate',
    settings: { maxPrepMinutes: 20, cookingMethod: 'Oven', ovenTemperatureCelsius: 200,
      ovenMode: 'Convection', ovenPreheatMinutes: 5, ovenCookingMinutes: 10 },
    cookingMethodBengali: 'ওভেন', ovenModeBengali: 'কনভেকশন',
    ingredients: [{ englishName: 'Paneer', bengaliName: 'পনির', quantity: 100.123456, unit: 'gm' }],
    steps: [{ english: 'Cook in the oven.', bengali: 'ওভেনে রান্না করুন।' }]
  });

  function sopComponent(): RecipeSopComponent {
    return fixture.debugElement.query(By.directive(RecipeSopComponent)).componentInstance;
  }

  it('requires confirmed oven settings, keeps source constraints and saves both languages without pricing', () => {
    component.session = result();
    component.session.request.cookingMethod = 'Oven';
    component.session.recipe.steps = ['Cook in the oven.'];
    component.session.recipe.ingredients[0].quantity = 100.123456;
    component.session.estimate.lines[0].cost = null;
    fixture.detectChanges();
    const child = sopComponent();
    child.open();
    child.generate();
    expect(child.validationError).toContain('confirmed oven');
    expect(api.generateSop).not.toHaveBeenCalled();
    child.settings = { ...savedSop().settings, ovenCookingMinutes: 20 };
    expect(child.validationError).toContain('fit within');
    child.settings = { ...savedSop().settings };
    api.generateSop.and.returnValue(of(savedSop()));
    child.generate();
    fixture.detectChanges();
    expect(api.generateSop).toHaveBeenCalledOnceWith('studio-one', savedSop().settings);
    expect(component.session.sop?.model).toBe('gpt-6.1-terra');
    const document: HTMLElement = fixture.nativeElement.querySelector('.sop-document');
    expect(document.textContent).toContain('100.123456 gm');
    expect(document.textContent).toContain('ওভেনে রান্না করুন');
    expect(document.textContent).toContain('Cook in the oven.');
    expect(api.approve).not.toHaveBeenCalled();
  });

  it('reopens a saved SOP without an AI request even when OpenAI is unavailable', () => {
    component.session = { ...result(), sop: savedSop() };
    component.configuration!.aiConfigured = false;
    fixture.detectChanges();
    const child = sopComponent();
    child.open();
    fixture.detectChanges();
    expect(child.editing).toBeFalse();
    expect(fixture.nativeElement.querySelector('.sop-document').textContent).toContain('পনির বাইটস');
    expect(api.generateSop).not.toHaveBeenCalled();
    expect(api.getSop).not.toHaveBeenCalled();
  });

  it('cancels SOP generation on outlet change and retains a saved SOP after provider failure', () => {
    component.session = { ...result(), sop: savedSop() };
    component.session.request.cookingMethod = 'Oven';
    fixture.detectChanges();
    const child = sopComponent();
    child.open();
    api.generateSop.and.returnValue(throwError(() => new HttpErrorResponse({ status: 502, error: { error: 'Provider unavailable' } })));
    child.generate();
    expect(child.error).toBe('Provider unavailable');
    expect(child.sop?.recipeNameBengali).toBe('পনির বাইটস');
    const pending = new Subject<RecipeSop>();
    api.generateSop.and.returnValue(pending);
    child.generate();
    expect(child.busy).toBeTrue();
    outletChanges.next({ ...outlet, id: 'outlet-two' });
    fixture.detectChanges();
    pending.next(savedSop());
    pending.complete();
    expect(component.session).toBeNull();
    expect(child.busy).toBeFalse();
  });

  it('prints only the bilingual SOP document and includes Bengali font fallbacks', async () => {
    component.session = { ...result(), sop: savedSop() };
    fixture.detectChanges();
    const child = sopComponent();
    child.open();
    fixture.detectChanges();
    const preview = window.open('about:blank', 'sop-print-test');
    if (!preview) { fail('Test print window could not be opened'); return; }
    try {
      spyOn(window, 'open').and.returnValue(preview);
      const print = spyOn(preview, 'print');
      await child.print();
      expect(print).toHaveBeenCalledTimes(1);
      expect(preview.document.body.textContent).toContain('পনির বাইটস');
      expect(preview.document.body.textContent).toContain('100.123456 gm');
      expect(preview.document.body.querySelector('.sop-document')).not.toBeNull();
      expect(preview.document.body.textContent).not.toContain('Recipe Configuration');
      expect(preview.document.head.querySelector('style')!.textContent).toContain('Nirmala UI');
    } finally {
      preview.close();
    }
  });
});
