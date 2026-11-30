import { Component, ElementRef, OnDestroy, OnInit, ViewChild, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { Observable, Subject, distinctUntilChanged, finalize, forkJoin, map, merge, takeUntil, tap } from 'rxjs';
import { AiRecipeConfiguration, AiRecipeRequest, AiRecipeSession, AiRecipeStudioService } from '../../services/ai-recipe-studio.service';
import { MenuCategory, MenuItem, MenuService, MenuSubCategory } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { RecipeSopComponent } from './recipe-sop.component';
import { RECIPE_NUTRIENTS } from '../../models/ingredient.model';

@Component({
  selector: 'app-ai-recipe-studio',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, RecipeSopComponent],
  templateUrl: './ai-recipe-studio.component.html',
  styleUrls: ['./ai-recipe-studio.component.scss']
})
export class AiRecipeStudioComponent implements OnInit, OnDestroy {
  private readonly api = inject(AiRecipeStudioService);
  private readonly outlets = inject(OutletService);
  private readonly menu = inject(MenuService);
  private readonly ui = inject(UIStore);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly nutrients = RECIPE_NUTRIENTS;
  private readonly destroy$ = new Subject<void>();
  private readonly outletChange$ = new Subject<void>();
  private readonly cancel$ = merge(this.destroy$, this.outletChange$);
  @ViewChild('menuItemInput') menuItemInput?: ElementRef<HTMLSelectElement>;

  form = this.emptyForm();
  configuration: AiRecipeConfiguration | null = null;
  session: AiRecipeSession | null = null;
  outletId: string | null = null;
  outletName = 'Maa Tara Cafe';
  loading = false;
  busy: 'generate' | 'save' | 'approve' | 'image' | 'open' | 'nutrition' | null = null;
  error: string | null = null;
  menuImages: MenuItem[] = [];
  menuItems: MenuItem[] = [];
  selectedImage = '';
  imageFailed = false;
  historyMode: 'saved' | 'history' | null = null;
  history: AiRecipeSession[] = [];
  historyPage = 1;
  historyLoading = false;
  historyError: string | null = null;
  deletingId: string | null = null;

  categories: MenuCategory[] = [];
  subCategories: MenuSubCategory[] = [];
  readonly dietaryTags = ['Vegetarian', 'Non-Vegetarian', 'Eggless', 'Jain Friendly', 'High Protein', 'Spicy', 'Vegan'];
  readonly equipmentOptions = ['Oven', 'Deep Fryer', 'Tandoor', 'Tawa', 'Grill', 'Steamer', 'Blender'];
  readonly prepLimits = [10, 15, 20, 30, 45, 60, 90, 120];
  readonly methods = ['Tawa / Oven', 'Deep Fry', 'Grill', 'Steam', 'No Cook', 'Stovetop'];

  ngOnInit(): void {
    this.outlets.selectedOutlet$.pipe(
      tap(outlet => { this.outletName = outlet?.outletName || 'Maa Tara Cafe'; }),
      map(outlet => outlet?._id || outlet?.id || null),
      distinctUntilChanged(),
      takeUntil(this.destroy$)
    ).subscribe(id => {
      this.outletChange$.next();
      this.outletId = id;
      this.configuration = null;
      this.session = null;
      this.historyMode = null;
      this.history = [];
      this.menuImages = [];
      this.menuItems = [];
      this.categories = [];
      this.subCategories = [];
      this.form = this.emptyForm();
      this.error = null;
      this.busy = null;
      if (id) this.loadConfiguration();
    });
  }

  ngOnDestroy(): void {
    this.destroy$.next();
    this.destroy$.complete();
    this.outletChange$.complete();
  }

  emptyForm(): AiRecipeRequest {
    return {
      menuItemId: '', concept: '', cuisine: '', category: '', subCategory: '', servings: 1, yieldUnit: 'Plate',
      cafeTargetMargin: null, dietaryTags: ['Non-Vegetarian', 'Spicy'], useInventory: true,
      maxPrepMinutes: 20, cookingMethod: 'Tawa / Oven', equipment: ['Oven', 'Deep Fryer', 'Tandoor'],
      wastagePercentage: 3, packagingCost: 0, fuelCost: 0, otherDirectCost: 0
    };
  }

