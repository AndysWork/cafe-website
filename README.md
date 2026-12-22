# Maa Tara Cafe Website

## Project Structure

- `frontend/`: Angular application
- `api/`: Azure Functions (.NET) backend

The Azure Static Web Apps workflow builds the frontend with Node `22.24.0`;
keep its `NODE_VERSION` aligned with Azure's supported runtime versions.

## Phone-order customer invoices

The customer's private phone-order tracking link includes **View invoice** and
**Download invoice** (a text receipt). No customer sign-in is required. Invoices
show the saved items, charges, total, current payment/order status and outlet
branding, and remain accessible after delivery. Reopening the invoice reloads it
so payment changes are reflected.

`GET /api/public/phone-orders/{id}/invoice?token={trackingToken}` requires the same
private token as tracking and returns `{ "invoiceText": "..." }`. Invalid tokens,
missing orders and non-phone orders return 404. Responses are private/no-store.
The invoice includes customer details; treat the shared link as confidential.
Deploy both the API and frontend to enable this feature.

## CSRF tokens and Azure workers

CSRF tokens are user-bound, valid for 60 minutes, and stored as SHA-256 hashes
in the shared MongoDB `CsrfTokens` collection, not in worker memory. All API
workers must use the same application database. The database identity needs
collection/index creation and read/write/delete permissions for this collection;
expiry and user indexes are created on first token issuance. Expired tokens
are rejected immediately and removed by MongoDB's TTL index.

Deploy the backend fix before retrying Kitchen Display updates. Previously
issued in-memory tokens will be rejected once; the frontend uses the returned
`csrf_token_invalid` challenge to refresh the token and retry once. CSRF
protection must remain enabled in production. No seed data or manual migration
is needed.

## Production CSP and service worker

Deploy the frontend build and its `staticwebapp.config.json` together.
Font Awesome loads from cdnjs; that origin is allowed in `style-src`,
`font-src`, and `connect-src` because the Angular service worker fetches these
assets too. Production critical-CSS inlining is disabled so Angular emits
ordinary stylesheet links rather than CSP-blocked inline `onload` handlers;
script and stylesheet minification remain enabled. Do not add `unsafe-inline`
to `script-src` to work around stylesheet loading.

Google Translate loads its widget stylesheet from
`https://www.gstatic.com/_/translate_http/` and calls
`https://translate-pa.googleapis.com`; the stylesheet and API origins are allowed
in the style/connect directives, with `/v1/` also allowed in `script-src` for its
JSONP language requests. Its sandboxed iframe needs one inline bootstrap script.
The `sha256-R6kjt5FwTd5vAw94Q08NLDZsSaGTzg4NsdIfKtECSp0=` source
allows only that exact script, verified against Google's `TE_20261115` widget,
not arbitrary inline JavaScript. If Google changes it, inspect the new bootstrap
and verify its hash before updating the policy; do not enable `unsafe-inline`
or `unsafe-eval`. `frame-src 'self'`, `frame-ancestors 'self'`, and
`X-Frame-Options: SAMEORIGIN` permit the widget's local helper frames while
continuing to prevent other origins from framing the cafe site.
Unrelated third-party scripts remain blocked.

The service-worker registration's policy version changes when its required CSP
changes, since installed workers retain their installation-time policy.
After deployment, the app applies downloaded updates on the next navigation
rather than interrupting the current screen. If an old worker still controls
the page, close the site's tabs and reopen it.

## Customer Journey & Traffic Intelligence

Open **Admin → Analytics → Customer Journey & Traffic**
(`/admin/customer-journey`). This is separate from the existing User Analytics
screen. Seven tabs cover Overview, Live Visitors, User Journey, Menu Intelligence,
Conversion & Abandonment, User Analytics, and Reports.

- **Visitor Journey Explorer:** search pseudonymous sessions or explicitly linked
  accounts; inspect chronological page, menu, cart, checkout and confirmed-order
  events. Per-page active time covers the whole selected journey, not just the
  current timeline page.
- **Insights:** daily traffic, navigation paths, category/item interest, viewed-item
  add/order rates, net item quantities, device/cart-value/delivery-charge
  abandonment breakdowns, first-time/returning comparisons, and CSV exports.
- **Consent:** tracking is off until opt-in. Account linking requires a separate
  permission. Declining does not prevent shopping. The persistent **Privacy
  choices** control stops tracking and requests erasure of the current session.
  Earlier anonymous history is not retrospectively linked on sign-in.
- **Privacy controls:** **Privacy choices** is a normal-flow link at the bottom of
  each page, not a floating button covering content or mobile actions. Mobile
  footer spacing keeps it above fixed navigation when scrolled to the bottom.
  The preferences panel still opens on first visit and can be reopened from
  the footer.
- **Retention:** new detailed journey and consented legacy records expire within
  30 days using UTC MongoDB TTL indexes; reporting also excludes expired records
  immediately, without waiting for TTL cleanup. Existing pre-feature legacy
  analytics retain their previous policy and are not imported into this module.
  Consent expires after 30 days; changing permissions does not extend its deadline.
- **Privacy:** only normalized page names and allowlisted measurements are sent,
  not query strings, search text, addresses, passwords or payment credentials.
  Session tokens are capabilities: never publish them or add them to logs.
  Reports require an administrator and one selected outlet.

Final journey and legacy analytics batches use `fetch` with `keepalive: true`
and `credentials: 'omit'`. They authenticate with the consented journey capability
in the JSON body, not cookies or JWT headers. Do not replace these requests with
`sendBeacon`: its credentials-included mode conflicts with the API's
non-credentialed cross-origin policy. Deploy the frontend to apply this fix;
enabling credentialed CORS is not required.

### Metric definitions and coverage

These are **consented, attributed website journeys**, not a replacement for full
web/Zomato sales reporting. Collection begins after deployment and opt-in; there
is no historical backfill. Visitors are consent-scoped pseudonymous identifiers,
not guaranteed unique people. First-time means unrecognized in retained history.
Registered business accounts are explicitly labelled as an all-outlets count.
Known signed-in staff/admin traffic is reported separately and excluded from
customer funnels; genuinely anonymous staff cannot be recognized as staff.

Active engagement counts focused, visible activity only, stopping after 60
seconds without input. Live activity uses a 90-second freshness window and is
independent of historical date filters. Report dates are inclusive IST dates
within the last 30 calendar days.

