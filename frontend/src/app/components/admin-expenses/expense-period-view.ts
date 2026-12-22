import { Expense } from '../../services/expense.service';
import { DateRange } from '../../services/admin-analytics-calculation.service';
import { getIstDaysDifference, getIstInputDate } from '../../utils/date-utils';

export type ExpenseViewSource = 'All' | 'Offline' | 'Online';

export interface ExpenseViewRecord {
  id: string;
  source: string;
  date: string;
  type: string;
  amount: number;
  paymentMethod: string;
  recordedBy?: string;
  notes?: string;
}

export interface ExpensePeriodView {
  total: number;
  dailyAverage: number;
  categories: { type: string; total: number; count: number; percentage: number }[];
  sources: { source: string; total: number }[];
  records: ExpenseViewRecord[];
}

export function buildExpensePeriodView(
  expenses: Expense[], range: DateRange, source: ExpenseViewSource
): ExpensePeriodView {
  const categories = new Map<string, { type: string; total: number; count: number }>();
  const sourceTotals = new Map<string, number>();
  const records: ExpenseViewRecord[] = [];
  const addCategory = (type: string, amount: number) => {
    const key = type.toLowerCase();
    const category = categories.get(key) || { type, total: 0, count: 0 };
    category.total += amount;
    category.count++;
    categories.set(key, category);
  };
  const addRecord = (record: ExpenseViewRecord) => {
    records.push(record);
    sourceTotals.set(record.source, (sourceTotals.get(record.source) || 0) + record.amount);
  };

  for (const expense of expenses) {
    const date = getIstInputDate(expense.date);
    const rawSource = expense.expenseSource?.trim() || 'Unspecified';
    const expenseSource = rawSource.toLowerCase() === 'offline' ? 'Offline'
      : rawSource.toLowerCase() === 'online' ? 'Online' : rawSource;
    if (expenseSource.toLowerCase() === 'operational' || date < range.startDate || date > range.endDate
      || (source !== 'All' && expenseSource.toLowerCase() !== source.toLowerCase())) continue;
    const type = expense.expenseType?.trim() || 'Unspecified';
    addCategory(type, expense.amount);
    addRecord({
      id: `expense-${expense.id}`, source: expenseSource, date,
      type, amount: expense.amount, paymentMethod: expense.paymentMethod,
      recordedBy: expense.recordedBy, notes: expense.notes
    });
  }

  const total = records.reduce((sum, record) => sum + record.amount, 0);
  return {
    total,
    dailyAverage: total / (getIstDaysDifference(range.startDate, range.endDate) + 1),
    categories: Array.from(categories.values(), data => ({
      ...data, percentage: total > 0 ? data.total / total * 100 : 0
    })).sort((a, b) => b.total - a.total || a.type.localeCompare(b.type)),
    sources: Array.from(sourceTotals, ([sourceName, amount]) => ({ source: sourceName, total: amount }))
      .sort((a, b) => b.total - a.total),
    records: records.sort((a, b) => b.date.localeCompare(a.date) || a.id.localeCompare(b.id))
  };
}
