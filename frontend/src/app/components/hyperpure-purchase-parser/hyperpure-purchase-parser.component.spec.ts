import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { ReplaySubject, Subject, of, throwError } from 'rxjs';
import { Outlet } from '../../models/outlet.model';
import { OutletService } from '../../services/outlet.service';
import { HyperpurePurchase, HyperpurePurchaseService, HyperpureStock, HyperpureTransfer, HyperpureItemProposal } from '../../services/hyperpure-purchase.service';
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
  const transferReceipt: HyperpureTransfer = {
    id: 'receipt', idempotencyKey: 'key', outletId: 'one', sourceInventoryId: 'source',
    targetInventoryId: 'target', quantity: 1, unit: 'kg', totalCost: 100,
    performedBy: 'admin', createdAt: '2026-12-01T00:00:00Z', lines: []
  };
  const lotStock: HyperpureStock = {
    ...stock, items: [{ ...stock.items[0], currentStock: 2, totalValue: 200, batches: [
      { id: 'older', batchNumber: 'ORDER-1/1', referenceNumber: 'ORDER-1', initialQuantity: 5,
        remainingQuantity: 2, costPerUnit: 100, receivedDate: '2026-12-02', expiryDate: null },
      { id: 'newer', batchNumber: 'ORDER-2/1', referenceNumber: 'ORDER-2', initialQuantity: 3,
        remainingQuantity: 0, costPerUnit: 120, receivedDate: '2026-12-05', expiryDate: '2027-01-05T00:00:00Z' }
    ] }]
  };

  beforeEach(async () => {
    outlets = new ReplaySubject<Outlet | null>(1);
    outlets.next(outlet);
    sessionStorage.removeItem('hyperpure.pendingTransfer.one');
    sessionStorage.removeItem('hyperpure.pendingTransfer.two');
    sessionStorage.removeItem('hyperpure.pendingPurchase.one');
    sessionStorage.removeItem('hyperpure.pendingPurchase.two');
    sessionStorage.removeItem('hyperpure.pendingItemCreation.one');
    sessionStorage.removeItem('hyperpure.pendingItemCreation.two');
    api = jasmine.createSpyObj<HyperpurePurchaseService>('HyperpurePurchaseService',
      ['preview', 'get', 'confirm', 'history', 'delete', 'stock', 'transfer', 'transferStatus', 'transferHistory', 'priceInsights', 'mergeSuggestions', 'merge', 'mergeStatus', 'mainMatches', 'saveMainMatch', 'clearMainMatch', 'itemProposals', 'createItems', 'itemCreationStatus']);
    api.preview.and.returnValue(of(purchase));
    api.history.and.returnValue(of({ items: [], total: 0, page: 1, pageSize: 20 }));
    api.stock.and.returnValue(of(stock));
    api.transferHistory.and.returnValue(of({ items: [], total: 0, page: 1, pageSize: 20 }));
    api.priceInsights.and.returnValue(of({ items: [] }));
    api.mainMatches.and.returnValue(of({ items: [{ sourceId: 'source', name: 'Flour', unit: 'kg',
      approvedTargetId: null, candidates: [{ targetId: 'target', name: 'Flour', reason: 'Exact name and stock unit match.' }] }] }));
    api.saveMainMatch.and.returnValue(of(undefined));
    api.clearMainMatch.and.returnValue(of(undefined));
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
    sessionStorage.removeItem('hyperpure.pendingItemCreation.one');
    sessionStorage.removeItem('hyperpure.pendingItemCreation.two');
    sessionStorage.removeItem('hyperpure.pendingMerge.one');
    sessionStorage.removeItem('hyperpure.pendingMerge.two');
    sessionStorage.removeItem('hyperpure.pendingTransfer.one');
    sessionStorage.removeItem('hyperpure.pendingTransfer.two');
    sessionStorage.removeItem('hyperpure.pendingPurchase.one');
    sessionStorage.removeItem('hyperpure.pendingPurchase.two');
  });

  const itemProposal: HyperpureItemProposal = { sourceId: 'source', sourceName: 'Golden Crown - Salad Oil, 500 ml',
    unit: 'litre', name: 'Salad Oil', category: 'Oil', supplier: 'Golden Crown', reason: 'Removed pack volume.' };

  it('previews AI names and requires edited-row approval before creating definitions without transferring', () => {
    const component = fixture.componentInstance;
    api.itemProposals.and.returnValue(of({ items: [{ ...itemProposal }] }));
    component.selectedStockIds.add('source');
    component.previewMainItems();
    expect(api.itemProposals).toHaveBeenCalledOnceWith('one', ['source']);
    expect(component.approvedItemIds.size).toBe(0);
    component.createMainItems();
    expect(api.createItems).not.toHaveBeenCalled();
    component.itemProposals[0].name = 'Reviewed Salad Oil';
    component.approvedItemIds.add('source');
    spyOn(window, 'confirm').and.returnValue(true);
    api.createItems.and.callFake((_, request) => {
      expect(request.items[0].name).toBe('Reviewed Salad Oil');
      expect(JSON.parse(sessionStorage.getItem('hyperpure.pendingItemCreation.one')!)).toEqual(request);
      return of({ id: 'creation', items: [{ sourceId: 'source', targetId: 'target', name: 'Reviewed Salad Oil',
        category: 'Oil', supplier: 'Golden Crown', created: true }] });
    });
    component.createMainItems();
    expect(api.createItems).toHaveBeenCalledTimes(1);
    expect(component.itemSuccess).toContain('1 main item(s) created');
    expect(component.pendingItemCreation).toBeNull();
    expect(api.transfer).not.toHaveBeenCalled();
  });

  it('restores uncertain item creation and retries the identical request only after status check', () => {
    const component = fixture.componentInstance;
    component.itemProposals = [{ ...itemProposal }];
    component.approvedItemIds.add('source');
    spyOn(window, 'confirm').and.returnValue(true);
    api.createItems.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.createMainItems();
    const saved = component.pendingItemCreation!;
    fixture.destroy();
    fixture = TestBed.createComponent(HyperpurePurchaseParserComponent);
    fixture.detectChanges();
    const restored = fixture.componentInstance;
    expect(restored.pendingItemCreation).toEqual(saved);
    restored.createMainItems();
    expect(api.createItems).toHaveBeenCalledTimes(1);
    api.itemCreationStatus.and.returnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    restored.checkItemCreationStatus();
    restored.createMainItems();
    expect(api.createItems.calls.mostRecent().args[1]).toEqual(saved);
    expect(api.createItems).toHaveBeenCalledTimes(2);
  });

  it('allows a fresh review after the server rejects changed source metadata', () => {
    const component = fixture.componentInstance;
    component.itemProposals = [{ ...itemProposal }];
    component.approvedItemIds.add('source');
    spyOn(window, 'confirm').and.returnValue(true);
    api.createItems.and.returnValue(throwError(() => new HttpErrorResponse({ status: 409,
      error: { error: 'A source name, unit or supplier changed. Refresh the AI preview.', code: 'ITEM_REVIEW_REQUIRED' } })));
    component.createMainItems();
    expect(component.pendingItemCreation).toBeNull();
    expect(sessionStorage.getItem('hyperpure.pendingItemCreation.one')).toBeNull();
    expect(component.itemError).toContain('Refresh the AI preview');
  });

  it('reports AI failures and discards late previews when the outlet changes', () => {
    const component = fixture.componentInstance;
    component.selectedStockIds.add('source');
    api.itemProposals.and.returnValue(throwError(() => new HttpErrorResponse({ status: 502, error: { error: 'AI response invalid' } })));
    component.previewMainItems();
    expect(component.itemError).toContain('AI response invalid');
    const pending = new Subject<{ items: HyperpureItemProposal[] }>();
    api.itemProposals.and.returnValue(pending);
    component.previewMainItems();
    outlets.next({ ...outlet, id: 'two' });
    pending.next({ items: [itemProposal] });
    expect(component.itemProposals).toEqual([]);
    expect(component.itemBusy).toBeNull();
    expect(api.createItems).not.toHaveBeenCalled();
  });

  it('requires explicit approval and preselects only remembered matches without transferring stock', () => {
    const component = fixture.componentInstance;
    component.activeTab = 'stock';
    component.loadMainMatches();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.match-review').textContent).toContain('Exact name and stock unit match.');
    expect(component.matchTargets['source']).toBe('');
    component.chooseTransfer(stock.items[0]);
    expect(component.transferTarget).toBe('');
    spyOn(window, 'confirm').and.returnValue(true);
    api.mainMatches.and.returnValue(of({ items: [{ sourceId: 'source', name: 'Flour', unit: 'kg', approvedTargetId: 'target', candidates: [] }] }));
    component.matchTargets['source'] = 'target';
    component.saveMainMatch(component.mainMatches![0]);
    expect(api.saveMainMatch).toHaveBeenCalledOnceWith('one', 'source', 'target');
    component.chooseTransfer(stock.items[0]);
    expect(component.transferTarget).toBe('target');
    expect(component.transferQuantity).toBeNull();
    component.selectedStockIds.add('source');
    component.prepareBulkTransfers();
    expect(component.bulkTransferRows[0].targetId).toBe('target');
    expect(component.bulkTransferRows[0].quantity).toBeNull();
    expect(api.transfer).not.toHaveBeenCalled();
  });

  it('forgets matches and reports uncertain saves without retaining an approved target', () => {
    const component = fixture.componentInstance;
    spyOn(window, 'confirm').and.returnValue(true);
    api.mainMatches.and.returnValue(of({ items: [{ sourceId: 'source', name: 'Flour', unit: 'kg', approvedTargetId: 'target', candidates: [] }] }));
    component.loadMainMatches();
    const match = component.mainMatches![0];
    api.mainMatches.and.returnValue(of({ items: [{ ...match, approvedTargetId: null }] }));
    component.saveMainMatch(match, true);
    expect(api.clearMainMatch).toHaveBeenCalledOnceWith('one', 'source');
    component.chooseTransfer(stock.items[0]);
    expect(component.transferTarget).toBe('');
    component.matchTargets['source'] = 'target';
    api.saveMainMatch.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.saveMainMatch(match);
    expect(component.matchError).toContain('Reload matches');
    expect(component.mainMatches).toBeNull();
    expect(api.transfer).not.toHaveBeenCalled();
  });

  it('rejects incompatible targets and discards late match responses after outlet changes', () => {
    const component = fixture.componentInstance;
    component.loadMainMatches();
    component.matchTargets['source'] = 'pieces';
    component.saveMainMatch(component.mainMatches![0]);
    expect(component.matchError).toContain('same stock unit');
    expect(api.saveMainMatch).not.toHaveBeenCalled();
    const response = new Subject<{ items: NonNullable<typeof component.mainMatches> }>();
    api.mainMatches.and.returnValue(response);
    component.loadMainMatches();
    outlets.next({ ...outlet, id: 'two' });
    response.next({ items: [{ sourceId: 'source', name: 'Flour', unit: 'kg', approvedTargetId: 'target', candidates: [] }] });
    expect(component.mainMatches).toBeNull();
    expect(component.matchTargets).toEqual({});
    expect(component.matchesLoading).toBeFalse();
  });

  it('expands stock-in delivery lots newest first with quantities, costs and purchase references', () => {
    const component = fixture.componentInstance;
    component.stock = lotStock;
    component.activeTab = 'stock';
    fixture.detectChanges();
    const toggle: HTMLButtonElement = fixture.nativeElement.querySelector('.lot-toggle');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(fixture.nativeElement.querySelector('.lot-details')).toBeNull();
    toggle.click();
    fixture.detectChanges();
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    const rows: NodeListOf<HTMLTableRowElement> = fixture.nativeElement.querySelectorAll('.lot-table tbody tr');
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain('05 Dec 2026');
    expect(rows[0].textContent).toContain('ORDER-2/1');
    expect(rows[0].textContent).toContain('ORDER-2');
    expect(rows[0].textContent).toContain('3 kg');
    expect(rows[0].textContent).toContain('0 kg');
    expect(rows[0].textContent).toContain('₹120.00');
    expect(rows[0].textContent).toContain('05 Jan 2027');
    expect(rows[0].textContent).toContain('Depleted');
    expect(rows[1].textContent).toContain('02 Dec 2026');
    expect(rows[1].textContent).toContain('2 kg');
    expect(rows[1].textContent).toContain('Not recorded');
    expect(component.stock.items[0].currentStock).toBe(2);
    expect(api.transfer).not.toHaveBeenCalled();
    toggle.click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.lot-details')).toBeNull();
  });

  it('filters available lots without removing depleted history and clears expansion on outlet changes', async () => {
    const component = fixture.componentInstance;
    component.stock = lotStock;
    component.activeTab = 'stock';
    component.toggleStockLots(lotStock.items[0]);
    fixture.detectChanges();
    const filter: HTMLSelectElement = fixture.nativeElement.querySelectorAll('.toolbar select')[1];
    filter.value = 'available';
    filter.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const rows: NodeListOf<HTMLTableRowElement> = fixture.nativeElement.querySelectorAll('.lot-table tbody tr');
    expect(rows.length).toBe(1);
    expect(rows[0].textContent).toContain('ORDER-1');
    expect(component.stock.items[0].batches.length).toBe(2);
    outlets.next({ ...outlet, id: 'two' });
    fixture.detectChanges();
    expect(component.expandedStockIds.size).toBe(0);
    expect(component.lotFilter).toBe('all');
    expect(fixture.nativeElement.querySelector('.lot-details')).toBeNull();
  });

  it('shows depleted lot history on out-of-stock items and explains an empty available-lot view', () => {
    const component = fixture.componentInstance;
    component.stock = { ...lotStock, items: [{ ...lotStock.items[0], currentStock: 0,
      batches: [lotStock.items[0].batches[1]] }] };
    component.activeTab = 'stock';
    component.stockFilter = 'empty';
    fixture.detectChanges();
    const toggle: HTMLButtonElement = fixture.nativeElement.querySelector('.lot-toggle');
    expect(toggle.disabled).toBeFalse();
    toggle.click();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.lot-table tbody tr').textContent).toContain('Depleted');
    component.lotFilter = 'available';
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.lot-details .empty').textContent).toContain('Select All lots');
  });

  for (const width of [360, 1100]) {
    it(`keeps lot history and match review inside their scrollable stock panel at ${width}px`, async () => {
      fixture.nativeElement.style.width = `${width}px`;
      fixture.componentInstance.stock = lotStock;
      fixture.componentInstance.activeTab = 'stock';
      fixture.componentInstance.toggleStockLots(lotStock.items[0]);
      api.mainMatches.and.returnValue(of({ items: [{ sourceId: 'source', name: 'Flour', unit: 'kg',
        approvedTargetId: null, candidates: [{ targetId: 'target', name: 'Mayurank - Corn Flour, 1 Kg',
          reason: 'Same normalized product name and stock unit; check ingredient, variety and quality before approving.' }] }] }));
      fixture.componentInstance.loadMainMatches();
      fixture.componentInstance.itemProposals = [{ ...itemProposal, sourceName: 'Kraft Paper Bag (SOS Pouch), 80 GSM (W: 18 X G: 12.5 X H: 27 cm) (Pack of 100)',
        name: 'SOS Pouch, 80 GSM (W: 18 X G: 12.5 X H: 27 cm)', category: 'Kraft Paper Bag' }];
      fixture.detectChanges();
      await fixture.whenStable();
      await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
      const details: HTMLElement = fixture.nativeElement.querySelector('.lot-details');
      const panel = details.closest<HTMLElement>('.panel')!;
      expect(panel.scrollWidth).toBeLessThanOrEqual(panel.clientWidth);
      expect(details.querySelectorAll('.lot-table tbody tr').length).toBe(2);
      expect(getComputedStyle(details.querySelector('.table-wrap')!).overflowX).toBe('auto');
      const review: HTMLElement = fixture.nativeElement.querySelector('.match-review');
      expect(review.scrollWidth).toBeLessThanOrEqual(review.clientWidth);
      expect(getComputedStyle(review.querySelector('.table-wrap')!).overflowX).toBe('auto');
      const creation: HTMLElement = fixture.nativeElement.querySelector('.item-creation-review');
      expect(creation.scrollWidth).toBeLessThanOrEqual(creation.clientWidth);
      expect(getComputedStyle(creation.querySelector('.table-wrap')!).overflowX).toBe('auto');
    });
  }

  it('analyzes locally suggested merges without modifying stock', () => {
    api.mergeSuggestions.and.returnValue(of({ suggestions: [{
      canonicalName: 'Onion Big, 5 Kg', reason: 'Naming variant',
      items: [{ id: 'one', name: 'Onion Big, 5 Kg', unit: 'kg', currentStock: 5, totalValue: 100 },
        { id: 'two', name: 'Onion New Big, 5 Kg', unit: 'kg', currentStock: 5, totalValue: 100 }]
    }] }));
    fixture.componentInstance.analyzeMerges();
    expect(fixture.componentInstance.mergeSuggestions?.length).toBe(1);
    expect(api.merge).not.toHaveBeenCalled();
  });

  for (const width of [360, 1100]) {
    it(`keeps merge review controls readable without overflow at ${width}px`, async () => {
      fixture.nativeElement.style.width = `${width}px`;
      fixture.componentInstance.activeTab = 'stock';
      fixture.componentInstance.mergeSuggestions = [{
        canonicalName: 'Corn Flour', reason: 'Review brand and pack differences.',
        targetId: 'one',
        items: [{ id: 'one', name: 'Mayurank - Corn Flour, 1 Kg', unit: 'kg', currentStock: 5, totalValue: 365.4 },
          { id: 'two', name: 'Yoka - Corn Flour, 500 gm', unit: 'kg', currentStock: 2, totalValue: 201.6 }]
      }];
      fixture.detectChanges();
      await fixture.whenStable();
      await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
      const card: HTMLElement = fixture.nativeElement.querySelector('.merge-card');
      const form: HTMLElement = card.querySelector('.merge-form')!;
      const input: HTMLInputElement = form.querySelector('input')!;
      expect(input.type).toBe('text');
      expect(card.scrollWidth).toBeLessThanOrEqual(card.clientWidth);
      expect(getComputedStyle(form).gridTemplateColumns.split(' ').length).toBe(width === 360 ? 1 : 2);
      expect(card.querySelector('details summary')?.textContent).toContain('Why these items match');
      expect(card.querySelectorAll('.merge-items li').length).toBe(2);
    });
  }

  it('retains the identical merge request after an uncertain response', () => {
    spyOn(window, 'confirm').and.returnValue(true);
    api.merge.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    const component = fixture.componentInstance;
    component.approveMerge({
      canonicalName: 'Onion', reason: 'Naming variant', targetId: 'one',
      items: [{ id: 'one', name: 'Onion Big', unit: 'kg', currentStock: 5, totalValue: 100 },
        { id: 'two', name: 'Onion New Big', unit: 'kg', currentStock: 5, totalValue: 100 }]
    });
    const request = api.merge.calls.mostRecent().args[1];
    component.submitPendingMerge();
    expect(api.merge.calls.mostRecent().args[1]).toEqual(request);
    expect(JSON.parse(sessionStorage.getItem('hyperpure.pendingMerge.one')!)).toEqual(request);
    outlets.next({ ...outlet, id: 'two' });
    expect(component.pendingMerge).toBeNull();
    outlets.next(outlet);
    expect(component.pendingMerge).toEqual(request);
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

  it('imports a supplier invoice with the invoice document type and skips its informational warning', async () => {
    const component = fixture.componentInstance;
    api.preview.and.returnValue(of({ ...purchase,
      document: { ...purchase.document, warnings: [{ code: 'TAX_INVOICE', message: 'Invoice import' }] } }));
    component.file = new File(['pdf'], 'invoice.pdf', { type: 'application/pdf' });
    await component.previewPurchase('invoice');
    expect(api.preview).toHaveBeenCalledOnceWith('one', 'invoice.pdf', jasmine.any(String), 'invoice');
    expect(component.importType).toBe('invoice');
    api.confirm.and.returnValue(of({ ...purchase, status: 'confirmed' }));
    component.confirm();
    expect(api.confirm).toHaveBeenCalledOnceWith('one', 'preview',
      jasmine.objectContaining({ acknowledgedWarningCodes: [] }));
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

  it('displays document warnings once while retaining distinct approval reasons', () => {
    fixture.componentInstance.purchase = { ...purchase, approval: {
      ...purchase.approval!, canApprove: false,
      reviewReasons: ['Review quantities', 'Line 1: uncertain unit']
    } };
    fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    expect(text.match(/Review quantities/g)?.length).toBe(1);
    expect(text).toContain('Line 1: uncertain unit');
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

  it('opens available lots for transfer, blocks depleted lots and checks the selected lot quantity', () => {
    const component = fixture.componentInstance;
    component.stock = lotStock;
    component.activeTab = 'stock';
    component.toggleStockLots(lotStock.items[0]);
    fixture.detectChanges();
    const buttons: NodeListOf<HTMLButtonElement> = fixture.nativeElement.querySelectorAll('.lot-transfer');
    expect(buttons[0].disabled).toBeTrue();
    expect(buttons[1].disabled).toBeFalse();
    buttons[1].click();
    fixture.detectChanges();
    expect(component.activeTab).toBe('transfers');
    expect(component.transferLotId).toBe('older');
    expect(component.transferQuantity).toBeNull();
    expect(fixture.nativeElement.querySelector('.side-panel').textContent).toContain('02 Dec 2026');
    component.useFullTransferQuantity();
    expect(component.transferQuantity).toBe(2);
    component.stock = { ...lotStock, items: [{ ...lotStock.items[0], currentStock: 5,
      batches: [lotStock.items[0].batches[0], { ...lotStock.items[0].batches[1], remainingQuantity: 3 }] }] };
    component.transferTarget = 'target';
    component.transferQuantity = 3;
    component.transfer();
    expect(component.transferError).toContain('selected lot');
    expect(api.transfer).not.toHaveBeenCalled();
    component.chooseTransfer(component.stock.items[0]);
    expect(component.transferLotId).toBe('');
    expect(component.transferAvailable).toBe(5);
    expect(component.transferQuantity).toBeNull();
  });

  it('preserves the selected lot and partial quantity across uncertain transfer recovery', () => {
    spyOn(window, 'confirm').and.returnValue(true);
    const component = fixture.componentInstance;
    component.stock = lotStock;
    component.chooseTransfer(lotStock.items[0], 'older');
    component.transferTarget = 'target';
    component.transferQuantity = 1;
    api.transfer.and.callFake((_, request) => {
      expect(request.sourceBatchId).toBe('older');
      expect(request.quantity).toBe(1);
      expect(JSON.parse(sessionStorage.getItem('hyperpure.pendingTransfer.one')!)).toEqual(request);
      return throwError(() => new HttpErrorResponse({ status: 503 }));
    });
    component.transfer();
    const request = api.transfer.calls.mostRecent().args[1];
    fixture.destroy();
    fixture = TestBed.createComponent(HyperpurePurchaseParserComponent);
    fixture.detectChanges();
    const restored = fixture.componentInstance;
    expect(restored.pendingTransfer).toEqual(request);
    restored.transfer();
    expect(api.transfer).toHaveBeenCalledTimes(1);
    api.transferStatus.and.returnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    restored.checkTransferStatus();
    restored.transfer();
    expect(api.transfer.calls.mostRecent().args[1]).toEqual(request);
    expect(api.transfer).toHaveBeenCalledTimes(2);
    outlets.next({ ...outlet, id: 'two' });
    expect(restored.transferLotId).toBe('');
    expect(restored.pendingTransfer).toBeNull();
  });

  it('blocks malformed saved lot IDs instead of silently restoring a FIFO transfer', () => {
    sessionStorage.setItem('hyperpure.pendingTransfer.one', JSON.stringify({
      idempotencyKey: 'key', sourceInventoryId: 'source', targetInventoryId: 'target', quantity: 1, sourceBatchId: ''
    }));
    fixture.destroy();
    fixture = TestBed.createComponent(HyperpurePurchaseParserComponent);
    fixture.detectChanges();
    expect(fixture.componentInstance.recoveryBlocked).toBeTrue();
    expect(fixture.componentInstance.pendingTransfer).toBeNull();
    expect(api.transfer).not.toHaveBeenCalled();
  });

  it('only offers matching units and saves the transfer key before sending', () => {
    spyOn(window, 'confirm').and.returnValue(true);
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
    spyOn(window, 'confirm').and.returnValue(true);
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

  it('loads real price insights and calculates price changes without inventing comparisons', () => {
    api.priceInsights.and.returnValue(of({ items: [
      { inventoryId: 'item', stockDestination: 'hyperpure', name: 'Flour', unit: 'kg',
        latestDate: '2026-12-01', latestOrderNumber: 'NEW', latestCost: 110,
        previousDate: '2026-11-01', previousOrderNumber: 'OLD', previousCost: 100 },
      { inventoryId: 'other', stockDestination: 'hyperpure', name: 'Butter', unit: 'kg',
        latestDate: '2026-12-01', latestOrderNumber: 'NEW', latestCost: 50,
        previousDate: null, previousOrderNumber: null, previousCost: null }
    ] }));
    const component = fixture.componentInstance;
    component.setTab('insights');
    expect(api.priceInsights).toHaveBeenCalledOnceWith('one');
    expect(component.priceChange(component.insights![0])).toBe(10);
    expect(component.priceChange(component.insights![1])).toBeNull();
    component.insightSearch = 'butter';
    expect(component.filteredInsights.length).toBe(1);
  });

  it('renders a first purchase without a comparison when the API omits null fields', () => {
    api.priceInsights.and.returnValue(of({ items: [{
      inventoryId: 'item', stockDestination: 'hyperpure', name: 'Flour', unit: 'kg',
      latestDate: '2026-12-01', latestOrderNumber: 'NEW', latestCost: 110
    }] }));
    const component = fixture.componentInstance;
    component.setTab('insights');
    fixture.detectChanges();
    expect(component.comparableInsights.length).toBe(0);
    expect(component.priceChange(component.insights![0])).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('No earlier purchase');
    expect(fixture.nativeElement.textContent).not.toContain('NaN');
  });

  it('shows the first purchase in the details panel and lets the user expand its items', () => {
    const item = { id: 'preview', fileName: 'purchase.pdf', document: purchase.document,
      confirmation: { confirmedBy: 'admin', confirmedAt: '2026-12-01T00:00:00Z', receivedTotal: 105, lines: [] },
      stockDestination: 'hyperpure' as const };
    api.history.and.returnValue(of({ items: [item], total: 1, page: 1, pageSize: 20 }));
    fixture.componentInstance.loadHistory();
    fixture.detectChanges();
    expect(fixture.componentInstance.selectedHistory?.id).toBe(item.id);
    expect(fixture.nativeElement.querySelector('.side-panel').textContent).toContain('Flour 500 g');
    fixture.componentInstance.selectHistory(item);
    expect(fixture.componentInstance.expandedHistoryId).toBe(item.id);
  });

  it('filters stock by availability and selects it from the transfers tab without moving stock', () => {
    const component = fixture.componentInstance;
    component.stock = { ...stock, items: [...stock.items, { ...stock.items[0], id: 'empty', currentStock: 0 }] };
    component.stockFilter = 'available';
    expect(component.filteredStock.map(item => item.id)).toEqual(['source']);
    component.stockFilter = 'empty';
    expect(component.filteredStock.map(item => item.id)).toEqual(['empty']);
    component.setTab('transfers');
    fixture.detectChanges();
    const select = Array.from(fixture.nativeElement.querySelectorAll('button') as NodeListOf<HTMLButtonElement>)
      .find(button => button.textContent?.trim() === 'Select')!;
    select.click();
    fixture.detectChanges();
    expect(component.transferSource?.id).toBe('source');
    expect(api.transfer).not.toHaveBeenCalled();
  });

  it('bulk deletes eligible challans and reports rejected or legacy records individually', () => {
    const component = fixture.componentInstance;
    const base = { fileName: 'purchase.pdf', document: purchase.document,
      confirmation: { confirmedBy: 'admin', confirmedAt: '2026-12-01T00:00:00Z', receivedTotal: 105, lines: [] },
      stockDestination: 'hyperpure' as const };
    const items = [{ ...base, id: 'first' }, { ...base, id: 'second' },
      { ...base, id: 'legacy', stockDestination: 'main' as const }];
    component.history = { items, total: 3, page: 1, pageSize: 20 };
    items.forEach(item => component.selectedPurchaseIds.add(item.id));
    spyOn(window, 'confirm').and.returnValue(true);
    api.delete.and.callFake((_, id) => id === 'second'
      ? throwError(() => new HttpErrorResponse({ status: 409, error: { error: 'Stock has been used' } }))
      : of(void 0));
    component.startBulkDelete();
    expect(api.delete).toHaveBeenCalledTimes(2);
    expect(component.bulkDeleteResults.map(result => result.status)).toEqual(['completed', 'failed', 'failed']);
    expect(component.bulkDeleteResults[1].message).toContain('Stock has been used');
    expect(component.bulkDeleteResults[2].message).toContain('main inventory');
  });

  it('stops bulk deletion after an unknown outcome and leaves later items unattempted', () => {
    const component = fixture.componentInstance;
    const base = { fileName: 'purchase.pdf', document: purchase.document,
      confirmation: { confirmedBy: 'admin', confirmedAt: '2026-12-01T00:00:00Z', receivedTotal: 105, lines: [] },
      stockDestination: 'hyperpure' as const };
    component.history = { items: [{ ...base, id: 'first' }, { ...base, id: 'second' }], total: 2, page: 1, pageSize: 20 };
    component.selectedPurchaseIds.add('first');
    component.selectedPurchaseIds.add('second');
    spyOn(window, 'confirm').and.returnValue(true);
    api.delete.and.returnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    component.startBulkDelete();
    expect(api.delete).toHaveBeenCalledTimes(1);
    expect(component.bulkDeleteResults.map(result => result.status)).toEqual(['unknown', 'not attempted']);
    expect(component.historyError).toContain('unknown');
  });

  it('prepares full fresh quantities for all approved matches regardless of filters without transferring', () => {
    const component = fixture.componentInstance;
    const items = [
      { ...stock.items[0], currentStock: 2 },
      { ...stock.items[0], id: 'second', name: 'Butter', currentStock: 3 },
      { ...stock.items[0], id: 'unapproved' },
      { ...stock.items[0], id: 'incompatible' },
      { ...stock.items[0], id: 'renamed', name: 'Changed' },
      { ...stock.items[0], id: 'empty', currentStock: 0 }
    ];
    api.stock.and.returnValue(of({ ...stock, items }));
    api.mainMatches.and.returnValue(of({ items: items.map(item => ({
      sourceId: item.id, name: item.id === 'renamed' ? 'Original' : item.name, unit: item.unit,
      approvedTargetId: item.id === 'unapproved' ? null : item.id === 'incompatible' ? 'pieces' : 'target',
      candidates: [{ targetId: 'target', name: 'Flour', reason: 'Suggestion only' }]
    })) }));
    component.stockSearch = 'no results';
    component.stockFilter = 'empty';
    component.selectedStockIds.add('unapproved');
    component.prepareMatchedTransfers();
    expect(component.bulkTransferRows.map(row => [row.id, row.targetId, row.quantity]))
      .toEqual([['source', 'target', 2], ['second', 'target', 3]]);
    expect(component.bulkTransferSummary).toContain('3 available item(s) excluded');
    expect(component.activeTab).toBe('transfers');
    expect(component.bulkTransferBusy).toBeFalse();
    expect(api.stock).toHaveBeenCalledTimes(2);
    expect(api.mainMatches).toHaveBeenCalledOnceWith('one');
    expect(api.transfer).not.toHaveBeenCalled();
    expect(sessionStorage.getItem('hyperpure.pendingTransfer.one')).toBeNull();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('2 approved matched item(s) prepared');
  });

  it('reports no approved available matches and preparation failures without sending transfers', () => {
    const component = fixture.componentInstance;
    component.prepareMatchedTransfers();
    expect(component.bulkTransferRows).toEqual([]);
    expect(component.transferError).toContain('No available items');
    api.mainMatches.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503, error: { error: 'Matches unavailable' } })));
    component.prepareMatchedTransfers();
    expect(component.transferError).toContain('Matches unavailable');
    expect(component.bulkTransferRows).toEqual([]);
    expect(component.bulkTransferBusy).toBeFalse();
    expect(component.bulkTransferPreparing).toBeFalse();
    expect(api.transfer).not.toHaveBeenCalled();
  });

  it('discards late all-matched preparation after outlet changes and blocks competing transfers', () => {
    const component = fixture.componentInstance;
    const pending = new Subject<HyperpureStock>();
    api.stock.and.returnValue(pending);
    component.prepareMatchedTransfers();
    expect(component.bulkTransferPreparing).toBeTrue();
    component.prepareMatchedTransfers();
    component.chooseTransfer(stock.items[0]);
    component.prepareBulkTransfers();
    expect(component.transferSource).toBeNull();
    expect(api.mainMatches).toHaveBeenCalledTimes(1);
    api.stock.and.returnValue(of(stock));
    outlets.next({ ...outlet, id: 'two' });
    pending.next(stock);
    pending.complete();
    expect(component.bulkTransferRows).toEqual([]);
    expect(component.bulkTransferPreparing).toBeFalse();
    expect(component.error).toContain('No transfers were sent');
    expect(api.transfer).not.toHaveBeenCalled();
  });

  it('confirms all-matched execution and preserves completed rows during uncertain-outcome recovery', () => {
    const component = fixture.componentInstance;
    const items = [stock.items[0], { ...stock.items[0], id: 'second', name: 'Butter' },
      { ...stock.items[0], id: 'third', name: 'Sugar' }];
    api.stock.and.returnValue(of({ ...stock, items }));
    api.mainMatches.and.returnValue(of({ items: items.map(item => ({
      sourceId: item.id, name: item.name, unit: item.unit, approvedTargetId: 'target', candidates: []
    })) }));
    component.prepareMatchedTransfers();
    const confirm = spyOn(window, 'confirm').and.returnValue(false);
    component.startBulkTransfer();
    expect(api.transfer).not.toHaveBeenCalled();
    confirm.and.returnValue(true);
    api.transfer.and.callFake((_, request) => request.sourceInventoryId === 'second'
      ? throwError(() => new HttpErrorResponse({ status: 503 })) : of(transferReceipt));
    component.startBulkTransfer();
    expect(component.bulkTransferRows.map(row => row.status)).toEqual(['completed', 'unknown', 'not attempted']);
    expect(api.transfer.calls.allArgs().map(args => args[1].quantity)).toEqual([5, 5]);
    const pending = component.pendingTransfer!;
    expect(JSON.parse(sessionStorage.getItem('hyperpure.pendingTransfer.one')!)).toEqual(pending);
    component.prepareMatchedTransfers();
    expect(component.bulkTransferRows[0].status).toBe('completed');
    api.transferStatus.and.returnValue(of(transferReceipt));
    component.checkTransferStatus();
    api.transfer.and.returnValue(of(transferReceipt));
    component.startBulkTransfer();
    expect(component.bulkTransferRows.map(row => row.status)).toEqual(['completed', 'completed', 'completed']);
    expect(api.transfer.calls.allArgs().map(args => args[1].sourceInventoryId)).toEqual(['source', 'second', 'third']);
    api.stock.and.returnValue(of({ ...stock, items: items.map(item => ({ ...item, currentStock: 0 })) }));
    component.prepareMatchedTransfers();
    expect(component.bulkTransferRows).toEqual([]);
    expect(api.transfer).toHaveBeenCalledTimes(3);
  });

  it('transfers valid bulk rows, reports failures and never resends completed rows', () => {
    const component = fixture.componentInstance;
    const items = [stock.items[0], { ...stock.items[0], id: 'second', name: 'Butter' },
      { ...stock.items[0], id: 'third', name: 'Sugar' }];
    component.stock = { ...stock, items };
    items.forEach(item => component.selectedStockIds.add(item.id));
    component.prepareBulkTransfers();
    component.bulkTransferRows.forEach(row => { row.targetId = 'target'; row.quantity = 1; });
    component.bulkTransferRows[2].quantity = 0;
    spyOn(window, 'confirm').and.returnValue(true);
    api.transfer.and.callFake((_, request) => request.sourceInventoryId === 'second'
      ? throwError(() => new HttpErrorResponse({ status: 409, error: { error: 'Insufficient Hyperpure stock.' } }))
      : of(transferReceipt));
    component.startBulkTransfer();
    expect(component.bulkTransferRows.map(row => row.status)).toEqual(['completed', 'failed', 'failed']);
    expect(api.transfer).toHaveBeenCalledTimes(2);
    component.startBulkTransfer();
    expect(api.transfer.calls.allArgs().filter(args => args[1].sourceInventoryId === 'source').length).toBe(1);
  });

  it('stops a bulk transfer on an unknown result and recovers using the persisted key', () => {
    const component = fixture.componentInstance;
    component.stock = { ...stock, items: [stock.items[0], { ...stock.items[0], id: 'second', name: 'Butter' }] };
    api.stock.and.returnValue(of(component.stock));
    component.selectedStockIds.add('source');
    component.selectedStockIds.add('second');
    component.prepareBulkTransfers();
    component.bulkTransferRows.forEach(row => { row.targetId = 'target'; row.quantity = 1; });
    spyOn(window, 'confirm').and.returnValue(true);
    api.transfer.and.callFake((_, request) => {
      expect(JSON.parse(sessionStorage.getItem('hyperpure.pendingTransfer.one')!)).toEqual(request);
      return throwError(() => new HttpErrorResponse({ status: 503 }));
    });
    component.startBulkTransfer();
    expect(api.transfer).toHaveBeenCalledTimes(1);
    expect(component.bulkTransferRows.map(row => row.status)).toEqual(['unknown', 'not attempted']);
    const request = component.pendingTransfer!;
    api.transferStatus.and.returnValue(of(transferReceipt));
    component.checkTransferStatus();
    expect(api.transferStatus).toHaveBeenCalledOnceWith('one', request.idempotencyKey);
    expect(component.bulkTransferRows[0].status).toBe('completed');
    api.transfer.and.returnValue(of(transferReceipt));
    component.startBulkTransfer();
    expect(api.transfer.calls.mostRecent().args[1].sourceInventoryId).toBe('second');
    expect(api.transfer.calls.allArgs().filter(args => args[1].sourceInventoryId === 'source').length).toBe(1);
  });

  it('does not continue a bulk transfer after an outlet change and retains the in-flight request', () => {
    const component = fixture.componentInstance;
    component.stock = { ...stock, items: [stock.items[0], { ...stock.items[0], id: 'second', name: 'Butter' }] };
    component.selectedStockIds.add('source');
    component.selectedStockIds.add('second');
    component.prepareBulkTransfers();
    component.bulkTransferRows.forEach(row => { row.targetId = 'target'; row.quantity = 1; });
    spyOn(window, 'confirm').and.returnValue(true);
    const pending = new Subject<HyperpureTransfer>();
    api.transfer.and.returnValue(pending);
    component.startBulkTransfer();
    const request = api.transfer.calls.mostRecent().args[1];
    outlets.next({ ...outlet, id: 'two' });
    pending.next(transferReceipt);
    expect(api.transfer).toHaveBeenCalledTimes(1);
    expect(JSON.parse(sessionStorage.getItem('hyperpure.pendingTransfer.one')!)).toEqual(request);
    outlets.next(outlet);
    expect(component.pendingTransfer).toEqual(request);
  });

  it('exports selected stock as escaped CSV with spreadsheet formulas neutralized', async () => {
    const component = fixture.componentInstance;
    component.stock = { ...stock, items: [
      { ...stock.items[0], name: '=Danger,"quoted"' },
      { ...stock.items[0], id: 'other', name: 'Not selected' }
    ] };
    component.selectedStockIds.add('source');
    let exported: Blob | undefined;
    spyOn(URL, 'createObjectURL').and.callFake(value => { exported = value as Blob; return 'blob:test'; });
    spyOn(URL, 'revokeObjectURL');
    spyOn(HTMLAnchorElement.prototype, 'click');
    component.exportSelected('stock');
    const csv = await exported!.text();
    expect(csv).toContain(`"'=Danger,""quoted"""`);
    expect(csv).not.toContain('Not selected');
  });

  it('does not send a transfer if confirmation is cancelled', () => {
    spyOn(window, 'confirm').and.returnValue(false);
    const component = fixture.componentInstance;
    component.chooseTransfer(stock.items[0]);
    component.transferTarget = 'target';
    component.transferQuantity = 2;
    component.transfer();
    expect(api.transfer).not.toHaveBeenCalled();
    expect(component.pendingTransfer).toBeNull();
  });
});
