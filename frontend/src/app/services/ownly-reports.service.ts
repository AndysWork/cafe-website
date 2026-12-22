import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { map } from 'rxjs/operators';
import { environment } from '../../environments/environment';

export interface OwnlyItem { name: string; quantity: number; orders?: number; revenue?: number; }
export interface OwnlyOrder { orderId: string; date: string; status: string; customer: string; phone?: string; items: OwnlyItem[]; itemGross: number; discount: number; packaging: number; platformFee: number; tax: number; total: number; payout: number; }
export interface OwnlyReport {
  startDate: string; endDate: string; orders: OwnlyOrder[];
  items: OwnlyItem[]; customers: { name: string; orders: number; payout: number }[];
  daily: { date: string; orders: number; payout: number }[];
  summary: { orders: number; delivered: number; cancelled: number; gross: number; payout: number; discount: number; packaging: number; tax: number; customerTotal: number };
}
export interface OwnlySnapshot { id: string; periodStartDate: string; periodEndDate: string; updatedAt: string; parsedBy: string; data: OwnlyReport; }

@Injectable({ providedIn: 'root' })
export class OwnlyReportsService {
  private http = inject(HttpClient);
  private url = `${environment.apiUrl}/reports/ownly/insights`;
  parse(file: File) {
    const data = new FormData(); data.append('file', file);
    return this.http.post<{ data: OwnlyReport; persisted: { id: string } }>(this.url, data);
  }
  list() { return this.http.get<{ data: OwnlySnapshot[] }>(this.url).pipe(map(response => response.data || [])); }
  range(startDate: string, endDate: string) { return this.http.get<{ data: OwnlyReport }>(`${this.url}/range`, { params: { startDate, endDate } }).pipe(map(response => response.data)); }
  delete(startDate: string, endDate: string) { return this.http.delete<{ deletedCount: number }>(this.url, { params: { startDate, endDate } }); }
}
