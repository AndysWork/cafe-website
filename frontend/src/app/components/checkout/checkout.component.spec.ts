import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject } from 'rxjs';
import { CheckoutComponent } from './checkout.component';
import { CartService } from '../../services/cart.service';
import { OrderService } from '../../services/order.service';
import { PaymentService } from '../../services/payment.service';
import { AddressService } from '../../services/address.service';
import { AuthService } from '../../services/auth.service';
import { OffersService } from '../../services/offers.service';
import { LoyaltyService } from '../../services/loyalty.service';
import { DeliveryZoneService } from '../../services/delivery-zone.service';
import { OutletService } from '../../services/outlet.service';
import { DineInService } from '../../services/dine-in.service';
import { UIStore } from '../../store/ui.store';
import { JourneyTrackingService } from '../../services/journey-tracking.service';
import { HappyHourCouponService } from '../../services/happy-hour-coupon.service';

describe('CheckoutComponent presentation', () => {
  let fixture: ComponentFixture<CheckoutComponent>;
  let component: CheckoutComponent;

  beforeEach(async () => {
    spyOn(CheckoutComponent.prototype, 'ngOnInit');
    await TestBed.configureTestingModule({
      imports: [CheckoutComponent],
      providers: [
        { provide: JourneyTrackingService, useValue: { trackCheckout: jasmine.createSpy('trackCheckout') } },
        { provide: HappyHourCouponService, useValue: {} },
        provideRouter([]),
        ...[CartService, OrderService, PaymentService, AddressService, AuthService,
          OffersService, LoyaltyService, DeliveryZoneService, DineInService, UIStore]
          .map(service => ({ provide: service, useValue: {} })),
        { provide: OutletService, useValue: { getSelectedOutlet: () => ({ isActive: true, settings: {} }) } }
      ]
    }).compileComponents();
    fixture = TestBed.createComponent(CheckoutComponent);
    component = fixture.componentInstance;
    component.cart = {
      items: [{ menuItemId: 'momo', name: 'Veg Steamed Momo', price: 59, quantity: 1 }],
      subtotal: 59, packagingCharges: 0, total: 59, itemCount: 1
    };
    fixture.detectChanges();
    await fixture.whenStable();
  });

  it('renders the details before the live summary and retains real charges', () => {
    const root: HTMLElement = fixture.nativeElement;
    expect(root.querySelector('h1')?.textContent).toContain('Complete Your Order');
    expect(root.querySelector('.checkout-content')?.firstElementChild?.classList.contains('form-card')).toBeTrue();
    expect(root.querySelector('.t-final')?.textContent).toContain('₹61');
    expect(root.querySelectorAll('.order-type-option').length).toBe(3);
    expect(root.querySelectorAll('.payment-option').length).toBe(2);
    expect(root.querySelector('.delivery-notice')?.textContent).not.toContain('Free delivery');
  });

  it('keeps schedule controls available', async () => {
    const checkbox: HTMLInputElement = fixture.nativeElement.querySelector('[name="scheduleOrder"]');
    checkbox.click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(component.scheduleOrder).toBeTrue();
    expect(fixture.nativeElement.querySelector('[name="scheduledDate"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('[name="scheduledTime"]')).not.toBeNull();
  });

  it('shows delivery validation without opening the review step', () => {
    component.onCheckoutSubmit();
    fixture.detectChanges();
    expect(component.showReviewStep).toBeFalse();
    expect(fixture.nativeElement.querySelector('[role="alert"]').textContent).toContain('delivery address');
  });

  it('opens the review for pickup without placing an order', () => {
    component.orderType = 'pickup';
    component.onCheckoutSubmit();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[role="dialog"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.delivery-notice')).toBeNull();
    fixture.nativeElement.querySelector('.review-actions .btn-back').click();
    fixture.detectChanges();
    expect(component.showReviewStep).toBeFalse();
  });

  it('retains the configured QR payment controls', () => {
    component.isUpiQrEnabled = true;
    component.paymentMethod = 'upi-qr';
    component.upiQrCodeDataUrl = 'data:image/png;base64,';
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[alt="UPI QR Code"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('[name="upiPaymentConfirmed"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('[name="upiTransactionRef"]')).not.toBeNull();
  });
});

describe('Checkout coupon lifecycle', () => {
  let component: CheckoutComponent;
  let offers: jasmine.SpyObj<OffersService>;
  let cart: jasmine.SpyObj<CartService>;
  let orders: jasmine.SpyObj<OrderService>;
  let happyHour: jasmine.SpyObj<HappyHourCouponService>;

  beforeEach(async () => {
    spyOn(CheckoutComponent.prototype, 'ngOnInit');
    offers = jasmine.createSpyObj<OffersService>('OffersService', ['validateOffer', 'getActiveOffers']);
    cart = jasmine.createSpyObj<CartService>('CartService', ['clearCart']);
    orders = jasmine.createSpyObj<OrderService>('OrderService', ['createOrder']);
    happyHour = jasmine.createSpyObj<HappyHourCouponService>('HappyHourCouponService', ['quote']);
    await TestBed.configureTestingModule({
      imports: [CheckoutComponent],
      providers: [
        provideRouter([]),
        { provide: JourneyTrackingService, useValue: { trackCheckout: jasmine.createSpy('trackCheckout') } },
        { provide: HappyHourCouponService, useValue: happyHour },
        { provide: CartService, useValue: cart },
        { provide: OrderService, useValue: orders },
        { provide: OffersService, useValue: offers },
        ...[PaymentService, AddressService, AuthService, LoyaltyService, DeliveryZoneService, DineInService, UIStore]
          .map(service => ({ provide: service, useValue: {} })),
        { provide: OutletService, useValue: {
          getSelectedOutlet: () => ({ isActive: true, settings: {} }), getSelectedOutletId: () => 'outlet'
        } }
      ]
    }).compileComponents();
    component = TestBed.createComponent(CheckoutComponent).componentInstance;
    component.cart = {
      items: [{ menuItemId: 'item', name: 'Item', price: 100, quantity: 1 }],
      subtotal: 100, packagingCharges: 0, total: 100, itemCount: 1
    };
    component.couponCode = 'WELCOME15';
    component.couponValid = true;
    component.orderType = 'pickup';
  });

  it('does not revalidate a coupon on an empty cart', () => {
    component.cart = { items: [], subtotal: 0, packagingCharges: 0, total: 0, itemCount: 0 };
    component['revalidateCouponIfNeeded']();
    expect(offers.validateOffer).not.toHaveBeenCalled();
  });

  it('rejects a HAPPY10 quote if server charges differ from the displayed total', () => {
    component.couponCode = 'HAPPY10';
    component.couponValid = false;
    happyHour.quote.and.returnValue(of({ subtotal: 100, discountAmount: 10, total: 95 }));
    component.applyCoupon();
    expect(component.couponValid).toBeFalse();
    expect(component.couponMessage).toContain('prices or charges changed');
  });

  it('does not apply an old HAPPY10 response after the coupon is removed', () => {
    const response = new Subject<{ subtotal: number; discountAmount: number; total: number | null }>();
    happyHour.quote.and.returnValue(response);
    component.couponCode = 'HAPPY10';
    component.couponValid = false;
    component.applyCoupon();
    component.removeCoupon();
    response.next({ subtotal: 100, discountAmount: 10, total: 92 });
    expect(component.couponValid).toBeFalse();
    expect(component.couponDiscount).toBe(0);
  });

  it('removes the displayed discount and payment confirmation when HAPPY10 expires', () => {
    component.couponCode = 'HAPPY10';
    component.couponValid = true;
    component.couponDiscount = 10;
    component.upiPaymentConfirmed = true;
    offers.getActiveOffers.and.returnValue(of([]));
    component.loadAvailableOffers();
    expect(component.couponValid).toBeFalse();
    expect(component.couponDiscount).toBe(0);
    expect(component.upiPaymentConfirmed).toBeFalse();
    expect(component.happyHourNeedsReview).toBeTrue();
  });

  it('clears the UPI payment confirmation when the payable amount changes', async () => {
    component['upiId'] = 'cafe@example';
    await component['refreshUpiQrCode']();
    component.upiPaymentConfirmed = true;
    component.cart = { ...component.cart, subtotal: 110, total: 110 };
    await component['refreshUpiQrCode']();
    expect(component.upiPaymentConfirmed).toBeFalse();
  });

  it('stops observing cart changes before clearing a successfully ordered cart', () => {
    const changes = new Subject<void>();
    const onCartChange = jasmine.createSpy('onCartChange');
    const subscription = changes.subscribe(onCartChange);
    component['cartSub'] = subscription;
    cart.clearCart.and.callFake(() => changes.next());
    orders.createOrder.and.returnValue(of({
      id: 'order-1', userId: 'user', username: 'customer', items: [],
      subtotal: 100, tax: 0, total: 85, status: 'pending', paymentStatus: 'pending',
      paymentMethod: 'cod', createdAt: '', updatedAt: ''
    }));
    component.placeOrder();
    expect(cart.clearCart).toHaveBeenCalled();
    expect(subscription.closed).toBeTrue();
    expect(onCartChange).not.toHaveBeenCalled();
  });
});
