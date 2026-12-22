import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { MenuService } from '../../services/menu.service';
import { SwiggyReport, SwiggyReportsService } from '../../services/swiggy-reports.service';
import { SwiggySalesPayoutParserComponent } from './swiggy-sales-payout-parser.component';

describe('Swiggy parser', () => {
  it('requires both reports and submits them separately', () => {
    const service = jasmine.createSpyObj<SwiggyReportsService>('swiggy', ['list', 'parse', 'range', 'delete']);
    service.list.and.returnValue(of([]));
    const report: SwiggyReport = { startDate: '2026-11-01', endDate: '2026-11-07', restaurantId: '', orders: [], items: [], adjustments: [],
      summary: { orders: 0, delivered: 0, cancelled: 0, itemTotal: 0, packaging: 0, discount: 0, tax: 0, customerPaid: 0,
        commission: 0, fees: 0, taxesDeducted: 0, orderPayout: 0, deductions: 0, additions: 0, netPayout: 0 } };
    service.parse.and.returnValue(of({ data: report, persisted: { id: '1' } }));
    TestBed.configureTestingModule({ imports: [SwiggySalesPayoutParserComponent], providers: [
      { provide: SwiggyReportsService, useValue: service },
      { provide: OutletService, useValue: { selectedOutlet$: of({}), getSelectedOutletId: () => 'outlet' } },
      { provide: MenuService, useValue: { getAggregatorPriceReferences: () => of([]) } },
      { provide: UIStore, useValue: { success: () => {}, error: () => {}, warning: () => {} } }
    ] });
    const fixture = TestBed.createComponent(SwiggySalesPayoutParserComponent); fixture.detectChanges();
    const component = fixture.componentInstance;
    component.orderHistoryFile = new File(['csv'], 'orders.csv');
    component.parseReports(); expect(service.parse).not.toHaveBeenCalled();
    component.settlementFile = new File(['xlsx'], 'annexure.xlsx');
    component.parseReports(); expect(service.parse).toHaveBeenCalledWith(component.orderHistoryFile, component.settlementFile);
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Swiggy Revenue');
  });
});
