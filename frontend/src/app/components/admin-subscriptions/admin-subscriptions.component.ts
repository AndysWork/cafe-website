import { Component, ElementRef, OnDestroy, OnInit, ViewChild, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Subscription } from 'rxjs';
import { distinctUntilChanged, filter } from 'rxjs/operators';
import {
  CustomerSubscription, getSubscriptionPlanSellingPrice, SUBSCRIPTION_TERMS, SubscriptionItem, SubscriptionMenuSet,
  SubscriptionOverview, SubscriptionPlan, SubscriptionService, SubscriptionMealDelivery,
  SubscriptionJourney, SubscriptionJourneySummary, SubscriptionJourneyPage, SubscriptionJourneyItem,
  SubscriptionJourneyDay, formatSubscriptionLastDay
} from '../../services/subscription.service';
import { MenuItem, MenuService } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { getIstDateString } from '../../utils/date-utils';
import { AdminUserRoleService, AdminUserSummary } from '../../services/admin-user-role.service';

interface PlanForm {
  name: string;
  description: string;
  durationDays: number;
  priceInput: number;
  pricingMode: 'fixed' | 'per_day';
  category: string;
  imageUrl: string;
  badgeText: string;
  dailyItemLimit?: number;
  benefits: string[];
  freeDelivery: boolean;
  includedItems: SubscriptionItem[];
  isActive: boolean;
  isPrivate: boolean;
  assignedUserIds: string[];
}

@Component({
  selector: 'app-admin-subscriptions',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './admin-subscriptions.component.html',
  styleUrls: ['./admin-subscriptions.component.scss']
})
export class AdminSubscriptionsComponent implements OnInit, OnDestroy {
  private outletService = inject(OutletService);
  private uiStore = inject(UIStore);
  private menuService = inject(MenuService);
  private userService = inject(AdminUserRoleService);
  private usersRequest?: Subscription;
  private outletSub?: Subscription;
  private requests = new Subscription();
  private actions = new Subscription();
  private subscribersRequest?: Subscription;
  private journeyRequest?: Subscription;
  @ViewChild('editorHeading') set editorHeading(element: ElementRef<HTMLElement> | undefined) {
    element?.nativeElement.focus({ preventScroll: true });
  }
  @ViewChild('journeyHeading') set journeyHeading(element: ElementRef<HTMLElement> | undefined) {
    element?.nativeElement.focus();
  }

  plans: SubscriptionPlan[] = [];
  overview: SubscriptionOverview | null = null;
  metricsError = '';
  pendingPayments: CustomerSubscription[] = [];
  paymentReferenceDraft: Record<string, string> = {};
  confirmingPaymentId: string | null = null;
  mealDeliveries: SubscriptionMealDelivery[] = [];
  loadingDeliveries = false;
  deliveryError = '';
  confirmingDeliveryId: string | null = null;
  subscribers: SubscriptionJourneyPage | null = null;
  loadingSubscribers = false;
  subscribersError = '';
  subscriberSearch = '';
  subscriberStatus = '';
  subscriberPage = 1;
  journey: SubscriptionJourney | null = null;
  selectedSubscriberId = '';
  loadingJourney = false;
  journeyError = '';
  journeyTab: 'all' | 'delivered' | 'changes' | 'next-week' = 'all';
  readonly formatSubscriptionLastDay = formatSubscriptionLastDay;
  menuItems: MenuItem[] = [];
  menuSets: SubscriptionMenuSet[] = [];
  users: AdminUserSummary[] = [];
  usersLoaded = false;
  loadingUsers = false;
  usersError = '';
  userSearch = '';
  loading = true;
  loadingMenuItems = false;
  loadingSets = false;
  saving = false;
  savingSet = false;
  editorStep: 'details' | 'menu' | 'review' | null = null;
  currentPlan: SubscriptionPlan | null = null;
  planForm: PlanForm = this.getEmpty();
  benefitInput = '';
  formError = '';
  planSearch = '';
  statusFilter = '';
  durationFilter = '';
  page = 1;
  pageSize = 10;
  menuSearch = '';
  menuCategory = '';
  availableOnly = true;
  menuTab: 'menu' | 'sets' = 'menu';
  scheduleView: 'week' | 'list' = 'week';
  setName = '';
  readonly terms = SUBSCRIPTION_TERMS;
  readonly weekdays = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
  readonly features = ['Priority Order Handling', 'Flexible Pause', 'Exclusive Member Discounts'];

