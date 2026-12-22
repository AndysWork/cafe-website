import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { OwnlyReportsService } from '../../services/ownly-reports.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { MenuService } from '../../services/menu.service';
import { OwnlySalesPayoutParserComponent } from './ownly-sales-payout-parser.component';

describe('Ownly parser', () => {
  it('loads its own reports and parses a single workbook', () => {
    const report = { startDate: '2026-12-15', endDate: '2026-12-22', orders: [{ orderId: '1', date: '2026-12-15 12:00:00', status: 'Delivered', customer: 'Guest', items: [], itemGross: 1520, payout: 1520, discount: 0, packaging: 0, platformFee: 0, tax: 76, total: 1596 }], items: [], customers: [], daily: [],
      summary: { orders: 7, delivered: 7, cancelled: 0, gross: 1520, payout: 1520, discount: 0, packaging: 0, tax: 76, customerTotal: 1596 } };
    const service = jasmine.createSpyObj<OwnlyReportsService>('ownly', ['list', 'parse', 'range', 'delete']);
    service.list.and.returnValue(of([{ id: 'ownly', periodStartDate: report.startDate, periodEndDate: report.endDate, updatedAt: '', parsedBy: '', data: report }]));
    service.parse.and.returnValue(of({ data: report, persisted: { id: 'ownly' } }));
    TestBed.configureTestingModule({ imports: [OwnlySalesPayoutParserComponent], providers: [
      { provide: OwnlyReportsService, useValue: service },
      { provide: OutletService, useValue: { selectedOutlet$: of({}), getSelectedOutletId: () => 'outlet' } },
      { provide: MenuService, useValue: { getAggregatorPriceReferences: () => of([]) } },
      { provide: UIStore, useValue: { success: () => {}, error: () => {}, warning: () => {} } }
    ] });
    const fixture = TestBed.createComponent(OwnlySalesPayoutParserComponent);
    fixture.detectChanges();
    const component = fixture.componentInstance;
    expect(component.insights?.settlementSummary.totalPayout).toBe(1520);
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Ownly Revenue');
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('commission is not deducted');
    component.settlementFile = new File(['xlsx'], 'past_orders_15Dec_22Dec.xlsx');
    component.parseReports();
    expect(service.parse).toHaveBeenCalledWith(component.settlementFile);
  });
});
