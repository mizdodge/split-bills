## 1.6.0 — 2026-12-21

- Added optional **Reservation / Order List Auto-Assignment** on `/Transactions/Upload` (`OrderListText`, up to 20,000 characters) supporting numbered lists, WhatsApp messages, notes, and pasted Excel tables; leaving the field empty preserves the exact existing upload workflow.
- Processed pasted order lists together with receipt photos through `IAiReceiptOrderAssignmentService` (`ReceiptWithOrderListAiResult` / `OrderListAssignmentAiResult` with strict JSON schemas and prompt-injection-isolated data blocks) while preserving `ReceiptAiResult` (`schemaVersion: "2.0"`) unchanged.
- Added deterministic `IOrderListReconciliationService` to match unambiguous workspace members, create transaction-scoped guests, keep duplicate/similar names separate and flagged (`AmbiguousParticipantIdentity`), support names-only lists without inventing assignments, reconcile quantities against receipt line items as the source of truth, and re-reconcile draft assignments after Step 2 (`Review`) item/quantity edits.
- Added editable AI draft review on `/Transactions/Split/{id}` with exception banners, one-click member linking, jump-to-item navigation, unresolved-first prioritization and filtering for large groups, and duplicate-free reprocessing (`Reprocess` / `ReprocessOrderList`). All monetary calculations remain exclusively in `ISplitBillCalculator`.
- Added a separate, rate-limited, antiforgery-protected **Report a mismatch** form (`POST /g/report-mismatch/{token}`) on existing guest bill links that notifies the transaction uploader (`BillMismatchReported`) without automatically changing finalized bills, with organizer resolution controls on `/Transactions/Details/{id}`.
- Added idempotent additive SQLite upgrades (`Transactions.ReservationOrderListText`, `Transactions.AutoAssignmentPlanJson`, `BillMismatchReports`, `UserNotifications.BillMismatchReportId`), complete `id-ID`/`en-US` localization parity, and 12 automated tests covering all 10 auto-assignment scenarios plus guest mismatch reporting and schema idempotency.

## 1.5.2 — 2026-11-27

- Fixed Microsoft Entra sign-in when saved credentials are unavailable and switched the existing callback to a top-level GET so the browser carries the session and account-binding cookies.
- Reloaded cached Entra credentials on the next sign-in after saving or rotating the client secret. Added redacted server warnings for unavailable credentials and callback failures.
- Fixed payment-proof uploads that arrive after a bill has been marked paid. The member returns to the bill with its updated status.

## 1.5.1 — 2026-11-23

- Added pending **Consolidated FIFO Payment Approvals** directly to `/Payments/Approvals` alongside single-bill claims (including AI extracted amount, proof modal viewer, editable final amount, live server-side FIFO allocation preview, overpayment/duplicate guards, and Confirm/Reject actions returning to `/Payments/Approvals`).
- Updated in-app notifications (`/Notifications`), Web Push notifications (`WebPushDeliveryProcessor`), and SharePoint/Teams outbox notifications (`SharePointNotificationOutboxService`) for `ConsolidatedPaymentSubmitted` to deep-link directly to `/Payments/Approvals?focusRequest={id}` (with quick link to `/MemberBalances`).
- Aligned the consolidated payment proof upload form on `/MyBills` (`Payment proof`, `Note (optional)`, and `Submit payment proof`) to a uniform single-row `43px` control height with the format hint placed on a dedicated full-width row underneath.
- Added `<DefaultItemExcludes>` in `Splitbill.csproj` so local backup/publish folders never interfere with MSBuild resource globbing.

## 1.5.0 — 2026-11-20

- Added role-scoped **Member balances** (`/MemberBalances`) and **Member balance detail** (`/MemberBalances/Details/{id}`) screens for Admin and Moderator, surfacing active unpaid/partial bill counts, original billed totals, outstanding balances, oldest outstanding bill age, pending payment proofs, searchable member lists prioritized by highest balance and oldest bill, oldest-to-newest FIFO bill breakdown, complete payment/allocation audit history, and FIFO **Record cash payment** entry.
- Added consolidated receipt-proof payment submission on `/MyBills` (`POST /MyBills/SubmitConsolidatedPayment` and self-scoped `/MyBills/ConsolidatedProof/{id}`): Members upload a single protected transfer proof, existing AI settings extract the paid amount/reference/confidence via `IAiPaymentProofService` (`PaymentProofAiResult` `1.0` without changing `ReceiptAiResult` `2.0`), and the proof enters **Waiting for confirmation** with modal preview (`_ReceiptModal`), editable final amount, and live server-side FIFO allocation preview (`POST /MemberBalances/PreviewAllocation`).
- Implemented server-side deterministic C# FIFO settlement (`ISplitBillCalculator.CalculateFifoAllocation` with `decimal(18,2)` and `MidpointRounding.AwayFromZero`) from oldest to newest transaction; introduced `ParticipantPaymentStatus.Partial`, `TransactionParticipant.PaidAmount`, `ConsolidatedPaymentRequest`, and `ConsolidatedPaymentAllocation`, keeping zero artificial secondary pending requests on underpayment.
- Enforced atomic confirmation and safety protections: optimistic `RowVersion` write-lock claiming against double/concurrent confirmation, mandatory rejection reasons preserving bill balances, SHA-256 & AI-reference duplicate proof flagging/blocking, explicit overpayment cap handling (`OverpaymentHandling.CapToOutstanding`), AI confidence/unreadable/failed/manual-edit flags and audit fields, `[HttpPost]` + `[ValidateAntiForgeryToken]` on every mutation, Admin-global vs Moderator-uploader authorization scoping, protected `App_Data/payment-proofs` storage, additive SQLite upgrade guards with legacy `PaidAmount` backfill, Web Push/SharePoint/in-app notifications, full ID/EN resource parity, and 28 new automated tests (365/365 passing) plus isolated Playwright E2E verification.