  constructor(private subscriptionService: SubscriptionService) {}

  ngOnInit(): void {
    let loadedOutletId: string | undefined;
    const selectOutlet = (id: string | undefined): void => {
      if (!id || id === loadedOutletId) return;
      loadedOutletId = id;
      if (this.editorStep) this.uiStore.warning('Outlet changed. The plan editor was closed to avoid saving to a different outlet.');
      this.saving = false;
      this.savingSet = false;
      this.confirmingPaymentId = null;
      this.confirmingDeliveryId = null;
      this.paymentReferenceDraft = {};
      this.closeModal();
      this.actions.unsubscribe();
      this.actions = new Subscription();
      this.reload();
    };
    this.outletSub = this.outletService.selectedOutlet$.pipe(
      filter(outlet => outlet !== null),
      distinctUntilChanged((a, b) => a?.id === b?.id)
    ).subscribe(outlet => selectOutlet(outlet?.id || outlet?._id));
    const initial = this.outletService.getSelectedOutlet();
    if (initial) selectOutlet(initial.id || initial._id);
  }

  ngOnDestroy(): void {
    this.outletSub?.unsubscribe();
    this.requests.unsubscribe();
    this.actions.unsubscribe();
    this.usersRequest?.unsubscribe();
    this.subscribersRequest?.unsubscribe();
    this.journeyRequest?.unsubscribe();
  }

  private getEmpty(): PlanForm {
    return {
      name: '', description: '', durationDays: 7, priceInput: 0, pricingMode: 'fixed',
      category: 'all-day', imageUrl: '', badgeText: '', benefits: ['Flexible Pause'],
      freeDelivery: true, includedItems: [], isActive: true, isPrivate: false, assignedUserIds: []
    };
  }

  reload(): void {
    this.requests.unsubscribe();
    this.requests = new Subscription();
    this.plans = [];
    this.menuItems = [];
    this.menuSets = [];
    this.page = 1;
    this.loading = true;
    this.requests.add(this.subscriptionService.getAllPlans().subscribe({
      next: plans => { this.plans = plans; this.loading = false; },
      error: () => { this.loading = false; this.uiStore.error('Failed to load plans'); }
    }));
    this.loadOverview();
    this.loadPendingPayments();
    this.loadMealDeliveries();
    this.closeJourney();
    this.subscriberPage = 1;
    this.loadSubscribers();
    this.loadingMenuItems = true;
    this.requests.add(this.menuService.getMenuItems().subscribe({
      next: items => {
        this.menuItems = items.filter(item => item.id && item.name).sort((a, b) => a.name.localeCompare(b.name));
        this.loadingMenuItems = false;
      },
      error: () => { this.loadingMenuItems = false; this.uiStore.error('Failed to load menu items'); }
    }));
    this.loadMenuSets();
  }

  private loadOverview(): void {
    this.overview = null;
    this.metricsError = '';
    this.requests.add(this.subscriptionService.getOverview().subscribe({
      next: overview => this.overview = overview,
      error: () => { this.metricsError = 'Subscription metrics are unavailable. Please refresh to retry.'; this.uiStore.error(this.metricsError); }
    }));
  }

  loadPendingPayments(): void {
    this.pendingPayments = [];
    this.requests.add(this.subscriptionService.getPendingPayments(this.outletService.getSelectedOutletId() || undefined).subscribe({
      next: subscriptions => this.pendingPayments = subscriptions,
      error: () => this.uiStore.error('Failed to load pending subscription payments')
    }));
  }

  private loadMenuSets(): void {
    this.loadingSets = true;
    this.requests.add(this.subscriptionService.getMenuSets().subscribe({
      next: sets => { this.menuSets = sets; this.loadingSets = false; },
      error: () => { this.loadingSets = false; this.uiStore.error('Failed to load saved menu sets'); }
    }));
  }

