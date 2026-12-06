import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

export interface HyperpureWarning { code: string; message: string; }
export interface HyperpureMergeCandidate { id: string; name: string; unit: string; currentStock: number; totalValue: number; }
export interface HyperpureMergeSuggestion { canonicalName: string; reason: string; items: HyperpureMergeCandidate[]; }
export interface HyperpureMergeRequest { idempotencyKey: string; targetId: string; sourceIds: string[]; canonicalName: string; }
export interface HyperpureMergeAudit { id: string; outletId: string; request: HyperpureMergeRequest; }
export interface HyperpureDocumentLine {
  lineNumber: number;
  description: string;
  hsn: string;
  invoiceQuantity: number;
  invoiceUnit: string;
  unitPrice: number;
  preTaxTotal: number;
  discount: number;
  taxableAmount: number;
  taxAmount: number;
  totalAmount: number;
}
export interface HyperpureDocument {
  orderNumber: string;
  invoiceDate: string;
  supplierGstin: string;
  pageCount: number;
  taxableAmount: number;
  totalTaxAmount: number;
  payableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  lines: HyperpureDocumentLine[];
  warnings: HyperpureWarning[];
  canConfirm: boolean;
}
export interface HyperpureInventoryOption { id: string; name: string; unit: string; }
export interface HyperpureReceiptLine {
  lineNumber: number;
  inventoryId: string | null;
  inventoryUnit: string | null;
  receivedInvoiceQuantity: number;
  inventoryUnitsPerInvoiceUnit: number;
  quantityVerified: boolean;
  conversionVerified: boolean;
  expiryDate: string | null;
  notes: string | null;
}
export interface HyperpureReceivedLine {
  lineNumber: number;
  inventoryId: string | null;
  inventoryUnit: string | null;
  receivedInvoiceQuantity: number;
  inventoryUnitsPerInvoiceUnit: number;
  inventoryQuantity: number;
  receivedCost: number;
  costPerInventoryUnit: number;
  expiryDate: string | null;
  notes: string | null;
}
export interface HyperpureConfirmation {
  confirmedBy: string;
  confirmedAt: string;
  receivedTotal: number;
  lines: HyperpureReceivedLine[];
}
export interface HyperpureApprovalLine {
  lineNumber: number;
  inventoryId: string | null;
  inventoryUnit: string | null;
  inventoryUnitsPerInvoiceUnit: number;
  inventoryQuantity: number;
  costPerInventoryUnit: number;
  requiresReview: boolean;
  reason: string | null;
}
export interface HyperpureApproval {
  canApprove: boolean;
  lines: HyperpureApprovalLine[];
  proposedItems: HyperpureInventoryOption[];
  reviewReasons: string[];
}
export interface HyperpurePurchase {
  id: string;
  outletId: string;
  status: string;
  fileName: string;
  document: HyperpureDocument;
  inventoryOptions: HyperpureInventoryOption[];
  confirmation: HyperpureConfirmation | null;
  stockDestination?: 'hyperpure' | 'main';
  approval?: HyperpureApproval | null;
}
export interface HyperpureStockBatch {
  id: string;
  batchNumber: string | null;
  remainingQuantity: number;
  costPerUnit: number;
  expiryDate: string | null;
  initialQuantity: number;
  receivedDate: string;
  referenceNumber: string | null;
}
export interface HyperpureStockItem {
  id: string;
  name: string;
  unit: string;
  currentStock: number;
  costPerUnit: number;
  totalValue: number;
  batches: HyperpureStockBatch[];
}
export interface HyperpureStock {
  items: HyperpureStockItem[];
  mainInventoryOptions: HyperpureInventoryOption[];
}
export interface HyperpureMainMatchItem {
  sourceId: string;
  name: string;
  unit: string;
  approvedTargetId: string | null;
  candidates: { targetId: string; name: string; reason: string }[];
}
export interface HyperpureItemProposal {
  sourceId: string;
  sourceName: string;
  unit: string;
  name: string;
  category: string;
  supplier: string;
  reason: string;
}
export interface HyperpureItemCreationRequest {
  idempotencyKey: string;
  items: HyperpureItemProposal[];
}
export interface HyperpureItemCreation {
  id: string;
  items: { sourceId: string; targetId: string; name: string; category: string; supplier: string; created: boolean }[];
}
export interface HyperpureTransferRequest {
  idempotencyKey: string;
  sourceInventoryId: string;
  targetInventoryId: string;
  quantity: number;
  notes?: string;
  sourceBatchId?: string;
}
export interface HyperpureTransfer {
  id: string;
  idempotencyKey: string;
  outletId: string;
  sourceInventoryId: string;
  targetInventoryId: string;
  quantity: number;
  unit: string;
  totalCost: number;
  performedBy: string;
  createdAt: string;
  lines: { sourceBatchId: string; targetBatchId: string; quantity: number; costPerUnit: number; totalCost: number }[];
}
export interface HyperpureTransferHistory {
  items: HyperpureTransfer[];
  total: number;
  page: number;
  pageSize: number;
}
export interface HyperpurePriceInsight {
  inventoryId: string;
  stockDestination: string;
  name: string;
  unit: string;
  latestDate: string;
  latestOrderNumber: string;
  latestCost: number;
  previousDate?: string | null;
  previousOrderNumber?: string | null;
  previousCost?: number | null;
}
export interface HyperpureHistoryItem {
  id: string;
  fileName: string;
  document: HyperpureDocument;
  confirmation: HyperpureConfirmation;
  stockDestination: 'hyperpure' | 'main';
}
export interface HyperpureHistory {
  items: HyperpureHistoryItem[];
  total: number;
  page: number;
  pageSize: number;
}
export interface HyperpureReview {
  acknowledgedWarningCodes?: string[];
  lines?: HyperpureReceiptLine[];
}

