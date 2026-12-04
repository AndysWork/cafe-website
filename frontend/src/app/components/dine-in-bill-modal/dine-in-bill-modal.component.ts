import { Component, OnInit, OnDestroy, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Subscription, interval } from 'rxjs';
import { DineInService } from '../../services/dine-in.service';
import { DineInBill, SettleDineInBillRequest } from '../../models/dine-in.model';
import { OffersService, Offer } from '../../services/offers.service';
import { LoyaltyService, LoyaltyAccount } from '../../services/loyalty.service';
import { AuthService } from '../../services/auth.service';
import { UIStore } from '../../store/ui.store';

@Component({
  selector: 'app-dine-in-bill-modal',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './dine-in-bill-modal.component.html',
  styleUrls: ['./dine-in-bill-modal.component.scss']
})
export class DineInBillModalComponent implements OnInit, OnDestroy {
  public dineInService = inject(DineInService);
  private router = inject(Router);
  private offersService = inject(OffersService);
  private loyaltyService = inject(LoyaltyService);
  public authService = inject(AuthService);
  private uiStore = inject(UIStore);

  isOpen = false;
  bill: DineInBill | null = null;
  tableNumber = '';
  loading = false;
  requestingBill = false;
  settlingBill = false;
  applyingCoupon = false;
  removingCoupon = false;

  availableOffers: Offer[] = [];
  loadingOffers = false;
  loyaltyAccount: LoyaltyAccount | null = null;
  loadingLoyalty = false;

  couponInput = '';
  couponMessage = '';
  selectedPaymentMethod: 'upi-qr' | 'cash_at_counter' = 'upi-qr';
  upiTransactionRef = '';
  paymentAmountInput: number | null = null;
  reopeningOrdering = false;
  qrCodeUrl = '';

  private subs: Subscription[] = [];

  ngOnInit(): void {
    this.subs.push(
      interval(30000).subscribe(() => {
        if (this.isOpen && !this.loadingOffers) this.loadAvailableOffers();
      }),
      this.dineInService.isBillLoading$.subscribe(loading => {
        this.loading = loading;
      }),
      this.dineInService.isBillModalOpen$.subscribe(open => {
        this.isOpen = open;
        if (open) {
          this.loadAvailableOffers();
          this.loadLoyaltyAccount();
          if (!this.dineInService.isViewingSpecificSession) {
            this.refresh();
          }
        }
      }),
      this.dineInService.displayedBill$.subscribe(bill => {
        this.bill = bill;
        if (bill) {
          this.loading = false;
        }
        if (bill?.tableNumber) {
          this.tableNumber = this.dineInService.sanitizeTableNumber(bill.tableNumber);
        } else if (this.dineInService.viewingTableNumber) {
          this.tableNumber = this.dineInService.viewingTableNumber;
        }
        if (bill?.couponCode) {
          this.couponInput = bill.couponCode;
        }
        if (bill?.upiQrString) {
          this.qrCodeUrl = `https://api.qrserver.com/v1/create-qr-code/?size=220x220&data=${encodeURIComponent(bill.upiQrString)}`;
        }
        if (bill?.amountDue !== undefined && bill.amountDue > 0) {
          this.paymentAmountInput = Number(bill.amountDue.toFixed(2));
        }
      }),
      this.dineInService.activeTable$.subscribe(table => {
        if (!this.dineInService.isViewingSpecificSession && !this.tableNumber) {
          this.tableNumber = table;
        }
      })
    );
  }

  ngOnDestroy(): void {
    this.subs.forEach(s => s.unsubscribe());
  }

  close(): void {
    this.tableNumber = '';
    this.bill = null;
    this.dineInService.closeBillModal();
  }

  get canApplyCoupon(): boolean {
    return this.bill?.status === 'active';
  }

  get isManagerRole(): boolean {
    return this.authService.hasAnyRole(['admin', 'manager']);
  }

  get canReopenOrdering(): boolean {
    return !!this.bill && this.bill.status === 'bill_requested' && this.isManagerRole;
  }