Overall conversion is sessions with backend-confirmed order placements divided
by customer sessions. The sequential funnel additionally requires stages in
order; direct/restored carts can skip stages. Nonempty carts become abandoned
only after 30 minutes inactive, excluding carts continued into a new session.
An earlier purchase does not hide a later abandoned cart.

Orders are confirmed from saved backend records, never browser-supplied totals.
Cancelled/deleted orders remain placements but are excluded from net revenue and
item quantities. Item conversion requires ordering after viewing that item.
High-interest/low-conversion flags require at least five viewing sessions and
less than 10% viewer order conversion; they are investigation signals.

### Deployment and API checks

Deploy frontend and backend together: legacy ingestion now requires a valid
consented journey capability and can no longer silently link the JWT account.
The application database identity needs collection/index creation and normal
read/write/delete permissions for `JourneySessions`, `JourneyEvents` and the
legacy analytics collections. Indexes initialize on first use; no seed data
or migration/backfill is required.
Concurrent requests share one index-initialization task. Browser cancellations
cancel only that request's wait, not shared setup; setup has a one-minute timeout,
stops on host shutdown, and retries on a later request after failure. Live polling
waits for an in-flight response rather than cancelling it every 15 seconds.

Request examples, including authorization/retention errors, are in
[api/customer-journey.http](api/customer-journey.http). Reports explicitly reject
selections exceeding 20,000 retained sessions or 200,000 retained events;
narrow the date range instead of accepting silently truncated results.

## Zomato Sales & Payout Parser

Admin users can open **Tools → Zomato Sales & Payout Parser** and upload:
- Zomato order history CSV
- Zomato settlement XLSX

The parser returns owner-level insights (order summary, settlement summary,
reconciliation gaps, top discount constructs, and highest-deduction orders) and
can be reused for future reporting periods with the same two-file workflow.
It also includes detailed views like peak order hour, item-wise sold quantity,
daily/hourly trends, detailed discount metrics, and additional deduction details
from the settlement workbook tab, including adjusted additional deductions and
actual payout credited (settled payout + "Total Additions" − "Total Deductions"
adjusted amounts; section subtotals are not double-counted). It also parses
reviews & ratings from the order history CSV: rating distribution, positive/negative
share, written reviews, complaint tags, item-wise and daily ratings, KPT on low vs
high rated orders, and a per-order feedback list (lowest rating first).
Each parse is now persisted outlet-wise in the
database by report period, and admins can delete saved parser records for a
specific date period directly from the parser tool.

Use **Custom Range** beside the saved-period selector to open the compact date
picker, select **From / To**, and click **Apply** to recalculate insights for
an inclusive range of report-local order dates, combining saved uploads. Order
IDs are deduplicated across overlapping uploads, with the latest uploaded row
winning. New parses retain source rows in the same outlet-scoped snapshot; older
summary-only snapshots must be re-uploaded once. Missing source coverage produces
an explicit error rather than a partial report. Date-range views are read-only
and do not create or delete snapshots.

Order-level payout is filtered by order date, not bank transfer date. Additional
adjustments and actual bank credit are shown only when the selection contains
complete, non-overlapping source-report periods. For partial or overlapping
periods these amounts are unavailable (not prorated or shown as zero).
`GET /api/reports/zomato-sales-payout/insights/range?startDate=yyyy-MM-dd&endDate=yyyy-MM-dd`
requires an admin and outlet context; incomplete source coverage returns HTTP 409.

### Kitchen & Pickup Performance

The parser's **Kitchen & Pickup** tab analyses delivered orders: mean, median,
P90 (linear interpolation), fastest/slowest orders, fixed duration distributions,
target breaches, daily trends, day-by-hour heatmaps, hourly volume and recurring
delay signals. Its KPT-versus-wait scatter shows four investigation groups;
the durations may overlap and are never added together.

Editable cafe targets default to **20 minutes KPT / 5 minutes rider wait**;
these are not Zomato SLAs. Targets apply to the current view, including its
optional immediately preceding equal-length-period comparison. Comparison
requires exact date coverage and reports unavailable data explicitly.
Timing changes use minutes; breach-rate changes use percentage points.

Cohorts cover items present, exact item/quantity combinations, total quantity,
distinct items, basket size and delivery type, with searchable, paginated results
and minimum-sample filters. Ready-marking groups and hourly marking issues,
rating/complaint rates by delay bucket, and searchable/filterable delayed-order
exceptions help investigate individual cases. Excess rider-wait minutes are
operational totals, not monetary loss estimates.

The Admin Dashboard also includes saved Zomato parser reports. Delivered orders
are merged into online sales (orders already present in legacy online sales are
skipped), payouts come from matching settlement rows (0 until a settlement is
uploaded), and settlement-only payouts are included. Platform items are
categorized by matching menu names (unmatched items appear as "Uncategorized");
per-item values are estimated from the order subtotal.
Item-wise Sales shows web/app, Zomato and combined web + Zomato quantities
alongside the total across all selected sources, both on screen and in the CSV.
Web/app includes dine-in, takeaway and phone orders; the source filter applies
to every quantity column. Matched item names and categories are grouped together.

The dashboard also shows **Total Zomato Sales** as the sum of recorded item
subtotals for the selected period, before discounts and fees. This is separate
from the net payout and is not added to revenue a second time. **Web Sales +
Zomato Sales** combines recorded web sales with those Zomato item subtotals;
it is not the net revenue figure.
The dashboard's **Total Revenue** card and breakdown panel show
`Total Revenue = Web Sales + Zomato Net Payout` (plus Swiggy, other online and
recorded offline sales when present). Zomato Net Payout = order-level payouts −
report additional deductions (ads etc.) + additional additions. Weekly
adjustments are applied only when the whole report period is inside the selected
range; partially overlapping reports are flagged and never prorated.

All metrics show sample counts. Zero waits are valid; blank and malformed/negative
timings are distinguished and excluded from duration denominators. Missing dates,
older source-validation coverage and small samples are flagged. Times remain
report-local. Item timings describe whole orders containing the item, not its
individual cooking time; rating/complaint associations do not establish causation.

Timing facts are saved with new snapshots and recalculated for custom dates.
Older snapshots lazily rebuild timing facts from retained source uploads without
replacing their financial summaries. Latest uploads win for overlapping order IDs.
Summary-only records need the original reports uploaded again; older retained
sources also need re-uploading to fully recover malformed-input provenance.
Missing source coverage is shown with an upload action, not an endless Retry
prompt. Upload the original CSV and XLSX for the missing dates and click
**Parse Reports** before requesting that range again. Missing comparison data
does not block current-period analytics.

