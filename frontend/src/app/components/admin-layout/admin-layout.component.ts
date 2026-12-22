import { Component, NgZone, OnDestroy, computed, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { RouterModule, Router } from '@angular/router';
import { AuthService } from '../../services/auth.service';
import { OutletService } from '../../services/outlet.service';
import { OutletSelectorComponent } from '../outlet-selector/outlet-selector.component';
import { AuthStore } from '../../store/auth.store';
import { getRoleNavigationItems } from '../../utils/role-navigation';

@Component({
  selector: 'app-admin-layout',
  standalone: true,
  imports: [CommonModule, RouterModule, OutletSelectorComponent],
  templateUrl: './admin-layout.component.html',
  styleUrls: ['./admin-layout.component.scss']
})
export class AdminLayoutComponent implements OnDestroy {
  currentUser$;
  selectedOutlet$;
  isMobileMenuOpen = false;
  activeDropdown: string | null = null;
  get isDashboard(): boolean {
    return this.router.url.split('?')[0].split('#')[0] === '/admin/dashboard';
  }
  private readonly authStore = inject(AuthStore);
  readonly roleNavigationItems = computed(() => {
    const existingRoutes = new Set(this.menuItems.flatMap(item =>
      item.children ? item.children.map(child => child.route) : [item.route]
    ));
    return getRoleNavigationItems(this.authStore.roles()).filter(item => !existingRoutes.has(item.route));
  });

  menuItems = [
    {
      icon: '🏠',
      label: 'Home',
      route: '/',
      active: false
    },
    {
      icon: '📊',
      label: 'Dashboard',
      route: '/admin/dashboard',
      active: false
    },
    {
      icon: '🍽️',
      label: 'Menu',
      active: false,
      children: [
        {
          icon: '📋',
          label: 'Menu Items',
          route: '/admin/menu'
        },
        {
          icon: '📁',
          label: 'Categories',
          route: '/admin/category/crud'
        },
        {
          icon: '🍔',
          label: 'Combo Meals',
          route: '/admin/combos'
        }
      ]
    },
    {
      icon: '💰',
      label: 'Finance',
      active: false,
      children: [
        {
          icon: '💵',
          label: 'Sales',
          route: '/admin/sales'
        },
        {
          icon: '💸',
          label: 'Expenses',
          route: '/admin/expenses'
        },
        {
          icon: '🏢',
          label: 'Operational Expenses',
          route: '/admin/operational-expenses'
        },
        {
          icon: '🧾',
          label: 'Cashier',
          route: '/admin/cashier'
        },
        {
          icon: '🛒',
          label: 'Counter Sale',
          route: '/admin/counter-sale'
        }
      ]
    },
    {
      icon: '👥',
      label: 'Staff',
      active: false,
      children: [
        {
          icon: '👔',
          label: 'Staff Management',
          route: '/admin/staff'
        },
        {
          icon: '🧭',
          label: 'User Roles',
          route: '/admin/user-roles'
        },
        {
          icon: '📝',
          label: 'Daily Performance',
          route: '/admin/daily-performance'
        },
        {
          icon: '📊',
          label: 'Staff Performance',
          route: '/admin/staff-performance'
        },
        {
          icon: '💰',
          label: 'Bonus Dashboard',
          route: '/admin/bonus-calculation'
        },
        {
          icon: '⚙️',
          label: 'Bonus Config',
          route: '/admin/bonus-configuration'
        },
        {
          icon: '🕐',
          label: 'Attendance',
          route: '/admin/attendance'
        }
      ]
    },
    {
      icon: '🏪',
      label: 'Operations',
      active: false,
      children: [
        {
          icon: '🍳',
          label: 'Kitchen Display',
          route: '/admin/kitchen-display'
        },
        {
          icon: '📦',
          label: 'Inventory',
          route: '/admin/inventory'
        },
        {
          icon: '🪑',
          label: 'Tables',
          route: '/admin/tables'
        },
        {
          icon: '📋',
          label: 'Reservations',
          route: '/admin/reservations'
        },
        {
          icon: '🚚',
          label: 'Delivery Zones',
          route: '/admin/delivery-zones'
        },
        {
          icon: '🏍️',
          label: 'Delivery Partners',
          route: '/admin/delivery-partners'
        },
        {
          icon: '📦',
          label: 'Auto Reorder',
          route: '/admin/auto-reorder'
        },
        {
          icon: '🎙️',
          label: 'Kitchen Stock Requests',
          route: '/admin/kitchen-stock-requests'
        },
        {
          icon: '🗑️',
          label: 'Wastage',
          route: '/admin/wastage'
        }
      ]
    },
    {
      icon: '📣',
      label: 'Marketing',
      active: false,
      children: [
        {
          icon: '🌐',
          label: 'Web Sales Center',
          route: '/admin/web-sales'
        },
        {
          icon: '🧾',
          label: 'Past Order Reconciliation',
          route: '/admin/web-sales'
        },
        {
          icon: '🎁',
          label: 'Offers',
          route: '/admin/offers'
        },
        {
          icon: '🏆',
          label: 'Loyalty',
          route: '/admin/loyalty'
        },
        {
          icon: '🎉',
          label: 'Happy Hours',
          route: '/admin/happy-hours'
        },
        {
          icon: '📅',
          label: 'Subscriptions',
          route: '/admin/subscriptions'
        },
        {
          icon: '👤',
          label: 'Customer Segments',
          route: '/admin/customer-segments'
        }
      ]
    },
    {
      icon: '📈',
      label: 'Analytics',
      active: false,
      children: [
        {
          icon: '📊',
          label: 'Business Analytics',
          route: '/admin/analytics'
        },
        {
          icon: '👁️',
          label: 'User Analytics',
          route: '/admin/user-analytics'
        },
        {
          icon: '📍',
          label: 'Customer Journey & Traffic',
          route: '/admin/customer-journey'
        },
        {
          icon: '🛒',
          label: 'Online Sales',
          route: '/admin/online-sale-tracker'
        },
        {
          icon: '💹',
          label: 'Profit Tracker',
          route: '/admin/online-profit-tracker'
        },
        {
          icon: '⏱️',
          label: 'KPT Analysis',
          route: '/admin/kpt-analysis'
        },
        {
          icon: '🏢',
          label: 'Branch Comparison',
          route: '/admin/branch-comparison'
        }
      ]
    },
    {
      icon: '🛠️',
      label: 'Tools',
      active: false,
      children: [
        {
          icon: '🧮',
          label: 'Price Calculator',
          route: '/admin/price-calculator'
        },
        {
          icon: '✨',
          label: 'AI Recipe Studio',
          route: '/admin/ai-recipe-studio'
        },
        {
          icon: '🏷️',
          label: 'Discount Mapping',
          route: '/admin/discount-mapping'
        },
        {
          icon: '📥',
          label: 'Export Reports',
          route: '/admin/reports'
        },
        {
          icon: '🧾',
          label: 'Zomato Sales & Payout Parser',
          route: '/admin/zomato-sales-payout-parser'
        },
        {
          icon: '🧾',
          label: 'Ownly Sales & Payout Parser',
          route: '/admin/ownly-sales-payout-parser'
        },
        {
          icon: '🧾',
          label: 'Swiggy Sales & Payout Parser',
          route: '/admin/swiggy-sales-payout-parser'
        },
        {
          icon: '📦',
          label: 'Hyperpure Purchase Parser',
          route: '/admin/hyperpure-purchase-parser'
        },
        {
          icon: '🍽️',
          label: 'Dine-In Sales & Audit',
          route: '/admin/dine-in-report'
        },
        {
          icon: '📢',
          label: 'Announcement',
          route: '/admin/announcements'
        }
      ]
    }
  ];

  // Profile dropdown state
  isProfileDropdownOpen = false;
  private clickHandler: ((event: Event) => void) | null = null;

  constructor(
    private authService: AuthService,
    private outletService: OutletService,
    private router: Router,
    private ngZone: NgZone
  ) {
    this.currentUser$ = this.authService.currentUser$;
    this.selectedOutlet$ = this.outletService.selectedOutlet$;

    // Close dropdowns when clicking outside
    if (typeof document !== 'undefined') {
      this.clickHandler = (event: Event) => {
        const target = event.target as HTMLElement;
        // Don't close if clicking on dropdown button or inside dropdown
        if (!target.closest('.nav-item-dropdown') && !target.closest('.profile-dropdown-container')) {
          this.ngZone.run(() => {
            this.closeDropdown();
            this.closeProfileDropdown();
          });
        }
      };
      document.addEventListener('click', this.clickHandler);
    }
  }

  ngOnDestroy(): void {
    if (this.clickHandler) {
      document.removeEventListener('click', this.clickHandler);
    }
  }

  toggleMobileMenu(): void {
    this.isMobileMenuOpen = !this.isMobileMenuOpen;
  }

  closeMobileMenu(): void {
    this.isMobileMenuOpen = false;
  }

  onLogout(): void {
    this.authService.logout();
    this.router.navigate(['/home']);
  }

  setActiveMenu(index: number): void {
    this.menuItems.forEach((item, i) => {
      item.active = i === index;
    });
  }

  toggleDropdown(label: string, event?: Event): void {
    if (event) {
      event.preventDefault();
      event.stopPropagation();
    }
    this.activeDropdown = this.activeDropdown === label ? null : label;
  }

  closeDropdown(): void {
    this.activeDropdown = null;
  }

  toggleProfileDropdown(event?: Event): void {
    if (event) {
      event.preventDefault();
      event.stopPropagation();
    }
    this.isProfileDropdownOpen = !this.isProfileDropdownOpen;
  }

  closeProfileDropdown(): void {
    this.isProfileDropdownOpen = false;
  }

  trackByIndex(index: number): number { return index; }
}
