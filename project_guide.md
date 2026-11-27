# SplitBill Project Guide

## 1. Product purpose

SplitBill is a small internal web application for turning receipt photos into trackable split bills. Admin and Moderator users can upload a receipt, review AI-extracted items, assign the bill to participants, and mark each participant as paid. Admin can view and manage every transaction, while a Moderator can only view and manage transactions they uploaded. Admin also manages the unified Microsoft Integration surface and SplitBill user accounts from the Admin section.

Microsoft Integration has one shared encrypted Entra credential record. The **Sign-in / SSO** and **SharePoint** tabs have independent feature switches; local login and existing SharePoint routes remain available. SSO accepts only a verified Microsoft identity already linked to an existing local `ApplicationUser`, preserving the local UserId, bill history, and role. Optional auto-registration (off by default) creates passwordless Members from validated tenant identities; username is the email prefix and collisions are rejected. Existing accounts require explicit password-confirmed linking; roles never come from Entra groups. Username admin remains local-only. The self-link flow is short-lived, single-use, bound to the local security stamp/browser and credential revision, and does not store Microsoft passwords or plaintext tokens.

Existing protected SharePoint credentials are migrated once at startup: the legacy purpose decrypts the value, then the dedicated Microsoft Integration purpose re-encrypts it. The secret is never sent to the browser. A failed migration records a safe error and leaves the legacy connection usable, so administrators can remediate without data loss.

The application intentionally excludes QRIS, bank transfers, reminders, multi-currency settlement, and automatic payment verification. It supports read-only guest links and currency-specific payment obligations with reporting conversions; it does not perform currency exchange or settlement.

## 2. Main user flow

```text
Admin or Moderator login
  -> upload 1-5 ordered raster receipt photos (maximum 10 MB each, 30 MB combined)
  -> application decodes, auto-orients, strips metadata, and stores a protected canonical JPEG
  -> configured AI provider extracts structured receipt JSON
  -> user reviews and edits merchant, date, items, and totals
  -> user enters participant names
  -> choose equal split or assign each item to one or more participants
  -> ASP.NET calculates final amounts and proportional tax/service adjustments
  -> participant list starts as Unpaid
  -> uploader optionally turns on per-transaction pickup; server selects one pickup person from eligible registered participants using Weighted Random, Round Robin, or Points after save
  -> user marks individual participants Paid
  -> transaction status automatically becomes Unpaid, Partial, or Paid
  -> Admin/Moderator view the report permitted by their role
```

AI never decides the final monetary split. It converts all ordered images for one receipt into one structured result. The prompt treats the images as pages or sections of the same receipt and tells the model not to duplicate overlapping lines. The deterministic C# calculator owns totals, allocation, and rounding.

If AI fails and the Draft still has a zero grand total, Review and Details show **Proses ulang dengan AI**. The protected POST action is available to Admin or the owning Moderator, reuses every stored image that still exists, creates a new processing log, and preserves manual data on failure.

Receipt review is intentionally forgiving. Merchant, date, quantity, unit price, subtotal, discount, tax, and service may be left blank. The server removes empty rows, defaults a missing quantity to `1`, derives item totals and receipt totals when possible, and creates a single `Total tagihan` item when only Grand Total is known. Step 2 is blocked only when no positive total can be determined, a monetary value is negative, or an entered number cannot be parsed; every remaining error is shown in the form summary.

Receipt item quantity is a positive whole number in the AI contract, Review form, and Split allocation-group editor (`step="1"`). Monetary inputs remain decimal-capable (`step="0.01"`) because receipt prices and adjustments may legitimately include fractional values. `InvariantFormValueProviderFactory` parses standards-based HTML numbers with invariant culture, while display formatting remains `id-ID`; this prevents a value such as `10000.50` from being misread as `1000050`.

Every additional fee or discount is a dynamic charge row with a custom printed label, positive IDR amount, and add/subtract operation. Examples include PB1, PPN, service charge, packaging, delivery, and vouchers. Users can add, edit, or remove rows in Review. Percentage labels are calculated for display as `amount / subtotal * 100`, shown underneath each label, and never used to change the amount. If only a printed percentage is visible with no nominal, AI omits that charge and requests manual review.

Step 2 previews Grand Total automatically after changes to charge amounts, add/subtract operations, charge rows, or subtotal. A debounced, antiforgery-protected POST to `/Transactions/ReviewTotalPreview` uses `ISplitBillCalculator.CalculateReceiptTotal` for decimal calculation (subtotal plus charges minus discounts, rounded to two decimals and clamped at zero); JavaScript displays the returned total and percentage hints. The endpoint applies the same Admin/owning-Moderator scope and payment-edit lock and never saves data. Initial AI totals are preserved until an edit. Typing Grand Total switches to manual mode until another subtotal/charge edit. Final Review submission recalculates automatic totals server-side even if a preview is still pending or the request failed; ordinary validation still applies.

List pages use shared server-rendered pagination: Transactions, My Bills, Notifications, Approvals, Manage users, Reports (transactions and pickup people independently), and the Admin pickup audit. Pages default to 10 rows, with 25/50/100 options, bounded page numbers, deterministic tie-breaking, localized accessible navigation, and query-filter preservation. Materialization and paging remain in memory after authorization/filtering to retain SQLite-compatible DateTimeOffset sorting. Pagers are integrated into the corresponding table card footer, with range, row-count selector and a bounded five-slot page window. Desktop uses a single row when space permits; mobile uses two rows with 44px buttons and disabled boundary arrows. Changing row count submits automatically and resets only that list to page 1 (a no-JavaScript submit fallback remains). Reports also provide a lower-card method switch that preserves payment filters and resets only pickup pagination. Totals are calculated over the full scoped result before paging; Excel always exports every filtered row. Reports use independent `page`/`pageSize` and `pickupPage`/`pickupPageSize` parameters, and pickup audit uses `historyPage`/`historyPageSize`. The full eligibility checkbox editor and detail-page participant breakdowns remain intact so saving cannot silently remove off-page selections.

## 3. Installation, users, and authorization

The application creates its SQLite database and roles on first startup. Fresh installations intentionally create **no user accounts**. The first administrator is created once at `/setup`: run `dotnet Splitbill.dll --print-bootstrap-code` from the publish directory, enter the printed one-time code, and choose the Admin username/password. The verifier is hashed and the printable copy is Data Protection protected; after setup it is cleared, the Admin is signed in, and the app opens the dashboard. Existing installations that already contain users are automatically marked setup-complete and keep every account and password unchanged.

After the first Admin signs in, use **Manage users** to add Moderators and Members. The database never silently recreates the old development roster.

Legacy accounts in an upgraded database remain valid and can be managed normally. SplitBill does not ship default usernames or passwords. Passwords are hashed by ASP.NET Core Identity, and Administrators create or maintain accounts through **Manage users**.

Authorization is enforced server-side. Hiding a navigation item is only a presentation detail. Transaction queries also apply ownership filtering, so a Moderator cannot retrieve another Moderator's transaction by changing an ID in the URL.

## 4. Technology

- ASP.NET Core 8 MVC and Razor Views
- ASP.NET Core Identity with cookie authentication
- Entity Framework Core 8
- SQLite for zero-configuration local installation
- `IHttpClientFactory` for OpenAI and Azure OpenAI calls
- ASP.NET Core Data Protection for AI, SharePoint, bootstrap, and Web Push secret encryption
- Magick.NET Q8 for bounded raster decoding and canonical image normalization
- Bootstrap 5 plus application CSS and vanilla JavaScript
- xUnit for unit tests

The application uses `Database.EnsureCreatedAsync()` for automatic first-run setup. `DatabaseSchemaUpdater` applies guarded, idempotent additive SQLite DDL for newer receipt, payment, notification, installation, SharePoint, Web Push, and pickup-rotation entities/columns so existing installations upgrade without recreating their database. Legacy image and tax/service/discount values are projected through compatibility fallbacks when an old transaction is opened. If schema evolution becomes frequent, switch to checked-in EF migrations and call `Database.MigrateAsync()` during deployment.

## 5. Repository structure

