import { Component, OnInit, OnDestroy, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { OutletService } from '../../services/outlet.service';
import { Subscription, forkJoin, of } from 'rxjs';
import { filter } from 'rxjs/operators';
import { SalesService, Sales } from '../../services/sales.service';
import { Order, OrderService } from '../../services/order.service';
import {
  ExpenseService,
  ExpenseAnalytics,
} from '../../services/expense.service';
import { OperationalExpense, OperationalExpenseService } from '../../services/operational-expense.service';
import { PlatformCharge, PlatformChargeService } from '../../services/platform-charge.service';
import { AdminAnalyticsCalculationService } from '../../services/admin-analytics-calculation.service';
import { DashboardZomatoAdjustment } from '../admin-dashboard/dashboard-overview';
import {
  getIstNow,
  getIstDateString,
  getIstDaysDifference,
  convertToIst,
  formatIstDate,
  getIstInputDate,
  getIstStartOfDay,
  getIstEndOfDay,
} from '../../utils/date-utils';
import { environment } from '../../../environments/environment';
import { emptySubscriptionEarnings, SubscriptionEarnings } from '../../models/subscription-earnings.model';

interface SalesInsights {
  totalRevenue: number;
  totalTransactions: number;
  averageTransaction: number;
  topSellingItems: { name: string; quantity: number; revenue: number }[];
  paymentMethodBreakdown: { method: string; count: number; total: number }[];
  dailyAverage: number;
  weeklyTrend: { week: string; total: number }[];
  monthlyComparison: { month: string; total: number; transactions: number }[];
  peakSalesDays: { day: string; total: number }[];
  growthRate: number;
  itemCategoryBreakdown: { category: string; count: number; revenue: number }[];
}

interface SalesChannelMetric {
  label: string;
  revenue: number;
  orders: number;
  avgOrderValue: number;
}

interface SalesChannelBreakdown {
  offline: SalesChannelMetric[];
  online: SalesChannelMetric[];
  offlineTotalRevenue: number;
  onlineTotalRevenue: number;
  offlineTotalOrders: number;
  onlineTotalOrders: number;
}

interface OfflineItemQuantityInsight {
  name: string;
  quantity: number;
  revenue: number;
  quantitySharePercent: number;
}

@Component({
  selector: 'app-admin-analytics',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './admin-analytics.component.html',
  styleUrls: ['./admin-analytics.component.scss'],
})
export class AdminAnalyticsComponent implements OnInit, OnDestroy {
  private outletService = inject(OutletService);
  private outletSubscription?: Subscription;
  private refreshDebounceTimer?: ReturnType<typeof setTimeout>;
  private readonly refreshDebounceMs = 800;

  loading = false;
  salesData: Sales[] = [];
  allSalesData: Sales[] = []; // Store all sales for comparison
  insights: SalesInsights | null = null;
  channelBreakdown: SalesChannelBreakdown | null = null;
  offlineItemQuantityInsights: OfflineItemQuantityInsight[] = [];

  // Expense Analytics
  expenseAnalytics: ExpenseAnalytics | null = null;
  expenseLoading = false;
  expenseError = false;
  operationalCostBreakdown: { label: string; total: number }[] = [];
  operationalCostTotal = 0;
  private expenseRequestId = 0;
  selectedAnalyticsTab:
    | 'sales'
    | 'expenses'
    | 'earnings'
    | 'online'
    | 'customers'
    | 'outlets' = 'sales';
  expenseSource: 'All' | 'Offline' | 'Online' = 'All';

  // Outlets Overview Analytics
  outletsOverview: any = null;
  outletsLoading = false;
  outlets: any[] = [];
  outletEarningsBreakdown: any[] = [];

  // Earnings Analytics
  earningsData: any = null;
  subscriptionEarnings: SubscriptionEarnings = emptySubscriptionEarnings();
  private allOutletSubscriptionEarnings: SubscriptionEarnings = emptySubscriptionEarnings();
  earningsLoading = false;
  earningsError = false;
  private earningsRequestId = 0;

  // Online Sales Analytics
  onlineAnalytics: any = null;
  onlineLoading = false;
  onlineError = false;
  private onlineRequestId = 0;
  selectedPlatform: 'All' | 'Zomato' | 'Swiggy' | 'Ownly' | 'Web Sales' | 'Subscription' = 'All';

  // Customer Analytics
  customerAnalytics: any = null;
  customerLoading = false;
  customerSearchTerm: string = '';
  customerFilterType: string = 'all';
  filteredCustomersList: any[] = [];

  // Math for template
  Math = Math;

  // Date filters
  dateRange = {
    startDate: (() => {
      const ist = getIstNow();
      ist.setMonth(ist.getMonth() - 1);
      return getIstInputDate(ist);
    })(),
    endDate: getIstDateString(),
  };

  constructor(
    private salesService: SalesService,
    private orderService: OrderService,
    private expenseService: ExpenseService,
    private operationalExpenseService: OperationalExpenseService,
    private platformChargeService: PlatformChargeService,
    private http: HttpClient,
    private calcService: AdminAnalyticsCalculationService
  ) {}

  ngOnInit() {
    // Load all outlets for the outlets overview tab
    this.outletService.getAllOutlets().subscribe({
      next: (outlets) => {
        this.outlets = outlets;

        // If user is already on outlets tab, load the data now
        if (this.selectedAnalyticsTab === 'outlets') {
          this.loadOutletsOverview();
        }
      },
      error: (err) => {
        console.error('Error loading outlets:', err);
      }
    });

    // Subscribe to outlet changes
    this.outletSubscription = this.outletService.selectedOutlet$
      .pipe(filter(outlet => outlet !== null))
      .subscribe(() => {
        this.queueAnalyticsRefresh();
      });

    // Load immediately if outlet is already selected
    if (this.outletService.getSelectedOutlet()) {
      this.queueAnalyticsRefresh(0);
    }
  }

  ngOnDestroy() {
    this.expenseRequestId++;
    this.earningsRequestId++;
    this.onlineRequestId++;
    this.outletSubscription?.unsubscribe();
    if (this.refreshDebounceTimer) {
      clearTimeout(this.refreshDebounceTimer);
      this.refreshDebounceTimer = undefined;
    }
  }

  private queueAnalyticsRefresh(delayMs: number = this.refreshDebounceMs) {
    if (this.refreshDebounceTimer) {
      clearTimeout(this.refreshDebounceTimer);
    }

    this.refreshDebounceTimer = setTimeout(() => {
      this.refreshDebounceTimer = undefined;
      this.resetAnalyticsCache();
      this.loadSalesInsights();
      this.loadActiveTabAnalytics();
    }, delayMs);
  }

  private resetAnalyticsCache() {
    this.expenseRequestId++;
    this.earningsRequestId++;
    this.onlineRequestId++;
    this.subscriptionEarnings = emptySubscriptionEarnings();
    this.allOutletSubscriptionEarnings = emptySubscriptionEarnings();
    this.expenseAnalytics = null;
    this.earningsData = null;
    this.onlineAnalytics = null;
    this.customerAnalytics = null;
    this.filteredCustomersList = [];
    this.outletsOverview = null;
    this.outletEarningsBreakdown = [];
  }

  private loadActiveTabAnalytics() {
    switch (this.selectedAnalyticsTab) {
      case 'expenses':
        this.loadExpenseAnalytics();
        break;
      case 'earnings':
        this.loadEarningsAnalytics();
        break;
      case 'online':
        this.loadOnlineSalesAnalytics();
        break;
      case 'customers':
        this.loadCustomerAnalytics();
        break;
      case 'outlets':
        this.loadOutletsOverview();
        break;
      default:
        break;
    }
  }

  switchTab(tab: 'sales' | 'expenses' | 'earnings' | 'online' | 'customers' | 'outlets') {
    this.selectedAnalyticsTab = tab;
    if (tab === 'expenses' && !this.expenseAnalytics) {
      this.loadExpenseAnalytics();
    } else if (tab === 'earnings' && !this.earningsData) {
      this.loadEarningsAnalytics();
    } else if (tab === 'online' && !this.onlineAnalytics) {
      this.loadOnlineSalesAnalytics();
    } else if (tab === 'customers' && !this.customerAnalytics) {
      this.loadCustomerAnalytics();
    } else if (tab === 'outlets') {
      // Load outlets first if not loaded, then load overview
      if (this.outlets.length === 0) {
        this.outletService.getAllOutlets().subscribe({
          next: (outlets) => {
            this.outlets = outlets;
            this.loadOutletsOverview();
          },
          error: (err) => {
            console.error('Error loading outlets for overview:', err);
          }
        });
      } else {
        this.loadOutletsOverview();
      }
    }
  }

  switchExpenseSource(source: 'All' | 'Offline' | 'Online') {
    this.expenseSource = source;
    this.loadExpenseAnalytics();
  }

  loadExpenseAnalytics() {
    const requestId = ++this.expenseRequestId;
    const dateRange = { ...this.dateRange };
    const source = this.expenseSource;
    this.expenseLoading = true;
    this.expenseError = false;
    this.expenseAnalytics = null;
    this.operationalCostBreakdown = [];
    this.operationalCostTotal = 0;
    forkJoin({
      data: this.expenseService.getExpenseAnalytics(dateRange.startDate, dateRange.endDate, source),
      operational: source === 'All' ? this.operationalExpenseService.getAllOperationalExpenses() : of([] as OperationalExpense[]),
    }).subscribe({
      next: ({ data, operational }) => {
        if (requestId !== this.expenseRequestId) return;
        this.operationalCostBreakdown = this.calcService.getOperationalCostBreakdown(operational, dateRange);
        this.operationalCostTotal = this.operationalCostBreakdown.reduce((sum, item) => sum + item.total, 0);
        data.summary.totalExpenses += this.operationalCostTotal;
        const days = getIstDaysDifference(dateRange.startDate, dateRange.endDate) + 1;
        data.summary.dailyAverage = data.summary.totalExpenses / Math.max(days, 1);
        this.expenseAnalytics = data;
        this.expenseLoading = false;
      },
      error: (err) => {
        if (requestId !== this.expenseRequestId) return;
        console.error('Error loading expense analytics:', err);
        this.expenseError = true;
        this.expenseLoading = false;
      },
    });
  }

  loadSalesInsights() {
    this.loading = true;
    Promise.all([
      this.salesService.getAllSales().toPromise(),
      this.orderService.getAllOrders().toPromise(),
      this.http
        .get<any>(
          `${environment.apiUrl}/online-sales/date-range?startDate=${this.dateRange.startDate}&endDate=${this.dateRange.endDate}&includeWebSales=true`
        )
        .toPromise(),
    ])
      .then(([salesData, ordersData, onlineSalesResponse]) => {
        const sales = Array.isArray(salesData) ? salesData : [];
        const orders = Array.isArray(ordersData) ? ordersData : [];
        const onlineSales = Array.isArray(onlineSalesResponse?.data) ? onlineSalesResponse.data : [];
        this.subscriptionEarnings = onlineSalesResponse?.subscriptionEarnings || emptySubscriptionEarnings();

        this.allSalesData = sales;
        this.salesData = this.filterByDateRange(sales);
        this.calculateInsights();
        this.calculateChannelInsights(orders, onlineSales);
        this.calculateOfflineItemQuantityInsights(orders);
      })
      .catch((err) => {
        console.error('Error loading sales analytics:', err);
        this.insights = null;
        this.channelBreakdown = null;
        this.offlineItemQuantityInsights = [];
      })
      .finally(() => {
        this.loading = false;
      });
  }

  private requireBusinessOnlineSales(response: { data?: any[]; zomatoAdjustments?: DashboardZomatoAdjustment[]; subscriptionEarnings?: SubscriptionEarnings } | null | undefined) {
    if (!Array.isArray(response?.data) || !Array.isArray(response?.zomatoAdjustments)) {
      throw new Error('Business online sales response is incomplete. The API may need updating.');
    }
    return { data: response.data, zomatoAdjustments: response.zomatoAdjustments, subscriptionEarnings: response.subscriptionEarnings || emptySubscriptionEarnings() };
  }

  filterByDateRange(sales: Sales[]): Sales[] {
    return this.calcService.filterByDateRange(sales, this.dateRange) as Sales[];
  }

  calculateInsights() {
    if (this.salesData.length === 0 && this.subscriptionEarnings.payments.length === 0 && this.subscriptionEarnings.deliveries.length === 0) {
      this.insights = null;
      return;
    }

    // Total Revenue & Transactions
    const subscriptionRevenue = this.subscriptionEarnings.payments.reduce((sum, p) => sum + p.amount, 0);
    const totalRevenue = subscriptionRevenue + this.salesData.reduce(
      (sum, sale) => sum + sale.totalAmount,
      0
    );
    const totalTransactions = this.salesData.length + this.subscriptionEarnings.payments.length;
    const averageTransaction = totalTransactions ? totalRevenue / totalTransactions : 0;

    // Top Selling Items
    const itemMap = new Map<string, { quantity: number; revenue: number }>();
    this.salesData.forEach((sale) => {
      sale.items.forEach((item) => {
        const existing = itemMap.get(item.itemName) || {
          quantity: 0,
          revenue: 0,
        };
        itemMap.set(item.itemName, {
          quantity: existing.quantity + item.quantity,
          revenue: existing.revenue + item.totalPrice,
        });
      });
    });
    const topSellingItems = Array.from(itemMap.entries())
      .map(([name, data]) => ({ name, ...data }))
      .sort((a, b) => b.revenue - a.revenue)
      .slice(0, 10);

    // Payment Method Breakdown
    const paymentMap = new Map<string, { count: number; total: number }>();
    this.salesData.forEach((sale) => {
      const existing = paymentMap.get(sale.paymentMethod) || {
        count: 0,
        total: 0,
      };
      paymentMap.set(sale.paymentMethod, {
        count: existing.count + 1,
        total: existing.total + sale.totalAmount,
      });
    });
    const paymentMethodBreakdown = Array.from(paymentMap.entries())
      .map(([method, data]) => ({ method, ...data }))
      .sort((a, b) => b.total - a.total);
    if (subscriptionRevenue) paymentMethodBreakdown.push({ method: 'Subscriptions', count: this.subscriptionEarnings.payments.length, total: subscriptionRevenue });

    // Daily Average
    const dateRange = getIstDaysDifference(
      new Date(this.dateRange.endDate),
      new Date(this.dateRange.startDate)
    );
    const dailyAverage = totalRevenue / Math.max(dateRange, 1);

    // Delegate to calculation service
    const weeklyTrend = this.calcService.calculateWeeklyTrend(this.salesData);
    const monthlyComparison = this.calcService.calculateMonthlyComparison(this.salesData);
    const peakSalesDays = this.calcService.calculatePeakDays(this.salesData);
    const growthRate = this.calcService.calculateGrowthRate(this.salesData, this.allSalesData, this.dateRange);
    const itemCategoryBreakdown = this.calcService.calculateCategoryBreakdown(
      this.salesData, (name) => this.calcService.categorizeItem(name)
    );

    this.insights = {
      totalRevenue,
      totalTransactions,
      averageTransaction,
      topSellingItems,
      paymentMethodBreakdown,
      dailyAverage,
      weeklyTrend,
      monthlyComparison,
      peakSalesDays,
      growthRate,
      itemCategoryBreakdown,
    };
  }

  calculateWeeklyTrend(): { week: string; total: number }[] {
    return this.calcService.calculateWeeklyTrend(this.salesData);
  }

  calculateMonthlyComparison(): {
    month: string;
    total: number;
    transactions: number;
  }[] {
    return this.calcService.calculateMonthlyComparison(this.salesData);
  }

  calculatePeakDays(): { day: string; total: number }[] {
    return this.calcService.calculatePeakDays(this.salesData);
  }

  calculateGrowthRate(): number {
    return this.calcService.calculateGrowthRate(this.salesData, this.allSalesData, this.dateRange);
  }

  calculateCategoryBreakdown(): { category: string; count: number; revenue: number }[] {
    return this.calcService.calculateCategoryBreakdown(this.salesData, (name) => this.calcService.categorizeItem(name));
  }

  categorizeItem(itemName: string): string {
    return this.calcService.categorizeItem(itemName);
  }

  private calculateChannelInsights(orders: Order[], onlineSales: any[]): void {
    const relevantOrders = orders.filter((order) => this.isOrderInDateRange(order) && this.isCompletedOrder(order));

    const dineInOrders = relevantOrders.filter((order) => (order.orderType || '').toLowerCase() === 'dine-in');
    const takeawayOrders = relevantOrders.filter((order) => {
      const orderType = (order.orderType || '').toLowerCase();
      return orderType === 'pickup' || orderType === 'takeaway';
    });
    const phoneOrders = relevantOrders.filter((order) => order.orderSource === 'phone');

    const offlineMetrics = [
      this.buildChannelMetric('Dine In', dineInOrders),
      this.buildChannelMetric('Takeaway', takeawayOrders),
      this.buildChannelMetric('Phone Orders', phoneOrders),
    ];

    const offlineTotalRevenue = offlineMetrics.reduce((sum, metric) => sum + metric.revenue, 0);
    const offlineTotalOrders = offlineMetrics.reduce((sum, metric) => sum + metric.orders, 0);

    const onlineMetrics = this.buildOnlineChannelMetrics(onlineSales);
    if (this.subscriptionEarnings.payments.length) {
      const payments = this.subscriptionEarnings.payments;
      onlineMetrics.push({ label: 'Subscriptions', revenue: payments.reduce((sum, p) => sum + p.amount, 0), orders: payments.length,
        avgOrderValue: payments.reduce((sum, p) => sum + p.amount, 0) / payments.length });
    }
    const onlineTotalRevenue = onlineMetrics.reduce((sum, metric) => sum + metric.revenue, 0);
    const onlineTotalOrders = onlineMetrics.reduce((sum, metric) => sum + metric.orders, 0);

    this.channelBreakdown = {
      offline: offlineMetrics,
      online: onlineMetrics,
      offlineTotalRevenue,
      onlineTotalRevenue,
      offlineTotalOrders,
      onlineTotalOrders,
    };
  }

  private calculateOfflineItemQuantityInsights(orders: Order[]): void {
    const offlineOrders = orders.filter(
      (order) => this.isOrderInDateRange(order) && this.isCompletedOrder(order) && this.isOfflineOrderForBreakdown(order)
    );
    const itemsByName = new Map<string, { quantity: number; revenue: number }>();

    offlineOrders.forEach((order) => {
      order.items?.forEach((item) => {
        const key = (item.name || 'Unknown item').trim() || 'Unknown item';
        const quantity = Number(item.quantity || 0);
        const revenue = Number(item.total ?? ((item.price || 0) * quantity));
        const existing = itemsByName.get(key) || { quantity: 0, revenue: 0 };
        itemsByName.set(key, {
          quantity: existing.quantity + quantity,
          revenue: existing.revenue + revenue,
        });
      });
    });
    for (const delivery of this.subscriptionEarnings.deliveries) {
      for (const item of delivery.items) {
        const name = item.name || 'Unknown item';
        const current = itemsByName.get(name) || { quantity: 0, revenue: 0 };
        itemsByName.set(name, { quantity: current.quantity + item.quantity, revenue: current.revenue + item.quantity * item.unitPrice });
      }
    }

    const totalQuantity = Array.from(itemsByName.values()).reduce((sum, item) => sum + item.quantity, 0);
    this.offlineItemQuantityInsights = Array.from(itemsByName.entries())
      .map(([name, item]) => ({
        name,
        quantity: item.quantity,
        revenue: item.revenue,
        quantitySharePercent: totalQuantity > 0 ? (item.quantity / totalQuantity) * 100 : 0,
      }))
      .sort((a, b) => b.quantity - a.quantity)
      .slice(0, 12);
  }

  private buildChannelMetric(label: string, orders: Order[]): SalesChannelMetric {
    const revenue = orders.reduce((sum, order) => sum + Number(order.total || 0), 0);
    const orderCount = orders.length;
    return {
      label,
      revenue,
      orders: orderCount,
      avgOrderValue: orderCount > 0 ? revenue / orderCount : 0,
    };
  }

  private buildOnlineChannelMetrics(onlineSales: any[]): SalesChannelMetric[] {
    const platformSales = {
      zomato: onlineSales.filter((sale) => (sale.platform || '').toLowerCase() === 'zomato'),
      swiggy: onlineSales.filter((sale) => (sale.platform || '').toLowerCase() === 'swiggy'),
      ownly: onlineSales.filter((sale) => (sale.platform || '').toLowerCase() === 'ownly'),
      webSales: onlineSales.filter((sale) => (sale.platform || '').toLowerCase() === 'web sales'),
    };

    const rawMetrics: SalesChannelMetric[] = [
      this.buildOnlineChannelMetric('Zomato', platformSales.zomato),
      this.buildOnlineChannelMetric('Swiggy', platformSales.swiggy),
      this.buildOnlineChannelMetric('Ownly', platformSales.ownly),
      this.buildOnlineChannelMetric('Web Sales', platformSales.webSales),
    ];

    return rawMetrics.map((metric) => ({
      ...metric,
      avgOrderValue: metric.orders > 0 ? metric.revenue / metric.orders : 0,
    }));
  }

  private buildOnlineChannelMetric(label: string, sales: any[]): SalesChannelMetric {
    const revenue = sales.reduce((sum, sale) => {
      if (label === 'Ownly' && sale.payout != null) return sum + Number(sale.payout);
      const billSubTotal = Number(sale.billSubTotal || 0);
      const packagingCharges = Number(sale.packagingCharges || 0);
      const discountAmount = Number(sale.discountAmount || 0);
      const platformDeduction = Number(sale.platformDeduction || 0);
      return sum + billSubTotal + packagingCharges - discountAmount - platformDeduction;
    }, 0);
    const orders = sales.length;
    return {
      label,
      revenue,
      orders,
      avgOrderValue: orders > 0 ? revenue / orders : 0,
    };
  }

  private isOrderInDateRange(order: Order): boolean {
    const baseDate = order.completedAt || order.createdAt;
    if (!baseDate) return false;
    const orderDate = new Date(baseDate);
    if (Number.isNaN(orderDate.getTime())) return false;
    const startDate = getIstStartOfDay(this.dateRange.startDate);
    const endDate = getIstEndOfDay(this.dateRange.endDate);
    return orderDate >= startDate && orderDate <= endDate;
  }

  private isCompletedOrder(order: Order): boolean {
    const status = (order.status || '').toLowerCase();
    return status === 'served' || status === 'delivered';
  }

  private isOfflineOrderForBreakdown(order: Order): boolean {
    if (order.orderSource === 'phone') return true;
    const orderType = (order.orderType || '').toLowerCase();
    return orderType === 'dine-in' || orderType === 'pickup' || orderType === 'takeaway';
  }

  // Online Sales Analytics Methods
  loadOnlineSalesAnalytics() {
    const requestId = ++this.onlineRequestId;
    this.onlineLoading = true;
    this.onlineError = false;
    this.onlineAnalytics = null;

    // Fetch both online sales and platform charges
    Promise.all([
      this.http
        .get<any>(
          `${environment.apiUrl}/online-sales/date-range?startDate=${this.dateRange.startDate}&endDate=${this.dateRange.endDate}&includeWebSales=true&businessAnalytics=true&includeAllOrderTypes=true`
        )
        .toPromise(),
      this.platformChargeService.getAllPlatformCharges().toPromise(),
    ])
      .then(([salesResponse, platformCharges]) => {
        if (requestId !== this.onlineRequestId) return;
        const response = this.requireBusinessOnlineSales(salesResponse);
        this.subscriptionEarnings = response.subscriptionEarnings;
        this.calculateOnlineSalesAnalytics(response.data, platformCharges || [], response.zomatoAdjustments);
        this.onlineLoading = false;
      })
      .catch((err) => {
        if (requestId !== this.onlineRequestId) return;
        console.error('Error loading online sales analytics:', err);
        this.onlineError = true;
        this.onlineLoading = false;
      });
  }

  switchPlatform(platform: 'All' | 'Zomato' | 'Swiggy' | 'Ownly' | 'Web Sales' | 'Subscription') {
    this.selectedPlatform = platform;
  }

  calculateOnlineSalesAnalytics(sales: any[], platformCharges: PlatformCharge[], adjustments: DashboardZomatoAdjustment[] = []) {
    const subscriptionSales = this.subscriptionEarnings.payments.map(p => ({ platform: 'Subscription', orderId: p.id,
      customerName: p.customerName, orderAt: `${p.date}T00:00:00+05:30`, payout: p.amount, billSubTotal: p.amount, orderedItems: [] }));
    if (sales.length === 0 && !subscriptionSales.length && !platformCharges.some(charge =>
      ['zomato', 'swiggy', 'ownly'].includes((charge.platform || '').toLowerCase()) &&
      this.calculateProportionalMonthlyExpense(
        charge.month, charge.year, charge.charges,
        this.calcService.parseCalendarDate(this.dateRange.startDate),
        this.calcService.parseCalendarDate(this.dateRange.endDate)) !== 0) && adjustments.length === 0) {
      this.onlineAnalytics = null;
      return;
    }

    const zomatoSales = sales.filter(
      (s) => s.platform?.toLowerCase() === 'zomato'
    );
    const swiggySales = sales.filter(
      (s) => s.platform?.toLowerCase() === 'swiggy'
    );
    const ownlySales = sales.filter((s) => s.platform?.toLowerCase() === 'ownly');
    const webSales = sales.filter(
      (s) => s.platform?.toLowerCase() === 'web sales'
    );

    this.onlineAnalytics = {
      all: this.calcService.calculatePlatformMetrics([...sales, ...subscriptionSales], 'All', platformCharges, this.dateRange, adjustments),
      zomato: this.calcService.calculatePlatformMetrics(zomatoSales, 'Zomato', platformCharges, this.dateRange, adjustments),
      swiggy: this.calcService.calculatePlatformMetrics(swiggySales, 'Swiggy', platformCharges, this.dateRange, adjustments),
      ownly: this.calcService.calculatePlatformMetrics(ownlySales, 'Ownly', platformCharges, this.dateRange, adjustments),
      webSales: this.calcService.calculatePlatformMetrics(webSales, 'Web Sales', platformCharges, this.dateRange),
      subscription: this.calcService.calculatePlatformMetrics(subscriptionSales, 'Subscription', platformCharges, this.dateRange),
    };
  }

  calculatePlatformMetrics(sales: any[], platform: string, platformCharges: any[]) {
    return this.calcService.calculatePlatformMetrics(sales, platform, platformCharges, this.dateRange);
  }

  getActivePlatformData() {
    if (!this.onlineAnalytics) {
      return {
        totalIncome: 0,
        itemSubtotal: 0,
        totalOrders: 0,
        avgIncomePerOrder: 0,
        dailyAverage: 0,
        avgOrdersPerDay: 0,
        avgRating: 0,
        totalDeduction: 0,
        avgDeductionPercent: 0,
        totalDiscount: 0,
        avgDiscountPerOrder: 0,
        ordersWithDiscount: 0,
        discountUsagePercent: 0,
        totalPackaging: 0,
        avgPackagingPerOrder: 0,
        ordersWithPackaging: 0,
        packagingUsagePercent: 0,
        totalMonthlyCharges: 0,
        avgDistance: 0,
        minDistance: 0,
        maxDistance: 0,
        commonDistanceRange: 'N/A',
        topItems: [],
        dailyTrend: [],
        maxDailyIncome: 1,
        peakDays: [],
        ratingDistribution: [],
        monthlyData: [],
      };
    }

    if (this.selectedPlatform === 'All') return this.onlineAnalytics.all;
    if (this.selectedPlatform === 'Zomato') return this.onlineAnalytics.zomato;
    if (this.selectedPlatform === 'Swiggy') return this.onlineAnalytics.swiggy;
    if (this.selectedPlatform === 'Ownly') return this.onlineAnalytics.ownly;
    if (this.selectedPlatform === 'Subscription') return this.onlineAnalytics.subscription;
    return this.onlineAnalytics.webSales;
  }

  formatShortDate(date: string): string {
    const d = new Date(date);
    return `${d.getDate()}/${d.getMonth() + 1}`;
  }

  onDateRangeChange() {
    this.queueAnalyticsRefresh();
  }

  formatCurrency(amount: number): string {
    return this.calcService.formatCurrency(amount);
  }

  formatDate(date: Date): string {
    return formatIstDate(date, {
      day: 'numeric',
      month: 'short',
      year: 'numeric',
    });
  }

  formatPercentage(value: number): string {
    return this.calcService.formatPercentage(value);
  }

  getMaxWeeklyTotal(): number {
    if (!this.insights?.weeklyTrend.length) return 1;
    return Math.max(...this.insights.weeklyTrend.map((w) => w.total));
  }

  getMaxMonthlyTotal(): number {
    if (!this.insights?.monthlyComparison.length) return 1;
    return Math.max(...this.insights.monthlyComparison.map((m) => m.total));
  }

  getCategoryIcon(category: string): string {
    return this.calcService.getCategoryIcon(category);
  }

  getExpenseTypeIcon(type: string): string {
    return this.calcService.getExpenseTypeIcon(type);
  }

  getMaxExpenseWeekly(): number {
    if (!this.expenseAnalytics?.weeklyTrend.length) return 1;
    return Math.max(
      ...this.expenseAnalytics.weeklyTrend.map((w) => w.totalAmount)
    );
  }

  getMaxExpenseMonthly(): number {
    if (!this.expenseAnalytics?.monthlyComparison.length) return 1;
    return Math.max(
      ...this.expenseAnalytics.monthlyComparison.map((m) => m.totalAmount)
    );
  }

  loadEarningsAnalytics() {
    const requestId = ++this.earningsRequestId;
    this.earningsLoading = true;
    this.earningsError = false;
    this.earningsData = null;

    const previousRange = this.calcService.getPreviousMonthRange(this.dateRange);
    const prevStartStr = previousRange.startDate;
    const prevEndStr = previousRange.endDate;

    // Fetch current and previous period data
    Promise.all([
      // Current period
      this.salesService.getAllSalesByDateRange(this.dateRange.startDate, this.dateRange.endDate).toPromise(),
      this.expenseService.getAllExpensesByDateRange(this.dateRange.startDate, this.dateRange.endDate).toPromise(),
      this.http
        .get(
          `${environment.apiUrl}/cash-reconciliation?startDate=${this.dateRange.startDate}&endDate=${this.dateRange.endDate}`
        )
        .toPromise(),
      this.http
        .get(
          `${environment.apiUrl}/online-sales/date-range?startDate=${this.dateRange.startDate}&endDate=${this.dateRange.endDate}&includeWebSales=true&businessAnalytics=true&includeAllOrderTypes=true`
        )
        .toPromise(),
      // Previous period for comparison
      this.salesService.getAllSalesByDateRange(prevStartStr, prevEndStr).toPromise(),
      this.expenseService.getAllExpensesByDateRange(prevStartStr, prevEndStr).toPromise(),
      this.http
        .get(
          `${environment.apiUrl}/online-sales/date-range?startDate=${prevStartStr}&endDate=${prevEndStr}&includeWebSales=true&businessAnalytics=true&includeAllOrderTypes=true`
        )
        .toPromise(),
      this.operationalExpenseService.getAllOperationalExpenses().toPromise(),
      this.platformChargeService.getAllPlatformCharges().toPromise(),
    ])
      .then(
        ([
          sales,
          expenses,
          reconciliationResponse,
          onlineSalesResponse,
          prevSales,
          prevExpenses,
          prevOnlineSalesResponse,
          operationalExpenses,
          platformCharges,
        ]: [any, any, any, any, any, any, any, any, any]) => {
          if (requestId !== this.earningsRequestId) return;
          const reconciliations = reconciliationResponse?.data || [];
          const currentOnline = this.requireBusinessOnlineSales(onlineSalesResponse);
          const previousOnline = this.requireBusinessOnlineSales(prevOnlineSalesResponse);
          this.subscriptionEarnings = currentOnline.subscriptionEarnings;
          const onlineSales = currentOnline.data;
          const prevOnlineSales = previousOnline.data;

          this.calculateEarningsInsights(
            sales,
            expenses,
            reconciliations,
            onlineSales,
            prevSales,
            prevExpenses,
            prevOnlineSales,
            operationalExpenses,
            platformCharges,
            previousRange,
            currentOnline.zomatoAdjustments,
            previousOnline.zomatoAdjustments,
            currentOnline.subscriptionEarnings,
            previousOnline.subscriptionEarnings
          );
          this.earningsLoading = false;
        }
      )
      .catch((err) => {
        if (requestId !== this.earningsRequestId) return;
        console.error('Error loading earnings analytics:', err);
        this.earningsError = true;
        this.earningsLoading = false;
      });
  }

  calculateEarningsInsights(
    sales: any[],
    expenses: any[],
    reconciliations: any[],
    onlineSales: any[],
    prevSales: any[],
    prevExpensesData: any[],
    prevOnlineSales: any[],
    operationalExpenses: OperationalExpense[],
    platformCharges: PlatformCharge[],
    previousRange: { startDate: string; endDate: string },
    adjustments: DashboardZomatoAdjustment[] = [],
    previousAdjustments: DashboardZomatoAdjustment[] = [],
    subscriptions: SubscriptionEarnings = emptySubscriptionEarnings(),
    previousSubscriptions: SubscriptionEarnings = emptySubscriptionEarnings()
  ) {

    // Calculate total offline sales
    const totalOfflineSales = sales.reduce((sum, s) => sum + s.totalAmount, 0);

    // Calculate online sales from payment methods (card, online, upi, etc.)
    const onlineSalesPayment = sales
      .filter((s) => {
        const method = s.paymentMethod?.toLowerCase() || '';
        return (
          method === 'card' ||
          method === 'online' ||
          method === 'upi' ||
          method === 'paytm' ||
          method === 'gpay' ||
          method === 'phonepe'
        );
      })
      .reduce((sum, s) => sum + s.totalAmount, 0);

    // Calculate cash sales
    const cashSales = sales
      .filter((s) => s.paymentMethod?.toLowerCase() === 'cash')
      .reduce((sum, s) => sum + s.totalAmount, 0);

    const platformSales = onlineSales.filter((s) =>
      ['zomato', 'swiggy', 'ownly'].includes((s.platform || '').toLowerCase()));
    const reportAdjustment = this.calcService.getZomatoReportAdjustment(adjustments, this.dateRange);
    const ownlyAdjustment = this.calcService.getOwnlyReportAdjustment(adjustments, this.dateRange);
    const swiggyAdjustment = this.calcService.getSwiggyReportAdjustment(adjustments, this.dateRange);
    const zomatoSwiggyIncome = platformSales.reduce((sum, s) => sum + this.calcService.getOnlineSalePayout(s), 0)
      + reportAdjustment.netPayout + ownlyAdjustment.netPayout + swiggyAdjustment.netPayout;
    const zomatoSwiggyOrders = platformSales.length;
    const zomatoSwiggyDeductions = platformSales.reduce(
      (sum, s) => sum + (s.platformDeduction || 0),
      0
    );
    const zomatoSwiggyDiscount = platformSales.reduce(
      (sum, s) => sum + (s.discountAmount || 0),
      0
    );
    const zomatoSwiggyPackaging = platformSales.reduce(
      (sum, s) => sum + (s.packagingCharges || 0),
      0
    );
    const zomatoSwiggyFreebies = platformSales.reduce(
      (sum, s) => sum + (s.freebies || 0),
      0
    );


    // Breakdown by platform
    const zomatoSales = onlineSales.filter(
      (s) => s.platform?.toLowerCase() === 'zomato'
    );
    const swiggySales = onlineSales.filter(
      (s) => s.platform?.toLowerCase() === 'swiggy'
    );
    const ownlySales = onlineSales.filter((s) => s.platform?.toLowerCase() === 'ownly');
    const webSales = onlineSales.filter(
      (s) => s.platform?.toLowerCase() === 'web sales'
    );


    const zomatoIncome = zomatoSales.reduce((sum, s) => sum + this.calcService.getOnlineSalePayout(s), 0)
      + reportAdjustment.netPayout;
    const swiggyIncome = swiggySales.reduce((sum, s) => sum + this.calcService.getOnlineSalePayout(s), 0) + swiggyAdjustment.netPayout;
    const ownlyIncome = ownlySales.reduce((sum, s) => sum + this.calcService.getOnlineSalePayout(s), 0) + ownlyAdjustment.netPayout;
    const webSalesIncome = webSales.reduce((sum, s) => sum + this.calcService.getOnlineSalePayout(s), 0);
    const webSalesOrders = webSales.length;


    const regularExpenses = expenses.reduce((sum, e) => sum + e.amount, 0);
    const monthlyTotals = (range: { startDate: string; endDate: string }) => {
      const start = this.calcService.parseCalendarDate(range.startDate);
      const end = this.calcService.parseCalendarDate(range.endDate);
      const operational = this.calcService.getOperationalCostBreakdown(operationalExpenses, range)
        .reduce((sum, cost) => sum + cost.total, 0);
      const charges = platformCharges
        .filter(charge => ['zomato', 'swiggy', 'ownly'].includes((charge.platform || '').toLowerCase()))
        .reduce((sum, charge) => sum + this.calculateProportionalMonthlyExpense(
          charge.month, charge.year, charge.charges, start, end), 0);
      return { operational, charges };
    };
    const monthly = monthlyTotals(this.dateRange);
    const totalExpenses = regularExpenses + monthly.operational + monthly.charges;

    // Calculate offline expenses (cash payment method)
    const offlineExpenses = expenses
      .filter((e) => e.paymentMethod?.toLowerCase() === 'cash')
      .reduce((sum, e) => sum + e.amount, 0);

    // Calculate online expenses (card, online, upi, bank transfer)
    const onlineExpenses = expenses
      .filter((e) => {
        const method = e.paymentMethod?.toLowerCase() || '';
        return (
          method === 'online' ||
          method === 'card' ||
          method === 'upi' ||
          method === 'bank transfer'
        );
      })
      .reduce((sum, e) => sum + e.amount, 0);

    // Calculate Total Cash Collection from reconciliations
    // Sort by date
    const sortedRecs = reconciliations.sort(
      (a, b) => new Date(a.date).getTime() - new Date(b.date).getTime()
    );

    let totalCashCollection = 0;

    sortedRecs.forEach((rec, index) => {
      // Get offline expenses for this day
      const recDate = new Date(rec.date);
      const offlineExpensesForDay = expenses
        .filter((e) => {
          const expDate = new Date(e.date);
          return (
            expDate.toDateString() === recDate.toDateString() &&
            e.paymentMethod?.toLowerCase() === 'cash'
          );
        })
        .reduce((sum, e) => sum + e.amount, 0);

      if (index === 0) {
        // First day: (CashCounted - OpeningCash) + (CoinCounted - OpeningCoin) + OfflineExpenses
        const cashDifference =
          (rec.countedCash || 0) - (rec.openingCashBalance || 0);
        const coinDifference =
          (rec.countedCoins || 0) - (rec.openingCoinBalance || 0);
        totalCashCollection +=
          cashDifference + coinDifference + offlineExpensesForDay;
      } else {
        // Subsequent days: (CashCounted - OpeningCash) + (CoinCounted - OpeningCoin) + OfflineExpenses
        const cashDifference =
          (rec.countedCash || 0) - (rec.openingCashBalance || 0);
        const coinDifference =
          (rec.countedCoins || 0) - (rec.openingCoinBalance || 0);
        totalCashCollection +=
          cashDifference + coinDifference + offlineExpensesForDay;
      }
    });

    // Total online collection = sum of actualOnline from reconciliations
    const totalOnlineCollection = reconciliations.reduce(
      (sum, rec) => sum + (rec.actualOnline || 0),
      0
    );

    const onlineAndAppRevenue = zomatoSwiggyIncome + webSalesIncome;
    const subscriptionRevenue = subscriptions.payments.reduce((sum, p) => sum + p.amount, 0);
    const subscriptionPayments = subscriptions.payments.length;

    const totalRevenue = totalOfflineSales + onlineAndAppRevenue + subscriptionRevenue;

    // Calculate net profit/loss
    const netProfitLoss = totalRevenue - totalExpenses;
    const profitMargin =
      totalRevenue > 0 ? (netProfitLoss / totalRevenue) * 100 : 0;

    // Calculate previous period profit margin for growth comparison
    let profitMarginGrowth = 0;
    if (
      prevSales &&
      prevExpensesData &&
      prevOnlineSales
    ) {
      // Calculate previous period collections
      const previousMonthly = monthlyTotals(previousRange);
      const prevTotalExpenses = prevExpensesData.reduce(
        (sum, e) => sum + e.amount,
        0
      ) + previousMonthly.operational + previousMonthly.charges;

      const prevPlatformIncome = prevOnlineSales.filter((s) =>
        ['zomato', 'swiggy', 'ownly', 'web sales'].includes((s.platform || '').toLowerCase()))
        .reduce((sum, s) => sum + this.calcService.getOnlineSalePayout(s), 0)
        + this.calcService.getZomatoReportAdjustment(previousAdjustments, previousRange).netPayout
        + this.calcService.getOwnlyReportAdjustment(previousAdjustments, previousRange).netPayout
        + this.calcService.getSwiggyReportAdjustment(previousAdjustments, previousRange).netPayout;

      const prevTotalRevenue = prevSales.reduce((sum, sale) => sum + sale.totalAmount, 0) + prevPlatformIncome
        + previousSubscriptions.payments.reduce((sum, p) => sum + p.amount, 0);
      const prevNetProfitLoss = prevTotalRevenue - prevTotalExpenses;
      const prevProfitMargin =
        prevTotalRevenue > 0 ? (prevNetProfitLoss / prevTotalRevenue) * 100 : 0;

      // Calculate growth rate
      if (Math.abs(prevProfitMargin) > 0.01) {
        profitMarginGrowth =
          ((profitMargin - prevProfitMargin) / Math.abs(prevProfitMargin)) *
          100;
      }

    }

    this.earningsData = {
      // Offline sales (recorded sales amounts)
      totalOfflineSales,
      totalOnlineSalesPayment: onlineSalesPayment,
      totalCashSales: cashSales,

      // Online platform sales (Zomato/Swiggy)
      zomatoSwiggyIncome,
      zomatoSwiggyOrders,
      zomatoSwiggyDeductions,
      zomatoSwiggyDiscount,
      zomatoSwiggyPackaging,
      zomatoSwiggyFreebies,
      zomatoIncome,
      swiggyIncome,
      ownlyIncome,
      webSalesIncome,
      webSalesOrders,
      subscriptionRevenue,
      subscriptionPayments,
      zomatoReportAdjustment: reportAdjustment.netPayout,
      partialZomatoReports: reportAdjustment.partialReports,

      totalExpenses,
      regularExpenses,
      operationalExpenses: monthly.operational,
      platformCharges: monthly.charges,
      offlineExpenses,
      onlineExpenses,

      // Collections (actual collections from reconciliations)
      totalCashCollection,
      totalOnlineCollection,
      onlineAndAppRevenue,
      totalCollection: totalCashCollection + totalOnlineCollection,

      // PnL based on recorded sales, app order totals and platform payouts
      totalRevenue,
      netProfitLoss,
      profitMargin,
      profitMarginGrowth,
    };

  }

  /**
   * Calculate proportional amount for monthly expenses based on date range overlap
   * @param month - Month number (1-12)
   * @param year - Year
   * @param monthlyAmount - Total monthly expense amount
   * @param rangeStart - Start date of analytics range
   * @param rangeEnd - End date of analytics range
   * @returns Proportional amount for the date range
   */
  calculateProportionalMonthlyExpense(
    month: number,
    year: number,
    monthlyAmount: number,
    rangeStart: Date,
    rangeEnd: Date
  ): number {
    return this.calcService.calculateProportionalMonthlyExpense(month, year, monthlyAmount, rangeStart, rangeEnd);
  }

  // Customer Analytics Methods
  loadCustomerAnalytics() {
    this.customerLoading = true;

    // Load online sales for the date range
    this.http
      .get(
        `${environment.apiUrl}/online-sales/date-range?startDate=${this.dateRange.startDate}&endDate=${this.dateRange.endDate}&includeWebSales=true`
      )
      .toPromise()
      .then((response: any) => {
        const sales = response?.data || [];
        this.subscriptionEarnings = response?.subscriptionEarnings || emptySubscriptionEarnings();
        this.calculateCustomerAnalytics(sales);
        this.customerLoading = false;
      })
      .catch((err) => {
        console.error('Error loading customer analytics:', err);
        this.customerLoading = false;
      });
  }

  calculateCustomerAnalytics(sales: any[]) {
    const subscriptionSales = this.subscriptionEarnings.payments.map(p => ({ platform: 'Subscription', orderId: p.id,
      customerName: p.customerName, orderAt: `${p.date}T00:00:00+05:30`, payout: p.amount, billSubTotal: p.amount, orderedItems: [] }));
    // Filter sales with customer names
    const salesWithCustomers = [...sales, ...subscriptionSales].filter(
      (s) => s.customerName && s.customerName.trim() !== ''
    );

    if (salesWithCustomers.length === 0) {
      this.customerAnalytics = null;
      return;
    }

    // Group by customer name
    const customerMap = new Map<
      string,
      {
        displayName: string; // Keep original casing for display
        orders: number;
        totalSpent: number;
        totalDiscount: number;
        totalDeduction: number;
        ratings: number[];
        platforms: Set<string>;
        lastOrderDate: Date;
        items: string[];
      }
    >();

    salesWithCustomers.forEach((sale) => {
      // Normalize customer name: lowercase and remove extra spaces
      const normalizedName = sale.customerName
        .trim()
        .toLowerCase()
        .replace(/\s+/g, ' ');
      const displayName = sale.customerName.trim().replace(/\s+/g, ' '); // Keep original case but normalize spaces

      const existing = customerMap.get(normalizedName) || {
        displayName: displayName,
        orders: 0,
        totalSpent: 0,
        totalDiscount: 0,
        totalDeduction: 0,
        ratings: [] as number[],
        platforms: new Set<string>(),
        lastOrderDate: new Date(sale.orderAt),
        items: [] as string[],
      };

      const netPayout =
        (sale.billSubTotal || 0) +
        (sale.packagingCharges || 0) -
        (sale.discountAmount || 0) -
        (sale.platformDeduction || 0);

      existing.orders += 1;
      existing.totalSpent += netPayout;
      existing.totalDiscount += sale.discountAmount || 0;
      existing.totalDeduction += sale.platformDeduction || 0;
      if (sale.rating && sale.rating > 0) {
        existing.ratings.push(sale.rating);
      }
      const platformName = (sale.platform || '').toString().trim();
      if (platformName) {
        existing.platforms.add(platformName);
      }

      // Track last order date
      const orderDate = new Date(sale.orderAt);
      if (orderDate > existing.lastOrderDate) {
        existing.lastOrderDate = orderDate;
      }

      // Track items
      if (sale.orderedItems && Array.isArray(sale.orderedItems)) {
        sale.orderedItems.forEach((item: any) => {
          existing.items.push(item.itemName || item.name);
        });
      }

      customerMap.set(normalizedName, existing);
    });


    // Use the end date from the selected range for calculating days since last order
    const referenceDate = new Date(this.dateRange.endDate);

    // Convert to array and calculate metrics
    const customers = Array.from(customerMap.entries()).map(
      ([normalizedName, data]) => ({
        name: data.displayName, // Use the display name (original casing)
        orders: data.orders,
        totalSpent: data.totalSpent,
        avgOrderValue: data.totalSpent / data.orders,
        totalDiscount: data.totalDiscount,
        totalDeduction: data.totalDeduction,
        avgRating:
          data.ratings.length > 0
            ? data.ratings.reduce((sum, r) => sum + r, 0) / data.ratings.length
            : 0,
        platforms: Array.from(data.platforms),
        lastOrderDate: data.lastOrderDate,
        daysSinceLastOrder: Math.floor(
          (referenceDate.getTime() - data.lastOrderDate.getTime()) /
            (1000 * 60 * 60 * 24)
        ),
        favoriteItems: this.getTopItems(data.items, 3),
      })
    );


    // Sort by total spent
    customers.sort((a, b) => b.totalSpent - a.totalSpent);

    // Calculate summary stats
    const totalCustomers = customers.length;
    const totalOrders = salesWithCustomers.length;
    const avgOrdersPerCustomer = totalOrders / totalCustomers;
    const repeatCustomers = customers.filter((c) => c.orders > 1).length;
    const repeatRate = (repeatCustomers / totalCustomers) * 100;

    // Top customers
    const topCustomersBySpending = customers.slice(0, 10);
    const topCustomersByOrders = [...customers]
      .sort((a, b) => b.orders - a.orders)
      .slice(0, 10);
    const topRatedCustomers = customers
      .filter((c) => c.avgRating >= 4.5)
      .slice(0, 10);

    // Platform preference
    const platformCounts = {
      Zomato: customers.filter(
        (c) => c.platforms.length === 1 && c.platforms.includes('Zomato')
      ).length,
      Swiggy: customers.filter(
        (c) => c.platforms.length === 1 && c.platforms.includes('Swiggy')
      ).length,
      Ownly: customers.filter((c) => c.platforms.length === 1 && c.platforms.includes('Ownly')).length,
      Subscription: customers.filter((c) => c.platforms.length === 1 && c.platforms.includes('Subscription')).length,
      WebSales: customers.filter(
        (c) => c.platforms.length === 1 && c.platforms.includes('Web Sales')
      ).length,
      Both: customers.filter((c) => c.platforms.length > 1).length,
    };

    // Web Sales user tracking
    // Web sales users: customers who placed at least one website order.
    const webSalesUsers = customers.filter((c) => c.platforms.includes('Web Sales'));
    const webSalesOnlyUsers = customers.filter(
      (c) => c.platforms.length === 1 && c.platforms.includes('Web Sales')
    );
    const webSalesOrders = salesWithCustomers.filter(
      (s) => (s.platform || '').toString().trim().toLowerCase() === 'web sales'
    ).length;

    // Recent vs inactive customers
    const recentCustomers = customers.filter(
      (c) => c.daysSinceLastOrder <= 30
    ).length;
    const inactiveCustomers = customers.filter(
      (c) => c.daysSinceLastOrder > 60
    ).length;


    this.customerAnalytics = {
      totalCustomers,
      totalOrders,
      avgOrdersPerCustomer,
      repeatCustomers,
      repeatRate,
      topCustomersBySpending,
      topCustomersByOrders,
      topRatedCustomers,
      platformCounts,
      webSalesUsersCount: webSalesUsers.length,
      webSalesOnlyUsersCount: webSalesOnlyUsers.length,
      webSalesOrders,
      recentCustomers,
      inactiveCustomers,
      customers,
    };

    // Initialize filtered list with all customers
    this.filteredCustomersList = [...customers];

  }

  getTopItems(items: string[], limit: number): string[] {
    return this.calcService.getTopItems(items, limit);
  }

  private hasWebSalesPlatform(customer: any): boolean {
    const platforms = Array.isArray(customer?.platforms) ? customer.platforms : [];
    return platforms.some(
      (p: string) => (p || '').toString().trim().toLowerCase() === 'web sales'
    );
  }

  getWebSalesUsers(): any[] {
    if (!this.customerAnalytics || !this.customerAnalytics.customers) {
      return [];
    }

    return this.customerAnalytics.customers.filter((c: any) => this.hasWebSalesPlatform(c));
  }

  getTopWebSalesUsersBySpending(limit: number = 10): any[] {
    return [...this.getWebSalesUsers()]
      .sort((a: any, b: any) => b.totalSpent - a.totalSpent)
      .slice(0, limit);
  }

  getRepeatWebSalesUsers(limit?: number): any[] {
    const repeatUsers = this.getWebSalesUsers()
      .filter((c: any) => c.orders > 1)
      .sort((a: any, b: any) => b.orders - a.orders);

    return typeof limit === 'number' ? repeatUsers.slice(0, limit) : repeatUsers;
  }

  // Get all repeat customers (more than 1 order)
  getRepeatCustomers(): any[] {
    if (!this.customerAnalytics || !this.customerAnalytics.customers) {
      return [];
    }
    return this.customerAnalytics.customers
      .filter((c: any) => c.orders > 1)
      .sort((a: any, b: any) => b.orders - a.orders);
  }

  // Filter customers based on search and filter type
  filterCustomers() {
    if (!this.customerAnalytics || !this.customerAnalytics.customers) {
      this.filteredCustomersList = [];
      return;
    }

    let filtered = [...this.customerAnalytics.customers];

    // Apply search filter
    if (this.customerSearchTerm && this.customerSearchTerm.trim() !== '') {
      const searchLower = this.customerSearchTerm.toLowerCase().trim();
      filtered = filtered.filter((c: any) =>
        c.name.toLowerCase().includes(searchLower)
      );
    }

    // Apply type filter
    switch (this.customerFilterType) {
      case 'repeat':
        filtered = filtered.filter((c: any) => c.orders > 1);
        break;
      case 'single':
        filtered = filtered.filter((c: any) => c.orders === 1);
        break;
      case 'active':
        filtered = filtered.filter((c: any) => c.daysSinceLastOrder <= 30);
        break;
      case 'inactive':
        filtered = filtered.filter((c: any) => c.daysSinceLastOrder > 60);
        break;
      case 'web-sales-users':
        filtered = filtered.filter((c: any) => c.platforms.includes('Web Sales'));
        break;
      case 'web-sales-only':
        filtered = filtered.filter(
          (c: any) => c.platforms.length === 1 && c.platforms.includes('Web Sales')
        );
        break;
      default:
        // 'all' - no additional filter
        break;
    }

    this.filteredCustomersList = filtered;
  }

  // Get filtered customers list
  getFilteredCustomers(): any[] {
    if (
      this.filteredCustomersList.length === 0 &&
      this.customerAnalytics &&
      this.customerAnalytics.customers
    ) {
      // Initialize with all customers if not filtered yet
      this.filteredCustomersList = [...this.customerAnalytics.customers];
    }
    return this.filteredCustomersList;
  }

  // Outlets Overview Methods
  loadOutletsOverview() {
    // Don't load if outlets haven't been fetched yet
    if (this.outlets.length === 0) {
      return;
    }

    this.outletsLoading = true;

    // Headers to request all outlets data (empty string to override default outlet from JWT)
    const headers = new HttpHeaders().set('X-Outlet-Id', '');

    // Fetch data for all outlets
    Promise.all([
      // Sales data
      this.http
        .get<any>(
          `${environment.apiUrl}/sales/range?startDate=${this.dateRange.startDate}&endDate=${this.dateRange.endDate}`,
          { headers }
        )
        .toPromise(),
      // Online sales data
      this.http
        .get<any>(
          `${environment.apiUrl}/online-sales/date-range?startDate=${this.dateRange.startDate}&endDate=${this.dateRange.endDate}&includeWebSales=true`,
          { headers }
        )
        .toPromise(),
      // Expenses data
      this.http
        .get<any>(`${environment.apiUrl}/expenses`, { headers })
        .toPromise(),
      // Operational expenses
      this.http
        .get<any>(`${environment.apiUrl}/operational-expenses`, { headers })
        .toPromise(),
      // Platform charges
      this.http
        .get<any>(`${environment.apiUrl}/platform-charges`, { headers })
        .toPromise(),
    ])
      .then(([salesResponse, onlineSalesResponse, expensesResponse, operationalExpensesResponse, platformChargesResponse]) => {

        // Sales endpoint returns data directly (not wrapped)
        const allSales = Array.isArray(salesResponse) ? salesResponse : [];
        // Online sales endpoint wraps in { success, data }
        const allOnlineSales = Array.isArray(onlineSalesResponse?.data) ? onlineSalesResponse.data : [];
        // Expenses return arrays directly
        const allExpenses = Array.isArray(expensesResponse) ? expensesResponse : [];
        // Operational expenses return arrays directly
        const allOperationalExpenses = Array.isArray(operationalExpensesResponse) ? operationalExpensesResponse : [];
        // Platform charges wraps in { success, data }
        const allPlatformCharges = Array.isArray(platformChargesResponse?.data) ? platformChargesResponse.data : [];


        // Debug: Check unique outlet IDs in the data
        const salesOutletIds = [...new Set(allSales.map((s: any) => s.outletId || s.OutletId))];
        const onlineSalesOutletIds = [...new Set(allOnlineSales.map((s: any) => s.outletId || s.OutletId))];
        const expensesOutletIds = [...new Set(allExpenses.map((e: any) => e.outletId || e.OutletId))];
        const operationalExpensesOutletIds = [...new Set(allOperationalExpenses.map((e: any) => e.OutletId || e.outletId))];
        const platformChargesOutletIds = [...new Set(allPlatformCharges.map((p: any) => p.OutletId || p.outletId))];


        // Filter data by date range
        const startDate = getIstStartOfDay(this.dateRange.startDate);
        const endDate = getIstEndOfDay(this.dateRange.endDate);

        const filteredSales = allSales.filter((s: any) => {
          const saleDate = new Date(s.date);
          return saleDate >= startDate && saleDate <= endDate;
        });

        const filteredOnlineSales = allOnlineSales.filter((s: any) => {
          const saleDate = new Date(s.orderAt);
          return saleDate >= startDate && saleDate <= endDate;
        });

        const filteredExpenses = allExpenses.filter((e: any) => {
          const expenseDate = new Date(e.date);
          return expenseDate >= startDate && expenseDate <= endDate;
        });

        const filteredOperationalExpenses = allOperationalExpenses.filter((e: any) => {
          if (!e.Year && !e.year) return false;
          if (!e.Month && !e.month) return false;
          const year = e.Year || e.year;
          const month = e.Month || e.month;
          const expenseDate = new Date(year, month - 1, 1); // First day of the month
          return expenseDate >= startDate && expenseDate <= endDate;
        });

        // Platform charges are monthly, so filter by month/year range
        const filteredPlatformCharges = allPlatformCharges.filter((p: any) => {
          const year = p.year || p.Year;
          const month = p.month || p.Month;
          if (!year || !month) return false;
          const chargeDate = new Date(year, month - 1, 1); // First day of the month
          return chargeDate >= startDate && chargeDate <= endDate;
        });


        // Calculate totals across all outlets
        this.allOutletSubscriptionEarnings = onlineSalesResponse?.subscriptionEarnings || emptySubscriptionEarnings();
        this.calculateOutletsOverview(
          filteredSales,
          filteredOnlineSales,
          filteredExpenses,
          filteredOperationalExpenses,
          filteredPlatformCharges
        );

        this.outletsLoading = false;
      })
      .catch((err) => {
        console.error('Error loading outlets overview:', err);
        this.outletsLoading = false;
      });
  }

  calculateOutletsOverview(
    sales: any[],
    onlineSales: any[],
    expenses: any[],
    operationalExpenses: any[],
    platformCharges: any[]
  ) {

    // Calculate offline sales total
    const offlineSalesTotal = sales.reduce((sum, sale) => sum + (sale.totalAmount || 0), 0);

    // Calculate online sales totals
    let onlineSalesTotal = 0;
    let platformChargesTotal = 0;
    let platformDeductionsTotal = 0;

    onlineSales.forEach((sale) => {
      const billSubTotal = sale.billSubTotal || 0;
      const packagingCharges = sale.packagingCharges || 0;
      const discountAmount = sale.discountAmount || 0;
      const platformDeduction = sale.platformDeduction || 0;

      const netPayout = billSubTotal + packagingCharges - discountAmount - platformDeduction;
      onlineSalesTotal += netPayout;
      platformDeductionsTotal += platformDeduction;
    });

    // Calculate platform charges (Charges field with capital C)
    platformCharges.forEach((charge) => {
      platformChargesTotal += charge.Charges || charge.charges || 0;
    });

    // Calculate total revenue
    const subscriptionRevenue = this.allOutletSubscriptionEarnings.payments.reduce((sum, p) => sum + p.amount, 0);
    const totalRevenue = offlineSalesTotal + onlineSalesTotal + subscriptionRevenue;

    // Calculate expenses
    const offlineExpensesTotal = expenses.reduce((sum, exp) => sum + (exp.amount || 0), 0);
    const operationalExpensesTotal = operationalExpenses.reduce(
      (sum, exp) => sum + (exp.TotalOperationalCost || exp.totalOperationalCost || 0),
      0
    );
    const totalExpenses =
      offlineExpensesTotal + operationalExpensesTotal + platformChargesTotal;

    // Calculate net profit
    const netProfit = totalRevenue - totalExpenses;
    const profitMargin = totalRevenue > 0 ? (netProfit / totalRevenue) * 100 : 0;


    // Calculate breakdown by outlet
    const outletBreakdown = this.calculateOutletBreakdown(
      sales,
      onlineSales,
      expenses,
      operationalExpenses,
      platformCharges
    );

    this.outletsOverview = {
      totalRevenue,
      offlineSales: offlineSalesTotal,
      onlineSales: onlineSalesTotal,
      subscriptionRevenue,
      totalExpenses,
      offlineExpenses: offlineExpensesTotal,
      operationalExpenses: operationalExpensesTotal,
      platformCharges: platformChargesTotal,
      platformDeductions: platformDeductionsTotal,
      netProfit,
      profitMargin,
      outletCount: this.outlets.length,
    };

    this.outletEarningsBreakdown = outletBreakdown;

  }

  calculateOutletBreakdown(
    sales: any[],
    onlineSales: any[],
    expenses: any[],
    operationalExpenses: any[],
    platformCharges: any[]
  ): any[] {

    const breakdown = this.outlets.map((outlet) => {

      // Try different property name variations for outlet ID
      const outletIdValue = outlet._id || outlet.id || outlet.Id || outlet.outletId || outlet.OutletId;
      const outletNameValue = outlet.name || outlet.Name || outlet.outletName || outlet.OutletName;
      const outletLocationValue = outlet.location || outlet.Location || outlet.address || outlet.Address || 'N/A';


      // Filter data for this outlet - check all possible field name variations
      const outletSales = sales.filter((s: any) => {
        const saleOutletId = s.outletId || s.OutletId;
        return saleOutletId === outletIdValue;
      });

      const outletOnlineSales = onlineSales.filter((s: any) => {
        const saleOutletId = s.outletId || s.OutletId;
        return saleOutletId === outletIdValue;
      });

      const outletExpenses = expenses.filter((e: any) => {
        const expenseOutletId = e.outletId || e.OutletId;
        return expenseOutletId === outletIdValue;
      });

      const outletOperationalExpenses = operationalExpenses.filter((e: any) => {
        const expenseOutletId = e.OutletId || e.outletId;
        return expenseOutletId === outletIdValue;
      });

      const outletPlatformCharges = platformCharges.filter((p: any) => {
        const chargeOutletId = p.OutletId || p.outletId;
        return chargeOutletId === outletIdValue;
      });


      // Log sample IDs to debug
      if (sales.length > 0 && outletSales.length === 0) {
      }

      // Calculate offline sales
      const offlineSalesTotal = outletSales.reduce((sum: number, s: any) => sum + (s.totalAmount || 0), 0);

      // Calculate online sales
      let onlineSalesTotal = 0;
      let platformDeductionsTotal = 0;
      outletOnlineSales.forEach((sale: any) => {
        const billSubTotal = sale.billSubTotal || 0;
        const packagingCharges = sale.packagingCharges || 0;
        const discountAmount = sale.discountAmount || 0;
        const platformDeduction = sale.platformDeduction || 0;

        const netPayout = billSubTotal + packagingCharges - discountAmount - platformDeduction;
        onlineSalesTotal += netPayout;
        platformDeductionsTotal += platformDeduction;
      });

      const subscriptionRevenue = this.allOutletSubscriptionEarnings.payments.filter(p => p.outletId === outletIdValue).reduce((sum, p) => sum + p.amount, 0);
      const totalRevenue = offlineSalesTotal + onlineSalesTotal + subscriptionRevenue;

      // Calculate expenses
      const offlineExpensesTotal = outletExpenses.reduce((sum: number, e: any) => sum + (e.amount || 0), 0);
      const operationalExpensesTotal = outletOperationalExpenses.reduce(
        (sum: number, e: any) => sum + (e.TotalOperationalCost || e.totalOperationalCost || 0),
        0
      );
      const platformChargesTotal = outletPlatformCharges.reduce(
        (sum: number, p: any) => sum + (p.Charges || p.charges || 0),
        0
      );
      const totalExpenses = offlineExpensesTotal + operationalExpensesTotal + platformChargesTotal;

      // Calculate profit
      const netProfit = totalRevenue - totalExpenses;
      const profitMargin = totalRevenue > 0 ? (netProfit / totalRevenue) * 100 : 0;


      return {
        outletId: outletIdValue,
        outletName: outletNameValue,
        location: outletLocationValue,
        totalRevenue,
        offlineSales: offlineSalesTotal,
        onlineSales: onlineSalesTotal,
        subscriptionRevenue,
        totalExpenses,
        offlineExpenses: offlineExpensesTotal,
        operationalExpenses: operationalExpensesTotal,
        platformCharges: platformChargesTotal,
        platformDeductions: platformDeductionsTotal,
        netProfit,
        profitMargin,
      };
    });

    // Sort by total revenue descending
    return breakdown.sort((a, b) => b.totalRevenue - a.totalRevenue);
  }

  trackByIndex(index: number): number { return index; }
  trackByName(index: number, item: any): string { return item.name; }
}