  loadMealDeliveries(): void {
    this.mealDeliveries = [];
    this.loadingDeliveries = true;
    this.deliveryError = '';
    this.requests.add(this.subscriptionService.getMealDeliveries().subscribe({
      next: deliveries => { this.mealDeliveries = deliveries; this.loadingDeliveries = false; },
      error: () => { this.loadingDeliveries = false; this.deliveryError = 'Meal deliveries could not be loaded. Please retry.'; this.uiStore.error(this.deliveryError); }
    }));
  }

  loadSubscribers(): void {
    this.subscribersRequest?.unsubscribe();
    this.subscribers = null;
    this.loadingSubscribers = true;
    this.subscribersError = '';
    this.subscribersRequest = this.subscriptionService.getSubscriberJourneys(
      this.subscriberPage, 20, this.subscriberSearch.trim(), this.subscriberStatus).subscribe({
      next: subscribers => { this.subscribers = subscribers; this.loadingSubscribers = false; },
      error: error => {
        this.loadingSubscribers = false;
        this.subscribersError = error?.error?.error || 'Subscriber journeys could not be loaded. Please retry.';
        this.uiStore.error(this.subscribersError);
      }
    });
  }

  filterSubscribers(): void { this.subscriberPage = 1; this.closeJourney(); this.loadSubscribers(); }
  get subscriberPageCount(): number { return Math.max(1, Math.ceil((this.subscribers?.total || 0) / 20)); }
  changeSubscriberPage(delta: number): void {
    this.subscriberPage += delta;
    this.closeJourney();
    this.loadSubscribers();
  }
  viewJourney(subscriber: SubscriptionJourneySummary): void {
    this.closeJourney();
    this.selectedSubscriberId = subscriber.subscriptionId;
    this.refreshJourney();
  }
  refreshJourney(): void {
    if (!this.selectedSubscriberId) return;
    this.journeyRequest?.unsubscribe();
    this.journey = null;
    this.journeyError = '';
    this.loadingJourney = true;
    this.journeyRequest = this.subscriptionService.getSubscriberJourney(this.selectedSubscriberId).subscribe({
      next: journey => { this.journey = journey; this.loadingJourney = false; },
      error: error => {
        this.loadingJourney = false;
        this.journeyError = error?.error?.error || 'This subscriber journey is unavailable. Please retry.';
        this.uiStore.error(this.journeyError);
      }
    });
  }
  closeJourney(): void {
    this.journeyRequest?.unsubscribe();
    this.journey = null;
    this.selectedSubscriberId = '';
    this.loadingJourney = false;
    this.journeyError = '';
    this.journeyTab = 'all';
  }
  basketLabel(items: SubscriptionJourneyItem[]): string { return items.map(item => `${item.name} × ${item.quantity}`).join(', '); }
  get journeyDays(): SubscriptionJourneyDay[] {
    const journey = this.journey;
    if (!journey) return [];
    const nextWeekEnd = new Date(`${journey.nextWeekStart}T00:00:00Z`);
    nextWeekEnd.setUTCDate(nextWeekEnd.getUTCDate() + 7);
    return journey.days.filter(day => this.journeyTab === 'all' || (this.journeyTab === 'delivered' && !!day.deliveredAt)
      || (this.journeyTab === 'changes' && (day.paused || day.legacyBasketChange || day.basketChanges.length > 0 || day.deliveryTimeChanges.length > 0))
      || (this.journeyTab === 'next-week' && day.date >= journey.nextWeekStart && day.date < nextWeekEnd.toISOString().slice(0, 10)));
  }
  confirmMealDelivery(delivery: SubscriptionMealDelivery): void {
    if (this.confirmingDeliveryId || delivery.meal.deliveredAtUtc || delivery.status !== 'active') return;
    if (!confirm(`Confirm delivery of ${delivery.customerName || 'this customer'}'s meal basket? This updates their meal and nutrition progress.`)) return;
    this.confirmingDeliveryId = delivery.subscriptionId;
    this.actions.add(this.subscriptionService.confirmMealDelivery(delivery).subscribe({
      next: response => {
        this.confirmingDeliveryId = null; this.uiStore.success(response.message); this.loadMealDeliveries(); this.loadSubscribers();
        if (this.selectedSubscriberId === delivery.subscriptionId) this.refreshJourney();
      },
      error: error => {
        this.confirmingDeliveryId = null;
        this.uiStore.error(error?.error?.error || 'Failed to confirm meal delivery');
        if (error?.status === 409) this.loadMealDeliveries();
      }
    }));
  }

