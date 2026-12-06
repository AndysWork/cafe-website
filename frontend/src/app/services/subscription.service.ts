import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { environment } from '../../environments/environment';
import { handleServiceError } from '../utils/error-handler';

export const SUBSCRIPTION_TERMS = [
  { durationDays: 7, discountPercent: 3, pauseLimit: 1, maxPauseDays: 3 },
  { durationDays: 14, discountPercent: 5, pauseLimit: 1, maxPauseDays: 5 },
  { durationDays: 30, discountPercent: 10, pauseLimit: 2, maxPauseDays: 7 }
] as const;

export interface SubscriptionItem {
  menuItemId: string;
  menuItemName: string;
  unitPrice?: number;
  dailyQuantity: number;
  categoryName?: string;
  imageUrl?: string;
  isVeg?: boolean;
  servingDays?: string[];
}

export interface SubscriptionPlan {
  id?: string;
  name: string;
  description?: string;
  category?: string;
  price: number;
  pricingMode?: 'fixed' | 'per_day';
  isDraft?: boolean;
  isPrivate?: boolean;
  assignedUserIds?: string[];
  durationDays: number;
  benefits: string[];
  includedItems?: SubscriptionItem[];
  freeDelivery?: boolean;
  discountPercent?: number;
  dailyItemLimit?: number;
  badgeText?: string;
  imageUrl?: string;
  isActive: boolean;
  outletId?: string;
  createdAt?: string;
}

export function getSubscriptionPlanSellingPrice(plan: SubscriptionPlan): number {
  const discountPercent = SUBSCRIPTION_TERMS.find(terms => terms.durationDays === plan.durationDays)?.discountPercent
    ?? plan.discountPercent ?? 0;
  const round = (value: number): number => Math.round((value + Number.EPSILON) * 100) / 100;
  return round(plan.price - round(plan.price * discountPercent / 100));
}

export function formatSubscriptionLastDay(endDate: string): string {
  // Match the meal schedule's exclusive calendar boundary, without browser timezone shifts.
  const lastDay = new Date(`${endDate.slice(0, 10)}T00:00:00Z`);
  lastDay.setUTCDate(lastDay.getUTCDate() - 1);
  return lastDay.toLocaleDateString('en-IN', {
    timeZone: 'UTC', day: '2-digit', month: 'short', year: 'numeric'
  });
}

export interface CustomerSubscription {
  id?: string;
  userId: string;
  customerName?: string;
  customerPhone?: string;
  customerEmail?: string;
  subscriptionType?: 'curated_plan' | 'custom_combo';
  planId?: string;
  planName: string;
  outletId?: string;
  items?: SubscriptionItem[];
  deliveryTimeSlot?: string;
  deliveryDays?: string[];
  deliveryAddress?: string;
  specialInstructions?: string;
  startDate: string;
  endDate: string;
  durationDays?: number;
  status: 'pending_payment' | 'active' | 'paused' | 'cancelled' | 'expired' | 'completed';
  amountPaid: number;
  amountDue?: number;
  dailySubtotal?: number;
  discountPercent?: number;
  discountAmount?: number;
  freeDelivery?: boolean;
  paymentMethod?: 'upi-qr' | 'cash_at_counter';
  paymentStatus?: 'pending' | 'paid';
  paymentReference?: string;
  pausedAt?: string;
  totalDaysPaused?: number;
  pauseEndsAtUtc?: string;
  pausesRemaining?: number;
  pauseLimit?: number;
  maxPauseDays?: number;
  createdAt?: string;
}

export interface SubscribeRequest {
  planId: string;
  deliveryTimeSlot?: string;
  deliveryDays?: string[];
  deliveryAddress?: string;
  customerPhone?: string;
  customerName?: string;
  specialInstructions?: string;
  durationDays?: number;
  paymentMethod?: 'upi-qr' | 'cash_at_counter';
  outletId?: string;
}

export interface CreateCustomComboRequest {
  comboName: string;
  items: { menuItemId: string; quantity: number }[];
  deliveryTimeSlot: string;
  deliveryDays: string[];
  durationDays: number;
  deliveryAddress: string;
  customerPhone: string;
  customerName?: string;
  specialInstructions?: string;
  paymentMethod?: 'upi-qr' | 'cash_at_counter';
  outletId?: string;
}

