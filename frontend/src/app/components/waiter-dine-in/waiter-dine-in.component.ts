import { CommonModule } from '@angular/common';
import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Subscription, interval } from 'rxjs';
import { CafeTableFloorView, CafeTableService } from '../../services/cafe-table.service';
import { DineInService, DineInSessionOrder, PendingQrDineInOrder } from '../../services/dine-in.service';
import { MenuItem, MenuService } from '../../services/menu.service';
import { OutletService } from '../../services/outlet.service';
import { getOrderingUnavailableReason } from '../../models/outlet.model';
import { WaiterTakeawayComponent } from '../waiter-takeaway/waiter-takeaway.component';
import { familyOrderDiscount, staffOrderDiscount } from '../../utils/staff-order-discount';
import { HappyHourCouponService } from '../../services/happy-hour-coupon.service';
import { DineInBill, TableDiscountType } from '../../models/dine-in.model';

interface WaiterCartLine {
  menuItem: MenuItem;
  quantity: number;
  variantName?: string;
  addOnNames: string[];
}

@Component({
  selector: 'app-waiter-dine-in',
  standalone: true,
  imports: [CommonModule, FormsModule, WaiterTakeawayComponent],
  templateUrl: './waiter-dine-in.component.html',
  styleUrls: ['./waiter-dine-in.component.scss']
})
export class WaiterDineInComponent implements OnInit, OnDestroy {
  private readonly tablesService = inject(CafeTableService);
  private readonly dineInService = inject(DineInService);
  private readonly menuService = inject(MenuService);
  private readonly outletService = inject(OutletService);
  private readonly happyHour = inject(HappyHourCouponService);
  private readonly subscriptions = new Subscription();
  private tableFloorSubscription?: Subscription;
  private tableOrdersSubscription?: Subscription;
  private tableBillSubscription?: Subscription;
  tableBill: DineInBill | null = null;
  tableDiscountType: TableDiscountType | null = null;
  changingTableDiscount = false;
  loadingTableDiscount = false;
  private tableDiscountRevision = 0;
  private tableDiscountLoadFailed = false;
  private tableDiscountChangeFailed = false;

  activeTab: 'order' | 'takeaway' | 'qr' = 'order';
  readyTakeawayCount = 0;
  tables: CafeTableFloorView[] = [];
  menuItems: MenuItem[] = [];
  cart: WaiterCartLine[] = [];
  isStaffOrder = false;
  isFamilyOrder = false;
  pendingQrOrders: PendingQrDineInOrder[] = [];
  currentSessionOrders: DineInSessionOrder[] = [];
  editingQrOrderId = '';
  editingQrItems: PendingQrDineInOrder['items'] = [];
  editingQrNotes = '';
  editingQrPreparationNotes = '';
  selectedVariants: Record<string, string> = {};
  selectedAddOns: Record<string, Set<string>> = {};
  selectedTableNumber = '';
  searchQuery = '';
  orderNotes = '';
  customerName = '';
  mobileCartOpen = false;
  loadingTables = false;
  loadingMenu = false;
  loadingQrOrders = false;
  submittingOrder = false;
  reviewingOrderId = '';
  message = '';
  errorMessage = '';
  happyHourAvailable = false;
  happyHourDiscount = 0;
  quotingHappyHour = false;
  private happyHourQuoteKey = '';
  private happyHourSubtotal = 0;
  private happyHourRevision = 0;

  ngOnInit(): void {
    this.subscriptions.add(this.outletService.getPublicOutlets().subscribe({
      error: () => this.errorMessage = 'Could not refresh outlet ordering availability. It will be checked when you submit.'
    }));
    this.loadTables();
    this.loadMenu();
    this.loadPendingQrOrders();
    this.refreshHappyHour();
    this.subscriptions.add(interval(30000).subscribe(() => this.refreshHappyHour()));
    this.subscriptions.add(interval(10000).subscribe(() => {
      this.loadTables();
      this.loadPendingQrOrders();
    }));
  }

  ngOnDestroy(): void {
    this.tableFloorSubscription?.unsubscribe();
    this.tableOrdersSubscription?.unsubscribe();
    this.tableBillSubscription?.unsubscribe();
    this.subscriptions.unsubscribe();
  }

