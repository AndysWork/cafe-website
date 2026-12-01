import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Sales, SalesService } from './sales.service';

describe('SalesService period pagination', () => {
  let service: SalesService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(SalesService);
    http = TestBed.inject(HttpTestingController);
  });

  it('loads all pages for the selected range', () => {
    let result: Sales[] = [];
    service.getAllSalesByDateRange('2026-02-01', '2026-02-28').subscribe(value => result = value);
    const first = http.expectOne(req => req.url.endsWith('/sales/range') && req.params.get('page') === '1');
    expect(first.request.params.get('startDate')).toBe('2026-02-01');
    expect(first.request.params.get('pageSize')).toBe('500');
    first.flush(Array.from({ length: 500 }, (_, id) => ({ id: String(id) })));
    http.expectOne(req => req.params.get('page') === '2').flush([{ id: '500' }]);
    expect(result.length).toBe(501);
    http.verify();
  });

  it('fails rather than returning a partial result when a later page fails', () => {
    spyOn(console, 'error');
    let failed = false;
    let completed = false;
    service.getAllSalesByDateRange('2026-02-01', '2026-02-28').subscribe({
      error: () => failed = true, complete: () => completed = true
    });
    http.expectOne(req => req.params.get('page') === '1')
      .flush(Array.from({ length: 500 }, (_, id) => ({ id: String(id) })));
    http.expectOne(req => req.params.get('page') === '2')
      .flush({ error: 'failed' }, { status: 500, statusText: 'Error' });
    expect(failed).toBeTrue();
    expect(completed).toBeFalse();
    http.verify();
  });
});