```text
Splitbill/
|-- Controllers/
|   |-- AccountController.cs          Login, logout, access denied, remote error rendering
|   |-- DashboardController.cs        Role-scoped overview
|   |-- MemberBalancesController.cs   Admin/Moderator member balance overview, FIFO confirmation, cash recording, protected proofs
|   |-- MyBillsController.cs          Linked Member bill view, single-bill claims, consolidated proof upload
|   |-- PaymentsController.cs         Single-transaction approvals and payment state helpers
|   |-- TransactionsController.cs     Upload through Paid workflow
|   |-- ReportsController.cs          Admin/global and Moderator/owned reports
|   |-- AdminSettingsController.cs    AI provider settings and connection test
|   |-- AdminMicrosoftController.cs   Unified Microsoft & SharePoint Integration (2-tab interface)
|   |-- AdminSharePointController.cs  SharePoint compatibility controller (redirects to /admin/microsoft?tab=sharepoint)
|   |-- MicrosoftSignInController.cs  Validated OIDC completion, stable identity login, optional Member registration
|   |-- MicrosoftAccountController.cs Verified profile self-linking
|   |-- AdminUsersController.cs       Admin user/account management
|   |-- AdminFoodPickupController.cs  Admin pickup eligibility and draw history
|   |-- AdminSystemController.cs      Backup download and restore staging
|   `-- SetupController.cs            One-time first-admin bootstrap
|-- Data/
|   |-- ApplicationDbContext.cs       EF mappings and DbSets
|   |-- DatabaseSeeder.cs             Roles and installation state
|   `-- DatabaseSchemaUpdater.cs      Additive SQLite schema guards
|-- Models/
|   |-- ApplicationUser.cs            Identity user extension with Microsoft link metadata
|   |-- DomainModels.cs               Database entities and enums (MicrosoftIntegration, MicrosoftLogin, SharePoint)
|   `-- AiReceiptModels.cs            Stable AI output contract
|-- Services/
|   |-- AiReceiptService.cs           Provider/endpoint adapter
|   |-- AiModelCatalogService.cs      Provider model discovery and response parser
|   |-- AiResponseParser.cs           Responses and Chat Completions parser
|   |-- ReceiptReviewNormalizer.cs   Flexible review defaults, charge summaries, and rate hints
|   |-- SplitBillCalculator.cs        Pure deterministic calculation including FIFO allocation
|   |-- MemberBalanceService.cs       Role-scoped member balances, FIFO confirmation, cash recording, duplicate/overpayment safety
|   |-- TransactionAccessService.cs   Admin/global and Moderator/owner management rule
|   |-- TransactionStatusService.cs   Draft/Unpaid/Partial/Paid calculation
|   |-- MicrosoftIntegrationService.cs Shared Microsoft Entra credentials and status resolution
|   |-- MicrosoftAccountService.cs Explicit linking, collision checks and Member provisioning
|   |-- MicrosoftOidcConfiguration.cs Validated OIDC code flow with PKCE and encrypted credentials
|   |-- MicrosoftSecretProtector.cs   DPAPI encryption for Microsoft client secrets
|   |-- MicrosoftLinkStateProtector.cs Tamper-evident state tokens for self-linking
|   |-- MicrosoftGraphIdentityService.cs Microsoft Graph profile verification
|   |-- SharePointGraphService.cs     Entra token and Graph site/list discovery
|   |-- SharePointTestStateProtector.cs Short-lived tested list state
|   |-- SharePointNotificationService.cs Localized outbox event creation
|   |-- SharePointNotificationProcessor.cs Durable Graph list delivery/retry
|   |-- FoodPickupRotationService.cs  Secure weighted pickup selection and audit
|   |-- TransactionShareExportService.cs  Safe localized long-JPEG projection
|   |-- AdminUserService.cs           Identity administration and audit rules
|   |-- UploadedImageProcessor.cs     Safe raster decode and canonical JPEG output
|   |-- InstallationSetupService.cs   One-time bootstrap verifier
|   `-- BackupService.cs              Consistent snapshot and restore package validation
|-- ViewModels/                        Form and page-specific models
|-- Views/                             Razor pages grouped by controller
|-- wwwroot/css/site.css               Responsive visual system
|-- wwwroot/js/site.js                 Upload, editor, assignment, settings UI
|-- wwwroot/js/pwa.js                  PWA registration and install prompt
|-- wwwroot/push-service-worker.js     Single root worker for push and offline shell
|-- wwwroot/manifest.webmanifest       PWA metadata
|-- App_Data/
|   |-- splitbill.db                   Auto-created local database (runtime)
|   `-- receipts/                      Protected receipt images (runtime)
|-- Tests/                             xUnit project
|-- Program.cs                         Dependency injection and middleware
|-- appsettings.json                   Connection string, logging, and allowed hosts only
|-- restore-splitbill.ps1              Elevated restore and rollback handoff
|-- Splitbill.csproj                   Authoritative semantic application version
|-- CHANGELOG.md                       Public release history
|-- design.md                          Canonical visual and interaction system
|-- documentation/
|   |-- README.md                      Documentation index
|   |-- SECURITY.md                    Security and disclosure policy
|   |-- guides/                        IIS and SharePoint operating guides
|   `-- screenshots/                   Sanitized README visual previews
`-- project_guide.md                  This document
```

## 6. Data model

```text
AspNetUsers (username, nullable email, normalized email, password/Identity metadata)

InstallationStates (singleton installation id, one-time bootstrap verifier and setup completion)

AiConfigurations

SharePointConfigurations (singleton destination, encrypted client secret, tested Site/List IDs)

SharePointNotificationOutbox (durable localized Graph/Teams delivery events)

WebPushConfigurations
|-- WebPushSubscriptions (encrypted browser capabilities per user/device)
`-- WebPushDeliveries (durable payment-submitted delivery rows)

AdminUserAuditLogs (sanitized Admin account-management history)

FoodPickupConfigurations (singleton rotation switch and selection strategy)
|-- FoodPickupEligibleUsers (current eligible registered accounts)
|-- FoodPickupAssignments (one current winner per transaction)
`-- FoodPickupDrawHistories (append-only draw audit snapshots)

