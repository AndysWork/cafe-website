import { TestBed } from '@angular/core/testing';
import { of, Subject } from 'rxjs';
import { WaiterTakeawayComponent } from './waiter-takeaway.component';
import { MenuItem, MenuService } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { TakeawayService, WaiterTakeawayOrder } from '../../services/takeaway.service';
import { BillPrinterService } from '../../services/bill-printer.service';
import { ReceiptLine } from '../../utils/escpos';
import { HappyHourCouponService } from '../../services/happy-hour-coupon.service';

describe('WaiterTakeawayComponent', () => {
  let component: WaiterTakeawayComponent;
  let takeaway: jasmine.SpyObj<TakeawayService>;
  let printer: jasmine.SpyObj<BillPrinterService>;
  let outletSettings: Record<string, unknown>;
  let happyHour: jasmine.SpyObj<HappyHourCouponService>;

  const tea: MenuItem = {
    id: 'tea', name: 'Tea', categoryId: 'drinks', onlinePrice: 30, webPrice: 25, shopSellingPrice: 20,
    addOns: [{ name: 'Extra ginger', price: 5, isActive: true } as any]
  };
  const order = (overrides: Partial<WaiterTakeawayOrder> = {}): WaiterTakeawayOrder => ({
    orderId: 'o1', token: 'K-007', status: 'ready', customerName: 'Asha',
    subtotal: 40, packagingCharge: 10, total: 50, paymentStatus: 'pending',
    createdAt: new Date().toISOString(), items: [], ...overrides
  });

  beforeEach(() => {
    outletSettings = { acceptsTakeaway: true, packagingCharge: 10 };
    takeaway = jasmine.createSpyObj<TakeawayService>('TakeawayService',
      ['getActiveOrders', 'createOrder', 'recordPayment', 'handOver', 'reprintKot', 'cancelOrder']);
    takeaway.getActiveOrders.and.returnValue(of({ orders: [] }));
    takeaway.createOrder.and.returnValue(of({ message: 'Sent', order: order({ status: 'pending' }) }));
    takeaway.handOver.and.returnValue(of({ message: 'Handed over', order: order({ status: 'delivered' }) }));
    printer = jasmine.createSpyObj<BillPrinterService>('BillPrinterService', ['autoPrint', 'print'], {
      settings: { mode: 'ble', paperWidth: 32, autoPrint: {} as any }
    });
    printer.autoPrint.and.resolveTo(true);
    printer.print.and.resolveTo();
    happyHour = jasmine.createSpyObj<HappyHourCouponService>('HappyHourCouponService', ['availability', 'quote']);
    happyHour.availability.and.returnValue(of({ available: true }));
    happyHour.quote.and.returnValue(of({ subtotal: 20, discountAmount: 2, total: 18 }));

    TestBed.configureTestingModule({
      providers: [
        { provide: TakeawayService, useValue: takeaway },
        { provide: HappyHourCouponService, useValue: happyHour },
        { provide: BillPrinterService, useValue: printer },
        { provide: MenuService, useValue: { getMenuItems: () => of([tea]) } },
        { provide: OutletService, useValue: {
          getSelectedOutletId: () => 'outlet-1',
          getSelectedOutlet: () => ({ isActive: true, outletName: 'Salt Lake', settings: outletSettings })
        } }
      ]
    });
    component = TestBed.runInInjectionContext(() => new WaiterTakeawayComponent());
  });

  afterEach(() => component.ngOnDestroy());

  it('switches directly between all three discounts and restores full pricing when toggled off', () => {
    component.addToCart(tea);
    component.happyHourAvailable = true;
    component.toggleOrderDiscount('staff');
    component.applyHappyHour();
    expect(component.isStaffOrder).toBeFalse();
    expect(component.happyHourDiscount).toBe(2);
    expect(component.cartTotal).toBe(28);
    component.toggleOrderDiscount('family');
    expect(component.happyHourDiscount).toBe(0);
    expect(component.cartTotal).toBe(21);
    component.applyHappyHour();
    expect(component.isFamilyOrder).toBeFalse();
    expect(component.cartTotal).toBe(28);
    component.clearHappyHour();
    expect(component.cartTotal).toBe(30);
  });

  it('ignores a late HAPPY10 quote after switching discounts away and back', () => {
    component.addToCart(tea);
    component.happyHourAvailable = true;
    const pending = new Subject<{ subtotal: number; discountAmount: number; total: number }>();
    happyHour.quote.and.returnValue(pending);
    component.applyHappyHour();
    component.toggleOrderDiscount('family');
    component.toggleOrderDiscount('staff');
    pending.next({ subtotal: 20, discountAmount: 2, total: 18 });
    expect(component.isStaffOrder).toBeTrue();
    expect(component.isFamilyOrder).toBeFalse();
    expect(component.happyHourDiscount).toBe(0);
    expect(component.cartTotal).toBe(24);
  });

  it('prices items from the counter price list and adds the packaging charge once', () => {
    component.addToCart(tea);
    component.addToCart(tea);
    expect(component.cartSubtotal).toBe(40);
    expect(component.cartTotal).toBe(50);
  });

  it('includes selected add-ons in the line price', () => {
    component.selectedAddOns[tea.id] = new Set(['Extra ginger']);
    component.addToCart(tea);
    expect(component.cartSubtotal).toBe(25);
  });

  it('previews staff discount on items plus packaging, submits the flag and resets it', () => {
    component.addToCart(tea);
    component.customerName = 'Staff';
    component.isStaffOrder = true;
    expect(component.staffDiscountAmount).toBe(6);
    expect(component.cartTotal).toBe(24);
    component.changeQuantity(component.cart[0], 1);
    expect(component.staffDiscountAmount).toBe(10);
    expect(component.cartTotal).toBe(40);
    component.submitOrder();
    expect(takeaway.createOrder.calls.mostRecent().args[0].isStaffOrder).toBeTrue();
    expect(component.isStaffOrder).toBeFalse();
    component.addToCart(tea);
    component.isStaffOrder = true;
    component.changeQuantity(component.cart[0], -1);
    component.addToCart(tea);
    expect(component.isStaffOrder).toBeFalse();
    expect(component.cartTotal).toBe(30);
  });

  it('requires a customer name and a UPI reference for upfront UPI payments', () => {
    component.addToCart(tea);
    expect(component.canSubmit).toBeFalse();
    component.customerName = 'Asha';
    expect(component.canSubmit).toBeTrue();
    component.paymentTiming = 'upfront';
    component.paymentMethod = 'upi-qr';
    expect(component.canSubmit).toBeFalse();
    component.upiReference = 'UPI123';
    expect(component.canSubmit).toBeTrue();
  });

  it('includes packaging in family pricing and submits only the selected discount', () => {
    component.addToCart(tea);
    component.customerName = 'Family';
    component.toggleOrderDiscount('staff');
    component.toggleOrderDiscount('family');
    expect(component.isStaffOrder).toBeFalse();
    expect(component.familyDiscountAmount).toBe(9);
    expect(component.cartTotal).toBe(21);
    component.changeQuantity(component.cart[0], 1);
    expect(component.familyDiscountAmount).toBe(15);
    expect(component.cartTotal).toBe(35);
    component.submitOrder();
    expect(takeaway.createOrder.calls.mostRecent().args[0]).toEqual(jasmine.objectContaining({
      isStaffOrder: false, isFamilyOrder: true
    }));
    expect(component.isFamilyOrder).toBeFalse();
    component.addToCart(tea);
    component.toggleOrderDiscount('family');
    component.changeQuantity(component.cart[0], -1);
    expect(component.isFamilyOrder).toBeFalse();
  });

  it('renders exclusive Family Order selection and restores the undiscounted total when switched off', () => {
    const fixture = TestBed.createComponent(WaiterTakeawayComponent);
    component = fixture.componentInstance;
    component.addToCart(tea);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const staff = element.querySelector<HTMLButtonElement>('.staff-order-button')!;
    const family = element.querySelector<HTMLButtonElement>('.family-order-button')!;
    staff.click();
    family.click();
    fixture.detectChanges();
    expect(staff.getAttribute('aria-pressed')).toBe('false');
    expect(family.getAttribute('aria-pressed')).toBe('true');
    expect(element.querySelector('.bill-lines')?.textContent).toContain('Family discount (30%)');
    expect(element.querySelector('.cart-total strong')?.textContent).toBe('₹21');
    family.click();
    fixture.detectChanges();
    expect(element.querySelector('.cart-total strong')?.textContent).toBe('₹30');
    fixture.destroy();
  });

  it('updates the rendered payable when the Staff Order button is switched on and off', () => {
    const fixture = TestBed.createComponent(WaiterTakeawayComponent);
    component = fixture.componentInstance;
    component.addToCart(tea);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const button = element.querySelector<HTMLButtonElement>('.staff-order-button')!;
    expect(button.getAttribute('aria-pressed')).toBe('false');
    expect(element.querySelector('.cart-total strong')?.textContent).toBe('₹30');
    button.click();
    fixture.detectChanges();
    expect(button.getAttribute('aria-pressed')).toBe('true');
    expect(element.querySelector('.bill-lines')?.textContent).toContain('Staff discount (20%)');
    expect(element.querySelector('.cart-total strong')?.textContent).toBe('₹24');
    button.click();
    fixture.detectChanges();
    expect(element.querySelector('.cart-total strong')?.textContent).toBe('₹30');
  });

  it('blocks new orders when takeaway is switched off for the outlet', () => {
    outletSettings['acceptsTakeaway'] = false;
    component.addToCart(tea);
    component.customerName = 'Asha';
    expect(component.canSubmit).toBeFalse();
    component.submitOrder();
    expect(takeaway.createOrder).not.toHaveBeenCalled();
    expect(component.errorMessage).toBeTruthy();
  });

  it('sends a pay-at-handover order without payment details and resets the form', () => {
    component.addToCart(tea);
    component.customerName = '  Asha ';
    component.phoneNumber = '9999999999';
    component.submitOrder();
    expect(takeaway.createOrder).toHaveBeenCalledWith(jasmine.objectContaining({
      customerName: 'Asha',
      phoneNumber: '9999999999',
      paymentTiming: 'handover',
      paymentMethod: undefined,
      items: [{ menuItemId: 'tea', quantity: 1, selectedVariantName: undefined, selectedAddOnNames: [] }]
    }));
    expect(component.cart.length).toBe(0);
    expect(component.message).toContain('K-007');
  });

  it('sends upfront payment details when the customer pays now', () => {
    component.addToCart(tea);
    component.customerName = 'Asha';
    component.paymentTiming = 'upfront';
    component.paymentMethod = 'upi-qr';
    component.upiReference = ' UPI123 ';
    component.submitOrder();
    expect(takeaway.createOrder).toHaveBeenCalledWith(jasmine.objectContaining({
      paymentTiming: 'upfront', paymentMethod: 'upi-qr', upiReference: 'UPI123'
    }));
  });

  it('allows handover only when the parcel is packed and paid', () => {
    expect(component.canHandOver(order({ status: 'preparing', paymentStatus: 'paid' }))).toBeFalse();
    expect(component.canHandOver(order({ status: 'ready', paymentStatus: 'pending' }))).toBeFalse();
    expect(component.canHandOver(order({ status: 'ready', paymentStatus: 'paid' }))).toBeTrue();

    component.handOver(order({ paymentStatus: 'pending' }));
    expect(takeaway.handOver).not.toHaveBeenCalled();
    component.handOver(order({ paymentStatus: 'paid' }));
    expect(takeaway.handOver).toHaveBeenCalledWith('o1');
  });

  it('allows cancelling only unpaid orders the kitchen has not started', () => {
    expect(component.canCancel(order({ status: 'pending' }))).toBeTrue();
    expect(component.canCancel(order({ status: 'preparing' }))).toBeFalse();
    expect(component.canCancel(order({ status: 'confirmed', paymentStatus: 'paid' }))).toBeFalse();
  });

  it('reports the number of packed parcels waiting for handover', () => {
    const counts: number[] = [];
    component.readyCountChange.subscribe(count => counts.push(count));
    takeaway.getActiveOrders.and.returnValue(of({
      orders: [order(), order({ orderId: 'o2', status: 'preparing' })]
    }));
    component.ngOnInit();
    expect(counts.at(-1)).toBe(1);
  });

  const printedText = async (callIndex = 0) => {
    const build = printer.autoPrint.calls.argsFor(callIndex)[1] as () => ReceiptLine[];
    return (await build()).map(line => line.text).join('\n');
  };

  it('auto-prints the bill when an upfront takeaway is paid, but not for pay-at-handover orders', async () => {
    component.addToCart(tea);
    component.customerName = 'Asha';
    component.submitOrder();
    expect(printer.autoPrint).not.toHaveBeenCalled();

    takeaway.createOrder.and.returnValue(of({ message: 'Sent', order: order({ status: 'pending', paymentStatus: 'paid' }) }));
    component.addToCart(tea);
    component.customerName = 'Asha';
    component.paymentTiming = 'upfront';
    component.submitOrder();
    expect(printer.autoPrint).toHaveBeenCalledOnceWith('takeawayPaid', jasmine.any(Function));
    const text = await printedText();
    expect(text).toContain('TOKEN: K-007');
    expect(text).toContain('Salt Lake');
  });

  it('auto-prints after collecting payment and after handover', () => {
    takeaway.recordPayment.and.returnValue(of({ message: 'Paid', order: order({ paymentStatus: 'paid' }) }));
    component.collectMethod = 'cash_at_counter';
    component.confirmPayment(order());
    expect(printer.autoPrint).toHaveBeenCalledWith('takeawayPaid', jasmine.any(Function));

    component.handOver(order({ paymentStatus: 'paid' }));
    expect(printer.autoPrint).toHaveBeenCalledWith('takeawayHandover', jasmine.any(Function));
  });

  it('prints a bill on demand and reports printer errors', async () => {
    await component.printBill(order());
    expect(printer.print).toHaveBeenCalledTimes(1);
    expect(component.message).toContain('K-007');

    printer.print.and.rejectWith(new Error('Printer offline'));
    await component.printBill(order());
    expect(component.errorMessage).toBe('Printer offline');
  });
});
