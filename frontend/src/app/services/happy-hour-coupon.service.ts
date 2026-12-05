import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

export interface HappyHourQuoteItem {
  menuItemId: string;
  quantity: number;
  selectedVariantName?: string;
  selectedAddOnNames?: string[];
}

@Injectable({ providedIn: 'root' })
export class HappyHourCouponService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiUrl}/happy-hour-coupon`;

  availability(): Observable<{ available: boolean }> {
    return this.http.get<{ available: boolean }>(this.url);
  }

  quote(outletId: string, items: HappyHourQuoteItem[], pricing: 'web' | 'shop' | 'dine-in', orderType?: string):
    Observable<{ subtotal: number; discountAmount: number; total: number | null }> {
    return this.http.post<{ subtotal: number; discountAmount: number; total: number | null }>(
      `${this.url}/quote`, { outletId, items, pricing, orderType });
  }
}
