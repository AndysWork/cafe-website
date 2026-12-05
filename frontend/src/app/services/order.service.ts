import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpHeaders, HttpParams } from '@angular/common/http';
import { EMPTY, Observable, throwError } from 'rxjs';
import { catchError, expand, map, reduce, tap } from 'rxjs/operators';
import { JourneyTrackingService } from './journey-tracking.service';
import { environment } from '../../environments/environment';
import { handleServiceError } from '../utils/error-handler';

export interface OrderItem {
  menuItemId: string;
  name: string;
  description?: string;
  categoryId?: string;
  categoryName?: string;
  quantity: number;
  price: number;
  baseUnitPrice?: number;
  selectedVariantName?: string;
  selectedVariantPrice?: number;
  selectedAddOns?: { name: string; price: number }[];
  addOnTotal?: number;
  total: number;
  happyHourEligible?: boolean | null;
}

export interface Order {
  requestedDeliveryAtUtc?: string;
  id: string;
  userId: string;
  username: string;
  customerName?: string;
  waiterUserId?: string;
  waiterName?: string;
  userEmail?: string;
  items: OrderItem[];
  subtotal: number;
  tax: number;
  platformCharge?: number;
  total: number;
  couponCode?: string;
  discountAmount?: number;
  isStaffOrder?: boolean;
  staffDiscountAmount?: number;
  isFamilyOrder?: boolean;
  familyDiscountAmount?: number;
  loyaltyPointsUsed?: number;
  loyaltyDiscountAmount?: number;
  status: 'pending' | 'confirmed' | 'preparing' | 'ready' | 'served' | 'out-for-delivery' | 'delivered' | 'cancelled' | 'rejected' | 'scheduled';
  paymentStatus: 'pending' | 'paid' | 'refunded' | 'unpaid' | 'partially_paid' | 'pending_verification' | 'pending_cash' | 'processing';
  paymentMethod: 'cod' | 'razorpay' | 'upi-qr' | 'dine_in_tab' | 'cash_at_counter';
  razorpayOrderId?: string;
  razorpayPaymentId?: string;
  upiReference?: string;
  upiConfirmedBy?: string;
  upiConfirmedAt?: string;
  upiProofUrl?: string;
  deliveryAddress?: string;
  phoneNumber?: string;
  preparationNotes?: string;
  notes?: string;
  receiptImageUrl?: string;
  scheduledFor?: string;
  isScheduled?: boolean;
  orderType?: string;
  channel?: 'web' | 'shop' | 'partner';
  deliveryFee?: number;
  packagingCharge?: number;
  deliveryPartnerId?: string;
  deliveryPartnerName?: string;
  deliveryRouteUrl?: string;
  deliveryRouteShortCode?: string;
  deliveryRouteShortUrl?: string;
  deliveryDistanceKm?: number;
  deliveryEtaMinutes?: number;
  manualDeliveryFeeOverride?: number;
  manualDeliveryDistanceKmOverride?: number;
  deliveryRouteUpdatedAt?: string;
  tableNumber?: string;
  dineInSessionId?: string;
  loyaltyPointsAwarded?: boolean;
  loyaltyPointsAwardedValue?: number;
  orderSource?: string;
  createdAt: string;
  createdAtIsUtc?: boolean | null;
  updatedAt: string;
  lastReconciledAt?: string;
  lastReconciledByUserId?: string;
  lastReconciledByRole?: string;
  lastReconciliationReason?: string;
  completedAt?: string;
}

export interface AdminReconcileOrderItemRequest {
  menuItemId: string;
  name: string;
  description?: string;
  categoryName?: string;
  selectedVariantName?: string;
  quantity: number;
  baseUnitPrice: number;
  selectedAddOns?: { name: string; price: number }[];
}

export interface AdminReconcileOrderRequest {
  isStaffOrder?: boolean;
  isFamilyOrder?: boolean;
  reconcileSessionPaymentMethod?: boolean;
  reason: string;
  status?: string;
  paymentStatus?: string;
  paymentMethod?: string;
  upiReference?: string;
  deliveryAddress?: string;
  phoneNumber?: string;
  customerName?: string;
  createdAt?: string;
  notes?: string;
  preparationNotes?: string;
  tax?: number;
  platformCharge?: number;
  deliveryFee?: number;
  packagingCharge?: number;
  discountAmount?: number;
  loyaltyDiscountAmount?: number;
  manualTotalOverride?: number;
  manualSubtotalOverride?: number;
  clearDeliveryPartnerAssignment?: boolean;
  clearCouponAndLoyalty?: boolean;
  items?: AdminReconcileOrderItemRequest[];
}

