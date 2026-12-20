import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { BehaviorSubject, Observable, of, tap, catchError } from 'rxjs';
import { environment } from '../../environments/environment';
import { DineInBill, StartDineInSessionRequest, SettleDineInBillRequest, TableDiscountType } from '../models/dine-in.model';
import { HappyHourQuoteItem } from './happy-hour-coupon.service';
import { OutletService } from './outlet.service';
import { AuthService } from './auth.service';
import { UIStore } from '../store/ui.store';

export interface ActiveDineInTable {
  id: string;
  tableNumber: string;
  customerName?: string;
  status: string;
  paymentStatus: string;
  roundsCount: number;
  subtotal: number;
  grandTotal: number;
  amountPaid?: number;
  amountDue?: number;
  createdAt: string;
  billRequestedAt?: string;
  minutesActive: number;
}

export interface PendingQrDineInOrder {
  orderId: string;
  sessionId: string;
  tableNumber: string;
  roundNumber: number;
  createdAt: string;
  subtotal: number;
  notes?: string;
  preparationNotes?: string;
  items: Array<{
    menuItemId: string;
    name: string;
    quantity: number;
    unitPrice: number;
    total: number;
    variant?: string;
    addOns: string[];
  }>;
}

export interface DineInSessionOrder {
  orderId: string;
  tableNumber: string;
  roundNumber: number;
  customerName?: string;
  waiterUserId?: string;
  waiterName?: string;
  status: string;
  kotNumber?: string;
  kotReprintCount: number;
  createdAt: string;
  total: number;
  itemCount: number;
  items: Array<{
    index: number;
    name: string;
    quantity: number;
    kitchenStatus: string;
  }>;
  canCancelKot: boolean;
}

export interface CashierPendingDineInPayment {
  sessionId: string;
  tableNumber: string;
  customerName?: string;
  customerPhone?: string;
  sessionStatus: string;
  paymentStatus: string;
  grandTotal: number;
  amountPaid: number;
  amountDue: number;
  pendingPayment: {
    id: string;
    amount: number;
    paymentMethod: string;
    upiReference?: string;
    notes?: string;
    requestedAt: string;
  };
}

export interface CashierActiveDineInSession {
  sessionId: string;
  tableNumber: string;
  customerName?: string;
  sessionStatus: string;
  paymentStatus: string;
  grandTotal: number;
  amountPaid: number;
  amountDue: number;
  hasPendingPayment: boolean;
}

export interface CashierHistoricalDineInSession {
  sessionId: string;
  tableNumber: string;
  customerName?: string;
  status: string;
  paymentStatus: string;
  createdAt: string;
  settledAt?: string;
  grandTotal: number;
  amountPaid: number;
  amountDue: number;
}

export interface DineInSalesReport {
  startDate: string;
  endDate: string;
  summary: {
    sessionCount: number;
    settledSessions: number;
    totalBilled: number;
    salesCollected: number;
    outstandingBalance: number;
    paymentTotals: Record<string, number>;
  };
  sessions: Array<{
    sessionId: string;
    tableNumber: string;
    customerName?: string;
    status: string;
    paymentStatus: string;
    createdAt: string;
    settledAt?: string;
    grandTotal: number;
    amountPaid: number;
    amountDue: number;
    timeline: Array<{
      eventType: string;
      message: string;
      actor?: string;
      createdAt: string;
    }>;
  }>;
  auditEvents: Array<{
    entityType: string;
    entityId: string;
    eventType: string;
    actorId?: string;
    actorRole?: string;
    oldState?: string;
    newState?: string;
    timestamp: string;
    metadata?: Record<string, string>;
  }>;
}

@Injectable({
  providedIn: 'root'
})
export class DineInService {
  private http = inject(HttpClient);
  private outletService = inject(OutletService);
  private authService = inject(AuthService);
  private uiStore = inject(UIStore);
  private apiUrl = environment.apiUrl;