BillTransaction (header)
|-- TransactionReceiptImage (ordered protected images)
|-- TransactionItem (receipt lines)
|   `-- ParticipantItemAllocation
|-- TransactionCharge (named nominal fee or discount)
|-- TransactionParticipant (amount per person, PaidAmount, ParticipantPaymentStatus including Partial)
|   |-- ParticipantItemAllocation
|   |-- ParticipantAccountLink
|   |-- PaymentApproval (proof image and approve/reject decision)
|   |-- ConsolidatedPaymentAllocation (FIFO link to consolidated transfer or cash request)
|   `-- PaymentHistory
|-- ConsolidatedPaymentRequest (consolidated transfer proof or recorded cash request, AI extraction/audit, RowVersion lock)
|   `-- ConsolidatedPaymentAllocation
|-- UserNotification
`-- ReceiptProcessingLog
```

`ApplicationUser` inherits the standard `Email` and `NormalizedEmail` fields from ASP.NET Identity, so user email is stored directly in `AspNetUsers` without a duplicate custom column. Email remains nullable for compatibility with existing seeded accounts. Startup checks both columns and the normalized-email index idempotently, allowing older installations to upgrade without recreating the user table.

- **Configuration:** The singleton `MicrosoftIntegrationConfiguration` stores tenant/client identifiers and the DPAPI-protected shared client secret, with credential revision and migration/reset metadata. `MicrosoftLoginConfiguration` stores the SSO switch, default-off `AllowAutoRegistration` flag, health/origin metadata, and audit timestamps; the credential secret is never duplicated there. `SharePointConfiguration.UseSharedMicrosoftCredentials` selects the shared source per existing destination; false preserves independent legacy SharePoint credentials. Secrets are never returned to views, stored in `appsettings.json`, or logged.
- **Identity:** `ApplicationUser` stores verified Microsoft tenant/object mapping and link metadata. `MicrosoftAccountLinkIntent` is short-lived, single-use, server-side state bound to UserId, security stamp, browser binding, and credential revision. Existing users must link explicitly; optional JIT registration is available only when an Admin enables it and creates passwordless Member accounts from validated tenant identities. Email-only linking, group role mapping, and implicit identity moves are never allowed.
- **Migration:** Startup invokes an idempotent migration that reads the existing SharePoint ciphertext with its original purpose, writes a new Microsoft ciphertext with its dedicated purpose, and opts the legacy SharePoint singleton into shared credentials only after success. Failure is safe and leaves the old path available. `BackupService.ResetMachineSecretsAsync` clears machine-bound protected values without altering live files unless explicitly invoked.
configuration fingerprint; Save rejects stale or forged list selections. `AdminUserAuditLog` records only the Admin actor, target user, action, non-secret changed-field summary, and UTC timestamp.

`SharePointNotificationOutbox` is the durable boundary between payment actions and Power Automate. When SharePoint integration is enabled, saving a split creates one `BillAssigned` event for each registered participant with an email; submitting **I've paid** creates `PaymentApprovalRequested` for the transaction uploader; rejecting that request creates `PaymentRejected` for the linked member and includes the rejection reason; each actual pickup winner change creates one stable `FoodPickupSelected` event for the selected account. Guests and accounts without email are skipped. The business change and outbox row are committed together, while `SharePointNotificationDispatcher` publishes the row independently every 15 seconds and retries transient failures with exponential backoff up to eight attempts. This prevents Microsoft 365 availability from breaking receipt, split, payment, or pickup operations.

`TransactionShareExportService` is the privacy boundary for sharing. It consumes calculator-owned values and returns localized display strings only; no account IDs, emails, usernames, file paths, receipt photos, payment proofs, secrets, rejection notes, or raw money values reach the browser. The exact uploader or an Admin can request the full transaction projection, while a linked Member can request only their own projection. Its `Shared with` label is emitted only for an item share below one unit, naming other fractional owners of that item; whole-unit shares have no sharing label. The local Canvas renderer creates one measured 1000px-wide JPEG whose height grows for every participant and falls back to download when native file sharing is unavailable.

`FoodPickupRotationService` owns the optional pickup feature. Admin enables the rotation, chooses **Weighted Random**, **Round Robin**, or **Points** (see the Points pickup method section), and checks eligible registered accounts at `/AdminFoodPickup`. On a successful Step 3 save, candidates are the intersection of that set and the transaction's active registered participants; guests and absent eligible accounts never enter the selection. Weighted Random uses `1 / (1 + current pickup count)` weights with a cryptographically secure random source. Round Robin deterministically chooses a candidate who has never picked up, then the candidate whose current completed pickup assignment is oldest; stable display-name/user-ID ordering resolves an exact tie. An absent account is skipped without receiving an assignment, and a selected account moves to the back because its `SelectedAt` becomes newest. Existing transaction winners remain stable when Admin changes the configured strategy. Selection weights, last-pickup dates, counts, participation ratios, and displayed audit history are isolated by strategy. Switching to an unused strategy shows zero counts and no history; switching back resumes the original strategy without deleting data. Existing Strategy columns classify legacy rows as already recorded; no schema migration or history reset is needed. Assignment-based counts describe current saved winners (rerolls replace a transaction winner), while the immutable audit retains all draw attempts under their recorded strategy. Assignments and immutable history store the strategy used; Weighted Random stores its normalized probability while Round Robin stores a deterministic `1.0` result. Editing keeps a winner when possible, automatically selects again once when the winner is removed, and records every change in `FoodPickupDrawHistories`. Only Admin can reroll a saved transaction and must provide a bounded reason. Reports and Excel show date/status/uploader-filtered participation/pickup ratios for the selected pickup method (defaulting to the configured active method). The method selector only changes pickup statistics, not payment totals or the transaction list. Both surfaces share ReportPickupSummary, and Excel records the selected method plus each payment row's actual pickup method; these descriptive metrics are separate from the global selection history used by future choices.

The Graph writer deliberately targets the existing Power Automate list contract: `Title`, `Email`, `Description`, and `IsProcessed`. New rows always start with `IsProcessed = false`. Power Automate sends `Description` to `Email`, then updates the same row to processed only after Teams succeeds. Notification title, body, field labels, and currency formatting use the ID/EN culture active in the web request that created the event. Bodies HTML-encode every dynamic value and convert line breaks to explicit `<br>` tags because the Teams connector collapses plain single newlines. Each new message also appends one encoded clickable anchor in `Description`: bill assignments and rejections target `/MyBills/Details/{participantId}`, while payment requests target `/Payments/Approvals`. `BillTransaction.NotificationBaseUrl` captures the uploader's safe scheme/host/port/path base when Step 3 is saved, so later member events keep using an address the uploader selected. This keeps merchant, transaction, amount, actor, rejection reason, and the action link distinct without allowing receipt/user text to inject markup. The app stores richer event, transaction, participant, amount, recipient, actor, retry, and diagnostic metadata locally, so the SharePoint list can remain minimal.

### BillTransaction

The header stores the transaction number, merchant, receipt date, upload timestamp, uploader, subtotal, discount, tax, service, grand total, protected receipt filename, AI confidence/warnings, split method, aggregate status, the additive `RequiresFoodPickup` choice (false by default), and the safe notification base URL captured at split save time.

`TransactionReceiptImages` stores each protected filename, MIME type, and order. `BillTransaction.ReceiptImagePath` remains the first-image compatibility field so transactions created before multi-image support continue to render. Existing SQLite installations receive the detail table through idempotent startup DDL.

`TransactionCharges` stores the editable printed label, nominal amount, add/subtract operation, and display order. Header discount/tax/service fields remain aggregate compatibility values; arbitrary added fees are included in the service/other summary, while labels containing tax/pajak/PPN/PB1 contribute to the tax summary. The printed Grand Total remains the final split amount.

### TransactionParticipant and PaymentHistory

The participant stores the calculated amount and current payment state. Every transition to Paid creates a separate history row containing the old state, new state, actor, and timestamp. Reports use participant amounts to calculate paid and outstanding totals.

### Money and dates

Monetary values use `decimal(18,2)`, never floating-point types. UI formatting follows Indonesian culture. Receipt dates use `DateOnly`; audit timestamps use `DateTimeOffset` and are stored in UTC, then shown in local server time.

## 7. AI integration

Admin chooses one active provider and one API mode:

- OpenAI + `/responses`
- OpenAI + `/chat/completions`
- Azure OpenAI + `/responses`
- Azure OpenAI + `/chat/completions`

OpenAI and Azure OpenAI credentials are managed only through the Admin AI Settings page. The API key field is shared by the selected provider, is never rendered back to the browser, and may be left blank when keeping the stored key for the same provider. Switching provider requires its key. The server encrypts the key with ASP.NET Core Data Protection before storing it in `AiConfigurations.ProtectedApiKey`, and decrypts it only while constructing the provider request. The persistent key ring lives under protected runtime storage at `App_Data/data-protection-keys`, uses the stable application name `SplitBill`, and is protected with machine-scope Windows DPAPI so IIS worker restarts do not invalidate saved credentials. Neither provider reads an API key from `appsettings.json` or environment configuration during normal operation.

The September 2026 rollout includes a one-time compatibility migration: when an existing OpenAI deployment still has `OpenAI:ApiKey` in its live configuration and its active database row has no encrypted key, startup encrypts that value into the database. Deployment then removes the legacy file setting. New installations never require that setting.

The Model field is a provider-backed dropdown. `AdminSettings/Models` runs server-side and calls OpenAI `GET /v1/models` or Azure OpenAI `GET /openai/v1/models` / `GET /openai/models?api-version=...`. Provider credentials never appear in the returned browser payload. Azure still requires its deployment name because inference calls target the deployed resource name rather than the base model ID.

The AI must return this stable application contract:

```json
{
  "schemaVersion": "2.0",
  "merchantName": "Solaria",
  "transactionDate": "2026-09-03",
  "currency": "IDR",
  "items": [
    {
      "lineNumber": 1,
      "name": "Nasi Goreng",
      "quantity": 2,
      "unitPrice": 35000,
      "totalPrice": 70000,
      "confidence": 0.98
    }
  ],
  "subtotal": 70000,
  "charges": [
    { "label": "PB1", "amount": 7000, "operation": "add" },
    { "label": "Service charge", "amount": 3500, "operation": "add" }
  ],
  "grandTotal": 80500,
  "confidence": 0.96,
  "needsReview": false,
  "warnings": []
}
```

`AiReceiptService` builds provider-specific requests and converts connection failures into `AiServiceException`. `AiResponseParser` hides response-envelope differences from the rest of the application. A failed AI call is logged, and the receipt remains available for manual review rather than being lost.

When adding another provider, implement the transport and keep returning `ReceiptAiResult`. Controllers and views should not contain provider-specific branching.

## 8. Split rules

### Equal split

Grand total is divided among all unique, non-empty participant names. Whole-IDR amounts are used. Any rounding remainder is assigned to the final participant so that the sum always equals the transaction grand total.

### Item split

Every item must have at least one participant. Shared items are divided evenly among selected participants. The difference between the item total and grand total represents discounts, tax, service, and receipt adjustments; it is distributed proportionally to each participant's item amount. The final participant receives any rounding remainder.

### Member bill transparency

`ISplitBillCalculator.BuildParticipantBreakdowns` derives the member view from the persisted item allocations, receipt charges, and final `TransactionParticipant.Amount`. It returns typed item lines (quantity/share, full receipt line amount, member amount) and typed signed adjustment lines (original charge label and amount, member allocation, residual or rounding kind). Explicit charges plus any unitemized Grand Total difference are allocated across participants using stable item-base weights; deterministic rounding and a reconciliation line make every member equation exact without rewriting stored participant amounts. `/MyBills` only shows two item previews, while `/MyBills/Details/{id}` owns the complete breakdown and private receipt gallery.

`/Transactions/Details/{id}` reuses the same typed breakdowns for Admin and the owning Moderator. Each payment row has a native expandable order panel showing that participant's item quantity shares, item subtotal, allocated discounts/fees with effective receipt percentages, adjustment total, and final participant amount. The full receipt detail remains separate so operators can compare participant allocations against the original receipt without duplicating financial calculations in Razor or JavaScript.

Once any participant is Paid, the split can no longer be edited. This protects payment history from being detached from changed amounts.

Admin can permanently delete Draft or Unpaid transactions from the list or detail screen after confirmation; Moderator deletion remains limited to their own Draft. The POST action rechecks role, ownership, status, and payment/audit activity inside the database transaction, then removes the complete relational graph and protected receipt/proof files. Partial and Paid transactions remain protected.

## 9. Receipt storage and security

Receipt photos can contain sensitive information. They are stored under `App_Data/receipts`, outside the public web root. Admin/Moderator transaction screens load an ordered image through `Transactions/ReceiptImage/{id}?index=0`. A linked Member details page uses the separate `MyBills/ReceiptImage/{participantId}?index=0` route; it checks the participant account link before resolving the stored filename, applies the ordered multi-image/legacy fallback, allowlists the image content type, and emits `nosniff` with range support. Neither route accepts a browser-supplied filename or exposes receipt files from `wwwroot`.

Uploads accept one to five common raster images, 10 MB per image, and 30 MB combined. The shared Magick.NET processor bounds decoded dimensions (12,000px per side / 40MP), ignores the browser MIME/extension, auto-orients EXIF, strips metadata, flattens transparency to white, and emits a static JPEG with a GUID filename. The shipped Windows native build was verified for JPEG/JFIF, PNG, WebP, GIF, BMP, and TIFF; HEIC/HEIF and AVIF use the same decoder boundary when an optional ImageMagick delegate is installed, otherwise they receive a clear unsupported-format error. Animated/multi-page input uses its first frame/page; SVG/SVGZ, PDF/PS/EPS, PSD/XCF, RAW, icon/cursor, and unknown formats are rejected. Generated filenames never reuse a client-provided path. The endpoint takes only `Path.GetFileName()` from stored data before resolving the physical path.

The single root `push-service-worker.js` (cache version `splitbill-static-v3`) provides both Web Push handling and an installable PWA offline shell. Static assets (`/css/site.css`, `/js/site.js`, `/js/pwa.js`, `/manifest.webmanifest`, `/favicon.ico`, `/offline.html`) use a **Network-First** strategy with cache fallback: when online, the browser always requests the fresh asset from the server and updates the local cache in the background; when offline, it transparently serves the cached asset. The worker calls `self.skipWaiting()` on install and cleans up legacy cache stores on activation (`clients.claim()`). In `Program.cs`, `UseStaticFiles` sets `Cache-Control: no-cache, no-store, must-revalidate` for `push-service-worker.js` so browsers detect worker updates immediately, while fingerprinted query strings (`?v=...`) receive `Cache-Control: public, max-age=31536000, immutable`. Authenticated HTML, APIs, receipt photos, and payment proofs always use the network and are never stored in browser Cache Storage. `manifest.webmanifest` and `pwa.js` provide install metadata and the browser install prompt without creating a second worker that could break Web Push.

Admin **System tools** creates a consistent SQLite `VACUUM INTO` snapshot and a ZIP manifest containing checksummed database, protected files, and the Data Protection key ring. Backup downloads are no-store and require the current Admin password. Restore upload only stages and validates a ZIP; `restore-splitbill.ps1` performs the elevated `app_offline.htm`/app-pool handoff, creates a rollback copy of `App_Data`, checks every manifest hash and same-install `InstallationId`, and supports `-Migration`, which deliberately omits the old DPAPI key ring and runs the package's `--reset-machine-secrets` against the target data to disable and clear AI, SharePoint, and Web Push machine-bound material for re-entry on the new server.

Forms that mutate state use antiforgery validation. Management operations allow Admin globally and re-check transaction ownership for Moderator on the server.

Admin SharePoint settings use `ISharePointGraphService` for Microsoft Entra client-credentials authentication, site resolution, and list discovery. The Admin supplies one HTTPS `*.sharepoint.com` Site URL; after Test Connection succeeds, the application resolves the Site ID and automatically populates a list dropdown from that site. The selected IDs and encrypted client secret are saved only after a short-lived protected test state confirms that the posted values and list came from the current Admin's latest successful test. Failed token requests expose only bounded diagnostic codes/messages; raw Entra/Graph bodies, secrets, and tokens are never logged or rendered. Once enabled, the durable notification dispatcher writes the configured list for bill assignment, payment approval request, rejection, and pickup-winner events. Use Application permissions with admin consent and `Sites.Selected` plus an explicit selected-site grant where possible; see [`SHAREPOINT_SETUP.md`](documentation/guides/SHAREPOINT_SETUP.md).

Manage Users uses ASP.NET Core Identity through `IAdminUserService`. Admin can create accounts, edit display name/email/role, reset passwords, and enable/disable login. Usernames remain immutable, normalized emails are unique at the service boundary, and every account has exactly one of the seeded `Admin`, `Moderator`, or `Member` roles. Accounts are never hard-deleted because transaction and payment history refer to their IDs. Admin cannot disable or demote the currently signed-in Admin, and the last enabled Admin cannot be removed. Disable and password reset update the security stamp so existing sessions expire under the configured Identity validation interval. `AdminUserAuditLogs` records sanitized account-management actions without passwords, tokens, secrets, or complete user payloads.

## 10. Screens and routes

| Route | Role | Purpose |
| --- | --- | --- |
| `/account/login` | Anonymous | Sign in |
| `/setup` | Anonymous, fresh installation only | One-time first Admin setup |
| `/Dashboard` | Authenticated | Admin/global or Moderator/owned operational analytics; Member personal monthly spending and recent bills. Admin and Moderator can switch between their operational view and their personal spending view via `?view=operations\|personal` (defaults to operational). Members always see the personal dashboard regardless of the query string. |
| `/Transactions` | Admin, Moderator | Role-scoped transaction list |
| `/Transactions/Upload` | Admin, Moderator | Upload receipt |
| `/Transactions/Review/{id}` | Admin or owning Moderator | Correct AI result |
| `POST /Transactions/ReviewTotalPreview` | Admin or owning Moderator | Read-only automatic total and charge-percentage preview; antiforgery required and payment edit lock enforced |
| `POST /Transactions/Reprocess/{id}` | Admin or owning Moderator | Retry AI for a zero-total Draft with stored photos |
| `/Transactions/Split/{id}` | Admin or owning Moderator | Define participants and split |
| `/Transactions/Details/{id}` | Admin or owning Moderator | Payment actions plus expandable per-participant item and adjustment breakdowns |
| `POST /Transactions/Delete/{id}` | Admin or owning Moderator | Admin deletes Draft/Unpaid; owning Moderator deletes Draft only, with relational/private-file cleanup |
| `/Reports` | Admin, Moderator, Member | Role-scoped report with optional date/status/uploader filters, pickup rotation statistics, and winner names; a Member sees only shared transactions containing their account, with every participant in those bills |
| `/Reports/Details/{id}` | Admin, Moderator, Member | Dedicated read-only report detail with people, menu, and payment status; Member access requires participation in that transaction |
| `/Reports/Export` | Admin, Moderator, Member | Date/filter-scoped Excel workbook with summary, payment details, typed-value Pivot per Person, and a populated Pickup Rotation sheet |
| `/MyBills` | Member | Bills assigned to the signed-in participant plus consolidated multi-bill proof upload and history |
| `POST /MyBills/SubmitConsolidatedPayment` | Authenticated Member + antiforgery | Upload one transfer proof for consolidated FIFO confirmation with AI amount extraction |
| `GET /MyBills/ConsolidatedProof/{id}` | Linked Member (self) | Authorized protected consolidated payment proof download |
| `/MyBills/Details/{id}` | Member | Transparent item/charge breakdown, private receipt gallery, and **I've paid** claim action |
| `GET /Transactions/ShareData/{id}` | Admin or exact uploader | Localized privacy-safe full-transaction sharing projection |
| `GET /MyBills/ShareData/{id}` | Linked Member | Localized privacy-safe own-bill sharing projection |
| `/MyBills/ReceiptImage/{participantId}?index=0` | Linked Member | Authorized ordered receipt image for that member's bill |
| `/MemberBalances` | Admin, Moderator | Waiting for confirmation FIFO queue and searchable member balance overview |
| `/MemberBalances/Details/{id}` | Admin, Moderator (scoped) | Oldest-to-newest outstanding bills, FIFO cash payment form, and complete payment/allocation history |
| `POST /MemberBalances/PreviewAllocation` | Admin, Moderator + antiforgery | Read-only C# FIFO allocation preview, AI-diff check, and overpayment detection |
| `POST /MemberBalances/Confirm` | Admin, Moderator + antiforgery | Atomically confirm consolidated proof request via FIFO with concurrency, duplicate, and overpayment guards |
| `POST /MemberBalances/Reject` | Admin, Moderator + antiforgery | Reject pending consolidated request with mandatory reason and no balance changes |
| `POST /MemberBalances/RecordCash` | Admin, Moderator + antiforgery | Record cash payment using the exact same FIFO allocation rules |
| `GET /MemberBalances/Proof/{id}` | Admin, Moderator (scoped) | Authorized protected consolidated proof image served from `App_Data/payment-proofs` |
| `/Payments/Approvals` | Admin, Moderator | Unified pending payment approvals queue: both Consolidated FIFO payment requests (with AI extraction and live FIFO allocation preview) and single-bill payment claims; Moderator is limited to owned transactions |
| `/Notifications` | Authenticated | Bill/payment notifications with read and read-all actions |
| `/account/change-password` | Authenticated | Change password with Identity validation |
| `/AdminSettings` | Admin | AI configuration |
| `/AdminSettings/Models` | Admin | Server-side provider model discovery |
| `/admin/microsoft` (`/AdminMicrosoft`) | Admin | Unified Microsoft & SharePoint Integration page with two tabs: `tab=sso` (Entra credentials, SSO toggle, callback URL with copy button, legacy migration) and `tab=sharepoint` (Site URL, live Graph test connection, dynamic list picker, destination status, outbox metrics) |
| `POST /admin/microsoft/save` | Admin | Save shared Entra credentials and SSO toggle |
| `POST /admin/microsoft/migrate-sharepoint` | Admin | Server-side DPAPI migration of legacy SharePoint credentials into shared Microsoft storage |
| `POST /account/microsoft-signin/start` | Anonymous + antiforgery | Begin Microsoft OIDC sign-in over HTTPS; legacy GET /account/microsoft returns to login |
| `GET /account/microsoft/oauth-callback` | OIDC middleware | Complete the code flow with PKCE and validate signature, issuer, audience, expiry, nonce, correlation and state. A top-level GET carries existing Lax cookies for account linking and verification. The application callback at /account/microsoft-signin/callback completes the flow. |
| `GET /account/settings` and `/account/settings/confirm` | Authenticated | Account security settings and pending identity confirmation |
| `POST /account/settings/connect`, `/confirm`, `/cancel`, `/disconnect` | Authenticated + antiforgery | Password-confirmed link initiation, single-use confirmation, cancellation and local-password-protected unlink |
| `/AdminSharePoint` | Admin | Backward compatibility route: issues HTTP 302 redirect to `/admin/microsoft?tab=sharepoint` |
| `POST /AdminSharePoint/TestConnection` | Admin | Resolve the site through Microsoft Graph and return selectable lists (uses shared credentials fallback) |
| `POST /AdminSharePoint/Save` | Admin | Persist the tested Site/List IDs and notification destination |
| `/AdminFoodPickup` | Admin | Enable rotation, select eligible accounts, view current pickup/participation counts, and review draw history |
| `POST /AdminFoodPickup/Save` | Admin | Replace the eligible account set and rotation switch through one antiforgery-protected request |
| `/AdminUsers` | Admin | Search/filter Identity users and view role, email, and access state |
| `/AdminUsers/Create` | Admin | Create an internal account with one application role |
| `/AdminUsers/Edit/{id}` | Admin | Edit display name/email/role and reset a password |
| `POST /AdminUsers/Enable|Disable/{id}` | Admin | Enable or disable login and revoke the existing security stamp |
| `/AdminSystem` | Admin | Download a verified backup or stage a restore package |

The UI has a grouped SVG desktop sidebar and a responsive mobile shell, following the same navigation format as SplitBill Pro while retaining SplitBill colors and single-install roles. Desktop groups Operations, Personal and Admin-only Administration; the nav scrolls independently while display name, @username, role, account settings, logout and version stay pinned. Mobile shows five equal-width tabs for Admin/Moderator (Dashboard, Upload, Transactions, My bills, Menu) or four for Member (Dashboard, My bills, Report, Menu), without horizontal tab scrolling. The native Menu disclosure contains every role-appropriate secondary/admin destination, marks the current route, supports keyboard/outside-click dismissal, includes safe-area spacing and remains usable without JavaScript. Authorization remains enforced in controllers.

Dashboard analytics are calculated on the server. Admin sees all permitted transactions and Moderator sees only transactions they uploaded. Their shared operational dashboard shows six-month non-draft bill value, the five largest outstanding participant balances, the oldest outstanding transaction, the most frequent merchants, and average full-settlement duration, plus the existing totals and recent activity. A pure Member receives a separate personal dashboard derived only from `ParticipantAccountLink` rows for the signed-in account: current and previous month totals, lifetime paid/outstanding amounts, a six-month paid/outstanding history, and direct links to that Member's recent bill details. Drafts never contribute to analytics; awaiting confirmation remains outstanding until an authorized approver confirms it.

Admin and Moderator users can switch to a **personal spending view** (`?view=personal`) via the segmented selector above the dashboard heading, which shows all non-Draft bills linked to their `ParticipantAccountLink` — including bills uploaded by other users, and bills from before any role change. The selector has two options: Admin sees "Semua transaksi / All transactions" and "Pengeluaran saya / My spending"; Moderator sees "Transaksi saya kelola / Transactions I manage" and "Pengeluaran saya / My spending". Switching is a bookmarkable `GET` request; no database field, cookie, or role change is introduced. The two perspectives are never mixed into one total. Currency rate and trend cards are shown only in the operational view.

## 11. Local setup

Requirements: .NET 8 SDK.

```powershell
dotnet restore
dotnet run
```

Open the HTTPS or HTTP URL printed by ASP.NET. The database, receipt directory, payment-proof directory, and Data Protection key ring are created automatically. On a fresh install run `dotnet Splitbill.dll --print-bootstrap-code` once from the publish directory, open `/setup`, and create the first Admin. Existing databases with users skip this flow.

After startup, log in as Admin and enter the provider API key, model/mode, and any Azure endpoint/deployment fields on AI Settings. Use **Simpan & test** to validate the saved connection. The key is encrypted in the database and is not written to application configuration files.

## 12. Testing

Run all tests from the repository root:

```powershell
dotnet test
```

Unit and integration-style tests cover exact equal-split totals, whole-quantity allocation groups, shared promo bundles, proportional adjustments, invalid allocations, aggregate payment states, approval/proof authorization, both AI response envelopes, multi-image request construction and limits, model discovery, receipt normalization, SharePoint/Web Push outboxes, Weighted Random and Round Robin pickup behavior, backup/restore validation, localization parity, and MVC authorization/form validation. Add tests to the pure service layer whenever a financial rule changes.

`DraftDeletionTests` also exercises the controller against an isolated in-memory SQLite database with foreign keys enabled and temporary receipt files. It verifies dependent-data cleanup, Admin/owner access, cross-owner rejection, non-Draft preservation, missing receipts, missing transactions, and the Step 3 account-picker query against SQLite's DateTimeOffset behavior. It never uses the live database.

Before releasing, also manually verify the first-Admin setup on a clean database, each role boundary, ownership isolation, an AI failure followed by manual entry, equal split, shared-item split, payment approval/rejection, report filters and Excel output, pickup selection/reroll, protected image viewers, and mobile layout.

## 12.1 IIS deployment

For a clean server package, run the release builder from the repository root:

```powershell
.\build-release.ps1
```

It runs the Release build and tests, publishes to a validated staging directory, excludes runtime data/secrets, generates `VERSION.txt` and a SHA-256 manifest, and creates a semantic-versioned timestamped ZIP under `artifacts/`. The `<Version>` in `Splitbill.csproj` is the single release-version source used by assembly metadata, the runtime **Update Center**, HTTP integration user agents, and package naming. Git release tags use the matching `vMAJOR.MINOR.PATCH` form. The ZIP contains `publish/`, setup/update/restore scripts, the root README/project guide/design system, and the `documentation/` directory. It never reads the current live database into the package.

For a direct local publish during development, use:

```powershell
dotnet publish Splitbill.csproj -c Release -o publish
```

IIS must point its website **Physical path** to the generated `publish` directory, not the source directory and not directly to `Splitbill.dll`. Publishing transforms `web.config`, which configures `AspNetCoreModuleV2` to start `Splitbill.dll` and raises IIS request filtering to 32 MiB so a valid 30 MB multi-image upload plus multipart overhead is accepted.

Required IIS setup:

1. Install the .NET 8 ASP.NET Core Hosting Bundle on the IIS server.
2. Create an application pool, for example `SplitBill`, with **.NET CLR Version: No Managed Code**.
3. Add a website with physical path `L:\Data Programming\GLM\Splitbill\publish` when deploying on the current machine.
4. Choose an unused HTTP port such as `8080`, or configure the intended host name and HTTPS certificate.
5. Grant the application-pool identity Modify permission only to `publish\App_Data` so SQLite and protected receipts can be created and updated.

Example permission command when the pool is named `SplitBill`:

```powershell
icacls "L:\Data Programming\GLM\Splitbill\publish\App_Data" /grant "IIS AppPool\SplitBill:(OI)(CI)M" /T
```

Open the site at its configured binding, for example `http://localhost:8080`. Startup creates the SQLite database and roles. On a fresh installation, print the one-time bootstrap code and create the first Admin at `/setup`; no office-user roster is seeded automatically.

