import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { MenuItemRecipe, RecipeSettings } from '../models/ingredient.model';

export interface AiRecipeRequest {
  menuItemId?: string;
  menuItemName?: string;
  concept: string;
  cuisine: string;
  category: string;
  subCategory?: string;
  servings: number;
  yieldUnit: string;
  cafeTargetMargin: number | null;
  dietaryTags: string[];
  useInventory: boolean;
  maxPrepMinutes: number;
  cookingMethod: string;
  equipment: string[];
  wastagePercentage: number;
  packagingCost: number;
  fuelCost: number;
  otherDirectCost: number;
}

export interface AiRecipeConfiguration {
  settings: RecipeSettings;
  aiConfigured: boolean;
  model: string;
  sopModel?: string;
}

export interface RecipeSopRequest {
  maxPrepMinutes: number;
  cookingMethod: string;
  ovenTemperatureCelsius: number | null;
  ovenMode: string | null;
  ovenPreheatMinutes: number | null;
  ovenCookingMinutes: number | null;
}

export interface RecipeSop {
  model: string;
  generatedAt: string;
  recipeNameEnglish: string;
  recipeNameBengali: string;
  preparationMinutes: number;
  yieldUnit: string;
  settings: RecipeSopRequest;
  cookingMethodBengali: string;
  ovenModeBengali?: string;
  ingredients: { englishName: string; bengaliName: string; quantity: number; unit: string }[];
  steps: { english: string; bengali: string }[];
}

export interface AiRecipeLine {
  priceSource?: 'model' | 'local' | 'manual';
  ingredientId?: string;
  name: string;
  quantity: number;
  unit: string;
  unitPrice: number | null;
  priceUnit?: string;
  cost: number | null;
  inStock: boolean;
  warning?: string;
}

export interface AiRecipeChannel {
  channel: string;
  sellingPrice: number | null;
  netPayout: number | null;
  profit: number | null;
  margin: number | null;
  deductionPercentage: number | null;
  opexContribution: number | null;
}

export interface AiRecipeSession {
  id: string;
  status: 'generated' | 'draft' | 'approved';
  recipeId?: string;
  createdAt: string;
  model: string;
  generationMilliseconds: number;
  request: AiRecipeRequest;
  imageUrl?: string;
  imageThumbnailUrl?: string;
  sop?: RecipeSop;
  nutritionStale?: boolean;
  sopStale?: boolean;
  recipe: {
    name: string;
    description: string;
    dietaryType: string;
    yieldDescription: string;
    preparationMinutes: number;
    confidence: number;
    tags: string[];
    ingredients: { name: string; quantity: number; unit: string; estimatedUnitPrice?: number | null }[];
    steps: string[];
    allergens: string[];
    substitutions: { ingredient: string; replacement: string; reason: string }[];
    nutrition: NonNullable<MenuItemRecipe['nutrition']>;
  };
  estimate: {
    calculatorOverheadCost?: number;
    lines: AiRecipeLine[];
    ingredientCost: number | null;
    wastageCost: number | null;
    directCost: number | null;
    opexPerItem: number | null;
    opexContributionPercentage: number | null;
    totalCost: number | null;
    channels: AiRecipeChannel[];
    warnings: string[];
  };
}

@Injectable({ providedIn: 'root' })
export class AiRecipeStudioService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiUrl}/ai-recipes`;

  configuration(): Observable<AiRecipeConfiguration> {
    return this.http.get<AiRecipeConfiguration>(`${this.url}/configuration`);
  }

  generate(request: AiRecipeRequest): Observable<AiRecipeSession> {
    return this.http.post<AiRecipeSession>(`${this.url}/generate`, request);
  }

  list(page: number, savedOnly: boolean): Observable<AiRecipeSession[]> {
    return this.http.get<AiRecipeSession[]>(this.url, { params: { page, savedOnly } });
  }

  get(id: string): Observable<AiRecipeSession> {
    return this.http.get<AiRecipeSession>(`${this.url}/${encodeURIComponent(id)}`);
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.url}/${encodeURIComponent(id)}`);
  }

  draft(id: string): Observable<AiRecipeSession> {
    return this.http.put<AiRecipeSession>(`${this.url}/${encodeURIComponent(id)}/draft`, {});
  }

  approve(id: string): Observable<AiRecipeSession> {
    return this.http.post<AiRecipeSession>(`${this.url}/${encodeURIComponent(id)}/approve`, { reviewConfirmed: true });
  }

  calculator(id: string): Observable<MenuItemRecipe> {
    return this.http.get<MenuItemRecipe>(`${this.url}/${encodeURIComponent(id)}/calculator`);
  }

  refreshNutrition(id: string): Observable<AiRecipeSession> {
    return this.http.post<AiRecipeSession>(`${this.url}/${encodeURIComponent(id)}/nutrition`, {});
  }

  generateSop(id: string, request: RecipeSopRequest): Observable<RecipeSop> {
    return this.http.post<RecipeSop>(`${this.url}/${encodeURIComponent(id)}/sop`, request);
  }

  getSop(id: string): Observable<RecipeSop> {
    return this.http.get<RecipeSop>(`${this.url}/${encodeURIComponent(id)}/sop`);
  }

  useMenuImage(id: string, menuItemId: string): Observable<AiRecipeSession> {
    return this.http.put<AiRecipeSession>(`${this.url}/${encodeURIComponent(id)}/image`, { menuItemId });
  }

  uploadImage(id: string, file: File): Observable<AiRecipeSession> {
    return this.http.post<AiRecipeSession>(`${this.url}/${encodeURIComponent(id)}/image`, file, {
      headers: new HttpHeaders({ 'Content-Type': file.type, 'X-File-Name': encodeURIComponent(file.name) })
    });
  }
}