  loadConfiguration(): void {
    if (!this.outletId || this.loading) return;
    this.loading = true;
    this.error = null;
    forkJoin({
      configuration: this.api.configuration(), menu: this.menu.getMenuItems(),
      categories: this.menu.getCategories(), subCategories: this.menu.getSubCategories()
    })
      .pipe(takeUntil(this.cancel$), finalize(() => { this.loading = false; }))
      .subscribe({
        next: result => {
          this.configuration = result.configuration;
          this.form.cafeTargetMargin = result.configuration.settings.cafeTargetMargin;
          this.menuItems = result.menu;
          this.categories = result.categories;
          this.subCategories = result.subCategories;
          this.menuImages = result.menu.filter(item => !!item.imageUrl);
          const recipeId = this.route.snapshot.queryParamMap.get('recipe');
          if (recipeId) this.reopen(recipeId);
        },
        error: error => this.fail(error, 'Unable to load Studio settings. Check that the updated API is running.')
      });
  }

  get canGenerate(): boolean {
    return !!this.outletId && !!this.configuration?.aiConfigured && !this.loading && !this.busy &&
      this.menuItems.some(item => item.id === this.form.menuItemId) && this.form.concept.length <= 250 &&
      this.categories.some(category => category.name === this.form.category) &&
      (!this.form.subCategory || this.filteredSubCategories.some(category => category.name === this.form.subCategory));
  }

  get canUseRecipe(): boolean {
    return !!this.session?.recipe.ingredients.length;
  }

  get missingIngredients(): string[] {
    return this.session?.estimate.lines.filter(line => !line.inStock).map(line => line.name) ?? [];
  }

  get directChannel() {
    return this.session?.estimate.channels[0];
  }

  newRecipe(): void {
    if (this.busy) return;
    this.session = null;
    this.imageFailed = false;
    this.selectedImage = '';
    this.error = null;
    this.form = this.emptyForm();
    this.form.cafeTargetMargin = this.configuration?.settings.cafeTargetMargin ?? null;
    this.menuItemInput?.nativeElement.focus();
  }

  selectMenuItem(): void {
    const item = this.menuItems.find(menuItem => menuItem.id === this.form.menuItemId);
    this.form.category = this.categories.find(category => category.id === item?.categoryId)?.name || '';
    this.form.subCategory = this.filteredSubCategories.find(category => category.id === item?.subCategoryId)?.name || '';
    if (!item) return;
    const type = item.dietaryType?.toLowerCase();
    if (!type || !['veg', 'non-veg', 'vegan', 'egg'].includes(type)) return;
    this.form.dietaryTags = this.form.dietaryTags.filter(tag =>
      !['Vegetarian', 'Non-Vegetarian', 'Vegan', 'Jain Friendly'].includes(tag) &&
      !(type === 'egg' && tag === 'Eggless'));
    if (type === 'veg') this.form.dietaryTags.push('Vegetarian');
    if (type === 'non-veg') this.form.dietaryTags.push('Non-Vegetarian');
    if (type === 'vegan') this.form.dietaryTags.push('Vegan');
  }

  get filteredSubCategories(): MenuSubCategory[] {
    const category = this.categories.find(category => category.name === this.form.category);
    return category ? this.subCategories.filter(subCategory => subCategory.categoryId === category.id) : [];
  }

  selectCategory(): void {
    this.form.subCategory = '';
  }

  toggleTag(tag: string): void {
    const tags = new Set(this.form.dietaryTags);
    if (tags.has(tag)) tags.delete(tag);
    else {
      if (tag === 'Non-Vegetarian') ['Vegetarian', 'Vegan', 'Jain Friendly'].forEach(value => tags.delete(value));
      if (['Vegetarian', 'Vegan', 'Jain Friendly'].includes(tag)) tags.delete('Non-Vegetarian');
      tags.add(tag);
    }
    this.form.dietaryTags = [...tags];
  }

  toggleEquipment(item: string): void {
    this.form.equipment = this.form.equipment.includes(item)
      ? this.form.equipment.filter(value => value !== item) : [...this.form.equipment, item];
  }

  generate(): void {
    if (!this.canGenerate) return;
    const request: AiRecipeRequest = {
      ...this.form, concept: this.form.concept.trim(),
      dietaryTags: [...this.form.dietaryTags], equipment: [...this.form.equipment]
    };
    this.run(this.api.generate(request), 'generate');
  }

  saveDraft(): void {
    if (!this.session || this.busy || this.session.status === 'approved') return;
    this.run(this.api.draft(this.session.id), 'save', 'Recipe draft saved.');
  }

  refreshNutrition(): void {
    if (!this.session || this.busy || !this.configuration?.aiConfigured) return;
    this.run(this.api.refreshNutrition(this.session.id), 'nutrition', 'Estimated nutrition updated for the saved recipe. Prices and ingredients are unchanged.');
  }

