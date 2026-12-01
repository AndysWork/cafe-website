import { HttpClient } from '@angular/common/http';
import { of } from 'rxjs';
import { OperationalExpense, OperationalExpenseService } from './operational-expense.service';

describe('OperationalExpenseService cost inputs', () => {
  const http = jasmine.createSpyObj<HttpClient>('HttpClient', ['get']);
  const service = new OperationalExpenseService(http);

  it('creates exactly the requested types with manually entered actuals', () => {
    const inputs = service.createDefaultCostInputs();
    expect(inputs.map(({ label, expectedValue, actualValue }) => [label, expectedValue, actualValue])).toEqual([
      ['Staff Salary', 80000, 0], ['Rent', 32000, 0], ['Electricity', 10000, 0],
      ['Internet + CCTV', 2000, 0], ['Cleaning', 10000, 0], ['Promotions', 4000, 0], ['EMI', 22000, 0]
    ]);
  });

  it('shows updated targets and retained actuals for old records without old types', () => {
    http.get.and.returnValue(of({
      costInputs: [
        { key: 'cleaningSupplies', label: 'Cleaning supplies', expectedValue: 3000, actualValue: 123 },
        { key: 'water', label: 'Water', expectedValue: 1000, actualValue: 400 }
      ],
      totalOperationalCost: 523
    } as OperationalExpense));
    service.getOperationalExpenseByMonthYear(2026, 1).subscribe(expense => {
      expect(expense.costInputs.length).toBe(7);
      expect(expense.costInputs[4]).toEqual({
        key: 'cleaningSupplies', label: 'Cleaning', expectedValue: 10000, actualValue: 123, expectedIsDefault: true
      });
      expect(expense.totalOperationalCost).toBe(123);
    });
  });

  it('preserves subsequently edited expected values in migrated records', () => {
    http.get.and.returnValue(of({
      costSchemaVersion: 1,
      costInputs: [{ key: 'rent', label: 'Rent', expectedValue: 34000, actualValue: 33000 }]
    } as OperationalExpense));
    service.getOperationalExpenseByMonthYear(2026, 1).subscribe(expense => {
      expect(expense.costInputs[1].expectedValue).toBe(34000);
      expect(expense.costInputs[1].expectedIsDefault).toBeFalse();
      expect(expense.totalOperationalCost).toBe(33000);
    });
  });
});
