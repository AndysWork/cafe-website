import { Component, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ZomatoSalesPayoutParserComponent } from '../zomato-sales-payout-parser/zomato-sales-payout-parser.component';
import { KitchenPerformanceComponent } from '../zomato-sales-payout-parser/kitchen-performance.component';
import { swiggyAdapter, ParserInsightsService } from '../zomato-sales-payout-parser/platform-parser-adapter';
import { SwiggyReportsService } from '../../services/swiggy-reports.service';

@Component({ selector: 'app-swiggy-sales-payout-parser', standalone: true, imports: [CommonModule, FormsModule, KitchenPerformanceComponent],
  templateUrl: '../zomato-sales-payout-parser/zomato-sales-payout-parser.component.html',
  styleUrl: '../zomato-sales-payout-parser/zomato-sales-payout-parser.component.scss' })
export class SwiggySalesPayoutParserComponent extends ZomatoSalesPayoutParserComponent {
  private swiggy = inject(SwiggyReportsService);
  override get platform(): 'Zomato' | 'Ownly' | 'Swiggy' { return 'Swiggy'; }
  protected override get insightsService(): ParserInsightsService { return swiggyAdapter(this.swiggy); }
}