  private readonly TABLE_STORAGE_KEY = 'active_dinein_table';
  private readonly SESSION_STORAGE_KEY = 'active_dinein_session_id';
  private readonly SESSION_TOKEN_STORAGE_KEY = 'active_dinein_session_token';
  private readonly TABLE_QR_TOKEN_STORAGE_KEY = 'active_dinein_table_qr_token';

  private activeTableSubject = new BehaviorSubject<string>(this.loadStoredTable());
  public activeTable$ = this.activeTableSubject.asObservable();

  private activeBillSubject = new BehaviorSubject<DineInBill | null>(null);
  public activeBill$: Observable<DineInBill | null> = this.activeBillSubject.asObservable();

  private displayedBillSubject = new BehaviorSubject<DineInBill | null>(null);
  public displayedBill$: Observable<DineInBill | null> = this.displayedBillSubject.asObservable();

  private isBillModalOpenSubject = new BehaviorSubject<boolean>(false);
  public isBillModalOpen$ = this.isBillModalOpenSubject.asObservable();

  private isBillLoadingSubject = new BehaviorSubject<boolean>(false);
  public isBillLoading$ = this.isBillLoadingSubject.asObservable();

  public isViewingSpecificSession = false;
  private viewingSessionId: string | null = null;
  public viewingTableNumber: string | null = null;

  constructor() {
    const table = this.loadStoredTable();
    if (table) {
      this.refreshActiveSession();
    }
  }

  public sanitizeTableNumber(table: string): string {
    let trimmed = (table || '').trim();
    if (trimmed.toLowerCase().startsWith('table')) {
      trimmed = trimmed.substring(5).trim();
    }
    return trimmed;
  }

  public get currentTable(): string {
    return this.activeTableSubject.value;
  }

  public get currentBill(): DineInBill | null {
    return this.activeBillSubject.value;
  }

  public setTableNumber(table: string): void {
    const trimmed = this.sanitizeTableNumber(table);
    if (trimmed) {
      localStorage.setItem(this.TABLE_STORAGE_KEY, trimmed);
      this.activeTableSubject.next(trimmed);
      this.refreshActiveSession();
    } else {
      this.clearTableSession();
    }
  }

  public setTableQrToken(token: string | null): void {
    if (typeof localStorage === 'undefined') return;
    if (token?.trim()) localStorage.setItem(this.TABLE_QR_TOKEN_STORAGE_KEY, token.trim());
    else localStorage.removeItem(this.TABLE_QR_TOKEN_STORAGE_KEY);
  }

  public clearTableSession(): void {
    localStorage.removeItem(this.TABLE_STORAGE_KEY);
    localStorage.removeItem(this.SESSION_STORAGE_KEY);
    localStorage.removeItem(this.SESSION_TOKEN_STORAGE_KEY);
    localStorage.removeItem(this.TABLE_QR_TOKEN_STORAGE_KEY);
    this.activeTableSubject.next('');
    this.activeBillSubject.next(null);
    if (!this.isViewingSpecificSession) {
      this.displayedBillSubject.next(null);
    }
  }

  public openBillModal(): void {
    this.isViewingSpecificSession = false;
    this.viewingSessionId = null;
    this.viewingTableNumber = null;
    this.displayedBillSubject.next(this.activeBillSubject.value);
    this.isBillModalOpenSubject.next(true);
    this.refreshActiveSession();
  }

  public openBillModalWithSession(sessionId: string, tableNumber?: string): void {
    this.isViewingSpecificSession = true;
    this.viewingSessionId = sessionId;
    this.viewingTableNumber = tableNumber ? this.sanitizeTableNumber(tableNumber) : null;
    this.isBillLoadingSubject.next(true);
    this.isBillModalOpenSubject.next(true);
    this.getSessionBill(sessionId).subscribe({
      next: (bill) => {
        this.isBillLoadingSubject.next(false);
        this.displayedBillSubject.next(bill);
      },
      error: (err) => {
        this.isBillLoadingSubject.next(false);
        console.warn('Could not load session bill', err);
        this.uiStore.error('Could not load bill details for this dining visit.');
      }
    });
  }

