import { Injectable } from '@angular/core';
import {
  convertToIst,
  formatIstDate,
  getIstInputDate,
  getIstStartOfDay,
  getIstEndOfDay,
  getIstDaysDifference,
} from '../utils/date-utils';
import { OperationalExpense } from './operational-expense.service';
import { calculateRevenueBreakdown, DashboardZomatoAdjustment } from '../components/admin-dashboard/dashboard-overview';

export interface DateRange {
  startDate: string;
  endDate: string;
}

@Injectable({ providedIn: 'root' })
export class AdminAnalyticsCalculationService {

  getOnlineSalePayout(sale: any): number {
    return sale.payout != null
      ? Number(sale.payout)
      : (sale.billSubTotal || 0) + (sale.packagingCharges || 0)
        - (sale.discountAmount || 0) - (sale.platformDeduction || 0);
  }

  getZomatoReportAdjustment(adjustments: DashboardZomatoAdjustment[], range: DateRange) {
    return calculateRevenueBreakdown([], [], adjustments.filter(report => (report.platform || 'Zomato').toLowerCase() === 'zomato'), range.startDate, range.endDate).zomato;
  }

  getOwnlyReportAdjustment(adjustments: DashboardZomatoAdjustment[], range: DateRange) {
    return calculateRevenueBreakdown([], [], adjustments.filter(report => (report.platform || '').toLowerCase() === 'ownly'), range.startDate, range.endDate).ownly;
  }

  getSwiggyReportAdjustment(adjustments: DashboardZomatoAdjustment[], range: DateRange) {
    return calculateRevenueBreakdown([], [], adjustments.filter(report => (report.platform || '').toLowerCase() === 'swiggy'), range.startDate, range.endDate).swiggy;
  }

  getOperationalCostBreakdown(expenses: OperationalExpense[], dateRange: DateRange): { label: string; total: number }[] {
    const start = this.parseCalendarDate(dateRange.startDate);
    const end = this.parseCalendarDate(dateRange.endDate);
    const totals = new Map<string, number>();
    for (const expense of expenses) {
      for (const cost of expense.costInputs) {
        const amount = this.calculateProportionalMonthlyExpense(expense.month, expense.year, cost.actualValue, start, end);
        if (amount !== 0) totals.set(cost.label, (totals.get(cost.label) || 0) + amount);
      }
    }
    return Array.from(totals, ([label, total]) => ({ label, total })).sort((a, b) => b.total - a.total);
  }

  parseCalendarDate(value: string): Date {
    const [year, month, day] = value.split('-').map(Number);
    return new Date(year, month - 1, day);
  }

