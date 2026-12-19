# TitusBooks

[Downloads](https://github.com/ChrisTitusTech/titusbooks/releases) | [Contributing](CONTRIBUTING.md) | [Security](SECURITY.md) | [MIT license](LICENSE)

TitusBooks is a multi-platform bookkeeping desktop app on an Avalonia + ASP.NET Core + .NET 10 + PostgreSQL foundation.

TitusBooks supports organization and account setup, manual expense/income/transfer posting, account registers, financial reports, CSV and P&L PDF export, generic and Bank of America CSV staging, PayPal CSV normalization, categorization, reconciliation, adjusting entries, financial statements and period locks.

## Private CSV trial on Linux

Run `./deploy/desktop/trial.sh` from this checkout with the .NET 10 SDK, rootless Podman, OpenSSL and curl. It starts PostgreSQL 16 with temporary storage on loopback and connects the desktop to a private Unix socket. The window title says **Private trial - Data discarded on close**. Closing the app discards the database. Your original CSV and any report files you save remain on disk.

1. Create a test company and its default accounts. Create a distinct account for each bank or card.
2. In **Imports > CSV import**, select **Bank of America** and the source account, then choose the original Excel CSV. Keep the reference number or running balance mapped when present. Without either, identical same-day purchases can be counted as duplicates.
3. Preview and compare dates, signs and counts with the statement. Check any errors before importing. Opening balances are skipped. Import stages valid rows for review.
4. In **Review inbox**, check the categories and posting account before posting. Compare **Reports > Profit and Loss** with the expected income and expenses for those dates. Transfers between accounts do not count as income or expenses.

The normal LAN API has no built-in authentication. Keep real statements off unsecured endpoints, including during header detection and preview.

## Desktop workflow

- Select a company in the toolbar. Switching companies clears unposted form inputs, CSV previews and statement selections.
- For USD companies, **Estimated federal income tax** on Overview treats posted year-to-date profit as the only ordinary income for an individual return. Choose **Settings > Federal filing status** (defaults to Single for each app session), then expand the calculation on Overview to see the basic standard deduction and each portion taxed under the [2026 IRS schedules](https://www.irs.gov/pub/irs-drop/rp-25-32.pdf). Only the income within each bracket gets its rate. Overview also sums posted year-to-date entries from **Federal Income Tax Payments** (or matching estimated tax payment accounts) under **Estimated tax payments** and compares them against the estimate to show remaining estimated tax or overpayment. The estimate does not annualize profit or include self-employment tax, other deductions, credits or withholding. It is for planning only. Other tax years show rates unavailable until supported.
- Overview shows year-to-date totals and up to five recent lines for the selected account. The toolbar shows the company currency.
- Use Imports > CSV import to choose the source account, map and preview a file. In Review inbox, check rows and choose their category. Posting uses each row’s saved source account automatically, even when you select several accounts together. If a row fails validation, the entire selection stays unposted. Post older unassigned rows separately and choose their account. PayPal sales fees post to Merchant Fees and business ATM fees post to Bank Fees. Both are expense accounts. Use Accounts > Add default accounts to add missing defaults.
- Enter dates as YYYY-MM-DD. Use amounts with at most 12 whole digits and two decimal places. The app rejects postings across currencies.
- In Reconciliation, calculate the statement, mark cleared lines, then calculate again. Completion requires a current preview with zero difference.

### Shopify Payments and Shopify Balance

New connection? Follow the [step-by-step Shopify server setup guide](docs/shopify-server-setup.md) for app creation, systemd configuration and a preview without posting.

Open **Imports > Shopify**. Use one USD store per company. Choose **Create missing accounts** to add missing Shopify Balance (asset), Sales Income, Merchant Fees, Sales Tax Payable, Shopify Disputes (asset) and Shopify Marketplace Clearing (liability) accounts. This workflow assumes Shopify Payments deposits into that Balance account. Verify the destination and opening balances before posting.

If you have a prepared worksheet, skip the store connection and choose **Preview settlement CSV**. For a direct connection, expand **How to connect your store** for the company-specific server settings. After configuring the API, choose **Refresh setup**. The configured label indicates settings are present. A successful preview verifies access. Find **Tax summary**, **Check order taxes** and **Check Balance CSV** under **Check taxes and Balance statements**.

1. For a store you own, install a [Shopify Dev Dashboard app](https://shopify.dev/docs/apps/build/dev-dashboard/create-apps-using-dev-dashboard) with required scopes `read_shopify_payments_accounts`, `read_shopify_payments_payouts`, `read_orders` and, for history beyond 60 days, approved `read_all_orders`. Release the version and approve the store installation. Grant access to order country and province codes for regional estimates. No payment or order write permission is needed.
2. On the API host only, set `Shopify__<company-uuid>__Domain` to the store's bare `example.myshopify.com` domain and supply `ClientId` and `ClientSecret` under the same prefix using service secrets. Alternatively use `AccessToken` for an existing read-only Admin API token. The service user can also use a private `~/.config/titusbooks/shopify.json` (mode 600) with nested keys `Shopify`, company UUID, then `Domain`, `ClientId` and `ClientSecret`. Restart the API. Never put secrets in the desktop, repository or CSV. The API uses [client credentials](https://shopify.dev/docs/apps/build/authentication-authorization/client-credentials-grant) and GraphQL Admin 2026-04. Protect the LAN endpoint since clients can query financial summaries.
3. Start with a week. **Check order taxes** reads current tax for paid and partially refunded orders created in the selected UTC dates. It groups by delivery region with billing fallback. This cross-check uses current tax after refunds and can differ from filing-period activity. Compare with Shopify's [tax reports](https://help.shopify.com/en/manual/taxes/tax-reports). Channel tax is excluded from the merchant liability. Only confirm unassigned direct web and Buy Button tax if the store is responsible for remitting it. Other unknown tax liability stays on hold.
4. **Preview from Shopify** reads paid settlements by UTC issue date. A payout must tie to its charges, refunds and fees. Taxable partial captures, missing orders, unsupported adjustments and inconsistent payouts require separate review. A held payout is omitted in full. **Add to review inbox** rechecks the preview and stages each new payout once by payout ID. Choose **Open Ready to post**, check the Shopify rows and select **Post selected**. Use the same payout ID for corrected CSV and API data. Investigate changed duplicates instead of importing them again. A timeout warrants checking the inbox before retrying.
5. **Tax summary** separates posted and staged Shopify tax by payout date and region. Posted payable includes all ledger activity through the end date. Imported tax payments are non-payout import debits to the liability in the date range. Reconcile opening taxes, other channels, manual entries, remittances and timing with state filings. This tool does not file taxes.
6. For money moved to the bank, use **Bank transfer > Shopify Balance** on the Checking deposit. A scoped merchant rule can assign future identical deposits. **Check Balance CSV** compares posted statement rows to staged and posted payouts and bank transfers within five days, by signed amount. It flags ambiguous candidates and makes no entries. Use a USD export with Date (or Posted Date or Transaction Date), Amount and optional Description, Currency and Status columns. Use negative amounts for withdrawals. Check the whole file, including unmatched Balance card activity, separately. Avoid importing either side again through generic CSV.

**Preview settlement CSV** accepts the following normalized worksheet for verified exceptions or offline use. Prepare it from payout and tax reports. It differs from a raw bank statement. Repeat each numeric payout ID, UTC date and net on its detail rows. Use unique references within each payout, dot decimals, signed sales excluding tax, signed merchant tax and positive fees. Refunds and returned tax are negative. Channel tax is informational. Optional columns are `Order`, `Movement`, `Disputes` and `Marketplace`. Disputes and Marketplace use the sign of the movement in Shopify Balance. Net equals sales plus merchant tax plus both clearing movements less fees.

- Dispute withdrawals and holds reduce Balance and increase Shopify Disputes. Releases and reversals do the opposite. Fees and fee refunds go to Merchant Fees. Review open disputes against their final outcomes before closing the period.
- Channel tax included in a customer charge credits Shopify Marketplace Clearing. Shopify withholding debits that account on the actual payout date. Neither side increases Sales Tax Payable. Shop Cash funding counts toward sales once. Confirm split tenders against the entire order.


```csv
Payout ID,Date,Currency,Status,Net,Reference,Region,Sales,Tax,Channel Tax,Fees
123,2026-01-10,USD,Paid,94.20,charge01,US-NY,100,8,0,3
123,2026-01-10,USD,Paid,94.20,refund02,US-NY,-10,-0.80,0,0
```

### Posting imported transactions

In **Imports > Review inbox**, categorize rows in **Pending**, then open **Ready to post**. Check individual boxes or use **Select all** for the current view. Highlighting a row alone does not select it for posting. Review the number on **Post selected** before clicking. In mixed views, only checked, categorized rows are submitted. Review any skipped rows separately.

Successful posts leave **Ready to post** and appear in **Posted**. Use **More > All** for the full history. If posting cannot be confirmed, check **Posted** and refresh before retrying.

### Categorizing similar transactions

Check one or more rows, choose a category, then select **Categorize + similar**. The inbox reports how many checked and additional rows changed. Only checked rows can be explicitly recategorized. Other rows must be pending and uncategorized.

Matches use the same company, source, account, currency, transaction kind and money direction. Merchant descriptions ignore case and extra spaces. Bank of America ACH descriptions retain the merchant and purpose but ignore changing trace IDs. Dates and amounts can differ. Review transfers, refunds and reversals separately.

Select one row and a category, then choose **Create + apply rule** to categorize matching pending rows now and remember the category for future imports. Checked rows take precedence over the highlighted row. Switch to **Ready to post** to review the results.

Future imports reuse consistent category history. Explicit rules take priority. Conflicting history leaves new rows pending. Categorizing never posts journal entries.

### Managing rules

Open **Imports > Rules** to search by name, condition or category and filter active or disabled rules. Select a rule to edit it. Merchant rules keep the original account, source, currency, direction and transaction kind. **New rule** creates a custom condition across eligible accounts, including text, regular expressions and signed amount ranges (for example, `-100..-10`). Lower priority numbers run first on future imports.

**Preview** shows pending matches for the current editor settings. **Save rule** affects future imports. To categorize existing pending matches with this specific rule, save it, preview again, then select **Apply to previewed rows**. Existing classifications and posted transactions stay unchanged. The linked count shows transactions that still reference that rule. Disable a linked rule by clearing **Enabled** and saving. Only unused rules can be deleted.

### PayPal ATM withdrawals

In **Review inbox**, choose **Cash** (Asset) for business cash. Posting moves the cash received into Cash and records the fee in Bank Fees. Choose **Owner's Draw** (Equity) for a personal withdrawal. Posting assigns the full amount including the fee to the draw, with no business expense. The account name or subtype must match the chosen role. If the row is already categorized, change its category in **Ready to post** before posting it once.

### Bank transfer category

Checking and PayPal remain available as posting accounts and transfer destinations. They are hidden from the ordinary category list. In **Imports > Review inbox**, use **Bank transfer** for money moving between your own asset accounts. This action does not create an income or expense account, apply to similar rows, or post automatically.

- If both sides are pending, verify the amounts and dates, check both rows, choose **Bank transfer**, then **Match transfer**. The accounts must differ, the currency must match, and the amounts must be opposite within five days. One row moves to **Ready to post** and the other becomes a duplicate.
- If only one side was imported, check it, choose **Bank transfer**, select **Other account**, then **Set transfer**. For a Checking withdrawal funding PayPal, choose **PayPal Balance**. For the PayPal deposit, choose **Checking**.
- Post the retained row once in **Ready to post**. If already recorded, leave the opposite entry unposted. Categorize any separate PayPal purchase on its own.

### Checking and PayPal transfers

Import the Bank of America and PayPal CSVs in either order using the Checking and PayPal Balance accounts. TitusBooks checks pending rows for opposite amounts in the same currency within five calendar days. A unique pair with a PayPal bank descriptor or transaction reference is matched automatically. The PayPal transfer is categorized against Checking, the bank copy becomes a duplicate, and the merchant purchase stays separate. Matching never posts a journal entry.

In **Review inbox**, select **More** and choose a filter.

- **Matched Transfers** shows both sides of new matches and previously posted transfers. Check only the categorized PayPal side to post. Before posting, check either side and choose **Undo match** to return both to Pending for manual review.
- **Possible Transfers** shows repeated amounts and weaker evidence. Compare dates, descriptions and amounts, then check the two corresponding rows and choose **Match pair**. An undone pair can be confirmed again here.
- **Refunds and Reversals** flags refunds and reversed funding. An ACH reversal releases an unposted match. Review any posted transfer against the statement before correcting the ledger.

### Profit and Loss

In **Reports**, select **Profit and Loss**. Set inclusive dates or use a date shortcut, optionally select **Compare with the same dates last year**, then choose **Run report**. This month and Year to date end today. The comparison shifts both dates back one year, with February 29 falling on February 28.

The statement groups posted activity by account. Change is the current amount minus last year's amount. Percentages and net margin use current income and show N/A when income is zero or negative. **Export PDF** saves the displayed statement with its comparison. **Export CSV** retrieves the selected period only.

### Ledger and journal

- Choose **Ledger** for the General Ledger, Trial Balance or Balance Sheet. The General Ledger accepts a date range, account and entry ID. Select a line for the entire entry, including any source import or linked reversal. Filtered rows can show just one side of an entry.
- Trial Balance and Balance Sheet include all posted activity through the selected end date. Accumulated net income includes income less expenses from inception, since closing a period locks dates without transferring earnings to equity. Export CSV uses the same filters.
- Under **New adjustment**, enter a date, a reason and at least two different active accounts. Add lines as needed. Each line needs one positive debit or credit. To correct a posted adjustment, select it in the ledger and post a dated reversal with a reason. A reversal leaves the original intact.

## Files

- `SPEC.md` - Product, accounting, database, import, security, and UX specification.
- `ROADMAP.md` - Phased implementation roadmap with milestones and acceptance criteria.
- `AGENTS.md` - Codex agent operating instructions and task decomposition rules.
- `SKILLS.md` - Domain and technical skills Codex should apply while working on the project.
- `src/FinancialApp.Desktop` - Avalonia desktop application.
- `src/FinancialApp.Api` - ASP.NET Core API service.
- `src/FinancialApp.Core` - Domain and application models.
- `src/FinancialApp.Data` - PostgreSQL data access and embedded migrations.
- `src/FinancialApp.Migrations` - CLI for applying PostgreSQL migrations.
- `src/FinancialApp.Importers` - Generic CSV parsing, normalization, fingerprinting, and staging services.
- `src/FinancialApp.Reports` - Financial report calculations and CSV export.
- `tests` - xUnit test projects.

## Local Development

Prerequisite:

- .NET SDK 10

Build:

```bash
dotnet build TitusBooks.slnx
```

Run tests:

```bash
dotnet test TitusBooks.slnx
```

GitHub Actions runs Debug and Release builds and tests on pushes and pull requests. The Release job also runs the PostgreSQL suite. To run it locally on Linux with .NET 10, Bash, rootless Podman, OpenSSL, curl and jq, use:

```bash
./tests/postgres.sh
```

Set `CONTAINER_RUNTIME=docker` to use Docker instead. The script starts a disposable PostgreSQL 16 container and a private API socket, applies migrations twice across a restart, checks period locks, duplicate imports, rollback and report totals, then removes the container. It ignores your configured database connection.

Run the desktop app:

```bash
dotnet run --project src/FinancialApp.Desktop/FinancialApp.Desktop.csproj
```

The Company settings screen saves the API endpoint to the current user's application-data directory. The desktop settings file contains API connection preferences only; it never contains PostgreSQL credentials. Local, non-secret development overrides may also be placed in `src/FinancialApp.Desktop/appsettings.Local.json`.

HTTP is accepted automatically only for loopback addresses such as `127.0.0.1` and `localhost`. On a trusted, isolated LAN/VPN, users may explicitly enable remote HTTP. Use TLS before the API crosses a shared or untrusted network.

Run the API locally after applying the migrations below. Export `TITUSBOOKS_CONNECTIONSTRING` in the API process environment. The migration CLI also reads the repository's ignored `.env` file. The API does not load that file. Use a test database for development. Without a connection string only the basic health check is available.

```bash
dotnet run --project src/FinancialApp.Api/FinancialApp.Api.csproj --urls http://127.0.0.1:5000
```

Check API health:

```bash
curl http://127.0.0.1:5000/health
curl http://127.0.0.1:5000/health/database
```

Report endpoints use inclusive `startDate` and `endDate` query parameters:

```text
GET /organizations/{organizationId}/reports/profit-and-loss
GET /organizations/{organizationId}/reports/expenses-by-category
GET /organizations/{organizationId}/reports/income-by-source
GET /organizations/{organizationId}/reports/{reportName}/csv
```

Additional accounting endpoints use the same organization prefix. The three reports also support a `/csv` suffix. Supply `endDate` in YYYY-MM-DD format. Only the General Ledger also accepts `startDate`, `accountId` and `entryId`.

```text
GET  /organizations/{organizationId}/reports/general-ledger
GET  /organizations/{organizationId}/reports/trial-balance
GET  /organizations/{organizationId}/reports/balance-sheet
GET  /organizations/{organizationId}/journal-entries/{entryId}
POST /organizations/{organizationId}/journal-entries/adjustments
POST /organizations/{organizationId}/journal-entries/{entryId}/reverse
```

CSV import endpoints:

```text
POST /imports/csv/headers
POST /organizations/{organizationId}/imports/csv/preview
POST /organizations/{organizationId}/imports/csv
GET  /organizations/{organizationId}/imports/transactions
```

CSV imports remain in staging and never post journal entries automatically. Preview and import require `sourceAccountId` for an active balance sheet account in the selected company. Rows in another currency are flagged. Repeat downloads match within the same account and import source. Posting to a different account is rejected.

Apply migration `010_ImportSourceAccounts.sql` and update the API and desktop together before importing. Pre-upgrade rows appear as **Unassigned**. Their existing fingerprints still count as duplicates across accounts in that company. Check any unexpected duplicate counts against older imports before posting.

The desktop import screen provides these profiles:

- `Generic CSV` for manually mapped files.
- `Bank of America` for statement exports with signed amounts and optional running balances.
- `PayPal` for provider-aware normalization of completed payments, refunds, transfers, fees, and currency conversions.

PayPal imports preserve gross, fee, net, transaction IDs, reference IDs, type, status, time, timezone, and the raw source row. Memo-only rows, authorizations, holds and pending activity are excluded except for pending bank deposits whose positive credit exactly matches a chronological running balance change. These remain marked PayPal pending for review. Check the bank side before posting a transfer and record it only once. For a completed foreign purchase with two linked conversion rows at the same time and offsetting foreign amounts, the importer stages the actual account-currency debit and retains all three source rows together. PayPal fees are normalized to positive expense amounts while the original signed value remains available in the raw payload.

## Database Migrations

The migration CLI runs on the API/database host and accepts a PostgreSQL connection string from an argument or environment variable. Prefer an environment file or deployment secret store over command-line arguments because process command lines may be visible to other users. Keep secrets out of committed config files.

Preferred local setup:

```bash
cp .env.example .env
```

Then edit `.env` and fill in `TITUSBOOKS_CONNECTIONSTRING`. The `.env` file is ignored by git.

```bash
TITUSBOOKS_CONNECTIONSTRING="Host=localhost;Port=5432;Database=titusbooks;Username=postgres;Password=..." \
dotnet run --project src/FinancialApp.Migrations/FinancialApp.Migrations.csproj
```

Or, after filling in `.env`:

```bash
dotnet run --project src/FinancialApp.Migrations/FinancialApp.Migrations.csproj
```

The baseline migration creates organizations, accounts, import batches, imported transactions, journal entries, journal lines, categorization rules, and reconciliations. Later migrations add import fingerprint uniqueness, running balances, PayPal-specific normalized fields, import posting protection, and reconciliation state protection.

### Period controls

Apply migration `009_LedgerControls.sql` before starting the updated API. Use the migration owner on the database host for period changes. The unauthenticated desktop API does not expose an administrative route. Use a separate runtime role without permission to change `organizations.closed_through`, execute `change_period` or edit `period_history`. The migration revokes public execution of the function.

In `psql`, set `company` to the intended company UUID and inspect the existing cutoff. The examples below illustrate separate operations. Run only the intended change, with the actual current cutoff, new cutoff and reason.

```sql
SELECT id, name, closed_through FROM organizations ORDER BY name;
\set company '10000000-0000-0000-0000-000000000001'

-- Close through June when there is no current cutoff.
SELECT change_period(:'company', NULL, DATE '2026-06-30', 'June close approved');

-- Reopen June only, keeping earlier dates locked.
SELECT change_period(:'company', DATE '2026-06-30', DATE '2026-05-31', 'Correct June accrual');

SELECT changed_at, changed_by, old_date, new_date, reason
FROM period_history WHERE organization_id = :'company' ORDER BY changed_at;
```

The cutoff is inclusive. A stale expected date or blank reason aborts the change. To test the controls in a migrated disposable database, run `psql -v ON_ERROR_STOP=1 -f tests/period-controls.sql` as the migration owner. The test rolls back.

## Desktop packaging and updates

For Linux x86-64, download the AppImage from [Releases](https://github.com/ChrisTitusTech/titusbooks/releases). Replace the example filename below with the downloaded filename.

```bash
chmod +x TitusBooks-0.2.1-linux-x64.AppImage
./TitusBooks-0.2.1-linux-x64.AppImage
```

If FUSE is unavailable, add `--appimage-extract-and-run`. Replace the AppImage to update. The client still requires a TitusBooks API server.

Build on Linux with Bash and .NET SDK 10. Install squashfs-tools, curl and sha256sum for AppImage, RPM build tools for RPM, NSIS for Windows and zip for macOS. Use the desired version in place of the example. These commands create self-contained, unsigned packages in the ignored `artifacts/packages/` directory. Local settings are excluded.

The AppImage build verifies the x86-64 type-2 runtime against a pinned SHA-256 digest. For an offline build, set `APPIMAGE_RUNTIME` to a local copy of that runtime. If the upstream continuous build changes, review the new runtime before updating the digest.

```bash
deploy/desktop/package.sh appimage-x64 0.2.1
deploy/desktop/package.sh linux-x64 0.2.1
deploy/desktop/package.sh win-x64 0.2.1
deploy/desktop/package.sh osx-arm64 0.2.1
deploy/desktop/package.sh osx-x64 0.2.1
```

Before distribution, verify licensing, sign the installer and RPM, and sign and notarize each Mac app. Verify the package on the target OS. Launch TitusBooks, select the API in Settings, restart, select a test company and run a report.

Updates are manual. Back up PostgreSQL and migrate the API host first. Close the desktop app, then upgrade the RPM with the system package manager, run the newer per-user Windows installer or replace TitusBooks.app in Applications with the matching Mac build. User settings remain in the application-data directory. Keep the previous client for rollback with a compatible API. Database rollback requires a verified backup and matching API version.

## Server Publish

Publish the API for Linux x64:

```bash
dotnet publish src/FinancialApp.Api/FinancialApp.Api.csproj \
  -c Release \
  -r linux-x64 \
  --self-contained false \
  -o artifacts/publish/FinancialApp.Api
```

Replace the example SSH destination with your server. The examples below use `titusbooks` for the Linux service user, group and PostgreSQL role. Create them first or substitute your own names in the commands and service template.

```bash
rsync -av artifacts/publish/FinancialApp.Api/ deploy@server.example.com:/opt/titusbooks/api/
```

Apply all pending migrations before restarting an API deployment when automatic startup migrations are disabled:

```bash
TITUSBOOKS_CONNECTIONSTRING="Host=127.0.0.1;Port=5432;Database=titusbooks;Username=titusbooks;Password=..." \
dotnet run --project src/FinancialApp.Migrations/FinancialApp.Migrations.csproj
```

The earlier migration `004_PayPalImportFields.sql` must be applied before importing PayPal rows.

The server-side systemd service should set:

```text
ASPNETCORE_URLS=https://0.0.0.0:5443
ASPNETCORE_Kestrel__Certificates__Default__Path=/etc/titusbooks/api.pfx
ASPNETCORE_Kestrel__Certificates__Default__Password=...
TITUSBOOKS_CONNECTIONSTRING=Host=127.0.0.1;Port=5432;Database=titusbooks;Username=titusbooks;Password=...;Timeout=15;Command Timeout=120;Keepalive=30
TITUSBOOKS_POSTGRES_SSL_MODE=VerifyFull
TITUSBOOKS_POSTGRES_ROOT_CERTIFICATE=/etc/titusbooks/postgres-root.crt
TITUSBOOKS_RUN_MIGRATIONS=false
```

For PostgreSQL on the same host, choose the SSL mode that matches the deployment policy. For PostgreSQL on another host, prefer `VerifyFull` and install the issuing CA certificate. Supported values are `Disable`, `Allow`, `Prefer`, `Require`, `VerifyCA`, and `VerifyFull`.

Keep `/etc/titusbooks/api.env` owned by `root`, readable by the service group only, and out of source control:

```bash
sudo chown root:titusbooks /etc/titusbooks/api.env
sudo chmod 0640 /etc/titusbooks/api.env
```

For shared or untrusted network access, expose the API over TLS using Kestrel as shown above or a TLS reverse proxy. A trusted, isolated LAN/VPN may temporarily use HTTP with the desktop's explicit override. Do not expose PostgreSQL directly to desktop clients.

Install the systemd service template:

```bash
sudo cp deploy/systemd/titusbooks-api.service /etc/systemd/system/titusbooks-api.service
sudo systemctl daemon-reload
sudo systemctl enable titusbooks-api
sudo systemctl start titusbooks-api
```

Check service status and logs:

```bash
sudo systemctl status titusbooks-api
sudo journalctl -u titusbooks-api -n 100 --no-pager
```

If `TITUSBOOKS_RUN_MIGRATIONS=true`, the API applies embedded migrations during startup. Keep it `false` if you prefer running migrations manually with `FinancialApp.Migrations`.

## Backup and Restore

Back up PostgreSQL from the API/database host with a custom-format dump:

```bash
install -d -m 0700 /var/backups/titusbooks
PGPASSWORD='...' pg_dump \
  --host=127.0.0.1 \
  --username=titusbooks \
  --format=custom \
  --file=/var/backups/titusbooks/titusbooks-$(date +%F).dump \
  titusbooks
```

Use a `.pgpass` file or deployment secret injection instead of placing `PGPASSWORD` in shell history for routine automation. Protect backups as financial data, encrypt off-host copies, and periodically test restores.

Restore into an empty database:

```bash
PGPASSWORD='...' pg_restore \
  --host=127.0.0.1 \
  --username=titusbooks \
  --dbname=titusbooks \
  --clean \
  --if-exists \
  /var/backups/titusbooks/titusbooks-2026-06-23.dump
```

Stop API writes during a full restore, verify file permissions and database ownership afterward, then check `/health/database` before reconnecting desktop clients.

## Foundation Stack (Locked)

- Desktop UI: Avalonia UI
- API: ASP.NET Core
- Language/runtime: .NET 10
- Database: PostgreSQL
- Data access: Npgsql + Dapper
- Migrations: FluentMigrator or DbUp
- Tests: xUnit
- Packaging: Linux AppImage and RPM, Windows NSIS installer and macOS app bundles

The outline in this repository is intentionally constrained to this stack to keep implementation decisions specific and consistent.

## License

TitusBooks is available under the [MIT License](LICENSE). Third-party components retain their own licenses. See the third-party notices attached to the release you download.