  get availableTables(): CafeTableFloorView[] {
    return this.tables.filter(table =>
      table.isActive &&
      (table.status === 'free' || table.status === 'occupied' || table.status === 'bill_requested')
    );
  }

  get filteredMenuItems(): MenuItem[] {
    const query = this.searchQuery.trim().toLowerCase();
    return this.menuItems.filter(item =>
      !item.isAddOnOnly &&
      item.isAvailable !== false &&
      (!query || item.name.toLowerCase().includes(query) || (item.categoryName || item.category || '').toLowerCase().includes(query))
    );
  }

  getActiveAddOns(menuItem: MenuItem): NonNullable<MenuItem['addOns']> {
    return (menuItem.addOns || []).filter(addOn => addOn.isActive !== false);
  }

  menuItemPrice(menuItem: MenuItem): number {
    const selectedVariantName = this.selectedVariants[menuItem.id];
    const variantPrice = menuItem.variants?.find(variant => variant.variantName === selectedVariantName)?.price;
    if (variantPrice !== undefined) return variantPrice;
    if ((menuItem.dineInPrice || 0) > 0) return menuItem.dineInPrice!;
    if ((menuItem.webPrice || 0) > 0) return menuItem.webPrice!;
    return menuItem.shopSellingPrice || 0;
  }

  toggleAddOn(menuItemId: string, addOnName: string, selected: boolean): void {
    const selections = new Set(this.selectedAddOns[menuItemId] || []);
    if (selected) selections.add(addOnName);
    else selections.delete(addOnName);
    this.selectedAddOns[menuItemId] = selections;
  }

  onAddOnChange(menuItemId: string, addOnName: string, event: Event): void {
    this.toggleAddOn(menuItemId, addOnName, (event.target as HTMLInputElement).checked);
  }

  get cartSubtotal(): number {
    return this.cart.reduce((total, line) => total + this.linePrice(line) * line.quantity, 0);
  }

  get staffDiscountAmount(): number {
    return this.isStaffOrder ? staffOrderDiscount(this.cartSubtotal) : 0;
  }

  get familyDiscountAmount(): number {
    return this.isFamilyOrder ? familyOrderDiscount(this.cartSubtotal) : 0;
  }

  toggleOrderDiscount(type: 'staff' | 'family'): void {
    if (this.submittingOrder || this.changingTableDiscount || this.loadingTables || this.loadingTableDiscount) return;
    if (this.selectedTable?.sessionId) {
      this.setTableDiscount(this.tableDiscountType === type ? 'none' : type);
      return;
    }
    this.clearHappyHour();
    if (type === 'staff') {
      this.isStaffOrder = !this.isStaffOrder;
      this.isFamilyOrder = false;
    } else {
      this.isFamilyOrder = !this.isFamilyOrder;
      this.isStaffOrder = false;
    }
    this.tableDiscountType = this.isStaffOrder ? 'staff' : this.isFamilyOrder ? 'family' : 'none';
  }

  get happyHourSelected(): boolean {
    return this.tableDiscountType === 'happy10' || this.happyHourDiscount > 0;
  }

  get tableDiscountBlockReason(): string {
    const bill = this.tableBill;
    if (!bill) return '';
    if (bill.status !== 'active') return 'Reopen ordering before changing the table discount.';
    return bill.amountPaid > 0 || ['paid', 'processing', 'partially_paid', 'pending_cash', 'pending_verification'].includes(bill.paymentStatus)
      || bill.paymentEntries.some(entry => entry.status === 'pending' || (entry.status === 'confirmed' && entry.amount > 0))
      ? 'Resolve existing table payments before changing its discount.' : '';
  }

  get cartTotal(): number {
    return Math.round((this.cartSubtotal - this.staffDiscountAmount - this.familyDiscountAmount - this.happyHourDiscount) * 100) / 100;
  }