  public viewReservationBill(reservationId: string, tableNumber?: string, fallbackSessionId?: string): void {
    this.isViewingSpecificSession = true;
    this.viewingSessionId = fallbackSessionId || null;
    this.viewingTableNumber = tableNumber ? this.sanitizeTableNumber(tableNumber) : null;
    this.isBillLoadingSubject.next(true);
    this.isBillModalOpenSubject.next(true);

    this.http.get<DineInBill>(`${this.apiUrl}/dine-in/reservations/${reservationId}/bill`, this.sessionOptions()).subscribe({
      next: (bill) => {
        this.isBillLoadingSubject.next(false);
        this.viewingSessionId = bill?.sessionId || fallbackSessionId || null;
        this.displayedBillSubject.next(bill);
      },
      error: (err) => {
        console.warn('Could not load reservation bill by reservation ID, trying fallback', err);
        if (fallbackSessionId) {
          this.getSessionBill(fallbackSessionId).subscribe({
            next: (bill) => {
              this.isBillLoadingSubject.next(false);
              this.viewingSessionId = bill?.sessionId || fallbackSessionId;
              this.displayedBillSubject.next(bill);
            },
            error: (err2) => {
              this.isBillLoadingSubject.next(false);
              console.error('Could not load fallback session bill', err2);
              this.uiStore.error('No bill details found for this visit.');
            }
          });
        } else {
          this.isBillLoadingSubject.next(false);
          this.uiStore.error(err?.error?.error || 'No bill details recorded for this reservation yet.');
        }
      }
    });
  }

  public closeBillModal(): void {
    this.isViewingSpecificSession = false;
    this.viewingSessionId = null;
    this.viewingTableNumber = null;
    this.displayedBillSubject.next(null);
    this.isBillLoadingSubject.next(false);
    this.isBillModalOpenSubject.next(false);
  }

  public refreshActiveSession(): Observable<any> {
    if (this.isViewingSpecificSession && this.viewingSessionId) {
      return this.getSessionBill(this.viewingSessionId).pipe(
        tap((bill) => {
          this.displayedBillSubject.next(bill);
        })
      );
    }

    const table = this.currentTable;
    if (!table) {
      this.activeBillSubject.next(null);
      if (!this.isViewingSpecificSession) {
        this.displayedBillSubject.next(null);
      }
      return of(null);
    }

    const outletId = this.outletService.getSelectedOutletId() || '';
    const url = `${this.apiUrl}/dine-in/session/active?tableNumber=${encodeURIComponent(table)}${outletId ? `&outletId=${outletId}` : ''}`;

    return this.http.get<{ session: DineInBill | null; isTableSettled?: boolean }>(url, this.sessionOptions()).pipe(
      tap((res) => {
        const bill = res?.session || null;
        this.activeBillSubject.next(bill);
        if (!this.isViewingSpecificSession) {
          this.displayedBillSubject.next(bill);
        }
        if (bill?.sessionId) {
          localStorage.setItem(this.SESSION_STORAGE_KEY, bill.sessionId);
        } else if (res?.isTableSettled || !bill) {
          // Table was already paid/completed, clear it so it doesn't linger!
          this.clearTableSession();
        }
      }),
      catchError((err) => {
        console.warn('Could not fetch active dine-in session', err);
        return of(null);
      })
    );
  }

  public startSession(request: StartDineInSessionRequest): Observable<any> {
    return this.http.post<{ message: string; session: DineInBill; sessionAccessToken?: string }>(
      `${this.apiUrl}/dine-in/session/start`, request, this.sessionOptions()
    ).pipe(
      tap((res) => {
        if (res?.session) {
          if (res.sessionAccessToken) {
            localStorage.setItem(this.SESSION_TOKEN_STORAGE_KEY, res.sessionAccessToken);
          }
          this.setTableNumber(res.session.tableNumber);
          this.activeBillSubject.next(res.session);
        }
      })
    );
  }

