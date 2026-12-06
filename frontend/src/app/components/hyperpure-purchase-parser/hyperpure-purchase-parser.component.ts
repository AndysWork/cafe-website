import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, ElementRef, OnDestroy, OnInit, ViewChild, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Subject, Subscription, distinctUntilChanged, forkJoin, map, takeUntil } from 'rxjs';
import { OutletService } from '../../services/outlet.service';
import { downloadFile, toCsv } from '../../utils/file-download';
import {
  HyperpureApprovalLine, HyperpureDocumentLine, HyperpureHistory, HyperpurePurchase, HyperpurePurchaseService, HyperpureReview,
  HyperpureHistoryItem, HyperpurePriceInsight, HyperpureReceiptLine, HyperpureStock, HyperpureStockItem,
  HyperpureTransferHistory, HyperpureTransferRequest, HyperpureMergeRequest, HyperpureMergeSuggestion, HyperpureMainMatchItem,
  HyperpureItemProposal, HyperpureItemCreationRequest
} from '../../services/hyperpure-purchase.service';

interface ReceiptRow {
  source: HyperpureDocumentLine;
  suggestion: HyperpureApprovalLine;
  inventoryId: string;
  inventoryUnit: string;
  conversion: number | null;
}

interface BulkResult {
  id: string;
  name: string;
  status: 'not attempted' | 'completed' | 'failed' | 'unknown';
  message: string;
}

interface BulkTransferRow extends BulkResult {
  source: HyperpureStockItem;
  targetId: string;
  quantity: number | null;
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
  private matchesRequest?: Subscription;
  private insightsRequest?: Subscription;
  private transfersRequest?: Subscription;
  private generation = 0;
  @ViewChild('fileInput') private fileInput?: ElementRef<HTMLInputElement>;

  outletId: string | null = null;
  activeTab: 'purchases' | 'stock' | 'transfers' | 'insights' = 'purchases';
  file: File | null = null;
  busy: 'preview' | 'confirm' | 'status' | 'recover' | null = null;
  importType: 'challan' | 'invoice' = 'challan';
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
  selectedHistoryId: string | null = null;
  stock: HyperpureStock | null = null;
  stockLoading = false;
  stockError = '';
  mainMatches: HyperpureMainMatchItem[] | null = null;
  matchTargets: Record<string, string> = {};
  matchesLoading = false;
  matchBusy = false;
  matchError = '';
  matchSuccess = '';
  itemProposals: HyperpureItemProposal[] = [];
  approvedItemIds = new Set<string>();
  itemBusy: 'preview' | 'create' | 'status' | null = null;
  itemError = '';
  itemSuccess = '';
  pendingItemCreation: HyperpureItemCreationRequest | null = null;
  itemRetryAllowed = false;
  itemRecoveryBlocked = false;
  transferSource: HyperpureStockItem | null = null;
  transferTarget = '';
  transferQuantity: number | null = null;
  transferLotId = '';
  transferNotes = '';
  transferBusy = false;
  transferError = '';
  transferSuccess = '';
  pendingTransfer: HyperpureTransferRequest | null = null;
  transferRetryAllowed = false;
  recoveryBlocked = false;
  purchaseSearch = '';
  stockSearch = '';
  stockFilter: 'all' | 'available' | 'empty' = 'all';
  lotFilter: 'all' | 'available' = 'all';
  expandedStockIds = new Set<string>();
  uploadOpen = false;
  insightSearch = '';
  transferHistory: HyperpureTransferHistory | null = null;
  transferHistoryLoading = false;
  transferHistoryError = '';
  insights: HyperpurePriceInsight[] | null = null;
  insightsLoading = false;
  insightsError = '';
  selectedPurchaseIds = new Set<string>();
  selectedStockIds = new Set<string>();
  selectedTransferIds = new Set<string>();
  selectedInsightKeys = new Set<string>();
  bulkDeleteBusy = false;
  bulkDeletionUncertain = false;
  bulkDeleteResults: BulkResult[] = [];
  bulkTransferBusy = false;
  bulkTransferPreparing = false;
  bulkTransferSummary = '';
  bulkTransferRows: BulkTransferRow[] = [];
  mergeSuggestions: (HyperpureMergeSuggestion & { targetId: string })[] | null = null;
  mergeBusy = false;
  mergeError = '';
  mergeSuccess = '';
  pendingMerge: HyperpureMergeRequest | null = null;
  mergeRecoveryBlocked = false;