  get happyHourNeedsReview(): boolean {
    return this.happyHourSelected && this.cart.length > 0 && ((!this.happyHourAvailable && this.tableBill?.tableDiscountType !== 'happy10')
      || this.isStaffOrder || this.isFamilyOrder
      || this.happyHourQuoteKey !== this.currentHappyHourQuoteKey()
      || Math.round(this.happyHourSubtotal * 100) !== Math.round(this.cartSubtotal * 100));
  }

  get canSubmit(): boolean {
    return !!this.selectedTableNumber && !!this.cart.length && !this.submittingOrder && !this.loadingTables
      && !this.quotingHappyHour && !this.changingTableDiscount && !this.loadingTableDiscount
      && !this.tableDiscountLoadFailed
      && !this.happyHourNeedsReview && !this.orderingUnavailableReason;
  }

  get cartItemCount(): number {
    return this.cart.reduce((count, line) => count + line.quantity, 0);
  }

  selectTable(tableNumber: string): void {
    this.clearHappyHour();
    this.isStaffOrder = false;
    this.isFamilyOrder = false;
    if (!this.selectedTable?.sessionId) this.tableDiscountType = 'none';
    this.tableDiscountType = null;
    this.tableBill = null;
    this.tableDiscountRevision++;
    this.tableDiscountChangeFailed = false;
    this.tableDiscountLoadFailed = false;
    this.selectedTableNumber = tableNumber;
    this.mobileCartOpen = false;
    this.customerName = this.selectedTable?.customerName || '';
    this.message = '';
    this.errorMessage = '';
    this.loadSelectedTableOrders();
  }

  get selectedTable(): CafeTableFloorView | undefined {
    return this.tables.find(table => table.tableNumber === this.selectedTableNumber);
  }

  get editingQrSubtotal(): number {
    return this.editingQrItems.reduce((sum, item) => sum + item.total, 0);
  }

  addToCart(menuItem: MenuItem): void {
    this.clearHappyHour();
    const variantName = this.selectedVariants[menuItem.id] || undefined;
    const addOnNames = Array.from(this.selectedAddOns[menuItem.id] || []).sort();
    const existing = this.cart.find(line =>
      line.menuItem.id === menuItem.id
      && line.variantName === variantName
      && line.addOnNames.join('\u0000') === addOnNames.join('\u0000')
    );
    if (existing) {
      existing.quantity++;
    } else {
      this.cart.push({ menuItem, quantity: 1, variantName, addOnNames });
    }
    this.refreshDiscountAfterCartChange();
  }

  changeQuantity(line: WaiterCartLine, change: number): void {
    this.clearHappyHour();
    line.quantity += change;
    if (line.quantity <= 0) {
      this.cart = this.cart.filter(item => item !== line);
    }
    if (!this.cart.length) {
      this.mobileCartOpen = false;
      this.isStaffOrder = false;
      this.isFamilyOrder = false;
    }
    this.refreshDiscountAfterCartChange();
  }

  openMobileCheckout(): void {
    if (!this.cart.length) return;
    this.mobileCartOpen = true;
  }

  closeMobileCheckout(): void {
    this.mobileCartOpen = false;
  }

  linePrice(line: WaiterCartLine): number {
    const variantPrice = line.variantName
      ? line.menuItem.variants?.find(variant => variant.variantName === line.variantName)?.price
      : undefined;
    const basePrice = variantPrice !== undefined
      ? variantPrice
      : (line.menuItem.dineInPrice || 0) > 0
        ? line.menuItem.dineInPrice!
        : (line.menuItem.webPrice || 0) > 0
          ? line.menuItem.webPrice!
          : line.menuItem.shopSellingPrice || 0;
    const addOnPrice = line.addOnNames.reduce((total, name) =>
      total + (line.menuItem.addOns?.find(addOn => addOn.name === name)?.price || 0), 0);
    return basePrice + addOnPrice;
  }

