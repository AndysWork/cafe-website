# Maa Tara Cafe — Comprehensive Application Documentation

> **Version:** 3.1 | **Last Updated:** October 23, 2026<br>
> **Stack:** Angular 19.2 + .NET 10 Azure Functions (Isolated Worker) + MongoDB Atlas
> **Domain:** Multi-outlet cafe management + online ordering platform

> **Recent Changes (July–October 2026):**
> - Wallet module removed from frontend/backend flows
> - Kitchen voice stock-out request workflow (speech-to-text submit + admin approval queue)
> - Kitchen order-level text-to-speech playback in Kitchen Display
> - Kitchen-only Google translation controls (custom selector-based integration)
> - Role-aware navbar visibility hardening on home and role dashboards
> - Grouped multi-role navbar: Home stays visible; permitted links appear once under Dashboards, Operations, Staff, and My Account. Empty groups are hidden. Staff/admin navigation uses the drawer below 1400px and compact desktop spacing at wider sizes, reserving room for Order Now, cart, notifications and profile. Guest/customer-only navigation retains its 1024px mobile breakpoint. Profile hover follows the same role-aware breakpoint; drawer menus remain tap/click controlled.
> - Dine-in QR/waiter order rounds, KOT workflow, item-level kitchen tracking, cashier settlement, reporting, and audit timeline
> - App orders mapped into Web Sales always expose `orderAt` as normalized IST wall-clock time through `OrderDateHelper.ToIstCreatedAt`. This preserves legacy IST timestamps and converts marked or inferred UTC timestamps once, keeping dashboard daily totals aligned with IST order-date filters without changing stored orders, prices or payments.
> - Request logging distinguishes cancellation signalled by the invocation token from unexpected failures. Client/host cancellation is logged at Information and rethrown; unexpected cancellations and other exceptions remain Error logs. The Functions host may still report a cancelled invocation as failed.

---

## Table of Contents

