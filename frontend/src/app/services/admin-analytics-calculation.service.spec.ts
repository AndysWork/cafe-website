import { AdminAnalyticsCalculationService } from './admin-analytics-calculation.service';

describe('monthly analytics proration', () => {
  const service = new AdminAnalyticsCalculationService();

  it('counts inclusive partial months and leap days across a year boundary', () => {
    const date = (value: string) => service.parseCalendarDate(value);
    expect(service.calculateProportionalMonthlyExpense(12, 2023, 310, date('2023-12-30'), date('2024-01-02'))).toBe(20);
    expect(service.calculateProportionalMonthlyExpense(1, 2024, 310, date('2023-12-30'), date('2024-01-02'))).toBe(20);
    expect(service.calculateProportionalMonthlyExpense(2, 2024, 290, date('2024-02-29'), date('2024-02-29'))).toBe(10);
    expect(service.calculateProportionalMonthlyExpense(3, 2024, 310, date('2024-02-29'), date('2024-02-29'))).toBe(0);
  });

  it('clamps a previous-month comparison without skipping into the current month', () => {
    expect(service.getPreviousMonthRange({ startDate: '2024-03-31', endDate: '2024-04-02' }))
      .toEqual({ startDate: '2024-02-29', endDate: '2024-03-02' });
  });

  it('groups online payouts by their IST day and month', () => {
    const metrics = service.calculatePlatformMetrics(
      [{ platform: 'Zomato', payout: 100, orderAt: '2026-01-31T20:00:00Z' }],
      'Zomato', [], { startDate: '2026-02-01', endDate: '2026-02-01' });
    expect(metrics.dailyTrend[0].date).toBe('2026-02-01');
    expect(metrics.monthlyData[0].month).toBe('Feb 2026');
  });
});