export interface AdminCreateMissedOrderRequest {
  reason: string;
  createdAt: string;
  orderType: 'delivery' | 'pickup' | 'dine-in';
  channel?: 'web' | 'shop' | 'partner';
  orderSource?: string;
  username?: string;
  customerName?: string;
  phoneNumber?: string;
  deliveryAddress?: string;
  upiReference?: string;
  status?: string;
  paymentStatus?: string;
  paymentMethod?: string;
  notes?: string;
  preparationNotes?: string;
  tax?: number;
  platformCharge?: number;
  deliveryFee?: number;
  packagingCharge?: number;
  discountAmount?: number;
  loyaltyDiscountAmount?: number;
  manualTotalOverride?: number;
  manualSubtotalOverride?: number;
  items: AdminReconcileOrderItemRequest[];
}

export interface CreateOrderRequest {
  items: {
    menuItemId: string;
    quantity: number;
    selectedVariantName?: string;
    selectedAddOnNames?: string[];
  }[];
  deliveryAddress?: string;
  phoneNumber?: string;
  preparationNotes?: string;
  notes?: string;
  paymentMethod?: 'cod' | 'upi-qr' | 'dine_in_tab';
  upiReference?: string;
  couponCode?: string;
  expectedHappyHourDiscount?: number;
  expectedHappyHourSubtotal?: number;
  expectedHappyHourTotal?: number;
  loyaltyPointsUsed?: number;
  orderType?: 'delivery' | 'pickup' | 'dine-in';
  channel?: 'web' | 'shop' | 'partner';
  scheduledFor?: string;
  deliveryFee?: number;
  tableNumber?: string;
  dineInSessionId?: string;
  roundNumber?: number;
  outletId?: string;
}

export interface CreateCounterSaleRequest {
  items: {
    menuItemId: string;
    quantity: number;
    selectedVariantName?: string;
    selectedAddOnNames?: string[];
  }[];
  customerName?: string;
  phoneNumber?: string;
  paymentMethod: 'cash_at_counter' | 'upi-qr';
  upiReference?: string;
  notes?: string;
  couponCode?: string;
  expectedHappyHourDiscount?: number;
  expectedHappyHourSubtotal?: number;
  printInvoice?: boolean;
  outletId?: string;
}

export interface CounterSaleInvoiceResponse {
  success: boolean;
  message: string;
  orderId: string;
  invoiceNumber: string;
  paymentMethod: string;
  subtotal: number;
  total: number;
  receiptPdfPath: string;
  printQueued: boolean;
}

export interface OutletSuggestion {
  outletId: string;
  outletName: string;
  outletCode: string;
  address: string;
  city: string;
  state: string;
  rating: number;
  estimatedEtaMinutes: number;
  estimatedDistanceKm: number;
  estimatedDeliveryFee: number;
  score: number;
  reasons: string[];
}

export interface DeliveryRouteQuote {
  mapUrl: string;
  shortCode?: string;
  shortUrl?: string;
  originAddress: string;
  destinationAddress: string;
  distanceKm?: number;
  etaMinutes?: number;
  provider: string;
}

export interface UpdateOrderStatusRequest {
  status: string;
}

export interface AdminConfirmPaymentRequest {
  paymentReference?: string;
  adminNote?: string;
}

export interface DeliveryTrackingPartnerInfo {
  id?: string;
  name?: string;
  phone?: string;
  vehicleType?: string;
  vehicleNumber?: string;
  status?: string;
  currentLatitude?: number;
  currentLongitude?: number;
  lastLocationUpdatedAt?: string;
}

export interface OrderTrackingResponse {
  orderId: string;
  status: string;
  orderType: string;
  isScheduled: boolean;
  scheduledFor?: string;
  estimatedDeliveryAt?: string;
  etaMinutes?: number;
  etaLabel: string;
  liveLocationAvailable: boolean;
  liveLocationMapUrl?: string;
  deliveryPartner?: DeliveryTrackingPartnerInfo;
  supportPhone: string;
  supportEmail: string;
}

export interface OrderIssue {
  id?: string;
  orderId: string;
  outletId?: string;
  userId: string;
  username: string;
  category: string;
  description: string;
  status: string;
  resolutionNotes?: string;
  refundProcessed?: boolean;
  resolvedAt?: string;
  createdAt: string;
  updatedAt: string;
}

export interface CreateOrderIssueRequest {
  category: 'missing-item' | 'wrong-item' | 'damaged-item' | 'delay' | 'quality' | 'other';
  description: string;
}

