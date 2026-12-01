import { provideHttpClient } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { EMPTY } from 'rxjs';
import { AdminExpensesComponent } from '../admin-expenses/admin-expenses.component';
import { ExpenseService } from '../../services/expense.service';
import { OfflineExpenseTypeService } from '../../services/offline-expense-type.service';
import { OnlineExpenseTypeService } from '../../services/online-expense-type.service';
import { OperationalExpense, OperationalExpenseService } from '../../services/operational-expense.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { OperationalExpensesComponent } from './operational-expenses.component';

describe('manual operational expense entry', () => {
  let expenseService: jasmine.SpyObj<ExpenseService>;
  let operationalService: OperationalExpenseService;
  let expense: OperationalExpense;

  beforeEach(() => {
    expenseService = jasmine.createSpyObj<ExpenseService>('ExpenseService', ['getExpensesByDateRange']);
    TestBed.configureTestingModule({
      imports: [OperationalExpensesComponent, AdminExpensesComponent],
      providers: [
        provideHttpClient(),
        { provide: ExpenseService, useValue: expenseService },
        { provide: OfflineExpenseTypeService, useValue: {} },
        { provide: OnlineExpenseTypeService, useValue: {} },
        { provide: OutletService, useValue: { selectedOutlet$: EMPTY, getSelectedOutlet: () => null } },
        { provide: UIStore, useValue: {} }
      ]
    });
    operationalService = TestBed.inject(OperationalExpenseService);
    expense = {
      id: 'one', month: 1, year: 2026, costInputs: operationalService.createDefaultCostInputs(),
      totalOperationalCost: 150, recordedBy: 'Admin', createdAt: '', updatedAt: '', transactionType: 'Cash'
    };
    expense.costInputs[0].actualValue = 150;
  });

  it('keeps entered values when opening the dedicated form', () => {
    const fixture = TestBed.createComponent(OperationalExpensesComponent);
    fixture.componentInstance.openEditModal(expense);
    fixture.detectChanges();

    fixture.componentInstance.formData.year = 2027;
    fixture.detectChanges();
    expect(fixture.componentInstance.formData.costInputs[0].actualValue).toBe(150);
    expect(fixture.nativeElement.textContent).not.toContain('Auto-fill');
    expect(expenseService.getExpensesByDateRange).not.toHaveBeenCalled();
  });

  it('keeps entered values when opening the admin form', () => {
    const fixture = TestBed.createComponent(AdminExpensesComponent);
    fixture.componentInstance.currentExpenseSource = 'Operational';
    fixture.componentInstance.openOperationalEditModal(expense);
    fixture.detectChanges();

    fixture.componentInstance.operationalFormData.year = 2027;
    fixture.detectChanges();
    expect(fixture.componentInstance.operationalFormData.costInputs[0].actualValue).toBe(150);
    expect(fixture.nativeElement.textContent).not.toContain('Auto-fill');
    expect(expenseService.getExpensesByDateRange).not.toHaveBeenCalled();
  });
});
