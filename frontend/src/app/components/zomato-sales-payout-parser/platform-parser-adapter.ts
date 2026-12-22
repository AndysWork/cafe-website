import { Observable, map } from 'rxjs';
import { OwnlyReport, OwnlyReportsService } from '../../services/ownly-reports.service';
import { SwiggyReport, SwiggyReportsService } from '../../services/swiggy-reports.service';
import { ParseResponse, SavedInsightSnapshot, ZomatoSalesPayoutInsights } from '../../services/zomato-sales-payout-insights.service';

export interface ParserInsightsService {
  parseReports(order: File, settlement: File): Observable<ParseResponse>;
  listSavedSnapshots(): Observable<SavedInsightSnapshot[]>;
  getDateRangeInsights(start: string, end: string): Observable<ZomatoSalesPayoutInsights>;
  deleteSavedInsights(start: string, end: string): Observable<number>;
}

type PlatformOrder = { orderId: string; date: string; status: string; items: { name: string; quantity: number }[]; gross: number; payout: number | null; discount: number; packaging: number; customer?: string; distance?: number; deductions?: number; tax?: number; taxDeducted?: number; customerPaid?: number };
type PlatformReport = { start: string; end: string; orders: PlatformOrder[]; items: { name: string; quantity: number; orders?: number; revenue?: number }[]; customers?: { name: string; orders: number; payout: number }[]; bankPayout?: number | null; settlement?: { date?: string; utr?: string }; adjustments?: { type: string; amount: number; settled: number; outstanding: number; reference?: string; notes?: string }[]; platform: 'Ownly' | 'Swiggy'; };

const round = (value: number) => Math.round(value * 100) / 100;
const hour = (date: string) => Number(date.slice(11, 13)) || 0;
const hourLabel = (value: number) => `${String(value).padStart(2, '0')}:00-${String((value + 1) % 24).padStart(2, '0')}:00`;
const delivered = (order: PlatformOrder) => order.status.toLowerCase() === 'delivered';

function ownly(report: OwnlyReport): PlatformReport {
  return { platform: 'Ownly', start: report.startDate, end: report.endDate, items: report.items, customers: report.customers, bankPayout: report.summary.payout,
    orders: report.orders.map(o => ({ orderId: o.orderId, date: o.date, status: o.status, items: o.items, gross: o.itemGross, payout: o.payout,
      discount: o.discount, packaging: o.packaging, customer: o.customer, tax: o.tax, customerPaid: o.total })) };
}
function swiggy(report: SwiggyReport): PlatformReport {
  return { platform: 'Swiggy', start: report.startDate, end: report.endDate, bankPayout: report.bankPayout ?? null, settlement: { date: report.settlementDate, utr: report.utr }, adjustments: report.adjustments,
    items: report.items.map(i => ({ name: i.name, quantity: i.quantity, orders: i.orders, revenue: i.price })),
    orders: report.orders.map(o => ({ orderId: o.orderId, date: o.date, status: o.status, items: o.items, gross: o.itemTotal, payout: o.payout,
      discount: o.discount, packaging: o.packaging, distance: o.distance, deductions: o.fees + o.taxesDeducted, tax: o.tax, taxDeducted: o.taxesDeducted, customerPaid: o.customerPaid })) };
}

