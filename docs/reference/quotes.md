# Quotes (admin)

Read before working on the admin's quotes or the quote builder. The public quote form is in `docs/reference/public-forms.md`.

## API

- Admin quotes (`Admin/QuoteAdmin.cs`): `GET /api/admin/quotes` lists the quotes of both business sites, newest first, as `{ items,
  next }` (`site`, `status`, `q` (customer name, email or quote number, `%`, `_` and `\` escaped), `limit` 1 to 100 (default 50) and
  `before`, the same opaque cursor as the consultations' (`ListCursor` in Core is the one copy of its text); each site is read through
  its own `BusinessDbContext` and merged in memory; a bad parameter is a 400 keyed by its name). An item has `priced`, false for a quote
  with no lines (a whole-home quote waiting for its survey, or a car quote request: its total of 0 is not a price). `GET` and `PATCH
  /api/admin/{site}/quotes/{quoteNumber}` take a site that is exactly `lan` or `car` and an 8-digit number, else a 404. `GET
  .../quotes/builder` (a literal segment, never a number) is `{ laborRate, items }`: the site's labor rate from `core.settings`
  (`{"laborRate": 50}`; null when missing, not a number, not over 0, or with more than 2 decimals) and the catalog items that may be
  lines (active, not a `Threshold`, not a `DEPOSIT-*` code: `BuilderItem.IsLineable` in Core, the one rule). The detail has the
  customer (the phone is the customer row's, or, when that has none, the one given with this quote, which the public form keeps in
  the quote's details and never writes to an existing customer), the request as the form's labels (never the address or browser it
  came from; **a car quote's request is `car: { vehicle: { year, make, model, trim }, services: [labels], equipment: label, description }`
  with the lan parts (`address`, `homeInfo`, `centralization`, `wholeHome`) null, and a lan quote's `car` is null**; the kind label is
  "Car install", and the site comes from the record's schema, never from a header or the details' shape), the lines in order, the amounts,
  `priced`, the appointments on the quote (newest first), `allowedStatuses`, `editable` and the version `updatedAt`. **The workflow
  is `QuoteWorkflow` (Core), the only copy**: Pending, Reviewed, Approved, Completed is the line (jumped forward, or back one),
  Completed is final, Pending, Reviewed and Approved may be Rejected, and Rejected may only be reopened as Pending; lines, the
  discount and the amounts may be changed only in Pending and Reviewed (an Approved quote is what the customer agreed to, and the
  invoice is made from it). `PATCH { expectedStatus, expectedUpdatedAt, status }` validates the enum and the workflow (a 400, then a
  409 with a sentence), writes with `WHERE status AND updated_at` (a 409 "reload it"), and adds a `core.audit_log` row
  (`quote-update`, `{ from, to }`) in the same transaction. **A quote with an active appointment** (`AppointmentStatuses.Blocking`,
  the statuses of the partial unique index `ix_appointments_quote_id`, which a Data test compares) **cannot be Rejected**: the
  conditional UPDATE takes the quote row's lock first, then the appointment check runs in the same transaction and rolls it back on
  a hit (a 409 "This quote has a booked appointment. Cancel the appointment first."); the public booking reads the same row
  `FOR SHARE` before it reads the quote, so a rejection and a booking take turns (a booking that waits finds the quote Rejected, a
  rejection that waits finds the appointment). `Business/BookingData.LockQuoteAsync` is that lock; an admin moving an appointment
  of a Rejected quote into a holding status (Scheduled, Confirmed, InProgress) takes it too and is refused with a 409 ("Reopen the
  quote first."), so a Rejected quote never has an active appointment. `POST .../quotes/{quoteNumber}/calculate` and `PUT .../quotes/{quoteNumber}/lines`
  take `{ discountPercent, lines: [ { catalogItemId, quantity, existingPanel? } | { labor: { description, hours } } | { equipment: { description, quantity, unitCost } } ] }` in order (the PUT also
  `expectedStatus` and `expectedUpdatedAt`; the body is at most 192 KiB, the weight of 100 labor lines of 200 escaped characters,
  against the 32 KB of the public forms); the builder **re-prices an existing quote and never makes one or allocates a number**.
  The calculate endpoint writes nothing and answers the amounts a save would store; the PUT replaces the whole set of lines, the
  discount, the subtotal, the total and the deposit in one transaction behind the conditional UPDATE (two saves from one version:
  one wins, the other is a 409, and the lines are exactly the winner's), is a 409 in any status but Pending and Reviewed, and adds
  `quote-price` (`{ lineCount, fromTotal, toTotal, discountPercent }`, never a line's text) to `core.audit_log`. **Every amount is
  computed in Core by `QuoteCalculator.CalculateCustom`, rounded once each, a midpoint away from zero, through the one helper
  `Money.Round` that the public `Calculate` uses too**: a catalog line is the item's current price times the quantity, a labor line
  the hours times the site's rate (its `LaborHours` is the hours and its quantity too, with no catalog item), each rounded to cents,
  **except a media panel the customer already has**: a catalog line of the media panel (the one item `PriceCodes.CanBeExistingPanel`
  accepts, and the one the public calculator lists at no charge for `hasExistingPanel`) may carry `existingPanel: true`, and is then
  priced at 0 with the public line's words ("... (existing panel)"; on any other item, or on labor, a 400 on `lines[i].existingPanel`).
  A stored line is one when it is for the media panel and costs nothing (`QuoteCalculator.IsExistingPanelLine`), so the detail's lines
  carry `existingPanel` and the builder's items `canBeExistingPanel`, and a public line at no charge round-trips through a save at no
  charge;
  **purchased equipment** (lan only) is a third kind of line, for what we buy for a customer (the lan FAQs promise a 10% acquisition and
  stocking fee). The customer's line has one price with the fee inside it: the unit price is `Money.Round(unitCost x 1.10)` (10 is
  `QuoteCalculator.EquipmentFeePercent`, a constant, never a setting; one $400 camera kit is a $440 line), and the line total is the
  whole quantity times that price, so every amount is rounded once and the customer's quantity x price always equals the line total.
  **The quantity is whole** (1 to 9999) for that reason; cheap parts are entered as one lot on one line. The unit cost is over 0, at most
  `Money.Max`, with at most 2 decimals. The fee the admin sees (`fee` on the line, null on other kinds) is the line total less quantity x
  cost, computed on read and never stored or typed. The discount and the drops-only deposit work on the subtotal as for any line, and
  an amount over `Money.Max` once the fee is in is the same 400 "The amounts are too large.". The cost is stored in
  `quote_lines.unit_cost` (null on every other line; the check `ck_quote_lines_unit_cost` allows it only on a line with no catalog item
  that is not labor, and over 0) and returned as `unitCost` and `fee` by the detail and the calculate answer, **never** by a public
  answer, and **never copied to an invoice line**: an invoice is what the customer gets. On car a line with `equipment` is a 400 at
  `lines[i].equipment` (the builder answers `equipmentFeePercent`: 10 for lan, null for car, and the page offers the button only for a
  number); a line of two kinds, or none, is a 400 at `lines[i]`; no labor rate is needed;
  the subtotal is the exact sum of those rounded line totals; the total is the subtotal less the discount, rounded once; the deposit
  is the kind's, from the same price book as the public path (drops-only: owed over the threshold; whole-home: the whole-home
  price; a missing deposit item is the same 503 as the public quote). Validation is a 400 keyed by JSON path (`lines[2].quantity`):
  0 to 100 lines, quantity and hours over 0 and at most 9999.99 with at most 2 decimals, a discount of 0 to 100 with at most 2
  decimals (never rounded for the client), a catalog item of this site that may be a line, a labor description of 1 to 200
  characters, "The labor rate is not set." on a labor line when the site has no usable rate, and "The amounts are too large." when a
  line or the subtotal would not fit `numeric(12,2)`. The only migration is the nullable `unit_cost` column (`AddQuoteLineUnitCost`, in both business schemas, no backfill), and **no email** is queued for an admin's
  quote change (SMTP may be off, issue #15, and nothing promises one).

## Pages

- Admin (web), the quotes (`quotes/`). `/quotes` is the consultations' list again for quotes (`site`, `status` and `q` in the address,
  "Load more" through the cursor, an answer for filters the admin has since changed dropped), with the total of each row: **a quote
  with no lines is "Not priced", never $0.00**. `QuoteStatusBadge` is the status pill (Pending is the one solid pill). `/quotes/:site/:quoteNumber` has a
  status select of exactly `allowedStatuses`, the customer, what they asked for, the appointments on the quote (links to
  `/appointments/:site/:id`; the appointment page links back to the quote) and, by the API's `editable`, either the **builder** or the
  fixed lines with the reason they cannot change. The builder (`quote-builder.ts`) re-prices the quote: catalog lines (a select of
  the builder items, then a quantity), labor lines (a description and hours, the hourly rate shown from the API; no labor line can
  be added when the site has no rate), up, down and remove buttons (no drag-only control), a discount, and a totals panel. **Every
  amount shown comes from an API answer** (the saved detail while nothing has changed, then `calculate`, then the save's detail):
  the browser formats with `Intl.NumberFormat` and never adds, multiplies or rounds. The price is asked for 500 ms after the last
  change, one call per settled change, and an answer for older inputs is dropped; while there is no current answer (a line not
  finished, waiting, offline, any error, a 400) the panel says so, never $0.00 and never an older answer as current, and Save is not
  available. A save sends the status and version it saw; a 409 shows the API's sentence with a Reload button; a 400 puts its
  messages on the field of the line it is about (`lines[1].quantity`); the draft is kept through a failed save, and a new version of
  the quote with the same lines (a status move) leaves what was typed alone. The builder starts from the stored lines: a stored
  catalog line whose item can no longer be chosen keeps its place with no item and says what it was, and **only a save re-prices
  the stored lines at today's catalog prices**. A media panel the customer already has loads with its box ticked ("The customer
  already has this panel (no charge)", a checkbox on one line with its label, offered only for an item the API says
  `canBeExistingPanel`) and is sent as `existingPanel: true`, so it stays at no charge; choosing another item clears the box.
  "Add purchased equipment" (only when the builder's `equipmentFeePercent` is a number) adds a line with a description, a whole quantity
  and "Our cost for one"; a hint says the customer's price includes the fee, with the percent from the API; the priced line shows the
  customer's price, and the admin sees "Our cost $400.00 for one, fee $40.00" under it (the saved quote's fixed table says "(equipment)"
  and the same). A saved line with a `unitCost` opens as equipment; a line with no catalog item and no cost is a line whose item was
  deleted, as before.
  The totals panel says "Not priced" for the subtotal and total whenever the answer is not priced (no lines, saved or calculated),
  and still shows the deposit. The home page counts each site's Pending quotes. The site and the number in the
  address are untrusted: a site that is not `lan` or `car`, or a number that is not 8 digits, is "not found" without a call.