  getPreviousMonthRange(range: DateRange): DateRange {
    const start = this.parseCalendarDate(range.startDate);
    const previousStart = new Date(start.getFullYear(), start.getMonth() - 1, 1);
    const lastDay = new Date(previousStart.getFullYear(), previousStart.getMonth() + 1, 0).getDate();
    previousStart.setDate(Math.min(start.getDate(), lastDay));
    const previousEnd = new Date(previousStart);
    previousEnd.setDate(previousEnd.getDate() + getIstDaysDifference(range.startDate, range.endDate));
    const format = (date: Date) => `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
    return { startDate: format(previousStart), endDate: format(previousEnd) };
  }

  filterByDateRange(sales: any[], dateRange: DateRange): any[] {
    const start = getIstStartOfDay(dateRange.startDate);
    const end = getIstEndOfDay(dateRange.endDate);
    return sales.filter((sale) => {
      const saleDate = new Date(sale.date);
      return saleDate >= start && saleDate <= end;
    });
  }

  calculateWeeklyTrend(salesData: any[]): { week: string; total: number }[] {
    const weeks = new Map<string, number>();
    salesData.forEach((sale) => {
      const date = convertToIst(new Date(sale.date));
      const weekStart = new Date(date);
      weekStart.setDate(date.getDate() - date.getDay());
      const weekKey = getIstInputDate(weekStart);
      weeks.set(weekKey, (weeks.get(weekKey) || 0) + sale.totalAmount);
    });
    return Array.from(weeks.entries())
      .map(([week, total]) => ({ week: formatIstDate(new Date(week)), total }))
      .sort((a, b) => new Date(b.week).getTime() - new Date(a.week).getTime())
      .slice(0, 4);
  }

  calculateMonthlyComparison(salesData: any[]): { month: string; total: number; transactions: number }[] {
    const months = new Map<string, { total: number; transactions: number }>();
    salesData.forEach((sale) => {
      const date = convertToIst(new Date(sale.date));
      const monthKey = `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}`;
      const existing = months.get(monthKey) || { total: 0, transactions: 0 };
      months.set(monthKey, {
        total: existing.total + sale.totalAmount,
        transactions: existing.transactions + 1,
      });
    });
    return Array.from(months.entries())
      .map(([month, data]) => ({
        month: formatIstDate(new Date(month + '-01'), { month: 'short', year: 'numeric' }),
        ...data,
      }))
      .sort((a, b) => b.month.localeCompare(a.month))
      .slice(0, 6)
      .reverse();
  }

  calculatePeakDays(salesData: any[]): { day: string; total: number }[] {
    const days = new Map<string, number>();
    salesData.forEach((sale) => {
      const day = sale.date.split('T')[0];
      days.set(day, (days.get(day) || 0) + sale.totalAmount);
    });
    return Array.from(days.entries())
      .map(([day, total]) => ({ day: formatIstDate(new Date(day)), total }))
      .sort((a, b) => b.total - a.total)
      .slice(0, 5);
  }

  calculateGrowthRate(salesData: any[], allSalesData: any[], dateRange: DateRange): number {
    const currentPeriodTotal = salesData.reduce((sum, sale) => sum + sale.totalAmount, 0);
    const startDate = getIstStartOfDay(dateRange.startDate);
    const endDate = getIstEndOfDay(dateRange.endDate);
    const daysDiff = Math.floor((endDate.getTime() - startDate.getTime()) / (1000 * 60 * 60 * 24));

    const prevStartDate = new Date(startDate);
    prevStartDate.setMonth(prevStartDate.getMonth() - 1);
    const prevEndDate = new Date(prevStartDate);
    prevEndDate.setDate(prevEndDate.getDate() + daysDiff);

    const prevPeriodSales = allSalesData.filter((sale) => {
      const saleDate = new Date(sale.date);
      return saleDate >= prevStartDate && saleDate <= prevEndDate;
    });
    const prevPeriodTotal = prevPeriodSales.reduce((sum, sale) => sum + sale.totalAmount, 0);

    if (prevPeriodTotal === 0) {
      return currentPeriodTotal > 0 ? 100 : 0;
    }
    return ((currentPeriodTotal - prevPeriodTotal) / prevPeriodTotal) * 100;
  }

  calculateCategoryBreakdown(salesData: any[], categorizeItem: (name: string) => string): { category: string; count: number; revenue: number }[] {
    const categories = new Map<string, { count: number; revenue: number }>();
    salesData.forEach((sale) => {
      sale.items.forEach((item: any) => {
        const category = categorizeItem(item.itemName);
        const existing = categories.get(category) || { count: 0, revenue: 0 };
        categories.set(category, {
          count: existing.count + item.quantity,
          revenue: existing.revenue + item.totalPrice,
        });
      });
    });
    return Array.from(categories.entries())
      .map(([category, data]) => ({ category, ...data }))
      .sort((a, b) => b.revenue - a.revenue);
  }

  categorizeItem(itemName: string): string {
    if (itemName.includes('Tea -')) return 'Tea Variants';
    if (itemName.toLowerCase().includes('tea')) return 'Tea Products';
    if (itemName.toLowerCase().includes('coffee')) return 'Coffee';
    if (itemName.toLowerCase().includes('biscuit') || itemName.toLowerCase().includes('snacks')) return 'Snacks';
    if (itemName.toLowerCase().includes('water') || itemName.toLowerCase().includes('campa')) return 'Beverages';
    if (itemName.toLowerCase().includes('cigarete')) return 'Tobacco';
    return 'Others';
  }

  calculatePlatformMetrics(sales: any[], platform: string, platformCharges: any[], dateRange: DateRange,
    adjustments: DashboardZomatoAdjustment[] = []): any {
    const totalOrders = sales.length;
    const totalDeduction = sales.reduce((sum, s) => sum + (s.platformDeduction || 0), 0);
    const itemSubtotal = sales.reduce((sum, s) => sum + (s.billSubTotal || 0), 0);
    const totalPackaging = sales.reduce((sum, s) => sum + (s.packagingCharges || 0), 0);
    const avgPackagingPerOrder = totalOrders ? totalPackaging / totalOrders : 0;
    const ordersWithPackaging = sales.filter((s) => (s.packagingCharges || 0) > 0).length;
    const packagingUsagePercent = totalOrders > 0 ? (ordersWithPackaging / totalOrders) * 100 : 0;

    const totalDiscount = sales.reduce((sum, s) => sum + (s.discountAmount || 0), 0);
    const ordersWithDiscount = sales.filter((s) => (s.discountAmount || 0) > 0).length;
    const avgDiscountPerOrder = totalOrders ? totalDiscount / totalOrders : 0;
    const discountUsagePercent = totalOrders > 0 ? (ordersWithDiscount / totalOrders) * 100 : 0;

    const totalFreebies = sales.reduce((sum, s) => sum + (s.freebies || 0), 0);
    const ordersWithFreebies = sales.filter((s) => (s.freebies || 0) > 0).length;
    const avgFreebiesPerOrder = totalOrders ? totalFreebies / totalOrders : 0;
    const freebiesUsagePercent = totalOrders > 0 ? (ordersWithFreebies / totalOrders) * 100 : 0;

    const startDate = this.parseCalendarDate(dateRange.startDate);
    const endDate = this.parseCalendarDate(dateRange.endDate);
    const startMonth = startDate.getMonth() + 1;
    const startYear = startDate.getFullYear();
    const endMonth = endDate.getMonth() + 1;
    const endYear = endDate.getFullYear();

    const totalMonthlyCharges = platformCharges
      .filter((pc: any) => {
        const chargePlatform = (pc.platform || '').toLowerCase();
        if (platform === 'All') {
          if (!['zomato', 'swiggy', 'ownly'].includes(chargePlatform)) return false;
        } else if (chargePlatform !== platform.toLowerCase()) return false;
        if (pc.year < startYear || pc.year > endYear) return false;
        if (pc.year === startYear && pc.year === endYear) {
          return pc.month >= startMonth && pc.month <= endMonth;
        }
        if (pc.year === startYear) return pc.month >= startMonth;
        if (pc.year === endYear) return pc.month <= endMonth;
        return true;
      })
      .reduce((sum: number, pc: any) => sum + this.calculateProportionalMonthlyExpense(
        pc.month, pc.year, pc.charges || 0, startDate, endDate), 0);

    const applicableAdjustments = platform === 'All' ? adjustments
      : platform === 'Zomato' ? adjustments.filter(report => (report.platform || 'Zomato').toLowerCase() === 'zomato')
      : platform === 'Ownly' ? adjustments.filter(report => (report.platform || '').toLowerCase() === 'ownly')
      : platform === 'Swiggy' ? adjustments.filter(report => (report.platform || '').toLowerCase() === 'swiggy') : [];
    const zomatoAdjustment = this.getZomatoReportAdjustment(applicableAdjustments, dateRange);
    const ownlyAdjustment = this.getOwnlyReportAdjustment(applicableAdjustments, dateRange);
    const swiggyAdjustment = this.getSwiggyReportAdjustment(applicableAdjustments, dateRange);
    const reportAdjustment = { netPayout: zomatoAdjustment.netPayout + ownlyAdjustment.netPayout + swiggyAdjustment.netPayout,
      partialReports: zomatoAdjustment.partialReports + ownlyAdjustment.partialReports + swiggyAdjustment.partialReports };
    const totalIncome = sales.reduce((sum, sale) => sum + this.getOnlineSalePayout(sale), 0) - totalMonthlyCharges
      + reportAdjustment.netPayout;
    const dates = [...new Set(sales.map((s) => getIstInputDate(s.orderAt)))];
    const daysInRange = dates.length;
    const dailyAverage = totalIncome / Math.max(daysInRange, 1);
    const avgOrdersPerDay = totalOrders / Math.max(daysInRange, 1);
    const avgIncomePerOrder = totalOrders ? totalIncome / totalOrders : 0;
    const avgDeductionPercent = totalDeduction > 0 && totalIncome + totalMonthlyCharges > 0
      ? (totalDeduction / (totalIncome + totalMonthlyCharges + totalDeduction)) * 100 : 0;

    const ratingsWithValues = sales.filter((s) => s.rating && s.rating > 0);
    const avgRating = ratingsWithValues.length > 0
      ? ratingsWithValues.reduce((sum, s) => sum + s.rating, 0) / ratingsWithValues.length : 0;

    const salesWithDistance = sales.filter((s) => s.distance && s.distance > 0);
    const avgDistance = salesWithDistance.length > 0
      ? salesWithDistance.reduce((sum, s) => sum + s.distance, 0) / salesWithDistance.length : 0;
    const minDistance = salesWithDistance.length > 0 ? Math.min(...salesWithDistance.map((s) => s.distance)) : 0;
    const maxDistance = salesWithDistance.length > 0 ? Math.max(...salesWithDistance.map((s) => s.distance)) : 0;

    const distanceRanges = salesWithDistance.map((s) => {
      const km = s.distance;
      if (km < 2) return '0-2 km';
      if (km < 5) return '2-5 km';
      if (km < 10) return '5-10 km';
      return '10+ km';
    });
    const rangeCounts = distanceRanges.reduce((acc, range) => {
      acc[range] = (acc[range] || 0) + 1;
      return acc;
    }, {} as any);
    const commonDistanceRange = Object.entries(rangeCounts).sort(
      ([, a]: any, [, b]: any) => b - a
    )[0]?.[0] || 'N/A';

    const itemMap = new Map<string, { count: number; quantity: number }>();
    sales.forEach((sale) => {
      if (sale.orderedItems) {
        try {
          const items = typeof sale.orderedItems === 'string' ? JSON.parse(sale.orderedItems) : sale.orderedItems;
          if (Array.isArray(items)) {
            items.forEach((item: any) => {
              const name = item.name || item.itemName || 'Unknown Item';
              const qty = parseInt(item.quantity || '1');
              const existing = itemMap.get(name) || { count: 0, quantity: 0 };
              itemMap.set(name, { count: existing.count + 1, quantity: existing.quantity + qty });
            });
          }
        } catch (e) {}
      }
    });
    const topItems = Array.from(itemMap.entries())
      .map(([name, data]) => ({ name, ...data }))
      .sort((a, b) => b.count - a.count)
      .slice(0, 10);

    const dailyMap = new Map<string, { income: number; orders: number }>();
    sales.forEach((sale) => {
      const dateKey = getIstInputDate(sale.orderAt);
      const existing = dailyMap.get(dateKey) || { income: 0, orders: 0 };
      const netPayout = this.getOnlineSalePayout(sale);
      dailyMap.set(dateKey, { income: existing.income + netPayout, orders: existing.orders + 1 });
    });
    const dailyTrend = Array.from(dailyMap.entries())
      .map(([date, data]) => ({ date, ...data }))
      .sort((a, b) => new Date(a.date).getTime() - new Date(b.date).getTime());
    const maxDailyIncome = Math.max(...dailyTrend.map((d) => d.income), 1);

    const dayMap = new Map<number, { income: number; orders: number }>();
    sales.forEach((sale) => {
      const dayOfWeek = new Date(`${getIstInputDate(sale.orderAt)}T00:00:00Z`).getUTCDay();
      const existing = dayMap.get(dayOfWeek) || { income: 0, orders: 0 };
      const grossRevenue = (sale.billSubTotal || 0) + (sale.packagingCharges || 0);
      dayMap.set(dayOfWeek, { income: existing.income + grossRevenue, orders: existing.orders + 1 });
    });
    const dayNames = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
    const peakDays = Array.from(dayMap.entries())
      .map(([day, data]) => ({ dayName: dayNames[day], ...data }))
      .sort((a, b) => b.income - a.income);

    const ratingCounts = [5, 4, 3, 2, 1].map((stars) => {
      const count = sales.filter((s) => s.rating === stars).length;
      const percentage = totalOrders > 0 ? (count / totalOrders) * 100 : 0;
      return { stars, count, percentage };
    });

    const monthlyMap = new Map<string, { income: number; orders: number; ratings: number[] }>();
    sales.forEach((sale) => {
      const monthKey = getIstInputDate(sale.orderAt).slice(0, 7);
      const existing = monthlyMap.get(monthKey) || { income: 0, orders: 0, ratings: [] };
      const netPayout = this.getOnlineSalePayout(sale);
      monthlyMap.set(monthKey, {
        income: existing.income + netPayout,
        orders: existing.orders + 1,
        ratings: sale.rating > 0 ? [...existing.ratings, sale.rating] : existing.ratings,
      });
    });
    platformCharges.forEach((charge: any) => {
      const chargePlatform = (charge.platform || '').toLowerCase();
      const matchesPlatform = platform === 'All'
        ? ['zomato', 'swiggy', 'ownly'].includes(chargePlatform)
        : chargePlatform === platform.toLowerCase();
      if (!matchesPlatform || !this.calculateProportionalMonthlyExpense(
        charge.month, charge.year, charge.charges || 0, startDate, endDate)) return;
      const monthKey = `${charge.year}-${String(charge.month).padStart(2, '0')}`;
      if (!monthlyMap.has(monthKey)) monthlyMap.set(monthKey, { income: 0, orders: 0, ratings: [] });
    });
    for (const adjustment of applicableAdjustments) {
      if (adjustment.periodStart < dateRange.startDate || adjustment.periodEnd > dateRange.endDate) continue;
      const monthKey = adjustment.periodEnd.slice(0, 7);
      const existing = monthlyMap.get(monthKey) || { income: 0, orders: 0, ratings: [] };
      existing.income += Number(adjustment.additionalAdditions) - Number(adjustment.additionalDeductions);
      monthlyMap.set(monthKey, existing);
    }
    const monthNames = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
    const monthlyData = Array.from(monthlyMap.entries())
      .map(([key, data]) => {
        const [year, month] = key.split('-');
        const avgRatingVal = data.ratings.length > 0
          ? data.ratings.reduce((sum, r) => sum + r, 0) / data.ratings.length : 0;
        const monthCharges = platformCharges
          .filter((pc: any) => {
            const chargePlatform = (pc.platform || '').toLowerCase();
            const matchesPlatform = platform === 'All'
              ? ['zomato', 'swiggy', 'ownly'].includes(chargePlatform)
              : chargePlatform === platform.toLowerCase();
            return matchesPlatform && pc.year === parseInt(year) && pc.month === parseInt(month);
          })
          .reduce((sum: number, pc: any) => sum + this.calculateProportionalMonthlyExpense(
            pc.month, pc.year, pc.charges || 0, startDate, endDate), 0);
        return {
          month: `${monthNames[parseInt(month) - 1]} ${year}`,
          income: data.income - monthCharges,
          orders: data.orders,
          avgRating: avgRatingVal,
        };
      })
      .sort((a, b) => a.month.localeCompare(b.month));

    return {
      totalIncome, itemSubtotal, totalOrders, avgIncomePerOrder,
      dailyAverage, avgOrdersPerDay, avgRating, totalDeduction,
      avgDeductionPercent, totalDiscount, avgDiscountPerOrder,
      ordersWithDiscount, discountUsagePercent, totalPackaging,
      avgPackagingPerOrder, ordersWithPackaging, packagingUsagePercent,
      totalFreebies, avgFreebiesPerOrder, ordersWithFreebies,
      freebiesUsagePercent, totalMonthlyCharges, reportAdjustment: reportAdjustment.netPayout,
      partialReports: reportAdjustment.partialReports, avgDistance,
      minDistance, maxDistance, commonDistanceRange, topItems,
      dailyTrend, maxDailyIncome, peakDays,
      ratingDistribution: ratingCounts, monthlyData,
    };
  }

  calculateProportionalMonthlyExpense(month: number, year: number, monthlyAmount: number, rangeStart: Date, rangeEnd: Date): number {
    const monthStart = new Date(year, month - 1, 1);
    const monthEnd = new Date(year, month, 0);
    const overlapStart = new Date(Math.max(monthStart.getTime(), rangeStart.getTime()));
    const overlapEnd = new Date(Math.min(monthEnd.getTime(), rangeEnd.getTime()));
    if (overlapStart > overlapEnd) return 0;
    const daysInOverlap = Math.round((Date.UTC(overlapEnd.getFullYear(), overlapEnd.getMonth(), overlapEnd.getDate())
      - Date.UTC(overlapStart.getFullYear(), overlapStart.getMonth(), overlapStart.getDate())) / (1000 * 60 * 60 * 24)) + 1;
    const daysInMonth = monthEnd.getDate();
    return (monthlyAmount / daysInMonth) * daysInOverlap;
  }

  getTopItems(items: string[], limit: number): string[] {
    const itemCounts = items.reduce((acc, item) => {
      acc[item] = (acc[item] || 0) + 1;
      return acc;
    }, {} as any);
    return Object.entries(itemCounts)
      .sort(([, a]: any, [, b]: any) => b - a)
      .slice(0, limit)
      .map(([item]) => item);
  }

  formatCurrency(amount: number): string {
    return `₹${amount.toFixed(2)}`;
  }

  formatPercentage(value: number): string {
    return `${value > 0 ? '+' : ''}${value.toFixed(1)}%`;
  }

  getCategoryIcon(category: string): string {
    const icons: { [key: string]: string } = {
      'Tea Variants': '🍵', 'Tea Products': '☕', Coffee: '☕',
      Snacks: '🍪', Beverages: '🥤', Tobacco: '🚬', Others: '📦',
    };
    return icons[category] || '📦';
  }

  getExpenseTypeIcon(type: string): string {
    const icons: { [key: string]: string } = {
      Milk: '🥛', Tea: '🍵', Rent: '🏠', Salary: '💰',
      Grocerry: '🛒', Electricity: '⚡', Water: '💧',
    };
    return icons[type] || '💸';
  }
}