## 1.4.0 — 2026-11-13

- Added Admin-only point-score corrections with a required reason and immutable before/after/actor/time history. A paginated account list and focused ID/EN form keep corrections separate from pickup settings.
- Replay now includes absolute manual checkpoints: corrected scores affect future Points priority, survive older-round removal and still reset normally when selected. Existing pickup counts, collectors and bill amounts remain unchanged.
- Added persisted-role checks, antiforgery, integer bounds, stale-form protection, unchanged-score no-ops and 19 isolated regression cases. No schema/config changes required.
## 1.3.2 — 2026-11-13

- Fixed receipt editing clearing saved participants, split methods and shared-item allocation groups. Existing receipt line IDs survive edits/reordering; removed lines are omitted and new lines/changed quantities remain subject to full server-side split validation.
- Preserved the pickup winner, draw time and effective Points contribution through Review; final Step 3 save reconciles once without double-counting. Explicitly turning pickup off still reverses its contribution.
- Preserved the submitted pickup toggle after validation failures; rejected foreign/duplicate receipt item IDs. Intermediate edits remain Draft and cannot be paid or included as finalized member/report obligations until Step 3 is saved.
- Added 15 isolated regression cases spanning all pickup strategies, both split methods, guests/shared bundles, ownership, payment locks and edit corrections.
## 1.3.1 — 2026-11-02

- Added the signed-in user's own current penalty-points card to every dashboard perspective, including zero balances and retained balances while another pickup method is active. The ID/EN note clarifies that points apply only to Points System pickup mode and are not bill charges. Existing report/detail point displays remain.

## 1.3.0 — 2026-11-02

- Added personal profile settings, read-only identity/role information, account-wide ID/EN language and Teams/browser delivery preferences while retaining in-app history.
- Added sign-out-everywhere with immediate cookie stamp validation and device-subscription revocation. Current local password or fresh bound Microsoft proof is required.
- Added local-password creation for passwordless linked accounts after fresh Microsoft reauthentication, with single-use, owner/browser/purpose/config-bound requests and audit events. Existing Microsoft linking and local recovery remain.
- Added additive schema upgrades, localized responsive settings, account/Entra setup documentation and security regression tests.

## 1.2.1 — 2026-11-02

- Aligned navigation format with SplitBill Pro: grouped desktop links, consistent outline SVG icons, pinned profile/settings/logout and independent sidebar scrolling.
- Replaced the scrolling mobile tab strip with role-scoped primary tabs and a grouped Menu disclosure. Includes active-route highlights, safe-area spacing, scrollable settings, keyboard/outside-click dismissal and a no-JavaScript fallback.

## 1.2.0 — 2026-11-02

- Added shared pagination across transactions, bills, notifications, approvals, users and reports, preserving filters and full Excel exports. Pickup statistics and histories are isolated by selection method.
- Added live receipt-total previews when Review discounts/charges change; calculations remain in the server-side C# calculator, with authorization and payment-lock checks.
- Added Points as a third food pickup method. Only eligible active registered participants enter the draw; highest points take priority and ties are random. The selected person resets to zero and the other eligible participants gain one point. Absent accounts, guests and other methods do not change the score.
- Added paginated before/after point history to pickup settings, transaction/member details and scoped reports, plus a typed Points History Excel sheet. Current scores are explicitly labeled as all-history balances.
- Repeated saves are idempotent. Participant changes, rerolls, pickup removal, review and deletion reconcile contributions without redrawing other saved winners. Existing databases upgrade additively, with existing method values and histories preserved.

## 2026-09-17

- Added Microsoft Integration with one encrypted shared Microsoft Entra credential source and independent Sign-in/SSO and SharePoint controls.
- Added verified linking for existing local users while preserving local login, user IDs, roles, bills, and old SharePoint routes.
- Added idempotent migration of existing protected SharePoint credentials without requiring secret re-entry; failures are recorded without exposing plaintext.
- Added setup documentation, localized labels, migration and protection regression tests, and included the Microsoft guide in release packages.
- Release gate: `build-release.ps1` completed successfully; artifact: `artifacts/_batch6-release/SplitBill-v1.0.0-Server-20260917-131929.zip`; 197 tests passed. Real-tenant HTTPS/browser SSO round trip remains unverified because no live tenant activation was available.