  approve(): void {
    if (!this.session || !this.canUseRecipe || this.busy || this.session.status === 'approved') return;
    this.run(this.api.approve(this.session.id), 'approve', 'Approved recipe saved. Menu items and prices remain unpublished.');
  }

  openCalculator(): void {
    if (!this.session || !this.canUseRecipe || this.busy) return;
    void this.router.navigate(['/admin/price-calculator'], { queryParams: { studioRecipe: this.session.id } });
  }

  useMenuImage(): void {
    if (!this.session || !this.selectedImage || this.busy || this.session.status === 'approved') return;
    this.run(this.api.useMenuImage(this.session.id, this.selectedImage), 'image', 'Recipe photo updated.');
  }

  uploadImage(event: Event): void {
    const input = event.target;
    if (!(input instanceof HTMLInputElement)) return;
    const file = input.files?.[0];
    input.value = '';
    if (!file || !this.session || this.busy || this.session.status === 'approved') return;
    if (!['image/jpeg', 'image/png', 'image/webp', 'image/gif'].includes(file.type) || file.size > 5 * 1024 * 1024) {
      this.fail(null, 'Choose a JPEG, PNG, WebP or GIF image up to 5 MB.');
      return;
    }
    this.run(this.api.uploadImage(this.session.id, file), 'image', 'Recipe photo uploaded.');
  }

  openHistory(mode: 'saved' | 'history'): void {
    if (this.busy || this.deletingId) return;
    this.historyMode = mode;
    this.historyPage = 1;
    this.loadHistory();
  }

  loadHistory(): void {
    if (!this.outletId || !this.historyMode || this.historyLoading) return;
    this.historyLoading = true;
    this.historyError = null;
    this.api.list(this.historyPage, this.historyMode === 'saved')
      .pipe(takeUntil(this.cancel$), finalize(() => { this.historyLoading = false; }))
      .subscribe({
        next: history => { this.history = history; },
        error: error => {
          this.historyError = 'Unable to load AI recipe history.';
          this.fail(error, this.historyError);
        }
      });
  }

  historyNext(direction: number): void {
    this.historyPage += direction;
    this.loadHistory();
  }

  reopen(id: string): void {
    if (this.busy || this.deletingId) return;
    this.historyMode = null;
    this.run(this.api.get(id), 'open');
  }

  deleteRecipe(recipe: AiRecipeSession): void {
    if (this.busy || this.historyLoading || this.deletingId) return;
    const savedCopy = recipe.status === 'approved'
      ? ' The saved Recipe Calculator copy will not be deleted.' : '';
    if (!confirm(`Delete "${recipe.recipe.name}" from AI Recipe Studio?${savedCopy} This cannot be undone.`)) return;
    this.deletingId = recipe.id;
    this.historyError = null;
    this.api.delete(recipe.id).pipe(
      takeUntil(this.cancel$),
      finalize(() => { this.deletingId = null; })
    ).subscribe({
      next: () => {
        if (this.session?.id === recipe.id) this.newRecipe();
        if (this.history.length === 1 && this.historyPage > 1) this.historyPage--;
        this.history = this.history.filter(item => item.id !== recipe.id);
        this.loadHistory();
        this.ui.success('Studio recipe deleted.');
      },
      error: error => {
        this.historyError = 'Unable to delete the Studio recipe.';
        this.fail(error, this.historyError);
      }
    });
  }

  money(value: number | null | undefined): string {
    return value == null ? '—' : new Intl.NumberFormat('en-IN', {
      style: 'currency', currency: 'INR', maximumFractionDigits: 2, minimumFractionDigits: 2
    }).format(value);
  }

  private run(request: Observable<AiRecipeSession>, action: NonNullable<typeof this.busy>, success?: string): void {
    this.busy = action;
    this.error = null;
    request.pipe(takeUntil(this.cancel$), finalize(() => { this.busy = null; })).subscribe({
      next: session => {
        this.session = session;
        this.imageFailed = false;
        if (action === 'open') {
          this.form = { ...session.request, subCategory: session.request.subCategory ?? '',
            dietaryTags: [...session.request.dietaryTags], equipment: [...session.request.equipment] };
        }
        if (success) this.ui.success(success);
      },
      error: error => this.fail(error, 'Unable to complete the Studio request. Please retry.')
    });
  }

  private fail(error: unknown, fallback: string): void {
    console.error('AI Recipe Studio request failed', error);
    this.error = error instanceof HttpErrorResponse && typeof error.error?.error === 'string' ? error.error.error : fallback;
    this.ui.error(this.error!);
  }
}