## Ownly Orders & Payouts

Open **Tools → Ownly Sales & Payout Parser** to upload an Ownly **Past Orders**
XLSX. It is separate from Zomato and Swiggy: it has its own API, saved reports,
and upload screen; Zomato still requires its own CSV and settlement workbook.
Ownly reports show orders, customers, item quantities, daily sales, and payouts.
Item Gross Value is the cafe payout; platform commission is not deducted.
Tax and customer totals are shown separately and are not added to payout.
Item revenue is estimated proportionally when an order contains several items;
the workbook does not provide individual item prices. The filename's date range
is used when it covers the order dates; otherwise the order dates define the
period. Custom ranges require uploaded coverage, and overlapping order IDs use
the latest upload. Delivered Ownly orders also contribute to admin analytics
and dashboard platform totals without mixing their snapshots with Zomato.
Ownly and Swiggy use the same responsive parser layout, charts, filters, and
snapshot actions as Zomato. Unsupported source fields (such as ratings or
kitchen timings) are marked unavailable rather than inferred.

## Swiggy Orders & Payouts

Open **Tools → Swiggy Sales & Payout Parser** and upload the Swiggy order
CSV and payout annexure XLSX for the same period. These are stored separately
from Zomato and Ownly. The parser reconciles order IDs, item totals, settlement
fees and taxes, and report-level ads/other adjustments against the bank payout.
It shows items and quantities from the CSV, order-level payouts from the
annexure, and settlement date/UTR when provided. The CSV does not provide
customer names. Delivered parser orders also feed dashboard and analytics
platform totals; an uploaded parser order takes precedence over a matching
legacy Swiggy record. Report-level deductions are applied only to ranges
containing the complete report period and are never prorated.

## Web Sales Control Center

The Control Center defaults to today's IST date with the Today preset selected,
reducing initial order and report loading. Other presets and custom ranges remain
available. It loads sales, UPI and operational sections concurrently.
Order and collection data become usable without waiting for the menu or
operational signals. Partners come from the lightweight partner endpoint rather
than the legacy dashboard aggregate.

Order management renders 50 orders per page. Search and status filters cover the
entire selected period and reset to page one. Item totals and exports still cover
the full period, including ranges exceeding 5,000 orders. Session payment figures
remain full-session amounts; session order values cover all matching rounds, even
when those rounds span multiple pages. Detailed archived statistics and collapsed
item tables are instantiated only when opened.

Derived analytics are cached until orders change or reconciliation refreshes them.
Date formatters are reused. Menu data is cached for the current outlet while the
screen is open and invalidated by menu-refresh notifications. Superseded date/outlet
reads and outstanding reads on navigation away are unsubscribed.

`GET /api/orders` supports `includeTotalCount=false` to skip count queries and
pagination count headers during complete page traversal. Existing clients retain
count headers by default. SLA alerts batch linked order reads in groups of at most
500 instead of querying each round separately. Selected-period order, collection
and UPI traversal still occurs separately; server-side summary consolidation and
index tuning require a subsequent change with production query-plan measurements.

### Staff and family order discounts

Authorized staff/admin can select **Staff Order (20%)** or **Family Order (30%)**
in the waiter dine-in and takeaway screens. Admin reconciliation supports the
same designations for dine-in and pickup orders. Customers cannot request these
discounts through checkout or customer dine-in ordering.

Only one designation can apply. It replaces coupon and loyalty discounts on the
selected order, with two-decimal rounding on the subtotal plus tax, platform,
delivery and packaging charges. Dine-in discounts apply to the selected round,
not every order at the table; ordinary rounds remain eligible for session coupons
and loyalty. Item edits and voids recalculate the fixed discount.

Receipts, bill summaries and Control Center reporting label family savings
separately; they are already included in Order Discounts, not counted twice.
Reconciliation cannot combine special pricing with manual subtotal/total overrides.
Fully paid session records follow a corrected bill; actual partial collections
stay unchanged. Historical corrections do not issue automatic refunds.
Replacing a welcome coupon preserves its successful-use history.
Existing orders default to no family discount and need no data migration.

## Subscription earnings

Subscription payments are included in dashboard and analytics revenue on the
IST date they were confirmed (or creation date for older paid records). They
are counted once, not again for each meal. Confirmed subscription deliveries
also contribute their actual basket quantities to item analytics and exports;
the menu-price item value is informational and is not added to revenue again.

## Expense Management

In **View Expenses**, select the entry count beside an expense type to open
that type's records for the selected dates and source. The popup shows each
entry's amount, date, source, payment method, recorder (when available), and
notes. Select the **Records** count to see all entries in the current view.
Operational costs are excluded from this view.

## Recipe Calculator summary

The calculator ends with Overall Profitability. The separate detailed cost
analysis, suggested selling price cards, ingredient/overhead breakdown and final
price breakdown below it are no longer displayed. Pricing controls, calculations,
saved recipes and the other tabs are unchanged.

## AI Recipe Studio classification

Recipe Configuration uses the existing menu categories and their subcategories,
instead of a Cuisine selector or a fixed category list. Selecting a menu item
prefills its category and subcategory. Changing category clears the subcategory
and limits its choices to that category; items without a subcategory are supported.
Both values are retained with the recipe and passed as generation context.
Existing saved recipes remain readable.

### Model estimates and Calculator corrections

New Studio recipes start with model-estimated INR prices per ingredient unit
(for example, INR/gm for a quantity in gm), rather than requiring local ingredient
matches. Cost totals and selling recommendations use those estimates and the
configured margins, deductions and Opex contribution. These are not live market
quotes. Recipe Calculator can correct prices directly or optionally map each
line to a local ingredient and its price. Price provenance remains visible.

Nutrition is estimated per serving: calories, macros, fibre, sugar, saturated
fat, sodium, cholesterol and available calcium, iron, potassium and vitamins
A, C, D and B12. Missing values mean unknown, not zero. Estimates are not
laboratory analysis and must be reviewed independently.
Nutrition cards reflow to the available panel width, with labels above values
and units so longer nutrient names remain readable on smaller screens.