  public placeDineInOrder(payload: {
    items: Array<{
      menuItemId: string;
      quantity: number;
      selectedVariantName?: string;
      selectedAddOnNames?: string[];
    }>;
    tableNumber?: string;
    notes?: string;
    preparationNotes?: string;
    phoneNumber?: string;
  }): Observable<any> {
    const table = payload.tableNumber || this.currentTable;
    const outletId = this.outletService.getSelectedOutletId() || undefined;

    const requestBody = {
      items: payload.items,
      tableNumber: table,
      outletId,
      orderType: 'dine-in',
      paymentMethod: 'dine_in_tab',
      channel: 'shop',
      notes: payload.notes,
      preparationNotes: payload.preparationNotes,
      phoneNumber: payload.phoneNumber
    };

    return this.http.post<any>(`${this.apiUrl}/dine-in/order`, requestBody, this.sessionOptions()).pipe(
      tap((res) => {
        if (res?.session) {
          if (res.sessionAccessToken) {
            localStorage.setItem(this.SESSION_TOKEN_STORAGE_KEY, res.sessionAccessToken);
          }
          this.activeBillSubject.next(res.session);
          if (table) {
            localStorage.setItem(this.TABLE_STORAGE_KEY, table);
            this.activeTableSubject.next(table);
          }
        }
      })
    );
  }

  public placeWaiterDineInOrder(payload: {
    tableDiscountType?: TableDiscountType;
    isStaffOrder?: boolean;
    isFamilyOrder?: boolean;
    couponCode?: string;
    expectedHappyHourDiscount?: number;
    expectedHappyHourSubtotal?: number;
    expectedHappyHourTotal?: number;
    tableNumber: string;
    outletId?: string;
    customerName?: string;
    items: Array<{
      menuItemId: string;
      quantity: number;
      selectedVariantName?: string;
      selectedAddOnNames?: string[];
    }>;
    notes?: string;
  }): Observable<any> {
    return this.http.post<any>(`${this.apiUrl}/dine-in/order`, {
      ...payload,
      orderType: 'dine-in',
      paymentMethod: 'dine_in_tab',
      channel: 'shop'
    });
  }

  public setTableDiscount(tableNumber: string, outletId: string, discountType: TableDiscountType,
    items: HappyHourQuoteItem[]): Observable<{
      discountType: TableDiscountType; roundSubtotal: number; roundDiscountAmount: number;
      roundTotal: number; session: DineInBill | null;
    }> {
    return this.http.post<{
      discountType: TableDiscountType; roundSubtotal: number; roundDiscountAmount: number;
      roundTotal: number; session: DineInBill | null;
    }>(`${this.apiUrl}/dine-in/table-discount`, { tableNumber, outletId, discountType, items });
  }

