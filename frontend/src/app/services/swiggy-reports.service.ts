import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { map } from 'rxjs/operators';
import { environment } from '../../environments/environment';

export interface SwiggyItem { name: string; quantity: number; price: number; orders?: number; }
export interface SwiggyOrder { orderId: string; date: string; status: string; paymentType: string; distance: number; items: SwiggyItem[]; itemTotal: number; packaging: number; discount: number; tax: number; customerPaid: number; commission: number; fees: number; taxesDeducted: number; payout: number | null; }
export interface SwiggyReport { startDate: string; endDate: string; restaurantId: string; settlementDate?: string; utr?: string; bankPayout?: number; orders: SwiggyOrder[]; items: SwiggyItem[];
  adjustments: { type: string; amount: number; settled: number; outstanding: number; reference?: string; notes?: string }[];
  summary: { orders: number; delivered: number; cancelled: number; itemTotal: number; packaging: number; discount: number; tax: number; customerPaid: number; commission: number; fees: number; taxesDeducted: number; orderPayout: number; deductions: number; additions: number; netPayout: number | null }; }
export interface SwiggySnapshot { id: string; periodStartDate: string; periodEndDate: string; updatedAt?: string; parsedBy?: string; data: SwiggyReport; }

@Injectable({ providedIn: 'root' })
export class SwiggyReportsService {
  private http = inject(HttpClient);
  private url = `${environment.apiUrl}/reports/swiggy/insights`;
  parse(orders: File, annexure: File) { const data = new FormData(); data.append('orders', orders); data.append('annexure', annexure); return this.http.post<{ data: SwiggyReport; persisted: { id: string } }>(this.url, data); }
  list() { return this.http.get<{ data: SwiggySnapshot[] }>(this.url).pipe(map(response => response.data || [])); }
  range(startDate: string, endDate: string) { return this.http.get<{ data: SwiggyReport }>(`${this.url}/range`, { params: { startDate, endDate } }).pipe(map(response => response.data)); }
  delete(startDate: string, endDate: string) { return this.http.delete<{ deletedCount: number }>(this.url, { params: { startDate, endDate } }); }
}
