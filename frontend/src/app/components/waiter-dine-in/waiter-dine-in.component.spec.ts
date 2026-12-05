import { TestBed } from '@angular/core/testing';
import { of, Subject, throwError } from 'rxjs';
import { WaiterDineInComponent } from './waiter-dine-in.component';
import { CafeTableService, CafeTableFloorView } from '../../services/cafe-table.service';
import { DineInService, DineInSessionOrder } from '../../services/dine-in.service';
import { MenuService, MenuItem } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { HappyHourCouponService } from '../../services/happy-hour-coupon.service';
import { DineInBill, TableDiscountType } from '../../models/dine-in.model';
import { Component, EventEmitter, Output } from '@angular/core';
import { WaiterTakeawayComponent } from '../waiter-takeaway/waiter-takeaway.component';

@Component({ selector: 'app-waiter-takeaway', standalone: true, template: '' })
class TakeawayStubComponent {
  @Output() readyCountChange = new EventEmitter<number>();
}

describe('WaiterDineInComponent customer attribution', () => {
  let component: WaiterDineInComponent;
  let dineIn: jasmine.SpyObj<DineInService>;
  let tables: jasmine.SpyObj<CafeTableService>;
  let happyHour: jasmine.SpyObj<HappyHourCouponService>;
  const summary = { total: 1, free: 1, occupied: 0, billRequested: 0, cleaning: 0, outOfService: 0 };
  const menuItem: MenuItem = {
    id: 'item-1', name: 'Tea', categoryId: 'drinks', onlinePrice: 20, shopSellingPrice: 20
  };
  const table = (tableNumber: string, customerName?: string): CafeTableFloorView => ({
    tableNumber, customerName, capacity: 4, sortOrder: 1, isActive: true,
    housekeepingStatus: 'available', status: 'free', roundsCount: 0, grandTotal: 0, amountDue: 0
  });
  const round = (orderId: string, status = 'pending'): DineInSessionOrder => ({
    orderId, tableNumber: 'T1', roundNumber: 1, status,
    kotReprintCount: 0, createdAt: '2026-10-24T00:00:00Z', total: 20,
    itemCount: 1, items: [], canCancelKot: status === 'pending'
  });
  const bill = (type: TableDiscountType = 'none', overrides: Partial<DineInBill> = {}): DineInBill => ({
    sessionId: 's1', outletId: 'outlet-1', outletName: 'Cafe', tableNumber: 'T1',
    tableDiscountType: type, status: 'active', paymentStatus: 'unpaid', amountPaid: 0,
    amountDue: 100, paymentEntries: [], voidRequests: [], timeline: [], rounds: [],
    totalItemsCount: 1, subtotal: 100, discountAmount: type === 'happy10' ? 10 : 0,
    loyaltyPointsUsed: 0, loyaltyDiscountAmount: 0, taxAmount: 0, grandTotal: 100,
    createdAt: '', canAddItems: true, canRequestBill: true, ...overrides
  });

  beforeEach(() => {
    dineIn = jasmine.createSpyObj<DineInService>('DineInService',
      ['placeWaiterDineInOrder', 'cancelDineInKot', 'getDineInSessionOrders', 'getPendingQrDineInOrders',
        'getStaffSessionBill', 'setTableDiscount']);
    dineIn.getStaffSessionBill.and.returnValue(of(bill()));
    dineIn.setTableDiscount.and.callFake((_table, _outlet, type, items) => {
      const subtotal = items.reduce((sum, item) => sum + 20 * item.quantity, 0);
      const discount = subtotal * (type === 'staff' ? .2 : type === 'family' ? .3 : type === 'happy10' ? .1 : 0);
      const session = bill(type);
      dineIn.getStaffSessionBill.and.returnValue(of(session));
      return of({ discountType: type, roundSubtotal: subtotal, roundDiscountAmount: discount,
        roundTotal: subtotal - discount, session });
    });
    dineIn.placeWaiterDineInOrder.and.returnValue(of({ message: 'Sent' }));
    dineIn.cancelDineInKot.and.returnValue(of({ message: 'KOT cancelled', orderId: 'o1' }));
    dineIn.getDineInSessionOrders.and.returnValue(of({ orders: [] }));
    dineIn.getPendingQrDineInOrders.and.returnValue(of({ orders: [] }));
    happyHour = jasmine.createSpyObj<HappyHourCouponService>('HappyHourCouponService', ['availability', 'quote']);
    happyHour.availability.and.returnValue(of({ available: true }));
    happyHour.quote.and.returnValue(of({ subtotal: 20, discountAmount: 2, total: 18 }));
    tables = jasmine.createSpyObj<CafeTableService>('CafeTableService', ['getFloor']);
    tables.getFloor.and.returnValue(of({ tables: [], summary }));
    TestBed.configureTestingModule({
      providers: [
        { provide: DineInService, useValue: dineIn },
        { provide: CafeTableService, useValue: tables },
        { provide: HappyHourCouponService, useValue: happyHour },
        { provide: MenuService, useValue: { getMenuItems: () => of([menuItem]) } },
        { provide: OutletService, useValue: {
          getPublicOutlets: () => of([]),
          getSelectedOutletId: () => 'outlet-1',
          getSelectedOutlet: () => ({ isActive: true, settings: { acceptsDineIn: true } })
        } }
      ]
    });
    TestBed.overrideComponent(WaiterDineInComponent, {
      remove: { imports: [WaiterTakeawayComponent] },
      add: { imports: [TakeawayStubComponent] }
    });
    component = TestBed.runInInjectionContext(() => new WaiterDineInComponent());
    component.tables = [table('T1'), table('T2', 'Existing customer')];
  });

  afterEach(() => component.ngOnDestroy());

  it('restores the table selection and switches all rounds rather than only the draft', () => {
    component.tables[0] = { ...table('T1'), sessionId: 's1', status: 'occupied' };
    dineIn.getStaffSessionBill.and.returnValue(of(bill('staff')));
    component.selectTable('T1');
    component.addToCart(menuItem);
    expect(component.isStaffOrder).toBeTrue();
    expect(component.cartTotal).toBe(16);
    component.toggleOrderDiscount('family');
    expect(dineIn.setTableDiscount).toHaveBeenCalledWith('T1', 'outlet-1', 'family', jasmine.any(Array));
    expect(component.isStaffOrder).toBeFalse();
    expect(component.isFamilyOrder).toBeTrue();
    expect(component.cartTotal).toBe(14);
    component.toggleOrderDiscount('family');
    expect(component.tableDiscountType).toBe('none');
    expect(component.cartTotal).toBe(20);
    expect(dineIn.setTableDiscount.calls.mostRecent().args[2]).toBe('none');
  });

  it('directly switches Staff to HAPPY10, requotes changed drafts and removes the whole-table coupon', () => {
    component.tables[0] = { ...table('T1'), sessionId: 's1', status: 'occupied' };
    dineIn.getStaffSessionBill.and.returnValue(of(bill('staff')));
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.happyHourAvailable = true;
    component.applyHappyHour();
    expect(component.tableDiscountType).toBe('happy10');
    expect(component.isStaffOrder).toBeFalse();
    expect(component.isFamilyOrder).toBeFalse();
    expect(component.cartTotal).toBe(18);
    component.changeQuantity(component.cart[0], 1);
    expect(component.happyHourSelected).toBeTrue();
    expect(component.happyHourDiscount).toBe(4);
    expect(component.cartTotal).toBe(36);
    component.removeHappyHour();
    expect(dineIn.setTableDiscount.calls.mostRecent().args[2]).toBe('none');
    expect(component.happyHourSelected).toBeFalse();
    expect(component.cartTotal).toBe(40);
  });

  it('retains table HAPPY10 outside its application window and submits a zero-discount combo draft', () => {
    component.tables[0] = { ...table('T1'), sessionId: 's1', status: 'occupied' };
    dineIn.getStaffSessionBill.and.returnValue(of(bill('happy10')));
    dineIn.setTableDiscount.and.returnValue(of({
      discountType: 'happy10', roundSubtotal: 20, roundDiscountAmount: 0,
      roundTotal: 20, session: bill('happy10')
    }));
    component.selectTable('T1');
    component.addToCart({ ...menuItem, id: 'combo' });
    expect(component.happyHourSelected).toBeTrue();
    expect(component.happyHourDiscount).toBe(0);
    expect(component.canSubmit).toBeTrue();
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder).toHaveBeenCalledWith(jasmine.objectContaining({
      tableDiscountType: 'happy10', couponCode: 'HAPPY10', expectedHappyHourDiscount: 0,
      expectedHappyHourSubtotal: 20, expectedHappyHourTotal: 20
    }));
  });

  it('blocks payment-conflicted switches and keeps the old discount when a switch fails', () => {
    component.tables[0] = { ...table('T1'), sessionId: 's1', status: 'occupied' };
    dineIn.getStaffSessionBill.and.returnValue(of(bill('staff', { paymentStatus: 'pending_cash' })));
    component.selectTable('T1');
    component.toggleOrderDiscount('family');
    expect(dineIn.setTableDiscount).not.toHaveBeenCalled();
    dineIn.getStaffSessionBill.and.returnValue(of(bill('staff')));
    component.selectTable('T1');
    dineIn.setTableDiscount.and.returnValue(throwError(() => ({ error: { error: 'The table changed' } })));
    component.toggleOrderDiscount('family');
    expect(component.tableDiscountType).toBe('staff');
    expect(component.isFamilyOrder).toBeFalse();
    expect(component.errorMessage).toContain('table changed');
    expect(dineIn.setTableDiscount).toHaveBeenCalledTimes(1);
  });

  it('does not restore a late whole-table discount response on another table', () => {
    component.tables[0] = { ...table('T1'), sessionId: 's1', status: 'occupied' };
    const pending = new Subject<{
      discountType: TableDiscountType; roundSubtotal: number; roundDiscountAmount: number;
      roundTotal: number; session: DineInBill | null;
    }>();
    dineIn.setTableDiscount.and.returnValue(pending);
    component.selectTable('T1');
    component.toggleOrderDiscount('family');
    component.selectTable('T2');
    pending.next({ discountType: 'family', roundSubtotal: 0, roundDiscountAmount: 0,
      roundTotal: 0, session: bill('family') });
    expect(component.selectedTableNumber).toBe('T2');
    expect(component.tableDiscountType).toBeNull();
    expect(component.isFamilyOrder).toBeFalse();
  });

  it('does not repeatedly requote HAPPY10 after a failed table discount request', () => {
    component.tables[0] = { ...table('T1'), sessionId: 's1', status: 'occupied' };
    dineIn.getStaffSessionBill.and.returnValue(of(bill('happy10')));
    dineIn.setTableDiscount.and.returnValue(throwError(() => ({ error: { error: 'Eligibility unavailable' } })));
    component.selectTable('T1');
    component.addToCart(menuItem);
    expect(dineIn.setTableDiscount).toHaveBeenCalledTimes(1);
    expect(component.canSubmit).toBeFalse();
    expect(component.errorMessage).toContain('Eligibility unavailable');
  });

  it('clears the HAPPY10 preview when a floor refresh restores a different table discount', () => {
    component.tables[0] = { ...table('T1'), sessionId: 's1', status: 'occupied' };
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.happyHourAvailable = true;
    component.applyHappyHour();
    dineIn.getStaffSessionBill.and.returnValue(of(bill('family')));
    tables.getFloor.and.returnValue(of({ tables: component.tables, summary }));
    component.ngOnInit();
    expect(component.isFamilyOrder).toBeTrue();
    expect(component.happyHourSelected).toBeFalse();
    expect(component.happyHourDiscount).toBe(0);
    expect(component.cartTotal).toBe(14);
    expect(component.canSubmit).toBeTrue();
  });

  it('quotes dine-in pricing, previews savings and submits the reviewed HAPPY10 amounts', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.happyHourAvailable = true;
    component.applyHappyHour();
    expect(happyHour.quote).toHaveBeenCalledWith('outlet-1', [{
      menuItemId: 'item-1', quantity: 1, selectedVariantName: undefined, selectedAddOnNames: []
    }], 'dine-in');
    expect(component.cartTotal).toBe(18);
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder).toHaveBeenCalledWith(jasmine.objectContaining({
      couponCode: 'HAPPY10', expectedHappyHourDiscount: 2,
      expectedHappyHourSubtotal: 20, expectedHappyHourTotal: 18
    }));
    expect(component.happyHourDiscount).toBe(0);
  });

  it('clears HAPPY10 for quantity changes and mutually exclusive staff/family choices', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.happyHourAvailable = true;
    component.applyHappyHour();
    component.changeQuantity(component.cart[0], 1);
    expect(component.happyHourDiscount).toBe(0);
    component.changeQuantity(component.cart[0], -1);
    for (const discount of ['staff', 'family'] as const) {
      component.applyHappyHour();
      component.toggleOrderDiscount(discount);
      expect(component.happyHourDiscount).toBe(0);
      happyHour.quote.calls.reset();
      component.applyHappyHour();
      expect(happyHour.quote).toHaveBeenCalled();
      expect(component.isStaffOrder).toBeFalse();
      expect(component.isFamilyOrder).toBeFalse();
      expect(component.happyHourSelected).toBeTrue();
    }
  });

  it('blocks expiry, stale prices and submission while a quote is in flight', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.happyHourAvailable = true;
    const pending = new Subject<{ subtotal: number; discountAmount: number; total: number }>();
    happyHour.quote.and.returnValue(pending);
    component.applyHappyHour();
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder).not.toHaveBeenCalled();
    pending.next({ subtotal: 20, discountAmount: 2, total: 18 });
    component.happyHourAvailable = false;
    component.submitOrder();
    expect(component.errorMessage).toContain('expired');
    expect(dineIn.placeWaiterDineInOrder).not.toHaveBeenCalled();
    component.happyHourAvailable = true;
    component.cart[0].menuItem = { ...menuItem, dineInPrice: 25 };
    expect(component.canSubmit).toBeFalse();
    component.clearHappyHour();
    component.applyHappyHour();
    pending.next({ subtotal: 20, discountAmount: 2, total: 18 });
    expect(component.happyHourDiscount).toBe(0);
    expect(component.errorMessage).toContain('prices changed');
  });

  it('ignores a late quote after switching away and back to the same table', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.happyHourAvailable = true;
    const pending = new Subject<{ subtotal: number; discountAmount: number; total: number }>();
    happyHour.quote.and.returnValue(pending);
    component.applyHappyHour();
    component.selectTable('T2');
    component.selectTable('T1');
    pending.next({ subtotal: 20, discountAmount: 2, total: 18 });
    expect(component.happyHourDiscount).toBe(0);
    expect(component.errorMessage).toContain('changed');
  });

  it('surfaces combo eligibility and table validation errors without sending an order', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.happyHourAvailable = true;
    happyHour.quote.and.returnValue(throwError(() => ({ error: { error: 'HAPPY10 requires eligible non-combo items' } })));
    component.applyHappyHour();
    expect(component.errorMessage).toContain('non-combo');
    expect(component.happyHourDiscount).toBe(0);
    happyHour.quote.and.returnValue(of({ subtotal: 20, discountAmount: 2, total: 18 }));
    component.applyHappyHour();
    dineIn.placeWaiterDineInOrder.and.returnValue(throwError(() => ({ error: { error: 'Resolve existing payments before applying HAPPY10' } })));
    component.submitOrder();
    expect(component.errorMessage).toContain('existing payments');
    expect(component.cart.length).toBe(1);
  });

  it('renders styled Happy Hour controls that fit the cart and show their disabled state', () => {
    const fixture = TestBed.createComponent(WaiterDineInComponent);
    fixture.componentInstance.tables = [table('T1')];
    fixture.componentInstance.selectTable('T1');
    fixture.componentInstance.addToCart(menuItem);
    fixture.detectChanges();
    const button: HTMLButtonElement = fixture.nativeElement.querySelector('.happy-hour-button');
    const panel: HTMLElement = button.closest('.happy-hour-panel')!;
    const discountButtons: NodeListOf<HTMLButtonElement> = fixture.nativeElement.querySelectorAll('.staff-order-button');
    const staffBounds = discountButtons[0].getBoundingClientRect();
    const familyBounds = discountButtons[1].getBoundingClientRect();
    expect(familyBounds.top - staffBounds.bottom).toBeCloseTo(12, 0);
    expect(button.getBoundingClientRect().top - familyBounds.bottom).toBeCloseTo(12, 0);
    for (const width of [240, 340]) {
      panel.style.width = `${width}px`;
      expect(button.getBoundingClientRect().width).toBeLessThanOrEqual(width + 1);
      expect(button.getBoundingClientRect().height).toBeGreaterThanOrEqual(44);
      expect(button.scrollWidth).toBeLessThanOrEqual(button.clientWidth);
      expect(getComputedStyle(button).borderRadius).toBe('10px');
    }
    fixture.componentInstance.happyHourAvailable = false;
    fixture.detectChanges();
    expect(button.disabled).toBeTrue();
    fixture.destroy();
  });

  it('keeps bill-requested tabs visible while excluding inactive and unavailable tables', () => {
    component.tables = [
      table('T1'),
      { ...table('T2'), status: 'bill_requested', sessionId: 's2' },
      { ...table('T3'), status: 'occupied', sessionId: 's3' },
      { ...table('T4'), status: 'cleaning' },
      { ...table('T5'), status: 'out_of_service' },
      { ...table('T6'), isActive: false }
    ];

    expect(component.availableTables.map(item => item.tableNumber)).toEqual(['T1', 'T2', 'T3']);
  });

  it('allows reviewing a requested bill without sending more items until ordering is reopened or the table settles', () => {
    component.tables = [{ ...table('T2', 'Asha'), status: 'bill_requested', sessionId: 's2' }];
    dineIn.getDineInSessionOrders.and.returnValue(of({ orders: [round('o2')] }));

    component.selectTable('T2');
    component.addToCart(menuItem);
    component.submitOrder();

    expect(component.currentSessionOrders.map(order => order.orderId)).toEqual(['o2']);
    expect(component.errorMessage).toContain('final bill requested');
    expect(dineIn.placeWaiterDineInOrder).not.toHaveBeenCalled();

    component.tables = [{ ...table('T2', 'Asha'), status: 'occupied', sessionId: 's2' }];
    expect(component.orderingUnavailableReason).toBe('');

    component.tables = [table('T2')];
    component.selectTable('T2');
    expect(component.currentSessionOrders).toEqual([]);
    expect(component.customerName).toBe('');
    expect(component.orderingUnavailableReason).toBe('');
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder).toHaveBeenCalledWith(jasmine.objectContaining({ tableNumber: 'T2' }));
  });

  it('sends the entered customer name without using the waiter as a customer', () => {
    component.selectTable('T1');
    component.customerName = '  Asha  ';
    component.addToCart(menuItem);
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder).toHaveBeenCalledWith(jasmine.objectContaining({
      tableNumber: 'T1', customerName: 'Asha'
    }));
  });

  it('leaves unnamed walk-ins unlinked to a customer account', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder.calls.mostRecent().args[0].customerName).toBeUndefined();
  });

  it('previews 20% off only the selected round and clears the choice after submission', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.isStaffOrder = true;
    expect(component.cartSubtotal).toBe(20);
    expect(component.staffDiscountAmount).toBe(4);
    expect(component.cartTotal).toBe(16);
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder.calls.mostRecent().args[0].isStaffOrder).toBeTrue();
    expect(component.isStaffOrder).toBeFalse();
    component.addToCart(menuItem);
    expect(component.cartTotal).toBe(20);
    component.isStaffOrder = true;
    component.changeQuantity(component.cart[0], -1);
    expect(component.isStaffOrder).toBeFalse();
  });

  it('switches exclusively to family pricing and resets it on submission, table change and empty cart', () => {
    component.selectTable('T1');
    component.addToCart(menuItem);
    component.toggleOrderDiscount('staff');
    component.toggleOrderDiscount('family');
    expect(component.isStaffOrder).toBeFalse();
    expect(component.familyDiscountAmount).toBe(6);
    expect(component.cartTotal).toBe(14);
    component.submitOrder();
    expect(dineIn.placeWaiterDineInOrder.calls.mostRecent().args[0]).toEqual(jasmine.objectContaining({
      isStaffOrder: false, isFamilyOrder: true
    }));
    expect(component.isFamilyOrder).toBeFalse();
    component.addToCart(menuItem);
    component.toggleOrderDiscount('family');
    component.selectTable('T2');
    expect(component.isFamilyOrder).toBeFalse();
    component.toggleOrderDiscount('family');
    component.changeQuantity(component.cart[0], -1);
    expect(component.isFamilyOrder).toBeFalse();
    expect(component.cartTotal).toBe(0);
  });

  it('restores the active customer when selecting a table and clears it for a new table', () => {
    component.selectTable('T2');
    expect(component.customerName).toBe('Existing customer');
    component.selectTable('T1');
    expect(component.customerName).toBe('');
  });

  it('removes cancelled KOTs from the operational round list', () => {
    component.tables = [{ ...table('T1'), status: 'occupied', sessionId: 's1' }];
    dineIn.getDineInSessionOrders.and.returnValue(of({ orders: [round('o1', 'cancelled'), round('o2')] }));

    component.selectTable('T1');

    expect(component.currentSessionOrders.map(order => order.orderId)).toEqual(['o2']);
  });

  it('clears the round list and old customer when the last KOT cancellation frees the table', () => {
    spyOn(window, 'prompt').and.returnValue('Customer left');
    component.tables = [{ ...table('T1', 'Asha'), status: 'occupied', sessionId: 's1' }];
    dineIn.getDineInSessionOrders.and.returnValue(of({ orders: [round('o1')] }));
    component.selectTable('T1');
    tables.getFloor.and.returnValue(of({ tables: [table('T1')], summary }));

    component.cancelKot(round('o1'));

    expect(dineIn.cancelDineInKot).toHaveBeenCalledWith('o1', 'Customer left');
    expect(component.currentSessionOrders).toEqual([]);
    expect(component.selectedTable?.status).toBe('free');
    expect(component.selectedTable?.sessionId).toBeUndefined();
    expect(component.customerName).toBe('');
    expect(dineIn.getDineInSessionOrders).toHaveBeenCalledTimes(1);
  });

  it('keeps other rounds and the occupied table after cancelling just one KOT', () => {
    spyOn(window, 'prompt').and.returnValue('Duplicate');
    const occupied: CafeTableFloorView = { ...table('T1', 'Asha'), status: 'occupied', sessionId: 's1' };
    component.tables = [occupied];
    dineIn.getDineInSessionOrders.and.returnValues(
      of({ orders: [round('o1'), round('o2')] }), of({ orders: [round('o2')] }));
    component.selectTable('T1');
    tables.getFloor.and.returnValue(of({ tables: [occupied], summary }));

    component.cancelKot(round('o1'));

    expect(component.currentSessionOrders.map(order => order.orderId)).toEqual(['o2']);
    expect(component.selectedTable?.status).toBe('occupied');
    expect(component.customerName).toBe('Asha');
  });

  it('does not restore cancelled rounds from a stale request after the table is freed', () => {
    spyOn(window, 'prompt').and.returnValue('Customer left');
    const staleOrders = new Subject<{ orders: DineInSessionOrder[] }>();
    component.tables = [{ ...table('T1'), status: 'occupied', sessionId: 's1' }];
    dineIn.getDineInSessionOrders.and.returnValue(staleOrders);
    component.selectTable('T1');
    tables.getFloor.and.returnValue(of({ tables: [table('T1')], summary }));

    component.cancelKot(round('o1'));
    staleOrders.next({ orders: [round('o1')] });

    expect(component.currentSessionOrders).toEqual([]);
  });

  it('ignores a previous table order response after selecting a different table', () => {
    const staleOrders = new Subject<{ orders: DineInSessionOrder[] }>();
    component.tables = [
      { ...table('T1'), status: 'occupied', sessionId: 's1' },
      { ...table('T2'), status: 'occupied', sessionId: 's2' }
    ];
    dineIn.getDineInSessionOrders.and.returnValues(staleOrders, of({ orders: [round('o2')] }));

    component.selectTable('T1');
    component.selectTable('T2');
    staleOrders.next({ orders: [round('o1')] });

    expect(component.currentSessionOrders.map(order => order.orderId)).toEqual(['o2']);
  });

  it('does not reopen a freed table from a stale floor refresh', () => {
    spyOn(window, 'prompt').and.returnValue('Duplicate');
    const occupied: CafeTableFloorView = { ...table('T1'), status: 'occupied', sessionId: 's1' };
    const staleFloor = new Subject<{ tables: CafeTableFloorView[]; summary: typeof summary }>();
    component.tables = [occupied];
    dineIn.getDineInSessionOrders.and.returnValue(of({ orders: [round('o1'), round('o2')] }));
    component.selectTable('T1');
    tables.getFloor.and.returnValues(staleFloor, of({ tables: [table('T1')], summary }));

    component.cancelKot(round('o1'));
    component.cancelKot(round('o2'));
    staleFloor.next({ tables: [occupied], summary });

    expect(component.selectedTable?.status).toBe('free');
    expect(component.currentSessionOrders).toEqual([]);
  });

  it('preserves the table and round when cancellation fails', () => {
    spyOn(window, 'prompt').and.returnValue('Customer left');
    component.tables = [{ ...table('T1'), status: 'occupied', sessionId: 's1' }];
    dineIn.getDineInSessionOrders.and.returnValue(of({ orders: [round('o1')] }));
    component.selectTable('T1');
    dineIn.cancelDineInKot.and.returnValue(throwError(() => new Error('Preparation has started')));

    component.cancelKot(round('o1'));

    expect(component.currentSessionOrders.map(order => order.orderId)).toEqual(['o1']);
    expect(component.selectedTable?.status).toBe('occupied');
    expect(component.errorMessage).toBe('Preparation has started');
  });
});