Saving a Studio-linked recipe in Calculator updates the same Studio history
entry and Saved Recipes using a stable recipe ID; it becomes visible in My AI
Recipes without creating another generation. Reopening retains corrected costs,
ingredients, instructions, nutrition and existing SOP. Duplicated and cross-outlet
copies are detached from the original Studio entry. Menu prices are not published.
Deleting a Studio entry retains its Calculator recipe as an independent saved recipe.
Ingredient or preparation changes retain nutrition and SOP but mark them outdated;
price-only edits do not. Save corrections first, then use **Regenerate nutrition
only** or the bilingual SOP's regenerate action explicitly in Studio. Saving does
not call AI. Review allergen and substitution suggestions after ingredient changes.

`PUT /api/ai-recipes/{id}/calculator` saves linked Calculator corrections;
`POST /api/ai-recipes/{id}/nutrition` refreshes only nutrition for the current
saved recipe. Both require admin authorization and the selected outlet.
Nutrition regeneration allows a 10,000-token completion budget because reasoning
models use that budget for both internal reasoning and the final nutrition JSON.
Token-limit exhaustion, provider refusals and unexpected completion statuses
return distinct errors; incomplete responses never replace saved nutrition or
clear its outdated marker. These POST requests are not automatically retried.
Calculator and Studio are separate MongoDB documents: failures are reported, not
treated as successful synchronization. Retry Save after an interrupted write; the
stable ID prevents duplicate recipes. See the [API examples](api/ai-recipe-studio.http).

## Customer Access

Customers can browse the menu and add items to the cart without signing in.
`GET /api/menu` is public; an optional `X-Outlet-Id` filters the results, and
customer visibility rules still apply. Some individual and category menu
endpoints require an outlet ID. Checkout, submitting dine-in orders, and making
reservations require authentication; staff functionality remains role-protected.
The `/reservations` page itself is public. The homepage Reserve button opens
the shared booking form in a popup. Guests can enter details, then use Sign in
to Reserve; their draft survives in-app login navigation and returns to the
reservation page for review and explicit confirmation (not automatic submission).
Drafts are held in memory only and are not retained across a browser reload.
My Reservations is shown only when signed in; the API continues to require
authentication for booking and private reservation access.
The cart and selected table remain available when a customer signs in.

In-app notifications target registered account IDs only. Guest placeholders
(including `guest_dinein` and `guest_takeaway`) are skipped before preference
lookups or notification writes; registered-user notification preferences still apply.

### My Profile

The profile overview shows the signed-in customer's photo, contact details,
live rewards balance, and three latest orders. Quick actions open orders,
favorites, saved addresses, loyalty rewards, and account settings. Edit Profile
opens a modal editor, while Favorites, Manage Addresses, and Account Settings
open their own modal views instead of an inline settings section. Account
Settings contains password and notification controls. Modals support Escape,
backdrop dismissal, focus restoration, and background scroll locking.
Password, notification preferences, photo management,
one-time personal fields, and checkout/payment recovery remain available.
Delivered orders can be reordered through the existing menu-availability/cart
flow; loading and retry states distinguish failed requests from empty accounts.

### Redeem Points

The loyalty page uses a turquoise-and-lime rewards layout with live balance,
tier progress, configured reward costs, and expandable points history (latest
entry first). Redemption still requires sufficient points and confirmation;
controls are disabled while a redemption is pending. Card/QR, tier benefits,
birthday bonuses, referrals, transfers, and external claims remain available.
Food icons and the bundled cafe artwork are decorative; the reference design's
example rewards and balances are not seeded into the account.

### Homepage quick navigation

The hero displays the full bundled pizza-and-drink image without cropping,
independently of live menu images. Desktop text overlays the image with a dark
gradient; on tablets, text sits above the unobscured image. Mobile places the
full image first, followed by centered copy and equal-width action buttons.

The mobile bottom bar opens separate dialogs for
Our Story, Offers, Rewards, and Contact. Dialogs support Escape, backdrop
dismissal, focus restoration, and scrolling without scrolling the page behind.
Our Story uses public statistics and recorded customer reviews. Its served-order
and menu/review counts are fetched afresh each time the dialog opens, bypassing
service-worker caching; loading and failure states replace stale counts. Its order
count covers Zomato/Swiggy imports, not all ordering channels. The displayed
Zomato rating of 4.2 is manually supplied, not fetched from Zomato.
Offers displays active configured deals and their codes and limits. Guests see
the loyalty overview; personal points and available rewards require login.
Contact uses the outlet address and clickable phone details, with Instagram,
Facebook, WhatsApp, and Google Maps icons inside the turquoise-and-lime card.
The quick category strip advances one category every three seconds when it
overflows. On mobile (up to 600px), a repeated visual set allows seamless forward
looping with safe-area edge spacing for curved displays; desktop resets to the
beginning and repeats. Its scrollbar is hidden;
manual scrolling and category links remain available. Automatic movement pauses
on hover, keyboard focus, hidden tabs, open popups, or reduced-motion preferences.
The Find Our Cafe artwork area supports a separate five-second looping carousel
with the same pause behavior. Its five supplied cafe photos display in their
provided order, filling the artwork area with proportional cropping, then repeat
from the first photo. The adjacent
text and maps link remain static.
These details are no longer repeated as inline sections below Discover. The
statistics strip, announcement banner, checkout recovery/reorder cards, category
grid, loyalty/offers panels, outlets/map, and reviews are removed from the page.
The mobile navigation and a compact copyright footer remain; the footer branding
and phone block are removed. Desktop Offers and Visit Us open the
corresponding dialogs. Desktop Our Story opens the same story popup as the
mobile bottom navigation.
Customer-only (`user`) accounts have no Dashboards or Operations dropdowns in
the navbar. Redundant customer Home links are removed (the logo returns home),
and Menu sits inside the Account dropdown instead of a separate navigation row.
A single Account menu contains Overview, Menu, My Orders, Reservations,
Subscriptions, Rewards, Profile and Logout; cart access and notifications remain.
Staff/admin and mixed-role accounts retain their additive workspace navigation.
Guests see direct Menu and Cart links, not Operations, My Account or Reserve
navbar links. The homepage Reserve popup and public reservation page remain
available; private account navigation is limited to signed-in users.
The customer account button displays the signed-in name; dropdown links are
highlighted only when their destination is active, rather than always emphasizing Profile.
The desktop cart sits next to Order Now, using a dark SVG icon on a lime
44px button with an item-count badge. Mobile keeps the same prominent cart
button in the header.
Navbar action buttons have 12px spacing; notifications match the cart's
lime button, dark SVG icon, and unread-count badge styling.
Mobile profile dropdowns toggle by tap and expand within the navigation drawer.
Hover opening and delayed closing are limited to desktop fine-pointer devices.
Instagram, Facebook, and WhatsApp icons link to the cafe's accounts below the
copyright. The benefits strip is removed; free delivery within 3 km on orders
of ₹299 or more is displayed inside the Offers dialog. This is promotional
copy only; it does not change delivery-zone fee calculations.