  confirmSubscriptionPayment(subscription: CustomerSubscription): void {
    if (!subscription.id || this.confirmingPaymentId) return;
    this.confirmingPaymentId = subscription.id;
    this.actions.add(this.subscriptionService.confirmPayment(subscription.id, this.paymentReferenceDraft[subscription.id]).subscribe({
      next: response => {
        this.confirmingPaymentId = null;
        this.uiStore.success(response.message);
        this.loadPendingPayments();
        this.loadOverview();
        this.loadSubscribers();
      },
      error: () => { this.confirmingPaymentId = null; this.uiStore.error('Failed to confirm subscription payment'); }
    }));
  }

  get activePlanCount(): number { return this.plans.filter(plan => plan.isActive).length; }
  get selectedTerms() { return this.terms.find(terms => terms.durationDays === this.planForm.durationDays); }
  get basePrice(): number {
    return this.round(this.planForm.priceInput * (this.planForm.pricingMode === 'per_day' ? this.planForm.durationDays : 1));
  }
  get discountAmount(): number { return this.round(this.basePrice * (this.selectedTerms?.discountPercent ?? 0) / 100); }
  get sellingPrice(): number { return this.round(this.basePrice - this.discountAmount); }
  durationName(days: number): string { return days === 7 ? 'Weekly' : days === 14 ? 'Biweekly' : days === 30 ? 'Monthly' : `${days} days`; }
  termsFor(plan: SubscriptionPlan) { return this.terms.find(terms => terms.durationDays === plan.durationDays); }
  sellingPriceFor(plan: SubscriptionPlan): number {
    return getSubscriptionPlanSellingPrice(plan);
  }
  private round(value: number): number { return Math.round((value + Number.EPSILON) * 100) / 100; }
  growth(current: number, previous: number): number | null { return previous > 0 ? (current - previous) / previous * 100 : null; }

  get filteredPlans(): SubscriptionPlan[] {
    const query = this.planSearch.trim().toLowerCase();
    return this.plans.filter(plan => (!query || `${plan.name} ${plan.description || ''}`.toLowerCase().includes(query))
      && (!this.statusFilter || (this.statusFilter === 'draft' ? plan.isDraft
        : this.statusFilter === 'active' ? plan.isActive : !plan.isActive && !plan.isDraft))
      && (!this.durationFilter || plan.durationDays === Number(this.durationFilter)));
  }
  get pageCount(): number { return Math.max(1, Math.ceil(this.filteredPlans.length / this.pageSize)); }
  get pagePlans(): SubscriptionPlan[] { return this.filteredPlans.slice((this.page - 1) * this.pageSize, this.page * this.pageSize); }
  get firstRow(): number { return this.filteredPlans.length ? (this.page - 1) * this.pageSize + 1 : 0; }
  get lastRow(): number { return Math.min(this.page * this.pageSize, this.filteredPlans.length); }
  resetFilters(): void { this.planSearch = ''; this.statusFilter = ''; this.durationFilter = ''; this.page = 1; }

