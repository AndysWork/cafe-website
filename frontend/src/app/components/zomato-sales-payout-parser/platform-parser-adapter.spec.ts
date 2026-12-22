import { of } from 'rxjs';
import { OwnlyReport, OwnlyReportsService } from '../../services/ownly-reports.service';
import { SwiggyReport, SwiggyReportsService } from '../../services/swiggy-reports.service';
import { ownlyAdapter, swiggyAdapter } from './platform-parser-adapter';

describe('platform parser adapters', () => {
  it('maps Ownly customers, items and item gross without treating tax as a deduction', () => {
    const report: OwnlyReport = { startDate: '2026-12-15', endDate: '2026-12-22', orders: [
      { orderId: '1', date: '2026-12-15 12:00:00', status: 'Delivered', customer: 'Guest', items: [{ name: 'Tea', quantity: 2 }], itemGross: 100, payout: 100, discount: 0, packaging: 0, platformFee: 0, tax: 5, total: 105 }
    ], items: [{ name: 'Tea', quantity: 2, orders: 1, revenue: 100 }], customers: [{ name: 'Guest', orders: 1, payout: 100 }], daily: [],
      summary: { orders: 1, delivered: 1, cancelled: 0, gross: 100, payout: 100, discount: 0, packaging: 0, tax: 5, customerTotal: 105 } };
    const service = jasmine.createSpyObj<OwnlyReportsService>('ownly', ['range']);
    service.range.and.returnValue(of(report));
    ownlyAdapter(service).getDateRangeInsights(report.startDate, report.endDate).subscribe(data => {
      expect(data.orderHistorySummary.grossSales).toBe(100);
      expect(data.settlementSummary.totalPayout).toBe(100);
      expect(data.settlementSummary.governmentCharges).toBe(0);
      expect(data.platformCustomers?.[0].name).toBe('Guest');
      expect(data.itemSalesInsights[0].quantitySold).toBe(2);
    });
  });

  it('maps Swiggy customer-paid gross, order payout and report adjustments without mixing platforms', () => {
    const report: SwiggyReport = { startDate: '2026-11-01', endDate: '2026-11-07', restaurantId: '1', bankPayout: 253.28,
      orders: [{ orderId: '1', date: '2026-11-04 12:00:00', status: 'delivered', paymentType: 'prepaid', distance: 1, items: [], itemTotal: 367, packaging: 21, discount: 0, tax: 19.4, customerPaid: 407.4, commission: 89.63, fees: 126, taxesDeducted: 19.79, payout: 261.61 }],
      items: [], adjustments: [{ type: 'Ads', amount: -7.08, settled: -7.08, outstanding: 0 }, { type: 'Other', amount: -1.25, settled: -1.25, outstanding: 0 }],
      summary: { orders: 1, delivered: 1, cancelled: 0, itemTotal: 367, packaging: 21, discount: 0, tax: 19.4, customerPaid: 407.4, commission: 89.63, fees: 126, taxesDeducted: 19.79, orderPayout: 261.61, deductions: 8.33, additions: 0, netPayout: 253.28 } };
    const service = jasmine.createSpyObj<SwiggyReportsService>('swiggy', ['range']);
    service.range.and.returnValue(of(report));
    swiggyAdapter(service).getDateRangeInsights(report.startDate, report.endDate).subscribe(data => {
      expect(data.orderHistorySummary.grossSales).toBe(407.4);
      expect(data.settlementSummary.totalPayout).toBe(261.61);
      expect(data.settlementSummary.actualPayoutCredited).toBe(253.28);
      expect(data.settlementSummary.additionalDeductionsAdjusted).toBe(8.33);
      expect(data.settlementSummary.serviceFeeAndPmFee).toBe(126);
      expect(data.settlementSummary.governmentCharges).toBe(19.79);
      expect(data.platformCustomers).toEqual([]);
    });
  });
});