All notable public changes to SplitBill are documented here.

## Unreleased

### Added

- Dashboard perspective switch for Admin and Moderator: a compact segmented selector above the heading lets elevated roles toggle between their operational overview (`?view=operations`, default) and their own personal spending view (`?view=personal`). The personal view shows all non-Draft bills linked to the user's `ParticipantAccountLink`, including bills uploaded by others and bills predating any role promotion. Members always see the personal view with no selector. Switching is a bookmarkable `GET` request; no schema change, cookie, or role change is introduced.

- Account settings gear in desktop/mobile navigation, Microsoft connection status and password-confirmed disconnect; passwordless users must obtain a local password before unlinking.

- Unified Microsoft & SharePoint Integration Admin interface (`/admin/microsoft`) providing a consolidated 2-tab layout (`tab=sso` and `tab=sharepoint`), copyable callback URL helper, and live Outbox metrics.
- Microsoft OpenID Connect code flow with PKCE, standard token validation and no token persistence.
- Explicit, password-confirmed Microsoft account linking with browser-bound single-use confirmation; no email/username auto-linking.
- Optional default-off registration of new Microsoft users as Members, with email-prefix usernames and collision rejection; recovery username admin remains local-only.
- Visual `TempData["ErrorMessage"]` and `TempData["StatusMessage"]` alert banners on `Login.cshtml`.
- Explicit `Cache-Control` headers for static files in `Program.cs`: `no-cache, no-store, must-revalidate` for `push-service-worker.js` and `public, max-age=31536000, immutable` for fingerprinted assets (`?v=...`).

### Changed

- Upgraded PWA Service Worker (`push-service-worker.js`, cache version `splitbill-static-v3`) from Cache-First to Network-First with cache fallback for static stylesheets and scripts, eliminating stale CSS on deployed updates without requiring browser hard refresh.
- Consolidated navigation menus in both desktop sidebar and mobile bottom nav: removed duplicate SharePoint link, routing administrators through the unified **Microsoft Integration** page.
- Refined integration tab styling to a clean segmented pill control with signature SplitBill Lime (`var(--primary)` `#CDFF70`) active highlight and deep emerald (`#003A40`) typography.

### Fixed

- Resolved HTTP 500 startup crash caused by unconfigured OAuth client options via dynamic `MicrosoftOAuthNamedOptions`.
- Fixed sign-in callback redirect loop where users were returned to login unauthenticated due to missing token claims.
- Added automatic fallback in `AdminSharePointController` to reuse shared Microsoft credentials when no independent SharePoint secret is specified.
- Maintained backward compatibility for `/AdminSharePoint` with an automatic HTTP 302 redirect to `/admin/microsoft?tab=sharepoint`.
- Constrained desktop left sidebar to viewport height with an isolated vertical scroll container for navigation links, preventing long menus from clipping the user profile, password change link, logout button, and version.
- Added a short-height desktop fallback (`max-height: 520px`) enabling full-sidebar scroll when viewport height is too short for static headers and footers.
- Replaced diagonal arrow logout glyphs with a recognizable door-and-outward-arrow SVG across desktop and mobile shells with a minimum 44px hit target.
- Replaced diamond glyphs with an outline bell SVG for Notifications navigation with inverted active badge coloring and zero clipping.

### Documentation

- Updated `project_guide.md`, `design.md`, `README.md`, and `MICROSOFT_LOGIN_SETUP.md` with the unified 2-tab integration model, Service Worker Network-First caching, and 205-test release gate.

## 1.0.0 - 2026-09-15

First public release.

### Included

- Multi-image receipt upload with bounded server-side normalization.
- OpenAI and Azure OpenAI receipt extraction through Responses or Chat Completions.
- Equal and quantity-group item splitting, including shared portions and promo bundles.
- Admin, Moderator, and Member access scopes with first-Admin bootstrap.
- Member payment-proof submission and two-step approval with rejection reasons.
- Transparent per-person item, discount, fee, percentage, and rounding breakdowns.
- Role-aware dashboards, detailed reports, and four-sheet Excel exports.
- Weighted Random and deterministic Round Robin food-pickup rotation.
- Optional per-transaction pickup with surprise-only winner reveal and preserved history.
- Privacy-scoped All, Selected, Individual, and Member long-JPEG sharing with guest-link management.
- Optional SharePoint List outbox integration for Power Automate and Teams messages.
- Responsive Indonesian and English UI, installable PWA shell, private media viewers, backup, restore, and IIS update tooling.

### Security and distribution

- Runtime databases, receipts, payment proofs, backups, and Data Protection keys are excluded from source control and release packages.
- AI and Microsoft Entra secrets are encrypted at rest and entered only through Admin settings.
- Fresh installations contain no predefined user accounts or default passwords.
