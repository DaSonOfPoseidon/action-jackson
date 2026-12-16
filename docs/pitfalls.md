# Pitfalls

Classes of bug that reviews have caught here. Check every change against them, and add an entry when a review finds a new class.
Keep an entry to about 450 bytes: the class, what to check, and one "Bit:" reference.

## Read-max-then-insert numbering

The next number comes from the highest existing one, so two concurrent requests get the same number. Check that numbers come from a sequence or a unique constraint with retry. Bit: `models/Invoice.js:85-105` (the comment says atomic, but the code isn't).

## Status lists that disagree

The model enum and the admin update use different spellings or case, and the update skips validation, so invalid values get stored. Check one enum per entity and a validated write. Bit: `models/Schedule.js:86-90` vs `routes/admin-api.js:380`.

## Duplicated business calculations

Two implementations of the same price drift apart. Check that pricing has one implementation, called from every path. Bit: `routes/quotes.js:183-211` vs `routes/admin-api.js:974-1024`.

## A read endpoint with no auth

A listing route that skipped the auth middleware leaks every record's file URLs. Check every new route's auth policy, especially reads. Bit: `routes/files.js:329-331`.

## Trusting the client's file type

The MIME allowlist checks the declared type, which the client controls. Check that content is sniffed by magic bytes. Bit: `routes/files.js:19-27`.

## UI copy promising what the backend doesn't do

The form says "check your inbox for a confirmation", but no customer email is sent. Check that success and error copy matches what the API actually does. Bit: `frontend/app/(business)/get-started/page.tsx:190` vs `routes/consultations.js:286-291`.

## Derived amounts that default to zero

Converting a whole-home quote makes a $0 invoice, because the source fields don't exist for that type. Check every branch of a conversion with each source variant. Bit: `models/Invoice.js:131-156`.

## A readiness probe that passes before the real service is up

A start-up phase answers the probe too: the postgres image's temporary init server listens on the unix socket, so `pg_isready` passes before TCP is up. Check that a wait loop, compose healthcheck or CI `--health-cmd` uses the path clients use (TCP, the published port, a real query), and that nothing else can answer it earlier. Bit: `scripts/test-db.sh` (PR #8).

## Reading an .env file with a hand-written parser

`sed`/`grep` keep quotes, `export`, spaces and trailing comments that Docker Compose strips, so the script checks a different value than the containers get, and `""` passes an emptiness check. Check that scripts read variables through Compose (`deploy/pc/env-lib.sh`). Bit: `deploy/pc/garage-init.sh` (PR #11).

## A shared failure charged to one queued item

A worker counts an outage (connection, login, sender, configuration) as a retry of the item it was handling, so a long outage permanently fails the oldest items. Check that a failure true of every item stops the batch and never uses an item's retry budget, and that only item-specific failures do. Bit: `server/src/ActionJackson.Api/Email/EmailSenderService.cs`.

## A time bound that is assumed, not enforced

A lease is validated against a library's per-step timeout, so the whole operation can outlive it and a second worker repeats the work. Check that the bound has its own deadline (`CancelAfter`), that the setting is validated against it plus the time to record the result, and that a test cuts off a call that never returns. Bit: `server/src/ActionJackson.Api/Email/EmailSenderService.cs` (PR #18).

## Tests that share a database and depend on their order

Tests of one class share a database (`IClassFixture<TestDatabase>`) and xUnit doesn't fix their order, so one that edits seeded rows breaks another. Check that a test which changes rows others read has its own class or database, and that inserts use a date or key nothing else uses. Bit: `server/tests/ActionJackson.Data.Tests/AvailabilitySeedTests.cs`.

## A query window built from a date before the date is checked

`date.AddDays(-1)` runs before the rules check the date, so `0001-01-01` or `9999-12-31` overflows and answers 500 instead of 400. Check that every request date is compared with its allowed range before any arithmetic, lock or query uses it. Bit: `server/src/ActionJackson.Api/Business/AppointmentBooking.cs`; the edge's queue row took `EndsAt` of `9999-12-31` before its rules ran (PR #139).

## A receipt checked under some locks but not the one that orders its requests

Two requests with one idempotency key but different emails take different locks, so the second gets a 409 from the first's rows instead of its receipt. Check that the key has its own lock, that all locks are taken in one order (email, key, day), and that the receipt is looked up again after it. Bit: `server/src/ActionJackson.Api/Business/AppointmentBooking.cs`.

## A cache validator or key folded from several parts into one number

Combining fields with xor or addition (`mtime ^ length`) gives two different files the same ETag, so a changed file answers 304. Check that a validator or key keeps its parts separate (`<mtime ticks>-<length>`), and that a test feeds it a pair that collides under the naive form. Bit: `server/src/ActionJackson.Edge/Sites/SiteFiles.cs` (PR #25).

## A test host that is on https when the deployed hop is plain http

TLS ends before the API, so a check on `Request.IsHttps` (antiforgery, Secure cookies) passes on an `https://` test host and fails deployed. Check that such tests use http with the edge's headers, and that a scheme header is trusted only with a valid `X-Edge-Key` and exactly the value the edge sends. Bit: `server/src/ActionJackson.Api/Admin/AdminAuthExtensions.cs` (PR #45).

## A page built from several queries with no snapshot

Separate queries under read-committed each see a different moment, so a page can show a Paid invoice with a balance. Check that a read made of several queries runs in one snapshot (`ReadSnapshot.ExecuteAsync`), and that a test commits a change from a second connection between two of them. Bit: `server/src/ActionJackson.Api/Admin/InvoiceAdmin.cs` (PR #57).

## A foreign-key refusal caught by the wrong SQLSTATE

`ON DELETE RESTRICT` raises `23001`, not `23503`, so a 409 mapper that tests one code answers 500 in a race. Check that it knows both codes and walks the whole `InnerException` chain, or better, that both writers take one lock in the same order. A race test also asserts no `core.server_errors` row. Bit: `server/src/ActionJackson.Api/Admin/CatalogAdmin.cs` (issue #63).

## A sanitiser that overrides one renderer of a library that has several paths to the output

Escaping only the `html` renderer misses others: marked 18 emits the text after an inline `<code>`, `<kbd>`, `<pre>` or `<script>` tag unescaped. Check that the text, code, link and image renderers all escape, with a test that puts raw HTML after each special tag. Bit: `apps/web/scripts/blog.mjs`.

## A "this chunk holds none of the lazy page" claim that is not tested

A route table imports a constant from a lazy page's module, so the bundler puts the whole page in the initial script. Check that a promise about the initial bundle is a test of the build output (the entry script and its static imports), and that the route table imports only small modules. Bit: `apps/web/projects/main/src/app/app.routes.ts`.

## An e2e test that counts the content the documented workflow adds

A spec asserts exactly one post, so the first real post turns CI red; a substring match on the markup passes on a `22` in a class name. Check that expected counts come from the listing the page uses, and that a fact is looked for in visible text only it can satisfy. Bit: `apps/web/e2e/main.spec.ts`.

## A content pipeline that accepts what the build or the policy does not deliver

An author can write what the site can't serve: an image the build never copies, a remote picture the CSP blocks, a stripped checkbox, a fragment link the base turns into the hub. Check that each allowed construct has a test that follows it to the output, and that the rest is refused at build time, naming the file. Bit: `apps/web/scripts/blog.mjs`.

## Published copy that describes the data collected with less than the code stores

A post says what a feature keeps but leaves out a referrer host or a user-agent string. Check every sentence about stored data against `docs/reference/telemetry.md`, and that it lists every kind of record. Bit: `apps/web/projects/main/content/blog/rebuilding-actionjacksoninstalls.md`.

## A process doc that promises a step its configuration does not run

A rules doc described steps that `AGENTS.md` › `## PR loop`, what the loop reads, had no setting for. Check that every promised step is a setting or instruction the loop reads, that "exactly one of" rules have a precedence order, and that "first match wins" and "every issue" hold for every label family and filer. Bit: `docs/labels.md` (PR #81).

## A check on the latest item of a list that the API caps

`gh issue list --json comments` returns only the first 100 comments, so "the latest" is comment 100 on a longer issue. Check that a "latest" or "every" read asks for the end (GraphQL `last: 1`) or pages, and that a fixed `first: N` is guarded by `totalCount`. Bit: `docs/labels.md` › Triage (PR #81).

## An in-flight write that navigates after its page is gone

An admin saves, then follows a link before the answer comes, and the old page's `router.navigate` still pulls them away. Check that a page that awaits a write and then navigates or sets state invalidates pending calls in `DestroyRef.onDestroy`, and that a spec destroys the fixture with the request open. Bit: `apps/web/projects/admin/src/app/vehicle-prices/vehicle-price-page.ts` (PR #92).

## A signed number typed into a field with a keypad that has no minus key

`inputmode="numeric"` shows an iOS digit pad with no minus key, so a phone user can't type -30. Check that every field whose range includes negatives uses `inputmode="text"` (or none), with a spec; others may keep `numeric` or `decimal`. Bit: `apps/web/projects/admin/src/app/vehicle-prices/vehicle-price-page.ts`.

## A value the page cached that the server recomputes at write time

A page caches a derived value (an install's length) that the API reads again in every write, so after an admin edit each retry is refused. Check that the page asks again after any refusal that depends on it, that a changed answer drops the choices made from the old one, and that a spec gives a different second answer. Bit: `apps/web/projects/car/src/app/forms/booking-form.ts`.

## A snapshot cut at the window of the day it was made, used after the window has moved

The offline export held blackout dates and bookings only up to that day's window, so days reached later looked open. Check that a snapshot read later has no upper bound on data a later "now" reaches (or that the reader treats uncovered dates as unavailable), with a test that moves the clock past the export. Bit: `server/src/ActionJackson.Api/Offline/EdgeSnapshotEndpoint.cs`.

## Text moved between files by line number

A script cuts a doc at line numbers, so a heading lands in the middle of a bullet, and a "below" or "above" points at text that is now in another file. Check that no section starts or ends inside a sentence or bullet, and that every "above" and "below" still has its target in the same file. Bit: `server/AGENTS.md` (PR #127).

## An untrusted JSON document read by hand that expects only the parse error

`JsonDocument.Parse` accepts a lone surrogate (`"\ud800"`), then `JsonProperty.Name` or `GetString()` throws `InvalidOperationException`, so a catch for `JsonException` alone gives a 500. A body nested 64 deep parses, but is over the serializer's limit once wrapped in an answer. Check that hand reads catch both exceptions, that a stored document is shown under a lower depth limit, and that a test sends a lone surrogate in a name and a value, a non-object root and a document at the limit. Bit: `server/src/ActionJackson.Api/Business/OfflineReplays.cs`.