function insights(report: PlatformReport): ZomatoSalesPayoutInsights {
  const orders = report.orders.filter(delivered);
  const gross = round(orders.reduce((sum, o) => sum + (report.platform === 'Swiggy' ? o.customerPaid ?? o.gross : o.gross), 0));
  const payout = round(report.orders.reduce((sum, o) => sum + (o.payout ?? 0), 0));
  const discounts = round(orders.reduce((sum, o) => sum + o.discount, 0));
  const packaging = round(orders.reduce((sum, o) => sum + o.packaging, 0));
  const tax = round(report.platform === 'Swiggy' ? orders.reduce((sum, o) => sum + (o.taxDeducted ?? 0), 0) : 0);
  const deductions = round(orders.reduce((sum, o) => sum + (o.deductions ?? 0), 0));
  const distance = orders.filter(o => o.distance != null);
  const days = new Map<string, { date: string; orders: number; grossSales: number; discounts: number }>();
  const hours = new Map<number, { hourLabel: string; orders: number; grossSales: number; averageOrderValue: number }>();
  for (const order of orders) {
    const day = order.date.slice(0, 10);
    const d = days.get(day) || { date: day, orders: 0, grossSales: 0, discounts: 0 };
    const sales = report.platform === 'Swiggy' ? order.customerPaid ?? order.gross : order.gross;
    d.orders++; d.grossSales += sales; d.discounts += order.discount; days.set(day, d);
    const h = hour(order.date); const row = hours.get(h) || { hourLabel: hourLabel(h), orders: 0, grossSales: 0, averageOrderValue: 0 };
    row.orders++; row.grossSales += sales; hours.set(h, row);
  }
  for (const row of hours.values()) row.averageOrderValue = round(row.grossSales / row.orders);
  for (const row of days.values()) { row.grossSales = round(row.grossSales); row.discounts = round(row.discounts); }
  const daily = [...days.values()].sort((a, b) => a.date.localeCompare(b.date));
  const hourly = [...hours.values()].sort((a, b) => b.orders - a.orders || b.grossSales - a.grossSales);
  const topDay = [...daily].sort((a, b) => b.grossSales - a.grossSales)[0];
  const adjustments = report.adjustments || [];
  const additionalDeductions = round(adjustments.filter(a => a.settled < 0).reduce((sum, a) => sum - a.settled, 0));
  const additionalAdditions = round(adjustments.filter(a => a.settled > 0).reduce((sum, a) => sum + a.settled, 0));
  const bankPayout = report.bankPayout === undefined ? null : report.bankPayout;
  const hasPayout = report.orders.filter(o => o.payout !== null);
  const settlementDaily = new Map<string, { date: string; orders: number; netOrderValue: number; payout: number; netDeductions: number }>();
  for (const order of hasPayout) {
    const date = order.date.slice(0, 10);
    const d = settlementDaily.get(date) || { date, orders: 0, netOrderValue: 0, payout: 0, netDeductions: 0 };
    d.orders++; d.netOrderValue += order.gross; d.payout += order.payout ?? 0; d.netDeductions += order.deductions ?? 0; settlementDaily.set(date, d);
  }
  const dailySettlement = [...settlementDaily.values()].sort((a, b) => a.date.localeCompare(b.date));
  const topPayout = [...dailySettlement].sort((a, b) => b.payout - a.payout)[0];
  const matched = orders.filter(o => o.payout !== null);
  const unavailable = report.platform === 'Ownly' ? 'Ownly reports do not include ratings, reviews, kitchen preparation or rider wait timings.'
    : 'Swiggy reports do not include customer names, ratings or reviews. Kitchen preparation and rider wait timings are not provided.';
  return {
    period: { startDate: report.start, endDate: report.end },
    notices: [unavailable],
    orderHistorySummary: { totalOrders: report.orders.length, deliveredOrders: orders.length, cancelledOrRejectedOrders: report.orders.length - orders.length,
      grossSales: gross, averageOrderValue: orders.length ? round(gross / orders.length) : 0, totalDiscount: discounts, promoDiscount: 0,
      otherRestaurantDiscount: discounts, goldDiscount: 0, brandPackDiscount: 0, packagingCharges: packaging,
      averageDistanceKm: distance.length ? round(distance.reduce((sum, o) => sum + (o.distance ?? 0), 0) / distance.length) : 0,
      averageKptMinutes: 0, averageRiderWaitMinutes: 0, ratedOrders: 0, averageRating: 0, peakOrderHour: hourly[0]?.hourLabel ?? null,
      peakOrderHourOrders: hourly[0]?.orders ?? 0, topSalesDay: topDay?.date ?? null, topSalesDayGrossSales: topDay?.grossSales ?? 0,
      orderMarkingIssues: 0, customerComplaintCount: 0 },
    settlementSummary: { totalOrders: hasPayout.length, settledOrders: hasPayout.length, unsettledOrders: 0, netOrderValue: gross,
      totalPayout: payout, settledPayout: payout, netDeductions: deductions, netAdditions: 0, serviceFeeAndPmFee: report.platform === 'Swiggy' ? deductions - tax : 0,
      taxesOnServiceFee: 0, governmentCharges: tax, otherOrderLevelDeductions: 0, totalUnsettledAmount: 0, tds194OTotal: 0,
      additionalDeductionsAdjusted: additionalDeductions, additionalAdditionsAdjusted: additionalAdditions, actualPayoutCredited: bankPayout,
      averagePayoutPerOrder: hasPayout.length ? round(payout / hasPayout.length) : 0, topPayoutDay: topPayout?.date ?? null, topPayoutDayAmount: topPayout?.payout ?? 0 },
    reconciliation: { matchedDeliveredOrders: matched.length, missingInSettlementCount: orders.length - matched.length, missingInOrderHistoryCount: 0,
      missingInSettlementOrderIds: orders.filter(o => o.payout === null).map(o => o.orderId), missingInOrderHistoryOrderIds: [],
      csvGrossSales: gross, settlementPayout: payout, grossToPayoutDifference: round(gross - payout), payoutToGrossPercent: gross ? round(payout / gross * 100) : 0,
      deliveredOrderCoveragePercent: orders.length ? round(matched.length / orders.length * 100) : 0 },
    dailySales: daily, dailySettlement, hourlyOrderInsights: hourly,
    itemSalesInsights: report.items.map(i => ({ itemName: i.name, quantitySold: i.quantity, ordersContainingItem: i.orders ?? 0, estimatedGrossSales: round(i.revenue ?? 0) })),
    topDiscountConstructs: [], detailedDiscountInsights: [],
    additionalDeductionDetails: adjustments.map(a => ({ section: a.type, isAddition: a.settled > 0, type: a.type, reference: [a.reference, a.notes].filter(Boolean).join(' · '), period: '',
      settlementStatus: a.outstanding ? 'Outstanding' : 'Settled', totalAmount: Math.abs(a.amount), adjustedAmount: Math.abs(a.settled), outstandingAmount: a.outstanding })),
    additionalDeductionTotals: [], topLossOrders: hasPayout.map(o => ({ orderId: o.orderId, orderDate: o.date, netOrderValue: o.gross, netDeductions: o.deductions ?? 0,
      payout: o.payout ?? 0, deductionRatePercent: o.gross ? round((o.deductions ?? 0) / o.gross * 100) : 0 })).sort((a, b) => b.netDeductions - a.netDeductions).slice(0, 10),
    kitchenOrders: null,
    platformOrders: report.orders.map(o => ({ orderId: o.orderId, date: o.date, status: o.status, customer: o.customer || '', items: o.items.map(i => `${i.quantity} × ${i.name}`).join(', '),
      gross: o.gross, payout: o.payout, payment: o.customerPaid ?? null })),
    platformCustomers: report.customers || [], platformSettlement: report.settlement
  };
}