## Sign In

The mobile sign-in illustration is clipped to its SVG crop so tall/narrow
Android viewports do not expose the surrounding source image. Space is reserved
for the Home shortcut, and the form remains scrollable when the keyboard opens.

Checkout uses a turquoise/lime responsive design, with order details beside the
live summary on desktop and above it on mobile. Saved addresses, coupons,
loyalty redemption, scheduling, QR payment, and the final review step remain
available. Delivery messaging uses actual address checks rather than a fixed
free-delivery promotion from the visual reference.
WELCOME15 is available once per customer account through website checkout;
cancelling the order restores eligibility.
The API creates a unique partial index on Orders (MongoDB 6.0 or later required).
Existing duplicate active redemptions must be resolved before the index can be
created. When an active redemption's soft-deleted order is purged, only its
order ID, account ID, status and redemption flag are retained for enforcement.

Order confirmation emails use a mobile-friendly item layout. They show the
item subtotal and final total without presenting the difference as tax, since
the email payload does not contain a detailed breakdown of charges and savings.
The initial email confirms receipt, not acceptance. Invoice-claim updates and
staff messages use non-promotional templates, and ingredient alerts include
the same price details in HTML and plain text. Failed queued order emails enter
the outbox retry/dead-letter flow; previously completed messages are not retried.

Guest mobile navigation uses the turquoise/lime theme with Sign In.
Home and Menu rows are hidden on mobile; the logo still links Home,
the cart shortcut and landing-page information dialogs remain available.
On desktop, guest inner-page headers show only the Home-linked logo, cart, and
Sign In in the same turquoise/lime theme; Home and Menu rows remain hidden.

The Cart uses a turquoise cafe backdrop, rounded order-item and summary panels,
responsive quantity controls and a warm-gradient checkout action. Live totals,
loyalty previews, customizations, checkout recovery and dine-in actions remain.
Order notes retain their 500-character limit. Delivery terms are confirmed at
checkout rather than displaying an unverified free-delivery promotion.

Desktop Forgot Password follows the same two-column cafe theme, with a lime
Send Reset Link button, accessible email input, OR divider and Back to Login
link. Its success/error states and reset-email behavior are preserved; the
navbar is hidden on recovery. Mobile stacks centered cafe branding, the
translucent reset card and food artwork against the matching turquoise backdrop.

Desktop sign-in uses the same full-width turquoise background and two-column
composition as Create Account, with cafe artwork on the left and a rounded
translucent card on the right, without empty solid-color side bands.

On mobile, Create Account uses the matching turquoise cafe theme with centered
branding, a rounded translucent form, paired name and gender/birth-date fields,
lime submit action and food artwork. The customer navbar is hidden on mobile
registration, with an arrow/home exit instead. Desktop registration uses a
two-column turquoise layout with cafe branding and food artwork on the left,
a rounded form card on the right, and no customer navbar.
Existing validation, password strength, success confirmation and return URLs remain.

The login page uses the supplied cafe welcome artwork as its bundled background
with a rounded white sign-in card and lime actions. The artwork fits without
cropping on desktop. Mobile uses centered welcome branding above a translucent
rounded card, an OR divider, an outlined account-creation action, and food artwork
below the form. Responsive spacing fits standard desktop and mobile viewports
without page scrolling. Very small windows and zoomed views can
still scroll to keep all controls accessible. The full navbar is hidden only on
login; a Back to Home link provides an exit. Username/password authentication,
role-based destinations, return-URL handling, password recovery and account
creation are preserved. Password visibility can be toggled by keyboard.

## My Orders

The customer My Orders page uses the turquoise/lime theme with responsive
photo cards, actual item quantities, status badges and a delivery-progress strip.
Order thumbnails come from the live menu; an order-type illustration is used
when no matching image exists. Search matches order IDs and item names and
combines with the existing fulfillment/status filters. Table Bookings remains
available and supports searches by booking ID, customer, date or table.
Delivered cards expose Reorder and View Details; active orders link to tracking.
Inline expansion preserves payment, receipt, cancellation and dining-bill actions.
Quick reorder presets remain below the list. Admin order controls are retained.

New website and QR dine-in orders use the customer's profile first and last names,
joined with a space, as the customer display name. Login usernames remain unchanged
and are used only when no profile name is available. Explicitly entered dine-in
customer names still take precedence. Existing orders are not renamed automatically.

## Reservations

The customer Reservations page uses a turquoise photo hero, lime booking tabs
and confirmation button, rounded booking fields and selectable time chips.
Existing cafe photos illustrate the hero and the "Before You Confirm" panel.
The form and guidance sit side by side on desktop and stack with the form first
on smaller screens. Public booking, sign-in draft recovery, outlet availability,
time slots and guest counts, authenticated submissions, and My Reservations
actions are unchanged. The homepage's compact reservation popup shares the
booking controls without the full-page hero, photos or management tabs.

## Meal Subscriptions

The customer Subscriptions page uses a turquoise hero, lime section controls and
subscribe buttons, and responsive meal-plan cards. Plan names, prices, durations,
included items and benefits come from the subscription API, not the design reference.
Plan category filters wrap on narrow screens so their labels remain fully visible
without horizontal scrolling.
The desktop combo-menu category filters also wrap into full-height rows; mobile
continues to use the category drawer.
Cards use a configured plan image, an included item's image, or a matching live
menu item's image; category illustrations appear when no image is available.
The custom-combo introduction also links from curated plans to the live menu
builder. Existing category filters, mobile selection/schedule steps, delivery
options, checkout, payment requests, and subscription management remain available.

Admins manage plans in a searchable, paginated table with status and duration
filters. **Create Plan** opens the details drawer, followed by full-page menu
selection and review/publish steps. Fixed and per-day entry both save a canonical
full-period base price; the duration discount is applied once at checkout.
The admin table and customer plan cards cross out the base price when discounted
and show the discounted total rounded to whole rupees, with its effective daily rate.
This display rounding does not change checkout or payment amounts.
Plans retain their configured images, benefits, delivery flag and category.
Drafts are inactive and unavailable to customer purchases; existing paid
subscriptions are not changed by plan edits.