  get canSubmitPayment(): boolean {
    if (!this.bill || this.bill.status !== 'bill_requested') {
      return false;
    }
    if (this.bill.paymentStatus === 'processing') {
      return false;
    }
    const amount = this.paymentAmountInput ?? 0;
    return amount > 0 && amount <= (this.bill.amountDue || this.bill.grandTotal);
  }

  isOfferEligible(offer: Offer): boolean {
    return (this.bill?.subtotal || 0) >= (offer.minOrderAmount || 0);
  }

  getSpendMoreAmount(offer: Offer): number {
    return Math.max(0, (offer.minOrderAmount || 0) - (this.bill?.subtotal || 0));
  }

  get estimatedPointsToEarn(): number {
    if (this.bill?.estimatedPointsToEarn !== undefined) {
      return this.bill.estimatedPointsToEarn;
    }
    return Math.max(0, Math.floor((this.bill?.grandTotal || 0) * 0.10));
  }

  refresh(): void {
    this.loading = true;
    this.loadAvailableOffers();
    this.loadLoyaltyAccount();
    this.dineInService.refreshActiveSession().subscribe({
      next: () => {
        this.loading = false;
      },
      error: () => {
        this.loading = false;
      }
    });
  }

  loadAvailableOffers(): void {
    this.loadingOffers = true;
    this.offersService.getActiveOffers().subscribe({
      next: (offers) => {
        this.availableOffers = (offers || [])
          .filter(o => o.isActive !== false && !!o.code)
          .sort((a, b) => (a.title || '').localeCompare(b.title || ''));
        this.loadingOffers = false;
      },
      error: () => {
        this.availableOffers = [];
        this.loadingOffers = false;
      }
    });
  }

  loadLoyaltyAccount(): void {
    if (!this.authService.isLoggedIn()) {
      this.loyaltyAccount = null;
      return;
    }
    this.loadingLoyalty = true;
    this.loyaltyService.getLoyaltyAccount().subscribe({
      next: (account) => {
        this.loyaltyAccount = account;
        this.loadingLoyalty = false;
      },
      error: () => {
        this.loyaltyAccount = null;
        this.loadingLoyalty = false;
      }
    });
  }

  orderMore(): void {
    this.close();
    this.router.navigate(['/menu'], { queryParams: { table: this.tableNumber || this.dineInService.currentTable } });
  }

  onRequestFinalBill(): void {
    if (!this.bill?.sessionId) return;

    const confirmMsg = this.bill.couponCode
      ? `Request final bill for Table ${this.bill.tableNumber} with coupon ${this.bill.couponCode} applied? After requesting final bill, coupons and item ordering will be locked.`
      : `Request final bill for Table ${this.bill.tableNumber}? (Note: Coupon codes cannot be applied after final bill is requested).`;

    if (!confirm(confirmMsg)) {
      return;
    }

    this.requestingBill = true;
    this.dineInService.requestFinalBill(this.bill.sessionId).subscribe({
      next: (res) => {
        this.requestingBill = false;
        this.uiStore.success('Final bill generated! Please choose your preferred payment option.');
      },
      error: (err) => {
        this.requestingBill = false;
        this.uiStore.error(err?.error?.error || 'Failed to request final bill');
      }
    });
  }

  onSelectCoupon(code?: string): void {
    if (!code || !this.canApplyCoupon || this.applyingCoupon) return;
    if (this.bill?.couponCode === code) return;
    this.couponInput = code;
    this.applyCoupon();
  }

  applyCoupon(): void {
    if (!this.bill?.sessionId || !this.couponInput.trim()) return;

    if (!this.canApplyCoupon) {
      this.uiStore.warning('Coupons can only be applied before requesting the final bill');
      return;
    }

    this.applyingCoupon = true;
    this.couponMessage = '';
    this.dineInService.applyCoupon(this.bill.sessionId, this.couponInput.trim()).subscribe({
      next: (res) => {
        this.applyingCoupon = false;
        this.couponMessage = res.message || 'Coupon applied successfully!';
        this.uiStore.success(this.couponMessage);
      },
      error: (err) => {
        this.applyingCoupon = false;
        this.couponMessage = err?.error?.error || 'Invalid coupon code';
        this.uiStore.error(this.couponMessage);
      }
    });
  }

