import { Component, EventEmitter, Input, OnChanges, OnDestroy, Output, SimpleChanges, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Observable, Subscription } from 'rxjs';
import {
  CustomerSubscription, SubscriptionItem, SubscriptionMealDashboard, SubscriptionMealDay,
  SubscriptionMealNutrition, SubscriptionDeliverySlot, SubscriptionPlan, SubscriptionService, formatSubscriptionLastDay
} from '../../services/subscription.service';
import { MenuItem } from '../../services/menu.service';
import { UIStore } from '../../store/ui.store';

@Component({
  selector: 'app-my-subscription-dashboard',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './my-subscription-dashboard.component.html',
  styleUrls: ['./my-subscription-dashboard.component.scss']
})
export class MySubscriptionDashboardComponent implements OnChanges, OnDestroy {
  readonly formatSubscriptionLastDay = formatSubscriptionLastDay;
  @Input({ required: true }) subscription!: CustomerSubscription;
  @Input() plans: SubscriptionPlan[] = [];
  @Input() menuItems: MenuItem[] = [];
  @Input() processing = false;
  @Input() pauseDays = 1;
  @Output() pauseDaysChange = new EventEmitter<number>();
  @Output() pause = new EventEmitter<void>();
  @Output() resume = new EventEmitter<void>();
  @Output() cancel = new EventEmitter<void>();
  private api = inject(SubscriptionService);
  private ui = inject(UIStore);
  private read?: Subscription;
  private action?: Subscription;
  dashboard: SubscriptionMealDashboard | null = null;
  loading = false;
  error = '';
  saving = false;
  tab: 'today' | 'upcoming' | 'history' = 'today';
  panel: 'pause' | 'details' | 'swap' | 'customize' | 'reschedule' | null = null;
  deliverySlot = '';
  swapDate = '';
  swapFrom = '';
  swapTo = '';
  weekDraft: { date: string; menuItemIds: string[] }[] = [];
  feedbackDate = '';
  feedbackRating = 0;
  feedbackTags: string[] = [];
  feedbackComment = '';
  weeklyRating = 0;
  readonly ratings = [
    { value: 5, emoji: '😍', label: 'Loved it' }, { value: 4, emoji: '😊', label: 'Good' },
    { value: 3, emoji: '😐', label: 'Okay' }, { value: 2, emoji: '🙁', label: 'Not great' },
    { value: 1, emoji: '😣', label: "Didn't like" }
  ];
  readonly tags = ['Tasty', 'Well-portioned', 'Fresh', 'Healthy', 'Satisfying', 'Light'];
  readonly stars = [1, 2, 3, 4, 5];
  readonly nutrients: { key: keyof SubscriptionMealNutrition; label: string; unit: string; icon: string }[] = [
    { key: 'calories', label: 'Calories', unit: 'kcal', icon: '🔥' },
    { key: 'proteinGrams', label: 'Protein', unit: 'g', icon: '↔' },
    { key: 'carbohydratesGrams', label: 'Carbs', unit: 'g', icon: '♧' },
    { key: 'fatGrams', label: 'Fat', unit: 'g', icon: '◉' },
    { key: 'fibreGrams', label: 'Fibre', unit: 'g', icon: '❧' }
  ];