  ngOnInit(): void {
    this.outlets.selectedOutlet$.pipe(
      map(outlet => outlet?._id || outlet?.id || null),
      distinctUntilChanged(),
      takeUntil(this.destroy$)
    ).subscribe(id => {
      const confirming = this.busy === 'confirm';
      const preparingTransfers = this.bulkTransferPreparing;
      const batchInterrupted = this.bulkDeleteBusy || this.bulkTransferBusy;
      this.generation++;
      this.outletChange$.next();
      this.outletId = id;
      this.file = null;
      if (this.fileInput) this.fileInput.nativeElement.value = '';
      this.busy = null;
      this.error = confirming
        ? 'The outlet changed during confirmation. Check purchase history for the original outlet before retrying.'
        : preparingTransfers ? 'The outlet changed while preparing matched transfers. No transfers were sent.'
        : batchInterrupted ? 'The outlet changed during a bulk operation. Check the original outlet for results and recover any pending transfer before retrying.'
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
      this.selectedHistoryId = null;
      this.stock = null;
      this.stockLoading = false;
      this.stockError = '';
      this.mainMatches = null;
      this.matchTargets = {};
      this.matchesLoading = false;
      this.matchBusy = false;
      this.matchError = '';
      this.matchSuccess = '';
      this.itemProposals = [];
      this.approvedItemIds.clear();
      this.itemBusy = null;
      this.itemError = '';
      this.itemSuccess = '';
      this.pendingItemCreation = null;
      this.itemRetryAllowed = false;
      this.itemRecoveryBlocked = false;
      this.mergeSuggestions = null;
      this.mergeBusy = false;
      this.mergeError = '';
      this.mergeSuccess = '';
      this.pendingMerge = null;
      this.mergeRecoveryBlocked = false;
      this.transferSource = null;
      this.transferTarget = '';
      this.transferQuantity = null;
      this.transferLotId = '';
      this.transferNotes = '';
      this.transferBusy = false;
      this.transferError = '';
      this.transferSuccess = '';
      this.pendingTransfer = null;
      this.transferRetryAllowed = false;
      this.recoveryBlocked = false;
      this.purchaseSearch = '';
      this.stockSearch = '';
      this.stockFilter = 'all';
      this.lotFilter = 'all';
      this.expandedStockIds.clear();
      this.uploadOpen = false;
      this.insightSearch = '';
      this.transferHistory = null;
      this.transferHistoryLoading = false;
      this.transferHistoryError = '';
      this.insights = null;
      this.insightsLoading = false;
      this.insightsError = '';
      this.selectedPurchaseIds.clear();
      this.selectedStockIds.clear();
      this.selectedTransferIds.clear();
      this.selectedInsightKeys.clear();
      this.bulkDeleteBusy = false;
      this.bulkDeletionUncertain = false;
      this.bulkDeleteResults = [];
      this.bulkTransferBusy = false;
      this.bulkTransferPreparing = false;
      this.bulkTransferSummary = '';
      this.bulkTransferRows = [];
      if (id) {
        this.restorePendingMerge(id);
        this.restorePendingTransfer(id);
        this.restorePendingItemCreation(id);
        this.restorePendingPurchase(id);
        this.loadHistory();
        this.loadStock();
        if (this.activeTab === 'transfers') this.loadTransferHistory();
        if (this.activeTab === 'insights') this.loadInsights();
      }
    });
  }

  setTab(tab: 'purchases' | 'stock' | 'transfers' | 'insights'): void {
    this.activeTab = tab;
    if (tab === 'transfers' && !this.transferHistory && !this.transferHistoryLoading) this.loadTransferHistory();
    if (tab === 'insights' && !this.insights && !this.insightsLoading) this.loadInsights();
  }

  get filteredPurchases(): HyperpureHistoryItem[] {
    const term = this.purchaseSearch.trim().toLowerCase();
    return (this.history?.items ?? []).filter(item =>
      !term || item.document.orderNumber.toLowerCase().includes(term) ||
      item.document.lines.some(line => line.description.toLowerCase().includes(term)));
  }

  get filteredStock(): HyperpureStockItem[] {
    const term = this.stockSearch.trim().toLowerCase();
    return (this.stock?.items ?? []).filter(item => item.name.toLowerCase().includes(term) &&
      (this.stockFilter === 'all' || (this.stockFilter === 'available' ? item.currentStock > 0 : item.currentStock <= 0)));
  }

  get filteredInsights(): HyperpurePriceInsight[] {
    const term = this.insightSearch.trim().toLowerCase();
    return (this.insights ?? []).filter(item => item.name.toLowerCase().includes(term));
  }

  get distinctReviewReasons(): string[] {
    const warnings = new Set(this.purchase?.document.warnings.map(warning => warning.message) ?? []);
    return (this.purchase?.approval?.reviewReasons ?? []).filter(reason => !warnings.has(reason));
  }

  get stockValue(): number { return (this.stock?.items ?? []).reduce((sum, item) => sum + item.totalValue, 0); }
  get selectedHistory(): HyperpureHistoryItem | undefined {
    return this.history?.items.find(item => item.id === this.selectedHistoryId);
  }
  get comparableInsights(): HyperpurePriceInsight[] {
    return this.filteredInsights.filter(item => item.previousCost != null).slice(0, 5);
  }
  barWidth(value: number, item: HyperpurePriceInsight): number {
    const max = Math.max(item.latestCost, item.previousCost ?? 0);
    return max > 0 ? value / max * 100 : 0;
  }
  get inStockCount(): number { return (this.stock?.items ?? []).filter(item => item.currentStock > 0).length; }
  get increasedPrices(): number { return (this.insights ?? []).filter(i => i.previousCost != null && i.latestCost > i.previousCost).length; }
  get decreasedPrices(): number { return (this.insights ?? []).filter(i => i.previousCost != null && i.latestCost < i.previousCost).length; }

  priceChange(item: HyperpurePriceInsight): number | null {
    return item.previousCost == null || item.previousCost === 0 ? null : (item.latestCost - item.previousCost) / item.previousCost * 100;
  }

