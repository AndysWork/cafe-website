import { Injectable, inject, signal } from '@angular/core';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Observable } from 'rxjs';
import { tap, shareReplay, catchError } from 'rxjs/operators';
import { toObservable } from '@angular/core/rxjs-interop';
import { environment } from '../../environments/environment';
import { handleServiceError } from '../utils/error-handler';

export interface MenuSubCategory {
  id: string;
  name: string;
  categoryId: string;
  isVisibleToCustomers?: boolean;
}

export interface MenuCategory {
  id: string;
  name: string;
  description?: string;
  imageUrl?: string;
  isVisibleToCustomers?: boolean;
  subCategories?: MenuSubCategory[];
}

export interface MenuItem {
  id: string;
  outletId?: string;
  name: string;
  description?: string;
  category?: string;       // raw field returned by API (CafeMenuItem.Category)
  categoryId: string;
  categoryName?: string;
  subCategoryId?: string;
  subCategoryName?: string;
  quantity?: number;
  onlinePrice: number;
  webPrice?: number;
  dineInPrice?: number;
  cafePrice?: number | null;
  imageUrl?: string;
  imageThumbnailUrl?: string;
  isAvailable?: boolean;
  isVisibleToCustomers?: boolean;
  makingPrice?: number;
  packagingCharge?: number;
  shopSellingPrice?: number;
  dietaryType?: string;
  variants?: { variantName: string; price: number; quantity?: number }[];
  addOns?: { name: string; price: number; isActive?: boolean }[];
  isAddOnOnly?: boolean;
  // Future pricing
  futureShopPrice?: number;
  futureOnlinePrice?: number;
  futureWebPrice?: number;
}

export interface MenuPricingSnapshot {
  shopSellingPrice: number;
  webPrice: number;
  dineInPrice: number;
  onlinePrice: number;
  cafePrice: number | null;
  aggregatorPrice: number | null;
}

export interface MenuPricingDraft {
  version: string;
  cafePrice: number;
  aggregatorPrice: number;
  snapshot: MenuPricingSnapshot;
}

export interface MenuPricingState {
  menuItemId: string;
  menuItemName: string;
  current: MenuPricingSnapshot;
  draft: MenuPricingDraft | null;
}

export interface AggregatorPriceReference {
  menuItemId: string;
  menuItemName: string;
  aggregatorPrice: number | null;
}

@Injectable({
  providedIn: 'root'
})
export class MenuService {
  private http = inject(HttpClient);
  private apiUrl = environment.apiUrl;

  // Signal-based refresh notification
  private menuItemsUpdatedSignal = signal(false);

  // Observable bridge for backward compatibility (must be field initializer for injection context)
  menuItemsRefresh$ = toObservable(this.menuItemsUpdatedSignal);

  // Category drawer toggle signal & observable
  private categoryDrawerOpenSignal = signal(false);
  categoryDrawerOpen$ = toObservable(this.categoryDrawerOpenSignal);

  // Trigger refresh notification
  notifyMenuItemsUpdated(): void {
    this.menuItemsUpdatedSignal.update(value => !value);
  }

  toggleCategoryDrawer(): void {
    this.categoryDrawerOpenSignal.update(open => !open);
  }

  openCategoryDrawer(): void {
    this.categoryDrawerOpenSignal.set(true);
  }

  setCategoryDrawerOpen(open: boolean): void {
    this.categoryDrawerOpenSignal.set(open);
  }

  get isCategoryDrawerOpen(): boolean {
    return this.categoryDrawerOpenSignal();
  }

  getCategories(): Observable<MenuCategory[]> {
    return this.http.get<MenuCategory[]>(`${this.apiUrl}/categories`).pipe(
      shareReplay({ bufferSize: 1, refCount: true }),
      catchError(handleServiceError('MenuService.getCategories'))
    );
  }

  getSubCategories(): Observable<MenuSubCategory[]> {
    return this.http.get<MenuSubCategory[]>(`${this.apiUrl}/subcategories`).pipe(
      shareReplay({ bufferSize: 1, refCount: true }),
      catchError(handleServiceError('MenuService.getSubCategories'))
    );
  }

  // Get category by ID
  getCategory(id: string): Observable<MenuCategory> {
    return this.http.get<MenuCategory>(`${this.apiUrl}/categories/${id}`).pipe(
      catchError(handleServiceError('MenuService.getCategory'))
    );
  }

  getMenuItems(): Observable<MenuItem[]> {
    return this.http.get<MenuItem[]>(`${this.apiUrl}/menu`).pipe(
      shareReplay({ bufferSize: 1, refCount: true }),
      catchError(handleServiceError('MenuService.getMenuItems'))
    );
  }

