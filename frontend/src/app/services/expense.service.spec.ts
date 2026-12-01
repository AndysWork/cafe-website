import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Expense, ExpenseService } from './expense.service';

describe('ExpenseService period pagination', () => {
  let service: ExpenseService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(ExpenseService);
    http = TestBed.inject(HttpTestingController);
  });

  it('loads all pages rather than truncating the selected period', () => {
    let result: Expense[] = [];
    service.getAllExpensesByDateRange('2026-02-01', '2026-02-28').subscribe(value => result = value);
    const first = http.expectOne(req => req.url.endsWith('/expenses/range') && req.params.get('page') === '1');
    expect(first.request.params.get('pageSize')).toBe('500');
    expect(first.request.params.get('startDate')).toBe('2026-02-01');
    const row = (id: string): Expense => ({ id, date: '', expenseType: '', expenseSource: 'Offline',
      amount: 1, paymentMethod: 'Cash', recordedBy: '', createdAt: '', updatedAt: '' });
    first.flush(Array.from({ length: 500 }, (_, index) => row(String(index))));
    http.expectOne(req => req.url.endsWith('/expenses/range') && req.params.get('page') === '2').flush([row('500')]);
    expect(result.length).toBe(501);
    http.verify();
  });

  it('does not return incomplete totals when a later page fails', () => {
    spyOn(console, 'error');
    let failed = false;
    let completed = false;
    service.getAllExpensesByDateRange('2026-02-01', '2026-02-28').subscribe({
      error: () => failed = true, complete: () => completed = true
    });
    const first = http.expectOne(req => req.params.get('page') === '1');
    first.flush(Array.from({ length: 500 }, (_, index) => ({ id: String(index) })));
    http.expectOne(req => req.params.get('page') === '2').flush({ error: 'failed' }, { status: 500, statusText: 'Error' });
    expect(failed).toBeTrue();
    expect(completed).toBeFalse();
    http.verify();
  });
});