  onRemoveCoupon(): void {
    if (!this.bill?.sessionId || !this.canApplyCoupon) return;

    this.removingCoupon = true;
    this.dineInService.removeCoupon(this.bill.sessionId).subscribe({
      next: (res) => {
        this.removingCoupon = false;
        this.couponInput = '';
        this.couponMessage = '';
        this.uiStore.success('Coupon removed');
      },
      error: (err) => {
        this.removingCoupon = false;
        this.uiStore.error(err?.error?.error || 'Failed to remove coupon');
      }
    });
  }

  copyUpiId(): void {
    if (this.bill?.upiId && typeof navigator !== 'undefined' && navigator.clipboard) {
      navigator.clipboard.writeText(this.bill.upiId);
      this.uiStore.notify('UPI ID copied to clipboard', 'info');
    }
  }

  onSettleBill(): void {
    if (!this.bill?.sessionId) return;

    const requestedAmount = this.paymentAmountInput ?? this.bill.amountDue ?? this.bill.grandTotal;
    if (requestedAmount <= 0) {
      this.uiStore.warning('Enter a valid amount to pay.');
      return;
    }

    if (requestedAmount > (this.bill.amountDue || this.bill.grandTotal)) {
      this.uiStore.warning('Entered amount cannot exceed the pending due amount.');
      return;
    }

    this.settlingBill = true;
    const req: SettleDineInBillRequest = {
      paymentMethod: this.selectedPaymentMethod,
      amount: requestedAmount,
      upiReference: this.selectedPaymentMethod === 'upi-qr' ? this.upiTransactionRef.trim() : undefined
    };

    this.dineInService.settleBill(this.bill.sessionId, req).subscribe({
      next: (res) => {
        this.settlingBill = false;
        if (this.selectedPaymentMethod === 'cash_at_counter') {
          this.uiStore.notify('Cash settlement request submitted. Staff will confirm and update remaining due if any.', 'info');
        } else {
          this.uiStore.notify('UPI payment submitted. Staff will verify and update your pending due.', 'info');
        }
      },
      error: (err) => {
        this.settlingBill = false;
        this.uiStore.error(err?.error?.error || 'Failed to settle bill');
      }
    });
  }

  setAmountToFullDue(): void {
    if (!this.bill) return;
    const due = this.bill.amountDue ?? this.bill.grandTotal;
    this.paymentAmountInput = Number(Math.max(0, due).toFixed(2));
  }

  reopenOrdering(): void {
    if (!this.bill?.sessionId || !this.canReopenOrdering) return;
    const reason = prompt('Reason for reopening ordering (required):')?.trim();
    if (!reason) {
      this.uiStore.warning('Reopen reason is required.');
      return;
    }

    this.reopeningOrdering = true;
    this.dineInService.reopenOrdering(this.bill.sessionId, reason).subscribe({
      next: (res) => {
        this.reopeningOrdering = false;
        this.uiStore.success(res?.message || 'Ordering reopened successfully.');
      },
      error: (err) => {
        this.reopeningOrdering = false;
        this.uiStore.error(err?.error?.error || 'Failed to reopen ordering');
      }
    });
  }

  getRoundStatusLabel(status: string): string {
    const s = (status || '').toLowerCase();
    if (s === 'pending') return 'Order Received';
    if (s === 'confirmed') return 'Order Confirmed';
    if (s === 'preparing') return 'Preparing';
    if (s === 'ready') return 'Prepared';
    if (s === 'served') return 'Served';
    if (s === 'delivered') return 'Closed';
    return status;
  }

  printReceipt(): void {
    if (typeof window !== 'undefined') {
      window.print();
    }
  }

  finishDining(): void {
    if (this.dineInService.isViewingSpecificSession) {
      this.close();
      return;
    }
    this.dineInService.clearTableSession();
    this.close();
    this.router.navigate(['/']);
    this.uiStore.success('Table cleared. Have a wonderful day!');
  }
}
