import { DEFAULT_OPERATIONAL_COST_TEMPLATE, OperationalExpense } from '../../services/operational-expense.service';
import { Order } from '../../services/order.service';
import { DashboardOnlineSale } from '../admin-dashboard/dashboard-overview';
import { Sales } from '../../services/sales.service';

const eligibleKeys = new Set([
  'staffSalaries', 'rent', 'electricity', 'lpgCookingGas', 'water',
  'internetCctv', 'localMarketing', 'emi'
]);

export interface MonthlyOpex {
  total: number;
  units: number;
  perItem: number;
  usesExpected: boolean;
  categories: { label: string; amount: number; source: 'actual' | 'expected' | 'default' }[];
}

export function calculateMonthlyOpex(
  expense: OperationalExpense | null,
  orders: Order[],
  onlineSales: DashboardOnlineSale[],
  offlineSales: Sales[]
): MonthlyOpex {
  const costInputs = expense?.costInputs ?? DEFAULT_OPERATIONAL_COST_TEMPLATE.map(cost => ({ ...cost, actualValue: 0 }));
  const selected = costInputs
    .filter(cost => eligibleKeys.has(cost.key))
    .map(cost => {
      if (!Number.isFinite(cost.actualValue) || cost.actualValue < 0 ||
          !Number.isFinite(cost.expectedValue) || cost.expectedValue < 0) {
        throw new Error('Monthly operating expense categories are incomplete or invalid.');
      }
      const source: 'actual' | 'expected' | 'default' = cost.actualValue > 0
        ? 'actual' : (!expense || cost.expectedIsDefault) ? 'default' : 'expected';
      return { key: cost.key, label: cost.label, amount: source === 'actual' ? cost.actualValue : cost.expectedValue, source };
    });
  if (selected.length !== eligibleKeys.size || new Set(selected.map(cost => cost.key)).size !== eligibleKeys.size) {
    throw new Error('Monthly operating expense categories are incomplete or invalid.');
  }
  const categories = selected.map(({ label, amount, source }) => ({ label, amount, source }));

  const itemLists = [
    ...orders.filter(order => ['served', 'delivered'].includes(order.status.toLowerCase())
      && order.paymentStatus !== 'refunded').map(order => order.items),
    ...onlineSales.filter(sale => sale.platform.trim().toLowerCase() !== 'web sales')
      .map(sale => sale.orderedItems),
    ...offlineSales.map(sale => sale.items)
  ];
  let units = 0;
  for (const items of itemLists) {
    if (!items?.length || items.some(item => !Number.isSafeInteger(item.quantity) || item.quantity <= 0)) {
      throw new Error('Some sales have missing or invalid item quantities; the allocation cannot be calculated.');
    }
    units += items.reduce((sum, item) => sum + item.quantity, 0);
  }
  if (!Number.isSafeInteger(units) || units <= 0) {
    throw new Error('No completed item sales were found for this month.');
  }
  const total = categories.reduce((sum, cost) => sum + cost.amount, 0);
  return { categories, total, units, perItem: total / units, usesExpected: categories.some(cost => cost.source !== 'actual') };
}
