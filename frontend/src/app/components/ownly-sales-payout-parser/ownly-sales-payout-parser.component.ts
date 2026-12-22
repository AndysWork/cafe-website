import { Component, OnInit, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { OwnlyReport, OwnlyReportsService, OwnlySnapshot } from '../../services/ownly-reports.service';
import { OutletService } from '../../services/outlet.service';
import { UIStore } from '../../store/ui.store';

@Component({
  selector: 'app-ownly-sales-payout-parser', standalone: true, imports: [CommonModule, FormsModule],
  templateUrl: './ownly-sales-payout-parser.component.html', styleUrl: './ownly-sales-payout-parser.component.scss'
})
export class OwnlySalesPayoutParserComponent implements OnInit {
  private service = inject(OwnlyReportsService);
  private outlet = inject(OutletService);
  private ui = inject(UIStore);
  snapshots: OwnlySnapshot[] = [];
  report: OwnlyReport | null = null;
  selected = '';
  file: File | null = null;
  start = ''; end = '';
  busy = false;
  tab: 'orders' | 'items' | 'customers' = 'orders';

  ngOnInit() { this.outlet.selectedOutlet$.subscribe(() => this.load()); }
  load() {
    this.report = null; this.snapshots = []; this.selected = '';
    if (!this.outlet.getSelectedOutletId()) return;
    this.service.list().subscribe({ next: snapshots => { this.snapshots = snapshots; if (snapshots.length) this.select(snapshots[0].id); },
      error: () => this.ui.error('Unable to load Ownly reports.') });
  }
  select(id: string) {
    const snapshot = this.snapshots.find(s => s.id === id);
    if (!snapshot) return;
    this.selected = id; this.report = snapshot.data; this.start = snapshot.periodStartDate; this.end = snapshot.periodEndDate;
  }
  fileSelected(event: Event) { this.file = (event.target as HTMLInputElement).files?.[0] ?? null; }
  parse() {
    if (!this.file || this.busy) return;
    this.busy = true;
    this.service.parse(this.file).subscribe({ next: response => { this.busy = false; this.report = response.data;
      this.start = response.data.startDate; this.end = response.data.endDate; this.selected = response.persisted.id;
      this.ui.success('Ownly report saved.'); this.service.list().subscribe({ next: snapshots => this.snapshots = snapshots }); },
      error: error => { this.busy = false; this.ui.error(error?.error?.error || 'Unable to parse the Ownly report.'); } });
  }
  range() {
    if (!this.start || !this.end || this.start > this.end || this.busy) return;
    this.busy = true;
    this.service.range(this.start, this.end).subscribe({ next: report => { this.busy = false; this.report = report; this.selected = ''; },
      error: error => { this.busy = false; this.ui.error(error?.error?.error || 'Unable to load these Ownly dates.'); } });
  }
  delete() {
    if (!this.start || !this.end || !this.selected || !confirm(`Delete Ownly reports from ${this.start} to ${this.end}?`)) return;
    this.service.delete(this.start, this.end).subscribe({ next: () => { this.ui.success('Ownly report deleted.'); this.load(); },
      error: () => this.ui.error('Unable to delete the Ownly report.') });
  }
}
