import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { SubscriptionService } from './subscription.service';
import { environment } from '../../environments/environment';

describe('Subscription delivery rescheduling API', () => {
  let api: SubscriptionService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(SubscriptionService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('sends the reviewed day, selected slot and revision to the customer subscription endpoint', () => {
    api.rescheduleDelivery('subscription-id', '2026-12-06', '7:30 PM - 9:00 PM (Dinner)', 4).subscribe();
    const request = http.expectOne(`${environment.apiUrl}/subscriptions/subscription-id/meals/reschedule-delivery`);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ date: '2026-12-06', timeSlot: '7:30 PM - 9:00 PM (Dinner)', revision: 4 });
    request.flush({ today: '2026-12-06', meals: [], revision: 5 });
  });
});