Plans are public by default. In **Plan Details > Plan Visibility**, admins can
choose **Private** and assign one or more existing users using name, username,
email or phone search. Only assigned, signed-in users see that plan and can
subscribe through the existing checkout/payment flow. Guests and other users
cannot list or purchase it, including by submitting its ID directly. Assignment
lists are returned only by admin endpoints, not the customer catalogue.
Edit the plan to add/remove assignments; switching to public clears assignments
when saved. Removing access prevents future purchases but does not cancel an
already purchased subscription. Private drafts remain unavailable until published.

Menu selections support quantities and individual serving weekdays. The weekly
pattern repeats over the subscription and is copied into the purchased basket.
Reusable named menu sets are stored per outlet in `SubscriptionMenuSets` and can
be applied or deleted. Existing items without serving days remain everyday items.
This schedule describes the basket; it does not introduce automatic delivery
order generation.
Curated and custom-combo checkout both offer
**3.00 PM to 4.30 PM (Pre Workout Punch)** as a delivery window and retain the
selected window on the purchased subscription.

**My Subscription** uses the turquoise/lime dashboard with a delivery progress
ring, today's basket, upcoming meals, confirmed meal history, recipe nutrition,
meal feedback and weekly ratings. It uses the purchased basket and serving/delivery
weekdays, not sample meals or nutrition figures from the design.
The displayed last subscription day is inclusive: a seven-day subscription
starting 1 December shows 7 December. The stored end date remains the exclusive
8 December expiry boundary used by the meal schedule. History and pause-resume
messages use the same inclusive date; pause extensions still apply normally.
Customers can swap one undelivered meal per Monday-Sunday IST week, using only
another item already included in their purchase. Next-week customization rearranges
the purchased meals while preserving each item's total weekly quantity; neither
action changes the price. Paid, active, unpaused subscriptions are required.

Customers can **Reschedule Delivery** on today's meal card to any other configured
window that starts later the same IST day. Changes are permitted through exactly
two hours before the *currently scheduled* window starts (for example, through
1:00 PM for a 3:00 PM start). The new window only needs to be in the future; it
does not require two hours' notice. Each successful change uses the new current
window for subsequent cutoff checks. The override affects only today's basket,
not the subscription's usual window or later deliveries. Paid/active status,
today's actual schedule, delivery confirmation, allowed slots and the displayed
revision are rechecked server-side. Delivered or paused meals cannot be rescheduled.
The subscription change, timing audit and operational in-app alerts to active
admins are committed together in a MongoDB transaction, along with one queued
email per admin with an email address. At least one admin email recipient is
required; missing addresses are logged. These operational in-app alerts are not
suppressed by optional customer notification preferences. Emails use the existing
outbox processor and its retry/dead-letter monitoring; the default processing
interval is 90 seconds. Admins see the effective window in **Today's Meal Deliveries**.
Request examples are in [subscription-delivery-rescheduling.http](api/subscription-delivery-rescheduling.http).

**Subscription Plans > Active Subscribers Journey** lists active and paused paid
subscribers for the selected outlet, with server-side search, status filtering and
pagination. **View Journey** shows staff-confirmed basket totals, meal feedback,
average meal ratings, weekly ratings, applied delivery timing changes (old/new
windows and timestamps), pause starts/current deadline/days consumed, weekly swap
usage and next week's meal baskets. The journey can be filtered to deliveries,
changes/pauses or next week. These are read-only admin endpoints with outlet access
checks; no payment internals or customer account records are returned.
Paused dates are distinguished from deliveries, and missing confirmations or
ratings are not invented.
Missing or omitted meal/average ratings display **NA**, rather than an empty or
`undefined/5` score. Swaps and actual next-week basket changes now save
timestamped before/after snapshots with the existing revision-checked subscription
write. Repeated customizations retain earlier records; unchanged baskets do not
create a customization event. Older swap-week usage and modified baskets remain
visible, but missing historical action types/timestamps and individual pause
resume times are not fabricated. Rescheduling remains an immediately applied
change, not an admin approval request. Examples are in
[subscription-journeys.http](api/subscription-journeys.http).

Admins/managers confirm today's complete basket under **Subscription Plans >
Today's Meal Deliveries (IST)**, after delivery. Outlet access and the displayed
basket revision are checked on the server. Completion and nutrition progress count
only these confirmations, not elapsed dates or customer assertions. Existing
subscriptions start with no delivery confirmations; past deliveries are not inferred.
Saved recipes link by menu item ID and outlet. Nutrition is multiplied by basket
quantities, marked as recipe estimates, and snapshotted at delivery; unknown or
outdated nutrition stays unavailable rather than becoming zero. Progress totals
are unavailable when confirmed deliveries have incomplete corresponding nutrition.
Feedback is available only for confirmed deliveries; weekly ratings require a
confirmed delivery in the current IST week. Feedback, ratings, swaps and schedules
persist in the purchased subscription with revision-checked updates. This adds
delivery confirmation, not automatic order generation or dispatch.
Example requests are in [subscription-meals.http](api/subscription-meals.http).

The admin overview uses confirmed (`paid`) subscriptions: lifetime subscription
count, current/prior IST calendar-month payment counts and actual `AmountPaid`
revenue, and distinct current paid customers per plan (including valid pauses).
Pending payment confirmation remains on the management page. Profitability is
an estimate from recorded menu making prices, quantities and scheduled weekdays,
assuming a start today in IST and excluding delivery/labour/overheads. Missing
costs are reported rather than treated as zero; the full margin is withheld.
Feature checkboxes persist descriptive benefits, not new fulfilment workflows.

New subscriptions and plans support only these durations, for both curated plans
and custom combos:

| Duration | Discount | Pauses per subscription | Maximum days per pause |
| --- | --- | --- | --- |
| 7 days | 3% | 1 | 3 |
| 14 days | 5% | 1 | 5 |
| 30 days | 10% | 2 | 7 |