export interface UpdateOrderIssueStatusRequest {
  status: 'open' | 'in-progress' | 'resolved' | 'closed';
  resolutionNotes?: string;
  refundProcessed?: boolean;
}

export interface UpiReconciliationItem {
  id: string;
  userId: string;
  username: string;
  total: number;
  paymentStatus: string;
  upiReference?: string;
  upiProofUrl?: string;
  upiConfirmedBy?: string;
  upiConfirmedAt?: string;
  createdAt: string;
  createdAtIsUtc?: boolean | null;
  updatedAt: string;
}

export interface UpiReconciliationReport {
  generatedAt: string;
  outletId?: string;
  dateRange?: {
    from?: string;
    to?: string;
  };
  summary: {
    totalUpiOrders: number;
    pending: number;
    confirmed: number;
    refunded: number;
    proofSubmitted: number;
    pendingWithoutProof: number;
    confirmedWithoutProof: number;
  };
  items: UpiReconciliationItem[];
}

export interface OrderPeriodCollection {
  upi: number;
  cash: number;
  other: number;
  unallocated: number;
  total: number;
  unknownAmountOrders: number;
  sessionMethods: Record<string, string[]>;
  sessionPayments?: Record<string, SessionCollection>;
}

export interface SessionCollection {
  sessionId: string;
  tableNumber: string;
  grandTotal: number;
  paymentStatus: string;
  cash: number;
  upi: number;
  other: number;
  unallocated: number;
  total: number;
}

@Injectable({
  providedIn: 'root'
})
export class OrderService {
  private http = inject(HttpClient);
  private readonly journey = inject(JourneyTrackingService);
  private apiUrl = environment.apiUrl;

  getPeriodCollection(from: string, to: string): Observable<OrderPeriodCollection> {
    return this.http.get<OrderPeriodCollection>(`${this.apiUrl}/manage/reports/order-period-collection`, {
      params: new HttpParams().set('from', from).set('to', to)
    }).pipe(catchError(handleServiceError('OrderService.getPeriodCollection')));
  }

  // Create new order
  createOrder(orderRequest: CreateOrderRequest): Observable<Order> {
    const headers = new HttpHeaders({ 'X-Idempotency-Key': crypto.randomUUID() });
    const journey = this.journey.orderContext();
    return this.http.post<Order>(`${this.apiUrl}/orders`, { ...orderRequest, ...(journey ? { journey } : {}) }, { headers }).pipe(
      tap(order => { if (journey && order.id) this.journey.confirmOrder(order.id, journey); }),
      catchError(handleServiceError('OrderService.createOrder'))
    );
  }

  createCounterSaleInvoice(payload: CreateCounterSaleRequest): Observable<CounterSaleInvoiceResponse> {
    return this.http.post<CounterSaleInvoiceResponse>(`${this.apiUrl}/counter-sales`, payload).pipe(
      catchError(handleServiceError('OrderService.createCounterSaleInvoice'))
    );
  }

  printCounterSaleInvoice(orderId: string): Observable<{ success: boolean; message: string }> {
    return this.http.post<{ success: boolean; message: string }>(`${this.apiUrl}/counter-sales/${orderId}/print`, {}).pipe(
      catchError(handleServiceError('OrderService.printCounterSaleInvoice'))
    );
  }

  // Get current user's orders
  getMyOrders(): Observable<Order[]> {
    return this.http.get<Order[]>(`${this.apiUrl}/orders/my`).pipe(
      catchError(handleServiceError('OrderService.getMyOrders'))
    );
  }

  // Get all orders (admin only)
  getAllOrders(channel?: 'web' | 'shop' | 'partner'): Observable<Order[]> {
    let params = new HttpParams();
    if (channel) {
      params = params.set('channel', channel);
    }

    return this.http.get<Order[]>(`${this.apiUrl}/orders`, { params }).pipe(
      catchError(handleServiceError('OrderService.getAllOrders'))
    );
  }

  getAllOrdersWithHistory(): Observable<Order[]> {
    const pageSize = 500;
    const readPage = (page: number) => this.http.get<Order[]>(`${this.apiUrl}/orders`, {
      params: new HttpParams().set('page', page).set('pageSize', pageSize)
    });
    return readPage(1).pipe(
      expand((batch, index) => batch.length === pageSize ? readPage(index + 2) : EMPTY),
      reduce((orders, batch) => {
        for (const order of batch) orders.set(order.id, order);
        return orders;
      }, new Map<string, Order>()),
      map(orders => [...orders.values()]),
      catchError(handleServiceError('OrderService.getAllOrdersWithHistory'))
    );
  }

