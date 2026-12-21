import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { EMPTY } from 'rxjs';
import { KitchenDisplayComponent } from './kitchen-display.component';
import { KitchenDisplayService, KitchenOrder } from '../../services/kitchen-display.service';
import { OutletService } from '../../services/outlet.service';
import { WebPushService } from '../../services/web-push.service';
import { UIStore } from '../../store/ui.store';

function kitchenOrder(status = 'preparing', items: KitchenOrder['items'] = []): KitchenOrder {
  return {
    id: 'order-123456', username: 'Guest', items, status,
    orderType: 'dine-in', createdAt: '2026-11-09T12:00:00Z', updatedAt: '2026-11-09T12:00:00Z'
  };
}

describe('Kitchen display elapsed time', () => {
  let component: KitchenDisplayComponent;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [KitchenDisplayComponent,
        ...[KitchenDisplayService, OutletService, WebPushService, UIStore]
          .map(service => ({ provide: service, useValue: {} }))
      ]
    });
    component = TestBed.inject(KitchenDisplayComponent);
    spyOn(Date, 'now').and.returnValue(Date.parse('2026-11-09T12:06:00Z'));
  });

  it('uses the authoritative server wait time', () => {
    expect(component.getTimeSince('2026-11-09T06:30:00Z', 6)).toBe('6m ago');
  });

  it('handles explicit IST and UTC timestamps without an extra offset', () => {
    expect(component.getTimeSince('2026-11-09T17:30:00+05:30')).toBe('6m ago');
    expect(component.getTimeSince('2026-11-09T12:00:00Z')).toBe('6m ago');
  });

  it('interprets a timezone-less fallback as IST, not the device timezone', () => {
    expect(component.getTimeSince('2026-11-09T17:30:00')).toBe('6m ago');
  });

  it('preserves long waits and just-now labels', () => {
    expect(component.getTimeSince('2026-11-09T12:00:00Z', 336)).toBe('5h 36m ago');
    expect(component.getTimeSince('2026-11-09T12:06:00Z')).toBe('Just now');
    expect(component.getTimeSince('2026-11-09T12:07:00Z')).toBe('Just now');
  });
});

describe('Kitchen display ordered item variants', () => {
  let component: KitchenDisplayComponent;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: KitchenDisplayService, useValue: {} },
        { provide: OutletService, useValue: { selectedOutlet$: EMPTY, getSelectedOutlet: () => null } },
        { provide: WebPushService, useValue: { registerKitchenWebPush: () => Promise.resolve() } },
        { provide: UIStore, useValue: {} }
      ]
    });
  });

  it('shows each ordered variant next to its item and omits it for items without a variant', () => {
    const fixture = TestBed.createComponent(KitchenDisplayComponent);
    component = fixture.componentInstance;
    component.loading = false;
    component.orders = [kitchenOrder('preparing', [
      { name: 'Chai', quantity: 2, price: 30, total: 60, selectedVariantName: 'Large', kitchenStatus: 'preparing' },
      { name: 'Chai', quantity: 1, price: 20, total: 20, selectedVariantName: 'Small', kitchenStatus: 'preparing' },
      { name: 'Toast', quantity: 1, price: 50, total: 50, kitchenStatus: 'preparing' }
    ])];
    fixture.detectChanges();

    const rows = Array.from(fixture.nativeElement.querySelectorAll('.order-item')) as HTMLElement[];
    expect(rows.length).toBe(3);
    expect(rows[0].querySelector('.item-variant')?.textContent?.trim()).toBe('Variant: Large');
    expect(rows[1].querySelector('.item-variant')?.textContent?.trim()).toBe('Variant: Small');
    expect(rows[2].querySelector('.item-variant')).toBeNull();
    expect(rows[0].querySelector('.item-status')?.textContent?.trim()).toBe('Preparing');
    expect(rows[0].querySelector('.item-action')?.textContent?.trim()).toBe('Ready');
  });

  it('speaks variants only for items that have one', () => {
    component = TestBed.createComponent(KitchenDisplayComponent).componentInstance;
    const speech = jasmine.createSpyObj('speechSynthesis', ['cancel', 'getVoices', 'speak']);
    speech.getVoices.and.returnValue([]);
    spyOnProperty(window, 'speechSynthesis', 'get').and.returnValue(speech);

    component.speakOrder(kitchenOrder('confirmed', [
      { name: 'Chai', quantity: 2, price: 30, total: 60, selectedVariantName: 'Large' },
      { name: 'Toast', quantity: 1, price: 50, total: 50 }
    ]));

    expect(speech.speak).toHaveBeenCalledTimes(1);
    expect(speech.speak.calls.mostRecent().args[0].text)
      .toBe('Order 123456. 2 items of Chai, variant Large, 1 item of Toast.');
  });
});