  submitOrder(): void {
    if (this.orderingUnavailableReason) {
      this.errorMessage = this.orderingUnavailableReason;
      return;
    }
    if (this.happyHourNeedsReview) {
      this.errorMessage = 'HAPPY10 expired or the round changed. Remove it or apply it again before sending.';
      return;
    }
    if (!this.canSubmit) return;

    this.submittingOrder = true;
    this.message = '';
    this.errorMessage = '';
    const outletId = this.outletService.getSelectedOutletId() || undefined;
    this.subscriptions.add(this.dineInService.placeWaiterDineInOrder({
      tableDiscountType: this.tableDiscountType ?? (this.selectedTable?.sessionId ? undefined
        : this.isStaffOrder ? 'staff' : this.isFamilyOrder ? 'family' : 'none'),
      isStaffOrder: this.isStaffOrder,
      isFamilyOrder: this.isFamilyOrder,
      couponCode: this.happyHourSelected ? 'HAPPY10' : undefined,
      expectedHappyHourDiscount: this.happyHourSelected ? this.happyHourDiscount : undefined,
      expectedHappyHourSubtotal: this.happyHourSelected ? this.happyHourSubtotal : undefined,
      expectedHappyHourTotal: this.happyHourSelected ? this.cartTotal : undefined,
      tableNumber: this.selectedTableNumber,
      outletId,
      customerName: this.customerName.trim() || undefined,
      items: this.cart.map(line => ({
        menuItemId: line.menuItem.id,
        quantity: line.quantity,
        selectedVariantName: line.variantName,
        selectedAddOnNames: line.addOnNames
      })),
      notes: this.orderNotes.trim() || undefined
    }).subscribe({
      next: response => {
        this.message = response?.message || 'Order sent to the kitchen.';
        this.cart = [];
        this.tableDiscountType = null;
        this.tableBill = null;
        this.clearHappyHour();
        this.isStaffOrder = false;
        this.isFamilyOrder = false;
        this.orderNotes = '';
        this.mobileCartOpen = false;
        this.submittingOrder = false;
        this.loadTables();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not send this order.';
        this.submittingOrder = false;
      }
    }));
  }

  applyHappyHour(): void {
    if (this.loadingTables || this.loadingTableDiscount) return;
    if (this.selectedTable?.sessionId) {
      this.setTableDiscount('happy10');
      return;
    }
    const outletId = this.outletService.getSelectedOutletId();
    if (!outletId || !this.selectedTableNumber || !this.cart.length || !this.happyHourAvailable
      || this.quotingHappyHour
      || this.submittingOrder || this.orderingUnavailableReason) return;
    const key = this.currentHappyHourQuoteKey();
    this.quotingHappyHour = true;
    this.errorMessage = '';
    this.subscriptions.add(this.happyHour.quote(outletId, this.cart.map(line => ({
      menuItemId: line.menuItem.id, quantity: line.quantity,
      selectedVariantName: line.variantName, selectedAddOnNames: line.addOnNames
    })), 'dine-in').subscribe({
      next: quote => {
        this.quotingHappyHour = false;
        if (key !== this.currentHappyHourQuoteKey()) {
          this.errorMessage = 'The table or round changed. Apply HAPPY10 again.';
          return;
        }
        if (Math.round(quote.subtotal * 100) !== Math.round(this.cartSubtotal * 100)) {
          this.errorMessage = 'Item prices changed. Refresh the menu and review the round.';
          return;
        }
        this.happyHourDiscount = quote.discountAmount;
        this.isStaffOrder = false;
        this.isFamilyOrder = false;
        this.tableDiscountType = 'happy10';
        this.happyHourSubtotal = quote.subtotal;
        this.happyHourQuoteKey = key;
      },
      error: error => {
        this.quotingHappyHour = false;
        this.errorMessage = error?.error?.error || error?.message || 'Could not apply HAPPY10.';
      }
    }));
  }

  clearHappyHour(): void {
    this.happyHourDiscount = 0;
    this.happyHourSubtotal = 0;
    this.happyHourQuoteKey = '';
    this.happyHourRevision++;
  }

  removeHappyHour(): void {
    if (this.loadingTables || this.loadingTableDiscount || this.submittingOrder || this.changingTableDiscount) return;
    if (this.selectedTable?.sessionId) this.setTableDiscount('none');
    else {
      this.clearHappyHour();
      this.tableDiscountType = 'none';
    }
  }