Pause allowances apply across the entire purchased subscription, not per month.
Choose a duration in **My Subscriptions**; deliveries resume automatically at that
deadline, or earlier using **Resume Deliveries**. The subscription end date extends
by the days actually paused, rounded up for partial days and capped at the selected
duration. Remaining pauses and the automatic-resume time (IST) appear beside the controls.
Existing 7-, 14- and 30-day subscriptions use the new pause caps without changing
paid amounts or stored discounts. Legacy non-standard durations retain a two-pause,
seven-days-per-pause allowance; they cannot be purchased again.
The backend enforces these limits, records pause history, and uses versioned
updates to prevent duplicate extensions from simultaneous requests.
`ResumeSubscriptionPauses` runs every minute; subscription reads also reconcile
overdue pauses if the timer was delayed. Existing open pauses without a deadline
are capped at their duration's pause limit. Completed pauses from before pause
history was introduced cannot be counted retroactively against the allowance.
The function host requires its normal storage connection
for timer scheduling. Example API requests are in [subscriptions.http](api/subscriptions.http).

## Timezone Standard

IST (India Standard Time) is the business timezone. Calendar dates and timestamp
instants are distinct: a calendar date is not a UTC instant, while new dine-in
timestamps are stored as UTC instants and displayed in IST. Other legacy flows
still need field-by-field review; do not apply a blanket timestamp conversion.

- Use `IstDateHelper` for IST business-date operations, and explicit UTC values
  for new dine-in timestamp instants.
- Text dates in reconciliation, frozen-item, and inventory imports use
  `dd/MM/yyyy`, `dd-MM-yyyy`, or `yyyy-MM-dd`.
- Frontend business date formatting and payload preparation should use utilities in `frontend/src/app/utils/date-utils.ts`:
	- `getIstInputDate(...)`
	- `getIstIsoString(...)`
	- `getIstFileStamp(...)`

## Validation Notes

### Hyperpure lot history

In Hyperpure Inventory, **View lots** expands each item's delivery history,
newest first. **Delivery Date equals Document Date** (the challan/invoice date),
not the time the PDF was imported. New receipts save this date on their lots;
existing lots resolve it from their confirmed purchase reference, including
depleted and merged lots. Unlinked legacy/opening lots retain their recorded
stock-in date when no purchase document is available. Import confirmation and
transaction timestamps still record the actual operation time. There is no
separate delivery-date entry. Each lot shows its batch and purchase references, original
received quantity, remaining quantity, tax-inclusive unit cost, expiry, and
available/depleted status. **All lots** includes depleted lots; **Available lots**
shows only lots with remaining stock. Empty-stock items retain their lot history.
Viewing history is read-only and does not change stock or transfer allocation.

### Hyperpure lot-specific transfers

In **View lots**, choose **Transfer this lot** on an available lot. The transfer
form shows the lot's document-based delivery date, unit cost and remaining quantity. Enter a
partial quantity or choose **Use full lot quantity**, then select a same-unit
main inventory target and confirm. Only the selected lot is consumed: shortages,
missing lots and depleted lots are rejected without falling back to other lots.
Depleted lots cannot be selected for transfer.

The source-lot dropdown also supports **All available lots (FIFO)**, preserving
existing item-level and bulk transfer allocation. All transfers remain atomic,
outlet-scoped and cost-preserving, retaining source/target batch IDs in the audit.
The optional API `sourceBatchId` is part of the persisted recovery request and
idempotency identity. After an uncertain response, check status and retry only
the identical saved request. Historical FIFO requests remain compatible.
Destination lots retain the source document date as their received date. Existing
transferred lots show the document date when their transfer audit and purchase
reference can be matched; unmatched legacy lots retain their recorded date.
Transfer history and transactions continue to record the actual transfer time.

### AI-generated main inventory definitions

Select Hyperpure inventory items and choose **AI analyze selected items**.
The existing server-side OpenAI credentials are reused. Optional
`OpenAI__InventoryModel` overrides the recipe model used by default. Requests
contain only product descriptions (supplier prefixes are removed locally);
stock, costs, prices, outlet/item IDs, credentials and code are not sent.
This uses the configured OpenAI API and may incur its normal usage charges.
Up to 200 selected items are analyzed in batches of 20. Provider failures or
invalid responses fail explicitly without creating inventory.

Review and edit the proposed name and category, select the rows to approve,
then **Approve & create main items**. Brand prefixes before ` - ` become the
supplier; unbranded items use `Hyperpure`. Food pack/weight/container details
are removed while meaningful variety is retained. Packaging retains subtype,
GSM, size/capacity and dimensions, removing purchase pack counts only.
Examples:
- `Golden Crown - Salad Oil, 500 ml`: **Oil / Salad Oil / Golden Crown**.
- `Doctors' Choice - Refined Soyabean Oil, 1 L Pouch (Pack of 12)`:
  **Oil / Refined Soyabean Oil / Doctors' Choice**.
- `Kraft Paper Bag (SOS Pouch), 80 GSM (W: 18 X G: 12.5 X H: 27 cm) (Pack of 100)`:
  **Kraft Paper Bag / SOS Pouch, 80 GSM (W: 18 X G: 12.5 X H: 27 cm) / Hyperpure**.

Approval atomically creates/reuses outlet categories and same-name/category/unit
main inventory items, links ingredients for the price calculator, and remembers
approved Hyperpure-to-main matches. New items have **zero stock**; Hyperpure lots
and purchase history are untouched. Transfer stock separately. Reused main items
retain their current stock and supplier, even when another brand maps to them.
Names/categories differing by case reuse existing definitions.
The audit is stored in `HyperpureItemCreations`. A saved request/key supports
status checks and identical retries after an uncertain response or reload.
Source name/unit/supplier changes invalidate approval and require a fresh review.

### Hyperpure main inventory matching

Use **Review / reload main inventory matches** in Hyperpure Inventory to load
local name suggestions and previously approved matches. Each candidate includes
a reason; no external AI service or commercial license is required. Suggestions
reuse the similar-item normalization below and require exactly matching stock
units. They are never automatically approved. Check ingredient, variety and
quality, select a suggested or other same-unit main inventory item, then choose
**Approve & remember**. **Forget match** removes the saved selection.

Approvals are stored per outlet and Hyperpure item in `HyperpureMainMatches`,
with the approving user and timestamp. Renamed, inactive, merged-source or
unit-incompatible items invalidate saved matches and must be reviewed again.
After loading the review, valid approved matches preselect targets in individual
and selected-item bulk transfer forms. Quantities remain blank and transfers
still require confirmation. Matching itself never changes stock or lots.
After an uncertain save/forget response, reload matches before retrying.

### Transfer all approved matched items