  openCreateModal(): void {
    this.currentPlan = null;
    this.planForm = this.getEmpty();
    this.openEditor();
  }
  openEditModal(plan: SubscriptionPlan): void {
    this.currentPlan = plan;
    this.planForm = {
      name: plan.name, description: plan.description || '', durationDays: plan.durationDays,
      pricingMode: plan.pricingMode || 'fixed',
      priceInput: plan.pricingMode === 'per_day' ? plan.price / plan.durationDays : plan.price,
      category: plan.category || 'all-day', imageUrl: plan.imageUrl || '', badgeText: plan.badgeText || '',
      dailyItemLimit: plan.dailyItemLimit, benefits: [...plan.benefits], freeDelivery: plan.freeDelivery !== false,
      includedItems: this.cloneItems(plan.includedItems || []), isActive: plan.isActive,
      isPrivate: plan.isPrivate === true, assignedUserIds: [...(plan.assignedUserIds || [])]
    };
    this.openEditor();
  }
  private openEditor(): void {
    this.formError = '';
    this.menuSearch = '';
    this.menuCategory = '';
    this.benefitInput = '';
    this.setName = '';
    this.userSearch = '';
    this.editorStep = 'details';
    if (this.planForm.isPrivate) this.loadUsers();
  }
  setPrivate(isPrivate: boolean): void {
    this.planForm.isPrivate = isPrivate;
    if (isPrivate) this.loadUsers();
  }
  loadUsers(): void {
    if (this.loadingUsers || this.usersLoaded) return;
    this.loadingUsers = true;
    this.usersError = '';
    this.usersRequest = this.userService.getUsers().subscribe({
      next: users => { this.users = users; this.usersLoaded = true; this.loadingUsers = false; },
      error: () => { this.loadingUsers = false; this.usersError = 'Failed to load users. Retry to select assignments.'; this.uiStore.error(this.usersError); }
    });
  }
  userLabel(user: AdminUserSummary): string {
    return [user.firstName?.trim(), user.lastName?.trim()].filter(Boolean).join(' ') || user.username;
  }
  get filteredUsers(): AdminUserSummary[] {
    const query = this.userSearch.trim().toLowerCase();
    return this.users.filter(user => !query
      || `${this.userLabel(user)} ${user.username} ${user.email} ${user.phoneNumber || ''}`.toLowerCase().includes(query));
  }
  assignedUserLabel(id: string): string {
    const user = this.users.find(user => user.id === id);
    return user ? `${this.userLabel(user)} (@${user.username})` : `User ${id}`;
  }
  toggleAssignedUser(id: string, assigned: boolean): void {
    this.planForm.assignedUserIds = assigned ? [...new Set([...this.planForm.assignedUserIds, id])]
      : this.planForm.assignedUserIds.filter(userId => userId !== id);
  }
  closeModal(): void { if (!this.saving) { this.editorStep = null; this.currentPlan = null; this.formError = ''; } }
  nextStep(): void {
    if (!this.validateDetails()) return;
    if (this.editorStep === 'details') this.editorStep = 'menu';
    else if (this.validateItems()) this.editorStep = 'review';
  }
  goBack(): void { this.formError = ''; this.editorStep = this.editorStep === 'review' ? 'menu' : 'details'; }
  private validateDetails(): boolean {
    this.formError = !this.planForm.name.trim() ? 'Enter a plan name.'
      : !this.planForm.description.trim() ? 'Enter a description.'
      : !this.selectedTerms ? 'Choose a duration of 7, 14 or 30 days.'
      : !Number.isFinite(this.basePrice) || this.basePrice < 1 || this.basePrice > 100000 ? 'Plan price must be between ₹1 and ₹100,000.'
      : this.planForm.isPrivate && !this.planForm.assignedUserIds.length ? 'Assign at least one user to this private plan.'
      : '';
    return !this.formError;
  }
  private validateItems(): boolean {
    this.formError = !this.planForm.includedItems.length ? 'Select at least one menu item.'
      : this.planForm.includedItems.some(item => !Number.isInteger(item.dailyQuantity) || item.dailyQuantity < 1 || item.dailyQuantity > 20
        || !item.servingDays?.length) ? 'Choose a quantity from 1 to 20 and serving days for every item.' : '';
    return !this.formError;
  }

  setPricingMode(mode: 'fixed' | 'per_day'): void {
    const price = this.basePrice;
    this.planForm.pricingMode = mode;
    this.planForm.priceInput = mode === 'per_day' ? price / this.planForm.durationDays : price;
  }

