# Invoices and payments (admin)

Read before working on invoices or payments.

## API

- Admin invoices and payments (`Admin/InvoiceAdmin.cs`): `POST /api/admin/{site}/quotes/{quoteNumber}/invoice { expectedStatus,
  expectedUpdatedAt }` makes the quote's invoice. It runs in one transaction (`AdminWrite.RunAsync`, shared with the quotes) whose first
  statement is the quote's conditional UPDATE (`WHERE status AND updated_at`, which moves `updated_at`), so it holds the quote row's
  lock: a second conversion, a quote move and a save of the lines all take turns with it, and a loser is a 409 "reload it". The quote
  must then be **Approved or Completed** ("Only an approved quote can be invoiced."; a Completed quote was approved, and its lines are the
  agreed ones), **priced** (a line, and a total over 0: "Price this quote before invoicing it.", so a whole-home quote waiting for its
  survey is never a $0 invoice) and have **no live invoice**, which is any but Cancelled ("This quote already has invoice
  INV-2026-0003."; the partial unique index `ix_invoices_quote_id` with the filter `BusinessSchemaSql.LiveInvoiceCondition()` is the
  backstop, and a cancelled invoice frees its quote for a new one). A refusal after the UPDATE is thrown, which rolls everything back: a
  refused conversion changes nothing, not the quote's version and not the document number. The number is
  `NumberAllocator.NextInvoiceNumberAsync(site, InvoiceRules.NumberYear(now))` in the transaction (`INV-YYYY-NNNN`, per site, the
  year **Chicago's**: 23:30 on 31 December there is still that year, though UTC has moved on), the lines and the subtotal, discount
  percent and total are the quote's stored values **copied, never priced or rounded again**, and the quote's deposit is not copied (it is
  collected as a payment), and neither is what we paid for an equipment line (`quote_lines.unit_cost`: the invoice has no such column, and the line is copied at the customer's price). The invoice is a Draft with no dates. `GET /api/admin/invoices` is the consultations' list again for
  invoices (`site`, `status`, `q`: the customer's name or email, the invoice number or the quote number, `%`, `_` and `\` escaped;
  `limit` 1 to 100; `before`, the same cursor text, whose number part may also be an invoice number, each list reading only its own
  kind; the numbers are compared bytewise, `COLLATE "C"`, so their widths never matter), with each item's `paid`, `balance` and
  `pastDue`. `GET`, `PATCH` and the payments take a site that is exactly `lan` or `car` and an invoice number of the shape
  `INV-YYYY-NNNN` (4 to 6 digits at the end), else a 404. The detail has the customer (the quote's phone fallback), the lines, the
  amounts (`discountPercent` is the quote's), `paid` and `balance` (**summed by one query, `InvoiceData.PaidAsync`, which the detail,
  the list and a payment under the lock all use; the balance is `InvoiceRules.Balance`**), the dates, the notes, the payments oldest
  first, `allowedStatuses`, `canRecordPayment`, `canEditDueDate` and `pastDue` (Sent or Overdue, a balance, the due date before Chicago's
  today), and the version `updatedAt`; **the detail and each site's page of the list are read in one repeatable-read snapshot
  (`ReadSnapshot` in Data), so a payment committed meanwhile never gives a page that never existed**. **The workflow is `InvoiceWorkflow` (Core), the only copy**: Draft goes to Sent (which needs a due
  date: the request's or the stored one; the invoice is issued on Chicago's today) or Cancelled; Sent goes to Overdue only once its due
  date has passed, and Overdue back to Sent only once it is today or later; Sent and Overdue may be Cancelled only with no payments
  ("This invoice has payments. Remove them first."); **Paid is never chosen by hand** (a payment that settles the balance sets it, and
  taking one away from a Paid invoice sets Overdue past the due date, else Sent); Cancelled is final; nothing goes back to Draft.
  `PATCH { expectedStatus, expectedUpdatedAt, status?, dueOn?, notes? }` validates the enum, then the workflow, then writes with `WHERE
  status AND updated_at` (a 409 "reload it"); `dueOn` (`YYYY-MM-DD`, 2000 to 2099) may be set while the invoice is a Draft, Sent or
  Overdue, on or after its issue date (a draft's is Chicago's today) and at most 365 days after it (a 400 on `dueOn`); moving to Sent
  with no due date anywhere is a 400 "Choose a due date."; notes are at most 4000 characters (blank clears, omitted keeps; a check
  constraint holds the limit, and another keeps `discount` at 100 or less); the audit row (`invoice-update`) says `from`, `to`, both
  due dates and `notesChanged`, never the notes. `POST .../invoices/{invoiceNumber}/payments { expectedUpdatedAt, amount, paidOn, method,
  reference?, note? }` records a payment on a Sent or Overdue invoice only: the invoice's conditional UPDATE takes its row lock first,
  and the balance is read under it, so **two payments from one version are one 201 and one 409, and two from fresh versions can never
  take the balance below 0** (the second is a 400 on `amount`: "The payment is more than the balance of $X."); `amount` is over 0, at
  most `Money.Max`, at most 2 decimals; `paidOn` is a real date from 2000 to Chicago's today; `method` is the exact name of a
  `PaymentMethod`; `reference` is at most 100 characters and `note` at most 500. A payment equal to the balance sets Paid in the same
  transaction. `DELETE .../payments/{paymentId}` (a hyphenated GUID of this invoice's own payments, else a 404) takes `{
  expectedUpdatedAt }` in its body and works on Sent, Overdue and Paid. The audit rows (`invoice-create`, `payment-add`,
  `payment-remove`) carry amounts and ways, never a reference or a note. **A quote with a live invoice** may only move from Approved to
  Completed (`QuoteWorkflow.AllowedFrom(status, hasLiveInvoice)`, the one copy): the quote detail's `allowedStatuses` says so, it also
  has `invoice` (`{ invoiceNumber, status }` of the live one, or null) and `canInvoice`, and a move checks the invoice after its
  conditional UPDATE, in the same transaction ("This quote has invoice INV-2026-0003. Cancel the invoice first."), so a conversion and
  a move take turns. **No email** or PDF: that is not built (the attachments are in `docs/reference/attachments.md`).

## Pages

- Admin (web), the invoices and payments (`invoices/`). `/invoices` is the quotes' list again for invoices (`site`, `status` and `q` in
  the address, "Load more" through the cursor, an answer for filters the admin has since changed dropped), with the number, the
  customer, the site and status words, the total, **the API's balance** and the due day; a row the API says is `pastDue` also says
  "Past due" in words, never by colour alone. `/invoices/:site/:invoiceNumber` shows the customer, the quote as a link, the issue and
  due days (Chicago), the lines read-only and the amounts (subtotal, discount percent, total, paid, balance), **all from the API: the
  page adds, multiplies and rounds nothing, `Intl.NumberFormat` only** (a spec gives it a balance that is not total less paid and it
  shows the API's). The manage panel has a status select of exactly `allowedStatuses`, a due date (a date input, disabled when the API
  says `canEditDueDate` is false; choosing Sent on an invoice with no due date fills in Chicago's today plus 14 days and says it is a
  suggestion, since the API takes any date it allows) and the notes (4000); a save sends the status and version the admin saw and only
  the fields that changed (a cleared due date sends nothing: it is changed, not removed), a 409 shows the API's sentence with Reload, a
  400 goes on the field (`status`, `dueOn`, `notes`), and what was typed is kept through a failed save and through a payment that
  changes the invoice under it. The payments panel (`InvoicePayments`) lists the ledger and, when the API says `canRecordPayment`,
  has the form: the amount is a text field (`inputmode="decimal"`) whose **format alone** is checked in the page (dollars and cents),
  never against the balance, which only the API reads under the invoice's lock and answers on the field; "Pay the balance" writes the
  API's balance text into it; a date (Chicago's today by default), a method select ("Bank transfer" for `BankTransfer`), a reference and
  a note. A payment is removed after a question in the page (no `window.confirm`); `ApiClient.delete` carries the version in a body.
  The answer of every call that worked is the invoice's new detail. `InvoiceStatusBadge` is the status pill (Overdue is the solid one,
  Paid has the check). The quote page has an **Invoice panel**: the live invoice as a link with its status, or Create invoice when the
  API says `canInvoice` (it sends the quote's status and version, and a 201 goes to the invoice), or the reason there is none. The
  home page counts each site's Draft and Overdue invoices, each linking to the list filtered to it. Nothing says an invoice was
  emailed or sent to the customer: Sent is a status the admin sets. The site and the number in the address are untrusted: a site
  that is not `lan` or `car`, or a number that is not `INV-YYYY-NNNN`, is "not found" without a call.