To listen on localhost, LAN, and Tailscale together, run the setup script from Windows PowerShell as Administrator:

```powershell
.\setup-iis.ps1 -Port 8080 -BindAddress '*'
```

This sets the site's HTTP binding to `*:8080:` and allows inbound TCP 8080 on all local addresses and network profiles. Existing hostless bindings on that port are replaced by the wildcard; other ports and host-specific bindings are preserved. Use `http://localhost:8080` on this server, or the server's current LAN/Tailscale IPv4 address followed by `:8080` from reachable devices. LAN addresses can change with DHCP. Passing a specific `-BindAddress` retains the narrower setup option.

Example endpoints after IIS setup:

| Network | URL |
| --- | --- |
| This server | `http://localhost:8080` |
| Private overlay network | `http://100.64.0.10:8080` |
| LAN | `http://192.168.1.50:8080` |

Replace the example addresses with the server's current addresses. Devices accessing LAN or a private overlay network must have a route to that network; verify access from a separate device.

For either provider, enter the API key through the Admin AI Settings screen after IIS starts. Keep the IIS application-pool user profile enabled so ASP.NET Core Data Protection can persist the key ring required to decrypt saved keys.

Browser Push API and service workers require a secure context. `http://localhost:8080` is useful for local testing, but raw IP origins cannot enable production push notifications. The app keeps HTTP routes available for ordinary use; open a trusted HTTPS hostname when enabling browser notifications.

