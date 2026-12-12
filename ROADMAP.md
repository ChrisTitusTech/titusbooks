# TitusBooks roadmap

Completed implementation checklists have been retired. See [README.md](README.md) for setup, accounting workflows, package builds, update procedures and backup/restore. Product requirements remain in [SPEC.md](SPEC.md).

## Phase 12: Distribution verification

The package builds are implemented. Remaining release checks are listed here so unverified platforms stay visible.

- Validate the Windows x64 installer, client launch, upgrade and uninstall on native Windows.
- Validate both app bundles on macOS, including launch and replacement on Intel and Apple Silicon.
- Verify distribution rights and signing before public release. Local package builds are unsigned.

## Phase 13: Deferred Advanced Features

Only after the above is stable, consider:

### Accounting Operations

- Customer and vendor management.
- Accounts receivable workflows:
  - estimates/quotes
  - invoices
  - customer payments and deposits
  - credit memos and refunds
  - aging reports and collections status
- Accounts payable workflows:
  - bills
  - vendor credits
  - bill payments
  - purchase orders
  - aging reports
- Deposit batching and undeposited funds.
- Advanced AJE workflows with attachments, explanations, and approvals.
- Recurring transactions.
- Accountant review and close-management workflow beyond basic period locking.
- Fixed assets and depreciation.
- Budgeting and budget-to-actual reporting.
- Sales tax tracking and filing support.

### Inventory, Orders, and Fulfillment

- Item/product catalog.
- Inventory quantities, adjustments, costing, and valuation.
- Sales orders and purchase orders.
- Pick/pack/ship and fulfillment status.
- Bills of lading (BOLs), shipments, and carrier details.
- Returns and inventory corrections.

### Controls and Collaboration

- Approval workflows with configurable thresholds.
- Multi-user permissions and role-based access.
- Separation-of-duties controls.
- Advanced audit logs and change history.
- Email and in-app notifications for approvals, overdue items, import failures, and reconciliation reminders.

### Reporting

- Cash flow statement.
- Accounts receivable and accounts payable aging.
- Inventory valuation.
- Sales, purchasing, deposit, and approval-status reports.
- Custom report filters, saved views, and scheduled delivery.

### Other Deferred Capabilities

- Receipt attachments.
- Receipt OCR.
- Accountant export package.
- Multi-company support improvements.
- Cloud sync.
- AI-assisted categorization.

## Future Integrations

External integrations are intentionally outside the numbered delivery phases. Add them only after the file-import, staging, security, and packaging workflows are stable.

### Bank and Payment Feeds

- Evaluate Plaid for Bank of America and other supported bank feeds.
- Evaluate the PayPal Transaction Search API for PayPal sync.
- Keep all fetched transactions in the existing import staging inbox before posting.
- Add OAuth/token storage using OS credential storage or encrypted server-side storage.
- Add sync history, health status, retry behavior, and actionable error reporting.
- Add conflict and duplicate resolution across API feeds and file imports.
- Never store bank usernames or passwords.

### Later Integration Candidates

- Transactional email provider for notifications and scheduled reports.
- E-commerce and payment processors.
- Shipping/carrier services for fulfillment and BOL workflows.
- Tax preparation/export services.
