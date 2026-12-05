import { TestBed } from '@angular/core/testing';
import { HttpClient } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { BehaviorSubject, of, Subject, throwError } from 'rxjs';
import { AdminWebSalesComponent } from './admin-web-sales.component';
import { Order, OrderService } from '../../services/order.service';
import { DeliveryPartnerService } from '../../services/delivery-partner.service';
import { DineInService } from '../../services/dine-in.service';
import { MenuItem, MenuService } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';

describe('AdminWebSalesComponent reconciliation item picker', () => {
  let component: AdminWebSalesComponent;
  let orderService: jasmine.SpyObj<OrderService>;
  let http: jasmine.SpyObj<HttpClient>;
  let dineIn: jasmine.SpyObj<DineInService>;
  let menu: jasmine.SpyObj<MenuService>;
  let menuUpdates: BehaviorSubject<boolean>;
  let outletId: string;
  const menuItem: MenuItem = {
    id: 'menu-1',
    name: 'Coffee',
    categoryId: 'drinks',
    categoryName: 'Drinks',
    onlinePrice: 100,
    shopSellingPrice: 80,
    variants: [{ variantName: 'Large', price: 90 }]
  };
  const order: Order = {
    id: 'order-1', userId: 'user-1', username: 'guest',
    items: [{ menuItemId: 'old', name: 'Tea', quantity: 2, price: 50, total: 100 }],
    subtotal: 100, tax: 0, total: 100, status: 'delivered',
    paymentStatus: 'paid', paymentMethod: 'cash_at_counter',
    createdAt: '2026-11-08T12:00:00Z', updatedAt: '2026-11-08T12:00:00Z'
  };
  const collection = { upi: 80, cash: 30, other: 0, unallocated: 0,
    total: 110, unknownAmountOrders: 0, sessionMethods: { session: ['upi-qr', 'cash_at_counter'] },
    sessionPayments: { session: { sessionId: 'session', tableNumber: 'T1', grandTotal: 110,
      paymentStatus: 'paid', cash: 30, upi: 80, other: 0, unallocated: 0, total: 110 } } };

  beforeEach(() => {
    outletId = 'outlet-1';
    menuUpdates = new BehaviorSubject(false);
    orderService = jasmine.createSpyObj<OrderService>('OrderService', ['adminReconcileOrder', 'getUpiReconciliationReport']);
    http = jasmine.createSpyObj<HttpClient>('HttpClient', ['get']);
    dineIn = jasmine.createSpyObj<DineInService>('DineInService', ['confirmPayment', 'getActiveTables', 'getSlaAlerts', 'getDayEndOpenTables']);
    menu = jasmine.createSpyObj<MenuService>('MenuService', ['getMenuItems'], { menuItemsRefresh$: menuUpdates });
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: OrderService, useValue: orderService },
        { provide: HttpClient, useValue: http },
        { provide: DineInService, useValue: dineIn },
        { provide: DeliveryPartnerService, useValue: {} },
        { provide: MenuService, useValue: menu },
        { provide: OutletService, useValue: { getSelectedOutletId: () => outletId, selectedOutlet$: of(null) } },
        { provide: UIStore, useValue: { warning: jasmine.createSpy('warning'), success: jasmine.createSpy('success'), error: jasmine.createSpy('error') } }
      ]
    });
    component = TestBed.runInInjectionContext(() => new AdminWebSalesComponent(
      orderService, {} as DeliveryPartnerService, dineIn,
      menu, http
    ));
    component.menuCatalog = [menuItem];
  });

  it('adds a selected item with the catalog price and variant to the draft', () => {
    component.openReconcileItemPicker(order, new Event('click'));
    expect(component.getReconcileDraft(order).items.length).toBe(1);
    component.selectReconcileItem(menuItem);

    const items = component.getReconcileDraft(order).items;
    expect(items.length).toBe(2);
    expect(items[1]).toEqual(jasmine.objectContaining({
      menuItemId: 'menu-1', name: 'Coffee', menuItemSearch: 'Coffee',
      quantity: 1, baseUnitPrice: 80, selectedVariantName: 'Large'
    }));
    expect(component.menuPickerOrder).toBeNull();
  });

  it('cancels without adding an empty row', () => {
    component.openReconcileItemPicker(order, new Event('click'));
    component.menuPickerSearch = 'Coffee';
    component.closeReconcileItemPicker();
    expect(component.getReconcileDraft(order).items.length).toBe(1);
    expect(component.menuPickerSearch).toBe('');
  });

  it('changes an existing row without changing its quantity', () => {
    const row = component.getReconcileDraft(order).items[0];
    component.openReconcileItemPicker(order, new Event('click'), row);
    component.selectReconcileItem(menuItem);
    expect(component.getReconcileDraft(order).items.length).toBe(1);
    expect(row.name).toBe('Coffee');
    expect(row.quantity).toBe(2);
    expect(row.baseUnitPrice).toBe(80);
  });

  it('filters by name, category and ID and supports no matches', () => {
    expect(component.getFilteredMenuCatalog('drink')).toEqual([menuItem]);
    expect(component.getFilteredMenuCatalog('menu-1')).toEqual([menuItem]);
    expect(component.getFilteredMenuCatalog('coffee')).toEqual([menuItem]);
    expect(component.getFilteredMenuCatalog('missing')).toEqual([]);
  });

  it('filters the overview by item category, source and search together', () => {
    component.startDate = '2026-11-08';
    component.endDate = '2026-11-08';
    component.orders = [
      { ...order, orderType: 'dine-in', createdAtIsUtc: true },
      { ...order, id: 'order-2', orderType: 'pickup', createdAtIsUtc: true,
        items: [{ menuItemId: 'coffee', name: 'Coffee', categoryName: 'Drinks', quantity: 1, price: 80, total: 80 }] }
    ];
    component.refreshOverview();
    component.overviewCategory = 'Drinks';
    component.overviewMode = 'Takeaway';
    component.itemSearchTerm = 'coffee';
    component.refreshOverviewItems();

    expect(component.overviewItems.map(item => item.name)).toEqual(['Coffee']);
    component.itemSearchTerm = 'tea';
    component.refreshOverviewItems();
    expect(component.overviewItems).toEqual([]);
  });

  it('defaults to today in IST and requests only that day on initial loading', async () => {
    jasmine.clock().install();
    jasmine.clock().mockDate(new Date('2026-11-30T18:35:00Z'));
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    try {
      const view = fixture.componentInstance;
      http.get.and.returnValues(of([]), of([]), of(collection));
      await view.loadDashboardData();
      fixture.detectChanges();
      expect(http.get.calls.allArgs()[1][0]).toContain('startDate=2026-12-01&endDate=2026-12-01');
      expect(http.get.calls.allArgs()[2][0]).toContain('from=2026-12-01&to=2026-12-01');
      const selected: HTMLButtonElement = fixture.nativeElement.querySelector('.date-presets button.selected');
      expect(selected.textContent?.trim()).toBe('Today');
    } finally {
      fixture.destroy();
      jasmine.clock().uninstall();
    }
  });

  it('loads all selected-period pages, including more than 5000 orders', async () => {
    component.startDate = '2026-11-08';
    component.endDate = '2026-11-08';
    const pages = Array.from({ length: 11 }, (_, page) =>
      of(Array.from({ length: page < 10 ? 500 : 1 }, (_, i) => ({
        ...order, id: `${page}-${i}`, createdAtIsUtc: true
      }))));
    http.get.and.returnValues(of([]), ...pages, of(collection));

    await component.loadDashboardData();

    expect(http.get.calls.count()).toBe(13);
    expect(component.overview.orders).toBe(5001);
    expect(http.get.calls.allArgs()[1][0]).toContain('startDate=2026-11-08');
    expect(http.get.calls.allArgs()[1][0]).toContain('includeTotalCount=false');
    expect(http.get.calls.allArgs()[0][0]).toContain('/manage/delivery-partners?includeTest=true');
    expect(component.dashboardAvailable).toBeTrue();
    expect(component.collection?.total).toBe(110);
  });

  it('marks the dashboard unavailable for a malformed response', async () => {
    spyOn(console, 'error');
    http.get.and.returnValues(of([]), of({ success: true }));

    await component.loadDashboardData();

    expect(component.dashboardAvailable).toBeFalse();
    expect(http.get.calls.count()).toBe(2);
    expect(TestBed.inject(UIStore).error).toHaveBeenCalled();
  });

  it('keeps orders visible when collection data fails to load', async () => {
    spyOn(console, 'error');
    component.startDate = component.endDate = '2026-11-08';
    http.get.and.returnValues(of([]),
      of([{ ...order, createdAtIsUtc: true }]), throwError(() => new Error('unavailable')));

    await component.loadDashboardData();

    expect(component.dashboardAvailable).toBeTrue();
    expect(component.overview.orders).toBe(1);
    expect(component.collection).toBeNull();
    expect(component.collectionLoading).toBeFalse();
    expect(TestBed.inject(UIStore).warning).toHaveBeenCalled();
  });

  it('displays UTC and legacy wall-clock order times in IST across midnight', () => {
    expect(component.formatDate('2026-11-08T18:35:00Z', true)).toBe('9 Nov 2026, 12:05 am');
    expect(component.formatDate('2026-11-09T00:05:00Z', false)).toBe('9 Nov 2026, 12:05 am');
  });

  it('ignores a late response from an earlier date range', async () => {
    const oldPage = new Subject<Order[]>();
    component.startDate = '2026-11-08';
    component.endDate = '2026-11-08';
    http.get.and.returnValues(of([]), oldPage,
      of([]),
      of([{ ...order, id: 'new', createdAt: '2026-11-09T12:00:00Z', createdAtIsUtc: true }]),
      of(collection));
    const first = component.loadDashboardData();
    await Promise.resolve();
    expect(oldPage.observed).toBeTrue();
    component.startDate = component.endDate = '2026-11-09';
    await component.loadDashboardData();
    expect(oldPage.observed).toBeFalse();
    oldPage.next([{ ...order, createdAtIsUtc: true }]);
    oldPage.complete();
    await first;

    expect(component.orders.map(item => item.id)).toEqual(['new']);
    expect(component.overview.orderValue).toBe(100);
  });

  it('excludes cancelled orders from detailed item totals', () => {
    component.orders = [order, { ...order, id: 'cancelled', status: 'cancelled' }];
    expect(component.totalItemsSold).toBe(2);
    expect(component.matchedItemsRevenue).toBe(100);
  });

  it('does not rescan order items for repeated analytics bindings and refreshes after reconciliation', () => {
    let reads = 0;
    const recorded = { ...order };
    Object.defineProperty(recorded, 'items', { get: () => { reads++; return order.items; } });
    component.orders = [recorded];
    for (let i = 0; i < 20; i++) {
      expect(component.totalItemsSold).toBe(2);
      expect(component.topSellingItem?.name).toBe('Tea');
      expect(component.matchedItemsRevenue).toBe(100);
    }
    expect(reads).toBe(1);
    const corrected = { ...order, items: [{ ...order.items[0], quantity: 3, total: 150 }] };
    component.orders = [corrected];
    expect(component.totalItemsSold).toBe(3);
    expect(component.matchedItemsRevenue).toBe(150);
    corrected.items[0].quantity = 4;
    corrected.items[0].total = 200;
    component.refreshOverview();
    expect(component.totalItemsSold).toBe(4);
    expect(component.matchedItemsRevenue).toBe(200);
  });

  it('bounds listed session rounds without truncating matching values or full session payments', () => {
    component.collection = collection;
    component.reconciliationOrders = Array.from({ length: 121 }, (_, index) =>
      ({ ...order, id: `round-${index}`, dineInSessionId: 'session' }));
    expect(component.pagedOrderSessionGroups[0].orders.length).toBe(50);
    component.setOrderPage(3);
    const group = component.pagedOrderSessionGroups[0];
    expect(group.orders.length).toBe(21);
    expect(group.matchingOrdersCount).toBe(121);
    expect(group.orderValue).toBe(12100);
    expect(group.payment?.total).toBe(110);
    component.searchTerm = 'round-120';
    expect(component.pagedOrderSessionGroups[0].orders.map(item => item.id)).toEqual(['round-120']);
    expect(component.orderPage).toBe(1);
  });

  it('renders at most 50 order rows and supports paging to the remaining orders', () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    const view = fixture.componentInstance;
    view.dashboardAvailable = true;
    view.orders = view.reconciliationOrders = Array.from({ length: 5001 }, (_, index) =>
      ({ ...order, id: `order-${index}` }));
    view.initializeDrafts();
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelectorAll('.order-row').length).toBe(50);
    const buttons = element.querySelectorAll<HTMLButtonElement>('.order-pagination button');
    buttons[1].click();
    fixture.detectChanges();
    expect(element.querySelectorAll('.order-row').length).toBe(50);
    expect(element.querySelector('.order-pagination')?.textContent).toContain('Page 2 of 101');
    view.setOrderPage(101);
    fixture.detectChanges();
    expect(element.querySelectorAll('.order-row').length).toBe(1);
    expect(view.totalItemsSold).toBe(10002);
    fixture.destroy();
  });

  it('leaves detailed statistics uninstantiated until their archive is opened', () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    fixture.componentInstance.dashboardAvailable = true;
    fixture.componentInstance.orders = [order];
    fixture.detectChanges();
    const archive: HTMLDetailsElement = fixture.nativeElement.querySelector('.detail-archive');
    expect(archive.querySelector('.kpi-grid')).toBeNull();
    archive.open = true;
    archive.dispatchEvent(new Event('toggle'));
    fixture.detectChanges();
    expect(archive.querySelector('.kpi-grid')).not.toBeNull();
    archive.open = false;
    archive.dispatchEvent(new Event('toggle'));
    fixture.detectChanges();
    expect(archive.querySelector('.kpi-grid')).toBeNull();
    fixture.destroy();
  });

  it('loads sections concurrently and makes orders ready without waiting for the menu', async () => {
    const items = new Subject<MenuItem[]>();
    menu.getMenuItems.and.returnValue(items);
    const upi = spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    const tables = spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    const signals = spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();
    http.get.and.returnValues(of([]), of([order]), of(collection));
    const loading = component.loadData();
    expect(items.observed).toBeTrue();
    expect(component.menuLoading).toBeTrue();
    expect(upi).toHaveBeenCalled();
    expect(tables).toHaveBeenCalled();
    expect(signals).toHaveBeenCalled();
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(component.dashboardAvailable).toBeTrue();
    expect(component.loading).toBeFalse();
    items.next([menuItem]);
    items.complete();
    await loading;
    expect(component.menuLoading).toBeFalse();
    http.get.and.returnValues(of([]), of([order]), of(collection));
    await component.loadData();
    expect(menu.getMenuItems).toHaveBeenCalledTimes(1);
  });

  it('cancels outstanding order, partner and menu reads when destroyed', async () => {
    const items = new Subject<MenuItem[]>();
    const partners = new Subject<unknown[]>();
    const orders = new Subject<Order[]>();
    menu.getMenuItems.and.returnValue(items);
    http.get.and.returnValues(partners, orders);
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();
    const loading = component.loadData();
    expect(orders.observed && partners.observed && items.observed).toBeTrue();
    component.ngOnDestroy();
    await loading;
    expect(orders.observed || partners.observed || items.observed).toBeFalse();
    expect(component.dashboardAvailable).toBeFalse();
  });

  it('keeps orders available when delivery partner loading fails', async () => {
    spyOn(console, 'error');
    http.get.and.returnValues(throwError(() => new Error('unavailable')), of([order]), of(collection));
    await component.loadDashboardData();
    expect(component.dashboardAvailable).toBeTrue();
    expect(component.availablePartners).toEqual([]);
    expect(TestBed.inject(UIStore).warning).toHaveBeenCalled();
  });

  it('makes orders ready while a slow partner request is still pending', async () => {
    const partners = new Subject<unknown[]>();
    menu.getMenuItems.and.returnValue(of([menuItem]));
    http.get.and.returnValues(partners, of([order]), of(collection));
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();
    await component.loadData();
    expect(component.loading).toBeFalse();
    expect(component.dashboardAvailable).toBeTrue();
    expect(partners.observed).toBeTrue();
    component.ngOnDestroy();
    expect(partners.observed).toBeFalse();
  });

  it('invalidates the menu cache on menu updates and outlet changes', async () => {
    const updated = { ...menuItem, name: 'Updated Coffee' };
    menu.getMenuItems.and.returnValues(of([menuItem]), of([updated]), of([menuItem]));
    http.get.and.returnValues(
      of([]), of([order]), of(collection),
      of([]), of([order]), of(collection),
      of([]), of([order]), of(collection)
    );
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();
    component.ngOnInit();
    await component.loadData();
    menuUpdates.next(true);
    expect(component.menuCatalog[0].name).toBe('Updated Coffee');
    await component.loadData();
    expect(menu.getMenuItems).toHaveBeenCalledTimes(2);
    outletId = 'outlet-2';
    await component.loadData();
    expect(menu.getMenuItems).toHaveBeenCalledTimes(3);
    expect(component.menuCatalog[0].name).toBe('Coffee');
    component.ngOnDestroy();
  });

  it('clears previous-outlet operational data while replacement requests are pending', async () => {
    const alerts = new Subject<{ alerts: unknown[] }>();
    const tables = new Subject<unknown>();
    dineIn.getSlaAlerts.and.returnValue(alerts);
    dineIn.getDayEndOpenTables.and.returnValue(tables);
    dineIn.getActiveTables.and.returnValue(of([]));
    component.dineInSlaAlerts = [{ orderId: 'old-outlet' }];
    component.dayEndOpenTables = [{ id: 'old-outlet' }];
    component.dayEndOutstandingAmount = 100;
    component.slaAlertsAvailable = component.openTablesAvailable = true;
    const loading = component.loadDineInOperationalSignals();
    expect(component.dineInSlaAlerts).toEqual([]);
    expect(component.dayEndOpenTables).toEqual([]);
    expect(component.dayEndOutstandingAmount).toBe(0);
    expect(component.slaAlertsAvailable || component.openTablesAvailable).toBeFalse();
    component.ngOnDestroy();
    await loading;
  });

  it('collapses item quantities while keeping summaries, search and export available', () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    const view = fixture.componentInstance;
    view.dashboardAvailable = true;
    view.orders = [order];
    const exportCsv = spyOn(view, 'exportItemAnalyticsCsv');
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const panel = element.querySelector<HTMLElement>('#item-analytics')!;
    const toggle = panel.querySelector<HTMLButtonElement>('.item-quantity-toggle')!;
    const details = panel.querySelector<HTMLElement>('#item-quantity-details')!;
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(details.hidden).toBeFalse();
    toggle.click();
    fixture.detectChanges();
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(details.hidden).toBeTrue();
    expect(details.querySelector('tbody')).toBeNull();
    expect(panel.querySelector('.recon-summary-grid')?.textContent).toContain('Total Sold (Match)');
    expect(panel.querySelector('.filters input')).not.toBeNull();
    panel.querySelector<HTMLButtonElement>('.filters button')!.click();
    expect(exportCsv).toHaveBeenCalled();
    view.itemSearchTerm = 'Tea';
    fixture.detectChanges();
    toggle.click();
    fixture.detectChanges();
    expect(details.hidden).toBeFalse();
    expect(details.querySelector('tbody')?.textContent).toContain('Tea');
    expect(view.itemSearchTerm).toBe('Tea');
    toggle.click();
    fixture.detectChanges();
    spyOn(panel, 'scrollIntoView');
    view.scrollToSection('item-analytics');
    fixture.detectChanges();
    expect(details.hidden).toBeFalse();
    fixture.destroy();
  });

  it('shows recorded payment types for standalone and split table payments', () => {
    component.collection = collection;
    expect(component.formatPaymentMethod({ ...order, paymentMethod: 'upi-qr' })).toBe('UPI');
    expect(component.formatPaymentMethod({ ...order, paymentMethod: 'cod' })).toBe('Cash / COD');
    expect(component.formatPaymentMethod({ ...order, dineInSessionId: 'session' })).toBe('UPI + Cash');
  });

  it('groups session rounds together while keeping standalone orders and separate table visits distinct', () => {
    component.collection = collection;
    component.reconciliationOrders = [
      { ...order, id: 'round-1', dineInSessionId: 'session', total: 40, tableNumber: 'T1' },
      { ...order, id: 'takeaway', orderType: 'pickup', total: 10 },
      { ...order, id: 'round-2', dineInSessionId: 'session', total: 70, tableNumber: 'T1' },
      { ...order, id: 'other-visit', dineInSessionId: 'another-session', tableNumber: 'T1' }
    ];

    const groups = component.orderSessionGroups;

    expect(groups.length).toBe(3);
    expect(groups[0].orders.map(item => item.id)).toEqual(['round-1', 'round-2']);
    expect(groups[0].orderValue).toBe(110);
    expect(groups[0].payment?.cash).toBe(30);
    expect(groups[0].payment?.upi).toBe(80);
    expect(groups[1].sessionId).toBeNull();
    expect(groups[2].payment).toBeNull();
    component.toggleSessionGroup(groups[0].key);
    expect(component.collapsedSessions.has(groups[0].key)).toBeTrue();
    component.toggleSessionGroup(groups[0].key);
    expect(component.collapsedSessions.has(groups[0].key)).toBeFalse();
  });

  it('groups merged sessions and preserves the full payment breakdown when orders are filtered', () => {
    const payment = collection.sessionPayments.session;
    component.collection = { ...collection, sessionPayments: { session: payment, old: payment } };
    component.reconciliationOrders = [
      { ...order, id: 'one', dineInSessionId: 'old', total: 40 },
      { ...order, id: 'two', dineInSessionId: 'session', total: 70, status: 'pending' }
    ];
    expect(component.orderSessionGroups.length).toBe(1);
    component.statusFilter = 'pending';
    const group = component.orderSessionGroups[0];
    expect(group.orders.map(item => item.id)).toEqual(['two']);
    expect(group.orderValue).toBe(70);
    expect(group.payment?.total).toBe(110);
    component.statusFilter = 'all';
    component.searchTerm = 'old';
    expect(component.orderSessionGroups[0].orders.map(item => item.id)).toEqual(['one']);
  });

  it('renders session payment amounts once and retains order actions when expanded', () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    const view = fixture.componentInstance;
    view.dashboardAvailable = true;
    view.collection = collection;
    view.orders = view.reconciliationOrders = [
      { ...order, id: 'round-1', dineInSessionId: 'session' },
      { ...order, id: 'round-2', dineInSessionId: 'session' },
      { ...order, id: 'takeaway', orderType: 'pickup' }
    ];
    view.initializeDrafts();
    fixture.detectChanges();

    const element: HTMLElement = fixture.nativeElement;
    const header = element.querySelector<HTMLElement>('.session-group-row')!;
    expect(header.querySelector('.session-metric.cash')?.textContent).toContain('₹30.00');
    expect(header.querySelector('.session-metric.upi')?.textContent).toContain('₹80.00');
    const body = header.parentElement!;
    expect(body.querySelectorAll('tr').length).toBe(3);
    expect(body.textContent).toContain('Reconcile');
    header.querySelector('button')!.click();
    fixture.detectChanges();
    expect(body.querySelectorAll('tr').length).toBe(1);
    expect(element.querySelectorAll('.session-group-row').length).toBe(1);
    fixture.destroy();
  });

  it('preserves an existing packaging charge in reconciliation drafts', () => {
    expect(component.getReconcileDraft({ ...order, packagingCharge: 25 }).packagingCharge).toBe(25);
    expect(component.getReconcileDraft({ ...order, id: 'missing' }).packagingCharge).toBeNull();
  });

  it('separates special-discount badges, item quantities and payable values while retaining row actions', () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    const view = fixture.componentInstance;
    const staffOrder = { ...order, orderType: 'dine-in', dineInSessionId: 'session',
      isStaffOrder: true, staffDiscountAmount: 19.8, discountAmount: 19.8, subtotal: 99, total: 79.2,
      items: [
        { menuItemId: 'tea', name: 'Milk Tea', quantity: 1, price: 50, total: 50 },
        { menuItemId: 'fries', name: 'Classic French Fries', quantity: 1, price: 49, total: 49 }
      ] };
    view.dashboardAvailable = true;
    view.collection = collection;
    view.orders = view.reconciliationOrders = [staffOrder];
    view.initializeDrafts();
    const saveStatus = spyOn(view, 'updateOrderStatus');
    const reconcile = spyOn(view, 'toggleReconcilePanel');
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const row = element.querySelector<HTMLElement>('.order-row')!;
    expect(row.querySelector('.staff-discount-chip')?.textContent).toContain('20% off');
    expect(row.querySelectorAll('.order-item-list li').length).toBe(2);
    expect(row.querySelector('.order-payable')?.textContent).toBe('₹79.20');
    expect(row.querySelector('.order-staff-saving')?.textContent).toContain('₹19.80');
    expect(row.querySelector('.order-payment-method')?.textContent).toContain('Session payment');
    expect(row.querySelector('select')?.getAttribute('aria-label')).toContain('Status for order');
    row.querySelector<HTMLButtonElement>('.save-status-action')!.click();
    row.querySelector<HTMLButtonElement>('.reconcile-action')!.click();
    expect(saveStatus).toHaveBeenCalledWith(staffOrder);
    expect(reconcile).toHaveBeenCalledWith(staffOrder);
    view.orders = view.reconciliationOrders = [{ ...staffOrder, isStaffOrder: false, staffDiscountAmount: 0,
      isFamilyOrder: true, familyDiscountAmount: 29.7, discountAmount: 29.7, total: 69.3 }];
    view.initializeDrafts();
    fixture.detectChanges();
    const familyRow = element.querySelector<HTMLElement>('.order-row')!;
    expect(familyRow.querySelector('.family-discount-chip')?.textContent).toContain('30% off');
    expect(familyRow.querySelector('.order-family-saving')?.textContent).toContain('₹29.70');
    expect(familyRow.querySelector('.order-payable')?.textContent).toBe('₹69.30');
    fixture.destroy();
  });

  it('keeps labelled mobile order cards within their container with usable controls', () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    const view = fixture.componentInstance;
    view.dashboardAvailable = true;
    view.orders = view.reconciliationOrders = [{ ...order, orderType: 'pickup', isStaffOrder: true,
      staffDiscountAmount: 20, discountAmount: 20, total: 80 }];
    view.initializeDrafts();
    const element: HTMLElement = fixture.nativeElement;
    const mobile = window.matchMedia('(max-width: 900px)').matches;
    if (mobile) {
      element.style.display = 'block';
      element.style.width = '360px';
    }
    fixture.detectChanges();
    const row = element.querySelector<HTMLElement>('.order-row')!;
    expect(getComputedStyle(row).display).toBe(mobile ? 'grid' : 'table-row');
    expect(row.querySelectorAll('td[data-label]').length).toBe(11);
    expect(row.querySelector<HTMLSelectElement>('.status-select')!.getBoundingClientRect().height).toBeGreaterThanOrEqual(mobile ? 44 : 36);
    if (mobile) expect(row.scrollWidth).toBeLessThanOrEqual(row.clientWidth + 1);
    fixture.destroy();
  });

  it('uses the recorded payment method for a fully paid table order instead of dine-in tab', () => {
    component.collection = {
      ...collection,
      sessionMethods: { session: ['upi-qr'] }
    };
    const linkedOrder: Order = { ...order, dineInSessionId: 'session', paymentMethod: 'dine_in_tab' };
    expect(component.getReconcileDraft(linkedOrder).paymentMethod).toBe('upi-qr');
  });

  it('previews and submits staff pricing instead of old discounts and manual overrides', () => {
    const takeaway = { ...order, orderType: 'pickup', packagingCharge: 10, discountAmount: 5, loyaltyDiscountAmount: 5 };
    const draft = component.getReconcileDraft(takeaway);
    draft.reason = 'Correct staff designation';
    draft.manualSubtotalOverride = 1;
    draft.manualTotalOverride = 1;
    component.setReconcileStaffOrder(takeaway, true);
    expect(draft.manualSubtotalOverride).toBeNull();
    expect(draft.manualTotalOverride).toBeNull();
    expect(component.getReconcileStaffDiscount(takeaway)).toBe(22);
    expect(component.getReconcilePreviewTotal(takeaway)).toBe(88);
    draft.items[0].quantity = 3;
    expect(component.getReconcileStaffDiscount(takeaway)).toBe(32);
    expect(component.getReconcilePreviewTotal(takeaway)).toBe(128);
    orderService.adminReconcileOrder.and.returnValue(new Subject<Order>());
    component.submitReconciliation(takeaway);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1]).toEqual(jasmine.objectContaining({
      isStaffOrder: true, discountAmount: undefined, loyaltyDiscountAmount: undefined,
      manualSubtotalOverride: undefined, manualTotalOverride: undefined
    }));
    component.setReconcileStaffOrder(takeaway, false);
    expect(component.getReconcilePreviewTotal(takeaway)).toBe(160);
    component.submitReconciliation(takeaway);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1]).toEqual(jasmine.objectContaining({
      isStaffOrder: false, discountAmount: 0, loyaltyDiscountAmount: 0
    }));
  });

  it('recalculates HAPPY10 from recorded eligibility and does not submit stale manual discount values', () => {
    const happyOrder: Order = { ...order, orderType: 'pickup', couponCode: 'HAPPY10', discountAmount: 10, total: 90,
      items: [{ ...order.items[0], happyHourEligible: true }] };
    const draft = component.getReconcileDraft(happyOrder);
    draft.reason = 'Correct Happy Hour quantities';
    draft.items[0].quantity = 4;
    draft.manualTotalOverride = 1;
    draft.manualSubtotalOverride = 1;
    expect(component.getReconcileHappyHourDiscount(happyOrder)).toBe(20);
    expect(component.getReconcilePreviewTotal(happyOrder)).toBe(180);
    orderService.adminReconcileOrder.and.returnValue(new Subject<Order>());
    component.submitReconciliation(happyOrder);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1]).toEqual(jasmine.objectContaining({
      discountAmount: undefined, loyaltyDiscountAmount: undefined,
      manualSubtotalOverride: undefined, manualTotalOverride: undefined, clearCouponAndLoyalty: false
    }));
    component.setReconcileClearCoupon(happyOrder, true);
    expect(component.keepsReconcileHappyHour(happyOrder)).toBeFalse();
    expect(draft.discountAmount).toBe(0);
    expect(draft.loyaltyDiscountAmount).toBe(0);
  });

  it('excludes newly added combos and marks unverifiable HAPPY10 previews for server calculation', () => {
    const happyOrder: Order = { ...order, couponCode: 'HAPPY10',
      items: [{ ...order.items[0], happyHourEligible: true }] };
    const draft = component.getReconcileDraft(happyOrder);
    const combo: MenuItem = { ...menuItem, subCategoryId: 'combos', subCategoryName: 'COMBOS' };
    component.menuCatalog = [combo];
    draft.items.push({ menuItemId: combo.id, name: combo.name, quantity: 1, baseUnitPrice: 300, selectedAddOns: [] });
    expect(component.getReconcileHappyHourDiscount(happyOrder)).toBe(10);
    expect(component.getReconcilePreviewTotal(happyOrder)).toBe(390);
    component.menuCatalog = [{ ...combo, subCategoryName: undefined }];
    expect(component.getReconcilePreviewTotal(happyOrder)).toBeNull();
  });

  it('shows the server reconciliation error even when the service wraps HttpErrorResponse', () => {
    const draft = component.getReconcileDraft(order);
    draft.reason = 'Correct order quantities';
    const message = 'Cannot verify HAPPY10 eligibility for the edited items.';
    orderService.adminReconcileOrder.and.returnValue(throwError(() => ({
      status: 409, message: 'Wrapped conflict', originalError: { error: { error: message } }
    })));
    component.submitReconciliation(order);
    expect(TestBed.inject(UIStore).error).toHaveBeenCalledWith(message);
    expect(component.saving).toBeFalse();
  });

  it('renders exclusive Staff and Family reconciliation choices and updates the preview and disabled controls', async () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    const view = fixture.componentInstance;
    const takeaway = { ...order, orderType: 'pickup', packagingCharge: 10 };
    view.dashboardAvailable = true;
    view.orders = view.reconciliationOrders = [takeaway];
    view.initializeDrafts();
    view.expandedReconcileOrderId = takeaway.id;
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const checkbox = element.querySelector<HTMLInputElement>('.reconcile-staff-order')!;
    expect(checkbox.checked).toBeFalse();
    checkbox.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(view.getReconcileDraft(takeaway).isStaffOrder).toBeTrue();
    expect(element.querySelector('.reconcile-footer .preview')?.textContent).toContain('Staff Discount: ₹22.00');
    expect(element.querySelector('.reconcile-footer .preview')?.textContent).toContain('Preview Total: ₹88.00');
    const family = element.querySelector<HTMLInputElement>('.reconcile-family-order')!;
    family.click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(checkbox.checked).toBeFalse();
    expect(view.getReconcileDraft(takeaway).isFamilyOrder).toBeTrue();
    expect(element.querySelector('.reconcile-footer .preview')?.textContent).toContain('Family Discount: ₹33.00');
    expect(element.querySelector('.reconcile-footer .preview')?.textContent).toContain('Preview Total: ₹77.00');
    expect(element.querySelectorAll('input[type="number"]:disabled').length).toBe(4);
    fixture.destroy();
  });

  it('switches staff to family to normal pricing without retaining old discounts or manual overrides', () => {
    const takeaway = { ...order, orderType: 'pickup', packagingCharge: 10,
      isStaffOrder: true, staffDiscountAmount: 22, discountAmount: 22, loyaltyDiscountAmount: 5 };
    const draft = component.getReconcileDraft(takeaway);
    draft.reason = 'Correct family designation';
    draft.manualSubtotalOverride = 1;
    draft.manualTotalOverride = 1;
    component.setReconcileFamilyOrder(takeaway, true);
    expect(draft.isStaffOrder).toBeFalse();
    expect(draft.manualSubtotalOverride).toBeNull();
    expect(draft.manualTotalOverride).toBeNull();
    expect(component.getReconcileDiscount(takeaway)).toBe(33);
    expect(component.getReconcilePreviewTotal(takeaway)).toBe(77);
    draft.items[0].quantity = 3;
    expect(component.getReconcileFamilyDiscount(takeaway)).toBe(48);
    expect(component.getReconcilePreviewTotal(takeaway)).toBe(112);
    orderService.adminReconcileOrder.and.returnValue(new Subject<Order>());
    component.submitReconciliation(takeaway);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1]).toEqual(jasmine.objectContaining({
      isStaffOrder: false, isFamilyOrder: true, discountAmount: undefined, loyaltyDiscountAmount: undefined,
      manualSubtotalOverride: undefined, manualTotalOverride: undefined
    }));
    component.setReconcileFamilyOrder(takeaway, false);
    expect(component.getReconcilePreviewTotal(takeaway)).toBe(160);
    component.submitReconciliation(takeaway);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1]).toEqual(jasmine.objectContaining({
      isStaffOrder: false, isFamilyOrder: false, discountAmount: 0, loyaltyDiscountAmount: 0
    }));
  });

  it('reloads family savings and collected values after family reconciliation', async () => {
    component.startDate = component.endDate = '2026-11-08';
    const takeaway = { ...order, orderType: 'pickup', createdAtIsUtc: true };
    const corrected = { ...takeaway, isFamilyOrder: true, familyDiscountAmount: 30, discountAmount: 30, total: 70 };
    component.getReconcileDraft(takeaway).reason = 'Correct historical family order';
    component.setReconcileFamilyOrder(takeaway, true);
    orderService.adminReconcileOrder.and.returnValue(of(corrected));
    http.get.and.returnValues(of([]), of([corrected]),
      of({ ...collection, cash: 70, upi: 0, total: 70, sessionMethods: {}, sessionPayments: {} }));
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();
    component.submitReconciliation(takeaway);
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(component.overview.familyOrders).toBe(1);
    expect(component.overview.familyDiscounts).toBe(30);
    expect(component.overview.discounts).toBe(30);
    expect(component.overview.orderValue).toBe(70);
    expect(component.collection?.total).toBe(70);
  });

  it('reloads staff discount KPIs, order values and collections after applying staff reconciliation', async () => {
    component.startDate = component.endDate = '2026-11-08';
    const takeaway = { ...order, orderType: 'pickup', createdAtIsUtc: true };
    const corrected = { ...takeaway, isStaffOrder: true, staffDiscountAmount: 20, discountAmount: 20, total: 80 };
    component.getReconcileDraft(takeaway).reason = 'Correct historical staff order';
    component.setReconcileStaffOrder(takeaway, true);
    orderService.adminReconcileOrder.and.returnValue(of(corrected));
    http.get.and.returnValues(of([]), of([corrected]),
      of({ ...collection, cash: 80, upi: 0, total: 80, sessionMethods: {}, sessionPayments: {} }));
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();
    component.submitReconciliation(takeaway);
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(component.overview.staffOrders).toBe(1);
    expect(component.overview.staffDiscounts).toBe(20);
    expect(component.overview.discounts).toBe(20);
    expect(component.overview.orderValue).toBe(80);
    expect(component.overview.paidOrderValue).toBe(80);
    expect(component.collection?.total).toBe(80);
  });

  it('refreshes operational outstanding balances after confirming a table payment', () => {
    dineIn.confirmPayment.and.returnValue(of({ message: 'confirmed', session: {
      sessionId: 'session', outletId: 'outlet-1', outletName: 'Cafe', tableNumber: 'T1',
      status: 'paid', paymentStatus: 'paid', amountPaid: 100, amountDue: 0,
      paymentEntries: [], voidRequests: [], timeline: [], rounds: [], totalItemsCount: 1,
      subtotal: 100, discountAmount: 0, loyaltyPointsUsed: 0, loyaltyDiscountAmount: 0,
      taxAmount: 0, grandTotal: 100, createdAt: '', canAddItems: false, canRequestBill: false
    } }));
    const pending = spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    const signals = spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();
    const dashboard = spyOn(component, 'loadDashboardData').and.resolveTo();
    component.confirmDineInPayment({ id: 'session', tableNumber: 'T1', roundsCount: 1,
      subtotal: 100, grandTotal: 100, createdAt: '', minutesActive: 0, status: 'active', paymentStatus: 'pending_cash' });
    expect(pending).toHaveBeenCalled();
    expect(signals).toHaveBeenCalled();
    expect(dashboard).toHaveBeenCalled();
  });

  it('applies inclusive date presets and opens the missed-order workflow', () => {
    spyOn(component, 'onDateRangeChange').and.resolveTo();
    component.setDateRange(7);
    const start = Date.parse(`${component.startDate}T00:00:00Z`);
    const end = Date.parse(`${component.endDate}T00:00:00Z`);
    expect((end - start) / 86400000).toBe(6);
    expect(component.onDateRangeChange).toHaveBeenCalledWith(true);

    const scroll = spyOn(component, 'scrollToSection');
    component.openMissedOrder();
    expect(component.showAddMissedOrderPanel).toBeTrue();
    expect(scroll).toHaveBeenCalledWith('web-order-management');
  });

  it('refreshes dine-in balances after reconciling an order', async () => {
    const dineInOrder: Order = { ...order, orderType: 'dine-in' };
    component.getReconcileDraft(dineInOrder).reason = 'Correct items';
    orderService.adminReconcileOrder.and.returnValue(of(dineInOrder));
    spyOn(component, 'loadDashboardData').and.resolveTo();
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    const pending = spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    const signals = spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();

    component.submitReconciliation(dineInOrder);
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(orderService.adminReconcileOrder).toHaveBeenCalledWith(
      dineInOrder.id, jasmine.objectContaining({ createdAt: undefined })
    );
    expect(pending).toHaveBeenCalled();
    expect(signals).toHaveBeenCalled();
    expect(component.saving).toBeFalse();
  });

  it('submits the created time when it was intentionally changed', async () => {
    const dineInOrder: Order = { ...order, orderType: 'dine-in' };
    const draft = component.getReconcileDraft(dineInOrder);
    draft.reason = 'Correct time';
    draft.createdAt = '2026-11-09T12:30';
    orderService.adminReconcileOrder.and.returnValue(of(dineInOrder));
    spyOn(component, 'loadDashboardData').and.resolveTo();
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();

    component.submitReconciliation(dineInOrder);
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1].createdAt).toBeDefined();
  });

  it('requests full-session payment correction for method changes and explicit historical repairs', () => {
    const linkedOrder = { ...order, dineInSessionId: 'session' };
    const draft = component.getReconcileDraft(linkedOrder);
    draft.reason = 'Correct historical collection method';
    orderService.adminReconcileOrder.and.returnValue(new Subject<Order>());

    component.submitReconciliation(linkedOrder);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1].reconcileSessionPaymentMethod).toBeFalse();
    draft.paymentMethod = 'upi-qr';
    component.submitReconciliation(linkedOrder);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1].reconcileSessionPaymentMethod).toBeTrue();
    draft.paymentMethod = order.paymentMethod;
    draft.reconcileSessionPaymentMethod = true;
    component.submitReconciliation(linkedOrder);
    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1].reconcileSessionPaymentMethod).toBeTrue();
  });

  it('reloads corrected historical payment totals and session summaries after reconciliation', async () => {
    component.startDate = component.endDate = '2026-11-08';
    const linkedOrder = { ...order, dineInSessionId: 'session', createdAtIsUtc: true };
    component.collection = collection;
    const corrected = {
      ...collection, cash: 0, upi: 110,
      sessionMethods: { session: ['upi-qr'] },
      sessionPayments: { session: { ...collection.sessionPayments.session, cash: 0, upi: 110 } }
    };
    const draft = component.getReconcileDraft(linkedOrder);
    draft.reason = 'Correct historical Cash to UPI';
    draft.paymentMethod = 'upi-qr';
    orderService.adminReconcileOrder.and.returnValue(of({ ...linkedOrder, paymentMethod: 'upi-qr' }));
    http.get.and.returnValues(of([]),
      of([{ ...linkedOrder, paymentMethod: 'upi-qr' }]), of(corrected));
    spyOn(component, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(component, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(component, 'loadDineInOperationalSignals').and.resolveTo();

    component.submitReconciliation(linkedOrder);
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(component.collection?.cash).toBe(0);
    expect(component.collection?.upi).toBe(110);
    expect(component.collection?.total).toBe(110);
    expect(component.orderSessionGroups[0].payment?.upi).toBe(110);
    expect(component.formatPaymentMethod(linkedOrder)).toBe('UPI');
    expect(component.saving).toBeFalse();
  });

  it('displays and searches the reconciled customer name while retaining the username fallback', async () => {
    const fixture = TestBed.createComponent(AdminWebSalesComponent);
    const view = fixture.componentInstance;
    const original = { ...order, orderType: 'pickup', createdAtIsUtc: true };
    const corrected = { ...original, customerName: 'Updated customer' };
    view.dashboardAvailable = true;
    view.startDate = view.endDate = '2026-11-08';
    view.orders = view.reconciliationOrders = [original];
    view.initializeDrafts();
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector('.order-customer-cell strong')?.textContent).toBe(original.username);
    const draft = view.getReconcileDraft(original);
    draft.reason = 'Correct historical customer name';
    draft.customerName = corrected.customerName;
    orderService.adminReconcileOrder.and.returnValue(of(corrected));
    http.get.and.returnValues(of([]), of([corrected]), of(collection));
    spyOn(view, 'loadUpiReconciliationReport').and.resolveTo();
    spyOn(view, 'loadPendingDineInPayments').and.resolveTo();
    spyOn(view, 'loadDineInOperationalSignals').and.resolveTo();

    view.submitReconciliation(original);
    await new Promise(resolve => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(orderService.adminReconcileOrder.calls.mostRecent().args[1].customerName).toBe(corrected.customerName);
    expect(element.querySelector('.order-customer-cell strong')?.textContent).toBe(corrected.customerName);
    view.searchTerm = '  UPDATED CUSTOMER  ';
    fixture.detectChanges();
    expect(view.filteredOrders.map(item => item.id)).toEqual([original.id]);
    expect(element.querySelector('.order-customer-cell strong')?.textContent).toBe(corrected.customerName);
    expect(view.orders[0].username).toBe(original.username);
    fixture.destroy();
  });
});