  getDashboardOrders(from: string, to: string): Observable<Order[]> {
    const pageSize = 500;
    const readPage = (page: number) => this.http.get<Order[]>(`${this.apiUrl}/manage/dashboard/orders`, {
      params: new HttpParams().set('from', from).set('to', to).set('page', page)
    });
    return readPage(1).pipe(
      expand((batch, index) => batch.length === pageSize ? readPage(index + 2) : EMPTY),
      reduce((orders, batch) => {
        for (const order of batch) orders.set(order.id, order);
        return orders;
      }, new Map<string, Order>()),
      map(orders => [...orders.values()]),
      catchError(handleServiceError('OrderService.getDashboardOrders'))
    );
  }

  // Get order by ID
  getOrderById(orderId: string): Observable<Order> {
    return this.http.get<Order>(`${this.apiUrl}/orders/${orderId}`).pipe(
      catchError(handleServiceError('OrderService.getOrderById'))
    );
  }

  // Update order status (admin only)
  updateOrderStatus(orderId: string, status: string, channel?: 'web' | 'shop' | 'partner'): Observable<{ message: string; status: string }> {
    let params = new HttpParams();
    if (channel) {
      params = params.set('channel', channel);
    }

    return this.http.put<{ message: string; status: string }>(
      `${this.apiUrl}/orders/${orderId}/status`,
      { status },
      { params }
    ).pipe(
      catchError(handleServiceError('OrderService.updateOrderStatus'))
    );
  }

  confirmOrderPayment(orderId: string, payload: AdminConfirmPaymentRequest): Observable<{ success: boolean; message: string; paymentStatus: string }> {
    return this.http.put<{ success: boolean; message: string; paymentStatus: string }>(
      `${this.apiUrl}/orders/${orderId}/payment/confirm`,
      payload
    ).pipe(
      catchError(handleServiceError('OrderService.confirmOrderPayment'))
    );
  }

  // Cancel order
  cancelOrder(orderId: string): Observable<{ message: string }> {
    return this.http.delete<{ message: string }>(`${this.apiUrl}/orders/${orderId}`).pipe(
      catchError(handleServiceError('OrderService.cancelOrder'))
    );
  }

  // Upload receipt image for an order
  uploadReceipt(orderId: string, file: File): Observable<{ receiptImageUrl: string; message: string }> {
    const formData = new FormData();
    formData.append('file', file);
    return this.http.post<{ receiptImageUrl: string; message: string }>(
      `${this.apiUrl}/orders/${orderId}/receipt`, formData
    ).pipe(
      catchError(handleServiceError('OrderService.uploadReceipt'))
    );
  }

  // Download order receipt PDF
  downloadReceiptPdf(orderId: string): Observable<Blob> {
    return this.http.get(`${this.apiUrl}/orders/${orderId}/receipt-pdf`, { responseType: 'blob' }).pipe(
      catchError(handleServiceError('OrderService.downloadReceiptPdf'))
    );
  }

  // Delete receipt image for an order
  deleteReceipt(orderId: string): Observable<{ message: string }> {
    return this.http.delete<{ message: string }>(`${this.apiUrl}/orders/${orderId}/receipt`).pipe(
      catchError(handleServiceError('OrderService.deleteReceipt'))
    );
  }

  // Helper: Get status display text
  getStatusDisplayText(status: string): string {
    const statusMap: { [key: string]: string } = {
      'scheduled': 'Scheduled',
      'pending': 'Pending',
      'confirmed': 'Confirmed',
      'preparing': 'Preparing',
      'ready': 'Ready for Pickup',
      'served': 'Served',
      'out-for-delivery': 'Out for Delivery',
      'delivered': 'Delivered',
      'cancelled': 'Cancelled'
    };
    return statusMap[status] || status;
  }

  // Helper: Get status color class
  getStatusColorClass(status: string): string {
    const colorMap: { [key: string]: string } = {
      'scheduled': 'text-info',
      'pending': 'text-warning',
      'confirmed': 'text-info',
      'preparing': 'text-primary',
      'ready': 'text-success',
      'served': 'text-success',
      'out-for-delivery': 'text-primary',
      'delivered': 'text-success',
      'cancelled': 'text-danger'
    };
    return colorMap[status] || 'text-secondary';
  }

  // Helper: Check if order can be cancelled
  canCancelOrder(status: string): boolean {
    return status === 'pending' || status === 'confirmed' || status === 'scheduled';
  }