  trackSlot(index: number): number { return index; }
  ngOnChanges(changes: SimpleChanges): void {
    if (changes['subscription']) { this.panel = null; this.load(); }
  }
  ngOnDestroy(): void { this.read?.unsubscribe(); this.action?.unsubscribe(); }
  load(): void {
    this.read?.unsubscribe();
    this.action?.unsubscribe();
    this.saving = false;
    this.dashboard = null;
    this.error = '';
    if (!this.subscription.id) { this.error = 'This subscription has no identifier. Please refresh.'; return; }
    this.loading = true;
    this.read = this.api.getMealDashboard(this.subscription.id).subscribe({
      next: dashboard => { this.apply(dashboard); this.loading = false; },
      error: error => { this.loading = false; this.error = error?.error?.error || 'Meal details are unavailable. Please retry.'; this.ui.error(this.error); }
    });
  }
  private apply(dashboard: SubscriptionMealDashboard): void {
    this.dashboard = dashboard;
    this.weeklyRating = dashboard.weeklyRating || 0;
    const feedback = dashboard.meals.find(day => day.date === this.feedbackDate && day.deliveredAtUtc)
      || dashboard.meals.find(day => day.date === dashboard.today && day.deliveredAtUtc);
    this.selectFeedback(feedback?.date || '');
  }
  private save(request: Observable<SubscriptionMealDashboard>, message: string): void {
    if (this.saving) return;
    this.saving = true;
    this.action = request.subscribe({
      next: dashboard => { this.apply(dashboard); this.saving = false; this.panel = null; this.ui.success(message); },
      error: error => { this.saving = false; this.ui.error(error?.error?.error || 'Unable to save. Refresh and retry.'); }
    });
  }
  get choices(): SubscriptionItem[] { return this.subscription.items || []; }
  get delivered(): SubscriptionMealDay[] { return this.dashboard?.meals.filter(day => !!day.deliveredAtUtc) || []; }
  get visibleMeals(): SubscriptionMealDay[] {
    const dashboard = this.dashboard;
    if (!dashboard) return [];
    return dashboard.meals.filter(day => this.tab === 'today' ? day.date === dashboard.today
      : this.tab === 'upcoming' ? day.date > dashboard.today : !!day.deliveredAtUtc && day.date <= dashboard.today);
  }
  get progress(): number { return this.dashboard?.meals.length ? Math.round(this.delivered.length / this.dashboard.meals.length * 100) : 0; }
  get canChange(): boolean { return this.subscription.status === 'active' && !this.processing && !this.saving; }
  get deliverySlots(): SubscriptionDeliverySlot[] {
    return this.dashboard?.deliveryRescheduling?.availableSlots.filter(slot => Date.parse(slot.startsAt) > Date.now()) || [];
  }
  get deliveryReschedulingReason(): string {
    const delivery = this.dashboard?.deliveryRescheduling;
    if (!delivery) return 'Refresh to check available delivery windows.';
    if (delivery.unavailableReason) return delivery.unavailableReason;
    if (!delivery.cutoffAt || Date.now() > Date.parse(delivery.cutoffAt))
      return 'Rescheduling closes two hours before the currently scheduled delivery window starts.';
    return this.deliverySlots.length ? '' : 'No other delivery windows are available later today.';
  }
  get canRescheduleDelivery(): boolean { return this.canChange && !this.deliveryReschedulingReason; }
  openRescheduling(): void {
    if (!this.canRescheduleDelivery) { this.ui.error(this.deliveryReschedulingReason || 'Delivery changes are currently unavailable.'); return; }
    this.deliverySlot = '';
    this.panel = 'reschedule';
  }
  rescheduleDelivery(): void {
    const dashboard = this.dashboard;
    if (!this.subscription.id || !dashboard || !this.canRescheduleDelivery
      || !this.deliverySlots.some(slot => slot.timeSlot === this.deliverySlot)) {
      this.ui.error(this.deliveryReschedulingReason || 'Select an available delivery window for today.');
      return;
    }
    this.save(this.api.rescheduleDelivery(this.subscription.id, dashboard.today, this.deliverySlot, dashboard.revision),
      "Today's delivery time updated. Admin alerts have been saved and email notifications queued.");
  }
  get pauseOptions(): number[] { return Array.from({ length: this.subscription.maxPauseDays || 0 }, (_, i) => i + 1); }
  get heroImage(): string | undefined {
    return this.plans.find(plan => plan.id === this.subscription.planId)?.imageUrl || this.choices.map(item => this.image(item)).find(Boolean);
  }
  image(item: SubscriptionItem): string | undefined {
    const menu = this.menuItems.find(menu => menu.id === item.menuItemId);
    return item.imageUrl || menu?.imageThumbnailUrl || menu?.imageUrl;
  }
  description(item: SubscriptionItem): string { return this.menuItems.find(menu => menu.id === item.menuItemId)?.description || ''; }
  dateLabel(date: string): string {
    return new Date(`${date}T00:00:00+05:30`).toLocaleDateString('en-IN', { timeZone: 'Asia/Kolkata', weekday: 'short', day: 'numeric', month: 'short' });
  }
  isThisWeek(date: string): boolean {
    return !!this.dashboard && date >= this.dashboard.weekStart && date < this.dashboard.nextWeekStart;
  }
  get swapDays(): SubscriptionMealDay[] {
    return this.dashboard?.meals.filter(day => day.date >= this.dashboard!.today && this.isThisWeek(day.date) && !day.deliveredAtUtc) || [];
  }
  get swapItems(): SubscriptionItem[] { return this.dashboard?.meals.find(day => day.date === this.swapDate)?.items || []; }
  get swapChoices(): SubscriptionItem[] { return this.choices.filter(item => !this.swapItems.some(scheduled => scheduled.menuItemId === item.menuItemId)); }
  openSwap(): void {
    this.swapDate = this.swapDays[0]?.date || '';
    this.swapDateChanged();
    this.panel = 'swap';
  }
  swapDateChanged(): void { this.swapFrom = this.swapItems[0]?.menuItemId || ''; this.swapTo = ''; }
  swapMeal(): void {
    if (!this.subscription.id || !this.swapFrom || !this.swapTo) { this.ui.error('Select a scheduled meal and its replacement.'); return; }
    this.save(this.api.swapMeal(this.subscription.id, this.swapDate, this.swapFrom, this.swapTo), 'Meal swapped.');
  }
  openCustomization(): void {
    this.weekDraft = this.dashboard?.meals.filter(day => day.date >= this.dashboard!.nextWeekStart
      && Date.parse(day.date) < Date.parse(this.dashboard!.nextWeekStart) + 7 * 86400000)
      .map(day => ({ date: day.date, menuItemIds: day.items.map(item => item.menuItemId) })) || [];
    this.panel = 'customize';
  }
  saveWeek(): void {
    if (!this.subscription.id) return;
    this.save(this.api.customizeWeek(this.subscription.id, this.weekDraft), 'Next week updated.');
  }
  selectFeedback(date: string): void {
    this.feedbackDate = date;
    const day = this.dashboard?.meals.find(day => day.date === date && day.deliveredAtUtc);
    this.feedbackRating = day?.rating || 0;
    this.feedbackTags = [...(day?.feedbackTags || [])];
    this.feedbackComment = day?.feedback || '';
  }
  toggleTag(tag: string): void { this.feedbackTags = this.feedbackTags.includes(tag) ? this.feedbackTags.filter(value => value !== tag) : [...this.feedbackTags, tag]; }
  saveFeedback(): void {
    if (!this.subscription.id || !this.feedbackDate || !this.feedbackRating) { this.ui.error('Select a delivered meal and rating first.'); return; }
    this.save(this.api.saveMealFeedback(this.subscription.id, this.feedbackDate, this.feedbackRating, this.feedbackTags, this.feedbackComment), 'Thanks for your meal feedback!');
  }
  get hasWeeklyDelivery(): boolean { return this.delivered.some(day => this.isThisWeek(day.date)); }
  saveRating(): void {
    if (!this.subscription.id || !this.dashboard || !this.weeklyRating) return;
    this.save(this.api.rateWeek(this.subscription.id, this.dashboard.weekStart, this.weeklyRating), 'Weekly rating saved.');
  }
  totalNutrient(key: keyof SubscriptionMealNutrition): number | null {
    return this.delivered.every(day => day.nutrition?.[key] != null)
      ? this.delivered.reduce((total, day) => total + day.nutrition![key]!, 0) : null;
  }
}
