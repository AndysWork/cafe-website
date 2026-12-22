import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { OwnlyReportsService } from '../../services/ownly-reports.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { OwnlySalesPayoutParserComponent } from './ownly-sales-payout-parser.component';

describe('Ownly parser', () => {
  it('loads its own reports and parses a single workbook', () => {
    const report = { startDate: '2026-12-15', endDate: '2026-12-22', orders: [], items: [], customers: [], daily: [],
      summary: { orders: 7, delivered: 7, cancelled: 0, gross: 1520, payout: 1520, discount: 0, packaging: 0, tax: 76, customerTotal: 1596 } };
    const service = jasmine.createSpyObj<OwnlyReportsService>('ownly', ['list', 'parse', 'range', 'delete']);
    service.list.and.returnValue(of([{ id: 'ownly', periodStartDate: report.startDate, periodEndDate: report.endDate, updatedAt: '', parsedBy: '', data: report }]));
    service.parse.and.returnValue(of({ data: report, persisted: { id: 'ownly' } }));
    TestBed.configureTestingModule({ imports: [OwnlySalesPayoutParserComponent], providers: [
      { provide: OwnlyReportsService, useValue: service },
      { provide: OutletService, useValue: { selectedOutlet$: of({}), getSelectedOutletId: () => 'outlet' } },
      { provide: UIStore, useValue: { success: () => {}, error: () => {} } }
    ] });
    const fixture = TestBed.createComponent(OwnlySalesPayoutParserComponent);
    fixture.detectChanges();
    const component = fixture.componentInstance;
    expect(component.report?.summary.payout).toBe(1520);
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('no platform commission');
    component.file = new File(['xlsx'], 'past_orders_15Dec_22Dec.xlsx');
    component.parse();
    expect(service.parse).toHaveBeenCalledWith(component.file);
  });
});