  getOrderTracking(orderId: string): Observable<OrderTrackingResponse> {
    return this.http.get<OrderTrackingResponse>(`${this.apiUrl}/orders/${orderId}/tracking`).pipe(
      catchError(handleServiceError('OrderService.getOrderTracking'))
    );
  }

  cancelOrderItem(orderId: string, menuItemId: string, quantity: number): Observable<Order> {
    return this.http.post<Order>(`${this.apiUrl}/orders/${orderId}/items/${menuItemId}/cancel`, { quantity }).pipe(
      catchError(handleServiceError('OrderService.cancelOrderItem'))
    );
  }

  createOrderIssue(orderId: string, payload: CreateOrderIssueRequest): Observable<OrderIssue> {
    return this.http.post<OrderIssue>(`${this.apiUrl}/orders/${orderId}/issues`, payload).pipe(
      catchError(handleServiceError('OrderService.createOrderIssue'))
    );
  }

  getOrderIssues(orderId: string): Observable<OrderIssue[]> {
    return this.http.get<OrderIssue[]>(`${this.apiUrl}/orders/${orderId}/issues`).pipe(
      catchError(handleServiceError('OrderService.getOrderIssues'))
    );
  }

  getOutletSuggestions(orderType: 'delivery' | 'pickup' | 'dine-in', deliveryAddress?: string, subtotal?: number): Observable<OutletSuggestion[]> {
    let params = new HttpParams().set('orderType', orderType);
    if (deliveryAddress?.trim()) {
      params = params.set('deliveryAddress', deliveryAddress.trim());
    }
    if (typeof subtotal === 'number' && !Number.isNaN(subtotal)) {
      params = params.set('subtotal', String(subtotal));
    }

    return this.http.get<OutletSuggestion[]>(`${this.apiUrl}/order-outlet-suggestions`, { params }).pipe(
      catchError(handleServiceError('OrderService.getOutletSuggestions'))
    );
  }

  getDeliveryRouteQuote(deliveryAddress: string, outletId?: string, orderId?: string): Observable<DeliveryRouteQuote> {
    let params = new HttpParams().set('deliveryAddress', deliveryAddress.trim());
    if (outletId?.trim()) {
      params = params.set('outletId', outletId.trim());
    }
    if (orderId?.trim()) {
      params = params.set('orderId', orderId.trim());
    }

    return this.http.get<DeliveryRouteQuote>(`${this.apiUrl}/delivery/route-quote`, { params }).pipe(
      catchError(handleServiceError('OrderService.getDeliveryRouteQuote'))
    );
  }

  updateOrderIssueStatus(orderId: string, issueId: string, payload: UpdateOrderIssueStatusRequest): Observable<{ success: boolean; message: string }> {
    return this.http.put<{ success: boolean; message: string }>(`${this.apiUrl}/orders/${orderId}/issues/${issueId}`, payload).pipe(
      catchError(handleServiceError('OrderService.updateOrderIssueStatus'))
    );
  }

  getUpiReconciliationReport(from?: string, to?: string): Observable<UpiReconciliationReport> {
    let params = new HttpParams();
    if (from?.trim()) {
      params = params.set('from', from.trim());
    }
    if (to?.trim()) {
      params = params.set('to', to.trim());
    }

    return this.http.get<UpiReconciliationReport>(`${this.apiUrl}/manage/reports/upi-reconciliation`, { params }).pipe(
      catchError(handleServiceError('OrderService.getUpiReconciliationReport'))
    );
  }

  adminReconcileOrder(orderId: string, payload: AdminReconcileOrderRequest): Observable<Order> {
    const adminRoute = `${this.apiUrl}/manage/orders/${orderId}/reconcile`;
    const legacyRoute = `${this.apiUrl}/orders/${orderId}/reconcile`;

    return this.http.put<Order>(adminRoute, payload).pipe(
      catchError((error) => {
        if (error?.status === 404) {
          return this.http.put<Order>(legacyRoute, payload);
        }

        return throwError(() => error);
      }),
      catchError(handleServiceError('OrderService.adminReconcileOrder'))
    );
  }

  adminCreateMissedOrder(payload: AdminCreateMissedOrderRequest): Observable<Order> {
    const adminRoute = `${this.apiUrl}/manage/orders/reconcile/missed`;
    const legacyRoute = `${this.apiUrl}/orders/reconcile/missed`;

    return this.http.post<Order>(adminRoute, payload).pipe(
      catchError((error) => {
        if (error?.status === 404) {
          return this.http.post<Order>(legacyRoute, payload);
        }

        return throwError(() => error);
      }),
      catchError(handleServiceError('OrderService.adminCreateMissedOrder'))
    );
  }
}
