import { Component, OnInit, OnDestroy, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { OutletService } from '../../services/outlet.service';
import { Subscription } from 'rxjs';
import { filter } from 'rxjs/operators';
import { environment } from '../../../environments/environment';
import {
  PlatformChargeService,
  PlatformCharge,
  CreatePlatformChargeRequest,
  UpdatePlatformChargeRequest,
} from '../../services/platform-charge.service';
import { UIStore } from '../../store/ui.store';
import {
  getIstNow,
  getIstDateString,
  getIstInputDate,
  formatIstDate,
  formatIstDateTime,
  convertToIst
} from '../../utils/date-utils';

interface OrderedItem {
  quantity: number;
  itemName: string;
  menuItemId?: string;
}

interface OnlineSale {
  _id?: string;
  id?: string;
  platform: string;
  orderId: string;
  customerName?: string;
  orderAt: Date | string;
  distance: number;
  orderedItems: OrderedItem[];
  instructions?: string;
  discountCoupon?: string;
  billSubTotal: number;
  packagingCharges: number;
  discountAmount: number;
  totalCommissionable: number;
  payout: number;
  platformDeduction: number;
  investment: number;
  miscCharges: number;
  freebies?: number;
  rating?: number;
  review?: string;
  kpt?: number;
  rwt?: number;
  orderMarking?: string;
  complain?: string;
  uploadedBy: string;
  createdAt: Date | string;
  updatedAt: Date | string;
}

interface DailyIncome {
  date: Date | string;
  platform: string;
  totalPayout: number;
  totalOrders: number;
  totalDeduction: number;
  totalDiscount: number;
  totalPackaging: number;
  totalFreebies: number;
  averageRating: number;
}

@Component({
  selector: 'app-online-sale-tracker',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './online-sale-tracker.component.html',
  styleUrls: ['./online-sale-tracker.component.scss'],
})
export class OnlineSaleTrackerComponent implements OnInit, OnDestroy {
  private outletService = inject(OutletService);
  private uiStore = inject(UIStore);
  private outletSubscription?: Subscription;

  selectedPlatform: 'Zomato' | 'Swiggy' | 'Web Sales' = 'Zomato';
  selectedFile: File | null = null;
  isUploading = false;
  uploadMessage = '';
  uploadSuccess = false;
  isDeleting = false;
  showDeleteSection = false;
  deleteStartDate = getIstInputDate(new Date(getIstNow().getFullYear(), 0, 1));
  deleteEndDate = getIstDateString();
  deleteMessage = '';
  deleteSuccess = false;

  sales: OnlineSale[] = [];
  dailyIncome: DailyIncome[] = [];
  isLoading = false;
  errorMessage = '';

  // Date range for filtering - Start from beginning of current year in IST
  startDate = getIstInputDate(new Date(getIstNow().getFullYear(), 0, 1));
  endDate = getIstDateString();

  // View options
  showDailyIncome = true;
  showOrderDetails = true;
  collapsedMonths: Set<string> = new Set();
  ordersPerPage = 50;
  currentPage = 1;

  get paginatedSales(): OnlineSale[] {
    const startIndex = (this.currentPage - 1) * this.ordersPerPage;
    const endIndex = startIndex + this.ordersPerPage;
    return this.sales.slice(startIndex, endIndex);
  }

  get totalPages(): number {
    return Math.ceil(this.sales.length / this.ordersPerPage);
  }

  get discountPercentage(): number {
    const base = this.itemSubtotal + this.packagingCharge;
    if (base === 0) return 0;
    return (this.totalPayout / base) * 100;
  }

  // Summary stats
  totalOrders = 0;
  itemSubtotal = 0;
  packagingCharge = 0;
  totalDiscount = 0;
  totalFreebies = 0;
  totalDeduction = 0;
  totalMonthlyCharges = 0;
  totalPayout = 0;
  averageRating = 0;

  // Expose Math to template
  Math = Math;

  // Customer name editing
  editingCustomerNameId: string | null = null;
  editingCustomerNameValue: string = '';

  // Platform Charges
  platformCharges: PlatformCharge[] = [];
  showPlatformCharges = true;
  showChargeModal = false;
  isEditingCharge = false;
  currentChargeId: string | null = null;
  chargeFormData: CreatePlatformChargeRequest = {
    platform: 'Zomato',
    month: new Date().getMonth() + 1,
    year: new Date().getFullYear(),
    charges: 0,
    chargeType: '',
    notes: '',
  };

  months = [
    { value: 1, name: 'January' },
    { value: 2, name: 'February' },
    { value: 3, name: 'March' },
    { value: 4, name: 'April' },
    { value: 5, name: 'May' },
    { value: 6, name: 'June' },
    { value: 7, name: 'July' },
    { value: 8, name: 'August' },
    { value: 9, name: 'September' },
    { value: 10, name: 'October' },
    { value: 11, name: 'November' },
    { value: 12, name: 'December' },
  ];

  constructor(
    private http: HttpClient,
    private platformChargeService: PlatformChargeService
  ) {}

  ngOnInit(): void {
    // Subscribe to outlet changes
    this.outletSubscription = this.outletService.selectedOutlet$
      .pipe(filter(outlet => outlet !== null))
      .subscribe(() => {
        this.loadData();
        this.loadPlatformCharges();
      });

    // Load immediately if outlet is already selected
    if (this.outletService.getSelectedOutlet()) {
      this.loadData();
      this.loadPlatformCharges();
    }
  }

  ngOnDestroy(): void {
    this.outletSubscription?.unsubscribe();
  }

  async loadData(): Promise<void> {
    // Reset summary values when loading new outlet data
    this.totalOrders = 0;
    this.totalDeduction = 0;
    this.totalDiscount = 0;
    this.totalFreebies = 0;
    this.packagingCharge = 0;
    this.itemSubtotal = 0;
    this.totalMonthlyCharges = 0;
    this.totalPayout = 0;
    this.averageRating = 0;

    // Load both sales and daily income, then calculate summary
    await Promise.all([this.loadSales(), this.loadDailyIncome()]);
    this.calculateSummary();
  }

  onPlatformChange(): void {
    this.selectedFile = null;
    this.loadData();
  }

  get isWebSalesSelected(): boolean {
    return this.selectedPlatform === 'Web Sales';
  }

  onFileSelected(event: any): void {
    const file = event.target.files[0];
    if (file) {
      // Validate file type
      const validExtensions = ['.xlsx', '.xls'];
      const fileName = file.name.toLowerCase();
      const isValid = validExtensions.some((ext) => fileName.endsWith(ext));

      if (!isValid) {
        this.uploadMessage = 'Please select an Excel file (.xlsx or .xls)';
        this.uploadSuccess = false;
        this.selectedFile = null;
        return;
      }

      this.selectedFile = file;
      this.uploadMessage = '';
    }
  }

  async uploadFile(): Promise<void> {
    if (this.isWebSalesSelected) {
      this.uploadMessage = 'Web Sales data is synced from website orders and cannot be uploaded via Excel.';
      this.uploadSuccess = false;
      return;
    }

    if (!this.selectedFile) {
      this.uploadMessage = 'Please select a file first';
      this.uploadSuccess = false;
      return;
    }

    this.isUploading = true;
    this.uploadMessage = '';
    this.uploadSuccess = false;

    try {
      const outletId = this.outletService.getSelectedOutletId();
      if (!outletId) {
        this.uploadMessage = 'Please select an outlet before uploading';
        this.uploadSuccess = false;
        this.isUploading = false;
        return;
      }

      const formData = new FormData();
      formData.append('file', this.selectedFile);
      formData.append('platform', this.selectedPlatform);

      const headers = new HttpHeaders().set('X-Outlet-Id', outletId);

      const response: any = await this.http
        .post(`${environment.apiUrl}/upload/online-sales`, formData, { headers })
        .toPromise();

      if (response.success) {
        this.uploadSuccess = true;
        let message = response.message || 'Upload successful!';

        // Add detailed info about processing
        if (response.totalRowsInFile) {
          message += `\nProcessed: ${response.salesProcessed} of ${response.totalRowsInFile} rows`;
        }

        if (
          response.hasErrors &&
          response.errors &&
          response.errors.length > 0
        ) {
          const errorCount = response.errors.length;
          message += `\n\nWarnings/Issues (${errorCount}):`;
          // Show first 10 errors to avoid overwhelming UI
          const errorsToShow = response.errors.slice(0, 10);
          message += '\n' + errorsToShow.join('\n');

          if (errorCount > 10) {
            message += `\n... and ${errorCount - 10} more issues`;
          }
        }

        this.uploadMessage = message;
        this.selectedFile = null;

        // Clear file input
        const fileInput = document.getElementById(
          'fileInput'
        ) as HTMLInputElement;
        if (fileInput) {
          fileInput.value = '';
        }

        // Reload data
        await this.loadData();
      } else {
        this.uploadSuccess = false;
        this.uploadMessage = response.message || 'Upload failed';
        if (response.errors && response.errors.length > 0) {
          this.uploadMessage += '\n' + response.errors.join('\n');
        }
      }
    } catch (error: any) {
      this.uploadSuccess = false;
      this.uploadMessage =
        error.error?.error || error.error?.message || 'Upload failed';
      console.error('Upload error:', error);
    } finally {
      this.isUploading = false;
    }
  }

  async loadSales(): Promise<void> {
    this.isLoading = true;
    this.errorMessage = '';

    try {
      const outletId = this.outletService.getSelectedOutletId();
      if (!outletId) {
        this.errorMessage = 'Please select an outlet to view sales';
        this.isLoading = false;
        return;
      }

      const params = new URLSearchParams({
        platform: this.selectedPlatform,
        startDate: this.startDate,
        endDate: this.endDate,
      });
      params.append('includeWebSales', 'true');
      if (this.selectedPlatform === 'Swiggy') params.append('businessAnalytics', 'true');

      const headers = new HttpHeaders().set('X-Outlet-Id', outletId);


      const response: any = await this.http
        .get(
          `${environment.apiUrl}/online-sales/date-range?${params.toString()}`,
          { headers }
        )
        .toPromise();

      if (response.success) {
        this.sales = response.data || [];
        this.currentPage = 1; // Reset to first page
      } else {
        this.errorMessage = response.message || 'Failed to load sales';
      }
    } catch (error: any) {
      this.errorMessage = error.error?.message || 'Failed to load sales data';
      console.error('Error loading sales:', error);
    } finally {
      this.isLoading = false;
    }
  }

  async loadDailyIncome(): Promise<void> {
    this.isLoading = true;
    this.errorMessage = '';

    try {
      const outletId = this.outletService.getSelectedOutletId();
      if (!outletId) {
        this.errorMessage = 'Please select an outlet to view daily income';
        this.isLoading = false;
        return;
      }

      const params = new URLSearchParams({
        startDate: this.startDate,
        endDate: this.endDate,
      });
      params.append('includeWebSales', 'true');

      const headers = new HttpHeaders().set('X-Outlet-Id', outletId);

      const response: any = await this.http
        .get(
          `${environment.apiUrl}/online-sales/daily-income?${params.toString()}`,
          { headers }
        )
        .toPromise();

      if (response.success) {
        this.dailyIncome = response.data || [];
        // Summary is calculated in loadSales() after sales data is loaded
      } else {
        this.errorMessage = response.message || 'Failed to load daily income';
      }
    } catch (error: any) {
      this.errorMessage = error.error?.message || 'Failed to load daily income';
      console.error('Error loading daily income:', error);
    } finally {
      this.isLoading = false;
    }
  }

  calculateSummary(): void {
    const platformData = this.dailyIncome.filter(
      (d) => d.platform?.toLowerCase() === this.selectedPlatform.toLowerCase()
    );

    // Calculate all metrics directly from sales data for accuracy
    const platformSales = this.sales.filter(s => s.platform?.toLowerCase() === this.selectedPlatform.toLowerCase());

    this.totalOrders = platformSales.length;
    this.totalDeduction = platformSales.reduce((sum, s) => sum + (s.platformDeduction || 0), 0);
    this.totalDiscount = platformSales.reduce((sum, s) => sum + (s.discountAmount || 0), 0);
    this.totalFreebies = platformSales.reduce((sum, s) => sum + (s.freebies || 0), 0);
    this.packagingCharge = platformSales.reduce((sum, s) => sum + (s.packagingCharges || 0), 0);
    this.itemSubtotal = platformSales.reduce((sum, s) => sum + (s.billSubTotal || 0), 0);

    // Calculate monthly charges from platform charges
    const currentMonth = new Date(this.startDate).getMonth() + 1;
    const currentYear = new Date(this.startDate).getFullYear();
    const endMonth = new Date(this.endDate).getMonth() + 1;
    const endYear = new Date(this.endDate).getFullYear();

    this.totalMonthlyCharges = this.platformCharges
      .filter((pc) => {
        if (pc.platform !== this.selectedPlatform) return false;
        // Include charges that fall within the date range
        if (pc.year < currentYear || pc.year > endYear) return false;
        if (pc.year === currentYear && pc.year === endYear) {
          return pc.month >= currentMonth && pc.month <= endMonth;
        }
        if (pc.year === currentYear) {
          return pc.month >= currentMonth;
        }
        if (pc.year === endYear) {
          return pc.month <= endMonth;
        }
        return true;
      })
      .reduce((sum, pc) => sum + pc.charges, 0);

    // Calculate Total Net Payout = Item Subtotal + Packaging - Discount - Deduction - Monthly Charges
    // Note: If charges are negative (platform pays us), they will be added to payout (subtracting negative = adding)
    //       If charges are positive (we pay platform), they will be subtracted from payout
    this.totalPayout = (this.selectedPlatform === 'Swiggy' ? platformSales.reduce((sum, sale) => sum + (sale.payout ?? 0), 0)
      : this.itemSubtotal + this.packagingCharge - this.totalDiscount - this.totalDeduction) - this.totalMonthlyCharges;

    const ratingsSum = platformData.reduce(
      (sum, d) => sum + (d.averageRating || 0),
      0
    );
    const ratingsCount = platformData.filter((d) => d.averageRating > 0).length;
    this.averageRating = ratingsCount > 0 ? ratingsSum / ratingsCount : 0;
  }

  onDateRangeChange(): void {
    this.loadData();
  }

  toggleDeleteSection(): void {
    this.showDeleteSection = !this.showDeleteSection;
    this.deleteMessage = '';
  }

  async deleteSalesByDateRange(): Promise<void> {
    if (this.isWebSalesSelected) {
      this.deleteSuccess = false;
      this.deleteMessage = 'Web Sales records come from website orders and are not deletable from Online Sales Tracker.';
      return;
    }

    if (!confirm(`Are you sure you want to delete all ${this.selectedPlatform} sales from ${this.deleteStartDate} to ${this.deleteEndDate}? This action cannot be undone.`)) {
      return;
    }

    this.isDeleting = true;
    this.deleteMessage = '';
    this.deleteSuccess = false;

    try {
      const outletId = this.outletService.getSelectedOutletId();
      if (!outletId) {
        this.deleteSuccess = false;
        this.deleteMessage = 'Please select an outlet before deleting sales';
        this.isDeleting = false;
        return;
      }

      const params = new URLSearchParams({
        platform: this.selectedPlatform,
        startDate: this.deleteStartDate,
        endDate: this.deleteEndDate,
      });

      const headers = new HttpHeaders().set('X-Outlet-Id', outletId);

      const response: any = await this.http
        .delete(
          `${environment.apiUrl}/online-sales/bulk?${params.toString()}`,
          { headers }
        )
        .toPromise();

      if (response.success) {
        this.deleteSuccess = true;
        this.deleteMessage = response.message || `Successfully deleted ${response.deletedCount} sales`;
        // Reload data after deletion
        await this.loadData();
      } else {
        this.deleteSuccess = false;
        this.deleteMessage = response.message || 'Failed to delete sales';
      }
    } catch (error: any) {
      this.deleteSuccess = false;
      this.deleteMessage = error.error?.message || 'Failed to delete sales';
      console.error('Delete error:', error);
    } finally {
      this.isDeleting = false;
    }
  }

  toggleDailyIncome(): void {
    this.showDailyIncome = !this.showDailyIncome;
  }

  toggleOrderDetails(): void {
    this.showOrderDetails = !this.showOrderDetails;
  }

  toggleMonth(monthKey: string): void {
    if (this.collapsedMonths.has(monthKey)) {
      this.collapsedMonths.delete(monthKey);
    } else {
      this.collapsedMonths.add(monthKey);
    }
  }

  isMonthCollapsed(monthKey: string): boolean {
    return this.collapsedMonths.has(monthKey);
  }

  nextPage(): void {
    if (this.currentPage < this.totalPages) {
      this.currentPage++;
      window.scrollTo({ top: 0, behavior: 'smooth' });
    }
  }

  previousPage(): void {
    if (this.currentPage > 1) {
      this.currentPage--;
      window.scrollTo({ top: 0, behavior: 'smooth' });
    }
  }

  goToPage(page: number): void {
    this.currentPage = page;
    window.scrollTo({ top: 0, behavior: 'smooth' });
  }

  getGroupedDailyIncome(): { [key: string]: DailyIncome[] } {
    const grouped: { [key: string]: DailyIncome[] } = {};
    this.dailyIncome.forEach((income) => {
      // Use IST formatting for grouping
      const dateKey = formatIstDate(income.date, {
        month: 'short',
        year: 'numeric',
      });
      if (!grouped[dateKey]) {
        grouped[dateKey] = [];
      }
      grouped[dateKey].push(income);
    });
    return grouped;
  }

  getMonthTotal(
    monthData: DailyIncome[],
    field:
      | 'totalPayout'
      | 'totalOrders'
      | 'totalDeduction'
      | 'totalDiscount'
      | 'totalPackaging'
  ): number {
    return monthData.reduce((sum, item) => sum + item[field], 0);
  }

  getTotalItemsCount(items: OrderedItem[]): number {
    return items.reduce((sum, item) => sum + item.quantity, 0);
  }

  formatOrderedItems(items: any): string {
    if (!items) return 'N/A';

    if (typeof items === 'string') {
      return items;
    }

    if (Array.isArray(items)) {
      return items
        .map((item) => {
          if (typeof item === 'string') return item;
          return `${item.name || item.itemName || 'Item'} (${
            item.quantity || 1
          }x)`;
        })
        .join(', ');
    }

    if (typeof items === 'object') {
      return Object.entries(items)
        .map(([key, value]) => `${key}: ${value}`)
        .join(', ');
    }

    return String(items);
  }

  // Calculate Net Payout for individual order
  // Net Payout = Item Subtotal + Packaging - Discount - Deduction
  calculateOrderNetPayout(sale: OnlineSale): number {
    return sale.billSubTotal + sale.packagingCharges - (sale.discountAmount || 0) - sale.platformDeduction;
  }

  formatDate(date?: Date | string | number | null): string {
    if (date === null || date === undefined) return '-';

    if (typeof date === 'string') {
      const normalized = date.trim();
      if (!normalized || normalized.startsWith('0001-01-01')) return '-';
      const formatted = formatIstDateTime(convertToIst(normalized));
      return formatted === 'Invalid date' ? '-' : formatted;
    }

    if (typeof date === 'number' && (!Number.isFinite(date) || date <= 0)) {
      return '-';
    }

    const formatted = formatIstDateTime(convertToIst(date instanceof Date ? date : String(date)));
    return formatted === 'Invalid date' ? '-' : formatted;
  }

  getSaleDateTime(sale: OnlineSale): string {
    return this.formatDate(sale.orderAt || sale.createdAt);
  }

  formatCurrency(amount: number): string {
    return '₹' + amount.toFixed(2);
  }

  startEditingCustomerName(sale: OnlineSale): void {
    const saleId = sale._id || sale.id;
    this.editingCustomerNameId = saleId || null;
    this.editingCustomerNameValue = sale.customerName || '';
  }

  cancelEditingCustomerName(): void {
    this.editingCustomerNameId = null;
    this.editingCustomerNameValue = '';
  }

  async saveCustomerName(sale: OnlineSale): Promise<void> {
    const saleId = sale._id || sale.id;
    if (!saleId) {
      console.error('No sale ID found:', sale);
      return;
    }

    try {
      const response: any = await this.http
        .put(`${environment.apiUrl}/online-sales/id/${saleId}`, {
          customerName: this.editingCustomerNameValue
        })
        .toPromise();

      if (response.success) {
        // Update local data
        sale.customerName = this.editingCustomerNameValue;
        this.editingCustomerNameId = null;
        this.editingCustomerNameValue = '';
      } else {
        this.uiStore.error('Failed to update customer name: ' + response.message);
      }
    } catch (error: any) {
      this.uiStore.error('Error updating customer name: ' + (error.error?.message || 'Unknown error'));
      console.error('Update error:', error);
    }
  }

  async deleteSalesData(): Promise<void> {
    if (this.isWebSalesSelected) {
      this.uploadSuccess = false;
      this.uploadMessage = 'Web Sales records come from website orders and are not deletable from Online Sales Tracker.';
      return;
    }

    const confirmMessage = `Are you sure you want to delete all ${this.selectedPlatform} sales from ${this.startDate} to ${this.endDate}?\n\nThis will delete ${this.sales.length} order(s). This action cannot be undone!`;

    if (!confirm(confirmMessage)) {
      return;
    }

    this.isDeleting = true;
    this.errorMessage = '';
    this.uploadMessage = '';

    try {
      const params = new URLSearchParams({
        platform: this.selectedPlatform,
        startDate: this.startDate,
        endDate: this.endDate,
      });

      const response: any = await this.http
        .delete(`${environment.apiUrl}/online-sales/bulk?${params.toString()}`)
        .toPromise();

      if (response.success) {
        this.uploadSuccess = true;
        this.uploadMessage = `✅ ${response.message}\n\nYou can now upload your Excel file.`;

        // Reload data to show empty state
        await this.loadData();
      } else {
        this.uploadSuccess = false;
        this.uploadMessage = `❌ Delete failed: ${response.message}`;
      }
    } catch (error: any) {
      this.uploadSuccess = false;
      this.uploadMessage = `❌ Error deleting sales: ${
        error.error?.message || 'Unknown error'
      }`;
      console.error('Delete error:', error);
    } finally {
      this.isDeleting = false;
    }
  }

  exportToCSV(): void {
    const headers = [
      'Date',
      'Platform',
      'Order ID',
      'Customer',
      'Items',
      'Bill Total',
      'Payout',
      'Deduction',
      'Rating',
    ];

    const rows = this.sales.map((sale) => [
      this.getSaleDateTime(sale),
      sale.platform,
      sale.orderId,
      sale.customerName || 'N/A',
      this.getTotalItemsCount(sale.orderedItems),
      sale.billSubTotal.toFixed(2),
      sale.payout.toFixed(2),
      sale.platformDeduction.toFixed(2),
      sale.rating || 'N/A',
    ]);

    const csvContent = [
      headers.join(','),
      ...rows.map((row) => row.join(',')),
    ].join('\n');

    const blob = new Blob([csvContent], { type: 'text/csv' });
    const url = window.URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `${this.selectedPlatform}-sales-${this.startDate}-to-${this.endDate}.csv`;
    a.click();
    window.URL.revokeObjectURL(url);
  }

  // Platform Charges Methods
  loadPlatformCharges(): void {
    this.platformChargeService.getAllPlatformCharges().subscribe({
      next: (charges) => {
        this.platformCharges = charges;
      },
      error: (err) => {
        console.error('Error loading platform charges:', err);
      },
    });
  }

  getMonthName(month: number): string {
    const monthObj = this.months.find((m) => m.value === month);
    return monthObj ? monthObj.name : '';
  }

  getChargesByPlatform(): PlatformCharge[] {
    return this.platformCharges.filter(
      (c) => c.platform === this.selectedPlatform
    );
  }

  togglePlatformCharges(): void {
    this.showPlatformCharges = !this.showPlatformCharges;
  }

  openAddChargeModal(): void {
    if (this.isWebSalesSelected) {
      this.uiStore.error('Platform monthly charges are not applicable for Web Sales.');
      return;
    }

    this.isEditingCharge = false;
    this.currentChargeId = null;
    this.chargeFormData = {
      platform: this.selectedPlatform,
      month: new Date().getMonth() + 1,
      year: new Date().getFullYear(),
      charges: 0,
      chargeType: 'Commission',
      notes: '',
    };
    this.showChargeModal = true;
  }

  openEditChargeModal(charge: PlatformCharge): void {
    this.isEditingCharge = true;
    this.currentChargeId = charge.id!;
    this.chargeFormData = {
      platform: charge.platform,
      month: charge.month,
      year: charge.year,
      charges: charge.charges,
      chargeType: charge.chargeType,
      notes: charge.notes,
    };
    this.showChargeModal = true;
  }

  closeChargeModal(): void {
    this.showChargeModal = false;
    this.isEditingCharge = false;
    this.currentChargeId = null;
  }

  savePlatformCharge(): void {
    if (this.isEditingCharge && this.currentChargeId) {
      const updateRequest: UpdatePlatformChargeRequest = {
        charges: Number(this.chargeFormData.charges),
        chargeType: this.chargeFormData.chargeType,
        notes: this.chargeFormData.notes,
      };

      this.platformChargeService
        .updatePlatformCharge(this.currentChargeId, updateRequest)
        .subscribe({
          next: () => {
            this.uiStore.success('Platform charge updated successfully!');
            this.loadPlatformCharges();
            this.closeChargeModal();
          },
          error: (err) => {
            console.error('Error updating platform charge:', err);
            this.uiStore.error('Failed to update platform charge');
          },
        });
    } else {
      // Convert month and year to numbers (form binding makes them strings)
      const createRequest: CreatePlatformChargeRequest = {
        platform: this.chargeFormData.platform,
        month: Number(this.chargeFormData.month),
        year: Number(this.chargeFormData.year),
        charges: Number(this.chargeFormData.charges),
        chargeType: this.chargeFormData.chargeType,
        notes: this.chargeFormData.notes,
      };

      this.platformChargeService
        .createPlatformCharge(createRequest)
        .subscribe({
          next: () => {
            this.uiStore.success('Platform charge created successfully!');
            this.loadPlatformCharges();
            this.closeChargeModal();
          },
          error: (err) => {
            console.error('Error creating platform charge:', err);
            this.uiStore.error(err.error?.message || 'Failed to create platform charge');
          },
        });
    }
  }

  deletePlatformCharge(id: string): void {
    if (!confirm('Are you sure you want to delete this platform charge?'))
      return;

    this.platformChargeService.deletePlatformCharge(id).subscribe({
      next: () => {
        this.uiStore.success('Platform charge deleted successfully!');
        this.loadPlatformCharges();
      },
      error: (err) => {
        console.error('Error deleting platform charge:', err);
        this.uiStore.error('Failed to delete platform charge');
      },
    });
  }

  trackById(index: number, item: any): string { return item._id; }

  trackByObjId(index: number, item: any): string { return item.id; }

  trackByIndex(index: number): number { return index; }

  trackByKey(index: number, item: any): string { return item.key; }
}