The preferred private route is Tailscale Serve in front of the existing loopback IIS binding. Run the following from the Tailscale user context that owns the existing Serve configuration:

```powershell
tailscale serve --bg http://127.0.0.1:8080
tailscale serve status
```

Use the HTTPS hostname shown by `tailscale serve status`, then sign in as the transaction-owning Moderator/Admin and enable notifications from **Notifications**. The app trusts forwarded HTTPS metadata only from the loopback proxy, so direct HTTP bindings keep their existing behavior. If Tailscale is already managed by another user/session, inspect its status there; do not stop, restart, or kill the existing Tailscale process just to configure this feature.

When a browser subscription is enabled, the endpoint and encryption keys are protected with the persistent DPAPI-backed Data Protection key ring. Preserve `publish\App_Data\data-protection-keys` and the SQLite database during updates or existing subscriptions cannot be decrypted.

To upgrade an existing IIS installation from a package root, run `.\update-iis.ps1 -SiteName SplitBill` in elevated PowerShell. The script backs up the destination, uses `app_offline.htm`, replaces only binaries/static assets, leaves `App_Data` and `appsettings.json` intact, reapplies permissions, and starts the SplitBill app pool. Tailscale is not changed by this script.

## 13. Extension rules for future coding

1. Update `CHANGELOG.md` for user-visible release changes.
2. Keep provider-specific request details inside `Services/AiReceiptService.cs`.
3. Keep financial math inside `ISplitBillCalculator`; do not calculate money in JavaScript or Razor.
4. Apply transaction ownership filters before loading protected data.
5. Never place receipt images or unencrypted secrets under `wwwroot`.
6. Preserve the `ReceiptAiResult` contract or version it explicitly.
7. Add or update tests whenever split, rounding, parsing, or payment-state behavior changes.
8. Update this guide when routes, roles, core entities, configuration, or flows change.