  loadInsights(): void {
    if (!this.outletId) return;
    this.insightsRequest?.unsubscribe();
    this.insightsLoading = true;
    this.insightsError = '';
    this.insightsRequest = this.api.priceInsights(this.outletId).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: result => {
        this.insights = result.items;
        this.retainSelection(this.selectedInsightKeys, result.items.map(item => this.insightKey(item)));
        this.insightsLoading = false;
      },
      error: error => { this.insightsLoading = false; this.insightsError = this.errorMessage(error, 'Unable to load price insights.'); }
    });
  }

  loadTransferHistory(page = 1): void {
    if (!this.outletId) return;
    this.transfersRequest?.unsubscribe();
    this.transferHistoryLoading = true;
    this.transferHistoryError = '';
    this.transfersRequest = this.api.transferHistory(this.outletId, page).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: result => {
        this.transferHistory = result;
        this.retainSelection(this.selectedTransferIds, result.items.map(item => item.id));
        this.transferHistoryLoading = false;
      },
      error: error => { this.transferHistoryLoading = false; this.transferHistoryError = this.errorMessage(error, 'Unable to load transfer history.'); }
    });
  }

  analyzeMerges(): void {
    if (!this.outletId || this.mergeBusy || this.pendingMerge || this.mergeRecoveryBlocked) return;
    this.mergeBusy = true;
    this.mergeError = '';
    this.api.mergeSuggestions(this.outletId).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: result => {
        this.mergeSuggestions = result.suggestions.map(s => ({ ...s, targetId: s.items[0].id }));
        this.mergeBusy = false;
      },
      error: error => { this.mergeBusy = false; this.mergeError = this.errorMessage(error, 'Could not analyze inventory.'); }
    });
  }

  approveMerge(suggestion: HyperpureMergeSuggestion & { targetId: string }): void {
    if (!this.outletId || this.mergeBusy || this.pendingMerge || this.mergeRecoveryBlocked ||
        this.transferBusy || this.bulkTransferBusy || this.pendingTransfer || this.busy || this.bulkDeleteBusy) return;
    const name = suggestion.canonicalName.trim();
    if (!name || name.length > 255 || !suggestion.items.some(i => i.id === suggestion.targetId)) {
      this.mergeError = 'Choose a target item and a canonical name up to 255 characters.';
      return;
    }
    if (!window.confirm(`Merge ${suggestion.items.map(i => i.name).join(' + ')} into "${name}"? This consolidates stock and routes future imports to the target. Original audits are retained. No automatic undo is available.`)) return;
    const request: HyperpureMergeRequest = {
      idempotencyKey: crypto.randomUUID(), targetId: suggestion.targetId,
      sourceIds: suggestion.items.filter(i => i.id !== suggestion.targetId).map(i => i.id),
      canonicalName: name
    };
    try { sessionStorage.setItem(`hyperpure.pendingMerge.${this.outletId}`, JSON.stringify(request)); }
    catch { this.mergeError = 'Cannot save merge recovery information. No merge was submitted.'; return; }
    this.pendingMerge = request;
    this.submitPendingMerge();
  }

  submitPendingMerge(): void {
    if (!this.outletId || !this.pendingMerge || this.mergeBusy || this.mergeRecoveryBlocked) return;
    this.mergeBusy = true;
    this.mergeError = '';
    this.api.merge(this.outletId, this.pendingMerge).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: () => this.finishMerge(),
      error: error => {
        this.mergeBusy = false;
        this.mergeError = `${this.errorMessage(error, 'Merge outcome is unknown.')} Check status or retry the identical merge; do not submit a new merge.`;
      }
    });
  }

  checkMergeStatus(): void {
    if (!this.outletId || !this.pendingMerge || this.mergeBusy) return;
    this.mergeBusy = true;
    this.api.mergeStatus(this.outletId, this.pendingMerge.idempotencyKey)
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: () => this.finishMerge(),
        error: error => {
          this.mergeBusy = false;
          this.mergeError = error instanceof HttpErrorResponse && error.status === 404
            ? 'No committed merge found. Retry the same merge key to recover safely.'
            : this.errorMessage(error, 'Could not check merge status.');
        }
      });
  }

  private finishMerge(): void {
    this.mergeBusy = false;
    try { sessionStorage.removeItem(`hyperpure.pendingMerge.${this.outletId}`); }
    catch {
      this.mergeRecoveryBlocked = true;
      this.mergeError = 'Merge committed, but recovery information could not be cleared. Reload and check its status.';
      return;
    }
    this.pendingMerge = null;
    this.mergeSuggestions = null;
    this.mergeError = '';
    this.mergeSuccess = 'Inventory merged. Original purchase and transfer audits are retained.';
    this.loadStock();
    this.loadInsights();
  }

  private restorePendingMerge(outlet: string): void {
    try {
      const saved = sessionStorage.getItem(`hyperpure.pendingMerge.${outlet}`);
      if (!saved) return;
      const value: unknown = JSON.parse(saved);
      if (!value || typeof value !== 'object' || !('idempotencyKey' in value) || typeof value.idempotencyKey !== 'string' ||
          !('targetId' in value) || typeof value.targetId !== 'string' ||
          !('canonicalName' in value) || typeof value.canonicalName !== 'string' ||
          !('sourceIds' in value) || !Array.isArray(value.sourceIds) || !value.sourceIds.every((s: unknown) => typeof s === 'string'))
        throw new Error('Invalid saved merge');
      this.pendingMerge = { idempotencyKey: value.idempotencyKey, targetId: value.targetId,
        canonicalName: value.canonicalName, sourceIds: value.sourceIds };
      this.mergeError = 'A merge is pending. Check its status before submitting another.';
    } catch {
      this.mergeRecoveryBlocked = true;
      this.mergeError = 'Cannot read merge recovery information. Check the original merge before continuing.';
    }
  }

  stockName(id: string): string {
    return this.stock?.items.find(i => i.id === id)?.name ?? id;
  }

  targetName(id: string): string {
    return this.stock?.mainInventoryOptions.find(i => i.id === id)?.name ?? id;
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

  async previewPurchase(documentType: 'challan' | 'invoice' = 'challan'): Promise<void> {
    const file = this.file;
    const outlet = this.outletId;
    if (!file || !outlet || this.busy || this.purchaseRecoveryBlocked) return;
    if (!file.name.toLowerCase().endsWith('.pdf') || file.size === 0 || file.size > 5 * 1024 * 1024) {
      this.error = 'Choose a non-empty PDF no larger than 5 MB.';
      return;
    }
    this.importType = documentType;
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
    this.api.preview(outlet, file.name, data, documentType).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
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
        acknowledgedWarningCodes: this.purchase.document.warnings.filter(w => w.code !== 'DELIVERY_CHALLAN' && w.code !== 'TAX_INVOICE').map(w => w.code),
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
        if (this.insights !== null) this.loadInsights();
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
          if (this.insights !== null) this.loadInsights();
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
      next: history => {
        this.history = history;
        this.bulkDeletionUncertain = false;
        this.retainSelection(this.selectedPurchaseIds, history.items.map(item => item.id));
        if (!history.items.some(item => item.id === this.selectedHistoryId))
          this.selectedHistoryId = this.purchase ? null : history.items[0]?.id ?? null;
        this.historyLoading = false;
      },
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

  selectHistory(item: HyperpureHistoryItem): void {
    this.selectedHistoryId = item.id;
    this.expandedHistoryId = this.expandedHistoryId === item.id ? null : item.id;
  }

  deletePurchase(item: HyperpureHistoryItem): void {
    if (!this.outletId || this.deletingId || this.bulkDeleteBusy || this.bulkDeletionUncertain || item.stockDestination !== 'hyperpure') return;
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
          if (this.insights !== null) this.loadInsights();
        },
        error: error => {
          this.deletingId = null;
          this.historyError = `${this.errorMessage(error, 'Deletion outcome is unknown.')} Refresh history before trying again.`;
          this.loadStock();
        }
      });
  }

  loadStock(): void {
    if (!this.outletId || this.bulkTransferPreparing) return;
    this.stockRequest?.unsubscribe();
    this.stockLoading = true;
    this.stockError = '';
    this.stockRequest = this.api.stock(this.outletId).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: stock => {
        this.stock = stock;
        this.retainSelection(this.selectedStockIds, stock.items.map(item => item.id));
        this.stockLoading = false;
        if (this.mainMatches !== null) this.loadMainMatches();
      },
      error: error => { this.stockLoading = false; this.stockError = this.errorMessage(error, 'Unable to load Hyperpure inventory.'); }
    });
  }

  compatibleTargets(item: HyperpureStockItem) {
    return this.stock?.mainInventoryOptions.filter(option => option.unit === item.unit) ?? [];
  }

  get itemProposalIds(): string[] { return this.itemProposals.map(item => item.sourceId); }

  previewMainItems(): void {
    if (!this.outletId || this.itemBusy || this.pendingItemCreation || this.itemRecoveryBlocked ||
        this.bulkTransferBusy || this.transferBusy || this.matchBusy || this.mergeBusy) return;
    const ids = [...this.selectedStockIds];
    if (!ids.length || ids.length > 200) {
      this.itemError = 'Select 1-200 Hyperpure inventory items to analyze.';
      return;
    }
    this.itemBusy = 'preview';
    this.itemError = '';
    this.itemSuccess = '';
    this.itemProposals = [];
    this.approvedItemIds.clear();
    this.api.itemProposals(this.outletId, ids).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: result => { this.itemProposals = result.items; this.itemBusy = null; },
      error: error => { this.itemBusy = null; this.itemError = this.errorMessage(error, 'AI inventory analysis failed. No items were created.'); }
    });
  }

  createMainItems(): void {
    if (!this.outletId || this.itemBusy || this.itemRecoveryBlocked || this.bulkTransferBusy || this.transferBusy) return;
    if (this.pendingItemCreation && !this.itemRetryAllowed) return;
    if (!this.pendingItemCreation) {
      const items = this.itemProposals.filter(item => this.approvedItemIds.has(item.sourceId));
      if (!items.length || items.some(item => !item.name.trim() || item.name.length > 255 ||
          !item.category.trim() || item.category.length > 100)) {
        this.itemError = 'Select reviewed items and provide valid names (up to 255) and categories (up to 100 characters).';
        return;
      }
      if (!window.confirm(`Create or reuse ${items.length} reviewed main inventory item(s), categories and approved matches? New items start with zero stock. Existing same-name/category/unit items retain their supplier. No stock will be transferred.`)) return;
      const request = { idempotencyKey: crypto.randomUUID(), items: items.map(item => ({ ...item })) };
      try { sessionStorage.setItem(this.itemCreationStorageKey(this.outletId), JSON.stringify(request)); }
      catch {
        this.itemError = 'Cannot save creation recovery information. No creation was sent.';
        return;
      }
      this.pendingItemCreation = request;
    }
    this.itemBusy = 'create';
    this.itemRetryAllowed = false;
    this.itemError = '';
    this.api.createItems(this.outletId, this.pendingItemCreation)
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: result => this.finishItemCreation(`${result.items.filter(item => item.created).length} main item(s) created; ${result.items.filter(item => !item.created).length} reused. Categories and matches saved. No stock transferred.`),
        error: error => {
          this.itemBusy = null;
          this.itemError = `${this.errorMessage(error, 'Creation outcome is unknown.')} Check creation status before retrying the identical saved request.`;
          if (error instanceof HttpErrorResponse && ([400, 401, 403].includes(error.status) ||
              (error.status === 409 && error.error?.code === 'ITEM_REVIEW_REQUIRED'))) {
            if (this.clearPendingItemCreation()) this.itemError = this.errorMessage(error, 'Item creation was rejected.');
          }
        }
      });
  }

  checkItemCreationStatus(): void {
    if (!this.outletId || !this.pendingItemCreation || this.itemBusy) return;
    this.itemBusy = 'status';
    this.itemError = '';
    this.api.itemCreationStatus(this.outletId, this.pendingItemCreation.idempotencyKey)
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: () => this.finishItemCreation('Item creation was already completed. No duplicates were created.'),
        error: error => {
          this.itemBusy = null;
          if (error instanceof HttpErrorResponse && error.status === 404) {
            this.itemRetryAllowed = true;
            this.itemError = 'Creation is not recorded yet. Retry only the identical saved request.';
          } else this.itemError = this.errorMessage(error, 'Cannot check creation status. Do not retry yet.');
        }
      });
  }

  private finishItemCreation(message: string): void {
    this.itemBusy = null;
    if (!this.clearPendingItemCreation()) return;
    this.itemProposals = [];
    this.approvedItemIds.clear();
    this.itemSuccess = message;
    this.loadStock();
    this.loadMainMatches();
  }

  private clearPendingItemCreation(): boolean {
    try {
      sessionStorage.removeItem(this.itemCreationStorageKey(this.outletId!));
      this.pendingItemCreation = null;
      this.itemRetryAllowed = false;
      return true;
    } catch {
      this.itemRecoveryBlocked = true;
      this.itemError = 'Cannot clear the saved creation request. Check status before creating more items.';
      return false;
    }
  }

  private restorePendingItemCreation(outletId: string): void {
    try {
      const saved = sessionStorage.getItem(this.itemCreationStorageKey(outletId));
      if (!saved) return;
      const value: unknown = JSON.parse(saved);
      if (!this.isSavedItemCreation(value)) throw new Error('Invalid saved item creation');
      this.pendingItemCreation = value;
      this.itemError = 'A previous item creation needs a status check before creating more items.';
    } catch {
      this.itemRecoveryBlocked = true;
      this.itemError = 'Cannot read saved item creation recovery information. Resolve it before creating items.';
    }
  }

  private isSavedItemCreation(value: unknown): value is HyperpureItemCreationRequest {
    return typeof value === 'object' && value !== null &&
      'idempotencyKey' in value && typeof value.idempotencyKey === 'string' &&
      'items' in value && Array.isArray(value.items) && value.items.length > 0 && value.items.length <= 200 &&
      value.items.every((item: unknown) => typeof item === 'object' && item !== null &&
        ['sourceId', 'sourceName', 'unit', 'name', 'category', 'supplier', 'reason']
          .every(key => key in item && typeof Reflect.get(item, key) === 'string'));
  }

  private itemCreationStorageKey(outletId: string): string { return `hyperpure.pendingItemCreation.${outletId}`; }

  loadMainMatches(): void {
    if (!this.outletId || this.matchBusy || this.bulkTransferPreparing) return;
    this.matchesRequest?.unsubscribe();
    this.mainMatches = null;
    this.matchTargets = {};
    this.matchesLoading = true;
    this.matchError = '';
    this.matchesRequest = this.api.mainMatches(this.outletId)
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: result => {
          this.mainMatches = result.items;
          this.matchTargets = Object.fromEntries(result.items.map(item => [item.sourceId, item.approvedTargetId || '']));
          this.matchesLoading = false;
        },
        error: error => {
          this.matchesLoading = false;
          this.matchError = this.errorMessage(error, 'Unable to load main inventory matches.');
        }
      });
  }

  get filteredMainMatches(): HyperpureMainMatchItem[] {
    const ids = new Set(this.filteredStock.map(item => item.id));
    return (this.mainMatches ?? []).filter(item => ids.has(item.sourceId));
  }

  matchOptions(item: HyperpureMainMatchItem) {
    return this.stock?.mainInventoryOptions.filter(option => option.unit === item.unit) ?? [];
  }

  saveMainMatch(item: HyperpureMainMatchItem, clear = false): void {
    if (!this.outletId || this.matchBusy || this.matchesLoading || this.bulkTransferBusy) return;
    const target = this.matchOptions(item).find(option => option.id === this.matchTargets[item.sourceId]);
    if (!clear && !target) {
      this.matchError = 'Choose a main inventory item with the same stock unit.';
      return;
    }
    if (!window.confirm(clear ? `Forget the approved match for ${item.name}? No stock will change.`
      : `Remember ${item.name} as ${target!.name} (${item.unit})? Check ingredient, variety and quality. No stock will be transferred.`)) return;
    this.matchBusy = true;
    this.matchError = '';
    this.matchSuccess = '';
    const request = clear ? this.api.clearMainMatch(this.outletId, item.sourceId)
      : this.api.saveMainMatch(this.outletId, item.sourceId, target!.id);
    request.pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: () => {
        this.matchBusy = false;
        this.matchSuccess = clear ? 'Match forgotten. Stock is unchanged.' : 'Match approved and remembered. Stock is unchanged.';
        this.loadMainMatches();
      },
      error: error => {
        this.matchBusy = false;
        this.mainMatches = null;
        this.matchError = `${this.errorMessage(error, 'Match update failed or its outcome is unknown.')} Reload matches to check the saved selection before retrying. No stock was transferred.`;
      }
    });
  }

  private approvedMatchTarget(item: HyperpureStockItem): string {
    const match = this.mainMatches?.find(value => value.sourceId === item.id && value.name === item.name && value.unit === item.unit);
    if (!match?.approvedTargetId) return '';
    return this.compatibleTargets(item).some(target => target.id === match.approvedTargetId) ? match.approvedTargetId : '';
  }

  toggleStockLots(item: HyperpureStockItem): void {
    if (this.expandedStockIds.has(item.id)) this.expandedStockIds.delete(item.id);
    else this.expandedStockIds.add(item.id);
  }

  lotsFor(item: HyperpureStockItem) {
    return item.batches.filter(batch => this.lotFilter === 'all' || batch.remainingQuantity > 0)
      .sort((left, right) => (right.receivedDate || '').localeCompare(left.receivedDate || '')
        || left.id.localeCompare(right.id));
  }

  get selectedTransferLot() {
    return this.stock?.items.find(item => item.id === this.transferSource?.id)?.batches.find(lot => lot.id === this.transferLotId);
  }

  get transferAvailable(): number {
    const source = this.stock?.items.find(item => item.id === this.transferSource?.id);
    return this.transferLotId ? this.selectedTransferLot?.remainingQuantity ?? 0 : source?.currentStock ?? 0;
  }

  useFullTransferQuantity(): void {
    if (this.pendingTransfer || this.recoveryBlocked || this.transferBusy || this.bulkTransferBusy) return;
    if (this.transferAvailable <= 0) {
      this.transferError = 'No stock is available for this selection. Refresh inventory and select an available lot.';
      return;
    }
    this.transferQuantity = this.transferAvailable;
  }

  chooseTransfer(item: HyperpureStockItem, lotId = ''): void {
    if (this.pendingTransfer || this.recoveryBlocked || this.transferBusy || this.bulkTransferBusy) return;
    if (lotId && !item.batches.some(lot => lot.id === lotId && lot.remainingQuantity > 0)) {
      this.transferError = 'The selected lot is unavailable. Refresh inventory before transferring.';
      return;
    }
    this.transferSource = item;
    this.transferLotId = lotId;
    this.transferTarget = this.approvedMatchTarget(item);
    this.transferQuantity = null;
    this.transferNotes = '';
    this.transferError = '';
    this.transferSuccess = '';
    this.activeTab = 'transfers';
    if (!this.transferHistory && !this.transferHistoryLoading) this.loadTransferHistory();
  }

  transfer(): void {
    if (!this.outletId || this.transferBusy || this.bulkTransferBusy || this.recoveryBlocked) return;
    if (this.pendingTransfer && !this.transferRetryAllowed) return;
    if (!this.pendingTransfer) {
      const source = this.stock?.items.find(item => item.id === this.transferSource?.id);
      const target = this.stock?.mainInventoryOptions.find(option => option.id === this.transferTarget);
      const quantity = this.transferQuantity;
      if (!source || !target || target.unit !== source.unit || quantity === null ||
          !Number.isFinite(quantity) || quantity <= 0 || quantity > this.transferAvailable) {
        this.transferError = 'Choose a compatible main inventory item and a quantity within available stock for the selected lot or FIFO.';
        return;
      }
      const allocation = this.transferLotId ? `lot ${this.selectedTransferLot?.batchNumber || this.transferLotId}` : 'available lots using FIFO';
      if (!window.confirm(`Transfer ${quantity} ${source.unit} of ${source.name} from ${allocation} to ${target.name} in main inventory?`)) return;
      const request: HyperpureTransferRequest = {
        idempotencyKey: crypto.randomUUID(), sourceInventoryId: source.id,
        targetInventoryId: target.id, quantity, ...(this.transferNotes.trim() ? { notes: this.transferNotes.trim() } : {}),
        ...(this.transferLotId ? { sourceBatchId: this.transferLotId } : {})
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
          const pending = this.pendingTransfer;
          if (this.clearPendingTransfer()) {
            this.transferError = this.errorMessage(error, 'Transfer details are invalid.');
            const row = this.bulkTransferRows.find(item => item.source.id === pending?.sourceInventoryId && item.status === 'unknown');
            if (row) { row.status = 'failed'; row.message = this.transferError; }
          }
        } else {
          this.transferError = `${this.errorMessage(error, 'Transfer outcome is unknown.')} Check transfer status before retrying.`;
        }
      }
    });
  }

  checkTransferStatus(): void {
    if (!this.outletId || !this.pendingTransfer || this.transferBusy || this.bulkTransferBusy) return;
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
    const pending = this.pendingTransfer;
    if (!this.clearPendingTransfer()) return;
    const row = this.bulkTransferRows.find(item => item.source.id === pending?.sourceInventoryId && item.status === 'unknown');
    if (row) { row.status = 'completed'; row.message = message; this.selectedStockIds.delete(row.id); }
    this.transferSource = null;
    this.transferQuantity = null;
    this.transferLotId = '';
    this.transferTarget = '';
    this.transferNotes = '';
    this.transferSuccess = message;
    this.loadStock();
    if (this.transferHistory !== null) this.loadTransferHistory();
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
      if ('sourceBatchId' in value && (typeof value.sourceBatchId !== 'string' ||
          !value.sourceBatchId.trim() || value.sourceBatchId.length > 200)) {
        throw new Error('Invalid saved source lot');
      }
      const notes = 'notes' in value && typeof value.notes === 'string' ? value.notes : undefined;
      const sourceBatchId = 'sourceBatchId' in value && typeof value.sourceBatchId === 'string' ? value.sourceBatchId : undefined;
      this.pendingTransfer = {
        idempotencyKey: value.idempotencyKey, sourceInventoryId: value.sourceInventoryId,
        targetInventoryId: value.targetInventoryId, quantity: value.quantity,
        ...(notes !== undefined ? { notes } : {}),
        ...(sourceBatchId !== undefined ? { sourceBatchId } : {})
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

  toggleSelection(selection: Set<string>, id: string, checked: boolean): void {
    if (checked) selection.add(id); else selection.delete(id);
  }

  selectOne(selection: Set<string>, id: string, event: Event): void {
    if (event.target instanceof HTMLInputElement) this.toggleSelection(selection, id, event.target.checked);
  }

  selectAll(selection: Set<string>, ids: string[], event: Event): void {
    if (event.target instanceof HTMLInputElement) this.toggleAll(selection, ids, event.target.checked);
  }

  get visiblePurchaseIds(): string[] { return this.filteredPurchases.map(item => item.id); }
  get visibleStockIds(): string[] { return this.filteredStock.map(item => item.id); }
  get visibleTransferIds(): string[] { return (this.transferHistory?.items ?? []).map(item => item.id); }
  get visibleInsightKeys(): string[] { return this.filteredInsights.map(item => this.insightKey(item)); }

  toggleAll(selection: Set<string>, ids: string[], checked: boolean): void {
    ids.forEach(id => this.toggleSelection(selection, id, checked));
  }

  allSelected(selection: Set<string>, ids: string[]): boolean {
    return ids.length > 0 && ids.every(id => selection.has(id));
  }

  private retainSelection(selection: Set<string>, ids: string[]): void {
    for (const id of selection) if (!ids.includes(id)) selection.delete(id);
  }

  insightKey(item: HyperpurePriceInsight): string {
    return JSON.stringify([item.inventoryId, item.stockDestination, item.unit]);
  }

  startBulkDelete(): void {
    if (!this.outletId || this.deletingId || this.bulkDeleteBusy || this.bulkDeletionUncertain || this.historyLoading) return;
    const items = (this.history?.items ?? []).filter(item => this.selectedPurchaseIds.has(item.id));
    if (!items.length) return;
    if (!window.confirm(`Delete ${items.length} selected challan(s)? Untouched Hyperpure stock will be reversed. Ineligible challans will be reported individually.`)) return;
    this.bulkDeleteResults = items.map(item => ({ id: item.id, name: item.document.orderNumber, status: 'not attempted', message: '' }));
    this.bulkDeleteBusy = true;
    this.historyError = '';
    this.runBulkDelete(items, 0, this.outletId, this.generation);
  }

  private runBulkDelete(items: HyperpureHistoryItem[], index: number, outlet: string, generation: number): void {
    if (generation !== this.generation) return;
    if (index >= items.length) {
      this.bulkDeleteBusy = false;
      this.bulkDeletionUncertain = true;
      this.loadHistory(this.history?.page ?? 1);
      this.loadStock();
      if (this.insights !== null) this.loadInsights();
      return;
    }
    const item = items[index];
    const result = this.bulkDeleteResults[index];
    if (item.stockDestination !== 'hyperpure') {
      result.status = 'failed';
      result.message = 'Earlier main inventory imports cannot be deleted here.';
      this.runBulkDelete(items, index + 1, outlet, generation);
      return;
    }
    this.api.delete(outlet, item.id, item.confirmation.confirmedAt)
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: () => {
          result.status = 'completed';
          result.message = 'Deleted; stock reversed.';
          this.selectedPurchaseIds.delete(item.id);
          if (this.purchase?.id === item.id) this.purchase = null;
          this.runBulkDelete(items, index + 1, outlet, generation);
        },
        error: error => {
          const definitive = error instanceof HttpErrorResponse && [400, 401, 403, 404, 409].includes(error.status);
          result.status = definitive ? 'failed' : 'unknown';
          result.message = this.errorMessage(error, definitive ? 'Deletion was rejected.' : 'Outcome unknown. Check purchase history before retrying.');
          if (definitive) {
            this.runBulkDelete(items, index + 1, outlet, generation);
          } else {
            this.bulkDeleteBusy = false;
            this.historyError = 'Bulk deletion stopped because an outcome is unknown. Remaining challans were not attempted. Refresh and verify before retrying.';
            this.loadStock();
            if (this.insights !== null) this.loadInsights();
          }
        }
      });
  }

  prepareBulkTransfers(): void {
    if (this.bulkTransferBusy || this.transferBusy || this.pendingTransfer || this.recoveryBlocked) return;
    this.buildBulkTransferReview((this.stock?.items ?? []).filter(item => this.selectedStockIds.has(item.id)));
  }

  prepareMatchedTransfers(): void {
    if (!this.outletId || this.bulkTransferBusy || this.transferBusy || this.pendingTransfer ||
        this.recoveryBlocked || this.matchBusy || this.mergeBusy || this.pendingMerge) return;
    this.stockRequest?.unsubscribe();
    this.matchesRequest?.unsubscribe();
    this.stockLoading = false;
    this.matchesLoading = false;
    this.bulkTransferBusy = true;
    this.bulkTransferPreparing = true;
    this.bulkTransferRows = [];
    this.bulkTransferSummary = '';
    this.transferError = '';
    this.transferSuccess = '';
    this.activeTab = 'transfers';
    forkJoin({ stock: this.api.stock(this.outletId), matches: this.api.mainMatches(this.outletId) })
      .pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
        next: ({ stock, matches }) => {
          this.stock = stock;
          this.stockError = '';
          this.matchError = '';
          this.matchSuccess = '';
          this.mainMatches = matches.items;
          this.matchTargets = Object.fromEntries(matches.items.map(item => [item.sourceId, item.approvedTargetId || '']));
          this.retainSelection(this.selectedStockIds, stock.items.map(item => item.id));
          this.bulkTransferBusy = false;
          this.bulkTransferPreparing = false;
          const available = stock.items.filter(item => item.currentStock > 0);
          const matched = available.filter(item => this.approvedMatchTarget(item));
          this.buildBulkTransferReview(matched, true);
          const excluded = available.length - matched.length;
          this.bulkTransferSummary = `${matched.length} approved matched item(s) prepared with full available quantities. ${excluded} available item(s) excluded because they have no valid approved match. Search and selection filters do not limit this action.`;
          if (!matched.length) this.transferError = 'No available items have a valid approved main inventory match. Review and approve matches in Hyperpure Inventory first. No transfers were sent.';
        },
        error: error => {
          this.bulkTransferBusy = false;
          this.bulkTransferPreparing = false;
          this.transferError = this.errorMessage(error, 'Unable to refresh stock and approved matches. No transfer review was prepared and no stock was moved.');
        }
      });
  }

  private buildBulkTransferReview(items: HyperpureStockItem[], fullQuantity = false): void {
    this.bulkTransferSummary = '';
    this.bulkTransferRows = items.map(item => ({
      id: item.id, name: item.name, source: item, targetId: this.approvedMatchTarget(item),
      quantity: fullQuantity ? item.currentStock : null, status: 'not attempted', message: ''
    }));
    if (!this.bulkTransferRows.length) return;
    this.activeTab = 'transfers';
    this.transferError = '';
    this.transferSuccess = '';
    if (!this.transferHistory && !this.transferHistoryLoading) this.loadTransferHistory();
  }

  startBulkTransfer(): void {
    if (!this.outletId || this.transferBusy || this.bulkTransferBusy || this.pendingTransfer || this.recoveryBlocked || !this.bulkTransferRows.length) return;
    const remaining = this.bulkTransferRows.filter(row => row.status !== 'completed' && row.status !== 'unknown');
    if (!remaining.length) return;
    if (!window.confirm(`Transfer valid rows from ${remaining.length} selected item(s) to main inventory? Invalid rows will be skipped and reported. Each transfer is committed separately.`)) return;
    this.bulkTransferBusy = true;
    this.transferError = '';
    this.transferSuccess = '';
    remaining.forEach(row => { row.status = 'not attempted'; row.message = ''; });
    this.runBulkTransfer(0, this.outletId, this.generation);
  }

  private runBulkTransfer(index: number, outlet: string, generation: number): void {
    if (generation !== this.generation) return;
    if (index >= this.bulkTransferRows.length) {
      this.bulkTransferBusy = false;
      this.loadStock();
      if (this.transferHistory !== null) this.loadTransferHistory();
      return;
    }
    const row = this.bulkTransferRows[index];
    if (row.status !== 'not attempted') {
      this.runBulkTransfer(index + 1, outlet, generation);
      return;
    }
    const current = this.stock?.items.find(item => item.id === row.id);
    const target = this.compatibleTargets(row.source).find(item => item.id === row.targetId);
    if (!current || !target || current.unit !== row.source.unit || row.quantity === null || !Number.isFinite(row.quantity) || row.quantity <= 0 ||
        row.quantity > current.currentStock || row.quantity > 1_000_000_000) {
      row.status = 'failed';
      row.message = 'Choose a compatible target and a positive quantity within available stock.';
      this.runBulkTransfer(index + 1, outlet, generation);
      return;
    }
    const request: HyperpureTransferRequest = {
      idempotencyKey: crypto.randomUUID(), sourceInventoryId: row.id, targetInventoryId: row.targetId, quantity: row.quantity
    };
    try {
      sessionStorage.setItem(this.transferStorageKey(outlet), JSON.stringify(request));
    } catch {
      this.bulkTransferBusy = false;
      row.status = 'failed';
      row.message = 'Cannot save recovery information. This and remaining transfers were not sent.';
      return;
    }
    this.pendingTransfer = request;
    this.api.transfer(outlet, request).pipe(takeUntil(this.outletChange$), takeUntil(this.destroy$)).subscribe({
      next: () => {
        if (!this.clearPendingTransfer()) { row.status = 'unknown'; row.message = this.transferError; this.bulkTransferBusy = false; return; }
        row.status = 'completed';
        row.message = 'Transferred.';
        this.selectedStockIds.delete(row.id);
        this.runBulkTransfer(index + 1, outlet, generation);
      },
      error: error => {
        const message = this.errorMessage(error, 'Transfer failed.');
        const definitive = error instanceof HttpErrorResponse &&
          ([400, 401, 403, 404].includes(error.status) ||
            (error.status === 409 && !/transfer key/i.test(message)));
        if (definitive && this.clearPendingTransfer()) {
          row.status = 'failed';
          row.message = message;
          this.runBulkTransfer(index + 1, outlet, generation);
        } else {
          row.status = 'unknown';
          row.message = `${message} Check transfer status before retrying.`;
          this.transferError = 'Bulk transfer stopped. Remaining items were not attempted. Check the pending transfer status before continuing.';
          this.bulkTransferBusy = false;
          this.loadStock();
          if (this.transferHistory !== null) this.loadTransferHistory();
        }
      }
    });
  }

  exportSelected(kind: 'purchases' | 'stock' | 'transfers' | 'insights'): void {
    let headers: string[];
    let rows: (string | number)[][];
    if (kind === 'purchases') {
      headers = ['Order', 'Document date', 'File', 'Items', 'Received total', 'Stock destination'];
      rows = (this.history?.items ?? []).filter(item => this.selectedPurchaseIds.has(item.id)).map(item =>
        [item.document.orderNumber, item.document.invoiceDate, item.fileName, item.document.lines.length, item.confirmation.receivedTotal, item.stockDestination]);
    } else if (kind === 'stock') {
      headers = ['Item', 'Unit', 'Available', 'Average cost including tax', 'Stock value'];
      rows = (this.stock?.items ?? []).filter(item => this.selectedStockIds.has(item.id)).map(item =>
        [item.name, item.unit, item.currentStock, item.costPerUnit, item.totalValue]);
    } else if (kind === 'transfers') {
      headers = ['Source', 'Destination', 'Quantity', 'Unit', 'Total cost', 'Date', 'Performed by'];
      rows = (this.transferHistory?.items ?? []).filter(item => this.selectedTransferIds.has(item.id)).map(item =>
        [this.stockName(item.sourceInventoryId), this.targetName(item.targetInventoryId), item.quantity, item.unit, item.totalCost, item.createdAt, item.performedBy]);
    } else {
      headers = ['Item', 'Stock destination', 'Unit', 'Previous cost', 'Previous date', 'Latest cost', 'Latest date', 'Latest order'];
      rows = (this.insights ?? []).filter(item => this.selectedInsightKeys.has(this.insightKey(item))).map(item =>
        [item.name, item.stockDestination, item.unit, item.previousCost ?? '', item.previousDate ?? '', item.latestCost, item.latestDate, item.latestOrderNumber]);
    }
    if (!rows.length) return;
    const safeRows = rows.map(row => row.map(value => {
      if (typeof value !== 'string') return value;
      const safe = /^[\s\u0000-\u001f]*[=+\-@]/.test(value) || /^[\t\r\n]/.test(value) ? `'${value}` : value;
      return safe.replace(/"/g, '""');
    }));
    try {
      downloadFile('\ufeff' + toCsv(headers, safeRows), `hyperpure-${kind}.csv`, 'text/csv;charset=utf-8;');
    } catch {
      this.error = 'Could not export the selected records. Check browser download permissions and try again.';
    }
  }

  private installPurchase(purchase: HyperpurePurchase): void {
    this.purchase = purchase;
    this.expandedHistoryId = null;
    this.selectedHistoryId = null;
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