**Transfer all matched** refreshes the selected outlet's stock and saved matches,
then opens the existing bulk transfer review with valid approved targets and
full remaining item quantities filled in. It includes all available matched
items, regardless of stock search filters or checkbox selection. It excludes
empty items and available items without valid approved matches, and reports
the prepared/excluded counts. Suggestions alone never qualify as approvals.

Review targets and quantities, then confirm **Transfer valid items** to execute.
Allocation is item-level FIFO, not a single selected lot. Every row remains a
separate atomic transfer; failures are reported individually. Unknown outcomes
stop processing, retain the pending request/key and leave later items unattempted.
Recover that request before continuing. Completed rows are not resent from the
same review. Reopening **Transfer all matched** uses fresh remaining stock, not
the original full quantities. Preparation failures and outlet changes never
start transfers. This does not introduce a server-side bulk job.

### Hyperpure similar-item review

The Hyperpure Inventory tab has local similar-item analysis (no AI service).
Suggestions normalize case/punctuation, the word "new" and supplier brand
prefixes (`Brand - Product`). Single fixed trailing pack weights can differ
when inventory is already tracked in the same weight/volume unit: for example,
`Mayurank - Corn Flour, 1 Kg` and `Yoka - Corn Flour, 500 gm` can be suggested
together as `Corn Flour` when both use `kg`. Piece-based quantities, ambiguous
multipacks, varieties and different stock units remain separate. This is
local name matching, not a guarantee that brands or ingredients are equivalent.

For red and yellow capsicum already tracked in `kg`, suggestions also ignore
`Big` / `Mixed Size/Shape` pack labels and stated weight ranges. The red packs
are suggested together as **Red Capsicum**, and yellow packs as **Yellow Capsicum**.
Colours remain separate; green capsicum is unchanged. Piece-based stock, chopped
or organic varieties, and multipacks are not combined by this rule. This does not
infer a variable pack's actual weight or approve a merge automatically.

An admin can select a canonical name and target ID, then approve a same-unit,
same-outlet merge. MongoDB transactions move intact batches into the target,
retire source records as aliases, and retain a merge audit. Original purchase
and transfer receipts remain unchanged. Future exact-name imports follow
approved aliases; purchase deletion resolves aliases and still rejects used
batches. Main inventory is untouched. There is no automatic undo.

Merge requests use a persisted idempotency key. After an uncertain response or
reload, check merge status or retry the identical request, never create a new key.

- Image compression uses Magick.NET (Apache 2.0), with bundled ImageMagick
  native libraries. No image-processing license key or paid subscription is
  required. JPEG/PNG/WebP uploads and WebP menu thumbnails are supported;
  GIF passthrough preserves animations.
- Backend projects require the .NET 10 SDK. Before deploying to an existing
  Azure Function App, configure its stack for .NET 10 isolated and verify the
  hosting plan supports it. Linux Consumption does not support .NET 10; migrate
  to a supported plan first. Deployment scripts do not upgrade existing apps.
- Backend build: `dotnet build` from `api/`
- Frontend build: `npm run build` from `frontend/`
- UTC-pattern audit can be run using repository audit scripts/commands used during migration.

### Staged UTC marker rollout

The local and deployed APIs can share a database. Keep
`Timezone__EnableUtcMarkers` unset or `false` while any API instance is running
code that cannot read additional MongoDB fields. Deploy the compatible code
to **every** instance first, including local instances that use the database.
Only after verifying that all instances are upgraded, set
`Timezone__EnableUtcMarkers=true` on each instance and restart it. Roll back only
to a version that tolerates these fields once marker writes have begun.

Markers identify new dine-in session creation, settlement, timeline, and order
creation timestamps. They do not classify older records or normalize every order
or financial field. Unmarked records retain the existing compatibility behavior;
the dine-in report's historical timestamp heuristic remains provisional. Until
markers are enabled, newly created unmarked records can still exhibit the
legacy mixed-clock issue. No historical records are migrated by this setting.

GST, UPI reconciliation, and web-sales order date filtering use the UTC marker
for creation timestamps. Unmarked orders are treated as legacy wall-clock values,
so historical unmarked UTC records still require reconciliation. Other order
timestamps may use a different convention and must not be interpreted using the
creation marker.

The kitchen queue resolves unmarked, session-linked dine-in order creation
timestamps as UTC, retaining the existing ObjectId-based compatibility check for
historical IST wall-clock records. Phone orders use their UTC creation-time
contract, independently of their hash-based IDs; an explicit `createdAtIsUtc=false`
retains IST wall-clock interpretation. Phone creation writes the optional UTC marker
only when the staged rollout flag is enabled. Older unmarked phone orders from
before the UTC-writing change cannot be distinguished by ID and require explicit
classification if historical correction is needed. Other unmarked orders remain IST wall-clock.
Its `createdAt` response includes an explicit `+05:30` offset, and elapsed minutes
and completed-today creation-date checks use the same normalized value. This does
not enable marker writes, migrate stored records, or reinterpret preparation timestamps.

The notification bell interprets notification creation timestamps as stored IST
wall-clock values, including legacy MongoDB values serialized with `Z`. Explicit
IST offsets are preserved. Relative ages and older notification dates therefore
remain independent of the browser timezone; stored notification data is unchanged.

The read-only historical audit found expense and sales dates stored at both
00:00 UTC and 18:30 UTC. Do not blanket-convert their boundaries or data.
Those fields require a separate data-contract audit and regression tests.
Expense create/update and spreadsheet imports construct unspecified-kind dates,
which the MongoDB driver serializes using the API host's local timezone. Sales
create/update accept a `DateTime` from JSON while spreadsheet imports construct
unspecified-kind dates. Date-range and summary consumers also serialize
unspecified-kind boundaries, and cash reconciliation uses a separate storage
range. Consequently, changing only a writer or a range query can shift records
or make related reports disagree. Historical dates cannot be classified solely
by their stored time of day.

Web-sales order lists select the most recent records separately for marked UTC
and unmarked legacy orders, then apply their existing safety limit after
normalization. Dine-in audit events are streamed for the candidate date range
and normalized before selecting the latest 500; their legacy classification
still uses the provisional ObjectId heuristic.

The marker rollout is not yet validated across all screens, existing mixed
records, or deployed/local API instances; do not enable it until those checks
are complete. In particular, cash reconciliation still uses a raw order
timestamp range, session lookup sorts raw creation timestamps, and history
deletion uses a raw cutoff. These paths need compatible treatment and tests
before marker rollout. The web-sales safety limit also still caps results used
for some counts and reports, rather than representing an unlimited total.