## 14. Natural next features

- **Implemented, but requires activation:** Microsoft Entra interactive SSO, verified account linking, and shared-credential SharePoint operation are implemented and covered by offline tests. Production activation still requires the existing App Registration's correct HTTPS redirect URI, secret validity, Graph permissions/admin consent, and a successful real browser callback round trip. A settings connection test alone is insufficient.
Useful follow-up work includes database-level paging for very large datasets, background AI processing, richer audit exports, scheduled payment reminders, formal EF migrations, broader browser/end-to-end tests, and optional observability/health dashboards. SharePoint/Teams delivery, browser push, analytics, PWA installation, backup/restore, and pickup rotation are already implemented.

The approved vNext scope is implemented in source: Member accounts and registered participant links, guest participants, quantity allocation groups, two-step payment approval with proof images, in-app and optional browser notifications, password changes, dedicated reports, role-specific analytics dashboards, SharePoint/Teams delivery, Food Pickup Rotation, PWA installation, Admin backup/restore tools, complete `id-ID`/`en-US` localization, and route-aware responsive navigation. Database upgrades are additive and run automatically at startup, so an existing SQLite installation keeps its transactions, receipts, proofs, settings, and protected Data Protection keys.

The desktop application shell pins the left brand, ID/EN language switcher, user account footer, and version block (`flex-shrink: 0`) while isolating navigation links inside a dedicated vertical scroll container (`.side-nav` with `flex: 1 1 0; min-height: 0; overflow-y: auto`). This guarantees that all 13 Admin navigation links remain fully accessible on common laptop screens (such as 1366×768 and 1280×720) without pushing the user profile, Change Password link, Logout action, or version out of view. An explicit short-height desktop fallback (`@media (min-width: 761px) and (max-height: 520px)`) enables full-sidebar scrolling so all controls remain reachable on very short screens without clipping. Navigation icons use a consistent outline bell SVG for Notifications across desktop and mobile, with inverted badge coloring when active, and logout controls across desktop and mobile share a recognizable door-and-outward-arrow SVG meeting a 44px hit target with localized accessible names.

Payment states are `Unpaid`, `AwaitingConfirmation`, and `Paid`. A linked Member submits a proof-backed claim from My Bills; the transaction owner or Admin confirms or rejects it with a visible reason. A Moderator/Admin can mark a participant Paid directly and can reopen Paid back to Unpaid. Each transition creates typed history and the appropriate notification. Excel exports contain Summary, Payment Details, Pivot per Person, and Pickup Rotation sheets; visible totals and pickup metrics are calculated on the server and written as typed cells, so the workbook remains populated without depending on Excel recalculation.

Member report transparency uses a two-stage authorization boundary. The database query first selects only transactions containing a `ParticipantAccountLink` for the signed-in Member. After that transaction boundary is established, the report, detail page, and Excel export project every participant in those shared transactions. This lets coworkers verify each person's menu, amount, and Paid/Awaiting/Unpaid state without exposing unrelated transactions, emails, receipt files, or payment-proof images.

The account picker used by Step 3 performs its SQLite-compatible lockout filtering in memory after loading the small user list; this avoids unsupported `DateTimeOffset` translation while preserving the same active-account behavior. Its hidden participant payload uses ASP.NET Web JSON conventions: camelCase output and case-insensitive input, matching the vanilla JavaScript editor and preserving selected chips after server validation. A successful password change refreshes the authentication cookie and responds with HTTP 303 to `/Dashboard`; the Dashboard controller then renders the operational or personal role-specific experience through a clean GET rather than retaining the password form POST. Notification and approval timestamps are sorted after SQLite materialization because its provider cannot translate `DateTimeOffset` ordering.

Reports open with blank date/status/uploader filters and therefore show every transaction the current role may access, including Draft, Unpaid, Partial, and Paid. Reset returns to that unbounded view. Supplying either date bound filters only that side; supplying both uses an inclusive range. Draft rows remain visible for operational completeness but have no participant payment rows until split is saved, so they do not contribute person-level payment totals. The same optional filters feed Excel, and an unbounded workbook is named `SplitBill_Report_all_all.xlsx`. The transaction-detail table appears before the filter-scoped Food Pickup Rotation statistics, which intentionally render as the final Report section.

## 16. Clean deployment package and Excel correction

The release-hardening work is implemented by `build-release.ps1` and documented in [`SERVER_SETUP.md`](documentation/guides/SERVER_SETUP.md). The generated ZIP is a fresh sanitized package without the current SQLite database, receipts, proofs, backups, logs, Data Protection keys, or credential data. A new server creates its own database and machine-bound key ring on first startup, then the first Admin enters provider credentials through the protected Admin pages.