1. [Feature Catalogue (by User Role)](#1-feature-catalogue-by-user-role)
2. [Step-by-Step Feature Usage Guide](#2-step-by-step-feature-usage-guide)
3. [Tech Architecture](#3-tech-architecture)
4. [System Architecture](#4-system-architecture)
5. [ER Diagram](#5-er-diagram)
6. [Architectural Flaws & Recommendations](#6-architectural-flaws--recommendations)
7. [Current Status & Known Gaps](#7-current-status--known-gaps)

---

## 1. Feature Catalogue (by User Role)

### 1.1 Public (Unauthenticated) User

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Home Page** | Brand landing page with outlet locations (Leaflet map), testimonials, stats counter, featured categories |
| 2 | **Browse Menu** | View all menu items with category/subcategory filtering, dietary type badges (veg/non-veg/egg/vegan), price display |
| 3 | **Cart** | Add/remove items, adjust quantities, view subtotal/packaging charges (localStorage-based, no login needed) |
| 4 | **View Offers** | Browse active discount offers with codes, validity periods, and discount types |
| 5 | **Customer Reviews** | Read customer reviews and ratings |
| 6 | **Table Reservations** | Reserve a table by selecting date, time slot, party size, and special requests |
| 7 | **Subscription Plans** | Browse available meal subscription plans with pricing and benefits |
| 8 | **Public Stats** | View total orders served, menu item count, outlet count, average rating |
| 9 | **Register** | Create account with username, email, password, phone number |
| 10 | **Login** | JWT-based authentication with brute-force protection |
| 11 | **Forgot/Reset Password** | Email-based password reset with token link |

### 1.2 Registered Customer (Role: `user`)

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Place Orders** | Full checkout with delivery/pickup/dine-in options, scheduled orders (30 min – 7 days), coupon codes, delivery address management |
| 2 | **Payment** | Cash on Delivery (COD) or Razorpay online payment (credit/debit/UPI/net banking) |
| 3 | **Order Tracking** | View order history, real-time status tracking (pending → confirmed → preparing → ready → delivered), cancel orders |
| 4 | **Order Receipts** | Download PDF receipts for completed orders |
| 5 | **Wallet** | Removed (July 2026) |
| 6 | **Loyalty Program** | Earn points on orders, tiered rewards (Bronze/Silver/Gold/Platinum), redeem rewards for discounts |
| 7 | **Points Transfer** | Transfer loyalty points to other users by username |
| 8 | **Referral System** | Generate referral code, share with friends, earn bonus points when referral is applied |
| 9 | **Birthday Bonus** | Set birthday in profile, claim annual birthday bonus points |
| 10 | **External Order Claims** | Upload Zomato/Swiggy invoice screenshots to earn loyalty points on external orders |
| 11 | **Loyalty Card** | Digital loyalty card with QR code for in-store scanning |
| 12 | **Favorites** | Mark menu items as favorites for quick reordering |
| 13 | **Delivery Addresses** | Save multiple delivery addresses with labels, collector name/phone, set default |
| 14 | **Profile Management** | Edit name, email, phone, profile picture upload, change password |
| 15 | **Notifications** | Real-time in-app notifications for order status changes, loyalty points, offers, system alerts |
| 16 | **Reviews** | Submit ratings (1-5 stars) and written reviews after order completion |
| 17 | **Combo Meals** | View and order combo meal deals with savings display |
| 18 | **Happy Hour Deals** | Automatic discounts during happy hour time windows |
| 19 | **Delivery Fee Calculation** | Dynamic delivery fee based on delivery zone distance configuration |
| 20 | **Recommendations** | Recommendation endpoints exist; customer-facing recommendation UI is not currently wired |
| 21 | **Subscriptions** | Subscribe to meal plans, track active subscription, view included benefits |

### 1.3 Admin (Role: `admin`)

#### Menu & Product Management
| # | Feature | Description |
|---|---------|-------------|
| 1 | **Menu CRUD** | Create, edit, delete menu items with name, description, category, prices (shop/online/dine-in), dietary type, image upload |
| 2 | **Category/SubCategory CRUD** | Organize menu with categories and subcategories per outlet |
| 3 | **Bulk Menu Upload** | Upload menu items via Excel spreadsheet |
| 4 | **Category Upload** | Bulk upload categories via Excel |
| 5 | **Menu Item Variants** | Support for size/variant pricing per menu item |
| 6 | **Copy from Outlet** | Clone menu items from one outlet to another |
| 7 | **Toggle Availability** | Quick enable/disable menu items without deleting |
| 8 | **Combo Meal Management** | Create/edit combo meal deals with bundled items, discounts, and validity periods |
| 9 | **Happy Hour Management** | Configure time-based discounts with day-of-week rules and category targeting |

#### Financial Management
| # | Feature | Description |
|---|---------|-------------|
| 10 | **Sales Recording** | Record daily sales (cash/card/UPI/online), Excel upload, date range queries |
| 11 | **Sales Summary** | Aggregated sales analytics with revenue breakdown |
| 12 | **Expense Tracking** | Record expenses by type (inventory/salary/rent/utilities/maintenance/marketing/other), Excel upload |
| 13 | **Expense Analytics** | Hierarchical expense breakdown, category analysis, date range filtering |
| 14 | **Operational Expenses** | Track monthly costs with expected vs actual inputs per category; calculations are based on actual values |
| 15 | **Cashier Module** | Quick point-of-sale recording with sales item types and payment method tracking |
| 16 | **Cash Reconciliation** | Daily cash/coin/online counting vs expected, deficit tracking, opening/closing balance management |
| 17 | **Online Sales Tracker** | Record Zomato/Swiggy orders with platform commission, payout, discount, GST tracking |
| 18 | **Online Profit Tracker** | Analyze per-order profitability after platform deductions and operational costs |
| 19 | **Platform Charges** | Track monthly charges from delivery platforms (Zomato/Swiggy) |
| 20 | **GST Reports** | Generate GST summary and GSTR-1 export |
| 21 | **Report Export** | Export sales, expenses, orders, and profit/loss reports as downloadable files |

Operational costs use seven manually entered actuals: Staff Salary (expected ₹80,000), Rent
(₹32,000), Electricity (₹10,000), Internet + CCTV (₹2,000), Cleaning (₹10,000),
Promotions (₹4,000), and EMI (₹22,000). Expected values remain editable. Monthly totals
sum actual values; no category is populated from other expenses.

**View Expenses:** In Expense Management, use the View Expenses tab to select an inclusive
date range and an expense source. It shows totals by type and source, record counts, daily
average, and individual records with notes. It excludes operational costs and uses all pages
of daily expenses for the selected outlet.

**Historical operational-cost migration:** This permanently removes discontinued categories,
replaces old expected values, and recalculates stored totals, affecting financial reports.
Retained categories keep their actual amounts. Take and verify a database backup first, and
pause operational-expense writes while running the migration. Configure `Mongo__ConnectionString`
and `Mongo__Database` as environment variables without committing credentials. From the repository
root, review the dry-run record count and before/after totals:

```powershell
dotnet run --project .\tools\OperationalCostMigration\OperationalCostMigration.csproj
```

After confirming the backup and dry-run results, apply with:

```powershell
dotnet run --project .\tools\OperationalCostMigration\OperationalCostMigration.csproj -- --apply --confirm-backup
```

The migration skips already migrated records and detects concurrent edits. If interrupted or a
conflict occurs, review the reported count and run the dry run again before retrying. Until migration
is applied, some reports that read stored totals directly can differ from the updated expense screens.

#### Pricing Tools
| # | Feature | Description |
|---|---------|-------------|
| 22 | **Pricing review** | Review outlet-specific legacy prices and publish Cafe and Aggregator prices from a saved draft |
| 23 | **Price Calculator** | Calculate recommended prices per item using recipe costs, overhead allocation, and a markup on making cost |
| 24 | **KPT Analysis** | Kitchen Preparation Time analysis from online delivery data for operational efficiency |
| 25 | **Discount Mapping** | Map and manage discount coupons from delivery platforms with activation/deactivation |
| 26 | **Overhead Costs** | Define hourly/daily/monthly overhead costs (rent, utilities, etc.) auto-allocated to menu pricing |

#### Inventory & Supply Chain
| # | Feature | Description |
|---|---------|-------------|
| 27 | **Inventory Management** | Track ingredient stock levels with min/max thresholds, stock-in/stock-out/adjust operations |
| 28 | **Stock Alerts** | Automatic alerts for low stock, out of stock, expiring, and overstock conditions |
| 29 | **Ingredient Management** | CRUD for ingredients with market price tracking, categories, unit management |
| 30 | **Recipe Management** | Define ingredient recipes per menu item with quantity, unit, wastage factor — auto-calculates making cost |
| 31 | **Price History** | Track ingredient price changes over time with source attribution |
| 32 | **Auto Price Update** | Settings and refresh controls exist, but market-price providers are placeholders and the scheduled trigger is disabled |
| 33 | **Frozen Items** | Track frozen inventory (packets, weights, per-piece pricing), Excel upload, sync to main inventory |
| 34 | **Auto Reorder** | Generate purchase orders automatically when stock falls below the reorder threshold |
| 35 | **Purchase Orders** | Review generated orders and update their status; supplier names are free text, with no supplier directory or full procurement workflow |
| — | **Hyperpure Purchase Parser** | Review text-based Hyperpure delivery PDFs, maintain separate supplier stock and transfer it to main inventory |

#### Staff & HR Management
| # | Feature | Description |
|---|---------|-------------|
| 36 | **Staff CRUD** | Full employee management with personal info, employment details, salary, bank details, multi-outlet assignment |
| 37 | **Daily Performance Entry** | Record staff daily metrics: in/out time, working hours, orders prepared, good/bad orders, refunds — with multi-shift support |
| 38 | **Staff Performance Dashboard** | Aggregate performance analytics with date range filtering and bonus summaries |
| 39 | **Bonus Dashboard** | Calculate and view staff bonuses based on configured rules |
| 40 | **Bonus Configuration** | Create flexible bonus rules: overtime hours, undertime, snacks preparation, bad orders, good ratings, refund deductions — with per-unit/per-hour/percentage/fixed calculations |
| 41 | **Attendance** | Clock in/out tracking, daily attendance status (present/absent/half-day/late/leave), working hours calculation |
| 42 | **Leave Management** | Submit/approve/reject leave requests (sick/casual/earned/unpaid) with date range and reason tracking |

#### Operations
| # | Feature | Description |
|---|---------|-------------|
| 43 | **Kitchen Display System** | Real-time order queue for kitchen staff with status updates and kitchen stats |
| 44 | **KOT Printing** | Generate Kitchen Order Tickets for order preparation |
| 45 | **Delivery Zones** | Configure distance-based delivery zones with fees, free delivery thresholds, estimated delivery times |
| 46 | **Delivery Partners** | Manage delivery riders (name, phone, vehicle), assign to orders, track delivery completion |
| 47 | **Table Reservations Admin** | View and manage all customer reservations, update status (confirmed/seated/completed/cancelled/no-show) |
| 47a | **Stale Cancelled Table Cleanup** | On the Tables → Live Floor page, admins can preview and close sessions whose linked rounds are all cancelled and have no payment activity; concurrent changes are skipped |
| 48 | **Wastage Tracking** | Record daily wastage with items, values, and reasons (expired/damaged/overproduction/returned) |
| 49 | **Multi-Outlet Management** | Create/manage multiple outlets with individual settings (operating hours, tax rates, delivery radius, order types) |
| 50 | **Outlet Selector** | Switch between outlets — all data automatically scoped to selected outlet |

#### Customer & Marketing
| # | Feature | Description |
|---|---------|-------------|
| 51 | **Offer Management** | Create percentage/flat/BOGO offers with codes, validity periods, usage limits, category targeting |
| 52 | **Loyalty Admin** | View all loyalty accounts, create/edit/delete rewards, view redemption history |
| 53 | **External Claim Review** | Review customer Zomato/Swiggy invoice claims — approve/reject with optional point override and admin notes |
| 54 | **Customer Segments** | Auto-segment customers (new/regular/VIP/dormant/at-risk) based on order history, spending patterns |
| 55 | **Subscription Plans Admin** | Create/manage meal subscription plans with pricing, duration, benefits, included items |

#### Analytics & Reporting
| # | Feature | Description |
|---|---------|-------------|
| 56 | **Business Dashboard** | Overview analytics with revenue trends, order volumes, popular items, peak hours |
| 57 | **User Analytics** | Track user behavior — page views, feature usage, session duration, cart analytics, API response times |
| 58 | **Branch Comparison** | Compare performance metrics across outlets side-by-side |

#### Security & Administration
| # | Feature | Description |
|---|---------|-------------|
| 59 | **User Management** | View all users, promote/demote roles, toggle active status |
| 60 | **API Key Management** | Generate, rotate, revoke API keys for external integrations |
| 61 | **Audit Logs** | View security audit trail — auth events, data access, security alerts — with CSV export |
| 62 | **CSRF Protection** | Token-based CSRF protection for state-changing operations |
| 63 | **Database Backup** | Manual and scheduled (timer trigger) database backup to Azure Blob Storage |
| 64 | **Dine-In Order Workflow** | Waiter station for table orders, plus a waiter approval queue for customer QR orders before kitchen dispatch |

### 1.4 Kitchen Roles (Roles: `cook`, `chef`, `sous-chef`)

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Kitchen Staff Dashboard** | Period-wise kitchen performance dashboard (day/week/month/year) with shift metrics and ratings |
| 2 | **Kitchen Display System** | Real-time board with order buckets (pending/confirmed/preparing/ready/out-for-delivery) |
| 3 | **Order Lifecycle Controls** | Confirm, approve/start, ready, delivered transitions from kitchen UI |
| 4 | **Pre-Ready Checklist** | Mandatory checklist modal before marking orders ready |
| 5 | **KOT Preview/Print** | On-demand kitchen order ticket generation and print window |
| 6 | **Order-Level TTS** | Speak full order summary using browser speech synthesis (order-level action) |
| 7 | **Voice Stock-Out Request (STT)** | Web speech capture or typed request routed to admin approval queue |
| 8 | **Kitchen Translation Selector** | Language switch support on kitchen screens using Google Translate cookie-based flow |
| 9 | **Takeaway Parcel Cards** | Takeaway orders show a **TAKEAWAY · PACK AS PARCEL** banner, token, and the waiter to hand over to; the action reads **Packed & Ready** and notifies the waiter |

### 1.5 Manager (Role: `manager`)

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Manager Dashboard** | Shared responsive Admin command-center view with assigned-outlet sales, expenses, item analytics, stock alerts, attendance, kitchen, tables, and delivery summaries |
| 2 | **Operations Board** | Unified tabs for kitchen, delivery, parcel assignments, and escalation actions |
| 3 | **Partner Reassignment** | Reassign delivery partners for active delivery orders |
| 4 | **Urgent Marking / Resend** | Mark deliveries urgent and resend delivery notifications |
| 5 | **Parcel Task Assignment** | Assign point-to-point parcel tasks with route quote and round-trip support |

The Manager dashboard uses the same desktop/mobile presentation, date filters, and CSV export as the Admin dashboard. It refreshes every 30 seconds while visible and healthy, and when returning to the tab. Operations, table settlement, kitchen, counter sales, dine-in reports, personal attendance, and payslip links use Manager-accessible routes.

Dashboard data is read-only and restricted to active outlets assigned to the account or a valid linked staff profile. `GET /api/manage/dashboard/outlets` supplies the authorized branch selector; `GET /api/manage/dashboard/range` reads the selected outlet through `X-Outlet-Id` (or authorized default outlet). Missing assignments show an explicit error rather than loading unscoped data. Kitchen/delivery board and table-floor dashboard reads also validate Manager outlet access.

This does not grant Admin permissions or broaden existing financial, catalog, or inventory edit endpoints. Menu/stock, payment-reconciliation, and staff-management alerts remain visible but require Admin review; Admin-only order-detail links and notification diagnostics are not shown. Sales retain the existing recorded-payout-plus-offline definition, including Web Sales once. Historical costs remain unavailable rather than estimating contribution. The new API endpoints require the updated backend to be deployed; frontend changes alone cannot enable the shared Manager dashboard.

### 1.6 Delivery Partner (Roles: `partner`, `delivery-partner`)

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Partner Dashboard** | Shift status, active orders, trip logs, and payout summary views |
| 2 | **Shift Lifecycle** | Start/end shift with odometer capture and validation |
| 3 | **Trip Logging** | Delivery/parcel trip logging with start-end points and distance |
| 4 | **Order Pickup/Delivery** | Pickup assigned orders and complete delivery status actions |
| 5 | **COD Confirmation** | Confirm cash-on-delivery collection with amount and reference |
| 6 | **Parcel Acceptance/Completion** | Accept assigned parcel tasks and mark completion |
| 7 | **Mobile Delivery View** | Mobile-oriented partner workflow screen for in-field operations |

### 1.7 Waiter (Role: `waiter`)

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Waiter Station** | Select an available or occupied table, build an order round with variants/add-ons, and send it directly to the kitchen |
| 2 | **QR Order Approval** | Review customer-submitted QR orders, edit items/quantities/notes while pending, then approve them for kitchen/KOT dispatch or reject them with a reason |
| 3 | **Active Table Rounds** | Review non-cancelled rounds for the selected active session, request a duplicate KOT print, or cancel a KOT before kitchen preparation starts; cancellations enqueue a kitchen slip. Cancelling every round closes an unpaid session and frees the table; remaining rounds or payment activity keep it open |
| 4 | **Item Service Tracking** | View kitchen progress for each round item and mark ready items served |
| 5 | **KOT Printing** | Approved QR orders and waiter-entered rounds receive per-outlet daily KOT numbers and are dispatched through the configured thermal printer outbox. Printer setup: [print-bridge/README.md](print-bridge/README.md) |
| 6 | **Waiter Takeaway (Parcel)** | **Takeaway** tab: take a parcel order with customer name/phone, choose *Paid now* (cash/UPI) or *Pay at handover*, track packing status, collect payment, and hand the parcel over. See [§4.2.3](#423-waiter-takeaway-parcel-flow) |
| 7 | **Bluetooth Bill Printing (Takeaway)** | Connect a Bluetooth thermal printer to the waiter's phone; takeaway bills print automatically when payment is recorded and/or at handover, plus a **Print bill** button on every parcel. See [§4.2.5](#425-bluetooth-bill-printing-from-staff-devices) |

### 1.8 Cashier (Role: `cashier`)

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Dine-In Payment Desk** | Confirm pending customer cash/UPI requests or record a cash/UPI payment directly for an active table; partial balances remain open and fully paid tables close automatically. The desk refreshes every 15 seconds |
| 2 | **Bluetooth Bill Printing (Dine-In)** | Connect a Bluetooth thermal printer to the cashier device; the consolidated table bill prints when a table asks for the bill and/or when it is fully settled, plus a **Print bill** button on every table. See [§4.2.5](#425-bluetooth-bill-printing-from-staff-devices) |

### 1.9 Dine-In Reporting (Roles: `admin`, `manager`)

| # | Feature | Description |
|---|---------|-------------|
| 1 | **Sales Summary** | Review session count, billed amount, collected amount, outstanding balances, and confirmed totals by payment method for an outlet and date range |
| 2 | **Session Audit Timeline** | Inspect session timeline events and recorded order item status changes, including actor and timestamp |

---

## 2. Step-by-Step Feature Usage Guide

### 2.1 Customer Journey

#### Browsing & Ordering
1. **Visit the app** → Land on home page with outlet info, map, and stats
2. **Browse Menu** → Click "Menu" in navbar → Filter by category/subcategory → View dietary badges and prices
3. **Add to Cart** → Click "Add to Cart" on a menu item → Adjust quantity → Cart icon shows badge count
4. **View Cart** → Click Cart icon → Review items, adjust quantities, see subtotal with packaging charges
5. **Checkout** → Click "Proceed to Checkout" (requires login) → Choose order type:
   - **Delivery:** Select/add delivery address → Delivery fee calculated by zone
   - **Pickup:** Select outlet for pickup
   - **Dine-in:** Enter table number
   - **Dine-in QR:** Scan the table QR to join that table's active session from any device, place an order round, then wait for a waiter to approve it before kitchen dispatch
6. **Schedule Order (Optional)** → Toggle "Schedule for Later" → Pick date and time (30 min to 7 days ahead)
7. **Apply Discounts** → Enter coupon code → Apply loyalty points
8. **Pay** → Choose COD or Razorpay (credit/debit/UPI/net banking)
9. **Track Order** → Go to "Orders" → View status progression: Pending → Confirmed → Preparing → Ready → Delivered
10. **Review** → After delivery, submit star rating and written review
11. **Download Receipt** → Click "Download PDF" on completed order

#### Loyalty Program
1. **View Account** → Click "Loyalty Points" → See current points, tier, transaction history
2. **Earn Points** → Points auto-awarded on order completion
3. **Redeem Rewards** → Go to "Rewards" tab → Browse available rewards → Click "Redeem" (deducts points)
4. **Referral** → Go to "Referral" tab → Copy your referral code → Share with friends
5. **Apply Referral** → Enter friend's referral code → Both earn bonus points
6. **Birthday** → Go to "Card" tab → Set your birthday → Claim birthday bonus annually
7. **External Claims** → Go to "Claims" tab → Click "+ New Claim" → Select Zomato/Swiggy → Enter total amount → Upload invoice screenshot → Submit → Wait for admin approval

#### Wallet
Wallet functionality has been removed from the product (July 2026).

#### Profile & Addresses
1. **Edit Profile** → Click username → "Edit Profile" → Update name, email, phone, upload picture
2. **Change Password** → Profile → "Change Password" → Enter current and new password
3. **Manage Addresses** → Profile → "Addresses" → Add new address with label, full address, collector details → Set default

### 2.2 Admin Journey

#### Dashboard Command Center
- **Desktop:** branch, IST date-range and comparison controls; nine KPI cards; source/status breakdown; kitchen, table, delivery and attendance panels; prioritized Action Center and Quick Actions; searchable item analytics with category/source filters and CSV export; latest app orders with search and status filters.
- **Mobile:** blue two-selector header, four primary KPIs, compact financial/operational summaries, Action Center first, four quick links, source breakdown, expandable operational panels and an item-quantity sparkline. Use **Live Orders** to open the full order workspace.
- Sales, item analytics and latest orders follow **Today / Last 7 / Last 30 / Last 90 Days**, using IST boundaries. Operations, outstanding table dues, attendance and alerts describe the current outlet state. Both dashboards refresh every 30 seconds while visible and when returning to the tab, or explicitly with Refresh. Failed optional sources show an unavailable warning rather than fabricated healthy values.
- During a refresh, the last loaded dashboard remains visible with a refreshing indicator; changing outlets hides the previous outlet's figures until the new data is loaded. Table-floor dues batch their linked order reads while continuing to recalculate from current rounds.
- **Cash Collection / UPI Collection** are visible on desktop and mobile in both dashboards, using the same read-time report as Web Sales (`GET /manage/reports/order-period-collection`). They follow the selected IST order-date range and outlet, not the receipt/reconciliation date or Daily Cash Reconciliation till counts. Confirmed dine-in split payments are counted once per resolved session; pending payments are excluded. Corrected order totals/payment methods and reconciled session payments are recalculated on each report read. Other/unallocated amounts and unknown collection amounts are disclosed separately, not silently counted as Cash/UPI. Switching range/outlet clears old totals immediately; loading or failure displays a dash, never a fabricated zero. Managers can only read collections for an active assigned outlet; no reconciliation/write permissions are added.
- **Custom dates:** select Custom dates, choose From/To and use **Apply dates** on either dashboard. Both boundaries are inclusive IST dates; the selected range drives sales, expenses, app/item analytics, latest orders, Cash/UPI collections, and CSV filenames. Comparisons use the immediately preceding equal-length period. Missing/invalid dates, a reversed range, or dates outside the supported comparison boundaries show an error without changing the last applied figures. Editing dates does not apply them until submitted; outlet changes and automatic refresh retain an applied custom range. Choose a preset to return to a rolling range. Finance reads cover the selected and comparison periods without the historical 5,000-record cap. Order reads include the selected period plus older orders needed for current operations and reconciliation; all pages are loaded and a later-page failure is reported rather than displaying incomplete figures. Live operations, tables, staffing and stock still describe the current state.
- **Net Sales** retains the existing recorded-payout basis: online payouts (including Web Sales once) plus recorded offline sales. Sales Records and Avg. Sale Value use those records, not app-order counts. App discounts/refunds and paid-app value have their own scope; paid-app value excludes consolidated dine-in bills. Gross Contribution is unavailable because historical item costs are not tracked.
- **Business Analytics:** Expense Analytics includes actual monthly operational costs in the All Expenses total, prorated by the number of selected calendar days in each month. Its operational cost breakdown is separate from the recorded-expense categories, payment methods, trends, and growth. Online and Earnings Analytics include recorded Zomato and Swiggy sales and retained Zomato report orders for the selected outlet and dates. Both show Web Sales as non-cancelled app orders across dine-in, takeaway, phone, website and other channels, using order totals including unpaid orders; it is not a collections total. Earnings P&L uses recorded offline sales plus app order totals and platform payouts, less expenses; reconciliation collections are shown separately and are not added to P&L. If an app order is also entered as an offline sale, both records are counted. Current and comparison periods use the same basis and load all pages of recorded sales and expenses. Zomato report orders are deduplicated against recorded orders per outlet; missing settlements contribute no payout until available. Report-level Zomato additions and deductions apply only when the complete report period is selected, as on the dashboard. Earnings deducts prorated monthly platform charges once as expenses. Online Analytics displays payouts after those charges. Do not separately enter a report deduction again as a monthly platform charge. Historical platform orders appear only when their dates are included in the selected range.
- Item quantities and values come from non-cancelled app-order items before order-level discounts or settlement. Imported platform/offline item prices are not estimated. Catalog categories fill missing order-item categories. CSV includes all matching items, not just the visible rows.
- Kitchen alerts use the existing 20-minute SLA; delivery delays use requested delivery deadlines. Attendance coverage means recorded attendance, not an inferred staffing requirement. Action links open the corresponding authorized workspaces.
- **Expense Insights** stays visible below Quick Actions in the desktop sidebar (stacked after item analytics on mobile) for both Admin and Manager dashboards. It follows the main date range and comparison controls, with totals, daily average, record count, category shares, and largest expense. Expense links retain role-specific access. The former sales/customer-insight and detailed all-time/six-month disclosures have been removed from both dashboards.

#### Initial Setup
1. **Login** → Use admin credentials → Redirected to admin dashboard
2. **Create Outlets** → Profile dropdown → "Manage Outlets" → Create outlet with name, address, contact, settings
3. **Select Outlet** → Use outlet selector (top-right dropdown) → All subsequent data scoped to selected outlet
4. **Clean stale cancelled tables** → Tables → Live Floor → **Check cancelled sessions** → review eligible table/rounds → **Close these sessions**. This only closes sessions with all rounds cancelled, no linked orders missing, no payment activity, and no active payment; the action is logged in the session timeline.

#### Pause or Resume Outlet Ordering
In **Manage Outlets**, use the independent On/Off controls on each outlet card, or edit the outlet's settings:

| Control | New orders affected | API setting |
|---------|---------------------|-------------|
| Online delivery | Customer delivery orders | `acceptsOnlineOrders` |
| Takeaway | Customer pickup orders | `acceptsTakeaway` |
| Dine-in (QR and waiter) | New QR ordering sessions and new rounds, including additions to existing sessions | `acceptsDineIn` |
| Counter sales | New walk-in counter invoices | `acceptsCounterSales` |

- Only admins can change these settings. Each channel is independent; pausing delivery does not pause pickup, QR/waiter dine-in, or counter sales.
- The server checks the current persisted outlet settings (bypassing its single-outlet cache) before accepting new orders. A paused channel returns HTTP **409 Conflict** with an explanatory error, including for staff/admin order entry.
- Already submitted orders remain accessible: QR approvals/rejections, KOT printing, kitchen processing, serving, invoice reprints, billing, payments, and settlement continue normally. New rounds are blocked while dine-in is paused.
- Existing reservation check-in/seating can still provision a table session, but that session cannot accept new orders while dine-in ordering is paused.
- Pausing ordering does not deactivate the outlet or hide its menu. Opening-hour, item-availability, and table/session rules still apply.
- Existing outlets default to counter sales enabled when the new setting is absent; existing channel settings are preserved. No data migration is required.
- Ordering screens refresh availability when opened. An already-open screen may display older state; server validation still rejects new submissions after a pause. Reopen/refresh the screen after resuming.
- The existing admin `PUT /api/outlets/{id}` saves settings; when supplying `settings`, send the complete settings object because it replaces the stored object. Request examples are in [OutletOrdering.http](api/OutletOrdering.http).

#### Menu Setup
1. **Create Categories** → Menu → Categories → Click "Add Category" → Enter name → Save
2. **Create SubCategories** → Categories page → Select category → "Add SubCategory"
3. **Add Menu Items** → Menu → Menu Items → "Add Item" → Fill name, description, category, subcategory, prices (shop/online/dine-in), making price, packaging charge, dietary type → Upload image → Save
   - Category and subcategory labels decode stored HTML entities as plain text throughout Menu Management and the customer menu (for example, `Breakfast &amp; Wellness` displays as `Breakfast & Wellness`).
4. **Bulk Upload** → Menu → Upload → Download Excel template → Fill rows → Upload
5. **Create Combos** → Menu → Combo Meals → "Create Combo" → Select items → Set combo price → Set validity → Save
6. **Toggle Availability** → Menu Items → Click availability toggle on any item

#### Daily Operations
1. **Create Table QR Codes** → Open Table Management → Generate or rotate a table's QR credential → Download or print the displayed QR code
2. **Waiter Station** → Open Staff → Waiter Station → Select a free or occupied table → Enter the customer name (optional; existing table customer is retained) → Add items/variants/add-ons → Send order to kitchen. The authenticated waiter's name is stored separately.
   Tables with a requested final bill remain visible as **Open tab · Bill requested** until settlement. Their rounds can still be reviewed and served; new items remain blocked until a manager reopens ordering. After settlement, the table returns to **Free** on the next floor refresh.
3. **QR Approval** → Waiter Station → QR approvals → Review or edit a pending customer order → Approve and send to kitchen, or reject with a reason
4. **Manage KOTs** → Select an occupied table to view its rounds → Request a duplicate print, or cancel an eligible KOT with a reason before preparation begins
5. **Kitchen Display** → Operations → Kitchen Display → Confirm and start a round → Mark each dine-in item ready; complete the checklist when the final item is marked ready
6. **Serve Items** → Waiter Station → Select the occupied table → Mark each ready item served
7. **Cashier Settlement** → Dine-In Payments → Confirm a pending request or record a payment against an active table balance; partial payments retain the outstanding balance and the table closes when fully paid. Bills print on the device's Bluetooth printer when configured ([§4.2.5](#425-bluetooth-bill-printing-from-staff-devices))

8. **Dine-In Report** → Admin → Reports → Dine-In Sales & Audit → Select a date range to review sales, balances, payment methods, and audit events
9. **Record Sales** → Finance → Sales → "Add Sale" → Enter items, amounts, payment method, date → Save
10. **Record Expenses** → Finance → Expenses → "Add Expense" → Select type, enter amount, payment method → Save
11. **Cash Reconciliation** → Finance → Cashier → End of Day → Enter counted cash/coins/online → Compare to expected → Record deficit/surplus
12. **Daily Performance** → Staff → Daily Performance → Select staff → Enter shift times, orders prepared, good/bad counts, refunds → Save

Dine-in orders have zero platform charge, including generic order creation, Admin edits, historical order entry, and item cancellations. Individual item cancellations update both the order and its linked table-session totals without changing recorded collections. Dine-In Payments and the live table floor calculate dues from current order rounds, excluding cancelled rounds and retaining session discounts and payments; this also displays correct balances for previously stale sessions without a data-repair write. If cancellation saves but session synchronization fails, the API explicitly reports the partial failure: refresh the bill before payment and do not repeat the cancellation.

#### Staff Management
1. **Add Staff** → Staff → Staff Management → "Add Employee" → Fill personal info, position, employment type, salary → Assign to outlet(s) → Save
2. **Mark Attendance** → Staff → Attendance → Select staff → Clock In → At end of shift → Clock Out
3. **Leave Request** → Staff → Attendance → "Leave Requests" tab → View pending → Approve/Reject with notes
4. **Configure Bonuses** → Staff → Bonus Config → "Create Configuration" → Add rules (overtime rate, bad order deduction, etc.) → Set applicable positions → Activate
5. **Calculate Bonuses** → Staff → Bonus Dashboard → Select date range → View per-staff bonus breakdown

#### Inventory
1. **Add Ingredient** → Operations → Inventory → "Add Item" → Enter name, category, unit, min/max stock, supplier → Save
2. **Stock In** → Inventory → Select item → "Stock In" → Enter quantity, purchase price → Save
3. **Stock Out** → Inventory → Select item → "Stock Out" → Enter quantity, reason → Save
4. **Define Recipe** → Tools → Price Calculator → Select menu item → Add ingredients with quantities → Save recipe
5. **Auto Reorder Setup** → Operations → Auto Reorder → Items below reorder level auto-generate purchase orders
6. **Review Alerts** → Inventory → "Alerts" tab → Resolve low stock / expiring alerts
7. **Hyperpure Purchase Parser** → Tools → Select an outlet and upload a text-based Hyperpure delivery PDF (up to 5 MB and 10 pages). The upload assumes the full quantities on the challan were received. Review the automatic item and unit suggestions and document warnings; resolve any uncertain items before approving the entire purchase with one action. Tray units are supported, but their stock conversion may require review. A delivery challan is not a tax invoice.

   Approval records separate Hyperpure stock and tax-inclusive costs without increasing main inventory. Use the **Hyperpure Inventory** tab to transfer available stock to an existing main inventory item with the same unit. Transfers debit Hyperpure stock and credit main inventory atomically; purchase history retains document details. Delete a challan from purchase history only while all its batches are untouched; this reverses its stock and permits re-upload. Deletion retains stock movement audit entries and does not support earlier imports recorded in main inventory. Duplicate supplier orders and PDFs cannot be received twice, even across outlets. If a purchase or transfer is interrupted, check its status and retry only the identical saved request. A MongoDB replica set or sharded deployment supporting transactions is required. Scanned/image-only documents are not supported.

   The **Transfers** tab lists available stock and completed outlet transfers, and moves one selected stock item immediately after confirmation; there is no separate approval queue. **Price Insights** compares tax-inclusive unit costs from the latest two distinct recorded purchases by document date, keeping units and legacy main-inventory receipts separate. Items with only one purchase have no comparison. Searches in purchase history cover the current page; inventory and price searches cover the loaded outlet data. Inventory can also be filtered by stock availability.

   Select purchases on the current history page to delete them individually as a batch, or select Hyperpure stock items and choose **Transfer selected** to enter a matching main-inventory target and quantity for each. Batches require confirmation and report each result; valid items are processed separately, so earlier successes are not rolled back if another item fails. If an outcome is unknown, processing stops and later items are not attempted. Refresh purchase history before retrying a deletion; for transfers, check the saved pending transfer status and retry only the same request if needed. If the page is closed or the outlet changes during a batch, review the original outlet's history and pending transfer before selecting remaining items again. Batch selections and result lists are not retained across reloads. Selected purchases, stock, transfer history and price insights can be exported as CSV; purchase and transfer history selection is limited to the currently loaded page.

Recipe Calculator and AI Recipe Studio use the global **Opex Contribution (%)**
in Recipe Settings (`opexThreshold` remains the API/database field for compatibility).
This is the planned share each item contributes toward operating expenses, not an
allocation of actual expenses. Cafe contribution = Cafe price × Opex percentage;
aggregator contribution = estimated net payout × Opex percentage. No historical
sales, dashboard reports or monthly expenses are fetched for these calculations.
Profit is the remaining amount after direct costs and that contribution.
Recommended Cafe price = direct cost / (1 - target margin - Opex share);
recommended aggregator price additionally divides by (1 - aggregator deduction).
Percentages in these formulas are fractions. Prices round upward to the next paisa.
Each target margin plus Opex percentage must be below 100%; missing settings leave
recommendations unavailable, while an explicit zero contribution is valid.
These estimates do not change making costs or automatically publish prices.

Outlet-list metadata refreshes do not reset the recipe or restart requests; outlet-specific
data reloads only when the selected outlet ID changes.

#### AI Recipe Studio

Open **Tools → AI Recipe Studio** (`/admin/ai-recipe-studio`) to generate recipes
for an existing item in the selected outlet's menu. Select the menu item first;
Recipe Concept is optional additional guidance, alongside cuisine, category, dietary
preferences, yield, cooking method and equipment. Its selected menu identity and name
are preserved in the Calculator handoff; saving a recipe does not publish prices.
Older history without a selected item can still be opened, but requires a menu
selection before regeneration. The page includes per-serving ingredient quantities, preparation steps,
local cost breakdown, Cafe/Zomato/Swiggy price recommendations, likely allergens,
substitution ideas and estimated nutrition.

The API uses OpenAI chat completions. Set `OpenAI__ApiKey` in server environment
variables (or the untracked local Functions settings); optionally set
`OpenAI__RecipeModel` (default `gpt-4.1-mini`, requiring JSON-object output support).
Never put the key in frontend configuration or commit it. Restart the API after
configuration changes. Missing configuration returns an explicit 503, not a sample
recipe. Provider refusals, invalid output, timeouts and quota errors are surfaced.
Generation incurs provider usage charges.

Only culinary constraints and available food names are sent to OpenAI. Inventory
quantities, prices, outlet/user identifiers and sales data remain on the server.
Costs use exact local ingredient/inventory matches and compatible unit dimensions;
piece weights and densities are never inferred. Unknown prices remain unavailable.
Inventory coverage is checked for the requested batch, while quantities, nutrition
and financial estimates are shown per serving.

Pricing inherits global Recipe Settings, with an optional Cafe margin override for
the generation. Aggregator profit margins use estimated payout after the global
deduction. Each channel shows its Opex contribution from Recipe Settings; profit
subtracts direct cost and this planned share. Wastage and additional packaging,
incremental fuel/utilities and other direct costs are explicit generation inputs.
These extra costs are preserved in calculator handoff. Missing ingredient prices
or incompatible units still leave pricing unavailable.

Successful generations are stored in outlet-scoped `AiRecipeSessions`. **AI History**
shows all generations; **My AI Recipes** shows saved drafts and approvals, 20 per
page. **Regenerate** creates a new history entry. **Save Draft** does not create a
live recipe or menu item. Delete in either Studio list removes the Studio entry and
its SOP; an approved copy in Recipe Calculator and its photo are retained.
**Approve Recipe** saves an ordinary recipe, including
unresolved ingredients, without publishing menu items or
prices. Approval is retry-safe and does not overwrite an existing named recipe.
**Open in Recipe Calculator** opens all generated data, before or after approval,
including ingredients with missing prices or links. **Approve Recipe** itself confirms
review and saves the generated recipe; there is no separate review checkbox.
Unknown line prices/costs remain nullable and marked **Needs pricing**, not zero.
The calculator can link unresolved lines to existing ingredients and retain the
generated quantities while prices or incompatible units are corrected. Totals and
recommendations remain unavailable until every unresolved line is corrected.
Instructions, nutrition, dietary type, preparation time, photos, additional direct
costs and the original AI request/content (including tags, allergens, substitutions
and yield) are preserved in the saved recipe model. Approved handoffs reopen the
saved recipe so later calculator edits are not overwritten by the original generation.
Saving/publishing there remains explicit. Approved Studio records are
read-only. Photos can be selected from the outlet's menu or uploaded (JPEG, PNG,
WebP or GIF, up to 5 MB) through existing Blob Storage processing.

AI confidence is self-assessed, not a verified probability or food-safety
certification. Nutrition and allergen lists are estimates, not exhaustive or
medical guarantees. Check supplier labels, allergens, preparation safety and costs
before operational use. Saved estimates retain their generation-time ingredient
price/stock snapshot; regenerate for current inventory values. Pricing contributions
are recalculated with current Recipe Settings when loading saved records, including
older records that previously depended on monthly Opex; no new AI call is needed.
There are no seeded/demo recipe results.
Endpoint examples are in `api/ai-recipe-studio.http`.

### Bilingual kitchen SOP (AI Recipe Studio only)

**Generate SOP · English / বাংলা** opens a confirmation dialog for the selected
Studio recipe, including approved recipes. Original ingredient names, per-serving
quantities/units, English preparation steps, cooking method and maximum preparation
time are retained. A missing preparation limit or method must be entered; known
values are read-only. Recipes using an oven require kitchen-confirmed temperature
(30–350°C), mode, preheat minutes (zero if none) and cooking minutes. Preheat plus
cooking must fit within the original maximum preparation time.

The server uses `gpt-6.1-terra` by default for Bengali translation, with the existing
`OpenAI__ApiKey`. Optional `OpenAI__SopModel` overrides only SOP generation, leaving
`OpenAI__RecipeModel` unchanged. For local execution, add it inside `"Values"` in
the ignored Functions local settings file and restart the API. No frontend key is
needed. Only culinary source data and confirmed preparation settings are sent;
prices, inventory counts and audit identities remain local.

Both languages are saved together in the outlet's `AiRecipeSessions` record.
Reopening the recipe from history restores **View saved SOP** without another AI
call. Explicit regeneration replaces the saved SOP and incurs API billing; failures
keep the previous SOP. It does not approve recipes, alter ingredients, publish menu
items/prices or update later Recipe Calculator edits. SOPs describe the original
Studio recipe, not subsequent calculator changes.

The server rejects missing translations, wrong ingredient/step counts, English-only
translations and changed numeric/scientific-unit tokens. Quantities, English steps,
time limits and oven values are rendered from trusted source/confirmed values,
not AI-generated replacements. A chef must still verify Bengali meaning, allergens,
oven settings and food-safety requirements before operational use.

**Print / Save PDF** opens a clean bilingual A4 document with Bengali-compatible
system-font fallbacks. Allow pop-ups and choose **Save as PDF** in the browser print
dialog. Viewing and printing saved SOPs do not call OpenAI.

The calculator's scaling preview multiplies per-item ingredient quantities and ingredient
cost by a whole-number target without changing the saved recipe. Preparation instructions,
notes and optional manual nutrition values are saved with the recipe. Nutrition values are
per serving and are not calculated or verified from ingredient data.
Ingredient lines with a recorded price unit can be edited directly; the calculator
recalculates their cost using compatible measurement units. For older lines without a
known price unit, remove and add the ingredient again rather than assuming a unit.
When adding an ingredient, select its price unit independently of the recipe quantity
unit. Changing the price unit clears the price so it can be entered for that unit; it
does not change the stored ingredient price. Weight, volume and pieces cannot be
converted between each other without additional measurements.

The **Ingredients** tab provides a searchable, paginated overview with status and
inventory filters. Stock indicators use the selected outlet's active inventory;
unmatched items are **Not tracked**, while ambiguous matches or unavailable inventory
are **Unknown**. Inventory-only and frozen items are managed in their respective
screens. Market prices can be edited, refreshed, or reviewed in price history for
items backed by an ingredient record.

**Saved Recipes** offers table and grid views, category, pricing-status and AI-tag
filters, sorting and pagination. **Costed** and **Needs pricing** describe recipe
cost completeness, not publication status. Cafe price comes from the linked menu
item when available; estimated profit and margin compare that price with the saved
recipe cost and do not account for costs outside the recipe. Duplicate opens an
unsaved copy in the calculator. Platform-specific prices and recipe publication
statuses are not inferred.

For an existing menu item, select its outlet and review the current legacy prices before
entering both a Cafe Price and an Aggregator Price. Save a pricing draft, then explicitly
confirm publication. Saving a recipe or a draft does not publish prices. Once published,
Cafe Price applies to website and cafe channels; Aggregator Price is an internal reference
only and does not change Zomato or Swiggy prices. If prices change while a draft is being
reviewed, reload and review them again. The Zomato Items table displays current aggregator
references only for unambiguous exact item-name matches; they are not historical prices or
payouts. The calculator's profit estimate excludes recipe overheads, packaging, taxes and
other unrecorded costs and is not realized profit. The forecast editor has been removed;
previously stored forecasts are retained.

The combined Zomato and Swiggy section uses a global percentage deduction from Recipe
Settings. Set it explicitly (zero is valid) to estimate payout. Previous per-recipe
percentages and fixed deductions remain stored but are not used in estimates; differing
platform-specific values are shown for review. Save Recipe does not publish either price.
Estimated payout is Aggregator Price less the percentage deduction. Estimated profit additionally
subtracts direct cost and the planned Opex contribution. Aggregator food cost, Opex,
and profit margin percentages use positive estimated payout as their denominator; they
are unavailable when payout is zero or negative. The aggregator target selling price
is rounded up to the next paisa and targets profit as a percentage of payout, and is
unavailable when required contribution settings are missing or their total is invalid. Estimates exclude costs
not entered and are not actual settlements.
Recipe Settings stores separate Cafe and Aggregator target margins, the shared
aggregator deduction, food cost warning threshold and Opex contribution percentage globally for all
outlets. Values can be left unconfigured. Earlier per-recipe target margins remain stored
but are not used; configure global margins explicitly. Warnings compare food cost
(ingredients, wastage and oil) against Cafe selling price or estimated aggregator
payout; they do not block pricing publication. Opex is a planned percentage rather
than a warning threshold. Both calculators include any recorded Studio direct costs
alongside food cost when estimating profit.
Changing settings does not change published prices.
The Overhead Costs and Frozen Items management tabs are hidden; existing records and
the recipe calculator's use of them remain unchanged. The preparation, overhead, oil
and markup settings section is also hidden, not removed: existing or default values still
affect making cost and the suggested price, but cannot be edited from this screen.

#### Analytics & Reporting
1. **Dashboard** → View revenue trends, order volume, popular items, peak hours
2. **Business Analytics** → Analytics → Business Analytics → Select date range → View charts and KPIs
3. **Branch Comparison** → Analytics → Branch Comparison → Select outlets → Compare metrics side by side
4. **Export Reports** → Tools → Export Reports → Select report type (Sales/Expenses/Orders/P&L) → Select date range → Download
5. **GST Reports** → Finance → Expenses → GST tab → View GST summary → Export GSTR-1

#### Marketing
1. **Create Offer** → Marketing → Offers → "Create Offer" → Set title, discount type (percentage/flat/BOGO), code, validity, min order → Save

**HAPPY10:** A reserved, automatically available coupon gives 10% off items whose subcategory name does not contain "combo" (case-insensitive), with no discount cap. It can be newly applied daily from 12:00 PM until 4:30 PM IST (4:30 PM is excluded), at checkout, on a dine-in bill, from the waiter's **New table order** screen, at the counter, on waiter takeaway, or on phone orders. It cannot be combined with loyalty or another discount on the same items.

**Waiter table discounts:** Staff (20%), Family (30%), and HAPPY10 are mutually exclusive for the entire unpaid table bill. Selecting a different discount replaces the previous selection across existing active rounds and future waiter/QR rounds; clicking the selected Staff/Family button again or **Remove HAPPY10** clears the whole-table selection. Cancelled/rejected rounds are excluded. Existing occupied tables save changes immediately; a new table saves its selection when the first round is sent. Changes are blocked on final-bill-requested, paid, partially collected, or payment-in-progress tables. Table/round updates are transactional and version-checked; this requires transaction-capable MongoDB. Legacy sessions keep their recorded per-round treatment until a waiter selects a whole-table discount.

Waiters preview draft savings using dine-in prices. Changing draft items requotes an already-selected table HAPPY10 instead of removing it; stale responses cannot restore a previous selection. The server checks prices, eligibility, coupon/loyalty conflicts, and payment state. An already-applied table HAPPY10 remains valid after the application window, including later combo-only rounds receiving zero draft savings; switching away and then back requires the current application window. Other table coupons/loyalty must be removed before selecting HAPPY10. Generated table and takeaway receipts show the selected discount's name, rate, and savings without duplicate deductions. Remove HAPPY10 before merging tables; both sessions must have the same whole-table selection.

Admin reconciliation retains HAPPY10 while recalculating edited items and linked table totals: recorded eligibility is preserved, new or legacy unsnapshotted items are verified against the menu, and unverifiable eligibility blocks correction. Historical corrections do not recheck today's Happy Hour window. A round's Staff/Family designation cannot contradict its whole-table selection; use waiter table-discount controls to change it. Legacy per-round discounts can still be corrected independently. Fully paid table records follow the corrected bill; partial collections remain unchanged.
2. **Configure Happy Hours** → Marketing → Happy Hours → "Create Rule" → Set time window, days, discount type, applicable categories → Activate
3. **Customer Segments** → Marketing → Customer Segments → View auto-segmented customer list → Use for targeted marketing
4. **Review Claims** → Marketing → Loyalty → "Invoice Claims" tab → View pending claims → Click "Review" → Verify invoice → Approve/Reject with notes

---

## 3. Tech Architecture

### 3.1 Technology Stack

```
┌─────────────────────────────────────────────────────────────────┐
│                        FRONTEND                                 │
│  Angular 19.2 (Standalone Components, Signals)                  │
│  TypeScript 5.x | SCSS | PWA (Service Worker + Offline Queue)  │
│  State: Angular Signals (5 stores)                              │
│  HTTP: HttpClient with 4 interceptors (auth, error, analytics,  │
│        outlet) + exponential backoff retry                      │
│  Routing: Lazy-loaded modules with Guards                       │
│  UI: Custom SCSS (Sky Blue #0EA5E9 + Lime #84CC16)             │
│  Maps: Leaflet (lazy-loaded) | Payments: Razorpay (lazy)       │
│  Charts: Chart.js | QR: qrcode | Excel: SheetJS                │
│  Icons: Font Awesome 6.4                                        │
├─────────────────────────────────────────────────────────────────┤
│                      API GATEWAY                                │
│  Azure Functions V4 (Isolated Worker, .NET 10)                  │
│  79 Function files | 454 HTTP triggers | 4 Timer triggers       │
│  Route Prefix: /api/                                            │
│  Auth: JWT (BCrypt, 24hr expiry) + Centralized AuthMiddleware   │
│  Middleware: SecurityHeaders → InputSanitization → RateLimit    │
│             → Authorization → RequestLogging → ApiVersioning    │
│  4-Tier Rate Limiting (Auth/AdminWrite/ExportReport/PublicRead) │
│  OpenAPI/Swagger auto-generated                                 │
├─────────────────────────────────────────────────────────────────┤
│                    BACKEND SERVICES                              │
│  MongoService (partial-class split, ~65 collection bindings)    │
│  13 Repository Interfaces (IMenuRepository, IOrderRepository…)  │
│  AuthService (JWT + BCrypt)                                     │
│  BlobStorageService (Azure Blob — images, backups)              │
│  EmailService (MailKit SMTP)                                    │
│  WhatsAppService (Twilio API)                                   │
│  RazorpayService (Payment processing)                           │
│  MarketPriceService (External ingredient prices)                │
│  NotificationService (In-app push)                              │
│  FileUploadService (EPPlus Excel parsing)                       │
│  EventLogService (Event sourcing — state transition audit)      │
│  OutboxService (Transactional outbox for reliable side effects) │
│  MongoInitializationService (DB setup, indexes, seeding)        │
├─────────────────────────────────────────────────────────────────┤
│                      DATA LAYER                                 │
│  MongoDB Atlas (Cluster: maataracafecluster)                    │
│  Database: CafeDB | collection-per-domain model in MongoService  │
│  All data scoped by OutletId (multi-tenant)                     │
│  35+ compound indexes | Soft-delete with ISoftDeletable          │
│  In-memory caching for reference data (IMemoryCache)            │
├─────────────────────────────────────────────────────────────────┤
│                   EXTERNAL SERVICES                             │
│  Razorpay (Payments) | Twilio (WhatsApp)                        │
│  MailKit SMTP (Email) | Azure Blob Storage (Files)              │
│  OpenStreetMap/Leaflet (Maps) | Market Price APIs               │
└─────────────────────────────────────────────────────────────────┘
```

### 3.2 Frontend Architecture

```
frontend/src/app/
├── components/          # 76 standalone Angular components (current)
│   ├── home/            # Public landing page
│   ├── menu/            # Menu browsing (public)
│   ├── cart/            # Shopping cart
│   ├── checkout/        # Order placement
│   ├── orders/          # Order listing
│   ├── order-detail/    # Single order view
│   ├── loyalty/         # Loyalty program (user)
│   ├── wallet/          # Removed (July 2026)
│   ├── navbar/          # Public navbar
│   ├── admin-layout/    # Admin shell with grouped nav dropdowns
│   ├── admin-dashboard/ # Admin overview
│   └── ...              # includes admin, kitchen, manager, partner modules
├── shared/              # 5 shared UI components (confirm-dialog, empty-state,
│                        #   loading-spinner, toast-container)
├── inventory-management/# Standalone inventory component
├── services/            # 57 Angular services (HttpClient→API)
│   ├── offline-queue.service.ts   # Offline mutation queue + background sync
│   ├── network-status.service.ts  # Online/offline state detection
│   └── ...              # expanded delivery, kitchen, analytics, ops services
├── store/               # 5 Signal stores (Auth, Cart, Outlet, Notification, UI)
├── guards/              # 1 guard file with auth/admin/kitchen/partner/manager guards
├── interceptors/        # 4 HTTP interceptors
│   ├── auth.interceptor.ts       # JWT token attachment
│   ├── error.interceptor.ts      # Error handling + exponential backoff retry
│   ├── analytics.interceptor.ts  # API response time tracking
│   └── outlet.interceptor.ts     # Outlet context injection
├── models/              # TypeScript interfaces (4 files)
├── utils/               # Shared utilities (error-handler, date-utils,
│                        #   file-download, loading)
├── app.routes.ts        # 72 path definitions (public + role + admin child routes)
└── app.config.ts        # App-level providers
```

**State Management Pattern:**
- **Angular Signals** (not NgRx/NGRX) — lightweight reactive state
- 5 stores: `AuthStore`, `CartStore`, `OutletStore`, `NotificationStore`, `UIStore`
- LocalStorage hydration for Auth, Cart, Outlet persistence
- NotificationStore auto-polls every 30 seconds while authenticated

**Routing Pattern:**
- Public routes: eagerly loaded (Home, Menu) or lazy-loaded
- User routes: `authGuard` protected, lazy-loaded
- Admin routes: `adminGuard` protected, all children lazy-loaded under `AdminLayoutComponent`
- Wildcard `**` redirects to home

### 3.3 Backend Architecture

```
api/
├── Functions/           # 79 Azure Function files (HTTP + Timer triggers)
│   ├── AuthFunction.cs           # Authentication (8 endpoints)
│   ├── MenuFunction.cs           # Menu CRUD (9 endpoints)
│   ├── OrderFunction.cs          # Order lifecycle (uses repository interfaces)
│   ├── DineInOrderWorkflowFunction.cs # Waiter approval and QR order dispatch
│   ├── LoyaltyUserFunction.cs    # Loyalty — user endpoints (split from LoyaltyFunction)
│   ├── LoyaltyAdminFunction.cs   # Loyalty — admin endpoints (split from LoyaltyFunction)
│   ├── SalesFunction.cs          # Sales recording (7 endpoints)
│   ├── ExpenseFunction.cs        # Expense tracking (10 endpoints)
│   ├── InventoryQueryFunction.cs # Inventory — read endpoints (split from InventoryFunction)
│   ├── InventoryCommandFunction.cs # Inventory — write endpoints (split)
│   ├── StaffQueryFunction.cs     # Staff — read endpoints (split from StaffFunction)
│   ├── StaffCommandFunction.cs   # Staff — write endpoints (split)
│   ├── OutboxProcessorFunction.cs # Timer: processes outbox events every 30s
│   ├── DatabaseBackupFunction.cs # Timer: daily backup at 8:30 PM IST
│   ├── KitchenVoiceStockRequestFunction.cs # Kitchen voice stock request submit/review
│   ├── OrphanCleanupFunction.cs  # Orphan data cleanup (soft-delete cascade)
│   └── ...                       # additional domain function files
├── Services/            # 29 backend service files
│   ├── MongoService.cs           # Core data access (main file)
│   ├── MongoService.*.cs         # 9 partial class extensions
│   ├── AuthService.cs            # JWT + password hashing
│   ├── RazorpayService.cs        # Payment processing (implements IRazorpayService)
│   ├── BlobStorageService.cs     # Azure Blob file storage
│   ├── EmailService.cs           # Email sending (implements IEmailService)
│   ├── WhatsAppService.cs        # WhatsApp messaging (implements IWhatsAppService)
│   ├── NotificationService.cs    # In-app notifications
│   ├── MarketPriceService.cs     # External price fetching
│   ├── FileUploadService.cs      # EPPlus Excel parsing
│   ├── EventLogService.cs        # Event sourcing (state transition audit trail)
│   ├── OutboxService.cs          # Transactional outbox (reliable side effects)
│   ├── MongoInitializationService.cs # Async DB setup, indexing, seeding
│   ├── IEmailService.cs          # Email service interface
│   ├── IWhatsAppService.cs       # WhatsApp service interface
│   └── IRazorpayService.cs       # Payment service interface
├── Repositories/        # 13 domain-specific repository interfaces
│   ├── IMenuRepository.cs        # Menu items, categories, subcategories
│   ├── IOrderRepository.cs       # Order CRUD + queries
│   ├── ILoyaltyRepository.cs     # Loyalty accounts, points, rewards
│   ├── IInventoryRepository.cs   # Inventory + ingredients + recipes
│   ├── IStaffRepository.cs       # Staff, attendance, leave, performance
│   ├── IFinanceRepository.cs     # Sales, expenses, reconciliation
│   ├── IUserRepository.cs        # User accounts, sessions
│   ├── IOfferRepository.cs       # Offers, coupons, happy hours
│   ├── IOutletRepository.cs      # Outlet management
│   ├── INotificationRepository.cs # App notifications
│   ├── IOperationsRepository.cs  # Kitchen, delivery, reservations, wastage
│   ├── IPricingRepository.cs     # Price forecasts, overhead costs
│   └── IAnalyticsRepository.cs   # User analytics, segments
├── Models/              # 52 model files (current)
│   ├── ISoftDeletable.cs         # Soft-delete interface (IsDeleted, DeletedAt)
│   ├── EventLog.cs               # Event sourcing log entry model
│   ├── OutboxMessage.cs          # Outbox message model (pending/processing/completed/failed)
│   └── ...                       # 43 more domain models
├── Helpers/             # 19 security/utility helpers
│   ├── AuthorizationMiddleware.cs    # Centralized JWT extraction + role policies
│   ├── AuthorizationHelper.cs        # Legacy JWT parsing (backward compatibility)
│   ├── InputSanitizationMiddleware.cs # Global XSS/injection prevention middleware
│   ├── InputSanitizer.cs             # XSS/injection prevention utilities
│   ├── RateLimitingMiddleware.cs     # 4-tier rate limiting (Auth/AdminWrite/Export/Public)
│   ├── SecurityHeadersMiddleware.cs  # CSP, HSTS, X-Frame-Options
│   ├── RequestLoggingMiddleware.cs   # HTTP request/response logging
│   ├── ApiVersionMiddleware.cs       # API version negotiation + deprecation headers
│   ├── CsrfTokenManager.cs          # CSRF tokens
│   ├── AuditLogger.cs               # Security event logging
│   ├── PaginationHelper.cs          # Server-side pagination with default/max limits
│   ├── ValidationHelper.cs          # Centralized input validation
│   ├── ValidationAttributes.cs      # Custom validation annotations
│   ├── OutletHelper.cs              # Outlet context extraction
│   ├── ImageCompressor.cs           # Image optimization
│   ├── InvoiceParser.cs             # External invoice parsing
│   ├── LoyaltyHelper.cs             # Loyalty tier calculations
│   └── ApiKeyManager.cs             # API key generation/rotation/revocation
├── Program.cs           # DI container + middleware pipeline
└── host.json            # Azure Functions host config + CORS + Singleton config
```

**DI Registration (Program.cs):**
- All services registered as **Singleton** (Azure Functions best practice)
- **13 domain repository interfaces** backed by MongoService (Interface Segregation)
- **Service interfaces:** `IEmailService`, `IWhatsAppService`, `IRazorpayService` for testability
- Named `HttpClient` instances with **Polly** retry (3 attempts, exponential backoff) + circuit breaker (5 failures, 30s window) for Twilio and Razorpay
- `MongoInitializationService` as `IHostedService` for async DB setup
- `EventLogService` for event sourcing + `OutboxService` for reliable side effects
- `BlobServiceClient` for Azure Blob Storage
- `IMemoryCache` for in-memory reference data caching with expiration
- Application Insights telemetry with sampling

**Middleware Pipeline (order):**
1. `SecurityHeadersMiddleware` — CSP, HSTS, X-Content-Type, X-Frame-Options
2. `InputSanitizationMiddleware` — Global XSS/injection prevention on all requests
3. `RateLimitingMiddleware` — 4-tier request throttling per IP (Auth: 10/min, AdminWrite: 60/min, ExportReport: 20/min, PublicRead: 300/min)
4. `AuthorizationMiddleware` — Centralized JWT extraction, claims population into FunctionContext (RequireAuthenticated/RequireAdmin/RequireAdminOrManager)
5. `RequestLoggingMiddleware` — HTTP request/response logging
6. `ApiVersionMiddleware` — API version negotiation via header/query, deprecation headers, supported versions list

`InputSanitizer.Sanitize` returns plain text, not HTML-encoded text. Encode values at HTML output
boundaries (including email and print templates); input sanitization is not a substitute for
context-appropriate output escaping. Existing stored HTML entities are not automatically migrated.
The Angular renderer displays legacy encoded ampersands as plain text in text nodes and descriptive
attributes; it leaves model data, form values, URLs, and identifiers unchanged. This renderer delegates
to Angular's internal `ɵDomRendererFactory2`, so verify compatibility when upgrading Angular or adding
an alternative renderer such as Angular animations.

### 3.4 Security Architecture

The frontend CSP in `frontend/public/staticwebapp.config.json` allows the image storage
origin (`https://cafestorage7890.blob.core.windows.net`) in `connect-src` as well as
allowing HTTPS images in `img-src`. The PWA service worker fetches images using
`connect-src`; allowing only `img-src` causes uploaded images to fail with a
service-worker-generated 504 even when the blob URL works directly. If the image
storage/CDN origin changes, update `connect-src` accordingly. The worker registration
URL in `frontend/src/app/app.config.ts` is versioned so existing installations pick
up the corrected worker CSP after loading the updated frontend. After deployment,
close and reopen existing site/PWA tabs to allow the replacement worker to activate.

**PWA updates and API caching:** `AppUpdateService` (started from `app.config.ts`)
checks for a new deployment every 10 minutes and whenever the tab becomes visible.
When a new version is downloaded, it is applied only after the user navigates to
another page in the app (full reload of the page they navigated to). It never
reloads the page currently on screen or a backgrounded tab, so an unfinished order
on the open screen is not discarded; a screen left open indefinitely stays on the
old version until the user navigates or reopens the app. An unrecoverable
service-worker state is handled the same way; if that navigation fails because old
lazy-loaded files are gone, the target page is loaded fresh. Users do not need to
clear their cache. The `ngsw-config.json`
data-group URL patterns also match the cross-origin API. The reference data group
(categories, outlets, loyalty rewards, `/api/public/**` such as home content) uses
`freshness` (network first, 5s timeout, cached copy only as an offline fallback),
so admin edits appear on the next load.
No image re-upload is necessary.

```
┌────────────────────────────────────────────────────────┐
│              Security Layers (12)                       │
├────────────────────────────────────────────────────────┤
│ L1: Security Headers (CSP, HSTS, X-Frame)              │
│ L2: CORS Whitelist (localhost, Azure, production)      │
│ L3: Input Sanitization Middleware (global XSS/SQLi)    │
│ L4: 4-Tier Rate Limiting (Auth/Admin/Export/Public)    │
│ L5: Centralized Authorization Middleware (JWT claims)  │
│ L6: JWT Authentication (BCrypt, 24hr expiry)           │
│ L7: CSRF Token Validation                              │
│ L8: Role-Based Authorization (admin/user/manager)      │
│ L9: Brute-Force Protection (5 attempts → 429)          │
│ L10: Audit Logging (security events)                   │
│ L11: Event Sourcing (state transition audit trail)     │
│ L12: API Key Management (external integrations)        │
└────────────────────────────────────────────────────────┘
```

### 3.5 Multi-Outlet Architecture

```
Every data-bearing request flows through:

  Request → JWT Parse → Extract OutletId (from JWT claims OR query param)
                         │
                         ▼
              ┌─────────────────────┐
              │  OutletHelper.cs    │
              │  GetOutletId(req)   │
              └────────┬────────────┘
                       │
          ┌────────────▼────────────┐
          │  MongoDB Query Filter   │
          │  { OutletId: "xxx" }    │
          └─────────────────────────┘
          
Most business collections are outlet-scoped (with select global collections such as Users, LoyaltyAccounts, EventLogs, OutboxMessages).
```

---

## 4. System Architecture

### 4.1 Deployment Architecture

```
┌─────────────────────────────────────────────────────────────────────┐
│                         AZURE CLOUD                                  │
│                                                                      │
│  ┌─────────────────────┐     ┌──────────────────────────────┐       │
│  │ Azure Static Web App│     │ Azure Functions App           │       │
│  │ (Angular 19 PWA)    │────▶│ (.NET 10 Isolated Worker)    │       │
│  │                     │     │ 454 HTTP Triggers             │       │
│  │ • Service Worker    │     │ 4 Timer Triggers              │       │
│  │ • Offline Queue     │     │ No warmup trigger in current build │  │
│  │ • manifest.json     │     │                               │       │
│  │ • Lazy-loaded routes│     │ Middleware Pipeline:           │       │
│  └─────────────────────┘     │ 1. SecurityHeaders            │       │
│           │                  │ 2. InputSanitization           │       │
│           │ HTTPS            │ 3. RateLimiting (4-tier)       │       │
│           │                  │ 4. Authorization (JWT)         │       │
│           ▼                  │ 5. RequestLogging              │       │
│  ┌─────────────────────┐     │ 6. ApiVersioning              │       │
│  │ Azure Blob Storage  │◀────┴──────┬────────────────────────┘       │
│  │ (Images/Backups)    │           │ Images, Backups, Reports       │
│  └─────────────────────┘           │                                │
│                                    │                                │
│  ┌─────────────────────┐           │                                │
│  │ Application Insights│◀──────────┤ Telemetry, Sampling            │
│  │ (Monitoring)        │           │                                │
│  └─────────────────────┘           │                                │
│                                    │                                │
└────────────────────────────────────┼────────────────────────────────┘
                                     │
                     ┌───────────────▼───────────────┐
                     │     MongoDB Atlas              │
                     │     Cluster: maataracafecluster│
                     │     Database: CafeDB           │
                     │     Domain collections (see MongoService partials) │
                     │     35+ Compound Indexes       │
                     │     Soft-Delete + Event Sourcing│
                     │     Region: Azure              │
                     └───────────────┬───────────────┘
                                     │
                     ┌───────────────▼───────────────┐
                     │     External Services          │
                     │     • Razorpay (Payments)      │
                     │     • Twilio (WhatsApp)        │
                     │     • MailKit SMTP (Email)     │
                     │     • Market Price APIs        │
                     │     • OpenStreetMap (Maps)     │
                     └───────────────────────────────┘
```

### 4.2 Data Flow — Order Placement

#### 4.2.1 Online Delivery / Pickup Order Placement

```
Customer                Angular App              Azure Functions           MongoDB Atlas
   │                        │                         │                        │
   ├──Browse Menu──────────▶│                         │                        │
   │                        ├──GET /api/menu─────────▶│                        │
   │                        │                         ├──Find(CafeMenu)──────▶│
   │                        │◀──Menu Items────────────│◀──Documents────────────│
   │◀──Display Menu─────────│                         │                        │
   │                        │                         │                        │
   ├──Add to Cart──────────▶│                         │                        │
   │                        ├──CartStore.addItem()    │ (localStorage)         │
   │                        │                         │                        │
   ├──Checkout─────────────▶│                         │                        │
   │                        ├──POST /api/orders──────▶│                        │
   │                        │  {items, address, ...}  ├──Validate + Insert───▶│
   │                        │                         │  (Orders collection)   │
  │                        │                         ├──Apply Discounts──────▶│
   │                        │                         ├──Enqueue Outbox ──────▶│
   │                        │                         │  (WhatsApp, Email,     │
   │                        │                         │   Notification,        │
   │                        │                         │   LoyaltyPoints)       │
   │                        │                         ├──Log Event ───────────▶│
   │                        │                         │  (EventLogs)           │
   │                        │◀──Order Confirmation────│◀──Success──────────────│
   │◀──Order Placed─────────│                         │                        │
   │                        │                         │                        │
   │  [Outbox Timer 30s]    │                         │                        │
   │                        │                 OutboxProcessorFunction           │
   │                        │                         ├──Get Pending Msgs────▶│
   │                        │                         ├──Send WhatsApp───────▶│ (Twilio)
   │                        │                         ├──Send Email──────────▶│ (SMTP)
   │                        │                         ├──Push Notification───▶│
   │                        │                         ├──Award Loyalty Pts───▶│
   │                        │                         ├──Mark Completed──────▶│
   │                        │                         │  (exponential retry    │
   │                        │                         │   on failure)          │
   │                        │                         │                        │
   │  [If Razorpay]         │                         │                        │
   │                        ├──POST /api/payments/    │                        │
   │                        │  create-order──────────▶│                        │
   │                        │                         ├──Razorpay API─────────▶│ (External)
   │                        │◀──razorpay_order_id─────│                        │
   │                        ├──Open Razorpay Modal    │                        │
   │  ├──Complete Payment──▶│                         │                        │
   │                        ├──POST /api/payments/    │                        │
   │                        │  verify────────────────▶│                        │
   │                        │                         ├──Verify Signature─────▶│ (Razorpay)
   │                        │◀──Payment Confirmed─────│                        │
```

#### 4.2.2 Dine-In Order Flow — QR, Waiter, Kitchen, and Cashier

The two dine-in ordering channels share one table session and one consolidated bill. Each submission creates a separate order round; customers and waiters can add further rounds while ordering remains active.

```mermaid
flowchart TD
    Table["Select outlet and table"] --> Session["Create or join active table session"]

    subgraph Ordering["Order taking - repeat for each round"]
        Channel{"Ordering channel"}
        Channel -->|Customer| QR["Scan table QR and submit items"]
        QR --> Review["Waiter reviews pending QR order<br/>May edit items, quantities, and notes"]
        Review --> Approval{"Approve?"}
        Approval -->|No| Rejected["Reject with reason<br/>No kitchen dispatch or KOT"]
        Approval -->|Yes| Round["Approved round enters kitchen queue<br/>Order status: pending"]
        Channel -->|Waiter| Waiter["Select table, customer name, and items<br/>Store authenticated waiter separately<br/>Send round directly to kitchen"]
        Waiter --> Round
    end

    Session --> Channel
    Round --> KOT["Assign numbered KOT<br/>Print customer and waiter names separately<br/>Queue thermal print through outbox"]
    KOT -.-> Printer["Configured thermal printer<br/>Outbox retries failed jobs"]
    KOT --> Confirm["Kitchen confirms round<br/>Order status: confirmed"]
    Confirm --> Preparing["Kitchen approves and starts preparation<br/>Order status: preparing"]
    Preparing --> ItemReady["Kitchen marks individual item lines ready"]
    ItemReady --> AllReady{"All item lines ready?"}
    AllReady -->|No| ItemReady
    AllReady -->|Yes| Checklist["Complete pre-ready checklist"]
    Checklist --> Ready["Round ready for service<br/>Order status: ready"]
    Ready --> Serve["Waiter or kitchen marks ready item lines served"]
    Serve --> AllServed{"All item lines served?"}
    AllServed -->|No| Serve
    AllServed -->|Yes| Served["Round served<br/>Order status: served"]
    Served -.-> More["Additional round?<br/>Only while session ordering is active"]
    More --> Channel

    subgraph Settlement["Consolidated billing and settlement"]
        Checkout{"Payment entry flow"}
        Checkout -->|Customer request| Bill["Request final consolidated bill<br/>Session status: bill_requested"]
        Bill --> Request["Submit cash or UPI payment request<br/>Payment entry: pending"]
        Request --> Verify["Cashier verifies and confirms received payment"]
        Checkout -->|Cashier direct entry| Direct["Cashier selects active table balance<br/>Records received cash or UPI payment"]
        Verify --> Confirmed["Confirmed payment recorded<br/>Actor, method, amount, and time audited"]
        Direct --> Confirmed
        Confirmed --> Balance{"Balance still due?"}
        Balance -->|Yes| Partial["Keep session open for settlement<br/>Show paid amount and remaining balance"]
        Partial --> Checkout
        Balance -->|No| Closed["Mark session paid and close table session<br/>Table available for a new session"]
        Closed --> Cleanup["Mark linked orders paid<br/>Move non-cancelled rounds to delivered to clear KDS"]
        Cleanup --> Loyalty["Award points only to a linked customer account<br/>Never to the waiter taking the order"]
    end

    Session -.->|When ready to settle| Checkout
    Cleanup --> Reports["Admin / manager sales and audit report<br/>Collections, balances, payment methods, and session timelines"]
    ItemReady -.-> Audit["Persistent item-status audit events"]
    Serve -.-> Audit
    Audit -.-> Reports
```

**Flow rules:**
- **Roles:** A staff account may hold multiple roles. Each action still requires its relevant role and outlet access.
- **Navigation:** Menus combine all assigned roles instead of choosing one primary-role menu. Staff links remain available on the home page; customer links remain available when `user` is one of several roles. Admin pages retain the admin menu and expose other permitted destinations under **Workspaces**, without repeating links already in the admin menu. Desktop and mobile menus use the same role rules; route guards and API authorization remain enforced.
- **Outlet access for serving:** Non-admin staff need an outlet assignment on either their login account (`assignedOutlets`) or their active staff profile (`outletIds`). Staff profiles are resolved by linked user ID, with email fallback only for legacy profiles not linked to another account. A default/selected outlet or waiter role alone does not grant access. Assign missing outlets through Staff Management. Admin access considers every role claim.
- **Waiter serving:** Mark Served sends the selected outlet and validates it against the order's stored outlet. A user with both kitchen and waiter roles can serve ready items even when another cook prepared the order; kitchen-only users still require the kitchen assignment. Ready-state checks and item audit logging remain enforced.
- **Customer and waiter identity:** Waiter-entered rounds accept an optional customer name (maximum 100 characters). The API derives `waiterUserId` and `waiterName` from the authenticated account, preferring its full name; client-supplied waiter identity is not accepted. A staff-created session has no customer account (`userId` is null). Session-opening waiter details and each round's order-taking waiter are stored separately from `customerName`; if a waiter adds the first staff round to a QR customer session, that waiter is also recorded on the session. Adding a round to an existing QR customer session preserves that customer's account, name, and phone.
- **KOT dispatch:** QR orders require waiter approval; waiter-entered rounds go directly to the kitchen queue. Thermal printing is asynchronous and is not a prerequisite for kitchen confirmation.
- **KOT cancellation:** Cancelled rounds disappear from the waiter's operational list but remain in stored order/session history and the audit timeline. Cancelling the last remaining round closes an active/bill-requested session only when it is unpaid with no received, pending, or processing payments. Tables with other rounds or payment activity stay open for service/payment resolution; a missing order reference also prevents automatic closure.
- **KOT names:** Original, duplicate, and cancellation tickets print separate **Customer** and **Waiter** labels. Unnamed waiter-entered orders use **Walk-in customer**. Legacy waiter KOTs no longer label the staff login as the customer.
- **Item tracking:** A line's entire quantity is marked ready or served together. A round becomes ready only after every line is ready and the checklist is complete; concurrent final-item updates prompt checklist completion rather than bypassing it.
- **Payments:** Both paths support partial payments. Direct cashier entry is blocked while a customer payment request is pending; the cashier must confirm the existing request before recording another payment. Full payment closes the session.
- **Dine-in loyalty:** Settlement awards 10% of the consolidated payable value (rounded down) only to a linked customer account. Entering a customer name alone does not link an account or earn points. Waiter-created walk-in sessions show zero estimated points and generate no loyalty award/notification. Legacy sessions whose customer ID is actually the order-taking waiter are also excluded. Individual-order completion/review paths likewise reject waiter-as-customer and walk-in records; genuine customer reward rules remain unchanged. Already awarded points and historical database records are not automatically modified.
- **Ordering versus settlement:** A bill request or partial cashier payment puts the session into `bill_requested`, stopping further rounds unless an authorized manager reopens ordering. Settlement does not require every round to have reached `served`; the `delivered` transition at closure is KDS cleanup, not an additional service step.
- **Audit visibility:** Session timelines capture billing, payments, and closure; persistent order events capture item-status changes. Reports are scoped to the selected outlet and date range.

#### 4.2.3 Waiter Takeaway (Parcel) Flow

A waiter can book a takeaway for a walk-in customer from the **Takeaway** tab of the Waiter Station. The kitchen sees it as a parcel, packs it, and the waiter completes the handover.

```mermaid
flowchart TD
    Start["Waiter Station → Takeaway tab"] --> Toggle{"Outlet Takeaway toggle on?"}
    Toggle -->|No| Blocked["Order blocked<br/>HTTP 409 with reason"]
    Toggle -->|Yes| Build["Enter customer name (required), phone, items, kitchen note<br/>Counter prices + outlet packaging charge"]
    Build --> Timing{"Payment timing"}
    Timing -->|Paid now| PayNow["Record cash or UPI (reference required)<br/>paymentStatus: paid"]
    Timing -->|Pay at handover| PayLater["paymentStatus: pending"]
    PayNow --> Create["Create order: orderType pickup, channel shop<br/>takeawaySource waiter, waiter stored separately<br/>Token = daily KOT number"]
    PayLater --> Create
    Create --> KOT["Thermal KOT via outbox<br/>*** TAKEAWAY - PACK AS PARCEL ***<br/>TOKEN and 'Hand over to: waiter'"]
    Create --> KDS["Kitchen display: parcel banner + token"]
    KDS --> Confirm["Kitchen confirms → starts preparation"]
    Confirm --> Packed["Kitchen taps 'Packed & Ready'<br/>status: ready"]
    Packed --> Notify["In-app notification to the waiter<br/>'Parcel TOKEN is packed'"]
    Notify --> Collect["Waiter collects parcel from kitchen"]
    Collect --> Paid{"Already paid?"}
    Paid -->|No| CollectPay["Waiter records cash or UPI"]
    CollectPay --> Handover
    Paid -->|Yes| Handover["Waiter taps 'Hand over'<br/>status: delivered, handedOverAt/by stored"]
    Create -.->|Pending or confirmed and unpaid| Cancel["Waiter cancels with reason<br/>Cancellation slip printed"]
```

**Rules:**
- **Roles and access:** Admin, Manager, or Waiter role plus outlet access. The outlet's **Takeaway** On/Off control (`acceptsTakeaway`) is enforced for new orders.
- **Pricing:** Counter (shop) prices are used (`shopSellingPrice` → `webPrice` → `onlinePrice`), plus variant and active add-on prices. The outlet's **Takeaway Packaging Charge** (`settings.packagingCharge`, ₹0–1000 per order, default 0; set in Manage Outlets) is added once per order and printed on the invoice.
- **Payment:** Cash is stored as `cash_at_counter`; UPI as `upi-qr` and requires a reference. The recording user and time are stored. Handover requires the order to be `ready` **and** paid.
- **Kitchen:** The kitchen cannot mark a waiter takeaway `delivered`; only the waiter's handover completes it.
- **Cancellation:** Allowed only while `pending`/`confirmed` and unpaid. Paid takeaways need a manager refund.
- **Loyalty:** Waiter takeaways are walk-in sales (`userId: guest_takeaway`) and never earn loyalty points for the waiter or anyone else.
- **Endpoints:** `POST /takeaway/orders`, `GET /takeaway/orders?outletId=`, and `POST /takeaway/orders/{id}/payment | handover | kot/reprint | cancel`.

#### 4.2.4 Thermal KOT Printing (Print Bridge)

The API cannot reach a printer on the cafe network, so a small print bridge ([print-bridge/](print-bridge/README.md)) runs on an always-on PC or Android cashier tablet in the cafe. It is configured for a single outlet and one 80 mm ESC/POS printer (for example the KP307-UEWB over LAN/WiFi on TCP port 9100, or USB through a shared Windows printer). The Android/Termux setup supports LAN/WiFi printers only; the kitchen printer stays on the cafe network and does not pair over Bluetooth.

```mermaid
flowchart LR
    Order["KOT / bill event"] --> Outbox["Outbox message<br/>ThermalKotPrint, ThermalKotCancellationPrint, ThermalInvoicePrint"]
    Outbox --> Render["Render 48-column ticket text"]
    Render -->|"HTTPS POST /print + X-Api-Key"| Tunnel["Cloudflare Tunnel / ngrok"]
    Tunnel --> Bridge["Print bridge on cafe PC or cashier tablet<br/>auth, sanitise, ESC/POS, queue, de-duplicate"]
    Bridge -->|"TCP 9100 or USB share"| Printer["80 mm thermal printer<br/>print + auto-cut"]
    Bridge -.->|"Non-2xx / timeout"| Outbox
```

- **API settings:** `ThermalPrinter__KotEndpoint` (bridge `/print` URL), `ThermalPrinter__ApiKey` (shared secret, equal to the bridge `apiKey`), `ThermalPrinter__Enabled`, `ThermalPrinter__KotCopies`, and optionally `ThermalPrinter__InvoiceEndpoint` / `ThermalPrinter__InvoiceCopies` (bills fall back to the KOT printer).
- **Invoice branding (PDF + thermal text):** Bills can include cafe identity details from outlet settings or environment defaults.
  - Outlet-level: `settings.invoiceLogoUrl`, `settings.invoiceTagline`, plus outlet `phoneNumber` and `email`.
  - Environment fallback: `CafeBranding__Name`, `CafeBranding__LogoUrl`, `CafeBranding__Tagline`, `CafeBranding__Phone`, `CafeBranding__Email`.
- **Reliability:** The bridge answers only after the printer accepts the job; failures return 502 and the outbox retries. Identical jobs repeated within 30 seconds are acknowledged without reprinting, preventing double kitchen tickets after an API timeout.
- **Formatting:** `₹` prints as `Rs.`; unsupported scripts print as `?`; the takeaway banner and token print bold and double height.
- **Android tablet option:** [print-bridge/README.md §5.1](print-bridge/README.md#51-run-on-an-android-tablet-with-termux) documents the Termux setup, Cloudflare tunnel, boot startup and status checks. The tablet and kitchen printer must stay on the cafe WiFi; keep the tablet powered and exempt Termux from battery restrictions. An always-on PC remains the more reliable bridge host.
- **Test:** `POST /api/kitchen/kot/test-print` (admin) from the API, or `POST /test-print` on the bridge itself.

#### 4.2.5 Bluetooth Bill Printing from Staff Devices

Dine-in and takeaway bills can print on a separate Bluetooth-only thermal printer (typically a 58 mm portable printer) paired with the cashier's or waiter's Android phone/tablet. This runs entirely in the browser: no print bridge, API setting, or server change is needed, and the KOT printer (§4.2.4) is unaffected.

```mermaid
flowchart LR
    Event["Bill event on the device<br/>bill requested, settled, takeaway paid, handover"] --> Fetch["Load bill<br/>GET /dine-in/session/{id}/bill or takeaway order"]
    Fetch --> Render["Render 32/48-column receipt<br/>+ ESC/POS encode"]
    Render -->|"Mode: Bluetooth (BLE)"| BLE["Web Bluetooth (Chrome)<br/>20-byte GATT writes"]
    Render -->|"Mode: RawBT"| RawBT["RawBT Android app<br/>(classic Bluetooth / SPP)"]
    BLE --> Printer["Bluetooth thermal printer"]
    RawBT --> Printer
```

- **Setup (per device):** open **Dine-In Payments** (cashier) or **Waiter Station → Takeaway**, then **Printer settings**. Choose the connection, paper width (58 mm = 32 characters, the default, or 80 mm = 48), and the automatic triggers. Settings are stored in the browser on that device.
  - **Bluetooth (BLE):** for printers that advertise Bluetooth Low Energy. Use Chrome on Android (or desktop Chrome/Edge), tap **Connect printer**, and pick the printer. After a page reload, tap **Connect printer** again.
  - **RawBT:** for classic-Bluetooth-only printers that do not appear in the Chrome chooser. Install the RawBT app, pair the printer in Android settings, and select it in RawBT.
  - Use **Test print** to confirm the printer and paper width.
- **Automatic triggers** (each can be switched off per device):

  | Trigger | Where | When |
  |---------|-------|------|
  | Dine-in bill requested | Cashier desk | A table newly enters *bill requested* (detected on the 15-second refresh; requests already open when the desk is opened are not reprinted) |
  | Dine-in settled | Cashier desk | After the cashier confirms or records the payment that clears the balance (prints the *PAID BILL*) |
  | Takeaway paid | Waiter takeaway | When a *Paid now* order is sent, or when payment is collected |
  | Takeaway handover | Waiter takeaway | When the parcel is handed over |

- **Manual printing:** **Print bill** is available on each pending payment, each active table, and each takeaway parcel. If an automatic print cannot run (printer not connected, RawBT, or a print error), the cashier desk shows a *Print the bill?* prompt instead.
- **Bill content:** consolidated items across rounds (cancelled/rejected rounds excluded), customer and waiter names, discounts, tax, total, confirmed payments, and balance due or *PAID IN FULL*. Takeaway bills show the token, packaging charge, and payment status. `₹` prints as `Rs.` and unsupported characters print as `?`.
- **Limitations:** iPhone/iPad browsers do not support Web Bluetooth (use an Android device). Automatic printing only happens while the relevant screen is open. RawBT can only be opened after a tap, so *bill requested* events in RawBT mode always appear as a prompt. Enabling both takeaway triggers prints two copies for orders paid before handover. Printing failures never block payment or handover.

### 4.3 Authentication Flow

```
User                Angular App              Azure Functions           MongoDB
  │                      │                        │                      │
  ├──Login──────────────▶│                        │                      │
  │                      ├──POST /api/auth/login─▶│                      │
  │                      │  {username, password}   │                      │
  │                      │                        ├──Find User──────────▶│
  │                      │                        │◀──User Doc───────────│
  │                      │                        ├──BCrypt.Verify()     │
  │                      │                        ├──Generate JWT        │
  │                      │                        │  (24hr, roles, oid)  │
  │                      │                        ├──Generate CSRF Token │
  │                      │                        ├──Audit Log──────────▶│
  │                      │◀──{token, user, csrf}──│                      │
  │                      ├──AuthStore.setUser()   │                      │
  │                      ├──localStorage.set()    │                      │
  │◀──Dashboard/Menu─────│                        │                      │
  │                      │                        │                      │
  │  [Subsequent Request]│                        │                      │
  │                      ├──GET /api/orders───────▶│                      │
  │                      │  Authorization: Bearer  │                      │
  │                      │  X-CSRF-Token: xxx      │                      │
  │                      │                        ├──AuthorizationMiddleware:
  │                      │                        │  Extract JWT Claims   │
  │                      │                        │  Populate Context     │
  │                      │                        │  (UserId, Role, Name) │
  │                      │                        ├──Function:            │
  │                      │                        │  context.RequireAuth()│
  │                      │                        ├──Query─────────────▶│
  │                      │◀──Response─────────────│◀─────────────────────│
```

---

## 5. ER Diagram

### 5.1 Core Entities Relationship Map

```
                                    ┌─────────────────┐
                                    │      USER        │
                                    │─────────────────│
                                    │ Id (PK)          │
                                    │ Username         │
                                    │ Email            │
                                    │ Role (admin/user)│
                                    │ AssignedOutlets[] │
                                    │ DefaultOutletId  │
                                    │ Addresses[]      │
                                    │ FavoriteItemIds[]│
                                    └────────┬────────┘
                   ┌──────────────┬──────────┼──────────┬───────────────┐
                   │              │          │          │               │
                   ▼              ▼          ▼          ▼               ▼
          ┌────────────┐  ┌──────────┐ ┌─────────┐ ┌─────────┐ ┌──────────────┐
          │   ORDER     │  │ LOYALTY  │ │NOTIF.   │ │ USER SESSION │
          │────────────│  │ ACCOUNT  │ │─────────│ │─────────│ │──────────────│
          │ Id          │  │──────────│ │ Id      │ │ Id      │ │ Id           │
          │ UserId (FK) │  │ Id       │ │ UserId  │ │ UserId  │ │ UserId       │
          │ OutletId    │  │ UserId   │ │ Balance │ │ Type    │ │ SessionId    │
          │ Items[]     │  │ Points   │ │ TotalCr │ │ Title   │ │ Events[]     │
          │ Total       │  │ Tier     │ │ TotalDb │ │ Message │ └──────────────┘
          │ Status      │  │ Referral │ └────┬────┘ │ IsRead  │
          │ PaymentStat │  │ Birthday │      │      └─────────┘
          │ DeliveryFee │  └────┬─────┘      │
          │ ScheduledFor│       │             ▼
          │ OrderType   │       │      ┌─────────────┐
          └──────┬──────┘       │
                 │              │      │─────────────│
                 │              ▼      │ UserId      │
                 │       ┌───────────┐ │ Type (cr/db)│
                 │       │ POINTS    │ │ Amount      │
                 │       │ TRANSACT. │ │ Source      │
                 ▼       │───────────│ └─────────────┘
          ┌────────────┐ │ UserId    │
          │ REVIEW     │ │ Points    │
          │────────────│ │ Type      │
          │ OrderId    │ │ OrderId   │
          │ UserId     │ │ RewardId  │
          │ Rating     │ └───────────┘
          │ Comment    │
          └────────────┘


                    ┌─────────────────┐
                    │     OUTLET       │
                    │─────────────────│
                    │ Id (PK)          │
                    │ OutletName       │
                    │ OutletCode       │
                    │ Address          │
                    │ Settings{}       │
                    └────────┬────────┘
                             │
     ┌────────┬──────────┬───┴────┬──────────┬───────────┬────────────┐
     │        │          │        │          │           │            │
     ▼        ▼          ▼        ▼          ▼           ▼            ▼
┌────────┐┌───────┐┌─────────┐┌───────┐┌─────────┐┌──────────┐┌──────────┐
│MENU    ││SALES  ││EXPENSE  ││STAFF  ││INVENTORY││DELIVERY  ││COMBO     │
│ITEM    ││       ││         ││       ││         ││ZONE      ││MEAL      │
│────────││───────││─────────││───────││─────────││──────────││──────────│
│Id      ││Id     ││Id       ││Id     ││Id       ││Id        ││Id        │
│OutletId││Outlet ││OutletId ││Outlet ││OutletId ││OutletId  ││OutletId  │
│Name    ││Date   ││Type     ││Name   ││Ingrednt ││ZoneName  ││Name      │
│Category││Items[]││Amount   ││Posit. ││CurrStock││MinDist   ││Items[]   │
│Prices{}││Total  ││Source   ││Salary ││MinStock ││MaxDist   ││ComboPrice│
│Variants││PayMthd││PayMthd  ││Shifts ││Supplier ││Fee       ││Validity  │
└───┬────┘└───────┘└─────────┘└───┬───┘└────┬────┘└──────────┘└──────────┘
    │                             │         │
    │                             │         ▼
    │                             │   ┌─────────────┐
    │                             │   │ INGREDIENT   │
    │                             │   │─────────────│
    │                             │   │ Id           │
    ▼                             │   │ OutletId     │
┌─────────┐                      │   │ Name         │
│CATEGORY │                      │   │ MarketPrice  │
│─────────│                      │   │ Unit         │
│Id       │                      │   └──────┬──────┘
│Name     │                      │          │
│OutletId │                      │          ▼
└────┬────┘                      │   ┌─────────────┐
     │                           │   │ RECIPE       │
     ▼                           │   │─────────────│
┌──────────┐                     │   │ MenuItemId   │
│SUBCATEG. │                     │   │ Ingredients[]│
│──────────│                     │   │ MakingCost   │
│Id        │                     │   └─────────────┘
│CategoryId│                     │
│OutletId  │                     ▼
└──────────┘              ┌──────────────┐    ┌─────────────┐
                          │ ATTENDANCE   │    │ BONUS       │
                          │──────────────│    │ CONFIG      │
                          │ StaffId      │    │─────────────│
                          │ Date         │    │ OutletId    │
                          │ ClockIn/Out  │    │ Rules[]     │
                          │ Status       │    │ Positions[] │
                          └──────────────┘    └─────────────┘


        ┌───────────────────┐
        │ ADDITIONAL ENTITIES│
        ├───────────────────┤
        │                   │
        │  • Offer                     (Id, Code, DiscountType, Value, Validity)
        │  • Reward                    (Id, Name, PointsCost, IsActive)
        │  • TableReservation          (Id, OutletId, UserId, Date, TimeSlot, Status)
        │  • WastageRecord             (Id, OutletId, Date, Items[], TotalValue, Reason)
        │  • HappyHourRule             (Id, OutletId, TimeWindow, DaysOfWeek, Discount)
        │  • PurchaseOrder             (Id, OutletId, IngredientId, Supplier, Status)
        │  • SubscriptionPlan          (Id, OutletId, Name, Price, Duration, Benefits)
        │  • CustomerSubscription      (UserId, PlanId, StartDate, EndDate, Status)
        │  • DeliveryPartner           (Id, OutletId, Name, Phone, Vehicle, Status)
        │  • CustomerSegment           (Id, UserId, Segment, TotalOrders, TotalSpent)
        │  • ExternalOrderClaim        (Id, UserId, Platform, InvoiceUrl, Status)
        │  • OnlineSale                (Id, OutletId, Platform, OrderId, Payout, KPT)
        │  • OperationalExpense        (Id, OutletId, Month, Year, CostInputs[Expected+Actual], Total)
        │  • DailyCashReconciliation   (Id, OutletId, Date, Expected vs Counted)
        │  • PriceForecast             (Id, MenuItemId, Current vs Future prices)
        │  • OverheadCost              (Id, OutletId, CostType, Monthly/Daily/Hourly)
        │  • FrozenItem                (Id, OutletId, ItemName, Quantity, Vendor)
        │  • PlatformCharge            (Id, OutletId, Platform, Month, Charges)
        │  • DiscountCoupon            (Id, Code, Platform, MaxValue, Percentage)
        │  • IngredientPriceHistory    (Id, IngredientId, Price, Source, RecordedAt)
        │  • DailyPerformanceEntry     (Id, StaffId, Date, Shifts[], Orders, Quality)
        │  • StaffPerformanceRecord    (Id, StaffId, Period, Metrics, BonusAmount)
        │  • UserActivityEvent         (Id, UserId, EventType, Feature, Timestamp)
        │  • SalesItemType             (Id, ItemName, DefaultPrice)
        │  • OfflineExpenseType        (Id, ExpenseType)
        │  • OnlineExpenseType         (Id, ExpenseType)
        │  • PublicStats               (TotalOrders, MenuItemCount, AvgRating)
        │  • AppNotification           (Id, UserId, Type, Title, Message, IsRead)
        │  • PasswordResetToken        (Id, UserId, Token, Email, ExpiresAt)
        │  • EventLog                  (Id, EntityType, EntityId, EventType, ActorId, OldState, NewState, Timestamp) [NEW]
        │  • OutboxMessage             (Id, EventType, AggregateType, AggregateId, Payload, Status, RetryCount) [NEW]
        │  • UserSession               (Id, UserId, SessionId, Events[]) [NEW]
        │                   │
        └───────────────────┘
```

### 5.2 Key Relationships

| Parent Entity | Relationship | Child Entity | Join Key |
|--------------|-------------|-------------|----------|
| User | 1 → N | Order | `UserId` |
| User | 1 → 1 | LoyaltyAccount | `UserId` |
| User | 1 → 1 | CustomerWallet | Removed (July 2026) |
| User | 1 → N | WalletTransaction | Removed (July 2026) |
| User | 1 → N | PointsTransaction | `UserId` |
| User | 1 → N | AppNotification | `UserId` |
| User | 1 → N | ExternalOrderClaim | `UserId` |
| User | 1 → N | TableReservation | `UserId` |
| User | 1 → N | CustomerReview | `UserId` |
| User | 1 → 1 | CustomerSegment | `UserId` |
| User | 1 → 1 | CustomerSubscription | `UserId` |
| User | 1 → N | UserActivityEvent | `UserId` |
| Outlet | 1 → N | CafeMenuItem | `OutletId` |
| Outlet | 1 → N | MenuCategory | `OutletId` |
| Outlet | 1 → N | MenuSubCategory | `OutletId` |
| Outlet | 1 → N | Order | `OutletId` |
| Outlet | 1 → N | Sales | `OutletId` |
| Outlet | 1 → N | Expense | `OutletId` |
| Outlet | 1 → N | Staff | `OutletIds[]` |
| Outlet | 1 → N | Inventory | `OutletId` |
| Outlet | 1 → N | Ingredient | `OutletId` |
| Outlet | 1 → N | DeliveryZone | `OutletId` |
| Outlet | 1 → N | DeliveryPartner | `OutletId` |
| Outlet | 1 → N | Attendance | `OutletId` |
| Outlet | 1 → N | DailyPerformanceEntry | `OutletId` |
| Outlet | 1 → N | BonusConfiguration | `OutletId` |
| Outlet | 1 → N | WastageRecord | `OutletId` |
| Outlet | 1 → N | OnlineSale | `OutletId` |
| Outlet | 1 → N | OperationalExpense | `OutletId` |
| Outlet | 1 → N | DailyCashReconciliation | `OutletId` |
| Outlet | 1 → N | ComboMeal | `OutletId` |
| Outlet | 1 → N | HappyHourRule | `OutletId` |
| Outlet | 1 → N | SubscriptionPlan | `OutletId` |
| Outlet | 1 → N | PurchaseOrder | `OutletId` |
| MenuCategory | 1 → N | MenuSubCategory | `CategoryId` |
| MenuCategory | 1 → N | CafeMenuItem | `CategoryId` |
| MenuSubCategory | 1 → N | CafeMenuItem | `SubCategoryId` |
| CafeMenuItem | 1 → 1 | Recipe | `MenuItemId` |
| CafeMenuItem | 1 → 1 | PriceForecast | `MenuItemId` |
| Ingredient | 1 → N | IngredientPriceHistory | `IngredientId` |
| Ingredient | 1 → 1 | Inventory | `IngredientId` |
| Ingredient | 1 → N | PurchaseOrder | `IngredientId` |
| Order | 1 → 1 | CustomerReview | `OrderId` |
| Staff | 1 → N | Attendance | `StaffId` |
| Staff | 1 → N | DailyPerformanceEntry | `StaffId` |
| Staff | 1 → N | StaffPerformanceRecord | `StaffId` |
| Staff | 1 → N | LeaveRequest | `StaffId` |

> **Note:** MongoDB is schema-less — these relationships are enforced at the application layer via `ISoftDeletable` interface and domain validation in MongoService/Repository methods. Soft-delete pattern (`IsDeleted` + `DeletedAt` fields) prevents orphaned references. All query filters automatically exclude soft-deleted documents. An `OrphanCleanupFunction` handles background cascade cleanup.

---

## 6. Architectural Flaws & Remediation Log

> **All 17 originally identified architectural flaws have been resolved.** This section documents each flaw, the original problem, and the implemented solution.

### 6.1 Critical Issues — ✅ RESOLVED

#### FLAW 1: God Service Anti-Pattern — MongoService ✅ RESOLVED
- **Original Problem:** `MongoService` was a single class with 48+ collection references and hundreds of methods handling ALL data access.
- **Resolution:** Decomposed into **13 active domain-specific repository interfaces** (`IMenuRepository`, `IOrderRepository`, `ILoyaltyRepository`, `IInventoryRepository`, `IStaffRepository`, `IFinanceRepository`, `IUserRepository`, `IOfferRepository`, `IOutletRepository`, `INotificationRepository`, `IOperationsRepository`, `IPricingRepository`, `IAnalyticsRepository`). Wallet repository was removed in July 2026.
- **Files:** `api/Repositories/` (14 interface files), `api/Program.cs` (DI registrations)

#### FLAW 2: No Database Referential Integrity ✅ RESOLVED
- **Original Problem:** Hard deletes could orphan references across collections.
- **Resolution:** Implemented `ISoftDeletable` interface with `IsDeleted` and `DeletedAt` fields across 14 models. All 18 delete methods converted to soft-delete. ~72 query filters updated to exclude soft-deleted documents. `OrphanCleanupFunction` handles background cascade cleanup.
- **Files:** `api/Models/ISoftDeletable.cs`, 14 model files, `api/Functions/OrphanCleanupFunction.cs`

#### FLAW 3: Missing Request Validation Layer ✅ RESOLVED
- **Original Problem:** Input validation was inconsistent — no global validation middleware.
- **Resolution:** Created `InputSanitizationMiddleware` that runs globally on all requests for XSS/injection prevention. `ValidateBody<T>` helper with Data Annotations for per-request validation. `ValidationHelper` and `ValidationAttributes` provide consistent validation patterns across 32+ function files.
- **Files:** `api/Helpers/InputSanitizationMiddleware.cs`, `api/Helpers/ValidationHelper.cs`, `api/Helpers/ValidationAttributes.cs`

### 6.2 High-Priority Issues — ✅ RESOLVED

#### FLAW 4: No Connection Pooling Config ✅ RESOLVED
- **Original Problem:** MongoDB connection pool relied on defaults (100 max connections), risking pool exhaustion under load.
- **Resolution:** Explicitly configured `MongoClientSettings` with `MaxConnectionPoolSize`, `MinConnectionPoolSize`, `WaitQueueTimeout`, and `ServerSelectionTimeout`. `IMongoClient` registered as singleton in DI for proper connection reuse across Azure Functions instances.
- **Files:** `api/Services/MongoService.cs`, `api/Program.cs`

#### FLAW 5: No Caching Strategy ✅ RESOLVED
- **Original Problem:** Every API request hit MongoDB directly, even for rarely-changing reference data.
- **Resolution:** `IMemoryCache` applied to 12 reference data methods (categories, subcategories, rewards, active offers, outlet settings, expense types, sales item types) with sliding/absolute expiration. Cache invalidation on write operations.
- **Files:** `api/Services/MongoService.cs` (12 methods), `api/Program.cs` (`AddMemoryCache()`)

#### FLAW 6: No Pagination Enforcement ✅ RESOLVED
- **Original Problem:** Multiple endpoints returned all documents without pagination.
- **Resolution:** Created `PaginationHelper` with server-side default/max limits. Applied to all unbounded list endpoints. Count methods added for total record counts. Default page size enforced.
- **Files:** `api/Helpers/PaginationHelper.cs`, 3+ function files updated

#### FLAW 7: Fat Function Files ✅ RESOLVED
- **Original Problem:** Single function files had 13-20+ endpoints each (Inventory, Loyalty, Staff).
- **Resolution:** Split into CQRS-light pattern:
  - `InventoryFunction.cs` → `InventoryQueryFunction.cs` + `InventoryCommandFunction.cs`
  - `LoyaltyFunction.cs` → `LoyaltyUserFunction.cs` + `LoyaltyAdminFunction.cs`
  - `StaffFunction.cs` → `StaffQueryFunction.cs` + `StaffCommandFunction.cs`
- **Files:** 6 new function files replacing 3 original files

### 6.3 Medium-Priority Issues — ✅ RESOLVED

#### FLAW 8: Frontend Error Recovery ✅ RESOLVED
- **Original Problem:** No retry logic, no offline queueing, no graceful degradation in frontend services.
- **Resolution:** `error.interceptor.ts` now implements exponential backoff retry for transient 5xx errors. `OfflineQueueService` queues critical mutations when offline. `NetworkStatusService` tracks online/offline state. `ngsw-config.json` configured with API caching strategies (freshness mode for reference and other API data; performance mode only for partner delivery screens).
- **Files:** `frontend/src/app/interceptors/error.interceptor.ts`, `frontend/src/app/services/offline-queue.service.ts`, `frontend/src/app/services/network-status.service.ts`, `frontend/ngsw-config.json`

#### FLAW 9: No Database Indexing Strategy ✅ RESOLVED
- **Original Problem:** No documentation of indexing strategy, common query patterns lacked indexes.
- **Resolution:** 35+ compound indexes created in `MongoInitializationService`: `{OutletId, Date}` on sales/expenses/attendance, `{UserId, Status}` on orders, `{OutletId, Status}` on inventory, `{OutletId, CategoryId}` on menu items, and more. Strategy documented in `DATABASE_INDEXING_STRATEGY.md`.
- **Files:** `api/Services/MongoInitializationService.cs`, `DATABASE_INDEXING_STRATEGY.md`

#### FLAW 10: No API Versioning Strategy ✅ RESOLVED
- **Original Problem:** `ApiVersionMiddleware` existed but routes had no version support, no deprecation lifecycle.
- **Resolution:** Enhanced `ApiVersionMiddleware` with version negotiation via `Api-Version` header or query parameter, deprecation headers (`Sunset`, `Deprecation`), and `Supported-Api-Versions` response header listing all active versions.
- **Files:** `api/Helpers/ApiVersionMiddleware.cs`

#### FLAW 11: Timer Triggers Without Distributed Locking ✅ RESOLVED
- **Original Problem:** Timer triggers could run on multiple instances simultaneously.
- **Resolution:** Configured `host.json` singleton settings: `lockPeriod: 15s`, `listenerLockPeriod: 1min`, `lockAcquisitionTimeout: 1min`, `lockAcquisitionPollingInterval: 2s`. Azure Functions uses blob lease for singleton timer execution.
- **Files:** `api/host.json`

#### FLAW 12: No Rate Limiting Differentiation ✅ RESOLVED
- **Original Problem:** Same rate limit applied to all endpoints regardless of cost.
- **Resolution:** Implemented 4-tier rate limiting in `RateLimitingMiddleware`:
  - **Auth tier:** 10 requests/min, 30/hr (login, register, password reset)
  - **AdminWrite tier:** 60 requests/min, 600/hr (CRUD operations)
  - **ExportReport tier:** 20 requests/min, 200/hr (report exports, analytics)
  - **PublicRead tier:** 300 requests/min, 5000/hr (menu, health, public endpoints)
- **Files:** `api/Helpers/RateLimitingMiddleware.cs`

### 6.4 Low-Priority Issues — ✅ RESOLVED

#### FLAW 13: Mixed Authentication Patterns ✅ RESOLVED
- **Original Problem:** Auth logic duplicated across function files with inconsistent patterns.
- **Resolution:** Created `AuthorizationMiddleware` that runs on every request — extracts JWT claims and populates `FunctionContext.Items` with `UserId`, `Role`, `Username`. Extension methods provide declarative policy enforcement: `context.RequireAuthenticated(req)`, `context.RequireAdmin(req)`, `context.RequireAdminOrManager(req)`, `context.GetAuthInfo()`. Legacy `AuthorizationHelper` retained for backward compatibility.
- **Files:** `api/Helpers/AuthorizationMiddleware.cs`

#### FLAW 14: No Health Check for Dependencies ✅ RESOLVED
- **Original Problem:** Health endpoint only checked if the function app was running.
- **Resolution:** `HealthFunction.cs` rewritten with deep dependency checks:
  - **MongoDB:** ping + cluster stats (critical — returns 503 if down)
  - **Azure Blob Storage:** connectivity check (degraded if unavailable)
  - **Email/Razorpay/WhatsApp:** configuration presence checks
  - Returns `healthy`/`degraded`/`unhealthy` status with per-dependency breakdown
- **Files:** `api/Functions/HealthFunction.cs`

#### FLAW 15: No Event Sourcing ✅ RESOLVED
- **Original Problem:** Critical state mutations had no event trail for audit or replay.
- **Resolution:** Created `EventLogService` with fire-and-forget event logging (never throws, never breaks primary operation). `EventLog` model captures `EntityType`, `EntityId`, `EventType`, `ActorId`, `OldState`/`NewState` (JSON), `Metadata`, `Timestamp`. 3 compound indexes with 365-day TTL. Currently logging Order Create/Update/Cancel events — extensible to all critical entities.
- **Files:** `api/Models/EventLog.cs`, `api/Services/EventLogService.cs`

#### FLAW 16: Tight Coupling / No Interfaces ✅ RESOLVED
- **Original Problem:** Function files directly depended on `MongoService` — no abstraction, no testability.
- **Resolution:** 13 repository interfaces created (wallet repository retired with wallet module removal). `OrderFunction.cs` fully refactored as pattern — injects `IOrderRepository`, `IMenuRepository`, `IOfferRepository`, `ILoyaltyRepository`, `IUserRepository` instead of MongoService directly. All 16+ `_mongo.` calls replaced with typed interface calls. Pattern available for other function files to adopt.
- **Files:** `api/Repositories/` (13 interfaces), `api/Functions/OrderFunction.cs` (pattern implementation)

#### FLAW 17: No Outbox Pattern ✅ RESOLVED
- **Original Problem:** Order side effects (notifications, loyalty, email, WhatsApp) ran inline — partial failures caused inconsistent state.
- **Resolution:** Implemented Transactional Outbox pattern:
  - `OutboxMessage` model with status lifecycle (pending → processing → completed/failed)
  - `OutboxService` with exponential backoff retry (30s → 2m → 8m → 32m → ~2h), max 5 retries
  - `OutboxProcessorFunction` timer trigger (every 30s) processes 10+ event types: OrderWhatsApp, OrderEmail, OrderNotification, LoyaltyPoints, StatusUpdate events
  - 3 indexes: pending messages, aggregate lookup, 30-day TTL cleanup
  - `OrderFunction.CreateOrder` and `UpdateOrderStatus` now enqueue side effects instead of inline execution
- **Files:** `api/Models/OutboxMessage.cs`, `api/Services/OutboxService.cs`, `api/Functions/OutboxProcessorFunction.cs`, `api/Functions/OrderFunction.cs`

---

### Summary of Flaws — All Resolved

| Severity | # | Flaw | Status |
|----------|---|------|--------|
| 🔴 Critical | 1 | God Service (MongoService) | ✅ Resolved — 13 repository interfaces |
| 🔴 Critical | 2 | No Referential Integrity | ✅ Resolved — Soft-delete + ISoftDeletable |
| 🔴 Critical | 3 | Missing Validation Layer | ✅ Resolved — InputSanitizationMiddleware |
| 🟠 High | 4 | No Connection Pool Config | ✅ Resolved — Explicit MongoClientSettings |
| 🟠 High | 5 | No Caching Strategy | ✅ Resolved — IMemoryCache on 12 methods |
| 🟠 High | 6 | No Pagination Enforcement | ✅ Resolved — PaginationHelper with limits |
| 🟠 High | 7 | Fat Function Files | ✅ Resolved — CQRS-light split (6 new files) |
| 🟡 Medium | 8 | No Frontend Error Recovery | ✅ Resolved — Retry + offline queue + PWA |
| 🟡 Medium | 9 | No Index Strategy Docs | ✅ Resolved — 35+ indexes documented |
| 🟡 Medium | 10 | No API Versioning | ✅ Resolved — Version negotiation middleware |
| 🟡 Medium | 11 | Timer Trigger Lock | ✅ Resolved — host.json singleton config |
| 🟡 Medium | 12 | No Rate Limit Differentiation | ✅ Resolved — 4-tier rate limiting |
| 🟢 Low | 13 | Mixed Auth Patterns | ✅ Resolved — AuthorizationMiddleware |
| 🟢 Low | 14 | No Deep Health Checks | ✅ Resolved — Multi-dependency health checks |
| 🟢 Low | 15 | No Event Sourcing | ✅ Resolved — EventLogService |
| 🟢 Low | 16 | Tight Coupling / No Interfaces | ✅ Resolved — 13 repository interfaces |
| 🟢 Low | 17 | No Outbox Pattern | ✅ Resolved — OutboxService + processor |

---

> **Document updated — Version 3.1 — October 23, 2026**<br>
> Inventory counts elsewhere in this document are a July 2026 snapshot and have not been re-counted.

## 7. Current Status & Known Gaps

This section records implementation gaps confirmed during a source review on October 23, 2026. A listed feature may have configuration or external-service prerequisites that are not verifiable from source alone.

| Area | Current implementation status |
|---|---|
| **Dine-in MVP** | QR and waiter ordering, multiple order rounds, KOT workflow, kitchen item readiness, cashier request confirmation and direct cash/UPI entry, session closure, reporting, and audit events are implemented. Live database, payment, and physical-printer behavior still requires deployment testing. |
| **Ingredient market-price updates** | Manual refresh controls exist, but AGMARKNET and web-scraping providers return “pending/not implemented.” The scheduled price-update timer is commented out; automated market-price updates do not currently work. |
| **Customer recommendations** | Backend endpoints and a frontend service exist, but no customer-facing component currently consumes the service. |
| **Supplier/procurement management** | Auto-reorder can generate purchase orders and status updates are available. Supplier names are free text; supplier records and a complete supplier/procurement workflow are not implemented. |
| **Tax and GST amounts** | Online orders, dine-in orders, and counter sales currently store zero tax. GST reports can aggregate stored/imported values, but they should not be treated as proof of correct tax calculation or filing readiness. Tax is intentionally disabled in code pending business/GSTIN requirements. |
| **Automated tests** | The solution includes focused outlet-access regression tests in `api.Tests` (run `dotnet test api.Tests/api.Tests.csproj`). Angular regression tests cover outlet ordering controls, multi-role navigation, and waiter serving requests and can run with ChromeHeadless. Coverage remains limited; the older `AppComponent` spec has stale title/template expectations. Live database and end-to-end hardware testing remain outstanding. |
| **Third-party marketplace integration** | Swiggy/Zomato invoice claims and internal delivery-partner management exist; direct marketplace order/payout synchronization is not implemented. |
| **Two-factor authentication** | No 2FA flow was found in the current authentication implementation. |

The March 2026 audit documents are historical snapshots. See their October 2026 updates for current findings and corrected frontend integration notes.

## Staff orders: 20% discount

- On the authorized waiter **Takeaway** and **Dine-In** screens, select **Staff Order** before sending an order. The cart immediately shows the discount and payable total. Customer/QR ordering cannot request this discount; the API enforces the existing waiter-role and outlet permissions.
- The discount applies only to the selected takeaway order or dine-in round, not other rounds at the same table. The choice resets after submission, when the cart is emptied, or when changing tables.
- The server calculates 20% of the gross order value, including any tax, platform, delivery and packaging charges, rounded to paise. Staff pricing replaces order coupons and loyalty discounts. In mixed dine-in sessions, session coupons use only non-staff subtotal and session deductions cannot consume staff-round value.
- The existing `POST /takeaway/orders` and `POST /dine-in/order` requests accept `isStaffOrder: true`. Orders expose `isStaffOrder` and `staffDiscountAmount`; old orders default to false/zero. `staffDiscountAmount` is already included in `discountAmount`, not an additional deduction. Bill responses expose the staff amount separately from generic order adjustments, and bills/receipts label it **Staff discount (20%)**.
- Item changes, approved item voids and admin reconciliation recalculate the fixed discount. Admins can select **Staff Order - apply 20% off** in reconciliation for an existing Dine-In or Takeaway order; the preview immediately shows the discount and revised total. `PUT /manage/orders/{id}/reconcile` accepts optional `isStaffOrder`: true applies fixed staff pricing and replaces coupon/loyalty effects; false removes the staff discount without restoring previous coupons/loyalty; omission preserves the existing designation. Only the selected order/round changes. Staff-order reconciliation permits item and charge corrections but rejects manual subtotal/total overrides; its discount and loyalty inputs are disabled. Existing paid-session reconciliation rules still correct recorded paid values and payment-method totals when the bill changes, while partial collections remain factual. Re-saving is idempotent and refreshes the dashboard and Staff Discount KPI; it does not issue refunds.
- Web Sales shows a **Staff Discount** card with the amount and staff-order count for the selected IST order-date period, excluding cancelled/rejected orders. This is a breakdown of **Order Discounts**, not an additional deduction. App Order Value and collections continue using actual discounted bills and recorded payments respectively.
- Order management uses spaced desktop rows with separate mode/staff badges, item quantities, payable/gross values and grouped actions. At tablet/mobile widths, the same rows become labelled two-column cards without hiding status, partner, issue or reconciliation controls; full-session payment summaries remain above their rounds. Rows/cards display the reconciled customer name, falling back to the original username when no customer name is recorded; search matches both fields without changing the account username.
- **Web Sales Item Quantities** has an accessible heading toggle to collapse/expand its detailed table. It starts expanded; summary totals, search and CSV export remain available while collapsed. Navigation to detailed item analytics expands the table and preserves the current search.

## Phone Delivery Orders — backend/API and operating guide (October 2026)

### Staff workflow

Open **Operations > Phone Delivery Orders** as an **Admin or Manager**, choose the outlet, add menu items (including variants and add-ons), and enter the guest customer's name, phone, delivery address, and Google Maps location link. Add preparation notes for packing/special instructions. Select **Review total** to obtain the server-calculated amount, choose COD, prepaid cash, or prepaid UPI (bank/UPI reference required), then send the order. Copy the private tracking link for the customer; anyone holding it can see its limited tracking view.

Assign an outlet delivery partner from the phone-order list. Assignment can happen while the kitchen is pending, confirmed, preparing, or ready, but does not dispatch the order or change kitchen readiness. Kitchen staff pack and mark ready using the existing checklist. Only the assigned delivery partner can pick up a ready order, record COD collection after pickup when applicable, and mark it delivered after payment is paid. Prepaid orders do not need another collection. The delivery dashboard receives `deliveryLocationUrl` as the navigation destination; the server never downloads or follows the customer's Maps link.

**Requested delivery time is required for every new phone order**, including quotes. Staff select the customer's requested date and time in **IST**, independently of the browser/computer timezone. `requestedDeliveryAt` is an ISO timestamp with an explicit offset; the server requires a future instant and persists/returns `requestedDeliveryAtUtc`. This is the customer's delivery deadline, not the generic web-order `scheduledFor`/`isScheduled` kitchen-release mechanism. Phone orders still enter the kitchen as pending immediately. Route estimation does not replace the requested deadline. Missing/past times return 400 before creating an order/payment; unchanged idempotent retries of an already-created order remain valid after its requested time passes.

Assigned timed phone orders appear immediately in **only their assigned partner's Available Orders**, ordered by requested delivery time (with all bookings available through View All). Unassigned phone orders and another partner's phone orders are not public self-acceptance requests. A partner may have multiple future bookings, including while completing an existing delivery, provided they are Online, active, same-outlet, role-eligible and COD-enabled when required. Booking does **not** overwrite the partner's current-order pointer or reserve their busy status. Pickup still requires kitchen readiness and prepaid payment where applicable; it atomically reserves a free partner/current-order slot and moves the order into Active Delivery. A second delivery cannot be picked up until the current one is completed. Existing assigned work can be picked up/completed while Offline. Legacy phone orders without a requested time retain their previous assignment/display behavior.

Assignment requires an active, Online same-outlet partner linked to an active user with a delivery-partner role (including secondary roles); legacy untimed orders additionally require an available, non-busy partner. COD orders additionally require COD permission. Automatic assignment filters these order-specific requirements **before** choosing the highest-rated eligible partner. Manual assignment returns the specific outlet/COD rejection reason without mutating the order. The phone-order screen blocks stale partner selections and outlet mismatches, and reloads eligible partners after an assignment error. Assignment remains available for COD, prepaid cash, and prepaid UPI throughout all four pre-pickup statuses; out-for-delivery, delivered, and cancelled orders cannot be reassigned.

On **Manager Operations Board**, managers can now cancel individual order items (not only full-order cancellation) for eligible pre-fulfillment statuses (`pending`, `confirmed`, `scheduled`) using the same `cancel-item` safeguards as cashier cancellation.

### Delivery partner dashboard

The shared notification bell displays notification dates/times explicitly in IST alongside their relative age, independent of the device timezone. New notifications store UTC instants with `createdAtIsUtc: true`; the client honors this marker to avoid applying the legacy IST-wall-clock correction twice. Older unmarked notification timestamps retain their existing legacy interpretation.

The `/partner/delivery` workspace uses the shared application navbar, notification bell, account controls, and responsive role-aware navigation, matching other staff workspaces. Links remain additive across assigned roles and do not grant additional access. Delivery and partner roles land here after successful login, including users who also have cashier, waiter, or kitchen roles; admin/manager landing pages and explicit return URLs retain priority. The dashboard keeps its earnings cards, delivery actions, and outlet insights; shift start/end, trip logging, and shift-history controls are no longer shown. Historical shift/trip records and accounting remain unchanged. Parcel tasks, COD outstanding, and reviews remain available. Background refresh preserves entered COD values and shows an explicit stale-data warning if a refresh fails.

**Availability follows the assigned outlet's opening/closing times in IST**, independent of shifts or odometer entries. Opening is inclusive and closing exclusive; overnight schedules are supported. Partners are automatically Online at every opening and Offline at closing. The Online/Offline radio controls let partners pause new assignments during shop hours and resume before closing. A manual Offline pause expires at the **next shop opening**, not at midnight or logout. Outside opening hours, the controls are disabled and the API rejects attempts to force Online. Inactive/deleted/missing outlets are unavailable; invalid/equal opening and closing times are configuration errors, not an invented schedule.

Going Offline retains all current assignments: pickup, COD collection, and completion remain available, but new food-order assignments, self-acceptance and parcel assignments/acceptance are blocked. Busy partners may be Online and receive scheduled phone bookings, but cannot pick up a second delivery before completing the current one. Availability is evaluated server-side whenever partners are listed or resolved and before assignment; it does not depend on a browser staying open or a scheduled database update. Delivery completion and legacy shift actions cannot clear a manual pause. `profile.availability` returns `{isOnline,shopIsOpen,openingTime,closingTime,nextOpeningAtUtc,message}`; `PUT /partner/delivery/availability` accepts `{isOnline:true|false}` for the signed-in delivery partner and returns the resulting availability. The management status endpoint applies the same pause/resume rules without replacing the partner profile or clearing its current order.

When a login is linked to multiple active partner profiles, shared profile resolution prefers a profile at an active, non-deleted outlet over a legacy profile at an inactive outlet. Dashboard, pickup, COD collection, and completion use the same lookup. Existing single-profile behavior and the legacy fallback when no linked outlet is active are preserved; historical profiles and deliveries are not deleted or reassigned.

`GET /partner/delivery/dashboard` retains its existing fields and additionally returns `outletName`, `pickupAddress`, `todaySummary`, `performance`, `incentive`, `deliveryZones`, and `peakHours`. Analytics use today and the preceding six IST calendar days:

- **Today's summary:** completed deliveries are dated by completion time; accepted orders use their assignment timestamp, falling back to IST creation time for legacy records (`legacyAssignmentDates` reports that fallback count). In-progress reflects all currently active assignments. Cancellation dates use the recorded last-update time.
- **Performance:** on-time rate counts delivered orders completed by the recorded due time, excluding missing ETA/completion timestamps. Completion rate is delivered / (delivered + cancelled), excluding in-progress orders. Customer rating uses reviews recorded in the period; missing rate/rating denominators return `null`. Distance uses existing shift/trip accounting without counting both sources twice.
- **Incentives:** completing **10 deliveries in one IST day earns one ₹50 bonus**. There is no additional bonus at 20 deliveries. This is displayed separately from existing fuel/distance reimbursement and does not create an automatic payment or alter the payout ledger. Earnings/payout cards continue showing existing fuel reimbursement.
- **Zones and peak hours:** every partner sees all active zones for their outlet. Up to two non-overlapping three-hour IST windows show the busiest observed delivery-order creation hours over the last seven days, excluding deleted/cancelled/rejected orders. These are historical observations, not demand forecasts.

New assignments and route due times are recorded as UTC. New partner completions include an explicit UTC marker; legacy wall-clock completions remain supported. Analytics query outlet-scoped, date-bounded activity without the general order-list cap. Existing orders are not migrated. Older API deployments show newly unsupported metrics as unavailable rather than fabricated values. The route thumbnail is an illustration; **Navigate** opens the actual recorded destination in a new tab.

### Routes and contract

Routes below are relative to `/api`. Staff endpoints accept the existing bearer JWT and outlet context (`outletId` in the phone request/query, or `X-Outlet-Id`/default outlet). All role claims are considered for Admin/Manager authorization; a default outlet is context, not permission. Non-admin staff must have current authorized outlet access. No customer account is created or attached to the staff account, and these guest phone orders never earn loyalty.

| Route | Request / response |
|---|---|
| `POST /phone-orders/quote` | Same body as create. Returns `{subtotal,tax,platformCharge,deliveryFee,total}`; no mutation, KOT allocation, or idempotency key required. UPI reference may be empty for quoting. |
| `POST /phone-orders` | Requires `Idempotency-Key` (1–128 characters). Returns **201** `{order,message}`. Body: `{outletId?,customerName,phoneNumber,deliveryAddress,deliveryLocationUrl,requestedDeliveryAt,items:[{menuItemId,quantity,selectedVariantName?,selectedAddOnNames?}],paymentMethod,upiReference?,preparationNotes?,notes?,expectedTotal?}`. Payment methods are `cod`, `cash_at_counter`, `upi-qr`. If supplied, `expectedTotal` must exactly match the freshly computed total or the request returns **409** without recording an order/payment. Prepaid UPI requires `upiReference`. |
| `GET /phone-orders?outletId=...&status=...` | Returns `{orders:[...]}` scoped to one authorized outlet. Bounded to the newest 300 active orders plus 100 delivered/cancelled orders updated within seven days. Optional exact status filter. |
| `GET /public/phone-orders/{id}/tracking?token=...` | No login. Returns `{orderId,status,kotNumber,createdAt,updatedAt,paymentStatus,paymentMethod,total,deliveryPartnerName,etaMinutes}`; optional partner/ETA values may be null. Customer name and support phone are deliberately omitted. Invalid/missing tokens and non-phone/missing orders return indistinguishable **404** responses. |
| `POST /manage/delivery-partners/assign?channel=shop` | Existing `{orderId,deliveryPartnerId}` contract. Phone orders require authorized outlet access, an active same-outlet partner, and a pre-pickup order. Offline partners and COD-disabled partners for COD orders are rejected. Reassignment is allowed before pickup through this same endpoint. |
| `POST /partner/delivery/orders/{id}/pickup` | Existing partner action: assigned partner only; phone order must be ready, in the partner's outlet, with prepaid payment already paid (COD can remain pending). |
| `POST /partner/delivery/orders/{id}/cod/confirm` | Existing partner collection action after pickup: records the server total, collection log, actor, and timestamp; marks COD paid. |
| `POST /partner/delivery/orders/{id}/delivered` | Existing partner action: assigned partner, out-for-delivery status, and paid payment required. |

For recovery during crashes or technical incidents, admins now have a strict reconciliation endpoint:

| Route | Request / response |
|---|---|
| `PUT /manage/orders/{id}/reconcile` | **Admin only**. Requires `reason`. Supports item-level replacement (`items[]` with quantity/base price/add-ons), financial corrections (tax/platform/delivery/packaging/discount/loyalty/manual subtotal/manual total), payment fields, status updates (including cancellation), optional order timestamp correction via `createdAt` (ISO date-time), optional partner unassignment, and coupon/loyalty reset. Recomputes totals safely, stamps `lastReconciledAt/by/reason`, and records an `AdminReconciled` event for audit. Allowed order categories: **Web sales**, **Dine-In**, **Takeaway**, **Phone orders**, and **Counter sales**. |
| `POST /manage/orders/reconcile/missed` | **Admin only**. Creates a missing historical order directly from reconciliation UI for report correction. Requires `reason`, `createdAt`, `orderType`, and `items[]`; supports optional source/channel/status/payment/customer/notes plus financial fields (tax/platform/delivery/packaging/discount/loyalty/manual subtotal/manual total). Stamps reconciliation audit metadata and records an `AdminInsertedMissedOrder` event. |

Azure Functions reserves the `admin/` route prefix for host APIs. Reconciliation uses `manage/orders/`; the legacy `PUT /orders/{id}/reconcile` and `POST /orders/reconcile/missed` aliases remain available with the same admin authorization checks.

For linked dine-in orders, changing the payment method to Cash/COD or UPI reclassifies the **whole session's recorded collection**, including confirmed split payments and previously unallocated `amountPaid`. Method-only corrections preserve the collected total. For **fully paid sessions**, reconciling items or bill values also corrects `amountPaid` and confirmed payment entries to the revised session bill, using the selected Cash/COD or UPI method for the whole amount. If no actual method is selected, a single recorded method can be reused; split or unknown methods require an explicit choice. These are historical record corrections, not new receipts or automatic refunds. Unpaid/partially paid sessions retain their actual collected amounts. Merged sessions resolve to the final session. Session payment entries, amount paid and bill totals are saved together with optimistic concurrency checks; a session timeline entry records previous amounts/methods and the reason. Pending/rejected payments are unchanged. Historical collection totals and session summaries use these corrected entries. Unchanged bills and methods leave existing splits intact; set `reconcileSessionPaymentMethod: true` (the reconciliation form's explicit full-session checkbox) to repair an earlier method-only reconciliation.

The authorized `order` shape contains standard order fields, `id`, `items`, totals, fees, payment/status fields, partner information, `kotNumber`, customer/delivery/preparation details, timestamps, and `orderSource:"phone"`, `deliveryLocationUrl`, `recordedByName`, and frontend-relative `trackingPath:"/track-order/{id}?token=..."`. Internally, `channel:"shop"` and `orderType:"delivery"` distinguish these from customer web orders. Raw tracking tokens, request fingerprints, and outbox-recovery metadata are not serialized on standard order/dashboard responses; only the authorized phone endpoints expose a tracking link.

### Pricing, payment and fulfillment guarantees

- Quote and creation share the existing waiter takeaway item builder, preserving shop price precedence: `shopSellingPrice > webPrice > onlinePrice`; selected variants replace the base price and active add-ons are added per unit. Item availability and outlet-scoped catalog membership are checked. Quantities must be 1–1000, with 1–100 item lines.
- Tax and platform charges remain **zero**, matching existing shop-sale behavior. Delivery fee uses the existing active closest/default zone and free-delivery subtotal threshold. The current `delivery-zones/calculate-fee` estimator does **not** accept/resolve addresses; therefore quote and creation use exactly that same default-zone calculation, not geocoding or a guessed distance. Address-aware distance-based fee selection remains outside the existing estimator's capabilities.
- `cash_at_counter` and `upi-qr` are already-received payments and persist recorder/timestamp audit fields; UPI also persists its reference and confirmer. COD begins pending, with collection audited against the assigned partner. Client prices/fees cannot override server amounts.
- Creation idempotency is durable in MongoDB's unique order `_id`, scoped to staff actor + outlet + key; a stored request fingerprint rejects a different body using the same key with **409**. An identical retry returns the same order/link without repricing, even after menu prices change. Use a fresh key for a deliberately new order, but retain the original key/body on network retries.
- Kitchen notification and thermal KOT side effects are idempotently queued with stable outbox identifiers. An interrupted creation can recover side-effect queuing on an identical retry. KOTs show **PHONE DELIVERY - PACK FOR DELIVERY**, customer name, variants, add-ons and preparation notes, not waiter handover. Existing invoices include delivery fee, customer phone/address and payment details.
- Manual phone orders are excluded from partner self-claim queues and unassigned partner broadcasts. Kitchen/general status endpoints cannot dispatch/deliver them, regress a picked-up order, or bypass partner/payment requirements. Generic item cancellation is disallowed to avoid changing a prepaid amount; paid cancellation requires a refund workflow rather than silently cancelling received funds. Cancelling an unpaid phone order before pickup frees its assigned delivery partner (status `available`).

### Tracking privacy and deployment checks

Tracking tokens use 256 random bits, persist with the order, and are compared in constant time. Public tracking exposes no address, phone, customer identity, staff identity, Maps URL, tracking secret, or partner coordinates. Success, invalid-token and handled failure responses use **`Cache-Control: no-store, private`** and **`Referrer-Policy: no-referrer`**. Application request logs omit the tracking query. Configure any platform/CDN/APIM/access-log telemetry to redact query tokens as well; do not place tracking links in analytics or third-party logging. Treat the link as a private bearer capability.

Only explicit HTTPS Google Maps host/path patterns are accepted (`maps.app.goo.gl`, `goo.gl/maps/...`, `google.com/maps...`, `google.co.in/maps...`, `maps.google.com`, including documented `www` variants). Userinfo, arbitrary ports, lookalike domains, non-HTTPS links, and arbitrary fetch targets are rejected. Short-link destinations are intentionally not dereferenced server-side.

Frontend phone list and tracking requests use `ngsw-bypass=true`; public tracking bypasses auth/outlet/loading/offline interceptors. These pages must not be added to service-worker/API offline caches. Server no-store remains mandatory independently of frontend bypass.

Examples are in `api\phone-orders.http`. Backend regression tests are in `api.Tests\PhoneDeliveryOrderTests.cs`; run `dotnet test .\api.Tests\api.Tests.csproj`. Live MongoDB concurrency, actual printer output, notifications, and partner-device navigation should also be smoke-tested in the deployment environment before production rollout. Existing tax-disabled behavior and default-zone fee limitations are retained, not silently replaced.
