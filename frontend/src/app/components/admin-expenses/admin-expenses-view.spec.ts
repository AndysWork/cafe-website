import { provideHttpClient } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { AdminExpensesComponent } from './admin-expenses.component';
import { Expense, ExpenseService } from '../../services/expense.service';
import { OfflineExpenseTypeService } from '../../services/offline-expense-type.service';
import { OnlineExpenseTypeService } from '../../services/online-expense-type.service';
import { OperationalExpense, OperationalExpenseService } from '../../services/operational-expense.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';

describe('View Expenses tab', () => {
  let fixture: ComponentFixture<AdminExpensesComponent>;
  let component: AdminExpensesComponent;
  let expenses: jasmine.SpyObj<ExpenseService>;
  let operational: jasmine.SpyObj<OperationalExpenseService>;
  let selectedOutlet: Subject<{ id: string }>;
  const rows: Expense[] = [
    { id: '1', date: '2026-02-10T00:00:00+05:30', expenseType: 'Rent', expenseSource: 'Offline',
      amount: 50, paymentMethod: 'Cash', notes: 'Offline note', recordedBy: 'Admin', createdAt: '', updatedAt: '' },
    { id: '2', date: '2026-02-16T00:00:00+05:30', expenseType: 'rent', expenseSource: 'Online',
      amount: 30, paymentMethod: 'UPI', notes: 'Online note', recordedBy: '', createdAt: '', updatedAt: '' },
    { id: '3', date: '2026-02-17T00:00:00+05:30', expenseType: 'Milk', expenseSource: 'Offline',
      amount: 100, paymentMethod: 'Cash', recordedBy: '', createdAt: '', updatedAt: '' },
    { id: '4', date: '2026-02-12T00:00:00+05:30', expenseType: 'Salary', expenseSource: 'Operational',
      amount: 200, paymentMethod: 'Cash', notes: 'Operational note', recordedBy: '', createdAt: '', updatedAt: '' }
  ];
  const monthly: OperationalExpense = {
    id: 'month', year: 2026, month: 2, totalOperationalCost: 280, transactionType: 'Cash',
    costInputs: [{ key: 'rent', label: 'Rent', expectedValue: 32000, actualValue: 280 }],
    notes: 'Monthly note', recordedBy: '', createdAt: '', updatedAt: ''
  };

  beforeEach(() => {
    expenses = jasmine.createSpyObj('ExpenseService', ['getAllExpensesByDateRange']);
    operational = jasmine.createSpyObj('OperationalExpenseService', ['getAllOperationalExpenses']);
    selectedOutlet = new Subject<{ id: string }>();
    expenses.getAllExpensesByDateRange.and.returnValue(of(rows));
    operational.getAllOperationalExpenses.and.returnValue(of([monthly]));
    TestBed.configureTestingModule({
      imports: [AdminExpensesComponent],
      providers: [
        provideHttpClient(),
        { provide: ExpenseService, useValue: expenses },
        { provide: OperationalExpenseService, useValue: operational },
        { provide: OfflineExpenseTypeService, useValue: {} },
        { provide: OnlineExpenseTypeService, useValue: {} },
        { provide: OutletService, useValue: { selectedOutlet$: selectedOutlet, getSelectedOutlet: () => null } },
        { provide: UIStore, useValue: {} }
      ]
    });
    fixture = TestBed.createComponent(AdminExpensesComponent);
    component = fixture.componentInstance;
    component.expenseViewRange = { startDate: '2026-02-10', endDate: '2026-02-16' };
  });

  it('renders expense totals and notes without operational costs', () => {
    fixture.detectChanges();
    const buttons = Array.from(fixture.nativeElement.querySelectorAll('button')) as HTMLButtonElement[];
    buttons.find(button => button.textContent?.includes('View Expenses'))!.click();
    fixture.detectChanges();

    expect(expenses.getAllExpensesByDateRange).toHaveBeenCalledWith('2026-02-10', '2026-02-16');
    expect(operational.getAllOperationalExpenses).not.toHaveBeenCalled();
    expect(component.expenseView?.total).toBe(80);
    expect(component.expenseView?.categories[0]).toEqual({ type: 'Rent', total: 80, count: 2, percentage: 100 });
    expect(component.expenseView?.dailyAverage).toBeCloseTo(80 / 7);
    expect(fixture.nativeElement.textContent).toContain('₹80.00');
    expect(fixture.nativeElement.textContent).toContain('Offline note');
    expect(fixture.nativeElement.textContent).toContain('Online note');
    expect(fixture.nativeElement.textContent).not.toContain('Monthly note');
    expect(fixture.nativeElement.textContent).not.toContain('Operational note');
    const sourceOptions = Array.from(fixture.nativeElement.querySelectorAll('.period-filters select option')) as HTMLOptionElement[];
    expect(sourceOptions.map(option => option.value)).toEqual(['All', 'Offline', 'Online']);
    expect(fixture.nativeElement.textContent).not.toContain('Milk');
  });

  it('filters by source and fetches only relevant data', () => {
    component.expenseViewSource = 'Online';
    component.openExpensePeriodView();
    expect(component.expenseView?.total).toBe(30);
    expect(component.expenseView?.records.map(record => record.notes)).toEqual(['Online note']);
    expect(operational.getAllOperationalExpenses).not.toHaveBeenCalled();
    component.expenseViewSource = 'Offline';
    component.loadExpensePeriodView();
    expect(component.expenseView?.total).toBe(50);
    expect(operational.getAllOperationalExpenses).not.toHaveBeenCalled();
  });

  it('opens only the clicked category entries and shows their notes and recorded-by details', () => {
    fixture.detectChanges();
    component.expenseViewRange.endDate = '2026-02-17';
    component.openExpensePeriodView();
    fixture.detectChanges();
    const rent = Array.from(fixture.nativeElement.querySelectorAll('.period-count')) as HTMLButtonElement[];
    const trigger = rent.find(button => button.getAttribute('aria-label')?.includes('Rent'))!;
    trigger.click();
    fixture.detectChanges();

    const dialog = fixture.nativeElement.querySelector('[role="dialog"]') as HTMLElement;
    expect(dialog.getAttribute('aria-modal')).toBe('true');
    expect(dialog.querySelector('h2')?.textContent).toBe('Rent');
    expect(dialog.querySelectorAll('.period-record').length).toBe(2);
    expect(dialog.textContent).toContain('Offline note');
    expect(dialog.textContent).toContain('Online note');
    expect(dialog.textContent).toContain('Recorded by: Admin');
    expect(dialog.textContent).toContain('₹80.00');
    expect(dialog.textContent).not.toContain('Milk');

    dialog.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    expect(component.showExpenseDetails).toBeFalse();
    expect(fixture.nativeElement.querySelector('[role="dialog"]')).toBeNull();
  });

  it('shows no-notes explicitly, supports all records, and closes on the backdrop', () => {
    fixture.detectChanges();
    component.expenseViewRange.endDate = '2026-02-17';
    component.openExpensePeriodView();
    fixture.detectChanges();
    const buttons = Array.from(fixture.nativeElement.querySelectorAll('.period-count')) as HTMLButtonElement[];
    buttons.find(button => button.getAttribute('aria-label')?.includes('Milk'))!.click();
    fixture.detectChanges();
    let dialog = fixture.nativeElement.querySelector('[role="dialog"]') as HTMLElement;
    expect(dialog.querySelectorAll('.period-record').length).toBe(1);
    expect(dialog.textContent).toContain('No notes');
    expect(dialog.textContent).not.toContain('Offline note');
    dialog.querySelector<HTMLButtonElement>('.btn-close')!.click();
    fixture.detectChanges();

    buttons.find(button => button.getAttribute('aria-label')?.includes('all'))!.click();
    fixture.detectChanges();
    dialog = fixture.nativeElement.querySelector('[role="dialog"]') as HTMLElement;
    expect(dialog.querySelectorAll('.period-record').length).toBe(3);
    expect(dialog.textContent).toContain('Milk');
    fixture.nativeElement.querySelector('.expense-details-overlay').click();
    fixture.detectChanges();
    expect(component.showExpenseDetails).toBeFalse();
  });

  it('rejects invalid ranges and reports errors without showing partial totals', () => {
    component.expenseViewRange = { startDate: '2026-02-16', endDate: '2026-02-10' };
    component.openExpensePeriodView();
    expect(component.expenseViewError).toContain('valid dates');
    expect(expenses.getAllExpensesByDateRange).not.toHaveBeenCalled();
    component.expenseViewRange = { startDate: '2026-02-10', endDate: '2026-02-16' };
    expenses.getAllExpensesByDateRange.and.returnValue(throwError(() => new Error('failed')));
    spyOn(console, 'error');
    component.loadExpensePeriodView();
    expect(component.expenseView).toBeNull();
    expect(component.expenseViewError).toContain('Unable to load');
  });

  it('cancels a pending result when the filters change', () => {
    const pending = new Subject<Expense[]>();
    expenses.getAllExpensesByDateRange.and.returnValue(pending);
    component.openExpensePeriodView();
    component.clearExpensePeriodView();
    pending.next(rows);
    pending.complete();
    expect(component.expenseView).toBeNull();
    expect(component.expenseViewLoading).toBeFalse();
  });

  it('reloads for a changed outlet and discards the old outlet result', () => {
    spyOn(component, 'loadExpenses');
    spyOn(component, 'loadOfflineExpenseTypes');
    spyOn(component, 'loadOnlineExpenseTypes');
    spyOn(component, 'loadOperationalExpenses');
    fixture.detectChanges();
    const oldRequest = new Subject<Expense[]>();
    const newRequest = new Subject<Expense[]>();
    expenses.getAllExpensesByDateRange.and.returnValues(oldRequest, newRequest);
    component.openExpensePeriodView();
    selectedOutlet.next({ id: 'another-outlet' });
    oldRequest.next(rows);
    oldRequest.complete();
    newRequest.next([rows[1]]);
    newRequest.complete();
    expect(component.expenseView?.total).toBe(30);
    expect(component.expenseView?.records.map(record => record.notes)).not.toContain('Offline note');
    expect(expenses.getAllExpensesByDateRange).toHaveBeenCalledTimes(2);
  });
});
