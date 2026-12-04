import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, ElementRef, OnDestroy, OnInit, ViewChild, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Subject, Subscription, distinctUntilChanged, map, takeUntil } from 'rxjs';
import { OutletService } from '../../services/outlet.service';
import {
  HyperpureApprovalLine, HyperpureDocumentLine, HyperpureHistory, HyperpurePurchase, HyperpurePurchaseService, HyperpureReview,
  HyperpureHistoryItem, HyperpureReceiptLine, HyperpureStock, HyperpureStockItem, HyperpureTransferRequest
} from '../../services/hyperpure-purchase.service';

interface ReceiptRow {
  source: HyperpureDocumentLine;
  suggestion: HyperpureApprovalLine;
  inventoryId: string;
  inventoryUnit: string;
  conversion: number | null;
}

@Component({
  selector: 'app-hyperpure-purchase-parser',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './hyperpure-purchase-parser.component.html',
  styleUrl: './hyperpure-purchase-parser.component.scss'
})
export class HyperpurePurchaseParserComponent implements OnInit, OnDestroy {
  private readonly outlets = inject(OutletService);
  private readonly api = inject(HyperpurePurchaseService);
  private readonly destroy$ = new Subject<void>();
  private readonly outletChange$ = new Subject<void>();
  private historyRequest?: Subscription;
  private stockRequest?: Subscription;
  private generation = 0;
  @ViewChild('fileInput') private fileInput?: ElementRef<HTMLInputElement>;

  outletId: string | null = null;
  activeTab: 'purchases' | 'stock' = 'purchases';
  file: File | null = null;
  busy: 'preview' | 'confirm' | 'status' | 'recover' | null = null;
  error = '';
  success = '';
  purchase: HyperpurePurchase | null = null;
  rows: ReceiptRow[] = [];
  pendingReview: HyperpureReview | null = null;
  purchaseRecoveryBlocked = false;
  retryAllowed = false;
  history: HyperpureHistory | null = null;
  historyLoading = false;
  historyError = '';
  deletingId: string | null = null;
  expandedHistoryId: string | null = null;
  stock: HyperpureStock | null = null;
  stockLoading = false;
  stockError = '';
  transferSource: HyperpureStockItem | null = null;
  transferTarget = '';
  transferQuantity: number | null = null;
  transferNotes = '';
  transferBusy = false;
  transferError = '';
  transferSuccess = '';
  pendingTransfer: HyperpureTransferRequest | null = null;
  transferRetryAllowed = false;
  recoveryBlocked = false;

  ngOnInit(): void {
    this.outlets.selectedOutlet$.pipe(
      map(outlet => outlet?._id || outlet?.id || null),
      distinctUntilChanged(),
      takeUntil(this.destroy$)
    ).subscribe(id => {
      const confirming = this.busy === 'confirm';
      this.generation++;
      this.outletChange$.next();
      this.outletId = id;
      this.file = null;
      if (this.fileInput) this.fileInput.nativeElement.value = '';
      this.busy = null;
      this.error = confirming
        ? 'The outlet changed during confirmation. Check purchase history for the original outlet before retrying.'
        : '';
      this.success = '';
      this.purchase = null;
      this.rows = [];
      this.pendingReview = null;
      this.purchaseRecoveryBlocked = false;
      this.retryAllowed = false;
      this.history = null;
      this.historyError = '';
      this.historyLoading = false;
      this.deletingId = null;
      this.expandedHistoryId = null;
      this.stock = null;
      this.stockLoading = false;
      this.stockError = '';
      this.transferSource = null;
      this.transferTarget = '';
      this.transferQuantity = null;
      this.transferNotes = '';
      this.transferBusy = false;
      this.transferError = '';
      this.transferSuccess = '';
      this.pendingTransfer = null;
      this.transferRetryAllowed = false;
      this.recoveryBlocked = false;
      if (id) {
        this.restorePendingTransfer(id);
        this.restorePendingPurchase(id);
        this.loadHistory();
        this.loadStock();
      }
    });
  }

  ngOnDestroy(): void {
    this.generation++;
    this.outletChange$.next();
    this.outletChange$.complete();
    this.destroy$.next();
    this.destroy$.complete();
  }

  onFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.file = input.files?.[0] ?? null;
    this.purchase = null;
    this.pendingReview = null;
    this.retryAllowed = false;
    this.rows = [];
    this.error = '';
    this.success = '';
  }

  async previewPurchase(): Promise<void> {
    const file = this.file;
    const outlet = this.outletId;
    if (!file || !outlet || this.busy || this.purchaseRecoveryBlocked) return;
    if (!file.name.toLowerCase().endsWith('.pdf') || file.size === 0 || file.size > 5 * 1024 * 1024) {
      this.error = 'Choose a non-empty PDF no larger than 5 MB.';
      return;
    }
    this.busy = 'preview';
    this.error = '';
    this.success = '';
    const generation = this.generation;
    let data: string;
    try {
      data = await this.readFile(file);
    } catch {
      if (generation === this.generation) {
        this.error = 'Unable to read the selected PDF. Choose the file again.';
        this.busy = null;
      }
      return;
    }
    if (generation !== this.generation) return;
    this.api.preview(outlet, file.name, data).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: purchase => {
        this.busy = null;
        this.installPurchase(purchase);
      },
      error: error => {
        this.busy = null;
        this.error = this.errorMessage(error, 'Could not read the purchase document.');
      }
    });
  }

  confirm(): void {
    if (!this.purchase || !this.outletId || this.busy || this.purchaseRecoveryBlocked || !this.purchase.document.canConfirm) return;
    if (this.pendingReview && !this.retryAllowed) return;
    if (!this.pendingReview) {
      const issue = this.validateReview();
      if (issue) { this.error = issue; return; }
      this.pendingReview = {
        acknowledgedWarningCodes: this.purchase.document.warnings.filter(w => w.code !== 'DELIVERY_CHALLAN').map(w => w.code),
        lines: this.rows.filter(row => row.suggestion.requiresReview).map(row => {
          const target = this.purchase!.inventoryOptions.find(option => option.id === row.inventoryId);
          return {
            lineNumber: row.source.lineNumber,
            inventoryId: target?.id ?? null,
            inventoryUnit: target?.unit ?? row.inventoryUnit,
            receivedInvoiceQuantity: row.source.invoiceQuantity,
            inventoryUnitsPerInvoiceUnit: row.conversion!,
            quantityVerified: true,
            conversionVerified: true,
            expiryDate: null,
            notes: null
          };
        })
      };
      try {
        sessionStorage.setItem(this.purchaseStorageKey(this.outletId), JSON.stringify({
          id: this.purchase.id, review: this.pendingReview
        }));
      } catch {
        this.pendingReview = null;
        this.error = 'Cannot save purchase recovery information. No purchase was submitted; enable session storage and try again.';
        return;
      }
    }
    const outlet = this.outletId;
    const id = this.purchase.id;
    this.busy = 'confirm';
    this.retryAllowed = false;
    this.error = '';
    this.api.confirm(outlet, id, this.pendingReview).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: purchase => {
        this.busy = null;
        if (!this.clearPendingPurchase()) return;
        this.installPurchase(purchase);
        this.success = 'Purchase recorded. Stock and tax-inclusive costs have been updated.';
        this.loadHistory();
        this.loadStock();
      },
      error: error => {
        this.busy = null;
        if (error instanceof HttpErrorResponse && error.status === 400) {
          if (this.clearPendingPurchase()) this.error = this.errorMessage(error, 'Review the purchase details.');
        } else {
          this.error = `${this.errorMessage(error, 'Confirmation outcome is unknown.')} Check import status before retrying.`;
        }
      }
    });
  }

  checkStatus(): void {
    if (!this.purchase || !this.outletId || this.busy) return;
    this.busy = 'status';
    this.error = '';
    this.api.get(this.outletId, this.purchase.id).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: purchase => {
        this.busy = null;
        if (purchase.status === 'confirmed') {
          if (!this.clearPendingPurchase()) return;
          this.installPurchase(purchase);
          this.success = 'This purchase is confirmed. No additional stock was added by checking.';
          this.loadHistory();
          this.loadStock();
        } else {
          this.retryAllowed = true;
          this.error = 'The import is not yet confirmed. You can retry the exact same receipt; do not change it until its outcome is known.';
        }
      },
      error: error => {
        this.busy = null;
        this.error = this.errorMessage(error, 'Could not check the import status. Do not retry until it can be checked.');
      }
    });
  }

  loadHistory(page = 1): void {
    if (!this.outletId) return;
    this.historyRequest?.unsubscribe();
    this.historyLoading = true;
    this.historyError = '';
    this.historyRequest = this.api.history(this.outletId, page).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: history => { this.history = history; this.historyLoading = false; },
      error: error => { this.historyLoading = false; this.historyError = this.errorMessage(error, 'Unable to load purchase history.'); }
    });
  }

  suggestedItemName(row: ReceiptRow): string {
    const options = [...(this.purchase?.inventoryOptions ?? []), ...(this.purchase?.approval?.proposedItems ?? [])];
    return options.find(option => option.id === row.suggestion.inventoryId)?.name ?? row.source.description;
  }

  historyDescription(item: HyperpureHistory['items'][number], lineNumber: number): string {
    return item.document.lines.find(line => line.lineNumber === lineNumber)?.description ?? `Line ${lineNumber}`;
  }

  deletePurchase(item: HyperpureHistoryItem): void {
    if (!this.outletId || this.deletingId || item.stockDestination !== 'hyperpure') return;
    if (!window.confirm(`Delete challan ${item.document.orderNumber}? Its untouched Hyperpure stock will be reversed. You can upload it again afterwards.`)) return;
    this.deletingId = item.id;
    this.historyError = '';
    this.api.delete(this.outletId, item.id, item.confirmation.confirmedAt)
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: () => {
          this.deletingId = null;
          if (this.purchase?.id === item.id) this.purchase = null;
          this.success = 'Challan deleted and its stock reversed.';
          this.loadHistory(this.history?.page ?? 1);
          this.loadStock();
        },
        error: error => {
          this.deletingId = null;
          this.historyError = `${this.errorMessage(error, 'Deletion outcome is unknown.')} Refresh history before trying again.`;
          this.loadStock();
        }
      });
  }

  loadStock(): void {
    if (!this.outletId) return;
    this.stockRequest?.unsubscribe();
    this.stockLoading = true;
    this.stockError = '';
    this.stockRequest = this.api.stock(this.outletId).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: stock => { this.stock = stock; this.stockLoading = false; },
      error: error => { this.stockLoading = false; this.stockError = this.errorMessage(error, 'Unable to load Hyperpure inventory.'); }
    });
  }

  compatibleTargets(item: HyperpureStockItem) {
    return this.stock?.mainInventoryOptions.filter(option => option.unit === item.unit) ?? [];
  }

  chooseTransfer(item: HyperpureStockItem): void {
    if (this.pendingTransfer || this.recoveryBlocked || this.transferBusy) return;
    this.transferSource = item;
    this.transferTarget = '';
    this.transferQuantity = null;
    this.transferNotes = '';
    this.transferError = '';
    this.transferSuccess = '';
  }

  transfer(): void {
    if (!this.outletId || this.transferBusy || this.recoveryBlocked) return;
    if (this.pendingTransfer && !this.transferRetryAllowed) return;
    if (!this.pendingTransfer) {
      const source = this.transferSource;
      const target = this.stock?.mainInventoryOptions.find(option => option.id === this.transferTarget);
      const quantity = this.transferQuantity;
      if (!source || !target || target.unit !== source.unit || quantity === null ||
          !Number.isFinite(quantity) || quantity <= 0 || quantity > source.currentStock) {
        this.transferError = 'Choose a compatible main inventory item and a quantity within available stock.';
        return;
      }
      const request: HyperpureTransferRequest = {
        idempotencyKey: crypto.randomUUID(), sourceInventoryId: source.id,
        targetInventoryId: target.id, quantity, ...(this.transferNotes.trim() ? { notes: this.transferNotes.trim() } : {})
      };
      try {
        sessionStorage.setItem(this.transferStorageKey(this.outletId), JSON.stringify(request));
      } catch {
        this.transferError = 'Cannot save transfer recovery information. No transfer was sent; enable session storage and try again.';
        return;
      }
      this.pendingTransfer = request;
    }
    this.transferBusy = true;
    this.transferRetryAllowed = false;
    this.transferError = '';
    this.api.transfer(this.outletId, this.pendingTransfer).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: () => this.finishTransfer('Transfer completed. Hyperpure stock was reduced and main inventory was increased.'),
      error: error => {
        this.transferBusy = false;
        if (error instanceof HttpErrorResponse && error.status === 400) {
          if (this.clearPendingTransfer()) this.transferError = this.errorMessage(error, 'Transfer details are invalid.');
        } else {
          this.transferError = `${this.errorMessage(error, 'Transfer outcome is unknown.')} Check transfer status before retrying.`;
        }
      }
    });
  }

  checkTransferStatus(): void {
    if (!this.outletId || !this.pendingTransfer || this.transferBusy) return;
    this.transferBusy = true;
    this.transferError = '';
    this.api.transferStatus(this.outletId, this.pendingTransfer.idempotencyKey)
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: () => this.finishTransfer('This transfer was already completed. No stock was moved again.'),
        error: error => {
          this.transferBusy = false;
          if (error instanceof HttpErrorResponse && error.status === 404) {
            this.transferRetryAllowed = true;
            this.transferError = 'The transfer is not recorded yet. Retry the identical transfer safely using the saved request.';
          } else {
            this.transferError = this.errorMessage(error, 'Unable to check transfer status. Do not retry until status can be checked.');
          }
        }
      });
  }

  private finishTransfer(message: string): void {
    this.transferBusy = false;
    if (!this.clearPendingTransfer()) return;
    this.transferSource = null;
    this.transferQuantity = null;
    this.transferTarget = '';
    this.transferNotes = '';
    this.transferSuccess = message;
    this.loadStock();
  }

  private clearPendingTransfer(): boolean {
    try {
      sessionStorage.removeItem(this.transferStorageKey(this.outletId!));
      this.pendingTransfer = null;
      this.transferRetryAllowed = false;
      return true;
    } catch {
      this.recoveryBlocked = true;
      this.transferError = 'Could not clear the saved transfer. Check its status before making another transfer.';
      return false;
    }
  }

  private restorePendingTransfer(outletId: string): void {
    try {
      const stored = sessionStorage.getItem(this.transferStorageKey(outletId));
      if (!stored) return;
      const value: unknown = JSON.parse(stored);
      if (typeof value !== 'object' || value === null ||
          !('idempotencyKey' in value) || typeof value.idempotencyKey !== 'string' ||
          !('sourceInventoryId' in value) || typeof value.sourceInventoryId !== 'string' ||
          !('targetInventoryId' in value) || typeof value.targetInventoryId !== 'string' ||
          !('quantity' in value) || typeof value.quantity !== 'number' || !Number.isFinite(value.quantity) ||
          ('notes' in value && typeof value.notes !== 'string')) {
        throw new Error('Invalid saved transfer');
      }
      const notes = 'notes' in value && typeof value.notes === 'string' ? value.notes : undefined;
      this.pendingTransfer = {
        idempotencyKey: value.idempotencyKey, sourceInventoryId: value.sourceInventoryId,
        targetInventoryId: value.targetInventoryId, quantity: value.quantity,
        ...(notes !== undefined ? { notes } : {})
      };
      this.transferError = 'A previous transfer needs a status check before another transfer can be made.';
    } catch {
      this.recoveryBlocked = true;
      this.transferError = 'Cannot read saved transfer recovery information. Resolve the saved request before transferring stock.';
    }
  }

  private transferStorageKey(outletId: string): string {
    return `hyperpure.pendingTransfer.${outletId}`;
  }

  private installPurchase(purchase: HyperpurePurchase): void {
    this.purchase = purchase;
    this.rows = purchase.document.lines.flatMap(source => {
      const suggestion = purchase.approval?.lines.find(line => line.lineNumber === source.lineNumber);
      return suggestion ? [{
        source, suggestion, inventoryId: '', inventoryUnit: suggestion.requiresReview ? '' : suggestion.inventoryUnit ?? '',
        conversion: suggestion.requiresReview ? null : suggestion.inventoryUnitsPerInvoiceUnit || null
      }] : [];
    });
    if (purchase.status === 'confirmed') this.success = 'This document was already confirmed; no stock was added again.';
  }

  private restorePendingPurchase(outletId: string): void {
    try {
      const saved = sessionStorage.getItem(this.purchaseStorageKey(outletId));
      if (!saved) return;
      const value: unknown = JSON.parse(saved);
      if (typeof value !== 'object' || value === null ||
          !('id' in value) || typeof value.id !== 'string' || !value.id ||
          !('review' in value) || !this.isSavedReview(value.review)) {
        throw new Error('Invalid saved purchase');
      }
      this.pendingReview = value.review;
      this.busy = 'recover';
      this.api.get(outletId, value.id).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: purchase => {
          this.busy = null;
          this.installPurchase(purchase);
          if (purchase.status === 'confirmed') {
            if (this.clearPendingPurchase()) {
              this.success = 'The previous purchase was confirmed. No additional stock was added.';
              this.loadHistory();
              this.loadStock();
            }
          } else {
            this.error = 'A previous purchase needs a status check before it can be retried.';
          }
        },
        error: error => {
          this.busy = null;
          this.purchaseRecoveryBlocked = true;
          this.error = this.errorMessage(error, 'Cannot retrieve the saved purchase. Check history before importing another document.');
        }
      });
    } catch {
      this.purchaseRecoveryBlocked = true;
      this.error = 'Cannot read saved purchase recovery information. Check history before importing another document.';
    }
  }

  private isSavedReview(value: unknown): value is HyperpureReview {
    if (typeof value !== 'object' || value === null ||
        !('acknowledgedWarningCodes' in value) || !Array.isArray(value.acknowledgedWarningCodes) ||
        !value.acknowledgedWarningCodes.every((code: unknown) => typeof code === 'string') ||
        !('lines' in value) || !Array.isArray(value.lines)) return false;
    return value.lines.every((line: unknown): line is HyperpureReceiptLine => {
      if (typeof line !== 'object' || line === null) return false;
      return 'lineNumber' in line && typeof line.lineNumber === 'number' &&
        'inventoryId' in line && (line.inventoryId === null || typeof line.inventoryId === 'string') &&
        'inventoryUnit' in line && (line.inventoryUnit === null || typeof line.inventoryUnit === 'string') &&
        'receivedInvoiceQuantity' in line && typeof line.receivedInvoiceQuantity === 'number' &&
        'inventoryUnitsPerInvoiceUnit' in line && typeof line.inventoryUnitsPerInvoiceUnit === 'number' &&
        'quantityVerified' in line && typeof line.quantityVerified === 'boolean' &&
        'conversionVerified' in line && typeof line.conversionVerified === 'boolean' &&
        'expiryDate' in line && (line.expiryDate === null || typeof line.expiryDate === 'string') &&
        'notes' in line && (line.notes === null || typeof line.notes === 'string');
    });
  }

  private clearPendingPurchase(): boolean {
    try {
      sessionStorage.removeItem(this.purchaseStorageKey(this.outletId!));
      this.pendingReview = null;
      this.retryAllowed = false;
      return true;
    } catch {
      this.purchaseRecoveryBlocked = true;
      this.error = 'Could not clear the saved purchase. Check its status before importing again.';
      return false;
    }
  }

  private purchaseStorageKey(outletId: string): string {
    return `hyperpure.pendingPurchase.${outletId}`;
  }

  private validateReview(): string {
    const approval = this.purchase!.approval;
    if (!approval || this.rows.length !== this.purchase!.document.lines.length)
      return 'Automatic purchase analysis is unavailable. Restart or update the API before importing.';
    const unresolved = this.rows.filter(row => row.suggestion.requiresReview);
    const explainableReasons = new Set([
      ...this.purchase!.document.warnings.map(warning => warning.message),
      ...unresolved.map(row => `Line ${row.source.lineNumber}: ${row.suggestion.reason}`)
    ]);
    if (!approval.canApprove && (!approval.reviewReasons.length ||
        approval.reviewReasons.some(reason => !explainableReasons.has(reason))))
      return 'This purchase cannot be approved. Review the reasons shown above.';
    for (const row of unresolved) {
      const selected = this.purchase!.inventoryOptions.find(option => option.id === row.inventoryId);
      if (row.inventoryId && !selected)
        return `Line ${row.source.lineNumber}: select a valid Hyperpure item.`;
      if (!(selected?.unit ?? row.inventoryUnit) || row.conversion === null ||
          !Number.isFinite(row.conversion) || row.conversion <= 0 || row.conversion > 1000000)
        return `Line ${row.source.lineNumber}: resolve the item unit and conversion before recording.`;
    }
    return '';
  }

  private readFile(file: File): Promise<string> {
    return new Promise((resolve, reject) => {
      const reader = new FileReader();
      reader.onerror = () => reject(reader.error);
      reader.onload = () => {
        if (typeof reader.result !== 'string' || !reader.result.includes(',')) {
          reject(new Error('Invalid PDF data.'));
        } else {
          resolve(reader.result.slice(reader.result.indexOf(',') + 1));
        }
      };
      reader.readAsDataURL(file);
    });
  }

  private errorMessage(error: unknown, fallback: string): string {
    return error instanceof HttpErrorResponse && typeof error.error?.error === 'string' ? error.error.error : fallback;
  }
}