  private refreshDiscountAfterCartChange(): void {
    if (this.tableBill?.tableDiscountType) {
      this.tableDiscountType = this.tableBill.tableDiscountType;
      this.isStaffOrder = this.tableDiscountType === 'staff';
      this.isFamilyOrder = this.tableDiscountType === 'family';
      if (this.tableDiscountType === 'happy10' && this.cart.length) this.setTableDiscount('happy10');
    } else if (this.tableDiscountType === 'happy10') {
      this.tableDiscountType = 'none';
    }
  }

  private setTableDiscount(type: TableDiscountType): void {
    const outletId = this.outletService.getSelectedOutletId();
    if (!outletId || !this.selectedTableNumber || this.submittingOrder || this.changingTableDiscount || this.loadingTableDiscount
      || this.tableDiscountBlockReason || this.orderingUnavailableReason) return;
    this.tableDiscountRevision++;
    this.tableBillSubscription?.unsubscribe();
    this.clearHappyHour();
    const key = this.currentHappyHourQuoteKey();
    this.changingTableDiscount = true;
    this.errorMessage = '';
    this.subscriptions.add(this.dineInService.setTableDiscount(this.selectedTableNumber, outletId, type,
      this.cart.map(line => ({
        menuItemId: line.menuItem.id, quantity: line.quantity,
        selectedVariantName: line.variantName, selectedAddOnNames: line.addOnNames
      }))).subscribe({
      next: result => {
        this.changingTableDiscount = false;
        this.tableDiscountChangeFailed = false;
        if (key !== this.currentHappyHourQuoteKey()) {
          this.errorMessage = 'The table or round changed. Refresh the table discount before sending.';
          this.loadSelectedTableOrders();
          return;
        }
        this.tableBill = result.session;
        this.tableDiscountType = result.discountType;
        this.isStaffOrder = result.discountType === 'staff';
        this.isFamilyOrder = result.discountType === 'family';
        if (type === 'happy10') {
          if (Math.round(result.roundSubtotal * 100) !== Math.round(this.cartSubtotal * 100)) {
            this.errorMessage = 'Item prices changed. Refresh the menu and review the round.';
            return;
          }
          this.happyHourDiscount = result.roundDiscountAmount;
          this.happyHourSubtotal = result.roundSubtotal;
          this.happyHourQuoteKey = key;
        }
        this.loadSelectedTableOrders();
      },
      error: error => {
        this.changingTableDiscount = false;
        this.tableDiscountChangeFailed = true;
        this.errorMessage = error?.error?.error || error?.message || 'Could not change the table discount. Refresh its bill before retrying.';
        this.loadSelectedTableOrders();
      }
    }));
  }

  private currentHappyHourQuoteKey(): string {
    return JSON.stringify([this.happyHourRevision, this.outletService.getSelectedOutletId(),
      this.selectedTableNumber, this.selectedTable?.sessionId,
      this.cart.map(line => [line.menuItem.id, line.quantity, line.variantName, line.addOnNames])]);
  }

  private refreshHappyHour(): void {
    this.subscriptions.add(this.happyHour.availability().subscribe({
      next: result => this.happyHourAvailable = result.available,
      error: () => {
        this.happyHourAvailable = false;
        this.errorMessage = 'Could not check HAPPY10 availability.';
      }
    }));
  }

  get orderingUnavailableReason(): string {
    const outletReason = getOrderingUnavailableReason(this.outletService.getSelectedOutlet(), 'dine-in');
    if (outletReason) return outletReason;
    return this.selectedTable?.status === 'bill_requested'
      ? `Table ${this.selectedTableNumber} has an open tab with its final bill requested. Settle the bill or ask a manager to reopen ordering before adding items.`
      : '';
  }

  approveQrOrder(order: PendingQrDineInOrder): void {
    if (this.reviewingOrderId) return;
    this.reviewingOrderId = order.orderId;
    this.errorMessage = '';
    this.subscriptions.add(this.dineInService.approveQrDineInOrder(order.orderId).subscribe({
      next: response => {
        this.message = response.message;
        this.reviewingOrderId = '';
        this.loadPendingQrOrders();
        this.loadTables();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not approve this QR order.';
        this.reviewingOrderId = '';
        this.loadPendingQrOrders();
      }
    }));
  }