  // Get menu item by ID
  getMenuItem(id: string): Observable<MenuItem> {
    return this.http.get<MenuItem>(`${this.apiUrl}/menu/${id}`).pipe(
      catchError(handleServiceError('MenuService.getMenuItem'))
    );
  }

  getPricingState(id: string, outletId: string): Observable<MenuPricingState> {
    return this.http.get<MenuPricingState>(`${this.apiUrl}/menu/${id}/pricing`, {
      headers: new HttpHeaders({ 'X-Outlet-Id': outletId })
    });
  }

  getAggregatorPriceReferences(outletId: string): Observable<AggregatorPriceReference[]> {
    return this.http.get<AggregatorPriceReference[]>(`${this.apiUrl}/menu/pricing/aggregator-references`, {
      headers: new HttpHeaders({ 'X-Outlet-Id': outletId })
    });
  }

  savePricingDraft(id: string, outletId: string, state: MenuPricingState, cafePrice: number, aggregatorPrice: number): Observable<MenuPricingState> {
    return this.http.put<MenuPricingState>(`${this.apiUrl}/menu/${id}/pricing/draft`, {
      cafePrice,
      aggregatorPrice,
      expectedCurrent: state.current,
      expectedDraftVersion: state.draft?.version ?? null
    }, { headers: new HttpHeaders({ 'X-Outlet-Id': outletId }) });
  }

  publishPricingDraft(id: string, outletId: string, version: string): Observable<MenuPricingState> {
    return this.http.post<MenuPricingState>(`${this.apiUrl}/menu/${id}/pricing/publish`, {
      draftVersion: version
    }, { headers: new HttpHeaders({ 'X-Outlet-Id': outletId }) }).pipe(
      tap(() => this.notifyMenuItemsUpdated())
    );
  }

  // Get menu items by category
  getMenuItemsByCategory(categoryId: string): Observable<MenuItem[]> {
    return this.http.get<MenuItem[]>(`${this.apiUrl}/menu/category/${categoryId}`).pipe(
      catchError(handleServiceError('MenuService.getMenuItemsByCategory'))
    );
  }

  // Update menu item
  updateMenuItem(id: string, menuItem: Partial<MenuItem>): Observable<MenuItem> {
    return this.http.put<MenuItem>(`${this.apiUrl}/menu/${id}`, menuItem)
      .pipe(
        tap(() => this.notifyMenuItemsUpdated()),
        catchError(handleServiceError('MenuService.updateMenuItem'))
      );
  }

  // Create menu item
  createMenuItem(menuItem: Partial<MenuItem>): Observable<MenuItem> {
    return this.http.post<MenuItem>(`${this.apiUrl}/menu`, menuItem)
      .pipe(
        tap(() => this.notifyMenuItemsUpdated()),
        catchError(handleServiceError('MenuService.createMenuItem'))
      );
  }

  // Toggle menu item availability (in stock/out of stock)
  toggleAvailability(id: string): Observable<any> {
    return this.http.patch(`${this.apiUrl}/menu/${id}/toggle-availability`, {})
      .pipe(
        tap(() => this.notifyMenuItemsUpdated()),
        catchError(handleServiceError('MenuService.toggleAvailability'))
      );
  }

  // Copy menu item data from one outlet to another
  copyMenuItemFromOutlet(menuItemName: string, sourceOutletId: string, targetOutletId: string): Observable<CopyMenuItemResponse> {
    return this.http.post<CopyMenuItemResponse>(`${this.apiUrl}/menu/copy-from-outlet`, {
      menuItemName,
      sourceOutletId,
      targetOutletId
    }).pipe(
      tap(() => this.notifyMenuItemsUpdated()),
      catchError(handleServiceError('MenuService.copyMenuItemFromOutlet'))
    );
  }

  syncRecipePrices(): Observable<SyncRecipePricesResponse> {
    return this.http.post<SyncRecipePricesResponse>(`${this.apiUrl}/recipes/sync-prices`, {}).pipe(
      tap(() => this.notifyMenuItemsUpdated()),
      catchError(handleServiceError('MenuService.syncRecipePrices'))
    );
  }
}

export interface CopyMenuItemResponse {
  success: boolean;
  message: string;
  data: {
    menuItemName: string;
    sourceOutletId: string;
    targetOutletId: string;
    recipeCopied: boolean;
    copiedRecipeId?: string;
    priceForecastCopied: boolean;
    copiedForecastId?: string;
    futurePricesUpdated: boolean;
  };
}

export interface SyncRecipePricesResponse {
  success: boolean;
  message: string;
  updatedCount: number;
}
