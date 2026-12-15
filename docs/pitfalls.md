# Pitfalls

Classes of bug that reviews have caught here. Check every change against them, and add an entry when a review finds a new class.

## Read-max-then-insert numbering

The next number comes from the highest existing one, so two concurrent requests get the same number. Check that numbers come from a sequence or a unique constraint with retry. Bit: `models/Invoice.js:85-105` (the comment says atomic, but the code isn't).

## Status lists that disagree

The model enum and the admin update use different spellings or case, and the update skips validation, so invalid values get stored. Check one enum per entity and a validated write. Bit: `models/Schedule.js:86-90` vs `routes/admin-api.js:380`; `models/Invoice.js:29-33` vs `routes/admin-api.js:513`.

## Duplicated business calculations

Two implementations of the same price drift apart. Check that pricing has one implementation, called from every path. Bit: `routes/quotes.js:183-211` vs `routes/admin-api.js:974-1024`.

## A read endpoint with no auth

A listing route that skipped the auth middleware leaks every record's file URLs. Check every new route's auth policy, especially reads. Bit: `routes/files.js:329-331`.

## Trusting the client's file type

The MIME allowlist checks the declared type, which the client controls. Check that content is sniffed by magic bytes. Bit: `routes/files.js:19-27`.

## UI copy promising what the backend doesn't do

The form says "check your inbox for a confirmation", but no customer email is sent. Check that success and error copy matches what the API actually does. Bit: `frontend/app/(business)/get-started/page.tsx:190` vs `routes/consultations.js:286-291`.

## Derived amounts that default to zero

Converting a whole-home quote makes a $0 invoice, and the description reads "undefined Package Installation", because the source fields don't exist for that type. Check every branch of a conversion with each source variant. Bit: `models/Invoice.js:131-156`.

## A readiness probe that passes before the real service is up

A wait loop or healthcheck asks the service in a way that a start-up phase also answers, so it reports ready too early and the next step fails. The postgres image runs a temporary init server that listens only on its unix socket, so `pg_isready` over the socket passes before the real server accepts TCP connections. Check that the probe uses the same path the clients use (TCP, the published port, a real query or request), and that nothing else can answer it earlier. Compose healthchecks and CI service `--health-cmd` options are the usual places. Bit: `scripts/test-db.sh:19` and the CI postgres service in `.github/workflows/ci.yml` (PR #8).

## Reading an .env file with a hand-written parser

A script reads `.env` with `sed`/`grep`, so quotes, `export`, spaces and trailing comments stay in the value, while Docker Compose strips them. The script then checks or imports a value (`"abc"`) that differs from the one the containers get (`abc`), and a quoted empty value (`""`) passes an emptiness check. Check that scripts read variables through Compose (`deploy/pc/env-lib.sh`), not their own parser. Bit: `deploy/pc/garage-init.sh` and `scripts/deploy.sh` (PR #11).

## A shared failure charged to one queued item

A background worker counts a retry against whichever queued item it was handling when the shared dependency failed (the SMTP login, the sender address, the database), and gives up on the item after N tries. A long outage or one wrong setting then permanently fails the oldest items, which depends only on queue position, and fixing the setting cannot bring them back. Check that a failure true of every item (connection, login, sender, configuration) stops the batch, never moves an item to its terminal failed state and never counts against its retry budget (an outage that burns the oldest item's tries leaves it one ordinary error from failing), and that only item-specific failures (a refused recipient, an unbuildable message) do. Bit: `server/src/ActionJackson.Api/Email/EmailSenderService.cs` (PR for unit 6, found by the review gate).

## A time bound that is assumed, not enforced

Code or a setting is validated against "the longest one operation can take" (a claim lease against a send), but that figure comes from a library's per-step timeout (MailKit's 30 s applies to each network operation, not to connect, login and send together), so the real duration is unbounded. A slow dependency then outlives the lease or lock, and a second worker repeats the work (a duplicate customer email). Check that every bound another setting relies on is enforced by a deadline of its own (a linked `CancellationTokenSource` with `CancelAfter`), that the setting is validated against that deadline plus the time to record the result, that a test cuts off a send that never returns, and that a deadline expiring in the connect phase is classified like any other connect failure (not as a slow row). Bit: `server/src/ActionJackson.Api/Email/EmailSenderService.cs` (PR #18, found by Codex and the review gate).

## Tests that share a database and depend on their order

Tests of one class share one test database (`IClassFixture<TestDatabase>`), and xUnit does not fix the order of the tests in a class. One test edits or deletes seeded rows while another asserts they are as seeded, so each passes alone and one fails depending on the order. Check that a test which changes rows the other tests of its class read (seeded rules, a catalog item, a shared date) lives in a class of its own, or in a database of its own, and that tests which book or insert use a date or key nothing else in the class uses. Bit: `server/tests/ActionJackson.Data.Tests/AvailabilitySeedTests.cs` (unit 8, found by the review gate).

## A query window built from a date before the date is checked

A handler adds days around a request date to build a query window (`date.AddDays(-1)`, the next day plus one) and only then asks the rules whether the date is allowed. A date at the end of the calendar (`0001-01-01`, `9999-12-31`) passes the shape check, overflows the arithmetic and answers 500 instead of 400. Check that every date from the request is compared with its allowed range, with the injected clock, before any arithmetic, lock or query is built from it. Bit: `server/src/ActionJackson.Api/Business/AppointmentBooking.cs` (unit 8, found by Codex).

## A receipt checked under some locks but not the one that orders its requests

Two requests with one idempotency key but different emails take different email locks, so the second is decided on the first one's uncommitted rows (a taken slot: 409) instead of finding its receipt (replay or 422). Check that the key has a lock of its own, taken in the one agreed order (email, key, day) so no two requests wait on each other in opposite orders, and that the receipt is looked up again after it. Bit: `server/src/ActionJackson.Api/Business/AppointmentBooking.cs` (unit 8, found by Codex).

## A cache validator or key folded from several parts into one number

An ETag, cache key or lookup key is built by combining fields with xor or addition (`mtime ^ length`). Different inputs then give the same value: a 1000-byte file at 1700000000 and a 980-byte file at 1700000060 both give the same tag, so a changed file answers a conditional request with a 304 and the browser keeps the old copy. Check that every validator or key keeps its parts separate (`<mtime ticks>-<length>`, a tuple, a delimited string) and that a test feeds it a pair that collides under the naive combination. Bit: `server/src/ActionJackson.Edge/Sites/SiteFiles.cs` (PR #25, found by Codex).

## A test host that is on https when the deployed hop is plain http

TLS ends at Cloudflare and at the edge, so the API sees plain http, and a framework check on `Request.IsHttps` (the antiforgery service refuses to issue a Secure cookie on an http request) fails there although it passes in a test host whose base address is `https://`. Check that an integration test of anything that depends on the scheme (Secure cookies, antiforgery, redirects, absolute URLs) reaches the real host the way the deployed hop does, over http with the edge's headers, and that a scheme told by a header is trusted only on a request with a valid `X-Edge-Key`, with exactly the one value the edge sends. Bit: `server/src/ActionJackson.Api/Admin/AdminAuthExtensions.cs` (PR #45, found by Codex).

## A page built from several queries with no snapshot

A detail or list handler reads a row, then its children, then a sum, as separate queries under the default read-committed isolation, so each sees the rows as they are when it runs. A writer that commits between two of them gives a page that never existed: a Paid invoice with a positive balance and `canRecordPayment: false`, or a ledger that does not add up to the paid amount. Check that a read assembled from more than one query runs in one snapshot (`ReadSnapshot.ExecuteAsync` in Data, a repeatable-read transaction), and that a test commits a change from a second connection between two reads. Bit: `server/src/ActionJackson.Api/Admin/InvoiceAdmin.cs` (PR #57, found by Codex).

## A foreign-key refusal caught by the wrong SQLSTATE

A handler maps "the database refused this row" to a 409 by testing for `23503` (foreign_key_violation). A delete of a row that another table still points at, through a key declared `ON DELETE RESTRICT`, is reported by Postgres as `23001` (restrict_violation) instead, so the catch misses it and the request ends as a 500 whenever a concurrent writer adds the reference between the check and the delete. The error may also arrive wrapped, so a test of only the first inner exception can miss it too. Check that a mapper for a constraint refusal knows every code the constraint's action can raise (`23503`, `23001`) and walks the whole `InnerException` chain, and better, that the two writers take one lock in the same order so the refusal cannot happen. A repeated race test must also check that no `core.server_errors` row was written. Bit: `server/src/ActionJackson.Api/Admin/CatalogAdmin.cs` (`RemoveAsync` against `ReplaceComponentsAsync`, issue #63).

## A sanitiser that overrides one renderer of a library that has several paths to the output

A Markdown or template pipeline escapes raw HTML by overriding the one renderer that handles an HTML token, and the library prints some other token raw. marked 18 keeps the text after an inline `<code>`, `<kbd>`, `<pre>` or `<script>` tag as typed (`escaped: true`) and its default `text` renderer then emits it unescaped, so `<code>a <img src=x onerror=1 </code>` comes out with a live tag. Check that a content pipeline's escaping is tested with raw HTML placed after each of the library's special tags, and that the text, code, link and image renderers all escape, not only `html`. Bit: `apps/web/scripts/blog.mjs` (PR for the main site's blog).

## A "this chunk holds none of the lazy page" claim that is not tested

A route table imports a constant from the module that also holds a lazy page's text, so the bundler puts the whole module, the page's prose included, in the initial script, and a comment or AGENTS.md says the opposite. Check that a promise about what an initial bundle holds is a test of the build output (the entry script and its static imports, not `import()`), and that the route table imports only small modules. Bit: `apps/web/projects/main/src/app/app.routes.ts` and `data/copy.ts`.

## An e2e test that counts the content the documented workflow adds

A spec asserts exactly one post, one article or a sitemap of fixed routes, while the contributor guide says to add a post by writing a file, so the first real post turns CI red, and a substring assertion on the whole page's markup passes on an unrelated `22` in a class name. Check that a test of content-driven pages derives its expected counts from the same listing the page uses (or asserts at least the known item), and that a fact is looked for in the text a reader sees, in a sentence that only the fact can satisfy. Bit: `apps/web/e2e/main.spec.ts`.

## A content pipeline that accepts what the build or the policy does not deliver

A pipeline lets an author write something the rest of the system cannot serve: an image path the build never copies (angular.json lists one file), a remote picture the CSP blocks, a task list whose checkbox the sanitizer strips, a table with no style, a fragment link that the page's base turns into the hub. The author sees it build, and the reader sees a broken page. Check that each construct the pipeline lets through has a test that follows it to the output (the file exists in the build, the element survives the sanitizer, the page does not scroll), and that the rest is refused or turned into text at build time, naming the file. Bit: `apps/web/scripts/blog.mjs`, `apps/web/angular.json`.

## Published copy that describes the data collected with less than the code stores

A page or post summarises what a feature keeps ("the page, a device class and the country") while the endpoint also stores a referrer host and, for errors, a user-agent string, so the public statement understates it. Check that every sentence about stored data is compared with the endpoint's rules in `docs/reference/telemetry.md` (what is stored, and what never is), and lists every kind of record. Bit: `apps/web/projects/main/content/blog/rebuilding-actionjacksoninstalls.md`.

## A process doc that promises a step its configuration does not run

A rules doc said the PR loop re-checked a fallback label at Pick, triaged first and ordered work around the plan's units, while AGENTS.md › `## PR loop` (what the loop actually reads) had no such setting yet, and its skip labels hid the very issues the doc said were re-checked. Check that every step a process doc promises is a setting or instruction the loop reads, that each set of "exactly one of" rules has a precedence order, and that a "first match wins" or "every issue" claim holds for every label family and every filer (the issue forms, the gate's and Codex's P3 filers). Bit: `docs/labels.md` (PR #81, three gate rounds).

## A check on the latest item of a list that the API caps

A command took an issue's "latest" comment from `gh issue list --json comments`, which fetches only the first 100 comments and does not page them, so on a longer issue it judged comment 100. Check that a "latest" or "every" read of a nested list asks for the end directly (GraphQL `last: 1`) or pages through it, and that a fixed `first: N` is either guarded by its `totalCount` or cannot be reached. Bit: `docs/labels.md` › Triage (PR #81).

## An in-flight write that navigates after its page is gone

An admin page guards a save, a delete or a create with a run counter that only a newer load bumps, and does not bump it when the component is destroyed. An admin who presses Save or Delete and then follows a link before the answer comes still gets the page's `router.navigate` when the answer arrives: a create redirects them to the new entry, a delete sends them back to the list, from whatever page they went to. Check that a page whose handler awaits a write and then navigates, or sets state, invalidates its pending calls in `DestroyRef.onDestroy` (as `vehicle-prices/vehicle-price-page.ts` does), and that a spec destroys the fixture with the request still open and asserts the navigation does not happen. Bit: `apps/web/projects/admin/src/app/vehicle-prices/vehicle-price-page.ts` (PR #92, found by Codex); the same pattern is still in the other admin pages (`catalog/catalog-item.ts` and others).

## A signed number typed into a field with a keypad that has no minus key

A field that takes a negative number (an adjustment of -30 minutes) is given `inputmode="numeric"` or `type="number"`-style hints, which on iOS show a digit pad with no minus key, so a phone user cannot type the sign and the form is half unusable. Check that every field whose valid range includes negative numbers uses `inputmode="text"` (or none) and that a spec asserts it, and that a field that cannot be negative may keep `numeric` or `decimal`. Bit: `apps/web/projects/admin/src/app/vehicle-prices/vehicle-price-page.ts` (the install time adjustment, found by the review gate).

## A value the page cached that the server recomputes at write time

A page asks the API for a derived value once (a car install's length for a quote, the open times that follow from it), caches the answer for the inputs that asked, and never asks again, while the API reads the value again inside every write. When the underlying data changes between the two (an admin edits the install times, a vehicle entry), the write is refused or books something other than what the page showed, and a retry with the same cached value is refused again. Check that a page which shows a derived value the server recomputes asks for it again after any refusal of the write that depends on it (a taken time, a 409, a 400 on the time), that a changed answer drops the choices made from the old one, and that a spec answers the second call with a different value. Bit: `apps/web/projects/car/src/app/forms/booking-form.ts` (the install length, found by the review gate).

## A snapshot cut at the window of the day it was made, used after the window has moved

An export for a fallback (the offline snapshot for the edge) holds the blackout dates and booked times only up to today plus the booking window, as read when it was made. It is used later, while the PC is down, when the window has moved on and reaches days that were past its edge: those days look open (a blackout date and a booking that exist are not in it), and the edge offers a start that the API would refuse. Check that a snapshot read for later use has no upper bound on data that a later "now" will reach (or carries the date it covers and the reader treats later dates as unavailable), and that a test sets the clock a day or two after the export and compares the offline answer with the live endpoint's for the days that were outside the window when it was made. Bit: `server/src/ActionJackson.Api/Offline/EdgeSnapshotEndpoint.cs` (the edge snapshot, found by the review gate).
