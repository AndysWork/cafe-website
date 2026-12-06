import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { MySubscriptionDashboardComponent } from './my-subscription-dashboard.component';
import { CustomerSubscription, SubscriptionMealDashboard, SubscriptionService } from '../../services/subscription.service';
import { UIStore } from '../../store/ui.store';

describe('My subscription dashboard', () => {
  let fixture: ComponentFixture<MySubscriptionDashboardComponent>;
  let component: MySubscriptionDashboardComponent;
  let api: jasmine.SpyObj<SubscriptionService>;
  let ui: jasmine.SpyObj<UIStore>;
  let dashboard: SubscriptionMealDashboard;
  const mealA = { menuItemId: 'a', menuItemName: 'Lemon Chicken Salad Bowl', dailyQuantity: 2, servingDays: ['Mon', 'Tue', 'Wed'] };
  const mealB = { menuItemId: 'b', menuItemName: 'Fresh Vegetable Bowl', dailyQuantity: 1, servingDays: ['Thu', 'Fri', 'Sat', 'Sun'], isVeg: true };
  const subscription: CustomerSubscription = {
    id: 'sub', userId: 'user', planName: 'Healthy Protein Pack', amountPaid: 2000, durationDays: 30,
    startDate: '2026-11-30', endDate: '2026-12-30', status: 'active', paymentStatus: 'paid',
    pausesRemaining: 2, pauseLimit: 2, maxPauseDays: 7, items: [mealA, mealB]
  };
  beforeEach(async () => {
    dashboard = {
      today: '2026-12-01', weekStart: '2026-11-30', nextWeekStart: '2026-12-07', swapsRemaining: 1, weeklyRating: null, revision: 1,
      meals: [
        { date: '2026-11-30', items: [mealA], deliveredAtUtc: '2026-11-30T08:00:00Z', feedbackTags: [], nutrition: { calories: 300, proteinGrams: 25, carbohydratesGrams: 20, fatGrams: 9, fibreGrams: null } },
        { date: '2026-12-01', items: [mealA], feedbackTags: [], nutrition: { calories: 600, proteinGrams: 50, carbohydratesGrams: 40, fatGrams: 18, fibreGrams: null } },
        { date: '2026-12-02', items: [mealA], feedbackTags: [] },
        { date: '2026-12-07', items: [mealA], feedbackTags: [] },
        { date: '2026-12-10', items: [mealB], feedbackTags: [] }
      ]
    };
    api = jasmine.createSpyObj<SubscriptionService>('SubscriptionService', ['getMealDashboard', 'swapMeal', 'customizeWeek', 'saveMealFeedback', 'rateWeek', 'rescheduleDelivery']);
    api.getMealDashboard.and.returnValue(of(dashboard));
    api.swapMeal.and.returnValue(of({ ...dashboard, swapsRemaining: 0 }));
    api.customizeWeek.and.returnValue(of(dashboard));
    api.saveMealFeedback.and.returnValue(of(dashboard));
    api.rateWeek.and.returnValue(of({ ...dashboard, weeklyRating: 4 }));
    api.rescheduleDelivery.and.returnValue(of(dashboard));
    ui = jasmine.createSpyObj<UIStore>('UIStore', ['success', 'error']);
    await TestBed.configureTestingModule({
      imports: [MySubscriptionDashboardComponent],
      providers: [{ provide: SubscriptionService, useValue: api }, { provide: UIStore, useValue: ui }]
    }).compileComponents();
    fixture = TestBed.createComponent(MySubscriptionDashboardComponent);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('subscription', subscription);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  });
  afterEach(() => fixture.destroy());

  it('displays the inclusive last subscription day across durations and calendar boundaries', () => {
    const root: HTMLElement = fixture.nativeElement;
    for (const [startDate, endDate, durationDays, expected] of [
      ['2026-12-01', '2026-12-08T23:30:00Z', 7, '07 Dec 2026'],
      ['2026-12-01', '2026-12-15T10:00:00', 14, '14 Dec 2026'],
      ['2026-12-01', '2026-12-31', 30, '30 Dec 2026'],
      ['2026-12-25', '2027-01-01', 7, '31 Dec 2026'],
      ['2028-02-23', '2028-03-01T00:00:00+05:30', 7, '29 Feb 2028']
    ] as const) {
      fixture.componentRef.setInput('subscription', { ...subscription, startDate, endDate, durationDays });
      fixture.detectChanges();
      expect(root.querySelector('.plan-dates')?.textContent).toContain(`Last subscription day: ${expected}`);
    }
  });

  it('uses real delivered baskets for completion and nutrition, never elapsed days or sample values', () => {
    const root: HTMLElement = fixture.nativeElement;
    expect(api.getMealDashboard).toHaveBeenCalledOnceWith('sub');
    expect(root.querySelector('h1')?.textContent).toBe('My Subscription');
    expect(root.querySelector('[role=progressbar]')?.getAttribute('aria-valuenow')).toBe('20');
    expect(root.querySelector('.progress-stats')?.textContent).toContain('300');
    expect(root.querySelector('.progress-stats')?.textContent).toContain('25 g');
    expect(root.querySelectorAll('.meal-card').length).toBe(1);
    expect(root.querySelector('.nutrition-card')?.textContent).toContain('600');
    expect(root.querySelector('.nutrition-card')?.textContent).toContain('—');
    expect(root.querySelector('.meal-date')?.textContent).toContain('Awaiting delivery confirmation');
    expect(root.textContent).not.toContain('364');
  });

  it('switches schedule views and limits history to staff-confirmed deliveries', () => {
    component.tab = 'upcoming';
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('.meal-card').length).toBe(3);
    component.tab = 'history';
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('.meal-card').length).toBe(1);
    expect(fixture.nativeElement.querySelector('.meal-date').textContent).toContain('Delivery confirmed');
    component.dashboard!.meals[0].nutrition = null;
    expect(component.totalNutrient('calories')).toBeNull();
  });

  it('persists swaps from the purchased basket and updates the returned weekly allowance', () => {
    component.openSwap();
    expect(component.swapChoices.map(item => item.menuItemId)).toEqual(['b']);
    component.swapTo = 'b';
    component.swapMeal();
    expect(api.swapMeal).toHaveBeenCalledOnceWith('sub', '2026-12-01', 'a', 'b');
    expect(component.dashboard?.swapsRemaining).toBe(0);
    fixture.detectChanges();
    const button: HTMLButtonElement = [...fixture.nativeElement.querySelectorAll('.quick-actions button') as NodeListOf<HTMLButtonElement>].find(button => button.textContent?.includes('Swap Meal'))!;
    expect(button.disabled).toBeTrue();
  });

  it('saves next-week selections and retains the draft on validation failure', () => {
    component.openCustomization();
    expect(component.weekDraft.map(day => day.date)).toEqual(['2026-12-07', '2026-12-10']);
    component.weekDraft[0].menuItemIds = ['b'];
    component.weekDraft[1].menuItemIds = ['a'];
    api.customizeWeek.and.returnValue(throwError(() => ({ error: { error: 'Keep weekly quantities unchanged.' } })));
    component.saveWeek();
    expect(api.customizeWeek).toHaveBeenCalledWith('sub', [
      { date: '2026-12-07', menuItemIds: ['b'] }, { date: '2026-12-10', menuItemIds: ['a'] }
    ]);
    expect(component.panel).toBe('customize');
    expect(component.saving).toBeFalse();
    expect(ui.error).toHaveBeenCalledWith('Keep weekly quantities unchanged.');
    expect(dashboard.meals[3].items[0].menuItemId).toBe('a');
  });

  it('saves actual meal feedback and weekly ratings, with feedback locked before delivery', () => {
    expect(component.feedbackDate).toBe('');
    const root: HTMLElement = fixture.nativeElement;
    expect(root.querySelector<HTMLButtonElement>('.feedback-submit')!.disabled).toBeTrue();
    component.selectFeedback('2026-11-30');
    component.feedbackRating = 5;
    component.toggleTag('Fresh');
    component.feedbackComment = 'Really enjoyed it';
    component.saveFeedback();
    expect(api.saveMealFeedback).toHaveBeenCalledOnceWith('sub', '2026-11-30', 5, ['Fresh'], 'Really enjoyed it');
    component.weeklyRating = 4;
    component.saveRating();
    expect(api.rateWeek).toHaveBeenCalledOnceWith('sub', '2026-11-30', 4);
    expect(component.dashboard?.weeklyRating).toBe(4);
  });

  it('offers retry on failed reads without retaining stale nutrition', () => {
    api.getMealDashboard.and.returnValue(throwError(() => ({ error: { error: 'Unable to load meals.' } })));
    component.load();
    fixture.detectChanges();
    expect(component.dashboard).toBeNull();
    expect(fixture.nativeElement.querySelector('[role=alert]').textContent).toContain('Retry');
    expect(fixture.nativeElement.querySelector('.progress-stats')).toBeNull();
  });

  function enableRescheduling(): void {
    component.subscription = { ...subscription, deliveryTimeSlot: '3.00 PM to 4.30 PM (Pre Workout Punch)' };
    dashboard.deliveryRescheduling = {
      currentTimeSlot: component.subscription.deliveryTimeSlot!,
      cutoffAt: '2026-12-01T13:00:00+05:30', unavailableReason: null,
      availableSlots: [
        { timeSlot: '12:30 PM - 2:00 PM (Lunch)', startsAt: '2026-12-01T12:30:00+05:30' },
        { timeSlot: '4:30 PM - 6:00 PM (Evening Snacks)', startsAt: '2026-12-01T16:30:00+05:30' },
        { timeSlot: '7:30 PM - 9:00 PM (Dinner)', startsAt: '2026-12-01T19:30:00+05:30' }
      ]
    };
  }

  it('reschedules today using the displayed revision and updates only the returned day', () => {
    jasmine.clock().install();
    try {
      jasmine.clock().mockDate(new Date('2026-12-01T12:00:00+05:30'));
      enableRescheduling();
      fixture.detectChanges();
      const root: HTMLElement = fixture.nativeElement;
      expect(root.querySelector<HTMLButtonElement>('.reschedule-delivery-button')!.disabled).toBeFalse();
      component.openRescheduling();
      component.deliverySlot = '7:30 PM - 9:00 PM (Dinner)';
      api.rescheduleDelivery.and.returnValue(of({
        ...dashboard, revision: 2,
        meals: dashboard.meals.map(day => day.date === dashboard.today ? { ...day, deliveryTimeSlot: component.deliverySlot } : day),
        deliveryRescheduling: { ...dashboard.deliveryRescheduling!, currentTimeSlot: component.deliverySlot, cutoffAt: '2026-12-01T17:30:00+05:30' }
      }));
      component.rescheduleDelivery();
      expect(api.rescheduleDelivery).toHaveBeenCalledOnceWith('sub', '2026-12-01', '7:30 PM - 9:00 PM (Dinner)', 1);
      expect(component.panel).toBeNull();
      expect(component.dashboard?.revision).toBe(2);
      fixture.detectChanges();
      expect(root.querySelector('.delivery-window')?.textContent).toContain('Dinner');
      component.tab = 'upcoming';
      fixture.detectChanges();
      expect(root.querySelector('.delivery-window')?.textContent).toContain('Pre Workout Punch');
    } finally { jasmine.clock().uninstall(); }
  });

  it('enforces the current cutoff including its exact boundary and filters windows that have started', () => {
    jasmine.clock().install();
    try {
      enableRescheduling();
      jasmine.clock().mockDate(new Date('2026-12-01T13:00:00+05:30'));
      expect(component.canRescheduleDelivery).toBeTrue();
      expect(component.deliverySlots.map(slot => slot.timeSlot)).not.toContain('12:30 PM - 2:00 PM (Lunch)');
      component.deliverySlot = '12:30 PM - 2:00 PM (Lunch)';
      component.rescheduleDelivery();
      expect(api.rescheduleDelivery).not.toHaveBeenCalled();
      jasmine.clock().mockDate(new Date('2026-12-01T13:00:00.001+05:30'));
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.reschedule-delivery-button').disabled).toBeTrue();
      component.deliverySlot = '7:30 PM - 9:00 PM (Dinner)';
      component.rescheduleDelivery();
      expect(api.rescheduleDelivery).not.toHaveBeenCalled();
    } finally { jasmine.clock().uninstall(); }
  });

  it('disables rescheduling for unavailable or paused deliveries and keeps the draft on server conflict', () => {
    jasmine.clock().install();
    try {
      jasmine.clock().mockDate(new Date('2026-12-01T12:00:00+05:30'));
      enableRescheduling();
      component.openRescheduling();
      component.deliverySlot = '7:30 PM - 9:00 PM (Dinner)';
      api.rescheduleDelivery.and.returnValue(throwError(() => ({ error: { error: 'This subscription changed. Refresh and try again.' } })));
      component.rescheduleDelivery();
      expect(component.panel).toBe('reschedule');
      expect(component.deliverySlot).toContain('Dinner');
      expect(component.dashboard?.revision).toBe(1);
      expect(component.saving).toBeFalse();
      expect(ui.success).not.toHaveBeenCalled();
      expect(ui.error).toHaveBeenCalledWith('This subscription changed. Refresh and try again.');
      component.subscription = { ...component.subscription, status: 'paused' };
      expect(component.canRescheduleDelivery).toBeFalse();
      component.subscription = { ...component.subscription, status: 'active' };
      dashboard.deliveryRescheduling!.unavailableReason = "Today's delivery has already been confirmed.";
      fixture.detectChanges();
      expect(component.canRescheduleDelivery).toBeFalse();
      expect(fixture.nativeElement.querySelector('.reschedule-delivery-button').disabled).toBeTrue();
    } finally { jasmine.clock().uninstall(); }
  });

  it('keeps cards, action buttons and rating controls within narrow and wide dashboard panels', () => {
    enableRescheduling();
    component.panel = 'reschedule';
    for (const width of [320, 458, 960]) {
      const host: HTMLElement = fixture.nativeElement;
      host.style.width = `${width}px`;
      fixture.detectChanges();
      const root = host.querySelector<HTMLElement>('.my-dashboard')!;
      expect(root.scrollWidth).withContext(`dashboard at ${width}px`).toBeLessThanOrEqual(root.clientWidth + 1);
      for (const card of Array.from(root.querySelectorAll<HTMLElement>('.glass-card, .quick-actions, .mood-options, .star-options'))) {
        expect(card.scrollWidth).withContext(`${card.className} at ${width}px`).toBeLessThanOrEqual(card.clientWidth + 1);
      }
    }
  });
});