  rejectQrOrder(order: PendingQrDineInOrder): void {
    const reason = window.prompt(`Why is the order for Table ${order.tableNumber} being rejected?`);
    if (!reason?.trim() || this.reviewingOrderId) return;

    this.reviewingOrderId = order.orderId;
    this.errorMessage = '';
    this.subscriptions.add(this.dineInService.rejectQrDineInOrder(order.orderId, reason.trim()).subscribe({
      next: response => {
        this.message = response.message;
        this.reviewingOrderId = '';
        this.loadPendingQrOrders();
        this.loadTables();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not reject this QR order.';
        this.reviewingOrderId = '';
        this.loadPendingQrOrders();
      }
    }));
  }

  startEditingQrOrder(order: PendingQrDineInOrder): void {
    this.editingQrOrderId = order.orderId;
    this.editingQrItems = order.items.map(item => ({ ...item, addOns: [...item.addOns] }));
    this.editingQrNotes = order.notes || '';
    this.editingQrPreparationNotes = order.preparationNotes || '';
  }

  cancelEditingQrOrder(): void {
    this.editingQrOrderId = '';
    this.editingQrItems = [];
    this.editingQrNotes = '';
    this.editingQrPreparationNotes = '';
  }

  changeQrItemQuantity(item: PendingQrDineInOrder['items'][number], change: number): void {
    item.quantity += change;
    item.total = item.unitPrice * item.quantity;
    if (item.quantity <= 0) this.editingQrItems = this.editingQrItems.filter(line => line !== item);
  }

  saveQrOrderEdit(order: PendingQrDineInOrder): void {
    if (this.editingQrOrderId !== order.orderId || !this.editingQrItems.length || this.reviewingOrderId) return;
    this.reviewingOrderId = order.orderId;
    this.errorMessage = '';
    this.subscriptions.add(this.dineInService.editPendingQrDineInOrder(order.orderId, {
      items: this.editingQrItems.map(item => ({
        menuItemId: item.menuItemId,
        quantity: item.quantity,
        selectedVariantName: item.variant,
        selectedAddOnNames: item.addOns
      })),
      notes: this.editingQrNotes.trim() || undefined,
      preparationNotes: this.editingQrPreparationNotes.trim() || undefined
    }).subscribe({
      next: response => {
        this.message = response.message;
        this.reviewingOrderId = '';
        this.cancelEditingQrOrder();
        this.loadPendingQrOrders();
        this.loadTables();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not update this QR order.';
        this.reviewingOrderId = '';
      }
    }));
  }

  reprintKot(order: DineInSessionOrder): void {
    if (this.reviewingOrderId) return;
    this.reviewingOrderId = order.orderId;
    this.subscriptions.add(this.dineInService.reprintDineInKot(order.orderId).subscribe({
      next: response => {
        this.message = `${response.kotNumber} queued as a duplicate print.`;
        this.reviewingOrderId = '';
        this.loadSelectedTableOrders();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not queue the KOT reprint.';
        this.reviewingOrderId = '';
      }
    }));
  }

  cancelKot(order: DineInSessionOrder): void {
    const reason = window.prompt(`Reason for cancelling ${order.kotNumber || 'this KOT'}?`);
    if (!reason?.trim() || this.reviewingOrderId) return;
    this.reviewingOrderId = order.orderId;
    this.subscriptions.add(this.dineInService.cancelDineInKot(order.orderId, reason.trim()).subscribe({
      next: response => {
        this.message = response.message;
        this.reviewingOrderId = '';
        this.tableOrdersSubscription?.unsubscribe();
        this.currentSessionOrders = this.currentSessionOrders.filter(item => item.orderId !== order.orderId);
        this.loadTables();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not cancel this KOT.';
        this.reviewingOrderId = '';
      }
    }));
  }

