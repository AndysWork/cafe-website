import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { Inventory, InventoryService } from '../services/inventory.service';
import { OutletService } from '../services/outlet.service';
import { UIStore } from '../store/ui.store';
import { InventoryManagementComponent } from './inventory-management.component';

describe('Inventory batch details modal', () => {
  let fixture: ComponentFixture<InventoryManagementComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [InventoryManagementComponent],
      providers: [
        { provide: InventoryService, useValue: {} },
        { provide: OutletService, useValue: { selectedOutlet$: of(null), getSelectedOutlet: () => null } },
        { provide: UIStore, useValue: {} }
      ]
    }).compileComponents();
    fixture = TestBed.createComponent(InventoryManagementComponent);
    const item: Inventory = {
      id: 'item', ingredientName: '2 Minutes Masala Noodles', category: 'Instant Noodles', unit: 'kg',
      currentStock: 1.68, minimumStock: 0, maximumStock: 10, reorderQuantity: 1, costPerUnit: 185,
      totalValue: 310.8, status: 'InStock', isActive: true,
      batches: [{ id: 'lot', batchNumber: 'ZHPWB27-OR-0033055927/17',
        initialQuantity: 1.68, remainingQuantity: 1.68, costPerUnit: 185, purchasePrice: 310.8,
        supplierName: 'Hyperpure-Supplier-With-A-Very-Long-Name', receivedDate: new Date('2026-12-06T00:00:00Z') }]
    };
    fixture.componentInstance.openBatchModal(item);
    fixture.detectChanges();
  });

  it('fits all batch fields without horizontal overflow at phone, screenshot and desktop widths', () => {
    const backdrop = fixture.nativeElement.querySelector('.modal-backdrop') as HTMLElement;
    const modal = fixture.nativeElement.querySelector('.batch-details-modal') as HTMLElement;
    for (const width of [320, 927, 1400]) {
      backdrop.style.width = `${width}px`;
      backdrop.style.maxWidth = 'none';
      modal.style.width = `${width - 32}px`;
      fixture.detectChanges();
      const body = modal.querySelector('.modal-body') as HTMLElement;
      const table = modal.querySelector('.batch-table-container') as HTMLElement;
      const header = modal.querySelector('.modal-header') as HTMLElement;
      const footer = modal.querySelector('.modal-footer') as HTMLElement;
      const summary = modal.querySelector('.batch-summary-grid') as HTMLElement;
      for (const element of [modal, body, header, footer, summary, table,
        ...Array.from(modal.querySelectorAll<HTMLElement>('.batch-table td'))]) {
        expect(element.scrollWidth).withContext(`${element.className || element.tagName} at ${width}px`)
          .toBeLessThanOrEqual(element.clientWidth + 1);
      }
      const row = table.querySelector('tbody tr') as HTMLElement;
      expect(getComputedStyle(row).display).withContext(`layout at ${width}px`)
        .toBe(width === 1400 ? 'table-row' : 'grid');
      expect(table.textContent).toContain('ZHPWB27-OR-0033055927/17');
      expect(table.textContent).toContain('Hyperpure-Supplier-With-A-Very-Long-Name');
      expect(table.querySelectorAll('td[data-label]').length).toBe(9);
      expect(table.querySelector('button')?.textContent).toContain('Log Wastage');
    }
  });

  it('keeps the batch wastage action usable', () => {
    const button: HTMLButtonElement = fixture.nativeElement.querySelector('.btn-wastage-action');
    button.click();
    fixture.detectChanges();
    expect(fixture.componentInstance.showWastageConfirmModal).toBeTrue();
    expect(fixture.componentInstance.selectedWastageBatch.id).toBe('lot');
  });
});