export interface MySubscriptionResponse {
  active: CustomerSubscription | null;
  history: CustomerSubscription[];
}

export interface SubscriptionMealNutrition {
  calories: number | null;
  proteinGrams: number | null;
  carbohydratesGrams: number | null;
  fatGrams: number | null;
  fibreGrams: number | null;
}

export interface SubscriptionMealDay {
  date: string;
  items: SubscriptionItem[];
  deliveredAtUtc?: string | null;
  deliveryTimeSlot?: string | null;
  deliveryTimeChanges?: { previousTimeSlot: string; timeSlot: string; changedAt: string }[];
  nutrition?: SubscriptionMealNutrition | null;
  rating?: number | null;
  feedbackTags: string[];
  feedback?: string | null;
}

export interface SubscriptionMealDashboard {
  today: string;
  weekStart: string;
  nextWeekStart: string;
  swapsRemaining: number;
  meals: SubscriptionMealDay[];
  weeklyRating: number | null;
  revision: number;
  deliveryRescheduling?: {
    currentTimeSlot: string | null;
    cutoffAt: string | null;
    availableSlots: SubscriptionDeliverySlot[];
    unavailableReason: string | null;
  };
}

export interface SubscriptionDeliverySlot {
  timeSlot: string;
  startsAt: string;
}

export interface SubscriptionMealDelivery {
  subscriptionId: string;
  planName: string;
  customerName?: string;
  customerPhone?: string;
  address?: string;
  timeSlot?: string;
  status: string;
  revision: number;
  meal: SubscriptionMealDay;
}

export interface SubscriptionJourneySummary {
  subscriptionId: string;
  customerName: string | null;
  customerPhone: string | null;
  planName: string;
  status: CustomerSubscription['status'];
  deliveredCount: number;
  scheduledCount: number;
  feedbackCount: number;
  averageMealRating?: number | null;
  rescheduleCount: number;
  pausesUsed: number;
  swapsUsed: number;
  nextWeekChangedDays: number;
}

export interface SubscriptionJourneyPage {
  subscribers: SubscriptionJourneySummary[];
  total: number;
  page: number;
  pageSize: number;
}

export interface SubscriptionJourneyItem {
  menuItemId: string;
  name: string;
  quantity: number;
}

export interface SubscriptionJourneyDay {
  date: string;
  items: SubscriptionJourneyItem[];
  timeSlot: string;
  deliveredAt: string | null;
  paused: boolean;
  rating?: number | null;
  feedbackTags: string[];
  feedback: string | null;
  deliveryTimeChanges: { previousTimeSlot: string; timeSlot: string; changedAt: string }[];
  basketChanges: { kind: string; changedAt: string; previousItems: SubscriptionJourneyItem[]; items: SubscriptionJourneyItem[] }[];
  legacyBasketChange: boolean;
}

export interface SubscriptionJourney {
  summary: SubscriptionJourneySummary;
  today: string;
  nextWeekStart: string;
  startDate: string;
  endDate: string;
  usualTimeSlot: string;
  address: string | null;
  deliveryDays: string[];
  days: SubscriptionJourneyDay[];
  weeklyRatings: { weekStart: string; rating: number }[];
  swapWeeks: string[];
  pauseStarts: string[];
  pauseEndsAt: string | null;
  totalDaysPaused: number;
  pausesRemaining: number;
}

export interface SubscriptionOverview {
  totalSubscriptions: number;
  newSubscriptionsThisMonth: number;
  previousMonthSubscriptions: number;
  monthlyRevenue: number;
  previousMonthRevenue: number;
  planSubscribers: Record<string, number>;
}

export interface SubscriptionMenuSet {
  id?: string;
  name: string;
  items: SubscriptionItem[];
  outletId?: string;
}

@Injectable({ providedIn: 'root' })
export class SubscriptionService {
  private http = inject(HttpClient);
  private apiUrl = environment.apiUrl;

  getPlans(outletId?: string): Observable<SubscriptionPlan[]> {
    const url = `${this.apiUrl}/subscriptions/plans${outletId ? `?outletId=${encodeURIComponent(outletId)}` : ''}`;
    return this.http.get<SubscriptionPlan[]>(url).pipe(
      catchError(handleServiceError('SubscriptionService.getPlans'))
    );
  }