@Injectable({ providedIn: 'root' })
export class HyperpurePurchaseService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiUrl}/inventory/hyperpure`;

  mergeSuggestions(outletId: string): Observable<{ suggestions: HyperpureMergeSuggestion[] }> {
    return this.http.get<{ suggestions: HyperpureMergeSuggestion[] }>(`${this.url}/merge-suggestions`, this.options(outletId));
  }

  merge(outletId: string, request: HyperpureMergeRequest): Observable<HyperpureMergeAudit> {
    return this.http.post<HyperpureMergeAudit>(`${this.url}/merges`, request, this.options(outletId));
  }

  mergeStatus(outletId: string, key: string): Observable<HyperpureMergeAudit> {
    return this.http.get<HyperpureMergeAudit>(`${this.url}/merges/${encodeURIComponent(key)}`, this.options(outletId));
  }

  preview(outletId: string, fileName: string, pdfBase64: string, documentType: 'challan' | 'invoice' = 'challan'): Observable<HyperpurePurchase> {
    return this.http.post<HyperpurePurchase>(`${this.url}/preview`, { fileName, pdfBase64, documentType }, this.options(outletId));
  }

  get(outletId: string, id: string): Observable<HyperpurePurchase> {
    return this.http.get<HyperpurePurchase>(`${this.url}/imports/${encodeURIComponent(id)}`, this.options(outletId));
  }

  confirm(outletId: string, id: string, review: HyperpureReview | Record<string, never>): Observable<HyperpurePurchase> {
    return this.http.post<HyperpurePurchase>(`${this.url}/imports/${encodeURIComponent(id)}/confirm`, review, this.options(outletId));
  }

  history(outletId: string, page: number): Observable<HyperpureHistory> {
    return this.http.get<HyperpureHistory>(`${this.url}/imports?page=${page}&pageSize=20`, this.options(outletId));
  }

  delete(outletId: string, id: string, confirmedAt: string): Observable<void> {
    return this.http.delete<void>(`${this.url}/imports/${encodeURIComponent(id)}?confirmedAt=${encodeURIComponent(confirmedAt)}`, this.options(outletId));
  }

  stock(outletId: string): Observable<HyperpureStock> {
    return this.http.get<HyperpureStock>(`${this.url}/stock`, this.options(outletId));
  }

  mainMatches(outletId: string): Observable<{ items: HyperpureMainMatchItem[] }> {
    return this.http.get<{ items: HyperpureMainMatchItem[] }>(`${this.url}/main-matches`, this.options(outletId));
  }

  itemProposals(outletId: string, sourceIds: string[]): Observable<{ items: HyperpureItemProposal[] }> {
    return this.http.post<{ items: HyperpureItemProposal[] }>(`${this.url}/item-proposals`, { sourceIds }, this.options(outletId));
  }

  createItems(outletId: string, request: HyperpureItemCreationRequest): Observable<HyperpureItemCreation> {
    return this.http.post<HyperpureItemCreation>(`${this.url}/item-creations`, request, this.options(outletId));
  }

  itemCreationStatus(outletId: string, key: string): Observable<HyperpureItemCreation> {
    return this.http.get<HyperpureItemCreation>(`${this.url}/item-creations/${encodeURIComponent(key)}`, this.options(outletId));
  }

  saveMainMatch(outletId: string, sourceId: string, targetId: string): Observable<void> {
    return this.http.put<void>(`${this.url}/main-matches/${encodeURIComponent(sourceId)}`, { targetId }, this.options(outletId));
  }

  clearMainMatch(outletId: string, sourceId: string): Observable<void> {
    return this.http.delete<void>(`${this.url}/main-matches/${encodeURIComponent(sourceId)}`, this.options(outletId));
  }

  transfer(outletId: string, request: HyperpureTransferRequest): Observable<HyperpureTransfer> {
    return this.http.post<HyperpureTransfer>(`${this.url}/transfers`, request, this.options(outletId));
  }

  transferStatus(outletId: string, idempotencyKey: string): Observable<HyperpureTransfer> {
    return this.http.get<HyperpureTransfer>(`${this.url}/transfers/${encodeURIComponent(idempotencyKey)}`, this.options(outletId));
  }

  transferHistory(outletId: string, page: number): Observable<HyperpureTransferHistory> {
    return this.http.get<HyperpureTransferHistory>(`${this.url}/transfers?page=${page}&pageSize=20`, this.options(outletId));
  }

  priceInsights(outletId: string): Observable<{ items: HyperpurePriceInsight[] }> {
    return this.http.get<{ items: HyperpurePriceInsight[] }>(`${this.url}/price-insights`, this.options(outletId));
  }

  private options(outletId: string): { headers: HttpHeaders } {
    return { headers: new HttpHeaders({ 'X-Outlet-Id': outletId }) };
  }
}
