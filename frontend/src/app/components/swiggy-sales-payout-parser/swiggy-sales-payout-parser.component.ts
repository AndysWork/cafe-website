import { Component, OnInit, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';
import { SwiggyReport, SwiggyReportsService, SwiggySnapshot } from '../../services/swiggy-reports.service';

@Component({ selector: 'app-swiggy-sales-payout-parser', standalone: true, imports: [CommonModule, FormsModule],
  templateUrl: './swiggy-sales-payout-parser.component.html', styleUrl: './swiggy-sales-payout-parser.component.scss' })
export class SwiggySalesPayoutParserComponent implements OnInit {
  private service = inject(SwiggyReportsService); private outlet = inject(OutletService); private ui = inject(UIStore);
  snapshots: SwiggySnapshot[] = []; report: SwiggyReport | null = null; selected = ''; orders: File | null = null; annexure: File | null = null;
  start = ''; end = ''; busy = false; tab: 'orders' | 'items' | 'settlement' = 'orders';
  ngOnInit() { this.outlet.selectedOutlet$.subscribe(() => this.load()); }
  load() { this.report = null; this.snapshots = []; this.selected = ''; if (!this.outlet.getSelectedOutletId()) return;
    this.service.list().subscribe({ next: snapshots => { this.snapshots = snapshots; if (snapshots.length) this.select(snapshots[0].id); },
      error: () => this.ui.error('Unable to load Swiggy reports.') }); }
  select(id: string) { const snapshot = this.snapshots.find(s => s.id === id); if (!snapshot) return;
    this.selected = id; this.report = snapshot.data; this.start = snapshot.periodStartDate; this.end = snapshot.periodEndDate; }
  file(event: Event, type: 'orders' | 'annexure') { this[type] = (event.target as HTMLInputElement).files?.[0] ?? null; }
  parse() { if (!this.orders || !this.annexure || this.busy) return; this.busy = true;
    this.service.parse(this.orders, this.annexure).subscribe({ next: response => { this.busy = false; this.report = response.data;
      this.start = response.data.startDate; this.end = response.data.endDate; this.selected = response.persisted.id; this.ui.success('Swiggy reports saved.');
      this.service.list().subscribe({ next: snapshots => this.snapshots = snapshots }); },
      error: error => { this.busy = false; this.ui.error(error?.error?.error || 'Unable to parse the Swiggy reports.'); } }); }
  range() { if (!this.start || !this.end || this.start > this.end || this.busy) return; this.busy = true;
    this.service.range(this.start, this.end).subscribe({ next: report => { this.busy = false; this.report = report; this.selected = ''; },
      error: error => { this.busy = false; this.ui.error(error?.error?.error || 'Unable to load these Swiggy dates.'); } }); }
  delete() { if (!this.start || !this.end || !this.selected || !confirm(`Delete Swiggy reports from ${this.start} to ${this.end}?`)) return;
    this.service.delete(this.start, this.end).subscribe({ next: () => { this.ui.success('Swiggy reports deleted.'); this.load(); },
      error: () => this.ui.error('Unable to delete the Swiggy reports.') }); }
}