The Excel `Pivot per Orang` / `Pivot by Person` implementation now writes typed, server-calculated values to Summary and Pivot cells and verifies them by reopening the workbook without calculation. This keeps the person totals visible in Protected View and in spreadsheet viewers that do not recalculate formulas. Older exports still need **Enable Editing** followed by `Ctrl+Alt+F9` as a one-time workaround.

## 17. Receipt, split, payment, and member-detail feedback

The feedback implementation is shipped. Receipt quantities are whole numbers in the Review and Split UI, each item has a visible Row/Baris caption, registered accounts are selected through cards, and Atur Pembagian uses allocation groups. Each group consumes a whole quantity and has either one owner or multiple equal-sharing participants, so a Qty `3` item can contain `Qty 2 → Mizan` plus `Qty 1 → Ragil + Agi`; a full Qty `1` B1G1 row can also be shared. Canonical group composition is stored in the additive nullable `AllocationPlanJson` field while calculated participant allocations remain the financial source. One person can participate across several item rows. My Bills and Report Details show each linked person's item name, quantity/share, and item amount, with an equal-split fallback. Eligible Draft/Unpaid transactions expose Edit until payment/audit activity exists. Admin can permanently delete Draft or Unpaid transactions with their relational graph and private files; Partial/Paid remain protected and Moderator deletion remains limited to their own Draft. Member payment claims require a private proof image retained per approval attempt; Admin and the owning Moderator can inspect it from Approvals/Transaction Details, while the linked member can inspect only their own attempts. Rejection requires a reason tied to the exact approval and displayed to the claimant, and notification cards use distinct accessible semantics per type. Pure Members now have a personal Dashboard plus My Bills, while Admin and Moderator share the role-scoped operational Dashboard.

## 18. Browser push notifications

Opt-in native browser notifications for `PaymentSubmitted` are implemented. After a linked Member submits **I've paid**, only the transaction-owning Moderator/Admin receives the push across active subscribed devices; the existing in-app notification remains authoritative. The implementation uses encrypted Web Push subscriptions, stable protected VAPID keys, a durable delivery outbox, safe Approval Queue deep links, explicit permission UI, logout/expiry controls, a same-device test action, and ID/EN support. A trusted HTTPS origin is required: `http://localhost` may be used for local development, while raw private-network HTTP IP URLs cannot register the production service worker. A private HTTPS reverse proxy can sit in front of the loopback IIS site.
## Guest access and multi-currency

The current application supports original-currency obligations with immutable reporting snapshots. `CurrencyConfiguration` stores the IDR reporting default, Frankfurter-compatible provider settings, up to four dashboard currency codes, and the selected primary dashboard rate; provider secrets use DPAPI/Data Protection. `CurrencyExchangeRate` keeps effective dates and retrieval metadata, while `BillTransaction` stores `CurrencyCode`, `ReportingCurrencyCode`, `ExchangeRateToReporting`, capture mode, source, and optional manual note. Legacy rows are additively backfilled to IDR identity rates. Analytics and Excel normalize only through saved snapshots; payment state remains in the original currency.