  getAllPlans(): Observable<SubscriptionPlan[]> {
    return this.http.get<SubscriptionPlan[]>(`${this.apiUrl}/manage/subscriptions/plans`).pipe(
      catchError(handleServiceError('SubscriptionService.getAllPlans'))
    );
  }

  getOverview(): Observable<SubscriptionOverview> {
    return this.http.get<SubscriptionOverview>(`${this.apiUrl}/manage/subscriptions/overview`)
      .pipe(catchError(handleServiceError('SubscriptionService.getOverview')));
  }

  getMenuSets(): Observable<SubscriptionMenuSet[]> {
    return this.http.get<SubscriptionMenuSet[]>(`${this.apiUrl}/manage/subscriptions/menu-sets`)
      .pipe(catchError(handleServiceError('SubscriptionService.getMenuSets')));
  }

  saveMenuSet(name: string, items: SubscriptionItem[]): Observable<SubscriptionMenuSet> {
    return this.http.post<SubscriptionMenuSet>(`${this.apiUrl}/manage/subscriptions/menu-sets`, { name, items })
      .pipe(catchError(handleServiceError('SubscriptionService.saveMenuSet')));
  }

  deleteMenuSet(id: string): Observable<void> {
    return this.http.delete<void>(`${this.apiUrl}/manage/subscriptions/menu-sets/${id}`)
      .pipe(catchError(handleServiceError('SubscriptionService.deleteMenuSet')));
  }

  createPlan(plan: Partial<SubscriptionPlan>): Observable<SubscriptionPlan> {
    return this.http.post<SubscriptionPlan>(`${this.apiUrl}/manage/subscriptions/plans`, plan).pipe(
      catchError(handleServiceError('SubscriptionService.createPlan'))
    );
  }

  updatePlan(id: string, plan: Partial<SubscriptionPlan>): Observable<SubscriptionPlan> {
    return this.http.put<SubscriptionPlan>(`${this.apiUrl}/manage/subscriptions/plans/${id}`, plan).pipe(
      catchError(handleServiceError('SubscriptionService.updatePlan'))
    );
  }

  deletePlan(id: string): Observable<{ message: string }> {
    return this.http.delete<{ message: string }>(`${this.apiUrl}/manage/subscriptions/plans/${id}`).pipe(
      catchError(handleServiceError('SubscriptionService.deletePlan'))
    );
  }

  getPendingPayments(outletId?: string): Observable<CustomerSubscription[]> {
    const url = `${this.apiUrl}/manage/subscriptions/payments/pending${outletId ? `?outletId=${encodeURIComponent(outletId)}` : ''}`;
    return this.http.get<CustomerSubscription[]>(url).pipe(
      catchError(handleServiceError('SubscriptionService.getPendingPayments'))
    );
  }

  confirmPayment(id: string, paymentReference?: string): Observable<{ message: string; subscription: CustomerSubscription }> {
    return this.http.post<{ message: string; subscription: CustomerSubscription }>(
      `${this.apiUrl}/manage/subscriptions/${id}/payment/confirm`,
      { paymentReference: paymentReference?.trim() || undefined }
    ).pipe(catchError(handleServiceError('SubscriptionService.confirmPayment')));
  }

  subscribe(request: SubscribeRequest): Observable<{ message: string; subscription: CustomerSubscription }> {
    return this.http.post<{ message: string; subscription: CustomerSubscription }>(`${this.apiUrl}/subscriptions/subscribe`, request).pipe(
      catchError(handleServiceError('SubscriptionService.subscribe'))
    );
  }

  createCustomCombo(request: CreateCustomComboRequest): Observable<{ message: string; subscription: CustomerSubscription }> {
    return this.http.post<{ message: string; subscription: CustomerSubscription }>(`${this.apiUrl}/subscriptions/custom-combo`, request).pipe(
      catchError(handleServiceError('SubscriptionService.createCustomCombo'))
    );
  }

  getMySubscription(): Observable<MySubscriptionResponse> {
    return this.http.get<MySubscriptionResponse>(`${this.apiUrl}/subscriptions/my`).pipe(
      catchError(handleServiceError('SubscriptionService.getMySubscription'))
    );
  }

  getMealDashboard(id: string): Observable<SubscriptionMealDashboard> {
    return this.http.get<SubscriptionMealDashboard>(`${this.apiUrl}/subscriptions/${id}/meals`)
      .pipe(catchError(handleServiceError('SubscriptionService.getMealDashboard')));
  }