  public getPendingQrDineInOrders(): Observable<{ orders: PendingQrDineInOrder[] }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.get<{ orders: PendingQrDineInOrder[] }>(
      `${this.apiUrl}/dine-in/orders/qr-pending${query}`
    );
  }

  public approveQrDineInOrder(orderId: string): Observable<{ message: string; orderId: string }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.post<{ message: string; orderId: string }>(
      `${this.apiUrl}/dine-in/orders/${encodeURIComponent(orderId)}/approve${query}`, {}
    );
  }

  public rejectQrDineInOrder(orderId: string, reason: string): Observable<{ message: string; orderId: string }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.post<{ message: string; orderId: string }>(
      `${this.apiUrl}/dine-in/orders/${encodeURIComponent(orderId)}/reject${query}`, { reason }
    );
  }

  public editPendingQrDineInOrder(orderId: string, payload: {
    items: Array<{
      menuItemId: string;
      quantity: number;
      selectedVariantName?: string;
      selectedAddOnNames?: string[];
    }>;
    notes?: string;
    preparationNotes?: string;
  }): Observable<{ message: string; orderId: string; subtotal: number }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.put<{ message: string; orderId: string; subtotal: number }>(
      `${this.apiUrl}/dine-in/orders/${encodeURIComponent(orderId)}/edit${query}`, payload
    );
  }

  public getDineInSessionOrders(sessionId: string): Observable<{ orders: DineInSessionOrder[] }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.get<{ orders: DineInSessionOrder[] }>(
      `${this.apiUrl}/dine-in/session/${encodeURIComponent(sessionId)}/orders${query}`
    );
  }

  public reprintDineInKot(orderId: string): Observable<{ message: string; orderId: string; kotNumber: string }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.post<{ message: string; orderId: string; kotNumber: string }>(
      `${this.apiUrl}/dine-in/orders/${encodeURIComponent(orderId)}/kot/reprint${query}`, {}
    );
  }

  public cancelDineInKot(orderId: string, reason: string): Observable<{ message: string; orderId: string }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.post<{ message: string; orderId: string }>(
      `${this.apiUrl}/dine-in/orders/${encodeURIComponent(orderId)}/kot/cancel${query}`, { reason }
    );
  }

  public markDineInItemServed(orderId: string, itemIndex: number): Observable<{ message: string; itemStatus: string; orderStatus: string }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.put<{ message: string; itemStatus: string; orderStatus: string }>(
      `${this.apiUrl}/kitchen/orders/${encodeURIComponent(orderId)}/items/${itemIndex}/status${query}`,
      { status: 'served' }
    );
  }

  public getCashierPendingDineInPayments(): Observable<{
    payments: CashierPendingDineInPayment[];
    sessions: CashierActiveDineInSession[];
  }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.get<{
      payments: CashierPendingDineInPayment[];
      sessions: CashierActiveDineInSession[];
    }>(
      `${this.apiUrl}/dine-in/cashier/pending-payments${query}`
    );
  }

  public recordCashierPayment(
    sessionId: string,
    payment: { amount: number; paymentMethod: 'cash_at_counter' | 'upi-qr' }
  ): Observable<{ message: string }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.post<{ message: string }>(
      `${this.apiUrl}/dine-in/session/${encodeURIComponent(sessionId)}/cashier/payment${query}`,
      payment
    );
  }

  public getCashierDineInHistory(startDate: string, endDate: string): Observable<{
    sessions: CashierHistoricalDineInSession[];
  }> {
    const outletId = this.outletService.getSelectedOutletId();
    const params = new URLSearchParams({ startDate, endDate });
    if (outletId) params.set('outletId', outletId);
    return this.http.get<{ sessions: CashierHistoricalDineInSession[] }>(
      `${this.apiUrl}/dine-in/cashier/history?${params.toString()}`
    );
  }

  public getDineInSalesReport(startDate: string, endDate: string): Observable<DineInSalesReport> {
    const outletId = this.outletService.getSelectedOutletId();
    const params = new URLSearchParams({ startDate, endDate });
    if (outletId) params.set('outletId', outletId);
    return this.http.get<DineInSalesReport>(`${this.apiUrl}/dine-in/reports?${params.toString()}`);
  }

  public getSessionBill(sessionId: string): Observable<DineInBill> {
    return this.http.get<DineInBill>(`${this.apiUrl}/dine-in/session/${sessionId}/bill`, this.sessionOptions()).pipe(
      tap((bill) => this.activeBillSubject.next(bill))
    );
  }

  /** Bill lookup for staff screens (e.g. bill printing) without touching the customer's active bill state. */
  public getStaffSessionBill(sessionId: string): Observable<DineInBill> {
    return this.http.get<DineInBill>(`${this.apiUrl}/dine-in/session/${encodeURIComponent(sessionId)}/bill`);
  }

  public requestFinalBill(sessionId: string): Observable<any> {
    return this.http.post<{ message: string; session: DineInBill }>(
      `${this.apiUrl}/dine-in/session/${sessionId}/request-bill`,
      {},
      this.sessionOptions()
    ).pipe(
      tap((res) => {
        if (res?.session) {
          this.activeBillSubject.next(res.session);
        }
      })
    );
  }

  public applyCoupon(sessionId: string, couponCode: string): Observable<any> {
    return this.http.post<{ message: string; session: DineInBill }>(
      `${this.apiUrl}/dine-in/session/${sessionId}/apply-coupon`,
      { couponCode },
      this.sessionOptions()
    ).pipe(
      tap((res) => {
        if (res?.session) {
          this.activeBillSubject.next(res.session);
        }
      })
    );
  }

  public removeCoupon(sessionId: string): Observable<any> {
    return this.http.post<{ message: string; session: DineInBill }>(
      `${this.apiUrl}/dine-in/session/${sessionId}/remove-coupon`,
      {},
      this.sessionOptions()
    ).pipe(
      tap((res) => {
        if (res?.session) {
          this.activeBillSubject.next(res.session);
        }
      })
    );
  }

  public settleBill(sessionId: string, settleReq: SettleDineInBillRequest): Observable<any> {
    return this.http.post<any>(
      `${this.apiUrl}/dine-in/session/${sessionId}/settle`,
      settleReq,
      this.sessionOptions()
    ).pipe(
      tap((res) => {
        if (res?.session) {
          this.activeBillSubject.next(res.session);
        }
      })
    );
  }

  private loadStoredTable(): string {
    if (typeof localStorage !== 'undefined') {
      const raw = localStorage.getItem(this.TABLE_STORAGE_KEY) || '';
      return this.sanitizeTableNumber(raw);
    }
    return '';
  }

  public getActiveTables(outletId: string): Observable<ActiveDineInTable[]> {
    return this.http.get<ActiveDineInTable[]>(
      `${this.apiUrl}/dine-in/tables/active?outletId=${encodeURIComponent(outletId)}`
    );
  }

  public confirmPayment(sessionId: string, payload: { confirmedAmount?: number; notes?: string } = {}): Observable<{ message: string; session: DineInBill }> {
    const outletId = this.outletService.getSelectedOutletId();
    const query = outletId ? `?outletId=${encodeURIComponent(outletId)}` : '';
    return this.http.post<{ message: string; session: DineInBill }>(
      `${this.apiUrl}/dine-in/session/${sessionId}/payment/confirm${query}`,
      payload
    );
  }

  public reopenOrdering(sessionId: string, reason: string): Observable<{ message: string; session: DineInBill }> {
    return this.http.post<{ message: string; session: DineInBill }>(
      `${this.apiUrl}/dine-in/session/${sessionId}/reopen-ordering`,
      { reason }
    );
  }

  public requestItemVoid(sessionId: string, payload: { orderId: string; menuItemId: string; quantity: number; reason: string }): Observable<any> {
    return this.http.post<any>(
      `${this.apiUrl}/dine-in/session/${sessionId}/void/request`,
      payload,
      this.sessionOptions()
    );
  }

  public reviewVoidRequest(sessionId: string, voidRequestId: string, decision: 'approved' | 'rejected', notes?: string): Observable<any> {
    return this.http.post<any>(
      `${this.apiUrl}/dine-in/session/${sessionId}/void/${voidRequestId}/review`,
      { decision, notes }
    );
  }

  public getPaymentReconciliation(sessionId: string): Observable<any> {
    return this.http.get<any>(`${this.apiUrl}/dine-in/session/${sessionId}/payment/reconcile`);
  }

  public getSlaAlerts(outletId: string): Observable<any> {
    return this.http.get<any>(`${this.apiUrl}/dine-in/alerts/sla?outletId=${encodeURIComponent(outletId)}`);
  }

  public getDayEndOpenTables(outletId: string): Observable<any> {
    return this.http.get<any>(`${this.apiUrl}/dine-in/day-end/open-tables?outletId=${encodeURIComponent(outletId)}`);
  }

  private sessionOptions(): { headers: HttpHeaders } {
    const sessionToken = typeof localStorage !== 'undefined'
      ? localStorage.getItem(this.SESSION_TOKEN_STORAGE_KEY)
      : null;
    const tableQrToken = typeof localStorage !== 'undefined'
      ? localStorage.getItem(this.TABLE_QR_TOKEN_STORAGE_KEY)
      : null;
    let headers = new HttpHeaders();
    if (sessionToken) headers = headers.set('X-Dine-In-Session-Token', sessionToken);
    if (tableQrToken) headers = headers.set('X-Dine-In-Table-Token', tableQrToken);
    return {
      headers
    };
  }
}
