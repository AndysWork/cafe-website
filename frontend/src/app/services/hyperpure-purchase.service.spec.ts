import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { HyperpurePurchaseService, HyperpureTransferRequest } from './hyperpure-purchase.service';

describe('HyperpurePurchaseService', () => {
  let service: HyperpurePurchaseService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(HyperpurePurchaseService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('pins stock and recoverable transfers to the selected outlet', () => {
    const request: HyperpureTransferRequest = {
      idempotencyKey: 'key-1', sourceInventoryId: 'source', targetInventoryId: 'target', quantity: 2
    };
    service.stock('outlet-1').subscribe();
    const stock = http.expectOne(`${environment.apiUrl}/inventory/hyperpure/stock`);
    expect(stock.request.headers.get('X-Outlet-Id')).toBe('outlet-1');
    stock.flush({ items: [], mainInventoryOptions: [] });

    service.transfer('outlet-1', request).subscribe();
    const transfer = http.expectOne(`${environment.apiUrl}/inventory/hyperpure/transfers`);
    expect(transfer.request.method).toBe('POST');
    expect(transfer.request.body).toEqual(request);
    expect(transfer.request.headers.get('X-Outlet-Id')).toBe('outlet-1');
    transfer.flush({});

    service.transferStatus('outlet-1', 'key-1').subscribe();
    const status = http.expectOne(`${environment.apiUrl}/inventory/hyperpure/transfers/key-1`);
    expect(status.request.headers.get('X-Outlet-Id')).toBe('outlet-1');
    status.flush({});
  });

  it('sends the purchase version and outlet when deleting a challan', () => {
    service.delete('outlet-1', 'purchase', '2026-12-01T00:00:00+05:30').subscribe();
    const request = http.expectOne(r => r.url.startsWith(`${environment.apiUrl}/inventory/hyperpure/imports/purchase?`));
    expect(request.request.method).toBe('DELETE');
    expect(request.request.params.get('confirmedAt') ?? new URL(request.request.urlWithParams).searchParams.get('confirmedAt'))
      .toBe('2026-12-01T00:00:00+05:30');
    expect(request.request.headers.get('X-Outlet-Id')).toBe('outlet-1');
    request.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('loads outlet-scoped transfer history and price insights', () => {
    service.transferHistory('outlet-1', 2).subscribe();
    const history = http.expectOne(`${environment.apiUrl}/inventory/hyperpure/transfers?page=2&pageSize=20`);
    expect(history.request.headers.get('X-Outlet-Id')).toBe('outlet-1');
    history.flush({ items: [], total: 0, page: 2, pageSize: 20 });
    service.priceInsights('outlet-1').subscribe();
    const insights = http.expectOne(`${environment.apiUrl}/inventory/hyperpure/price-insights`);
    expect(insights.request.headers.get('X-Outlet-Id')).toBe('outlet-1');
    insights.flush({ items: [] });
  });
});