  swapMeal(id: string, date: string, fromMenuItemId: string, toMenuItemId: string): Observable<SubscriptionMealDashboard> {
    return this.http.post<SubscriptionMealDashboard>(`${this.apiUrl}/subscriptions/${id}/meals/swap`, { date, fromMenuItemId, toMenuItemId })
      .pipe(catchError(handleServiceError('SubscriptionService.swapMeal')));
  }

  rescheduleDelivery(id: string, date: string, timeSlot: string, revision: number): Observable<SubscriptionMealDashboard> {
    return this.http.post<SubscriptionMealDashboard>(`${this.apiUrl}/subscriptions/${id}/meals/reschedule-delivery`,
      { date, timeSlot, revision })
      .pipe(catchError(handleServiceError('SubscriptionService.rescheduleDelivery')));
  }

  customizeWeek(id: string, days: { date: string; menuItemIds: string[] }[]): Observable<SubscriptionMealDashboard> {
    return this.http.put<SubscriptionMealDashboard>(`${this.apiUrl}/subscriptions/${id}/meals/next-week`, { days })
      .pipe(catchError(handleServiceError('SubscriptionService.customizeWeek')));
  }

  saveMealFeedback(id: string, date: string, rating: number, tags: string[], comment: string): Observable<SubscriptionMealDashboard> {
    return this.http.put<SubscriptionMealDashboard>(`${this.apiUrl}/subscriptions/${id}/meals/feedback`, { date, rating, tags, comment })
      .pipe(catchError(handleServiceError('SubscriptionService.saveMealFeedback')));
  }

  rateWeek(id: string, weekStart: string, rating: number): Observable<SubscriptionMealDashboard> {
    return this.http.put<SubscriptionMealDashboard>(`${this.apiUrl}/subscriptions/${id}/meals/weekly-rating`, { weekStart, rating })
      .pipe(catchError(handleServiceError('SubscriptionService.rateWeek')));
  }

  getMealDeliveries(): Observable<SubscriptionMealDelivery[]> {
    return this.http.get<SubscriptionMealDelivery[]>(`${this.apiUrl}/manage/subscriptions/meals/today`)
      .pipe(catchError(handleServiceError('SubscriptionService.getMealDeliveries')));
  }

  getSubscriberJourneys(page: number, pageSize: number, search: string, status: string): Observable<SubscriptionJourneyPage> {
    return this.http.get<SubscriptionJourneyPage>(`${this.apiUrl}/manage/subscriptions/journeys`, {
      params: { page, pageSize, search, status }
    }).pipe(catchError(handleServiceError('SubscriptionService.getSubscriberJourneys')));
  }

  getSubscriberJourney(id: string): Observable<SubscriptionJourney> {
    return this.http.get<SubscriptionJourney>(`${this.apiUrl}/manage/subscriptions/${id}/journey`)
      .pipe(catchError(handleServiceError('SubscriptionService.getSubscriberJourney')));
  }

  confirmMealDelivery(delivery: SubscriptionMealDelivery): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.apiUrl}/manage/subscriptions/${delivery.subscriptionId}/meals/delivered`,
      { date: delivery.meal.date, revision: delivery.revision })
      .pipe(catchError(handleServiceError('SubscriptionService.confirmMealDelivery')));
  }

  pauseSubscription(id: string, days: number): Observable<{ message: string; subscription: CustomerSubscription }> {
    return this.http.post<{ message: string; subscription: CustomerSubscription }>(`${this.apiUrl}/subscriptions/${id}/pause`, { days }).pipe(
      catchError(handleServiceError('SubscriptionService.pauseSubscription'))
    );
  }

  resumeSubscription(id: string): Observable<{ message: string; subscription: CustomerSubscription }> {
    return this.http.post<{ message: string; subscription: CustomerSubscription }>(`${this.apiUrl}/subscriptions/${id}/resume`, {}).pipe(
      catchError(handleServiceError('SubscriptionService.resumeSubscription'))
    );
  }

  cancelSubscription(id: string): Observable<{ message: string; subscription: CustomerSubscription }> {
    return this.http.post<{ message: string; subscription: CustomerSubscription }>(`${this.apiUrl}/subscriptions/${id}/cancel`, {}).pipe(
      catchError(handleServiceError('SubscriptionService.cancelSubscription'))
    );
  }
}