  toggleFeature(feature: string, enabled: boolean): void {
    this.planForm.benefits = enabled ? [...new Set([...this.planForm.benefits, feature])]
      : this.planForm.benefits.filter(benefit => benefit !== feature);
  }
  addBenefit(): void {
    const benefit = this.benefitInput.trim();
    if (benefit) this.toggleFeature(benefit, true);
    this.benefitInput = '';
  }
  get customBenefits(): string[] { return this.planForm.benefits.filter(benefit => !this.features.includes(benefit)); }

  get categories(): { name: string; count: number }[] {
    const counts = new Map<string, number>();
    for (const item of this.menuItems) {
      const name = this.categoryOf(item);
      counts.set(name, (counts.get(name) || 0) + 1);
    }
    return Array.from(counts, ([name, count]) => ({ name, count })).sort((a, b) => a.name.localeCompare(b.name));
  }
  categoryOf(item: MenuItem): string { return item.categoryName || item.category || 'Uncategorized'; }
  get filteredMenu(): MenuItem[] {
    const query = this.menuSearch.trim().toLowerCase();
    return this.menuItems.filter(item => (!this.availableOnly || item.isAvailable !== false)
      && (!this.menuCategory || this.categoryOf(item) === this.menuCategory)
      && (!query || `${item.name} ${this.categoryOf(item)}`.toLowerCase().includes(query)));
  }
  isSelected(item: MenuItem): boolean { return this.planForm.includedItems.some(selected => selected.menuItemId === item.id); }
  toggleMenuItem(item: MenuItem): void {
    if (this.isSelected(item)) {
      this.planForm.includedItems = this.planForm.includedItems.filter(selected => selected.menuItemId !== item.id);
    } else {
      this.planForm.includedItems.push({
        menuItemId: item.id, menuItemName: item.name, dailyQuantity: 1, unitPrice: item.onlinePrice,
        categoryName: this.categoryOf(item), imageUrl: item.imageThumbnailUrl || item.imageUrl,
        isVeg: item.dietaryType === 'veg', servingDays: ['Everyday']
      });
    }
  }
  removeItem(item: SubscriptionItem): void {
    this.planForm.includedItems = this.planForm.includedItems.filter(selected => selected !== item);
  }
  changeQuantity(item: SubscriptionItem, delta: number): void { item.dailyQuantity = Math.max(1, Math.min(20, item.dailyQuantity + delta)); }
  servesOn(item: SubscriptionItem, day: string): boolean {
    return !item.servingDays || item.servingDays.includes('Everyday') || item.servingDays.includes(day);
  }
  toggleServingDay(item: SubscriptionItem, day: string): void {
    const days = this.weekdays.filter(candidate => this.servesOn(item, candidate));
    const next = days.includes(day) ? days.filter(candidate => candidate !== day) : [...days, day];
    item.servingDays = next.length === 7 ? ['Everyday'] : this.weekdays.filter(candidate => next.includes(candidate));
  }
  servingLabel(item: SubscriptionItem): string {
    return !item.servingDays || item.servingDays.includes('Everyday') ? 'Every Day' : item.servingDays.join(', ') || 'Choose days';
  }
  mealsOn(day: string): SubscriptionItem[] { return this.planForm.includedItems.filter(item => this.servesOn(item, day)); }
  imageFor(item: SubscriptionItem): string | undefined {
    const live = this.menuItems.find(menu => menu.id === item.menuItemId);
    return live?.imageThumbnailUrl || live?.imageUrl || item.imageUrl;
  }
  planImage(plan: SubscriptionPlan): string | undefined {
    return plan.imageUrl || (plan.includedItems?.[0] ? this.imageFor(plan.includedItems[0]) : undefined);
  }
  private cloneItems(items: SubscriptionItem[]): SubscriptionItem[] {
    return items.map(item => ({ ...item, servingDays: [...(item.servingDays || ['Everyday'])] }));
  }