export function ownlyAdapter(service: OwnlyReportsService): ParserInsightsService {
  return {
    parseReports: (file) => service.parse(file).pipe(map(response => ({ success: true, data: insights(ownly(response.data)),
      persisted: { id: response.persisted.id, outletId: '', periodStartDate: response.data.startDate, periodEndDate: response.data.endDate, updatedAt: '' } }))),
    listSavedSnapshots: () => service.list().pipe(map(rows => rows.map(row => ({ ...row, data: insights(ownly(row.data)) })))),
    getDateRangeInsights: (start, end) => service.range(start, end).pipe(map(report => insights(ownly(report)))),
    deleteSavedInsights: (start, end) => service.delete(start, end).pipe(map(response => response.deletedCount))
  };
}

export function swiggyAdapter(service: SwiggyReportsService): ParserInsightsService {
  return {
    parseReports: (orders, annexure) => service.parse(orders, annexure).pipe(map(response => ({ success: true, data: insights(swiggy(response.data)),
      persisted: { id: response.persisted.id, outletId: '', periodStartDate: response.data.startDate, periodEndDate: response.data.endDate, updatedAt: '' } }))),
    listSavedSnapshots: () => service.list().pipe(map(rows => rows.map(row => ({ ...row, parsedBy: row.parsedBy || '', updatedAt: row.updatedAt || '', data: insights(swiggy(row.data)) })))),
    getDateRangeInsights: (start, end) => service.range(start, end).pipe(map(report => insights(swiggy(report)))),
    deleteSavedInsights: (start, end) => service.delete(start, end).pipe(map(response => response.deletedCount))
  };
}
