import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { EMPTY, of, throwError } from 'rxjs';
import { AdminAnalyticsComponent } from './admin-analytics.component';
import { ExpenseAnalytics, ExpenseService } from '../../services/expense.service';
import { OperationalExpense, OperationalExpenseService } from '../../services/operational-expense.service';
import { OutletService } from '../../services/outlet.service';
import { PlatformCharge, PlatformChargeService } from '../../services/platform-charge.service';
import { SalesService } from '../../services/sales.service';

describe('business analytics', () => {
  let component: AdminAnalyticsComponent;
  let fixture: ComponentFixture<AdminAnalyticsComponent>;
  let expenseService: jasmine.SpyObj<ExpenseService>;
  let operationalService: jasmine.SpyObj<OperationalExpenseService>;
  let platformChargeService: jasmine.SpyObj<PlatformChargeService>;
  let salesService: jasmine.SpyObj<SalesService>;
  const cost: OperationalExpense = {
    id: 'one', month: 2, year: 2026, totalOperationalCost: 280,
    costInputs: [{ key: 'rent', label: 'Rent', expectedValue: 32000, actualValue: 280 }],
    recordedBy: '', createdAt: '', updatedAt: '', transactionType: 'Cash'
  };
  const charges: PlatformCharge[] = [
    { platform: 'Zomato', month: 2, year: 2026, charges: 28, recordedBy: '', createdAt: new Date(), updatedAt: new Date() },
    { platform: 'Swiggy', month: 2, year: 2026, charges: 56, recordedBy: '', createdAt: new Date(), updatedAt: new Date() }
  ];
  const sales = [
    { platform: 'Zomato', payout: 100, billSubTotal: 150, orderAt: '2026-02-10T12:00:00', orderedItems: [] },
    { platform: 'Swiggy', payout: 200, billSubTotal: 250, orderAt: '2026-02-11T12:00:00', orderedItems: [] },
    { platform: 'Web Sales', payout: 300, billSubTotal: 300, orderAt: '2026-02-12T12:00:00', orderedItems: [] }
  ];

  beforeEach(() => {
    expenseService = jasmine.createSpyObj('ExpenseService', ['getExpenseAnalytics', 'getAllExpensesByDateRange']);
    salesService = jasmine.createSpyObj('SalesService', ['getAllSalesByDateRange']);
    operationalService = jasmine.createSpyObj('OperationalExpenseService', ['getAllOperationalExpenses']);
    platformChargeService = jasmine.createSpyObj('PlatformChargeService', ['getAllPlatformCharges']);
    platformChargeService.getAllPlatformCharges.and.returnValue(of(charges));
    TestBed.configureTestingModule({
      imports: [AdminAnalyticsComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: ExpenseService, useValue: expenseService },
        { provide: SalesService, useValue: salesService },
        { provide: OperationalExpenseService, useValue: operationalService },
        { provide: PlatformChargeService, useValue: platformChargeService },
        { provide: OutletService, useValue: { selectedOutlet$: EMPTY, getSelectedOutlet: () => null, getAllOutlets: () => of([]) } }
      ]
    });
    fixture = TestBed.createComponent(AdminAnalyticsComponent);
    component = fixture.componentInstance;
    component.dateRange = { startDate: '2026-02-10', endDate: '2026-02-16' };
  });

  it('shows prorated actual operational costs alongside recorded expenses', () => {
    const data: ExpenseAnalytics = {
      summary: { totalExpenses: 50, expenseCount: 1, averageExpense: 50, dailyAverage: 0,
        growthRate: 0, dateRange: component.dateRange, source: 'All' },
      topExpenseTypes: [], paymentMethodBreakdown: [], sourceBreakdown: [], weeklyTrend: [],
      monthlyComparison: [], peakExpenseDays: [], expenseTypesTrend: []
    };
    expenseService.getExpenseAnalytics.and.returnValue(of(data));
    operationalService.getAllOperationalExpenses.and.returnValue(of([cost]));
    component.loadExpenseAnalytics();
    expect(component.operationalCostBreakdown).toEqual([{ label: 'Rent', total: 70 }]);
    expect(component.expenseAnalytics?.summary.totalExpenses).toBe(120);
    expect(component.expenseAnalytics?.summary.dailyAverage).toBeCloseTo(120 / 7);
    component.selectedAnalyticsTab = 'expenses';
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Operational Costs (Prorated)');
    expect(fixture.nativeElement.textContent).toContain('Rent');
    expect(fixture.nativeElement.textContent).toContain('₹70.00');
    component.switchExpenseSource('Online');
    expect(component.operationalCostTotal).toBe(0);
    expect(operationalService.getAllOperationalExpenses).toHaveBeenCalledTimes(1);
  });

  it('does not display incomplete expense totals if operational costs fail', () => {
    expenseService.getExpenseAnalytics.and.returnValue(of({} as ExpenseAnalytics));
    operationalService.getAllOperationalExpenses.and.returnValue(throwError(() => new Error('unavailable')));
    spyOn(console, 'error');
    component.loadExpenseAnalytics();
    expect(component.expenseError).toBeTrue();
    expect(component.expenseAnalytics).toBeNull();
  });

  it('includes each platform payout and deducts prorated charges only once in earnings', () => {
    component.calculateEarningsInsights([], [{ amount: 50 }], [], sales, [], [], [],
      [cost], charges, { startDate: '2026-01-10', endDate: '2026-01-16' });
    expect(component.earningsData.zomatoIncome).toBe(100);
    expect(component.earningsData.swiggyIncome).toBe(200);
    expect(component.earningsData.webSalesIncome).toBe(300);
    expect(component.earningsData.zomatoSwiggyOrders).toBe(2);
    expect(component.earningsData.totalRevenue).toBe(600);
    expect(component.earningsData.totalExpenses).toBe(141);
    expect(component.earningsData.netProfitLoss).toBe(459);
    component.selectedAnalyticsTab = 'earnings';
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Zomato:');
    expect(fixture.nativeElement.textContent).toContain('Swiggy:');
    component.calculateOnlineSalesAnalytics(sales, charges);
    expect(component.onlineAnalytics.zomato.totalIncome).toBe(93);
    expect(component.onlineAnalytics.swiggy.totalIncome).toBe(186);
    expect(component.onlineAnalytics.webSales.totalIncome).toBe(300);
    expect(component.onlineAnalytics.all.totalIncome).toBe(579);
  });

  it('shows monthly platform charges even when a platform has no orders', () => {
    component.calculateOnlineSalesAnalytics([], charges);
    expect(component.onlineAnalytics.swiggy.totalOrders).toBe(0);
    expect(component.onlineAnalytics.swiggy.totalIncome).toBe(-14);
    expect(component.onlineAnalytics.swiggy.monthlyData[0].income).toBe(-14);
  });

  it('includes subscription payments in earnings and as a distinct online analytics channel', () => {
    component.subscriptionEarnings = { revenue: 1200, payments: [
      { id: 'sub', outletId: 'outlet', planName: 'Plan', date: '2026-02-10', amount: 1200 }
    ], deliveries: [] };
    component.calculateEarningsInsights([], [], [], [], [], [], [], [], [], { startDate: '2026-01-10', endDate: '2026-01-16' },
      [], [], component.subscriptionEarnings);
    expect(component.earningsData.subscriptionRevenue).toBe(1200);
    expect(component.earningsData.totalRevenue).toBe(1200);
    component.calculateOnlineSalesAnalytics([], [], []);
    expect(component.onlineAnalytics.subscription.totalIncome).toBe(1200);
    expect(component.onlineAnalytics.all.totalIncome).toBe(1200);
  });

  it('includes subscription basket quantities once even when no offline orders exist', () => {
    component.subscriptionEarnings = { revenue: 0, payments: [], deliveries: [
      { subscriptionId: 'sub', outletId: 'outlet', date: '2026-02-10', items: [{ menuItemId: 'tea', name: 'Tea', quantity: 2, unitPrice: 50 }] }
    ] };
    component.calculateInsights();
    expect(component.insights?.totalRevenue).toBe(0);
    component['calculateOfflineItemQuantityInsights']([]);
    expect(component.offlineItemQuantityInsights).toEqual([{ name: 'Tea', quantity: 2, revenue: 100, quantitySharePercent: 100 }]);
  });

  it('uses all app order values for P&L without adding reconciliation collections', () => {
    const appOrders = [
      { platform: 'Web Sales', payout: 40 },
      { platform: 'Web Sales', payout: 50 },
      { platform: 'Web Sales', payout: 60 }
    ];
    const reconciliations = [{ date: '2026-02-10', countedCash: 900, countedCoins: 0,
      openingCashBalance: 0, openingCoinBalance: 0, actualOnline: 1000 }];
    const previous = [{ platform: 'Web Sales', payout: 100 }, { platform: 'Zomato', payout: 100 }];
    component.calculateEarningsInsights([{ totalAmount: 400, paymentMethod: 'Cash' }],
      [{ amount: 50 }], reconciliations, [...sales, ...appOrders],
      [{ totalAmount: 500 }], [{ amount: 50 }], previous,
      [cost], charges, { startDate: '2026-01-10', endDate: '2026-01-16' });

    expect(component.earningsData.webSalesIncome).toBe(450);
    expect(component.earningsData.webSalesOrders).toBe(4);
    expect(component.earningsData.totalRevenue).toBe(1150);
    expect(component.earningsData.netProfitLoss).toBe(1009);
    expect(component.earningsData.totalCollection).toBe(1900);
    const currentMargin = 1009 / 1150 * 100;
    const previousMargin = 650 / 700 * 100;
    expect(component.earningsData.profitMarginGrowth).toBeCloseTo((currentMargin - previousMargin) / previousMargin * 100);
    component.selectedAnalyticsTab = 'earnings';
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('₹450.00');
    expect(fixture.nativeElement.textContent).toContain('not used in P&L');
    expect(fixture.nativeElement.textContent).toContain('including unpaid orders');
  });

  it('requests all order types for current and previous earnings periods', async () => {
    salesService.getAllSalesByDateRange.and.returnValue(of([]));
    expenseService.getAllExpensesByDateRange.and.returnValue(of([]));
    operationalService.getAllOperationalExpenses.and.returnValue(of([]));
    component.loadEarningsAnalytics();
    const http = TestBed.inject(HttpTestingController);
    const requests = http.match(req => req.url.includes('/online-sales/date-range?'));
    expect(requests.length).toBe(2);
    for (const request of requests) {
      const params = new URL(request.request.url, 'http://localhost').searchParams;
      expect(params.get('includeAllOrderTypes')).toBe('true');
      request.flush({ data: sales, zomatoAdjustments: [] });
    }
    http.expectOne(req => req.url.includes('/cash-reconciliation?')).flush({ data: [] });
    await fixture.whenStable();
    expect(salesService.getAllSalesByDateRange).toHaveBeenCalledWith('2026-02-10', '2026-02-16');
    expect(salesService.getAllSalesByDateRange).toHaveBeenCalledWith('2026-01-10', '2026-01-16');
    expect(component.earningsData.webSalesIncome).toBe(300);
    http.verify();
  });

  it('requests report-inclusive platform sales for the selected range', async () => {
    component.loadOnlineSalesAnalytics();
    const http = TestBed.inject(HttpTestingController);
    const request = http.expectOne(req => req.url.includes('/online-sales/date-range?'));
    const params = new URL(request.request.url, 'http://localhost').searchParams;
    expect(params.get('businessAnalytics')).toBe('true');
    expect(params.get('includeWebSales')).toBe('true');
    expect(params.get('includeAllOrderTypes')).toBe('true');
    expect(params.get('startDate')).toBe('2026-02-10');
    const appOrders = [
      { platform: 'Web Sales', payout: 40, billSubTotal: 40, orderAt: '2026-02-13T12:00:00', orderedItems: [] },
      { platform: 'Web Sales', payout: 50, billSubTotal: 50, orderAt: '2026-02-13T12:00:00', orderedItems: [] },
      { platform: 'Web Sales', payout: 60, billSubTotal: 60, orderAt: '2026-02-13T12:00:00', orderedItems: [] }
    ];
    request.flush({ data: [...sales, ...appOrders], zomatoAdjustments: [] });
    await fixture.whenStable();
    expect(component.onlineAnalytics.swiggy.totalOrders).toBe(1);
    expect(component.onlineAnalytics.zomato.totalOrders).toBe(1);
    expect(component.onlineAnalytics.webSales.totalOrders).toBe(4);
    expect(component.onlineAnalytics.webSales.totalIncome).toBe(450);
    expect(component.onlineAnalytics.all.totalIncome).toBe(729);
    http.verify();
  });

  it('reports an incomplete response rather than silently omitting reports', async () => {
    spyOn(console, 'error');
    component.loadOnlineSalesAnalytics();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(req => req.url.includes('/online-sales/date-range?')).flush({ data: sales });
    await fixture.whenStable();
    expect(component.onlineError).toBeTrue();
    expect(component.onlineAnalytics).toBeNull();
    http.verify();
  });

  it('includes report-level adjustments only for complete Zomato report periods', () => {
    const adjustments = [
      { periodStart: '2026-02-10', periodEnd: '2026-02-16', additionalDeductions: 30, additionalAdditions: 5 },
      { periodStart: '2026-02-01', periodEnd: '2026-02-10', additionalDeductions: 100, additionalAdditions: 0 }
    ];
    component.calculateEarningsInsights([], [{ amount: 50 }], [], sales, [], [], [],
      [cost], charges, { startDate: '2026-01-10', endDate: '2026-01-16' }, adjustments);
    expect(component.earningsData.zomatoIncome).toBe(75);
    expect(component.earningsData.totalRevenue).toBe(575);
    expect(component.earningsData.netProfitLoss).toBe(434);
    expect(component.earningsData.partialZomatoReports).toBe(1);
    component.calculateOnlineSalesAnalytics(sales, charges, adjustments);
    expect(component.onlineAnalytics.zomato.totalIncome).toBe(68);
    expect(component.onlineAnalytics.all.totalIncome).toBe(554);
    expect(component.onlineAnalytics.all.monthlyData[0].income).toBe(554);
    expect(component.onlineAnalytics.all.partialReports).toBe(1);
  });
});