  get missingCostCount(): number {
    return this.planForm.includedItems.filter(item => this.recordedCost(item) === null).length;
  }
  private recordedCost(item: SubscriptionItem): number | null {
    const cost = this.menuItems.find(menu => menu.id === item.menuItemId)?.makingPrice;
    return typeof cost === 'number' && Number.isFinite(cost) && cost >= 0 ? cost : null;
  }
  get estimatedFoodCost(): number | null {
    if (!this.planForm.includedItems.length) return null;
    const start = Date.parse(`${getIstDateString()}T00:00:00Z`);
    let cost = 0;
    for (const item of this.planForm.includedItems) {
      const makingPrice = this.recordedCost(item);
      if (makingPrice === null) return null;
      for (let day = 0; day < this.planForm.durationDays; day++) {
        const weekday = this.weekdays[(new Date(start + day * 86400000).getUTCDay() + 6) % 7];
        if (this.servesOn(item, weekday)) cost += makingPrice * item.dailyQuantity;
      }
    }
    return this.round(cost);
  }
  get grossMargin(): number | null { const cost = this.estimatedFoodCost; return cost === null ? null : this.round(this.sellingPrice - cost); }
  get marginPercent(): number | null { return this.grossMargin === null || !this.sellingPrice ? null : this.grossMargin / this.sellingPrice * 100; }

  saveMenuSet(): void {
    if (this.savingSet) return;
    if (!this.setName.trim()) { this.uiStore.error('Enter a name for the saved set.'); return; }
    if (!this.validateItems()) return;
    this.savingSet = true;
    this.actions.add(this.subscriptionService.saveMenuSet(this.setName.trim(), this.cloneItems(this.planForm.includedItems)).subscribe({
      next: () => { this.savingSet = false; this.setName = ''; this.loadMenuSets(); this.uiStore.success('Menu set saved'); },
      error: () => { this.savingSet = false; this.uiStore.error('Failed to save menu set'); }
    }));
  }
  applyMenuSet(set: SubscriptionMenuSet): void {
    if (this.planForm.includedItems.length && !confirm('Replace the current menu selection with this saved set?')) return;
    this.planForm.includedItems = this.cloneItems(set.items);
    this.formError = '';
  }
  deleteMenuSet(set: SubscriptionMenuSet): void {
    if (!set.id || !confirm(`Delete saved set "${set.name}"?`)) return;
    this.actions.add(this.subscriptionService.deleteMenuSet(set.id).subscribe({
      next: () => this.loadMenuSets(),
      error: () => this.uiStore.error('Failed to delete menu set')
    }));
  }

  savePlan(draft = false): void {
    if (this.saving || !this.validateDetails() || !this.validateItems()) return;
    const { priceInput, ...form } = this.planForm;
    const payload: Partial<SubscriptionPlan> = {
      ...form, name: form.name.trim(), description: form.description.trim(), price: this.basePrice,
      assignedUserIds: form.isPrivate ? [...form.assignedUserIds] : [],
      isDraft: draft, isActive: !draft && form.isActive, includedItems: this.cloneItems(form.includedItems)
    };
    this.saving = true;
    const request = this.currentPlan?.id ? this.subscriptionService.updatePlan(this.currentPlan.id, payload)
      : this.subscriptionService.createPlan(payload);
    this.actions.add(request.subscribe({
      next: () => { this.saving = false; this.closeModal(); this.reload(); this.uiStore.success(draft ? 'Draft saved' : 'Plan saved'); },
      error: error => { this.saving = false; this.uiStore.error(error?.error?.error || 'Failed to save plan'); }
    }));
  }
  toggleActive(plan: SubscriptionPlan): void {
    if (!plan.id) return;
    this.actions.add(this.subscriptionService.updatePlan(plan.id, { ...plan, isActive: !plan.isActive, isDraft: false }).subscribe({
      next: () => this.reload(),
      error: () => this.uiStore.error('Failed to update plan status')
    }));
  }
  deletePlan(plan: SubscriptionPlan): void {
    if (!plan.id || !confirm(`Delete "${plan.name}"? This cannot be undone.`)) return;
    this.actions.add(this.subscriptionService.deletePlan(plan.id).subscribe({
      next: () => { this.reload(); this.uiStore.success('Plan deleted'); },
      error: error => this.uiStore.error(error?.error?.error || 'Failed to delete plan')
    }));
  }
  trackById(_: number, item: { id?: string | null }): string { return item.id || ''; }
}
