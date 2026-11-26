import { OperationalExpense } from '../../services/operational-expense.service';
import { Order } from '../../services/order.service';
import { Sales } from '../../services/sales.service';
import { DashboardOnlineSale } from '../admin-dashboard/dashboard-overview';
import { calculateMonthlyOpex } from './monthly-opex';

describe('monthly Opex allocation', () => {
  const keys = ['staffSalaries', 'rent', 'electricity', 'lpgCookingGas', 'water', 'internetCctv', 'localMarketing', 'emi'];
  const expense: OperationalExpense = {
    id: 'one', month: 10, year: 2026,
    costInputs: [...keys.map(key => ({ key, label: key, actualValue: 100, expectedValue: 999 })),
      { key: 'cleaningSupplies', label: 'Cleaning', actualValue: 500, expectedValue: 0 }],
    totalOperationalCost: 1300, recordedBy: '', createdAt: '', updatedAt: '', transactionType: 'Cash'
  };
  const order = (status: Order['status'], quantity: number, paymentStatus: Order['paymentStatus'] = 'paid'): Order => ({
    id: status, userId: '', username: '', status, paymentStatus, paymentMethod: 'cash_at_counter',
    subtotal: 0, tax: 0, total: 0, createdAt: '', updatedAt: '',
    items: [{ menuItemId: 'item', name: 'Tea', quantity, price: 0, total: 0 }]
  });
  const online = (platform: string, quantity: number): DashboardOnlineSale => ({
    platform, orderAt: '2026-10-01', payout: 0, orderedItems: [{ itemName: 'Tea', quantity }]
  });
  const offline: Sales = {
    id: 'one', date: '2026-10-01', items: [{ itemName: 'Tea', quantity: 3, unitPrice: 1, totalPrice: 3 }],
    totalAmount: 3, paymentMethod: 'cash', recordedBy: '', createdAt: '', updatedAt: ''
  };

  it('allocates only selected actual expenses over separate completed sales without counting web sales twice', () => {
    const result = calculateMonthlyOpex(expense,
      [order('delivered', 2), order('served', 1), order('cancelled', 50), order('ready', 50), order('delivered', 50, 'refunded')],
      [online('Web Sales', 50), online('Zomato', 2)], [offline]);
    expect(result.total).toBe(800);
    expect(result.units).toBe(8);
    expect(result.perItem).toBe(100);
    expect(result.categories.length).toBe(8);
    expect(result.categories.every(category => category.source === 'actual')).toBeTrue();
    expect(result.usesExpected).toBeFalse();
  });

  it('uses expected amounts for zero actuals and labels the mixed sources', () => {
    const mixed = { ...expense, costInputs: expense.costInputs.map((cost, index) =>
      index === 0 ? { ...cost, actualValue: 0, expectedValue: 200 } : cost) };
    const result = calculateMonthlyOpex(mixed, [order('delivered', 2)], [], []);
    expect(result.total).toBe(900);
    expect(result.perItem).toBe(450);
    expect(result.categories[0]).toEqual({ label: keys[0], amount: 200, source: 'expected' });
    expect(result.categories[1].source).toBe('actual');
    expect(result.usesExpected).toBeTrue();
  });

  it('uses and labels default expected amounts when the monthly record is absent', () => {
    const result = calculateMonthlyOpex(null, [order('delivered', 2)], [], []);
    expect(result.total).toBe(147000);
    expect(result.perItem).toBe(73500);
    expect(result.categories.every(category => category.source === 'default')).toBeTrue();
  });

  it('does not calculate an allocation when sales or item quantities are missing', () => {
    expect(() => calculateMonthlyOpex(expense, [], [], [])).toThrowError(/No completed item sales/);
    expect(() => calculateMonthlyOpex(expense, [], [online('Zomato', 0)], [])).toThrowError(/invalid item quantities/);
    expect(() => calculateMonthlyOpex({ ...expense, costInputs: [] }, [order('delivered', 1)], [], []))
      .toThrowError(/categories are incomplete/);
    const invalid = { ...expense, costInputs: expense.costInputs.map((cost, index) =>
      index === 0 ? { ...cost, actualValue: 0, expectedValue: -1 } : cost) };
    expect(() => calculateMonthlyOpex(invalid, [order('delivered', 1)], [], []))
      .toThrowError(/categories are incomplete or invalid/);
  });
});