Guest participants remain name-only. `GuestAccessLink` stores a SHA-256 token hash plus DPAPI-protected ciphertext for authorized recopy. A participant-scoped token keeps backward compatibility: one active token opens both `/g/my-bill/{token}` (that guest's bill) and `/g/transaction/{token}` (the whole transaction). `GuestTransactionAccessLink` is a separate transaction-scoped token; it opens only `/g/transaction/{token}`, never `/g/my-bill/{token}`, and has an independent revoke/regenerate lifecycle. Both projections are GET-only and read-only. Receipt images are token-scoped and protected by the authorized controller. Guest pages intentionally omit account identifiers, payment proofs, approval notes, secrets, and management controls. The authenticated uploader/Admin manages links from the Share icon beside the transaction status in `/Transactions/Details/{id}`: the Link tamu tab contains the transaction link and guest-only participant links, and both the uploader and Admin get the JPG export tab, including when all participants are guests. Moderators remain limited to their own transactions; registered participants do not receive guest links. Copy/regenerate/revoke use antiforgery POSTs, and regeneration invalidates the previous token. Copy uses the Clipboard API when available, a legacy copy command on private HTTP origins, and a selected read-only URL field if automatic copying is blocked; a token enters the DOM only after an authorized copy request. Guest links use the validated request origin (localhost, LAN, or Tailscale) and never accept a browser-supplied host.

Configure currency under `/AdminCurrency`. Admin/Moderator dashboards retain the transaction-scoped trend section for up to six used foreign currencies. A separate current-rate section at the bottom is independent of transaction history and shows one Admin-selected primary pair as a wide card plus up to three selected secondary pairs. Admin changes that one-to-four selection inline on Dashboard through the protected `POST /Dashboard/SaveCurrencyDashboard`; Moderator sees the shared configuration read-only, and Member keeps the personal dashboard without this operational card. Missing selected pairs are fetched through `ICurrencyRateService`, while all chart points and percentage movement are projected in C#. Each chart uses up to seven distinct latest stored effective dates, not necessarily seven consecutive calendar days. Its headline rate is the newest stored value, and its change percentage compares that value with the preceding stored effective date. The complete scoped read-only rate list is available at `/Dashboard/RateHistory`; only Admin can test, refresh, or change provider settings. The endpoint contract, authentication modes, manual fallback, cache failure behavior, and deployment preservation rules are documented in `documentation/guides/CURRENCY_AND_GUEST_SETUP.md`. IIS updates must preserve `publish/App_Data` and live `appsettings.json`; Tailscale is not part of the deployment operation.

## Points pickup method (v1.2.0)

Admin may choose **Points / Sistem Poin** alongside Weighted Random and Round Robin at `/AdminFoodPickup`. Step 3 retains the existing optional pickup toggle. Only the transaction's active registered participants intersected with Admin eligibility are candidates; guests, absent and ineligible accounts do not gain points. All start at zero. The highest current points have priority; ties use the existing secure random source. On selection the winner resets to zero and every other eligible participant gains one. These are scheduling points, never financial penalties or bill adjustments. Existing winners remain stable across configuration changes, and Step 3 exposes no prospective winner/probability.

`IFoodPickupPointsService` replays `FoodPickupPointRounds` in effective-time order. Each transaction has exactly one effective contribution, with participant/name snapshots and its saved winner. Repeated saves with the same linked roster and winner are no-ops. Corrections replace that transaction's contribution at the correction time; rerolls exclude its old contribution when choosing again. Review preserves the contribution until Step 3 is confirmed. Disabling pickup on final save and deletion remove the contribution and replay remaining rounds, preserving every other saved winner. The existing locked-payment editing and Admin-only reasoned-reroll rules still apply. The caller commits the business change, contribution and audit in its existing database transaction. Enum values remain WeightedRandom=0, RoundRobin=1, Points=2.

`FoodPickupPointAudits` retains immutable before/after snapshots, event type, timestamp, actor, reason and transaction metadata; deleting an eligible transaction nulls the audit foreign key rather than erasing that record. From v1.4.0 an active Admin can set a corrected total score through the reasoned, antiforgery-protected AdjustPoints endpoint; immutable ManualAdjustment checkpoints share this existing audit ledger. See the Admin Points correction section below. Both new tables are created through guarded additive schema DDL. Existing strategies do not produce point contributions and switching methods preserves each history.

Settings, Transaction Details, My Bills Details, Report Details and the bottom of Reports render localized point audits, paginated independently using `pointHistoryPage` / `pointHistoryPageSize`. Reports apply the existing role/date/status/uploader transaction scope to audits. The Points summary's **Current points (all history)** is the global current score, while transaction counts and pickup ratios follow the report filters; a dated report does not pretend to show a historical score snapshot. Excel keeps its existing sheets and, for Points exports, adds a fifth **Points History / Riwayat Poin** sheet with typed before/after values and selection/reconciliation explanations. SharePoint pickup notifications use Points wording without draw probability.

## Personal account self-service (v1.3.0)

`/account/settings` contains owner-only profile, preferences, local password, session security and existing Microsoft connection cards. Display-name updates preserve UserId, username/email/roles and historical transaction participant names. Username/email/role edits remain Admin-only. PreferredCulture is nullable for legacy accounts; an authenticated account culture provider runs after cookie authentication and before authorization/MVC. The ID/EN toolbar persists the account language; other devices pick it up on their next request.

Default-on Teams/browser preference columns govern outbound channels while in-app notifications remain available. New SharePoint outbox rows carry RecipientUserId; legacy rows use recipient email when evaluating opt-out. Enqueue and dispatcher boundaries respect preferences, and disabling a channel cancels pending rows. Already sent/in-flight deliveries cannot be recalled. Browser delivery retains existing role/event eligibility, permission and HTTPS requirements.

`IAccountSelfService` owns profile/preferences persistence and five-minute single-use `AccountSecurityRequest` records for CreatePassword/RevokeSessions. Requests bind account, purpose, hash of browser secret/security stamp, link version and shared credential revision. Fresh Microsoft proof uses the existing OIDC scheme with prompt=login/max_age=0, the same linked tenant/object and recent auth_time; raw HTTP and recovery username admin cannot use this flow. No OAuth tokens/plaintext passwords are stored. Identity owns password validation/hash creation. Local-password users verify the old password to revoke sessions; passwordless users use a separate fresh Microsoft proof and final confirmation. Per-request stamp validation invalidates old cookies immediately, including other devices, and revocation disables subscriptions. Current session is signed out. All final mutations use POST + antiforgery, owner identity comes only from the authenticated principal, and non-secret self-service audit events are appended. Controller GETs for verified forms and protocol callback completion use no-store responses.

Routes: POST `/account/settings/profile`, `/preferences`, `/verify-microsoft`, `/create-password`, `/revoke-sessions`; GET `/account/settings/create-password?requestId=...` and `/confirm-sessions?requestId=...` require the matching verified owner/browser proof. Existing Microsoft connect/confirm/cancel/disconnect routes remain. See `documentation/guides/ACCOUNT_SETTINGS.md` and the updated Microsoft guide for setup and verification boundaries.

### Dashboard personal pickup-points card (v1.3.1)

Every dashboard shows My penalty points / Poin penalti saya directly below its heading: Member personal dashboard plus both operational and personal Admin/Moderator perspectives. It reads the signed-in account current replayed Points balance, defaults to zero and exposes no other account balance through this card. Historical contributions remain visible when the configured method is Round Robin/Weighted Random; the localized note says points apply only to Points System pickup mode and are not bill charges. This display does not reset points, change eligibility, disclose a future winner or alter financial summaries. Existing Report, My Bills/Transaction detail histories and Admin rotation settings remain. No schema/config change.

### Receipt edit preservation (v1.3.2)

Edit -> Review -> Continue to split retains existing participant IDs/account links, split method, canonical allocation groups, RequiresFoodPickup and the saved pickup assignment/Points contribution. Review posts each owned receipt line ID, rejects foreign/duplicate IDs, and updates retained rows in place; JavaScript reindexes the hidden IDs after row deletion/reordering. Deleted lines are omitted from the Step 3 assignment payload, while new lines and changed quantities require valid complete assignments. Review never removes the pickup assignment or Points round merely because receipt values changed. Final Step 3 save recalculates money through ISplitBillCalculator and reconciles pickup once: an eligible existing winner retains identity/draw time, unchanged Points contributions remain no-ops, and explicitly turning pickup off removes/reverses that contribution.

As before, submitting Review marks the bill Draft until Step 3 is confirmed. Retained participant amounts are previous split snapshots, not final updated obligations; the operator detail shows an ID/EN warning. Drafts cannot accept payment claims/direct Paid, appear in My Bills, or contribute participant amounts to finalized report/operational outstanding totals. Existing pickup snapshots remain stored during this intermediate state; finalized pickup statistics resume once the split is saved. Validation failures retain the submitted pickup toggle. Transactions with payment/approval history remain locked. No schema or configuration changes are required; already-lost office splits cannot be reconstructed by this preventive fix.

### Admin Points correction (v1.4.0)

AdminFoodPickup has a separately paginated Correct points table (`pointUsersPage` / `pointUsersPageSize`) when Points is the saved strategy. Admin opens `GET /AdminFoodPickup/AdjustPoints?userId=...` and submits the desired whole-number total (0..1,000,000), expected previous balance and a required 1..500-character reason to the antiforgery POST at the same route. Both controller authorization and the transactional service check the current Admin role; disabled actors are rejected. Target/display metadata is server-owned. A stale balance is rejected without refreshing the hidden expected value; reload is required before retry. Unchanged scores are no-ops.

IFoodPickupPointsService.SetBalanceAsync saves the before/after, actor, reason and UTC time in an immutable ManualAdjustment FoodPickupPointAudit with null TransactionId. GetBalancesAsync interleaves these absolute checkpoints with active transaction rounds (timestamp, rounds before checkpoints on exact ties, then row ID). Corrections survive removal/exclusion of earlier rounds and are consumed exactly once; future effective rounds reset/increment normally. They never alter bill amounts, pickup counts, eligibility or saved collectors. Current dashboard/report/Excel scores include corrections, while manual audit/reasons stay in Admin global history and transaction-filtered audit sections remain transaction-only. No schema/config changes or account seeding. Full usage and recovery boundaries: documentation/guides/FOOD_PICKUP_POINTS.md.

### Member balances and FIFO payment confirmation (v1.5.0)

Admin and Moderator use `/MemberBalances` and `/MemberBalances/Details/{id}` to manage consolidated multi-bill payments without opening transactions one by one. Admin has global scope; Moderator sees and acts strictly on transactions they uploaded. The overview defaults to descending outstanding balance followed by oldest outstanding bill date, provides name search and balance/pending filters, and exposes summary metrics plus the **Waiting for confirmation** queue. The detail view lists outstanding bills ordered oldest-to-newest alongside consolidated transfer/cash audit history and an inline **Record cash payment** form.

Members upload a single payment proof image from `/MyBills` (`POST /MyBills/SubmitConsolidatedPayment`). Protected images are validated, normalized via Magick.NET, hashed (SHA-256), and stored under `App_Data/payment-proofs` using GUID filenames, never under `wwwroot`. Existing DPAPI-encrypted AI settings invoke `IAiPaymentProofService` (`AiReceiptService` + `AiResponseParser.ParsePaymentProof`, schema `PaymentProofAiResult` `"1.0"`, keeping `ReceiptAiResult` `"2.0"` unchanged). Failures or disabled/unconfigured AI fall back gracefully to `ManualOnly`, `Unreadable`, `LowConfidence` (`< 0.75`), or `Failed` statuses with warnings surfaced to reviewers.

All financial math lives exclusively in `ISplitBillCalculator.CalculateFifoAllocation` using `decimal(18,2)` (`MidpointRounding.AwayFromZero`); Razor and `wwwroot/js/member-balances.js` perform zero money calculations and query `POST /MemberBalances/PreviewAllocation` for live FIFO previews. Allocation strictly processes a member's outstanding bills in chronological FIFO order (`EffectiveDate`, `CreatedAt`, `TransactionId`, `ParticipantId`). Partially covered bills retain `ParticipantPaymentStatus.Partial` (`3`), store exact `TransactionParticipant.PaidAmount`, and transition their parent `BillTransaction` to `TransactionStatus.Partial`; underpayments create **no** synthetic secondary pending request (the member uploads a new proof later for the remaining balance). Once `PaidAmount > 0`, split editing is disabled to protect audit integrity, and single-transaction reopening refuses participants settled via consolidated allocations.

`IMemberBalanceService` (`ConfirmRequestAsync`, `RejectRequestAsync`, `RecordCashPaymentAsync`) enforces strict server-side invariants inside SQLite transactions:
- **Concurrency & idempotency:** Claims pending requests via optimistic `RowVersion` compare-and-increment before inserting allocations, preventing double confirmation and concurrent duplicate confirmation.
- **Overpayment protection:** Amounts exceeding the scoped outstanding balance in that currency are blocked by default (`OverpaymentRequiresDecision`) and never silently absorbed or converted into synthetic credit. Explicit `OverpaymentHandling.CapToOutstanding` confirmation caps `ConfirmedAmount` at `TotalOutstandingBefore` and records `RequestedFinalAmount`, `OverpaymentExcessAmount`, and `OverpaymentDecision` for full auditability.
- **Duplicate proof checks:** Re-uploading an identical SHA-256 hash while a pending request exists for that member is blocked (`DuplicatePendingProof`). Proofs matching an already-confirmed hash or duplicate AI transfer reference number are flagged (`IsDuplicateProofFlagged`) and require explicit reviewer acknowledgment (`AllowDuplicateConfirmation`). Confirmed edits differing from `AiExtractedAmount` mark `WasAmountManuallyAdjusted = true`.
- **Mandatory rejection reason & notifications:** Rejection requires a non-empty bounded reason, keeps balances and `PaidAmount` untouched, preserves the rejected record in audit history, and creates localized in-app, Web Push, and SharePoint notifications where enabled.
- **Additive schema:** `DatabaseSchemaUpdater.EnsureAsync` idempotently adds `TransactionParticipants.PaidAmount` (backfilling existing `Paid` participants), `ConsolidatedPaymentRequests`, `ConsolidatedPaymentAllocations`, and `UserNotifications.ConsolidatedPaymentRequestId` without dropping or recreating tables.
