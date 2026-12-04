import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { ReplaySubject, Subject, of, throwError } from 'rxjs';
import { Outlet } from '../../models/outlet.model';
import { OutletService } from '../../services/outlet.service';
import { HyperpurePurchase, HyperpurePurchaseService, HyperpureStock } from '../../services/hyperpure-purchase.service';
import { HyperpurePurchaseParserComponent } from './hyperpure-purchase-parser.component';

describe('HyperpurePurchaseParserComponent', () => {
  let fixture: ComponentFixture<HyperpurePurchaseParserComponent>;
  let outlets: ReplaySubject<Outlet | null>;
  let api: jasmine.SpyObj<HyperpurePurchaseService>;

  const outlet: Outlet = {
    id: 'one', outletCode: 'ONE', outletName: 'First', address: '', city: '', state: '', isActive: true,
    settings: { openingTime: '', closingTime: '', acceptsOnlineOrders: true, acceptsDineIn: true,
      acceptsTakeaway: true, acceptsCounterSales: true, taxPercentage: 0 }
  };
  const purchase: HyperpurePurchase = {
    id: 'preview', outletId: 'one', status: 'preview', fileName: 'purchase.pdf', confirmation: null,
    inventoryOptions: [{ id: 'item', name: 'Flour', unit: 'kg' }],
    stockDestination: 'hyperpure',
    approval: { canApprove: true, reviewReasons: [], proposedItems: [],
      lines: [{ lineNumber: 1, inventoryId: 'item', inventoryUnit: 'kg', inventoryUnitsPerInvoiceUnit: 0.5,
        inventoryQuantity: 2, costPerInventoryUnit: 52.5, requiresReview: false, reason: null }] },
    document: {
      orderNumber: 'ORDER-1', invoiceDate: '01/12/2026', supplierGstin: 'GST', pageCount: 1,
      taxableAmount: 100, totalTaxAmount: 5, payableAmount: 105, cgstAmount: 2.5, sgstAmount: 2.5,
      canConfirm: true, warnings: [{ code: 'REVIEW', message: 'Review quantities' }],
      lines: [{ lineNumber: 1, description: 'Flour 500 g', hsn: '1001', invoiceQuantity: 4, invoiceUnit: 'pack',
        unitPrice: 25, preTaxTotal: 100, discount: 0, taxableAmount: 100, taxAmount: 5, totalAmount: 105 }]
    }
  };
  const stock: HyperpureStock = {
    items: [{ id: 'source', name: 'Flour', unit: 'kg', currentStock: 5, costPerUnit: 100,
      totalValue: 500, batches: [] }],
    mainInventoryOptions: [{ id: 'target', name: 'Flour', unit: 'kg' }, { id: 'pieces', name: 'Flour pack', unit: 'pc' }]
  };

  beforeEach(async () => {
    outlets = new ReplaySubject<Outlet | null>(1);
    outlets.next(outlet);
    sessionStorage.removeItem('hyperpure.pendingTransfer.one');
    sessionStorage.removeItem('hyperpure.pendingTransfer.two');
    sessionStorage.removeItem('hyperpure.pendingPurchase.one');
    sessionStorage.removeItem('hyperpure.pendingPurchase.two');
    api = jasmine.createSpyObj<HyperpurePurchaseService>('HyperpurePurchaseService',
      ['preview', 'get', 'confirm', 'history', 'delete', 'stock', 'transfer', 'transferStatus']);
    api.preview.and.returnValue(of(purchase));
    api.history.and.returnValue(of({ items: [], total: 0, page: 1, pageSize: 20 }));
    api.stock.and.returnValue(of(stock));
    await TestBed.configureTestingModule({
      imports: [HyperpurePurchaseParserComponent],
      providers: [
        { provide: OutletService, useValue: { selectedOutlet$: outlets } },
        { provide: HyperpurePurchaseService, useValue: api }
      ]
    }).compileComponents();
    fixture = TestBed.createComponent(HyperpurePurchaseParserComponent);
    fixture.detectChanges();
  });

  afterEach(() => {
    sessionStorage.removeItem('hyperpure.pendingTransfer.one');
    sessionStorage.removeItem('hyperpure.pendingTransfer.two');
    sessionStorage.removeItem('hyperpure.pendingPurchase.one');
    sessionStorage.removeItem('hyperpure.pendingPurchase.two');
  });

  it('clears a selected document when the outlet changes', () => {
    fixture.componentInstance.file = new File(['pdf'], 'purchase.pdf', { type: 'application/pdf' });
    outlets.next({ ...outlet, id: 'two' });
    expect(fixture.componentInstance.outletId).toBe('two');
    expect(fixture.componentInstance.file).toBeNull();
  });

  it('switches between purchases and separate Hyperpure stock without discarding the selected document', () => {
    const component = fixture.componentInstance;
    component.file = new File(['pdf'], 'purchase.pdf', { type: 'application/pdf' });
    const buttons = Array.from(fixture.nativeElement.querySelectorAll('.tab') as NodeListOf<HTMLButtonElement>);
    buttons[1].click();
    fixture.detectChanges();
    expect(component.activeTab).toBe('stock');
    expect(component.file?.name).toBe('purchase.pdf');
    buttons[0].click();
    fixture.detectChanges();
    expect(component.activeTab).toBe('purchases');
    expect(component.file?.name).toBe('purchase.pdf');
  });

  it('records an automatically matched purchase with one approval', async () => {
    const component = fixture.componentInstance;
    api.preview.and.returnValue(of({ ...purchase, approval: {
      ...purchase.approval!, canApprove: false, reviewReasons: ['Review quantities']
    } }));
    component.file = new File(['pdf'], 'purchase.pdf', { type: 'application/pdf' });
    await component.previewPurchase();
    api.confirm.and.returnValue(of({
      ...purchase, status: 'confirmed',
      confirmation: { confirmedBy: 'admin', confirmedAt: '2026-12-01T00:00:00Z', receivedTotal: 105, lines: [] }
    }));
    component.confirm();
    expect(api.confirm).toHaveBeenCalledOnceWith('one', 'preview', {
      acknowledgedWarningCodes: ['REVIEW'], lines: []
    });

    expect(component.purchase?.status).toBe('confirmed');
    expect(api.history).toHaveBeenCalledTimes(2);
  });

  it('holds a purchase until an uncertain unit is resolved', async () => {
    const component = fixture.componentInstance;
    api.preview.and.returnValue(of({ ...purchase, approval: {
      ...purchase.approval!, canApprove: false,
      reviewReasons: ['Line 1: Unclear size', 'Review quantities'],
      lines: [{ ...purchase.approval!.lines[0], inventoryId: 'new', inventoryUnit: 'pc',
        inventoryUnitsPerInvoiceUnit: 1, requiresReview: true, reason: 'Unclear size' }]
    } }));
    component.file = new File(['pdf'], 'purchase.pdf', { type: 'application/pdf' });
    await component.previewPurchase();
    component.confirm();
    expect(component.error).toContain('resolve the item unit');
    expect(api.confirm).not.toHaveBeenCalled();
    component.rows[0].inventoryUnit = 'kg';
    component.rows[0].conversion = 0.5;
    api.confirm.and.returnValue(of({ ...purchase, status: 'confirmed' }));
    component.confirm();
    expect(api.confirm.calls.mostRecent().args[2]).toEqual({
      acknowledgedWarningCodes: ['REVIEW'],
      lines: [{ lineNumber: 1, inventoryId: null, inventoryUnit: 'kg', receivedInvoiceQuantity: 4,
        inventoryUnitsPerInvoiceUnit: 0.5, quantityVerified: true, conversionVerified: true, expiryDate: null, notes: null }]
    });
  });

  it('locks uncertain confirmations and only retries the same review after checking status', async () => {
    const component = fixture.componentInstance;
    component.file = new File(['pdf'], 'purchase.pdf', { type: 'application/pdf' });
    await component.previewPurchase();
    api.confirm.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.confirm();
    const firstReview = api.confirm.calls.mostRecent().args[2];
    component.confirm();
    expect(api.confirm).toHaveBeenCalledTimes(1);
    api.get.and.returnValue(of(purchase));
    component.checkStatus();
    component.rows[0].conversion = 1;
    component.confirm();
    expect(api.confirm).toHaveBeenCalledTimes(2);
    expect(api.confirm.calls.mostRecent().args[2]).toEqual(firstReview);
  });

  it('restores an uncertain purchase after reload and keeps its original approval', async () => {
    const component = fixture.componentInstance;
    component.file = new File(['pdf'], 'purchase.pdf', { type: 'application/pdf' });
    await component.previewPurchase();
    api.confirm.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.confirm();
    const originalReview = api.confirm.calls.mostRecent().args[2];
    api.get.and.returnValue(of(purchase));
    fixture.destroy();
    fixture = TestBed.createComponent(HyperpurePurchaseParserComponent);
    fixture.detectChanges();
    expect(fixture.componentInstance.pendingReview).toEqual(originalReview);
    fixture.componentInstance.confirm();
    expect(api.confirm).toHaveBeenCalledTimes(1);
    fixture.componentInstance.checkStatus();
    fixture.componentInstance.confirm();
    expect(api.confirm.calls.mostRecent().args[2]).toEqual(originalReview);
  });

  it('discards a late preview when the selected outlet changes', async () => {
    const component = fixture.componentInstance;
    const pending = new Subject<HyperpurePurchase>();
    api.preview.and.returnValue(pending);
    component.file = new File(['pdf'], 'purchase.pdf', { type: 'application/pdf' });
    await component.previewPurchase();
    outlets.next({ ...outlet, id: 'two' });
    pending.next(purchase);
    expect(component.purchase).toBeNull();
    expect(component.outletId).toBe('two');
  });

  it('deletes a confirmed challan after confirmation and refreshes stock and history', () => {
    const item = { id: 'preview', fileName: 'purchase.pdf', document: purchase.document,
      confirmation: { confirmedBy: 'admin', confirmedAt: '2026-12-01T00:00:00Z', receivedTotal: 105, lines: [] },
      stockDestination: 'hyperpure' as const };
    spyOn(window, 'confirm').and.returnValue(true);
    api.delete.and.returnValue(of(void 0));
    fixture.componentInstance.deletePurchase(item);
    expect(api.delete).toHaveBeenCalledOnceWith('one', 'preview', item.confirmation.confirmedAt);
    expect(api.stock).toHaveBeenCalledTimes(2);
    expect(api.history).toHaveBeenCalledTimes(2);
    expect(fixture.componentInstance.success).toContain('stock reversed');
  });

  it('surfaces a deletion conflict without claiming stock was reversed', () => {
    const item = { id: 'preview', fileName: 'purchase.pdf', document: purchase.document,
      confirmation: { confirmedBy: 'admin', confirmedAt: '2026-12-01T00:00:00Z', receivedTotal: 105, lines: [] },
      stockDestination: 'hyperpure' as const };
    spyOn(window, 'confirm').and.returnValue(true);
    api.delete.and.returnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { error: 'Stock has been used' } })));
    fixture.componentInstance.deletePurchase(item);
    expect(fixture.componentInstance.historyError).toContain('Stock has been used');
    expect(fixture.componentInstance.success).not.toContain('stock reversed');
  });

  it('only offers matching units and saves the transfer key before sending', () => {
    const component = fixture.componentInstance;
    component.chooseTransfer(stock.items[0]);
    expect(component.compatibleTargets(stock.items[0]).map(item => item.id)).toEqual(['target']);
    component.transferTarget = 'target';
    component.transferQuantity = 2;
    api.transfer.and.callFake((_, request) => {
      expect(JSON.parse(sessionStorage.getItem('hyperpure.pendingTransfer.one')!)).toEqual(request);
      return throwError(() => new HttpErrorResponse({ status: 0 }));
    });
    component.transfer();
    expect(component.pendingTransfer?.quantity).toBe(2);
    expect(component.transferRetryAllowed).toBeFalse();
  });

  it('restores an uncertain transfer after reload and retries the identical request only after status check', () => {
    const component = fixture.componentInstance;
    component.chooseTransfer(stock.items[0]);
    component.transferTarget = 'target';
    component.transferQuantity = 2;
    api.transfer.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.transfer();
    const request = api.transfer.calls.mostRecent().args[1];
    fixture.destroy();
    fixture = TestBed.createComponent(HyperpurePurchaseParserComponent);
    fixture.detectChanges();
    expect(fixture.componentInstance.pendingTransfer).toEqual(request);
    fixture.componentInstance.transfer();
    expect(api.transfer).toHaveBeenCalledTimes(1);
    api.transferStatus.and.returnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    fixture.componentInstance.checkTransferStatus();
    fixture.componentInstance.transfer();
    expect(api.transfer).toHaveBeenCalledTimes(2);
    expect(api.transfer.calls.mostRecent().args[1]).toEqual(request);
  });
});
