import { Component, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ZomatoSalesPayoutParserComponent } from '../zomato-sales-payout-parser/zomato-sales-payout-parser.component';
import { KitchenPerformanceComponent } from '../zomato-sales-payout-parser/kitchen-performance.component';
import { ownlyAdapter, ParserInsightsService } from '../zomato-sales-payout-parser/platform-parser-adapter';
import { OwnlyReportsService } from '../../services/ownly-reports.service';

@Component({ selector: 'app-ownly-sales-payout-parser', standalone: true, imports: [CommonModule, FormsModule, KitchenPerformanceComponent],
  templateUrl: '../zomato-sales-payout-parser/zomato-sales-payout-parser.component.html',
  styleUrl: '../zomato-sales-payout-parser/zomato-sales-payout-parser.component.scss' })
export class OwnlySalesPayoutParserComponent extends ZomatoSalesPayoutParserComponent {
  private ownly = inject(OwnlyReportsService);
  override get platform(): 'Zomato' | 'Ownly' | 'Swiggy' { return 'Ownly'; }
  protected override get insightsService(): ParserInsightsService { return ownlyAdapter(this.ownly); }
}