  markItemServed(order: DineInSessionOrder, itemIndex: number): void {
    if (this.reviewingOrderId) return;
    this.reviewingOrderId = order.orderId;
    this.subscriptions.add(this.dineInService.markDineInItemServed(order.orderId, itemIndex).subscribe({
      next: response => {
        this.message = response.message;
        this.reviewingOrderId = '';
        this.loadSelectedTableOrders();
        this.loadTables();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not mark this item served.';
        this.reviewingOrderId = '';
      }
    }));
  }

  refreshQrOrders(): void {
    this.loadPendingQrOrders();
  }

  private loadTables(): void {
    this.tableFloorSubscription?.unsubscribe();
    this.loadingTables = true;
    this.tableFloorSubscription = this.tablesService.getFloor().subscribe({
      next: result => {
        const previousSessionId = this.selectedTable?.sessionId;
        this.tables = result.tables;
        if (previousSessionId !== this.selectedTable?.sessionId) {
          this.customerName = this.selectedTable?.customerName || '';
          if (previousSessionId) {
            this.clearHappyHour();
            this.tableDiscountType = null;
            this.tableBill = null;
            this.isStaffOrder = this.isFamilyOrder = false;
            this.tableDiscountRevision++;
          }
        }
        this.loadingTables = false;
        this.loadSelectedTableOrders();
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not load the table floor.';
        this.loadingTables = false;
      }
    });
  }

  private loadMenu(): void {
    this.loadingMenu = true;
    this.subscriptions.add(this.menuService.getMenuItems().subscribe({
      next: items => {
        this.menuItems = items;
        this.selectedVariants = Object.fromEntries(
          items
            .filter(item => item.variants?.length)
            .map(item => [item.id, item.variants![0].variantName])
        );
        this.loadingMenu = false;
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not load the menu.';
        this.loadingMenu = false;
      }
    }));
  }

  private loadPendingQrOrders(): void {
    this.loadingQrOrders = true;
    this.subscriptions.add(this.dineInService.getPendingQrDineInOrders().subscribe({
      next: result => {
        this.pendingQrOrders = result.orders || [];
        this.loadingQrOrders = false;
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not load pending QR orders.';
        this.loadingQrOrders = false;
      }
    }));
  }

  private loadSelectedTableOrders(): void {
    if (this.changingTableDiscount) return;
    this.tableOrdersSubscription?.unsubscribe();
    this.tableBillSubscription?.unsubscribe();
    const sessionId = this.selectedTable?.sessionId;
    if (!sessionId) {
      this.currentSessionOrders = [];
      this.tableBill = null;
      this.loadingTableDiscount = false;
      this.tableDiscountLoadFailed = false;
      return;
    }
    const revision = this.tableDiscountRevision;
    this.loadingTableDiscount = true;
    this.tableBillSubscription = this.dineInService.getStaffSessionBill(sessionId).subscribe({
      next: bill => {
        this.loadingTableDiscount = false;
        this.tableDiscountLoadFailed = false;
        if (revision !== this.tableDiscountRevision) return;
        this.tableBill = bill;
        if (!this.changingTableDiscount) {
          if ((bill.tableDiscountType ?? null) !== this.tableDiscountType
            || (bill.tableDiscountType !== 'happy10' && this.happyHourDiscount > 0))
            this.clearHappyHour();
          this.tableDiscountType = bill.tableDiscountType ?? null;
          this.isStaffOrder = bill.tableDiscountType === 'staff';
          this.isFamilyOrder = bill.tableDiscountType === 'family';
          if (!this.tableDiscountChangeFailed && bill.tableDiscountType === 'happy10' && this.cart.length && this.happyHourNeedsReview)
            this.setTableDiscount('happy10');
        }
      },
      error: error => {
        this.loadingTableDiscount = false;
        this.tableDiscountLoadFailed = true;
        this.errorMessage = error?.error?.error || error?.message || 'Could not load the table discount. Refresh before sending.';
      }
    });
    this.tableOrdersSubscription = this.dineInService.getDineInSessionOrders(sessionId).subscribe({
      next: result => {
        this.currentSessionOrders = (result.orders || []).filter(order => order.status !== 'cancelled');
      },
      error: error => {
        this.errorMessage = error?.error?.error || error?.message || 'Could not load the selected table orders.';
      }
    });
  }
}
