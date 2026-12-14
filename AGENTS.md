# AGENTS.md

## Code Review Rules

Codex's PR review and the pre-push review gate both follow this section. Rate every finding on this scale:

- **P0**: data loss, a security hole, or a change that breaks the main path for everyone. Never merge.
- **P1**: wrong behaviour on a real path, untrusted input that can be misparsed, a broken project invariant
  (below), or a doc that would lead a user to do something harmful.
- **P2**: an edge case that breaks (0, max, max+1, empty, error paths), a doc or comment promise the code
  doesn't keep, a test that can pass while the code is wrong, or CI/script behaviour that differs from its
  description.
- **P3**: a minor issue a strict reviewer might still flag. The gate files its P3s as follow-up issues.
  A Codex P3 is filed too, unless the round already needs another review; then it is fixed in that round.

Every finding needs a concrete failure scenario (input or state → wrong result). Don't flag style, naming,
or anything CI already checks (formatting, lints, tests).

### Project invariants

The repo is moving from Next.js + Express + Mongo to Angular + ASP.NET Core + Postgres (issue #1; the design is in
`docs/superpowers/specs/2026-11-19-split-subdomains-design.md`). Rules 1–9 apply to the new code under `server/`,
`apps/web/`, `contracts/` and `deploy/`.

1. **Untrusted input:** request bodies, query strings, route values, the `Host` header, every other header, and
   uploaded files. The API trusts `X-Client-IP` only on a request with a valid `X-Edge-Key`. The edge strips both
   headers from inbound requests and sets its own. An upload's type comes from its magic bytes, never from the
   client's MIME header or file name.
2. **Site isolation:** a request for one site (lan, car) never reads or writes another site's schema. Every
   business query goes through that site's `BusinessDbContext`. An admin list may read several sites, each through its own
   `BusinessDbContext`; every write names one site in its route.
3. **Admin endpoints** require the auth cookie and antiforgery. Cloudflare Access is defense in depth, never the
   only check.
4. **Money and numbers:** money is `decimal`, rounded once, away from zero, to cents. Never `double` or `float`.
   Document numbers (invoice, quote, request) come from a DB sequence or a unique constraint with retry, never
   read-max-then-insert.
5. **Status values** come from the shared enums only: no free strings and no case variants. An update validates
   the value before it is written.
6. **Public pages** never depend on the API at request time. They are prerendered and served by the edge, and their
   forms show the offline notice when the API is down.
7. **Accessibility:** every text/background token pair meets WCAG AAA (≥ 7:1, or ≥ 4.5:1 for large text). A
   checkbox and its label are on the same line.
8. **Routing:** an unknown host falls back to the main site. Every redirect is a 301 that keeps the path and query.
9. **Secrets** live only in a gitignored `.env`: never in compose, code, `contracts/` or the Angular bundle, and
   never a framework default. Compose files follow `/srv/CLAUDE.md`: `restart: unless-stopped`, memory caps,
   monitoring and WUD labels, healthchecks built from tools in the image, and a literal `$` written as `$$`.
10. **Legacy code is frozen:** `frontend/`, `server.js`, `routes/`, `models/`, `middleware/`, `services/`,
    `config/` and `tests/` get no new features. They are deleted in the last unit of #1. A finding in legacy
    code that a PR didn't touch is out of scope.
11. **Commits:** Conventional Commits (`feat:`, `fix:`, `chore:`, `docs:`, `refactor:`, `test:`, `ci:`), with an
    optional scope. Only the last unit of #1 says `Fixes #1`.

### Known pitfalls

Classes of bug past reviews caught here are in [`docs/pitfalls.md`](docs/pitfalls.md); check every change
against them.

### Known false positives

Findings past reviews raised that were judged wrong are in [`docs/false-positives.md`](docs/false-positives.md);
the gate shows them to its reviewers. Add an entry when a finding is answered "not valid" or waived.

### Issue labels

Every open issue's type, priority, area, status and launch labels follow [`docs/labels.md`](docs/labels.md). The launch
labels decide what is fixed now, before the cutover of #1 (go-live) and after it.

## PR loop

- checks: `scripts/check.sh`
- ready label: `status:ready`
- skip labels: `status:blocked, launch:after`
- priority labels: `launch:now, launch:before, priority:p0, priority:p1, priority:p2, priority:p3`
- merge: yes
- triage: before starting a unit or picking an issue, triage every untriaged issue (`docs/labels.md` › Triage). While
  the master plan of #1 exists, work the open `launch:now` issues before its next unit, and the open `launch:before`
  issues after the last unit that comes before the Cutover (unit 22), which waits until none is open. The last unit of
  #1 (unit 23, after the Cutover) takes `launch:after` out of the skip labels

## Purpose

Provide structured instructions and conventions for both human contributors and automated/AI agents interacting with the Action Jackson codebase. The goal is safe, incremental, observable, and reversible changes while preserving dual-domain semantics (branding vs. portfolio).

## 1. Project Layout (High Level)

```
server.js              — Express API server (port 3001)
routes/                — HTTP route modules (10 files):
  home.js              — Services/testimonials API
  auth.js              — Admin login/logout, JWT management, CSRF
  admin-api.js         — Admin dashboard API (JWT-protected)
  scheduling.js        — Appointment booking with conflict detection
  quotes.js            — Quote creation with equipment catalog
  invoices.js          — Invoice CRUD with quote integration
  files.js             — File management with MinIO/S3
  estimates.js         — Cost items lookup with labor rates
  consultations.js     — Consultation request handling
  shared.js            — Shared service definitions
models/                — Mongoose schemas (10 models):
  Service.js           — Service offerings
  Schedule.js          — Appointments with business hours validation
  Quote.js             — Quotes with equipment and pricing
  Invoice.js           — Invoices with auto-generated numbers
  Testimonial.js       — Customer testimonials
  Attachment.js        — File metadata with S3 integration
  Admin.js             — Admin accounts with bcrypt and lockout
  CostItem.js          — Equipment/service catalog with BOM
  ConsultationRequest.js — Consultation inquiries
  Setting.js           — Global settings singleton (labor rate)
middleware/            — Auth and file access control:
  auth.js              — JWT/session auth, CSRF, role-based access
  fileAuth.js          — File access permissions and size limits
services/              — Business logic:
  fileStorage.js       — MinIO/S3 file storage service
config/                — Configuration:
  storage.js           — MinIO client setup
frontend/              — Next.js 14 application:
  middleware.ts         — Domain routing + admin JWT auth
  app/(business)/      — Business site pages
  app/portfolio/       — Portfolio pages
  app/admin/           — Admin dashboard pages
  components/          — React components (admin, portfolio, sections, ui, icons, layout)
  lib/                 — API clients, types, validation, auth context
  data/                — Static JSON (projects, resume, skills)
  __tests__/           — Vitest + React Testing Library tests
tests/                 — Backend Jest + Supertest tests (10 files)
docker-compose.yml     — 3-service orchestration (mongo, api, frontend)
server/                — ASP.NET Core (new stack): src/ActionJackson.{Api,Core,Data,Edge}, tests/
  src/ActionJackson.Edge — the Pi's web tier: host routing, redirects, site files, the /api proxy
apps/web/              — Angular workspace: apps main, lan, car, dev (prerendered) and admin (client-rendered), library shared
contracts/             — files shared by the API, the edge and the Angular apps (lan-options.json, sites.json)
deploy/                — pc/ (api, postgres, redis, garage), pi/ (the edge)
.env                   — Environment configuration (not checked in)
```

## 2. Build / Dev / Test Commands

`scripts/check.sh`: every check for the stacks in this checkout. The PR loop, CI and humans all run this.

### Backend (root directory)
- `npm install` — install backend dependencies
- `npm start` — launch API server (port 3001)
- `npm run dev` — launch with nodemon auto-restart
- `npm test` — run backend test suite (10 test files) - **REQUIRED before commits**

### Frontend (`/frontend/`)
- `cd frontend && npm install` — install frontend dependencies
- `cd frontend && npm run dev` — Next.js dev server (port 3000)
- `cd frontend && npm run build` — production build
- `cd frontend && npm run lint` — ESLint
- `cd frontend && npm test` — Vitest test suite (5 test files)

### Server (.NET, in Docker)
- `scripts/dotnet.sh build server/ActionJackson.slnx` — build the solution
- `scripts/dotnet.sh test server/ActionJackson.slnx` — run the server tests
- `scripts/dotnet.sh format server/ActionJackson.slnx` — format the code
- `scripts/test-db.sh up` — start the throwaway Postgres (`aj-testdb`) that the data tests use; `scripts/test-db.sh down`
  removes it. `scripts/check.sh` starts it, and `scripts/dotnet.sh` joins its network and sets `TEST_DATABASE_URL`. Without
  it the database tests are skipped locally. In CI (`CI=true`) a missing database fails them.
- `scripts/test-s3.sh up` — start the throwaway Garage (`aj-tests3`, the image of `deploy/pc/compose.yml`, one node, a bucket and a
  random key made with the container, on the same network as `aj-testdb`) that the storage tests use; `env [host]` prints the
  `TEST_S3_*` lines (`host`: the container's address, for a process on the host, as in CI) and `down` removes it. `scripts/check.sh`
  starts it, and `scripts/dotnet.sh` passes the values on. Without it the `S3AttachmentStore` tests are skipped locally; in CI
  (`CI=true`) a missing Garage fails them. The endpoint tests use an in-memory store and need no Garage.
- `Api.Tests` builds a whole application per test class, and docker-mem-guard's default 1 GiB cap was no longer enough for it (it
  peaked near 1 GiB with 830 tests, and the host crashed once the invoice classes were added), so `scripts/dotnet.sh` gives its
  container 3g, no swap (`AJ_DOTNET_MEMORY` overrides it; it peaked at 1.95 GiB with 1560 tests and 2g was killed by the OOM killer). Keep a new admin test class on `SharedAdminHost`; the invoice classes are
  one xunit collection (`InvoiceCollection`) sharing one host.
- `Edge__Key` (`EDGE_KEY` in `deploy/pc/.env`) is a secret of at least 32 characters, shared with the edge. The API trusts
  `X-Client-IP` only on a request carrying it in `X-Edge-Key`. Unset, nothing forwarded is trusted; set but shorter than 32,
  startup fails. It has no default: generate it with `openssl rand -hex 32`, and never commit it.
  The edge also sends `X-Client-Proto` (`https` on the tunnel listener, `http` on the LAN one, never copied from the client),
  because the hop to the API is plain http and the framework refuses to issue a Secure antiforgery cookie on an http request.
  The API sets the request's scheme to https only on a request with a valid key and exactly the value `https`.
  The edge sends `X-Client-Country` too, from Cloudflare's `CF-IPCountry`, and only on the tunnel listener (the LAN one never has a
  country): exactly one value of two ASCII letters, upper-cased, and not `XX` (unknown) or `T1` (Tor). A client's own `CF-IPCountry` and
  `X-Client-Country` are dropped. The API reads it (`context.GetClientCountry()`) only on a request with a valid key, and only two
  letters `A-Z` that are not `XX`; the header is removed from every request afterwards.
- The telemetry beacon (`Telemetry/BeaconEndpoint.cs`; the rules are Core's `Telemetry/`): `POST /api/{site}/beacon` for the sites `main`,
  `lan`, `car` and `dev`, exactly and in lower case (anything else is a 404), mapped for all four whatever `MapPublicForms` maps. It is public
  and only writes: a valid request is a **204 with no body, no `Set-Cookie` and `Cache-Control: no-store`**, and no answer carries a cookie: the admin's cookie authentication never runs for it (`NoCookieAuthentication` endpoint metadata, read by `UseAdminAuth`),
  so a beacon that carries `__Host-aj-admin` does not renew, clear or read it.
  The rate limit is `beacon`, 60 a minute per client IP. The body is at most 16 KiB (a 413), `application/json` or `text/plain` (what
  `navigator.sendBeacon` sends with a string; anything else is a 415) and is `{ "events": [ ... ] }` of 1 to 20 events, each one of
  `{ "type": "view", "path", "referrer"? }`, `{ "type": "vital", "path", "metric", "value" }` or `{ "type": "error", "path", "name",
  "message", "stack"? }`. A `path` starts with exactly one `/`, has no `?` or `#`, no control character, and is at most 512 characters.
  `metric` is exactly `LCP`, `INP`, `CLS`, `FCP` or `TTFB`; `value` is 0 or more and at most 600000 (100 for `CLS`), stored rounded once to
  3 decimals, away from zero. An error's `name` (100), `message` (500) and `stack` (4000) are **cut, not refused**, with control characters
  other than newline and tab removed. A bad event makes the whole request a 400 `ValidationProblem` keyed by JSON path (`events[3].metric`).
  **What is stored:** a view keeps the site, the path, the referrer's **host only** (lower case, http or https, and nothing for one that
  does not parse, is another scheme or is one of the site's own hosts from `contracts/sites.json`), the country (the edge's, or null), a
  **device class** (`bot`, `mobile`, `tablet`, `desktop` or `other`, from the `User-Agent` on the server; `DeviceClass`) and the time; a
  vital keeps the site, path, metric and value. **Never stored or set:** an IP address, a cookie, a client id, the raw `User-Agent` of a view
  or vital, a query string. A `bot` gets the 204 and nothing is written for any event. Views and vitals go through a bounded channel and a
  background writer (`TelemetryQueue`, `TelemetryWriter`, on the same `BatchQueue`/`BatchWriter` as the request metrics): a full queue
  drops rows and never slows a request. A browser error is an upsert into `core.client_errors` (source `Browser`, `url` the path, the
  `User-Agent` cut to 512) written at once under the server error recorder's 2 second limit, grouped by `BrowserErrorFingerprint` (the
  site, the name, the message with digits, hex runs of 8 or more and UUIDs masked, and the first stack frame's function and file without
  line, column or query); a failure is logged and the answer is still 204. No page depends on the beacon (invariant 6). A server error's
  `site` is now set from the route value `site`, or from the route's own `/api/{site}/` text, when it is one of the four keys.
- Retention (`Telemetry/RetentionService.cs`, a hosted service): 30 seconds after the API starts (`Telemetry:RetentionStartDelay`, after the
  migrations) and then every 24 hours it deletes, in batches of 5000 rows (`Telemetry:DeleteBatchSize`) per statement, rows **older than**
  (a boundary row is kept): `page_views`, `web_vitals` and `request_metrics` with `at` before now less `Telemetry:RetentionDays` (default
  **183**, six months; 7 to 3650, else startup fails); `client_errors` and `server_errors` whose `last_seen` is that old; `email_outbox`
  rows that are `Sent` with `sent_at` older than `Telemetry:SentEmailDays` (30); and `edge_receipts` older than `Telemetry:ReceiptDays`
  (30; a client retries within minutes). **Never** `audit_log`, and never a `Pending` or `Failed` email. Each table is its own step, so a
  failure in one is logged and the rest still run, and it is tried again at the next run; it never stops the API. The time is the app's
  `TimeProvider`. The indexes it uses are `ix_page_views_site_at`, `ix_web_vitals_site_at`, `ix_request_metrics_at`,
  `ix_client_errors_last_seen`, `ix_server_errors_last_seen`, `ix_email_outbox_status_sent_at` and `ix_edge_receipts_created_at`.
- Edge snapshot (`Offline/EdgeSnapshotEndpoint.cs`; the contract is Core's `Offline/EdgeSnapshot.cs`): `GET /internal/edge/snapshot` is what the
  edge answers the public reads from while the PC is down (the edge's half is in "Deploy (edge, Pi)": it fetches this and keeps it). **Who may ask:** only a request
  with exactly one valid `X-Edge-Key` (`context.IsFromEdge()`, the middleware's `FromEdge`). Anything else (no key, a wrong or empty one, two
  keys, a request when `Edge:Key` is unset, any method) is a **404 that reads nothing**, the same answer as a path that is not mapped, never a
  401, so the path is not advertised; a valid key on any method but GET is a 405. The admin's cookie authentication never runs for it (`NoCookieAuthentication`), so an unkeyed request
  that carries the admin cookie reads no account and renews or clears no cookie. **The path is outside `/api` on purpose:** the edge proxies
  only `/api` and `/api/*` and adds its own key to every request it forwards, so a route under `/api` that trusted the key would be open to
  anyone through the edge; `ProxyTests` sends every spelling of the path (dot segments, encoded dots and slashes) through a real Kestrel edge
  and checks the API never receives a path outside `/api`. The only routes outside `/api` are `/healthz` and this one (a test lists them).
  **What is in it** (200, `application/json`, `Cache-Control: no-store`, no rate limit policy, no audit row; like every request it is counted in `core.request_metrics`
  by its route template, status and time, which holds no address):
  `{ version (1), asOf, lan, car }`, each site `{ rules, blackouts, booked, priceBook, laborRate, vehiclePrices, installMinutes }`. `rules` are
  the weekday opening rules; `blackouts` every blackout date from Chicago's today on and `booked` every blocking appointment
  (`AppointmentStatuses.Blocking`) that **ends after Chicago's midnight of today**, as exactly `{ startsAt, endsAt, kind }`, **both with no
  upper bound**: the snapshot is used after it was made, while the PC is down, when the booking window has moved on and reaches days that were past
  its edge at `asOf`, so the edge asks `BookingRules` with the clock of the day it answers on and finds those days' blackouts and held times there
  (the data is bounded by what can be booked and by the admin's blackout dates; one that ended before today's midnight overlaps no bookable start). Lan has the `priceBook` (the active items of
  `PriceCodes` by code, name, price and deposit threshold, from `PublicForms.LoadPriceBookAsync`, rebuilt by `SiteSnapshot.ToPriceBook()`);
  car has `vehiclePrices` (**every** entry, a turned-off one too, with the keys of its make and model, its parts by code, and its install time
  adjustment: `CarPricing.LoadKeyedEntriesAsync`, the one projection the price also uses, rebuilt by `SiteSnapshot.EntriesFor(makeKey, modelKey)`),
  `laborRate` (`LaborRate.FromSettings`, null when missing or unusable) and `installMinutes` (**every contract service's time as
  `CarInstallLength.BaseMinutes` reads it**: a missing or unusable stored value is already the contract's default). The other site's parts are
  empty or null (lan's `laborRate` is null: no public lan answer reads it). **Never in it:** an id (catalog, vehicle price, appointment,
  customer), a customer, email, phone, name, note, quote, request or invoice number, an address, a blackout reason, or anything of an appointment
  but its start, end and kind. **How it is read:** each site through its own `BusinessDbContext` in **one repeatable-read snapshot**
  (`ReadSnapshot`), by the same loaders the public endpoints use (`BookingData.LoadRuleRowsAsync`), never copies; `asOf` is the app's
  `TimeProvider` at the start. A database failure is the usual 500 problem. **The contract:** `EdgeSnapshotJson.Options` writes it and
  `EdgeSnapshot.Read(text)` reads it, strictly: another version, a missing site or member, a member the contract does not have, a member given twice, a different case, a
  null where a type says none, an enum as a number or an unusable labor rate throws `EdgeSnapshotException`. **So does a value the admin's own validators would
  have refused** (never echoed in the message; the limits are their constants): a held time that does not end
  after it starts; an opening rule whose day is not 0 to 6, that repeats a day, that does not close after it opens or whose step is outside 15 to 240; a price-book price
  or threshold below 0 or above `Money.Max`; a vehicle price whose model years, labor hours, install time adjustment, number of parts or part quantities, or a part's price, are outside the
  admin's ranges; a time of a car service outside `limits.booking.installMinutes`; lan with vehicle prices or install times, car
  with a price book; an `asOf` with no explicit offset (`Z` or `+hh:mm`). **What a later contract can leave in the data is read, not refused** (one refused row would
  take the offline reads away for both sites): a vehicle price (or an `installMinutes` key) for a service the contract does not list is skipped (`SiteSnapshot.EntriesFor` never returns it, so
  such a vehicle is a request, as with no entry), and a held time of a kind the contract does not list still holds its time (only `whole-home-install` blocks a day, as on the API). **The rules the edge applies to it are
  Core's, never copies:** `Availability.Parse`/`Answer` (the availability query's rules and answer, moved out of the API so both use them; a missing
  `kind` is a 400 on `kind`, as it was), `SiteSnapshot.ToBookingRules` (`BookingRules`), `QuoteCalculator`, `VehiclePricing.Price` and
  `PricingResponse`, `CalculationResponse` and `CarCalculationResponse` (also moved to Core, unchanged in JSON). Tests compare the offline
  answers with the endpoints' for the same data (the edge's own tests also compare the 400, 413, 415 and 429 documents with the real API's).
- Admin auth (`/api/admin/*`): ASP.NET Core Identity on the `core` tables, roles `admin` and `superadmin` (`AdminRoles`). The
  session is the cookie `__Host-aj-admin` (HttpOnly, Secure, SameSite=Strict, no Expires, 8 hours sliding). It is Secure only,
  so the admin works only over https, i.e. through the tunnel; the LAN edge on plain http cannot sign in, by design. Every
  POST, PUT, PATCH and DELETE needs an antiforgery token: `GET /api/admin/auth/antiforgery` (204) sets `__Host-aj-af` and a
  readable `XSRF-TOKEN`, and the page sends that back as `X-XSRF-TOKEN`, which Angular's `HttpClient` does by itself. The token
  is bound to the user, so the sign-in and the sign-out each answer with a new `XSRF-TOKEN`. `POST /api/admin/auth/login`
  (`{ "email", "password" }`) is 204, or 401 `Email or password is incorrect.` for every failure (unknown email, wrong password,
  locked, no admin role), so no answer tells whether an account exists. `POST /api/admin/auth/logout` also ends the user's other
  sessions. `GET /api/admin/auth/me` is `{ email, roles }`. Five wrong passwords lock an account for 30 minutes. Three failed
  sign-ins from one client IP in 15 minutes make the fourth a 429 (successes do not count; `LoginThrottle`). Each sign-in, failed
  sign-in, lockout and sign-out is a row in `core.audit_log`. Cookie keys are kept in `core.data_protection_keys`. Every admin
  endpoint is mapped on the group `MapAdmin()` returns, which holds the `Admin` policy, the `admin` rate limit and the antiforgery
  filter; `AdminRouteInvariantTests` fails for a route under `/api/admin` that skips any of them.
- Admin consultations (`Admin/ConsultationAdmin.cs`): `GET /api/admin/consultations` lists the requests of both business sites,
  newest first, as `{ items, next }` (`site`, `status`, `q` (name, email or request number, case-insensitive, with `%`, `_` and `\`
  escaped), `limit` 1 to 100 (default 50) and `before`, an opaque cursor of created at, site and number). Each site is read through
  its own `BusinessDbContext` and the pages are merged in memory, never joined; a bad parameter is a 400 `ValidationProblem` keyed
  by its name. `GET` and `PATCH /api/admin/{site}/consultations/{requestNumber}` take a site that is exactly `lan` or `car` and an
  8-digit number, else a 404. Every detail carries `allowedStatuses`, from `ConsultationWorkflow` (Core), the only copy of the
  rules: the line New, Contacted, ConsultationScheduled, Quoted, Booked, Completed may be jumped forward or stepped back one;
  Completed is final; any other status may be Closed; Closed may only be reopened as New. `PATCH { expectedStatus,
  expectedUpdatedAt, status?, adminNotes? }` validates the status against the enum and the workflow (a refused move is a 409 with a
  sentence), writes with `WHERE status = expectedStatus AND updated_at = expectedUpdatedAt` (a request that changed meanwhile, notes
  at the same status included, is a 409 "reload it"; `updatedAt` is the request's version and every write moves it), sets `updated_at`, and writes a
  `core.audit_log` row (`consultation-update`, the site, `{ from, to, notesChanged }`) in the same transaction, never the notes'
  text. Notes are at most 4000 characters (`admin_notes`, a check constraint in both schemas); blank clears them; omitted keeps them.
  **A car request has its own shape** (`Admin/CarRequestViews.cs`, read by the record's schema, never by what its details look like or by a
  header): the detail's `details` has `car: { vehicle: { year, make, model, trim }, interestedServices: [labels], message }` and the lan-typed
  members (`squareFootage`, `isp`, `interestedPackage`) are null and `currentIssues` and `interestedServices` empty; for a lan record `car` is
  null and nothing else changes. The labels come from `contracts/car-options.json`, and a value the contract no longer lists is shown as stored.
- Admin appointments (`Admin/AppointmentAdmin.cs`): `GET /api/admin/appointments?from=&to=` (both required, Chicago dates
  `YYYY-MM-DD`, `to` at most 62 days after `from`, years 2000 to 2099; optional `site`, `status`, `q`: the customer's name, email
  or phone, or the quote number, `%`, `_` and `\` escaped) lists the appointments that start on those Chicago days, soonest first,
  as `{ items, truncated }`, cut at 1000. Each site is read through its own context and merged in memory. `GET` and `PATCH
  /api/admin/{site}/appointments/{id}` take a site that is exactly `lan` or `car` and a hyphenated GUID, else a 404. The detail has
  the customer (phone from the customer, else the one given when booking), the quote number, the history newest first,
  `allowedStatuses` and `rescheduleStatuses` (both from `AppointmentWorkflow` in Core, the only copy: Scheduled to Confirmed to
  InProgress to Completed, jumped forward or stepped back one, Completed final; Scheduled and Confirmed may be Cancelled or NoShow,
  which may only be reopened as Scheduled; a holding status that is not Completed may go to NeedsReview, which lets go of the time
  and is settled as Scheduled, Confirmed or Cancelled; only Scheduled, Confirmed and NeedsReview may be given a new time).
  `GET .../appointments/{id}/availability?date=` lists the open starts of that day for this appointment's kind and length, with the
  appointment itself left out of the ones that take time. `PATCH { expectedStatus, expectedUpdatedAt, status?, notes?, date?, time? }`
  (`date` and `time` together, Chicago, the length is kept) writes with `WHERE status AND updated_at` like the consultations (a
  409 "reload it"), adds one `appointment_history` row (actor: the admin's email; both statuses; both starts when the time moved;
  never the notes) and one `core.audit_log` row (`appointment-update`, `{ from, to, fromStartsAt, toStartsAt, notesChanged }`) in the
  same transaction. A new time, or a move into a status that holds a time, takes the day locks of the old and the new date,
  earliest first (a booking takes one), and asks `BookingRules` like the public booking does: **an admin follows the same opening
  rules and blackout dates as a customer**, and an exception is made by changing the rules. A new time that is past, too far
  ahead, on a blackout date or off the grid is a 400 on `date` or `time`; one that clashes is a 409 "That time isn't available."; a
  time that is kept is checked only for a clash. The database's refusals (the overlap constraint, a second appointment for a quote)
  are the same 409s, and a deadlock is retried, three attempts in all, as in the booking (`Business/BookingData.cs` holds what the
  two share). The `notes` are the appointment's one notes column: what the customer wrote when booking, and what an admin makes of
  them. **No email is queued for an admin's change**: SMTP may be off (issue #15) and nothing promises one.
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
  take `{ discountPercent, lines: [ { catalogItemId, quantity, existingPanel? } | { labor: { description, hours } } ] }` in order (the PUT also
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
  the subtotal is the exact sum of those rounded line totals; the total is the subtotal less the discount, rounded once; the deposit
  is the kind's, from the same price book as the public path (drops-only: owed over the threshold; whole-home: the whole-home
  price; a missing deposit item is the same 503 as the public quote). Validation is a 400 keyed by JSON path (`lines[2].quantity`):
  0 to 100 lines, quantity and hours over 0 and at most 9999.99 with at most 2 decimals, a discount of 0 to 100 with at most 2
  decimals (never rounded for the client), a catalog item of this site that may be a line, a labor description of 1 to 200
  characters, "The labor rate is not set." on a labor line when the site has no usable rate, and "The amounts are too large." when a
  line or the subtotal would not fit `numeric(12,2)`. There is no migration for any of it, and **no email** is queued for an admin's
  quote change (SMTP may be off, issue #15, and nothing promises one).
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
  collected as a payment). The invoice is a Draft with no dates. `GET /api/admin/invoices` is the consultations' list again for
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
  a move take turns. **No email** or PDF: that is not built (the attachments are in the next paragraph).
- Admin attachments (`Admin/AttachmentAdmin.cs`): an admin attaches PDF, JPEG, PNG, GIF, plain text, DOC and DOCX files to a quote, an
  invoice or an appointment. Every route is on `MapAdmin()` and names a site that is exactly `lan` or `car` and the owner by its own route
  shape (`quotes/{quoteNumber}`, `invoices/{invoiceNumber}`, `appointments/{id}`, the same lookups as those details), else a 404, and reads
  that site's own `BusinessDbContext`. `GET .../attachments` is `{ items }` oldest first (`id`, `fileName`, `contentType`, `sizeBytes`,
  `uploadedBy`, `createdAt`). `POST .../attachments` is `multipart/form-data` with exactly one file part, the field `file` (**one file per
  request**: Cloudflare's free plan refuses a body over 100 MB, so the page sends several files one request each, in turn); the body is
  **streamed with `MultipartReader`, never `IFormFile` or form buffering**, to a temporary file in the container (deleted in `finally`) while
  its SHA-256 and size are counted, and the `upload` rate limit (20 per 15 minutes) applies on top of the group's. 201 with the item. A body
  that is not multipart is a 415, no file part or two is a 400, an empty file a 400, a file over 50 MiB (52,428,800 bytes, **counted while
  streaming, not trusted from `Content-Length`**) a 413 the moment it is passed, with nothing stored and no row. At most 20 live attachments
  per owner (a 409 sentence), checked under a transaction-scoped advisory lock on the site, owner type and owner id; the owner's own
  `updated_at` is never touched, so an upload never 409s a concurrent edit. `GET .../attachments/{attachmentId}` streams the object (the
  `download` rate limit, 100 per 5 minutes) and `DELETE` is a 204 (any admin, no version body: an attachment never changes); the id is a
  hyphenated GUID that must belong to **that owner on that site** and not be deleted, else a 404 (an attachment of another owner, or of
  the other site, is a 404 too). **The type is decided by the file's bytes** (`AttachmentTypes` in Core, the only copy; the client's
  `Content-Type`, the part's MIME header and the extension never widen it): PDF `%PDF-`, JPEG `FF D8 FF`, PNG's 8 bytes, GIF `GIF87a` or
  `GIF89a`; DOCX is a ZIP that opens, has `[Content_Types].xml` and `word/document.xml` and has at most 10,000 entries (any other ZIP is
  refused); DOC is the OLE signature **and** a `.doc` name (an OLE file is also xls or msi: the name narrows a type the bytes already
  decided); plain text is none of those, valid UTF-8, with no NUL or other control byte but tab, CR, LF and FF, **and** a `.txt` name, stored
  as `text/plain; charset=utf-8`. Anything else is a 400 "This type of file can't be attached. Use PDF, JPEG, PNG, GIF, text, DOC or DOCX."
  and the stored `content_type` is the detected one. The object key is `{site}/{owner type}/{attachmentId}`, never the file name; the stored
  `file_name` (`AttachmentFileName`) is display text only: the part's name with any path stripped (`/` and `\`), NFC, control and
  bidi-override characters removed, at most 255 characters keeping the extension, and `file.<ext>` when nothing is left. A download answers
  with the stored type, `Content-Length`, `Content-Disposition: attachment` (an ASCII `filename` and an RFC 5987 `filename*`, never
  inline), `X-Content-Type-Options: nosniff`, `Content-Security-Policy: sandbox; default-src 'none'` and `Cache-Control: private, no-store`.
  **Order of writes:** an upload puts the object first, then inserts the row and the `attachment-add` audit row in one transaction (`{
  ownerType, owner, contentType, sizeBytes }`, never the file name); a failed or refused transaction deletes the object (best effort,
  logged). A delete sets `deleted_at` and writes `attachment-remove` in one transaction, then deletes the object (best effort: a failure is
  logged and the row keeps its key for a later sweep); a download whose object is missing is a 404, logged. **Storage** is Garage through
  `AWSSDK.S3` (`S3AttachmentStore` behind `IAttachmentStore`, path style, checksums only when required: Garage refuses the SDK's default
  trailing checksums). `S3__ServiceUrl`, `S3__Region`, `S3__Bucket`, `S3__AccessKeyId` and `S3__SecretAccessKey` (already in
  `deploy/pc/compose.yml` and `.env`) are optional together: with none set the attachment routes answer 503 "File storage is not set up."
  and the rest of the API works, with some set and not all, startup fails (naming the setting, never a value); Garage unreachable is a 503
  on these routes only, and `/healthz` does not ask Garage (public pages never depend on it). **The size limit is raised only where it must
  be:** the endpoint raises `IHttpMaxRequestBodySizeFeature` to 50 MiB and 64 KiB of multipart framing for itself, and the edge
  (`UploadLimitMiddleware`) does the same for exactly `POST /api/admin/{lan|car}/{quotes|invoices|appointments}/{owner}/attachments`; every
  other path keeps Kestrel's default of about 30 MB, and the body is streamed through the edge, never buffered. **No email**, thumbnail or
  virus scan.
- Admin availability (`Admin/AvailabilityAdmin.cs`): `GET /api/admin/{site}/availability` is the rules, the blackout dates from today
  on and a `version` (the SHA-256 of the canonical rules). `PUT .../availability/rules { rules, expectedVersion }` replaces the whole
  set in one transaction under the site's `rules` advisory lock; a stale version is a 409; each rule is a day 0 to 6 (once), `opens` and
  `closes` as `HH:mm` (closes after opens) and `slotMinutes` 15 to 240; **an empty set is a 400**, because the lan rules are seeded
  again into an empty table at the next start, so a day is closed with a blackout date. Appointments already booked are not touched.
  `POST .../availability/blackouts { date, reason? }` (today or later) takes the date's day lock and is a 409 when blocking appointments
  start that Chicago date ("N appointments are booked on <date>; move or cancel them first.") or the date is already a blackout date;
  `DELETE .../blackouts/{date}` is a 404 for a date that is not one. Every write is an audit row (`availability` entity; never the
  reason's text).
- Admin settings and catalog (`Admin/SettingsAdmin.cs`, `Admin/CatalogAdmin.cs`; the rules are Core's `CatalogRules` and the validators
  in `Validation/CatalogAdminValidator.cs` and `SettingsAdminValidator.cs`). Every call names one site that is exactly `lan` or `car`
  (and, for an item, a hyphenated GUID), else a 404, and reads that site's own context. `GET /api/admin/{site}/settings` is `{ site,
  laborRate, updatedAt }` (`laborRate` null when the stored value is not usable: `LaborRate.FromSettings`, the one copy the quote
  builder reads too); `PUT { laborRate, expectedUpdatedAt }` takes a rate over 0 and at most 9999.99 with at most 2 decimals, writes
  only that key with `jsonb_set` (the row's other keys stay) `WHERE site AND updated_at = expected` (a 409 "reload them"), and
  audits `settings-update` `{ fromLaborRate, toLaborRate }`; the same rate again is a 200 with no write and no audit row. **For car
  only**, the GET also has `installMinutes` (every service of `contracts/car-options.json`, in the contract's order, as they are in
  effect: a service with no usable stored time shows the default 120; lan's answer has no such member) and the PUT takes an optional
  `installMinutes` object of service to minutes (a service left out keeps its time): each key must be a service of the contract (else a
  400 on `installMinutes`, never echoing the key) and each value a whole number from 0 to 480 in steps of 15 (a 400 keyed
  `installMinutes.<service>`; a value sent as text is a 400 for the body); lan's PUT with `installMinutes` is a 400 on `installMinutes`.
  Only the keys that change are written (the object is merged from the row read, which the same version condition keeps current, and every
  other key in it stays), a PUT that changes neither the rate nor any time is a 200 with no write and no audit row, and the audit row says
  `installMinutesChanged: [services]` (car's only; never the minutes' text beyond the service names). Any admin may save. `GET .../catalog` (`q` over name and code, `active` = `all|on|off`, `category`) is `{ site, items, categories,
  unitTypes }`, each item with `protected`, `seeded`, `canDelete` (for the signed-in user) and its parts count; `GET .../catalog/{id}`
  is the item, its `components` and the items that use it (`usedBy`), the reason it cannot be deleted (`deleteBlockedReason`) and
  its version `updatedAt`, read in one snapshot. `POST .../catalog` makes an item (a 201 with the detail); `PUT .../catalog/{id}`
  replaces every editable field; `PATCH .../catalog/{id}/active { isActive, expectedUpdatedAt }`; `PUT
  .../catalog/{id}/components { components: [{ componentId, quantity }], expectedUpdatedAt }` replaces the whole parts list;
  `DELETE .../catalog/{id} { expectedUpdatedAt }` is **superadmin only** (the route carries `AdminPolicies.SuperAdmin` on top of the
  group's, and `AdminRouteInvariantTests` lists it: an admin gets a 403). Every write is one transaction with its audit row
  (`catalog-create`, `catalog-update` with the names of the changed fields and the price before and after, `catalog-active`,
  `catalog-components` with the count, `catalog-delete`; entity `catalog-item`, id the code; never a field's text beyond the code and
  the name) and lands only while the item is still the one the admin saw (`WHERE id AND updated_at = expected`, a 409 "reload it";
  a write that changes nothing is a 200 with no write). **The public quote needs the items of `PriceCodes` (a missing or inactive
  one is a 503 for every customer), so those cannot be turned off, deleted, or given another code or unit type (a 409 with the
  reason), and the deposit threshold item always keeps a threshold amount; their prices may change.** An item the seeder would
  bring back at the next start (`DatabaseSeed.IsSeededCatalogCode`, read from the embedded file the seeder uses) cannot be deleted
  (a 409: turn it off instead), nor can an item that is a part of another (a 409 naming the item that uses it), nor, on car, an item a
  vehicle price uses as a part (a 409 naming the price, "2018–2022 Honda Civic (Car audio)", from `deleteBlockedReason` and `canDelete` too;
  `vehicle_price_parts` keeps `ON DELETE RESTRICT`, and the delete asks before and after the parts lock); its own parts go with
  it, and quote and invoice lines that used it keep their text and prices (`catalog_item_id` is set to null). A code is chosen at
  create, `^[A-Z0-9][A-Z0-9-]{1,39}$`, unique per site (the index decides a race: the same 400 on `code`), never starting with
  `DEPOSIT-`, and never changes; a new item is never a `Threshold`; a unit type is the enum's name, exactly. Money is at most
  1000000.00 with 2 decimals (a larger price could overflow a public quote's total), labor hours and a part's quantity at most
  9999.99; the purchase link is an absolute http or https address (it is shown as a link). A parts list has 0 to 50 parts of this
  site, none twice, none the item itself, and **no loop** (an item that already needs this one, directly or through others, is a 400
  on `components[i].componentId`); a save takes the site's parts lock first and reads the other lists after it, so two saves cannot
  each pass against the other's old list, and **a delete takes the same lock first**, so a delete and a save of a parts list that names the item take
  turns (a delete that waits finds the part and is a 409; a save that waits finds the item gone, a 400) and never end as a 500; **the saves of a vehicle price take that same lock** (after their own, below). The table keeps no order, so parts are listed by code. **Effects:** a price change applies
  at once to the public calculator and to new quotes; a quote already saved keeps its prices until an admin saves it again in the
  builder, and an invoice never changes; **no email** is queued for any of it.
- Admin vehicle prices (`Admin/VehiclePriceAdmin.cs`; the rules are Core's `VehicleKey`, `VehiclePricing` and
  `Validation/VehiclePriceAdminValidator.cs`, the tables `car.vehicle_prices` and `car.vehicle_price_parts`, which lan has too, empty and
  with no route). The car site's list of vehicles that get an instant price (see "Car public forms"). Every route is on `MapAdmin()` and
  names a site that is exactly `car` (lan and anything else is a 404, as is an id that is not a non-zero hyphenated GUID); any admin may
  write; every answer is `Cache-Control: no-store`. An entry is a make, a model, **a range of model years** (`yearFrom` to `yearTo`,
  inclusive, `vehicleYearMin` to next year by the clock, from not after to), **one service** from `contracts/car-options.json`, the labor
  hours (0 to 9999.99, 2 decimals), an optional **install time adjustment** (`installMinutesAdjust`, whole minutes from -240 to 240 in steps
  of 15, 0 when not sent, so a PUT that leaves it out puts it back to 0; the minutes a car install of a vehicle this entry applies to takes
  more or less, see "Car public forms"; a 400 on `installMinutesAdjust`; it is not a price) and 0 to 20 catalog parts of the car site (each
  lineable and active, none twice, a quantity over 0 and at most 9999.99, 2 decimals), with at least one part or labor hours over 0 (an
  adjustment alone is not an entry). The make and model are kept as typed (trimmed, 1 to 40 and 1 to
  60) and matched by their **keys**: `VehicleKey.Normalize` (only letters and digits, lower case, accents folded by hand to the base letter and full-width forms to ASCII, since `string.Normalize` does nothing under `InvariantGlobalization`), so "F-150", "f 150" and "F150"
  are one model and a make or model with no letter or digit is a 400. `GET /api/admin/car/vehicle-prices?q=&service=&active=all|on|off`
  is `{ items, truncated }` cut at 1000, ordered by make key, model key, service (bytewise) and first year; `q` is the make or the model
  (case-insensitive, `%`, `_` and `\` escaped), a bad `service` or `active` is a 400 keyed by its name. An item has `serviceLabel`,
  `laborHours`, `installMinutesAdjust`, `partCount`, `isActive` and `updatedAt` (the detail has `installMinutesAdjust` too). `GET .../vehicle-prices/{id}` is read in one repeatable-read snapshot, with the labor rate read through the same site context (`core.settings` is in the same database): the parts (code, name,
  price now, quantity, `isActive`, `isLineable`), the car labor rate (null when it has none), the version `updatedAt` and **`priceable`
  with its `reason`** (Core's `VehiclePricing.Problem`, the one copy the public matcher uses: turned off, a part turned off or not
  lineable, labor hours with no rate, or an entry that comes to $0.00 or too much for a quote, each line rounded to cents). `POST` (a 201 with the detail, active), `PUT .../{id}` (every field and the whole parts list,
  with `expectedUpdatedAt`), `PATCH .../{id}/active { isActive, expectedUpdatedAt }` and `DELETE .../{id} { expectedUpdatedAt }` (a 204;
  the parts go with the entry, and quotes keep their lines: a quote line has no link to the list). A write lands only while the entry is
  still the one the admin saw (`WHERE id AND updated_at`, a 409 "This price changed since you opened it; reload it."), writes one
  `core.audit_log` row in the same transaction (`vehicle-price-create|update|active|delete`, entity `vehicle-price`, id the GUID, data
  the make, model, years, service, part count, labor hours and install time adjustment, never more), and a write that changes nothing is a 200 with no write and
  no row. **The entries of one make key, model key and service never overlap** (inclusive, **a turned-off entry counts**, so it can
  be turned on again): there is no `btree_gist`, so every write that creates or moves an entry takes the transaction-scoped advisory
  lock `car:vehicle-prices` first and asks under it (two saves cannot each pass against the other's old rows); an overlap is a 400 on
  `yearFrom` naming the other entry ("2018–2022 Honda Civic (Car audio) already has a price."). **The one lock order is
  `car:vehicle-prices`, then `car:catalog-parts`** (a POST or PUT names catalog items, so it takes both and reads the catalog after
  them; the catalog's delete and a parts-list save take only the second): a delete of an item and a save that names it take turns (the
  delete that waits finds the part, a 409; the save that waits finds the item gone, a 400 on `parts[i].catalogItemId`), and a foreign
  key refusal at the save (23503 or 23001) is the same 400 and never a 500. Turning a catalog item off is allowed: the entries that
  use it stop pricing (`priceable` false) and the customer gets a request, and turning it on prices again. **No email** is queued for
  any of it, and the list is never published: `GET /api/car/quotes/pricing` stays unmapped.
- Admin telemetry (`Admin/TelemetryAdmin.cs`; read-only, on `MapAdmin()`, no audit row: nothing is written). `GET
  /api/admin/telemetry/visits?from=&to=&site=` takes Chicago dates `YYYY-MM-DD`, both required, from 2000 to 2099 (`AdminDates`, the
  appointments' check), `to` not before `from` and **at most 183 days after it** (`VisitsQueryValidator.MaxRangeDays`, the retention: a longer
  window could only ask for rows that are deleted) and an optional `site`, exactly `main`, `lan`, `car` or `dev`; a bad one is a 400
  `ValidationProblem` keyed by its name (`from`, `to`, `site`), **checked before the window is built** (the window is Chicago midnight of
  `from` up to Chicago midnight after `to`, so a day with a change of clocks is 23 or 25 hours long and `0001-01-01` never reaches
  the arithmetic). The answer is `{ total, direct, days, pages, referrers, countries, devices }`: `days` is **every day of the range**,
  zeros included, bucketed by the Chicago day the database computes (`at AT TIME ZONE 'America/Chicago'`); `pages` (`site`, `path`,
  `views`) and `referrers` (`host`, `views`) are the **top 20** by views, ties by site and name bytewise (`COLLATE "C"`), so the cut never
  depends on the database's collation; `direct` is the number of views with no referrer (kept out of `referrers`); `countries` and
  `devices` are all of them, most first, with a view with no country as `"unknown"`; `total` counts every view of the window. **All of it
  is read in one repeatable-read snapshot** (`ReadSnapshot`, which takes any `DbContext`), so the parts add up whatever is written
  meanwhile. Bots are never stored, so they are never in it. `GET /api/admin/telemetry/errors?source=&site=&q=&limit=&before=` merges
  `core.server_errors` (source `Api`) and `core.client_errors` (source `Browser`) newest first by **last seen, then the source's name,
  then the id high to low**, as `{ items, next }`; `source` is exactly `Api` or `Browser` (any other, `Edge` included, is a 400),
  `site` as above, `q` is the message or the type (case-insensitive, `%`, `_` and `\` escaped), `limit` 1 to 100 (default 50) and `before`
  the opaque cursor (`ErrorCursor` in Core: last seen, source, id, read back strictly; it is not `ListCursor`, which is the business
  lists' copy and holds a business site and a number); each table gives up to `limit + 1` rows from its own query, in one snapshot, and a
  `next` exists only when more than `limit` rows remain, so equal last-seen times across the two tables miss and repeat nothing. An item
  is `{ source, id, site, type, message, count, firstSeen, lastSeen, pathOrUrl }` with the message cut to 200 characters (never between a
  surrogate pair); the stack and the user agent are only in the detail. `GET /api/admin/telemetry/errors/{source}/{id}` takes a source that is
  exactly `api` or `browser` and an id of 1 to 18 digits with no sign and no leading zero, else a 404; it is the full record plus
  `fingerprint`, `stack` and `userAgent`. Every answer is `Cache-Control: no-store`, and **every text is the stored text**: the API never
  tries to make it safe to put in a page, so a page shows it as text.
- Admin performance and status (`Admin/PerformanceAdmin.cs`, `Admin/HostStatusAdmin.cs`; read-only, on `MapAdmin()`, no audit row, every
  answer `Cache-Control: no-store`). `GET /api/admin/telemetry/performance?from=&to=&site=` takes **the visits' window and rules exactly**
  (`VisitsQueryValidator`: Chicago dates, 2000 to 2099, at most 183 days after `from`, `site` exactly `main`, `lan`, `car` or `dev`, a 400 keyed by
  the name, checked before any instant is built). The answer is `{ vitals, sparse, vitalsTruncated, api, apiTruncated }`, **both lists read in
  one repeatable-read snapshot**. `vitals` is `{ site, path, metric, p75, samples }` per (site, path, metric) of `core.web_vitals`, `p75` =
  `percentile_cont(0.75)` (interpolated between the two nearest samples, in double precision, then **rounded once, half away from zero, to
  3 places**); a group needs **at least 5 samples** to be listed, and the groups with fewer are only counted, in `sparse`. `api` is `{ method,
  route, p50, p95, count, errors5xx }` per (method, route template) of `core.request_metrics` (`p50` and `p95` the same way, rounded to 2
  places, `errors5xx` the requests with a status of 500 or more). **`site` narrows `vitals` only**: a request metric has no site (it is the API's
  route template, whatever site called it). Each list is cut at **200 groups**, most samples (requests) first and ties by name bytewise
  (`COLLATE "C"`), and says so in its `...Truncated` flag; the page paths come from browsers, so nothing else bounds them. `GET /api/admin/status`
  is `{ db, outbox, smtpConfigured, serverTime }`: `db` is `"ok"` or `"down"`, `outbox` is `{ pending, failed, oldestPendingAt }` (the counts of
  `core.email_outbox` rows that are `Pending` and `Failed`, and the `created_at` of the oldest Pending one, null when none), read in one
  snapshot, and null with `db: "down"` when the read fails for any reason but the client leaving (a cancelled request is not "down"); `smtpConfigured`
  is `SmtpOptions.Enabled` (a non-blank `Smtp:Host`, the condition the email sender runs on), and `serverTime` is the app's `TimeProvider`.
  **The route is behind the admin's cookie, so with the database gone after sign-in the answer is a 500 problem, not `db: "down"`**: the
  security stamp is read from the database on every request, before the handler runs (a test points the host's connection string at a refused
  port after sign-in). `db: "down"` is the answer only when the sign-in check passed and the outbox read then failed. **An answering API is the
  PC's whole status**: there is no field for it, and the edge (the Pi) answers its own `/healthz` and never calls
  the API. No secret, address or error text is in the answer.
- The first admin, and any other, is made from the command line. It prompts twice for the password (12 to 128 characters, not
  echoed), and `--role admin` makes an admin where `superadmin` is the default:
  `! docker compose -f deploy/pc/compose.yml exec api dotnet /app/ActionJackson.Api.dll --create-admin --email <you>`.
  `--password-stdin` reads one line from a pipe instead (add `-T` to `exec`). The password is never an argument or an
  environment variable. It exits 0 when it created the account, 1 for bad input (passwords that differ, a password Identity
  refuses, a database that is unreachable, not migrated or without the roles), 2 for a usage error and 3 when the email already
  has an account (nothing changes). It never migrates: start the API once first.
- `scripts/dotnet.sh ef migrations add <Name> --context <X>DbContext -o Migrations/<X> --project server/src/ActionJackson.Data
  --startup-project server/src/ActionJackson.Data` — add a migration (`dotnet-ef` is a local tool, `.config/dotnet-tools.json`).
  Each context has its own migrations folder: Core, Lan, Car, Main and Dev. A change to the business model needs a
  migration in both Lan and Car. Never edit a migration that has run.
- The SDK runs in a container (`mcr.microsoft.com/dotnet/sdk:10.0`), so the host needs only Docker.
- Booking times are in `America/Chicago`: `POST /api/lan/appointments` takes a local `date` (`YYYY-MM-DD`) and `time`
  (`HH:mm`), and stores instants. The optional `Idempotency-Key` header (a UUID) makes a retried booking return the first
  answer (`Idempotent-Replayed: true`, a 422 when the key was used for a different request); it is stored in
  `core.edge_receipts`.
- A `whole-home-install` may start only at its day's opening time (the earliest `Opens` of that weekday's rules, 08:00 with
  the seed): any other `time` is a 400, and availability lists only that start, when it is free.
- The lan opening rules are seeded only into an empty `lan.availability_rules`, so deleting every rule brings the default
  hours back at the next start: close days with `lan.blackout_dates`. **Car has the same hours** (every day 08:00 to 18:00, a start
  every 60 minutes), seeded the same way and only into an empty `car.availability_rules` (`DatabaseSeed.SeedCarAvailabilityAsync`), so
  the same applies there: close days with `car.blackout_dates`. There is no car catalog seed (the catalog editor makes its items).
- **Car public forms** (`Business/CarForms.cs`, `Business/BusinessEndpoints.cs`): `MapPublicForms(Site.Car)` maps, under `/api/car`,
  `POST /consultations`, `POST /quotes`, `POST /quotes/calculate`, `GET /availability` and `POST /appointments`, on the same rate-limit
  policies as lan (the limits are per client IP, not per site, so a client's car and lan requests share the budgets, `calculate`'s 30 a
  minute included; the email cooldowns are per site). **`GET /quotes/pricing` is not mapped for car** (a 404: the vehicle price list is
  never published). The bodies are untrusted and checked by Core's `CarConsultationValidator`, `CarQuoteValidator` and
  `CarCalculateValidator` (errors keyed by JSON path, e.g. `vehicle.year`; the vehicle year is 1950 to next year by the clock; make 1 to 40,
  model 1 to 60 and trim 0 to 60 characters; 1 to 4 distinct services and an equipment answer from the contract; description and message
  at most 2000; the calculate body is only `{ vehicle, services, equipment }`, with no contact fields and no honeypot).
  **A car quote is a request, unless the vehicle is on the price list** (issue #1, unit 20b1; the list is `car.vehicle_prices`, edited in
  "Admin vehicle prices", and it starts empty). Core's `VehiclePricing` is the one decision and prices **only** when the equipment answer
  is `we-supply` and **every** chosen service has exactly one **active** entry for the make and model (matched by `VehicleKey`) whose
  years hold the vehicle's year, with every part still lineable and active and, when it has labor hours, a usable car labor rate, and the entry on its own coming to more than $0.00 (labor of 0.01 hours at a rate of $0.01 rounds to nothing);
  anything less (no entry, a gap in the years, one service of three missing, `customer-supplies` or `not-sure`, a part turned off, no rate,
  a total of 0) is a request, never a partial price and never an error. The lines are in the contract's order of the services, each
  entry's parts by catalog code, then one labor line "Labor: <service label>" when it has hours, and the amounts are
  `QuoteCalculator.CalculateCustom` (kind `car-install`, no discount, `Money.Round`), never a second calculation. **`POST /quotes/calculate`**
  writes nothing and answers 200 `{ priced, lines: [ { description, quantity, unitPrice, lineTotal } ], subtotal, total, deposit }`:
  **`subtotal` and `total` are null and `lines` empty when it is not priced** (never 0 as a price), and `deposit` is always 0 (car has no
  `DEPOSIT-*` items and nothing 503s for that). **`POST /quotes`** reads the same data through the same loader (`Business/CarPricing.cs`: the entries and the car labor rate in one snapshot, or, inside the create's own read-committed transaction, with the rate read on both sides of the entries and the read repeated while it changed)
  and, when priced, stores the quote lines and amounts exactly as the admin builder's save does (catalog item, text, quantity, unit
  price, line total, labor hours), still `Pending` for the admin; when not, no lines and amounts of 0, shown in the admin as "Not
  priced" until an admin saves lines in the quote builder (catalog lines from car's own catalog and labor lines at car's rate). Its 201 is
  car's `CarQuoteCreated { quoteNumber, kind, priced, subtotal, total, deposit }` (subtotal and total null when not priced); a calculate and
  a create for the same input and data give the same amounts, and the stored quote never changes when the list does.
  `QuoteCalculator.CalculateCustom` prices a `car-install` quote's deposit as 0. The customer, numbers and emails (`[car]` in the
  admin subject, car's labels) are lan's. Booking kinds (`BookingKinds`, `contracts/car-options.json`):
  `car-consult` is 60 minutes and needs a quote number (any car quote of that email's customer in a bookable status), and `car-install`
  needs a `car-install` quote of that customer in a bookable status, priced or not; neither blocks the day nor must start at opening; the
  Idempotency-Key, the one blocking appointment per quote, the 24-hour cooldown and the 409s are lan's. A lan quote number given to a car
  booking is an unknown quote (each site reads only its own schema).
  **A car install's length is never the customer's** (`Booking/CarInstallLength.cs` in Core, the one copy; `Business/CarInstallDuration.cs`
  reads the data): it is the sum, over the services of the quote (each once), of that service's base time plus the adjustment of the
  vehicle's price entry for that service, each service at least 0, **rounded up to the whole hour and then held to the contract's
  `durationMinutes` of 60 to 480**, so an install never fails to book because of its length. The base time is
  `core.settings` (car row) `"installMinutes": { "<service>": minutes }`: a service missing from it, or a value that is not a whole number
  of minutes from 0 to 480 in steps of 15 (`limits.booking.installMinutes` of the contract), counts as the contract's default of 120, so no
  seed is needed. The adjustment is `vehicle_prices.install_minutes_adjust` (-240 to 240 in steps of 15, a check constraint, default 0) of
  the entry **`VehiclePricing.Pick` returns** (the one the price uses: the active entry of that service whose years hold the quote's
  vehicle year, exactly one), whether or not that entry can be priced now; no entry means no adjustment. The quote's services and vehicle
  are read from its stored `details`; a quote whose `details` have no readable services takes one default service (2 hours). A booking reads
  the details, the settings and the entries in its own transaction, so **a change applies to the next booking and never to a booked
  appointment**. A `durationMinutes` in a `car-install` booking's body is a 400 on `durationMinutes` ("The install's length comes from its
  quote."; lan's drops-only install is as it was). `POST /api/car/appointments/length { quoteNumber, email }` (car only, lan has no route; the
  `CatalogRead` limit; a POST so the email is never in an address; writes nothing; `Cache-Control: no-store`) answers 200
  `{ durationMinutes }` for a `car-install` quote of that email's customer in a bookable status, and **every other case is the booking's
  one 404 sentence** ("No quote matches that number and email."): an unknown number, another customer's email, a quote of another kind, a
  Rejected or Completed quote or a lan number, so no answer tells an existing quote from a missing one. A bad number or email is a 400. The
  availability list for `car-install` still takes `durationMinutes` (the car booking page, a later unit, is to pass the length it was told); the booking asks again, so a client
  that lies about it only sees wrong open times. The admin's `PATCH` of an appointment keeps its length.
- `contracts/` holds files shared by the API and the Angular app. `contracts/lan-options.json` has the lan forms' option
  lists and limits: `ActionJackson.Core` embeds it (`SiteOptions`) and the Angular app imports the same file. Edit it
  there, never in a second copy. `contracts/car-options.json` is the same for the car forms (the services, the equipment, the booking
  kinds and the limits): `ActionJackson.Core` embeds it (`CarOptions`) and the car app imports it (`projects/car/src/app/data/options.ts`).
  Its `limits.booking` also has `installMinutes` (`min` 0, `max` 480, `step` 15, `default` 120: the base time of a service) and
  `installAdjustMinutes` (`min` -240, `max` 240, `step` 15: a vehicle's adjustment), which Core refuses to start without and the admin
  imports. `contracts/sites.json` is the registry of sites: each site's key, its hosts (production and
  `.localhost`), whether it is a single-page app, the `www` host redirects and the legacy path redirects. A path redirect
  matches whole segments (`/admin` is not `/administrator`) and may have `"strip": true`, which drops the prefix from the
  Location (`/admin/x?y` becomes `/x?y`): `main` and `admin` both have one for `/admin`, so `actionjacksoninstalls.com/admin/x`
  goes in one 301 to `admin.actionjacksoninstalls.com/x`, and the same path on the admin host loses its prefix on the same
  host. A stripping rule is the only kind that may name its own site. `ActionJackson.Edge`
  embeds it and refuses to start on a bad one; the Angular apps import the same file.

### Web (Angular, in Docker)
- `apps/web/` is an Angular 22 workspace: the apps `main`, `lan`, `car`, `dev` and `admin` (project names equal the site
  keys of `contracts/sites.json`) and the library `shared` (`@aj/shared`, consumed by path mapping, never built alone).
  Node commands never run on the host (its Node is older than Angular's engines): `scripts/node.sh <command>` runs them in
  a pinned Node 24 container, in `apps/web`, e.g. `scripts/node.sh npm ci --ignore-scripts`, `scripts/node.sh npm test`.
- Every version is pinned exactly (`.npmrc` has `save-exact=true`); install with `npm ci --ignore-scripts`, then
  `npm audit signatures`. Runtime dependencies are Angular (`@angular/forms` included: the lan form uses Signal Forms, a stable API in 22.3, so its own `@standard-schema/spec` and `zod` come with it), rxjs and tslib only. No zone.js, no external fonts, icon kits or CDNs (a site may self-host its own fonts: Syne and Figtree are main's, Unbounded
  and Outfit are lan's, Bricolage Grotesque and Instrument Sans are dev's, Archivo is car's; they live in `apps/web/projects/shared/src/fonts/` as woff2 with their OFL licences, wired in by
  `shared/src/styles/fonts.css`, `fonts-lan.css`, `fonts-dev.css` and `fonts-car.css`, and served from the site's own origin; lan sets no monospace type at all).
- npm scripts: `npm test` (Vitest for `shared`, `main`, `lan`, `car`, `dev` and `admin`, then `node --test` for the build scripts), `npm run build` (every app, then
  `scripts/csp.mjs`, `scripts/seo.mjs` and `scripts/feed.mjs`), `npm run blog` (the blog's Markdown, below), `npm run test:dist` (checks the build output). The output is
  `apps/web/dist/<key>/browser`, which `scripts/stage-sites.sh` stages for the edge (the Pi deploy and the e2e run use it). The admin's
  unit tests run six files at a time (`projects/admin/vitest.config.mts`): vitest starts a jsdom worker per core, and with the
  admin's 35 spec files on 24 cores they went over the 4 GiB of `scripts/node.sh`.
- The public apps are prerendered (static output, route `/404` becomes `404.html`, `sitemap.xml` and `robots.txt` per site);
  admin is client-rendered, noindex, with a `Disallow: /` `robots.txt`. A public page makes no API call at render time.
- CSP: Angular's `autoCsp` refuses to combine with prerender, so `scripts/csp.mjs` adds, to every built page, a
  `<meta http-equiv="Content-Security-Policy">` with `script-src 'self'` and the SHA-256 of each inline script, and fails
  the build on an inline event handler or `javascript:` URL. The edge adds the rest as a header (no `script-src`): both
  policies are enforced, so scripts are controlled by the meta and everything else by the header.
- The telemetry beacon (`projects/shared/src/lib/telemetry/`, wired by `provideSite` for `main`, `lan`, `car` and `dev`; the admin sends
  nothing) reports to `POST /api/<site>/beacon` (the API side is the "telemetry beacon" bullet above, whose limits the browser builds to:
  a bad event would make the API refuse its whole batch). **What is sent:** a view per completed navigation (the first included: the
  router's `urlAfterRedirects`, never the query or the fragment, with the trailing slash dropped), the first one with the referrer's
  **origin** only (never its path or query); the five web vitals once per page load, when the page is first hidden, for the path it was
  loaded at (hand-rolled on `PerformanceObserver`, no `web-vitals` package: FCP, LCP up to the first key press or click, CLS as session
  windows without recent input, TTFB from the navigation entry, and INP as a **simplified p98**: the longest of the interactions of 40 ms
  or more, one step down per 50 interactions; a metric the browser cannot measure is left out); and uncaught errors (`BeaconErrorHandler`
  extends Angular's handler, so the console still gets them): name, message and stack cut to 100, 500 and 4000 characters, control
  characters removed, the query and fragment of an http(s) address in the text dropped, at most 10 different messages per page load.
  **When:** a batch of at most 20 events and 16 KiB goes at 20 events, when the page is hidden, on `pagehide`, or 10 seconds after the
  first queued event, by a `keepalive` `fetch` with `credentials: 'omit'` (a string body: `text/plain`), so the request carries **no
  `Cookie` header** even for a visitor who holds a cookie of the host: never `navigator.sendBeacon`, which always sends credentials.
  Keepalive requests in flight may hold 64 KiB in all, against a batch of at most 16 KiB, so a batch that would pass it goes without
  `keepalive`. It never retries, logs, shows or throws anything, and a failure loses only that batch. **Never:** a cookie,
  `localStorage`, `sessionStorage` or an identifier; nothing runs while a page is prerendered; nothing is sent when the browser sends
  Global Privacy Control (`navigator.globalPrivacyControl`) or Do Not Track (`doNotTrack` of `"1"`); the page's look and the offline banner
  never depend on it (invariants 6 and 7). A spec that counts a page's API calls leaves the beacon out (`isBeacon` in `e2e/sites.ts`),
  and `e2e/lan-beacon.spec.ts` checks it, including that a context holding a cookie for the host sends the beacon with no `Cookie` header: its `@up` tests send 3 of the 60 a minute that every `@up` test shares.
- `scripts/web-e2e.sh` (after a build) publishes the edge and the API, stages `build/e2e/sites`, and starts in containers, with a
  random key: an edge whose API is down, a real API on a fresh database of the throwaway Postgres (`scripts/test-db.sh`; the throwaway Garage, `scripts/test-s3.sh`,
  gives it its `S3__*` values, read from its `env` and handed over by name, never printed; CI's `web` job does the same with the
  container's address; the script waits for `/healthz` to say `"db":"ok"`, the database is dropped on exit, and the deployed stack is never
  touched), a second edge in front of it and a third, `edge-snapshot` (below). It runs Playwright (Chromium, image `playwright:v<version>-noble`) by Host
  name, with axe `wcag2aaa`, and removes its containers and network on exit. `EDGE_ORIGIN` is the API-down edge, which every
  spec uses; `EDGE_API_ORIGIN` is the edge with the API, used by `e2e/lan-forms.spec.ts`, `lan-quote.spec.ts`,
  `lan-book.spec.ts` and `lan-beacon.spec.ts` (Playwright projects `forms-api-down` and `forms-api-up`, chosen by the `@down` and `@up` tags in the test
  titles). `EDGE_SNAPSHOT_ORIGIN` is the third edge, used by `e2e/offline-snapshot.spec.ts` (project `forms-snapshot`, tag `@snapshot`, only when the variable is set; no other project runs that file). `e2e/car-forms.spec.ts` is the exception: it goes through the tunnel listener with an address of its own (see "The car forms"), so it takes none of this budget. The API rate-limits per client IP and all e2e traffic shares one, so each `@up` block is one serial block with a
  budget written in a comment: consultations 3 of 3 (`lan-forms.spec.ts`), quote creates 2 of 3 and booking POSTs 3 of 5
  (`lan-quote.spec.ts`, which also holds the booking steps, because they need its quote), calculate and availability calls a
  handful of 30 a minute, beacons 3 of 60 a minute (`lan-beacon.spec.ts`; every page left sends one more, which the others' budgets leave room for). A new `@up` test that posts must be added to that budget. CI's `web` job runs the same specs against plain `dotnet` processes: the API on a Postgres
  service container, and the three edges.
- **`edge-snapshot`**, the third edge of the e2e run, holds a snapshot and then has no API, so the pages that show the snapshot's data run for real. It reaches the real API through a
  forwarder (`apps/web/scripts/tcp-forward.mjs`, a TCP pipe: a node container with the alias `api-snap` in `scripts/web-e2e.sh`, a process on port 8120 in CI) and has `Edge__HealthInterval`
  of 2 seconds and a data folder of its own (a tmpfs of its container in the script, a temporary folder in CI). No sleep stands in for a proof: the run waits for the forwarder's
  `listening` line, then for the edge's Information log line `The snapshot as of <instant> was taken` (the edge logs the instant only, never the key or the body), then stops the
  forwarder (removes its container, so the name stops resolving; kills its process, so the port refuses): the edge's next connect fails at once, its breaker goes Down and it
  answers the five public reads from the snapshot. A last wait asks the lan price list through it until the answer has `X-Data-As-Of` (and `e2e/global-setup.ts` asks again before
  Playwright's first test); a wait that runs out fails the run. The fresh database has the seeded lan opening hours and catalog and no car catalog or vehicle price, so a lan quote is
  priced, a car quote is a request, and both booking pages list days. The edge's own limits for its offline answers (30 a minute for `catalog-read` and for `quote-calculate`, per
  client address) are this edge's alone, and the budget is written at the top of `offline-snapshot.spec.ts`. Each page is checked there with axe `wcag2aaa` and the pixel contrast audit
  in that state; the other specs (`lan-forms`, `lan-quote`, `lan-book`, `car`) check the banner's words on the API-down edge.
- The admin app (`projects/admin`, client-rendered, noindex) has these routes behind the edge's SPA fallback: `/login` (public),
  `/` (the home page), `/consultations` and `/consultations/:site/:requestNumber`, `/quotes` and `/quotes/:site/:quoteNumber`,
  `/invoices` and `/invoices/:site/:invoiceNumber`, `/appointments`, `/appointments/:site/:id`, `/availability`, `/catalog`, `/catalog/:site/new`, `/catalog/:site/:id`, `/vehicle-prices`, `/vehicle-prices/new`, `/vehicle-prices/:id`, `/visits`, `/errors`, `/errors/:source/:id`, `/performance` and `/settings`, and a `**` wildcard that is the shared not-found page. All sit in `AdminFrame` (skip link, header with the site name, the sections nav (`ADMIN_NAV`) and, when signed in, the email
  and a Sign out button, an offline notice in the admin's own words, `<main>`, footer). `signedInGuard` asks `GET auth/me` once, keeps `{ email, roles }` in `AdminSession` (a signal), and sends a 401 to
  `/login?next=<path+query+fragment>`; an answer it cannot get (the edge's 503, no connection, a 5xx) opens the page and says
  it cannot tell, never a redirect loop. `signedOutGuard` sends a signed-in admin from `/login` to `/`. An admin call that is
  answered 401 (anything under `/api/admin/` but `auth/*`) clears the session and goes to `/login?next=<current page>`
  (`adminUnauthorizedInterceptor`). `next` is untrusted: `safeNextPath` (`session/next-path.ts`) accepts only a path that
  starts with exactly one `/`, has no backslash or control character before or after decoding, resolves to this origin, and is
  not `/login`; anything else is `/`. The sign-in asks `GET auth/antiforgery` first, every time, then `POST auth/login`
  (Angular's `HttpClient` sends the `XSRF-TOKEN` cookie back as `X-XSRF-TOKEN`; the app's http features come in through
  `provideSite('admin', ...features)`), then `GET auth/me`; a 401 shows the API's sentence and clears the password, a 429 shows
  its sentence, an offline answer says so. Sign-out asks for a token, posts `auth/logout` (a 401 counts as signed out) and goes
  to `/login`; if it fails the page says the admin is still signed in. The page works only over https, i.e. through the tunnel: on
  the LAN listener a correct sign-in cannot keep a session (the API fails it, or the browser drops the Secure cookie, and the
  page then says the session was not kept or that the sign-in did not work), while a wrong one still gets its 401 sentence. `<aj-form-status>` and the shared offline banner carry lan's
  copy ("booking system"), so the admin has its own status text.
- Admin (web), the look and the consultations. The admin has its own theme, set in `lib/theme/tokens-admin.ts` and unlike any public
  site's: "graphite", a dark true-neutral charcoal with off-white ink and one soft sky blue as its only accent (not green, purple or
  orange, which are lan, dev and car, and not slate with petrol blue), every pair AAA. The light palette is in issue #51. The one place a site's colour appears is the site badge on a row (`lanAccent` and `carAccent`),
  always with the site's word on it. Fonts are Outfit (self-hosted, `fonts-lan.css`) only. The shared look is `projects/admin/src/styles.css`
  (buttons, fields, notices, panels, badges, and `.aj-table`, which becomes stacked rows below 48rem: give each `<td>` a
  `data-label`); a component's own stylesheet holds only its layout. The pieces later admin sections reuse are in
  `projects/admin/src/app/ui/`: `AdminFrame`, `AdminStatus` (the admin's own status and error regions, with `reload` for a 409
  and `retry`), `StatusBadge` and `SiteBadge` (the word is always on them), `StatusTrack` (the progress marks, compact in a row,
  labelled on a detail page), `FilterBar` and `DetailPanel`. `ApiClient` has `patch`. The consultations pages (`consultations/`):
  `/consultations` keeps `site`, `status` and `q` in the address (a select applies when changed, the search when submitted),
  pages through the API's cursor with "Load more", and drops an answer for filters the admin has since changed;
  `/consultations/:site/:requestNumber` shows what the customer sent, a status select that offers the current status and exactly
  `allowedStatuses` (the page has no rules of its own), and the notes (4000 characters). A save sends `expectedStatus` and the detail's `updatedAt` as `expectedUpdatedAt`; a 409 shows
  the API's sentence with a Reload button, a 400 puts its messages on the field. The home page counts the New requests of each site
  from the list endpoint and links to the list filtered to it. Dates are Chicago time. The route values are untrusted: a site
  that is not `lan` or `car`, or a number that is not 8 digits, is "not found" without a call.
- Admin (web), the appointments and the availability (`appointments/`, `availability/`). `/appointments` has two views in the
  address (`view=list|week`, with `site`, `status`, `q`, `from` and, for a list, `to`): the list is grouped by Chicago day, the week
  is seven columns Monday to Sunday (a phone gets them one after the other) with each appointment a block of its time, customer,
  site badge and status word; Previous week, Today and Next week step the days, and the page asks the list endpoint for the days it
  shows. Days and times are Chicago time through `Intl.DateTimeFormat` with the zone (`appointment-models.ts`), never
  `toISOString()`. `AppointmentStatusBadge` is the status pill. `/appointments/:site/:id` has a status select of exactly
  `allowedStatuses`, the notes, a "new time" fieldset offered while the chosen status is in `rescheduleStatuses` (a date, then the
  open starts the API lists for it, labelled Central Time) and the history; a save sends the version, a 409 shows the API's
  sentence with Reload, and what the admin types while a save is out is kept. `/availability?site=` has a row for each day (a
  checkbox on one line with its label, then first start, last start and the minutes between starts), saved with `expectedVersion`
  and refused in the page, with the API's sentence, when no day is open, and the blackout dates with add and remove. The home page
  counts each site's appointments today and the ones needing review. The site, the id and the dates in the address are untrusted.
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
  The totals panel says "Not priced" for the subtotal and total whenever the answer is not priced (no lines, saved or calculated),
  and still shows the deposit. The home page counts each site's Pending quotes. The site and the number in the
  address are untrusted: a site that is not `lan` or `car`, or a number that is not 8 digits, is "not found" without a call.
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
- Admin (web), the settings and the catalog (`settings/`, `catalog/`). `/settings?site=` has the site's labor rate in one field, formatted
  from the API's answer, saved with the version (`expectedUpdatedAt`; a 409 offers Reload, a 400 puts the API's sentence under the
  field); the page checks only that the text is a number. **For car** the same form has the **install times**: a field "Install time:
  <service label> (minutes)" for each service of the contract (imported, never copied, with the contract's limits in the hint: whole
  minutes from 0 to 480 in steps of 15), filled from the API's `installMinutes`, saved in the same PUT as the rate (only the times that
  changed are sent; a time that is not whole digits is said under its field without a call, the API's sentence for the range and the
  steps, `installMinutes.<service>` on that field), with a line that says what they do: the length of a car install booking is the sum of
  its services' times plus the vehicle's adjustment, rounded up to the whole hour and held to 1 to 8 hours, the customer never chooses it,
  a change applies to the next booking and a booked appointment keeps its length, no email. Lan's page is as it was (no times, the
  button says "Save labor rate"). `/catalog?site=&active=&q=&category=` lists a site's items (name and code, category,
  unit, price, and On or Off in words; an item the public quote needs carries "Needed by the public quote"); the filters live in the address,
  the categories and unit types come from the API. `/catalog/:site/new` and `/catalog/:site/:id` are one page: the item's fields, an
  **Active** checkbox on the same line as its label (it applies at once, and is disabled with the API's reason while an item the public quote
  needs is on), the parts editor (pick an item, a quantity, Remove; **no up or down buttons, because the table keeps no order**; saved whole
  with the version, each 400 said under the part's code), the items that use this one, and Delete, offered only when the API says
  `canDelete` (with its reason when it does not) and confirmed in the page, never with `window.confirm`. The unit type of an item the
  public quote needs is disabled with the API's reason. What the admin types is kept through a failed save, and a 409 offers Reload. Both
  pages say what a change does (a price applies at once to the public calculator and to new quotes; a saved quote keeps its prices until
  it is saved again in the builder; invoices never change; no email). Every amount shown comes from the API and is only formatted. The site, the
  id and the filters in the address are untrusted: an id that is not a hyphenated GUID, or a site that is not `lan` or `car`, is "not found" without
  a call.
- Admin (web), the vehicle prices (`vehicle-prices/`). The nav has **Vehicle prices** (`/vehicle-prices`), the car site's list of vehicles that
  get an instant price (the API is "Admin vehicle prices" above; the site is always `car`, so no route or call names one).
  `/vehicle-prices?q=&service=&active=` lists the entries (make and model, years as "2018–2022" or one year, service, labor hours, parts and On
  or Off in words, and the **install time** as "+30 min" or "−15 min", empty for 0); the filters live in the address (a select applies when changed (with the search text typed so far), the search when submitted), a `service` that is not in
  `contracts/car-options.json` or a state that is not all, on or off falls back to "all" with no error, an answer for filters the admin has since
  changed is dropped, the list says in words when the API cut it ("Showing the first 1,000 prices"), and an empty list says a car quote for a
  vehicle not on it stays a request. `/vehicle-prices/new` and `/vehicle-prices/:id` are one page: make, model, year from and to (number inputs;
  the contract's `vehicleYearMin` is a hint only), the service (a select of the contract's labels, which are imported, never copied, and so are the
  make and model limits), the labor hours, the **install time adjustment** ("Install time adjustment (minutes)", a signed whole number as text:
  empty is 0, text that is not a whole number is said under the field without a call, the range and the steps are the API's to say, with the
  contract's limits in the hint and a link to the car settings where the base times are), and the **parts** editor, all saved whole with the version (`expectedUpdatedAt`) in one PUT (a new entry is
  one POST, then the page goes to `/vehicle-prices/<id>` in place of itself, carrying whatever was typed while the POST was out, which shows
  there as unsaved changes: `VehiclePriceCarry`). The parts are picked from `GET car/quotes/builder` (the items the API
  accepts as a part), with a quantity and Remove, **no up or down buttons, because the table keeps no order**, at most 20; a stored part the API no
  longer accepts (its item was turned off) keeps its row with its code and name, says so in words and can only be removed; when the builder cannot be
  read the stored parts still show and save, and adding a part says it can't be done now. **Active** is a checkbox on the same line as its label,
  applies at once and goes back when refused (not shown for a new entry). The **Instant price** panel is the API's own verdict on the saved
  entry: "Gives an instant price" with a check mark, or "Does not price: <the API's reason>" in words, never by colour alone, the car labor
  rate formatted or "The car labor rate is not set" with a link to `/settings?site=car`, and each part's price now; **the page decides nothing and
  computes nothing** (no total, no priceability rule, an unread amount is never $0.00). The page says what an entry does, and only that: a car quote
  gets the price at once when its vehicle matches, the customer says we supply the parts and every service they chose has an active price, any other
  stays a request, a saved quote keeps its prices, no email. A 400 goes on its field (`yearFrom` for the overlap sentence, a part's under that
  part), a 409 shows the API's sentence with Reload, what was typed is kept through a failed save, and Delete is confirmed in the page, never with
  `window.confirm`. The id in the address is untrusted: one that is not a non-zero hyphenated GUID is "not found" without a call.
- Admin (web), the files (`attachments/`). The quote, invoice and appointment pages each have a **Files** panel (`<aj-attachments-panel>`, one
  component for the three): the list from `GET .../attachments` (name as a plain download link to `GET .../attachments/{id}`, which the
  session cookie carries; a type word from the stored content type, the size formatted with `Intl.NumberFormat`, who added it and the Chicago
  date), an `<input type="file" multiple>` with a visible "Add files" label (`accept` is a hint only: **the page never decides the type**, the
  API's bytes check does) and a remove button that asks in the page (no `window.confirm`). A pick of more than 5 files is refused in the page
  with a sentence and sends nothing; a file over 50 MiB is refused before it is sent (the API checks too). The files are sent **one request
  each, in turn** (`ApiClient.upload`, `HttpClient` with `reportProgress`, the antiforgery header like every write), each with its progress
  and its result in words, the API's own sentence for a 400, 409, 413 or 503; the list is read again after each change. The route values are
  the detail page's own and are untrusted. The panel promises nothing the API does not do: no email, no preview.
- Admin (web), the visits and the errors (`telemetry/`). The nav has **Visits** (`/visits`) and **Errors** (`/errors`). `/visits?site=&from=&to=` asks
  `GET /api/admin/telemetry/visits` for the days in the address, and for the 30 Chicago days ending today when it has none (an address
  with a window the API would refuse, a site that is not one of the four or a bad day shows that default, never a 400). The site select
  applies when changed and the two day fields (`<input type="date">`) when Search is pressed; the page checks a window itself first
  (`rangeProblem`: the first and last day, 2000 to 2099, not backwards, at most 183 days after the first) and says why in words. It shows
  the totals (views, and the views with no referrer), then **tables first**: views per Chicago day, the top pages, the referrers, the
  countries (by name from `Intl.DisplayNames`, "Unknown" for the API's `unknown`) and the device classes. **Every number is the API's, only
  formatted** (`Intl.NumberFormat`). A bar beside a number is decoration (a CSS width as a share of the table's largest number, `aria-hidden`,
  no text on it, hidden on a phone) and never the only sign, and an answer with a total of 0 is "No visits in these days.", never a
  blank chart. `/errors?source=&site=&q=` is the consultations' list again for the error groups (the filters in the address, "Load more"
  through the cursor, an answer for filters the admin has since changed dropped): the type, the message (as text), the source in words
  (API or Browser), the site, how many times, and the first and last seen in Chicago time. `/errors/:source/:id` has what the last report of the
  group said (message, page or request path, browser, the group's fingerprint) and its stack in a `<pre>` that wraps. Every value is text:
  an error message with HTML in it is shown as typed. The source and the id in the address are untrusted: a source that is not exactly
  `api` or `browser`, or an id that is not a positive whole number of at most 18 digits, is "not found" without a call. The pages
  promise nothing the API does not do: no export, no alert, and nothing about visitors beyond what the beacon stores.
- Admin (web), the performance and the host status (`telemetry/performance-*`, `status/`). The nav has **Performance** (`/performance`).
  `/performance?site=&from=&to=` has the visits' filters, in the address and checked the same way (`visitsFiltersFromParams`, `rangeProblem`),
  and asks `GET /api/admin/telemetry/performance`. It shows the host status panel first, then **tables**: the page timings (page, site,
  metric, the 75th percentile, the **rating in words** and the samples), the thresholds of each metric (web.dev's, at the 75th percentile:
  LCP good up to 2,500 ms and poor over 4,000; INP 200 and 500; CLS 0.1 and 0.25; FCP 1,800 and 3,000; TTFB 800 and 1,800, `METRICS` in
  `performance-models.ts`) and the API latency per route (median, 95th percentile, requests, 5xx). A rating is **a word, with a check mark
  on Good, from comparing the API's number with its metric's thresholds, never a colour alone**, and the thresholds are written beside it. **Every
  number is the API's, only formatted** (`Intl.NumberFormat`): the page computes no percentile, sum or rate. A page timing is listed once it has
  5 samples, and the page says how many combinations were left out (`sparse`) and when a table is cut at 200; it says that the site narrows the
  page timings only. No samples, one route, and an answer it cannot read are each said in words, never a table of `undefined`.
  **The host status panel** (`<aj-host-status>`, its own lazy chunk, on the performance page and, deferred, on the home page) asks two things when
  it opens and when Check again is pressed (it checks nothing in between): `GET /api/admin/status` (the PC is "Up" when it answers, "Not
  answering" for an offline or 503 answer, "Answered with an error" for any other failure; for a 5xx other than the 503 the notice says the
  PC answered with a server error before it could read its status, that the sign-in check reads the database on every request so **the usual cause
  is a database that is not answering, and that the page cannot tell**; it never says the database is down without the API's `db: "down"`) and `GET /healthz` **on the page's own origin** (the
  edge, which served the page and answers it itself with `{"status":"ok"}`, so there is no cross-origin call and the edge's CSP `connect-src 'self'`
  allows it; the Pi is "Up" only for exactly that body). The database and the outbox come from the status answer, so with the PC not answering
  they are "Unknown", never "Up", and the edge is still shown as up. It says what the API knows and no more: failed email is counted and said in words
  ("will not be tried again"), with a pointer to issue #15 when SMTP is not set; with SMTP not set, queued email "waits and none is sent". **It never says
  email is being sent**, and nothing about a delivery that the API does not record. The home page's panel is inside the deferred block with the other
  queues, so the initial bundle gets only the nav entry, the route and the one extra dependency.
- `e2e/admin.spec.ts` signs in for real: its `@up` tests run in the Playwright project `admin-api-up`, whose browser maps
  `*.localhost` to `EDGE_API_TUNNEL_ORIGIN`, the tunnel listener (8081 in `scripts/web-e2e.sh`, 8091 in CI) of the edge with the
  API, because only that listener tells the API the request is https (Chromium treats `http://*.localhost` as a secure context and
  keeps the Secure `__Host-` cookies); the `@down` tests run in `admin-api-down` on the API-down edge (the sign-in page, and the performance page, which says the PC is not answering and still shows the edge as up). There is no test-only https
  switch. `scripts/web-e2e.sh` and CI's `web` job make two accounts with `--create-admin
  --password-stdin` before Playwright starts: `e2e-admin@example.test`, which every test signs in as, and
  `e2e-admin-signout@example.test`, which only the sign-out test uses (a sign-out updates the account's security stamp and ends all
  its sessions, so parallel tests must not share that account). Each has a per-run random password, piped to stdin, never an
  argument or a log line, passed to Playwright as `E2E_ADMIN_PASSWORD` and `E2E_ADMIN_SIGNOUT_PASSWORD`. The tunnel listener takes one bare `CF-Connecting-IP` as the client IP, so each test
  sets an address of its own (TEST-NET-1, `192.0.2.x`), and the failed-sign-in budget (3 per 15 minutes) and the admin rate limit
  are per test, never shared with the lan `@up` blocks; the budget of each address is written at the top of the spec. A test
  that fails a sign-in on purpose uses an email nobody has unless it is the one wrong password of the run (five on the real
  account lock it for 30 minutes).
- Each site stands alone: there is no cross-site navigation, and only the main hub's tiles, and the one link in main's About page to the
  developer portfolio (the resume and work history live there, and are not copied), link to the other sites.
- The main app is the hub (`/`) plus three pages in a slim frame (`frame/main-frame.ts`: skip link, a header with the name and About / Blog
  with the current page marked `aria-current="page"`, the offline banner, `<main id="main">`, a footer with the RSS feed and Jackson's two
  public profiles; the not-found page has it too). The hub keeps its full-screen look, with no header, footer or skip link, and, pinned to the bottom of the
  screen (on a short screen it follows the tiles), one quiet row, a `<nav aria-label="More from Jackson">`: About, Blog and RSS only (the
  profiles are on the About page and in the footer). `/about` is personal
  (his photo, age, fiancé Emily, the cats Oliver and Mae; **never** the old phone number or the university email; the text is in
  `projects/main/src/app/data/copy.ts`, and a visible `PLACEHOLDER` marks what Jackson has not written), with a Person JSON-LD. The photo is
  `projects/main/public/jackson.jpg`, committed **with no metadata** (EXIF and GPS stripped, upright, at most 800 px, under 100 KB;
  `scripts/main-photo.test.mjs` checks it): process a new one the same way, never commit the original. `/blog` lists the posts and `/blog/<slug>`
  is a post, with a BlogPosting JSON-LD. The About page, the blog and a post are lazy routes, so the hub's bundle holds none of their text;
  `blog/:slug` matches only a slug of a post (`canMatch`, so any other path is the not-found page) and is prerendered once for each
  post. Dates are date-only (`YYYY-MM-DD`) and shown through `Intl.DateTimeFormat` in UTC, so no time zone moves the day. The look is
  main's own theme only (Syne and Figtree, `MAIN_TOKENS`), with a reading column of about 65 characters.
- **Adding a blog post** (the Markdown is converted at build time, never in the browser): write
  `apps/web/projects/main/content/blog/<slug>.md` (the slug is the file name: lower case words joined by single hyphens) that starts with a
  front matter block of `title`, `date` (a real `YYYY-MM-DD`, 2000 to 2099) and `summary`, then the Markdown. Start headings at `##` (the title
  is the page's h1; a `#` heading fails the build). Raw HTML in the Markdown is **escaped, not passed through**, and a link or image with a
  scheme other than http, https or mailto loses its address, as does a link that is only a `#fragment` (the page's base is `/`, so it would go to the hub).
  A post's image is a file you put in `projects/main/public/` (which the build copies whole) and write as `![alt](/<name>.<ext>)` (png, jpg, jpeg, gif, webp, avif or svg, the types the edge
  serves; no dot-prefixed name): any other address that looks like a file of this site (no slash, a query, `..`, a name that is not a file
  there or has another type) fails the build, and a remote picture shows only its alt text, since the edge's CSP allows only `img-src 'self' data:`. A
  task list shows `[x]` or `[ ]` as text (the sanitizer strips a checkbox), and a table scrolls inside its own box. Then run **`scripts/node.sh npm run blog`**, which rewrites
  `projects/main/src/app/data/posts.generated.json` (newest first, ties by slug); commit the post and that file together. `npm test` fails
  with "run scripts/node.sh npm run blog" when the JSON is not what the files give now, and the script exits non-zero naming the file for a
  bad slug, a missing or empty field, a date that is not a real calendar day, a duplicate slug or a file that is not `.md`. `marked` is the
  one dependency, pinned exactly and a **devDependency** (the runtime dependencies stay Angular, rxjs and tslib).
- The RSS feed is `/rss.xml` of the main host, written after the build by `scripts/feed.mjs` from `posts.generated.json`: RSS 2.0, the channel
  link `https://actionjacksoninstalls.com/blog`, one `<item>` for each post with an absolute `link`, a `guid isPermaLink="true"`, a `pubDate` (RFC 822,
  00:00 UTC of the post's day) and the summary as `description`, every text XML-escaped. It is not in the sitemap. The edge serves it
  through its content type table (`.xml`), and `e2e/main.spec.ts` asserts the type. Every main page has the `<link rel="alternate">` to it
  (`index.html`).
- The dev app is Jackson's portfolio, at the legacy paths: `/`, `/projects`, `/projects/<slug>` (prerendered once per project through
  `getPrerenderParams` in `app.routes.server.ts`; a slug that is not a project falls through to the not-found route), `/about` and
  `/resume`. Its look is purple on near-black, one colour, with Bricolage Grotesque and Instrument Sans self-hosted
  (`fonts-dev.css`, tokens in `tokens-dev.ts`, the look in `projects/dev/src/styles.css`). The content is in `projects/dev/src/app/data/`:
  `projects.json` and `resume.json` (copied from the frozen `frontend/data/`) with typed accessors (`projects.ts`, `resume.ts`; a project's kind
  word comes from its one kind tag, a private project has no GitHub link at all) and the typed copy in `copy.ts`. The resume page has a
  print stylesheet, and `/resume.pdf` is that page printed: **`scripts/resume-pdf.sh`** (after `npm run build`) prints it in the Playwright
  image into `projects/dev/public/resume.pdf` and writes the SHA-256 of `resume.json` to `projects/dev/resume-pdf.sha256`; both are
  committed and the build only copies the PDF. `npm test` fails with "resume.json changed: run scripts/resume-pdf.sh" when the data no
  longer matches the hash; run the script again after a change to the resume page or its print styles too (the hash cannot see those).
- The lan app is the ported business site (`/`, `/about`, `/services/{networking,smart-home,cameras,wiring}`, and the
  consultation request form at `/get-started`, the quote builder at `/quote` and the booking page at `/book`). Its look is "Signal Path", green only: Unbounded headlines and Outfit text over deep-green glows, a
  pill-button header with a Services dropdown (a menu button below 62rem), a slim footer, and on the home page the network-path diagram
  under the hero. Every page is in that one design (the about, service and form pages reuse the home page's rows, path, cards and
  rate card, and a short hero on the forms and the not-found page), with no purple, orange or cyan, no monospace type and no
  eyebrow labels anywhere on lan. The one colour that is not green is the error red (`error` in `tokens-lan.ts`, #fca5a5, AAA on
  the page and both surfaces): an invalid field has a 2px red edge, and its message is bold red with a red bar and the
  words "Error:" for a screen reader, so the red is never the only sign. The frame (`lan-frame.ts`: header bar, footer) is built from the shared skip
  link and offline banner; the look is `projects/lan/src/styles.css`, with colours from the tokens (every pair in
  `tokens-lan.ts` is AAA). Menus and FAQs are `<details>`, so they work without script. Page copy is typed constants under
  `projects/lan/src/app/data/` (prices are copy, never computed). Structured data (JSON-LD) is written into `<head>` by
  `useJsonLd` (`<` for every `<`). `e2e/contrast-audit.ts` reads the real pixels behind every piece of text (axe cannot
  judge text on gradients), so any new background behind text is checked by `e2e/lan.spec.ts`.
- The car app is the car site (`/`, `/about`, `/services/{car-audio,remote-start,security,lighting}`, and the three forms `/get-started`, `/quote` and `/book`). Its
  look is "Dash": a near-black page (`tokens-car.ts`, every pair AAA) with **orange as its only accent** (no green, purple, cyan or blue; the one colour
  that is not orange is the error red, `#fca5a5`, for form errors), and **Archivo** (self-hosted, `fonts-car.css`, one variable file with weight and width axes) as
  its only typeface: headlines at 125% width, text at normal width, no monospace type. The signature is **the dial** on the home page
  (`ui/dial.ts`): a gauge of four arcs, one for each service, with tick marks, a hub and a needle, **plain SVG made from numbers in the component, so the
  prerendered HTML has all of it** with no script. Each arc has a label that links to its service page. The needle sweeps once when the page loads, by a
  CSS animation (`dial-sweep`, 1 iteration), and **never under `prefers-reduced-motion`**, where it rests pointing straight up. On a narrow screen (under 46rem) the
  SVG labels are hidden and the same four links are a list under the dial (`ul.dial-list`). The one solid orange field is the quote panel ("Priced at once" and
  "A request"), which says only what the API does: **a car quote is a request we price, unless the vehicle and every service the customer chose are on our price list and the
  customer says we supply the parts, and then it is priced at once**; it promises no email and no time. The services are **the contract's** (`contracts/car-options.json`, through
  `data/options.ts`): their order, labels and values come from it, the page of a service is `/services/<value>`, and `data/services.ts` adds only the copy, throwing
  (and its spec failing) for a contract service it has no copy for. The dial's short names ("Security", "Lighting") are that copy, not labels. The words are
  typed constants in `projects/car/src/app/data/` (`copy.ts`), with a visible `PLACEHOLDER` (a chip, `<aj-text>`) where Jackson has not written the text, and the
  ballparks are written "from $PLACEHOLDER", never computed. The frame (`frame/car-frame.ts`: shared skip link and offline banner, a header with a Services menu
  (`<details>`), About, Book and the Get a quote button, a Menu button below 46rem, `<main id="main">` and a slim one-row footer) has no strip of links to other
  sites. Menus and the questions are `<details>`, so they work without script. Structured data is written by `useJsonLd`: the business on every page, the questions on
  the home page, and a Service, breadcrumbs and the questions on a service page. **There is no holding page left**: all three form pages have their forms, described in the next two bullets. The look is `projects/car/src/styles.css`, with the colours from the tokens;
  `e2e/car.spec.ts` checks every page with axe (`wcag2aaa`), the pixel contrast audit, the dial and that no API call is made but the beacon.
- **The car forms** (`projects/car/src/app/forms/`; the pages are lazy routes, `pages/get-started.ts`, `pages/quote.ts` and `pages/book.ts`, prerendered with the form in them).
  They follow the lan forms' pattern and are built from the API's own rules (see "Car public forms"): the option lists and limits are imported from
  `contracts/car-options.json` (`data/options.ts`), every word is in `data/form-copy.ts` (the booking form's own words in `data/booking-copy.ts`, a file of its own so the lazy page's text stays out of the initial bundle, which holds `form-copy.ts` whole, and `scripts/build-output.dist-test.mjs` checks it; `copy.spec.ts` reads both: the business speaks as we, us and our, and the
  brand is only the full "Action Jackson Installs"), the submit button is disabled in the prerendered HTML until the app runs, there is no API call to render, a
  checkbox or radio is on one line with its label, and an error is a 2px edge in the error colour plus a bold message with a bar and "Error:" for a screen reader.
  **`/get-started`** posts `POST /api/car/consultations` (`customer`, `vehicle` with the year as a number, `interestedServices` in the contract's order, an optional
  `message`, the hidden `honeypot`) and shows the 201's eight-digit request number; its success copy says only that we will be in touch, never a time or an email.
  **`/quote`** posts `POST /api/car/quotes` (the same, with `kind` `car-install`, `services`, `equipment` and an optional `description`). **Its price panel shows only
  what `POST /api/car/quotes/calculate` answered**, asked for 500 ms after the last change once the vehicle (a year in the contract's range, a make, a model), at least
  one service and an equipment answer are valid, one call per settled change, an answer for older inputs dropped, and none asked once the quote is sent. A
  priced answer shows its lines, subtotal and total (and a deposit only when above 0), formatted with `Intl.NumberFormat` and never added or rounded; **a quote that
  is not priced (`priced: false`) is said in words to be a request we price, never $0**, and for an equipment answer other than `we-supply` the panel adds that a quote
  with your own parts, or with parts you are not sure about, is always a request (the API's rule: `WE_SUPPLY` in `data/options.ts`, a spec checks the contract still
  lists it); waiting says "Updating the price…" and offline and any unreadable answer say so with "Try again", never an older answer as current. The confirmation shows the 201's quote number, says it
  is needed to book and links to **`/book?quote=<number>`** with the email the quote was made with in the router's navigation state (`[state]`), never in the address (no link
  when the answer has no number), and, for a priced quote, the total **of the 201**; a request shows no amount. The
  `@up` specs are `e2e/car-forms.spec.ts` (Playwright project `car-forms-up`): the API's limits are per client IP and the lan blocks use up the budget of the LAN
  listener's one address, so they go through the **tunnel listener** (`EDGE_API_TUNNEL_ORIGIN`) with a `CF-Connecting-IP` of their own, TEST-NET-2 (`198.51.100.11` for the
  consultation: a 400 and a 201, 2 of 3 per 15 minutes; `198.51.100.12` for the quote: 3 calculates of 30 a minute and a 400 and a 201, 2 of 3 per 15 minutes; `198.51.100.13` for the booking:
  a quote create through the form (1 of 3 per 15 minutes) and its 2 calculates, 3 length calls and 3 availability reads (6 of the 30 a minute that the two share),
  and 2 booking posts, a 201 and then the same quote again, a 409: 2 of 5 per 15 minutes). The fresh database
  has no vehicle price, so those quotes are requests; the priced path is covered by the unit specs. The checks that need no API (prerender, client checks, offline, axe, the pixel
  contrast audit with errors showing) are in `e2e/car.spec.ts`, untagged, in the `chromium` project.
- **The car booking page** (`projects/car/src/app/forms/booking-form.ts`, `pages/book.ts`; the API is "Car public forms"). It books a **Consultation** (`car-consult`, one
  hour, said so on the page) or an **Install** (`car-install`) for a quote the visitor has: the quote number (8 digits, prefilled from `?quote=` only when it is 8 digits,
  else ignored), the email (prefilled from the router's navigation state when the quote page passed it, never from the URL), the kind (the contract's `booking.kinds`, radios on
  one line with their labels), a day and time, an optional phone and notes (the contract's `notesLength`) and the hidden honeypot. **An install's length is the API's and
  the page never computes it**: once the kind is Install and the quote number and the email are both valid, the page asks `POST /api/car/appointments/length`
  `{ quoteNumber, email }`, 500 ms after the last change, one call for each settled pair, an answer for an older pair dropped, and says it in words from the answer only
  ("This install takes about 3 hours."; `durationWords` formats the minutes: no sum, no rounding). The API's 404 sentence goes on the quote number field (a 400 on the field it
  names); offline, a limit and any other failure are said in words with "Try again". **No length, no days**: the day picker of an install appears only while there is a
  length for the pair on the page now, and asks `GET /api/car/availability?kind=car-install&durationMinutes=<the answer>`; a consultation asks `kind=car-consult` and no length.
  **The booking body never carries `durationMinutes`** (the API refuses one for an install, and reads the length again, inside the booking). **What decides the open times
  clears the chosen day and time**: the kind, the quote number or the email of an install (even when the new answer is the same length), the window (Earlier and Later, 31
  days at a time, 90 days ahead) and a reload that fails or is offline; the open times and the length are each kept with the request they answer, so a day that is not on
  the screen is never shown or sent, and a submit with none chosen says "Choose a day." and sends nothing. After a refusal of the time (a 409 or a 400 on `date` or `time`) the
  open times are asked again, and for an install its length too (the API reads the length again inside every booking, so a length cached for the pair could be out of
  date): the day stays only while it is still listed, and a length that changed drops the choice. Choosing another kind also takes the length call's 404 sentence off the quote number. Days and times are Chicago time through `@aj/shared`'s `booking-dates`, labelled Central Time. Each
  submit sends an `Idempotency-Key` (`uuidV4`), the same while the request is the same. The 201 shows the reference, the kind and the start and end **from the answer's
  `startsAt` and `endsAt`**; a refusal with a sentence (404, 409, 422) is shown with it, the 24-hour 429 as rate-limited with its detail, and a 400 on its fields. It promises
  no email and no reminder (SMTP may be off, issue #15). The `@up` test is in `e2e/car-forms.spec.ts` (above); the API-down checks are in `e2e/car.spec.ts`.
- The consultation form (`projects/lan/src/app/forms/consultation-form.ts`) posts to `POST /api/lan/consultations`. Its option
  lists are imported from `contracts/lan-options.json` (`data/options.ts`), never copied. The page is prerendered with
  the submit button disabled until the app runs (a click before that must not submit natively), and it makes no API call to
  render. Client checks state only what the contract says; the name and phone formats are the API's, shown from its 400.
  The shared library has the helpers the quote, booking and car forms reuse: `ApiClient.post(path, body, { headers })`,
  `mapFieldErrors` (the API's JSON-path errors onto a form's fields), `<aj-form-status>` (sending, sent, field errors,
  429, offline, failed, in one pair of live regions) and, for both booking pages, `lib/booking/` (`booking-dates`, `uuid` and `open-days`: the
  availability and instant parsers, which treat the API's answer as untrusted; lan and car import them from `@aj/shared`, there is no second copy). The success copy says only what the API does: the email is queued, and
  SMTP may be off (issue #15), so it promises no time and no email.
- **Data from the edge's snapshot.** While the PC is down the edge answers `quotes/calculate` and `availability` (and, for lan, `quotes/pricing`) from its snapshot, and a form that shows
  such an answer says so in one plain sentence next to the data, with the snapshot's time in Central Time (`ApiClient.getRead` and `postRead`, above): lan's quote and car's quote say "These prices are from our
  last update, <time>, because our booking system isn't answering right now." (car: "This answer is ...", under a priced answer or a request alike), and both booking pages say "These open times are from our last update, ...".
  With no usable time it reads "from our last update because ..." with none. The note lives in the same state object as the price or the days it came with (lan quote `PriceResult`, car quote
  `PriceResult`, lan and car booking `Slots`), so it is never next to the answer of another request, a live answer carries none, an answer being waited for shows none, and a failed
  reload drops it. It is a paragraph of text (never colour alone), in the notes' own pair, and the quote pages also read it out with the total. It promises nothing: a quote or a booking
  is still the edge's 503 while the PC is down (the offline submit status is as it was), so it says nothing is saved, queued or emailed; that is unit 22. A car install's length is not an offline
  read (`POST /api/car/appointments/length`): offline an install shows its length-unavailable state and asks for no days. Car's words are `QUOTE.snapshotNote` (`data/form-copy.ts`) and
  `BOOKING.snapshotNote` (`data/booking-copy.ts`).
- The quote builder (`forms/quote-form.ts`, `POST /api/lan/quotes`) and the booking page (`forms/booking-form.ts`,
  `POST /api/lan/appointments`) follow the same pattern and are lazy-loaded pages. **Every amount on them comes from an API
  answer** (`POST /api/lan/quotes/calculate` for the live price, the 201 for the quote): the browser formats a number with
  `Intl.NumberFormat` and never adds, multiplies or rounds one. While there is no answer for the counts on the page (waiting,
  offline, any error) the price panel says so, never $0 and never an older answer as current; a whole-home quote has no price
  (the API sends a total of 0 on purpose) and shows only its deposit. The price is asked for 500 ms after the last change, one
  call per settled change, and an answer for older counts is dropped. The quote's success links to `/book?quote=<number>`; the
  email goes in the router's navigation state, never in a URL. There is no customer email for a quote, and a booking's
  confirmation email may be off (issue #15), so neither page says one was sent.
- Booking dates and times are Chicago time (`America/Chicago`), the business's: the window of open days starts at today's date
  **in Chicago** (`@aj/shared`'s `lib/booking/booking-dates.ts`, `Intl.DateTimeFormat` with the time zone, never `toISOString()`, which is the UTC day),
  covers 31 days at a time and stops 90 days ahead; start times are labelled Central Time. Each submit sends an
  `Idempotency-Key` (a UUID v4 from `crypto.getRandomValues`, `lib/booking/uuid.ts` in shared: `crypto.randomUUID` does not exist on plain
  http, which the LAN edge and the e2e edges are). The key stays the same while the request is the same, so a retry after an
  offline answer is the same request, and a change makes a new key. The API's refusals with a sentence of their own (404, 409,
  422) are shown with that sentence (`FormStatusState` `failed` with a `detail`), and the 24-hour 429 as `rate-limited` with its
  `detail`.

### Deploy (new stack, PC)
- The new backend runs from `deploy/pc/compose.yml` (project `action-jackson`): `api` (built from `server/`, with the repo root as the build context), `postgres`
  18, `redis` 8 (a cache) and `garage`. Garage, not MinIO: MinIO's community edition is discontinued. Only the API
  publishes a port, `192.168.1.195:8110`; the rest sit on an internal network.
- First run: `cp deploy/pc/.env.example deploy/pc/.env`, then fill every value except the optional ones (each comment
  says the `openssl` command that generates it). `deploy/pc/.env` is git-ignored; never commit it.
- Email is optional (issue #15): `SMTP_*` and `EMAIL_*` may stay empty. With `SMTP_HOST` blank the API's sender stays idle
  and every queued email waits as `Pending` in `core.email_outbox`; set `SMTP_HOST` (plus `EMAIL_FROM`, and `SMTP_USERNAME`
  with `SMTP_PASSWORD` if the server needs a login) and redeploy to deliver the queue. The names that may be empty are listed
  once, in `deploy/pc/env-lib.sh`, which `scripts/deploy.sh` and `scripts/deploy-lint.sh` both read.
- `scripts/deploy.sh pc` brings the stack up (idempotent): it refuses an empty or missing `.env`, runs
  `docker compose build --pull` (a build never pulls a base image it already has, and the Dockerfiles use the floating
  `dotnet/sdk:10.0` and `dotnet/aspnet:10.0`, so each redeploy picks up a .NET patch release) and `docker compose up -d --wait`,
  bootstraps Garage (`deploy/pc/garage-init.sh`: layout, the `aj-attachments` bucket, the API's key), checks `/healthz` shows `"db":"ok"` and prints each container's health. `scripts/deploy.sh pi`
  deploys the edge (below).
- Data lives in the named volumes `action-jackson_pg_data` (Postgres), `action-jackson_garage_meta` and
  `action-jackson_garage_data` (Garage). Redis keeps nothing. `docker compose down` keeps the volumes; never add `-v`.
- The API image is built from the repo root (`context: ../..` in `deploy/pc/compose.yml`, Dockerfile
  `server/src/ActionJackson.Api/Dockerfile`), because Core embeds `contracts/`. The root `.dockerignore` serves that build and
  the legacy API's (`docker-compose.yml`, `build: .`); `frontend/` builds from its own folder.
- `scripts/deploy-lint.sh` (part of `scripts/check.sh` and CI) checks both compose files (`deploy/pc`, `deploy/pi`) against
  these conventions, with mutation tests, and runs `scripts/deploy.sh pi` against fake `ssh`, `rsync`, `curl` and publish.

### Deploy (edge, Pi)
- The edge (`server/src/ActionJackson.Edge`) is the web tier: it picks the site from the `Host` header (`contracts/sites.json`),
  serves that site's prerendered files from `Edge:WebRoot`, answers the `www` and legacy-path redirects with a 301 that keeps
  the path and query, and proxies `/api/*` to the API with its own `X-Edge-Key`, `X-Client-IP`, `X-Client-Proto` and, on the tunnel listener, `X-Client-Country`. `/healthz` is the edge's own
  answer and never calls the API. With the API unreachable `/api/*` answers `503` (problem+json, `Retry-After: 30`), except the five offline reads below, which are answered from the snapshot (a 200 with `X-Data-As-Of`) while a usable one is held; to check that the API itself is down, ask the PC's `/healthz`, never the edge's `/api/*`.
  It needs `Edge__Key` (at least 32 characters, no default) and `Edge__ApiUrl` (no default); either missing stops startup.
- **Offline reads** (`Offline/`; the edge references Core and `Microsoft.Data.Sqlite`, pinned, whose bundle ships the native SQLite for linux-arm64 and linux-x64).
  While the PC is down the edge answers **five public reads itself**, from the snapshot of "Edge snapshot" above, and everything else under `/api` is the 503 it
  always was: `GET /api/lan/availability`, `GET /api/car/availability`, `GET /api/lan/quotes/pricing`, `POST /api/lan/quotes/calculate` and `POST /api/car/quotes/calculate`
  (exact paths and methods, matched ignoring case with one trailing slash allowed, as the API's routing does; a test compares the match with the API's). Each answer is the **API's own, from
  the same Core code** (`Availability.Parse` and `Answer`, `PricingResponse`, `PublicCalculations`, `JsonBodyReader`, `CarQuotePricing`) over the snapshot and **the edge's
  clock, never `asOf`** (today's date and a start's time are the edge's: a start of today that has passed is not offered, and a day that was past the window when the snapshot was made is answered by
  its rules, blackout dates and held times). Status codes and JSON are the API's, the 400, 413, 415 and 503 problem documents included (with their `traceId`), and every offline answer has
  **`X-Data-As-Of`** (the snapshot's instant in UTC, ISO 8601 with `Z`) and `Cache-Control: no-store`. **The edge never sends `X-Data-As-Of` on a proxied answer** (an upstream value is
  removed). The API's own rate limits (Core's `RatePolicies`: `catalog-read` for availability and the price list, `quote-calculate` for both calculates, 30 a minute each, one bucket per
  client address as the listener decides it) apply to the offline answers only, with the API's 429 document and `Retry-After`; a request the API answers is limited by the API. For the two POSTs the edge
  reads the body first (at most 32 KB and one byte, then forwards the same bytes, whole, so an API that is up sees exactly what the client sent).
  **When:** the breaker says the API is down, or the forward of one of the five fails before the response starts (refused, connect timeout, activity timeout), **and there is a snapshot
  that is not older than `Edge:SnapshotMaxAge`**. With none, or an older one, the request is forwarded as before (the 503 when the API is unreachable), never answered from it.
- The edge's state is `SnapshotStore`: the last snapshot in memory (one immutable object, swapped whole) and in SQLite at `Edge:DataDir/edge.db` (WAL, `PRAGMA user_version` 1, table `snapshot (id = 1, json, as_of,
  fetched_at)`, never the key; later units add their tables as further `user_version` steps). It is read through `EdgeSnapshot.Read` at start (a row that no longer reads is logged and ignored; a database of a newer version stops startup; a damaged file
  is logged and the edge keeps the snapshot in memory only), and a newer snapshot is written before it replaces the held one. A snapshot with an `asOf` not after the held one's is not taken (the API's clock decides, not the order of arrival), and one more than an hour ahead of the edge's own clock is refused and logged (the PC's clock was wrong: it would shut out every correct one after it, and never age out); a stored one that far ahead is ignored at start.
  `SnapshotRefresher` (a loop of `OfflineWorker`) fetches `GET {Edge:ApiUrl}/internal/edge/snapshot` with the edge's `X-Edge-Key` (that request only, never logged) at start and every `Edge:SnapshotInterval`, and **soon after a forwarded
  write the API answered with a 2xx** (any method but GET, HEAD and OPTIONS under `/api/`, except `/api/{site}/beacon` and the POSTs that only read: the two calculates and `POST /api/car/appointments/length`),
  at most one fetch in flight and one more waiting, so a burst of writes is two fetches. The answer must be 200 `application/json`, at most `Edge:SnapshotMaxBytes`, and pass `EdgeSnapshot.Read`; anything else is logged
  (a status or an exception type, never the body or the key) and the held snapshot stays. `ApiHealth` (the breaker, the other loop) probes `GET {Edge:ApiUrl}/healthz` every `Edge:HealthInterval` and is **Up only on a 200 whose JSON has `"db":"ok"`**: a refusal, a
  3-second timeout, any other status (the API's `503 {"db":"down"}` included) or other text is Down. It starts Up, so a fresh edge with a working API never answers offline; a forward whose connection cannot be made (refused, no route, an address that does not resolve) marks it Down at once (a connect that timed
  out, a request that failed for what the client sent, and a timeout of a request the API was working on do not: the next probe decides, within `Edge:HealthInterval`), and one good probe marks it Up and asks the refresher for a fresh snapshot. Neither loop can stop the edge: each failure is logged and the loop goes on. Neither is a hosted service of its own: `OfflineWorker` runs them.
- The offline settings, all optional, any value outside its range stops startup naming the setting: `Edge:DataDir` (default `/app/data`, which must exist and take a new file), `Edge:SnapshotInterval` (5 minutes; 1 minute to 1 hour),
  `Edge:SnapshotMaxBytes` (8 MiB; 64 KiB to 64 MiB), `Edge:SnapshotMaxAge` (7 days; 1 hour to 30 days) and `Edge:HealthInterval` (10 seconds; 2 seconds to 5 minutes). The Pi's compose file keeps `/app/data` on the named volume `edge_data`
  (`docker compose down` keeps it; never add `-v`), and `deploy/pi/Dockerfile` makes the folder owned by the app's user before `USER`; `scripts/deploy-lint.sh` checks the mount. `scripts/web-e2e.sh` and CI's `web` job give each of their three edges a data folder of its own, so the API-down edge has
  no snapshot and keeps answering 503, and only `edge-snapshot` (see "Web") takes one. The web app's `ApiClient` (`@aj/shared`) treats an answer with `X-Data-As-Of` as offline (`online` is false), so the offline banner stays on while the PC is down even when the edge answered a read, and `getRead` and `postRead` (the same calls, for the five reads the edge can answer from its snapshot) give the body together with `{ fromSnapshot, asOf }` for that one answer. The header is untrusted: `asOf` is a date only for exactly one value of the form `YYYY-MM-DDTHH:mm:ss` with up to 7 fraction digits and `Z` that is a real instant (`parseAsOf`); any other value is still `fromSnapshot: true` with `asOf: null`, and no time is shown. `formatAsOf` writes the time in Chicago (`Intl.DateTimeFormat` with the zone, never `toISOString()`), "Monday, November 23, 2026 at 12:00 PM Central Time". **The banner** (`OfflineBanner`) says, with or without a snapshot: "We can't reach our booking system right now, so requests and bookings can't be sent. You can still browse. Please try again later, or email us at" and the address, a `mailto:` link built from the email entry of `lib/sites/socials.ts`. The sites publish no phone number, so none is shown and nothing stands in for one. The forms keep the shorter `OFFLINE_COPY` in their own slots (a failed submit, an unreachable list).
- `scripts/deploy.sh pi` runs on the PC (.195) and is idempotent. It reads `EDGE_KEY` from `deploy/pc/.env`, so the Pi and
  the API cannot drift, publishes the edge for `linux-arm64` into `build/pi/` (git-ignored), stages one folder per site key of
  `sites.json` (from `apps/web/dist/<key>` when that exists, otherwise `deploy/pi/placeholder/`), rsyncs the stage to
  `/srv/action-jackson-edge` on the Pi (`AJ_PI_HOST` and `AJ_PI_DIR` override the ssh target and folder; the folder name must end
  in `action-jackson-edge`), writes the Pi's `.env` over ssh's stdin (the key is never in an argument, a log or the stage), runs
  `docker compose build --pull` (the current `dotnet/aspnet:10.0`, so a redeploy picks up a .NET patch release) and
  `docker compose up -d --wait` there and checks `/healthz`, the lan host, the `www` redirect and a proxied
  `GET /api/lan/quotes/pricing` from .195, which must come from the API (an answer with `X-Data-As-Of` is the edge's own snapshot and fails the check). The Pi never builds .NET: `deploy/pi/Dockerfile` copies the published edge and makes its data folder.
- The compose project is `action-jackson-edge` (the legacy stack on the Pi is `action-jackson`: never touch it). The edge has two
  listeners, told apart by the connection's local port, never by a header: `HTTP_PORT` (8080, published on the LAN as
  `192.168.1.69:8180`) is untrusted and its client IP is the connection's address; `TUNNEL_PORT` (8081, published only as
  `127.0.0.1:8181`) is cloudflared's, and there one valid bare `CF-Connecting-IP` is the client IP. At the cutover the tunnel's
  hostnames point at `http://localhost:8181`; until then the edge is LAN-only.

### Docker (legacy stack)
- `docker compose up --build -d` — build and start all 3 services
- `docker compose ps` — verify health status
- `docker compose logs -f` — follow logs

Agents should always test after changes:
1. **FIRST**: Run `npm test` (backend) and `cd frontend && npm test` (frontend) to ensure all tests pass
2. **THEN**: Smoke-test critical paths:
   - Backend: `/healthz` returns 200 with `{app: 'ok', db: 'ok'}`
   - Frontend: `npm run build` succeeds
   - Docker: `docker compose ps` shows all services healthy
3. Verify both domain variants work correctly (`business` and `portfolio`)

## 3. Code Style & Conventions

### Backend (JavaScript/Node.js)
- Use `const` / `let`; avoid `var`
- Prefer clear, descriptive names for functions/variables
- Two-space indentation
- All API responses are JSON (no HTML rendering from the backend)
- When adding dependencies, update both `package.json` and lockfile
- Always write tests for new functionality (see `/tests/` for examples)
- Do not commit secrets or `.env` contents

### Frontend (TypeScript/React/Next.js)
- TypeScript with strict mode
- Next.js App Router conventions (page.tsx, layout.tsx, route groups)
- Tailwind CSS for styling (no inline styles or CSS modules)
- React components use functional style with hooks
- Path aliases via `@/*` (maps to frontend root)
- Framer Motion for animations
- API calls through `lib/api.ts` (public) or `lib/admin/api.ts` (admin)

## 4. Git & Commit Guidelines

- Branch naming: descriptive, e.g., `feat/add-portfolio-section`, `fix/docker-healthcheck`
- Commit messages: imperative mood, concise, with prefix (`feat:`, `fix:`, `docs:`, `chore:`, `refactor:`)
  - Example: `feat: add consultation intake form`
- Small, incremental commits preferred over large sweeping changes
- Include rationale and test steps in PR description
- Avoid committing `node_modules/`; ensure `.gitignore` is respected

## 5. Agent Behavior Rules

- **Clarify before large assumptions.** If domain separation, content intent, or architecture changes are ambiguous, surface questions rather than guessing.
- **Test-driven development.** Run `npm test` (backend) and `cd frontend && npm test` (frontend) before and after changes. Write tests for new features.
- **Incremental & testable.** Make one logical change per commit/PR when possible.
- **Fallback safety.** If a change risks breaking startup, include rollback notes or a safe fallback.
- **Dependency updates.** Detect outdated or vulnerable dependencies; propose updates, run install, and validate that the app still boots AND tests pass.
- **Dual-domain awareness.** Domain routing is handled by Next.js middleware (`frontend/middleware.ts`). The `dev.` subdomain is rewritten to `/portfolio` paths. The Express backend is domain-agnostic. Preserve this separation unless explicit direction is given to alter it.
- **Backend is JSON-only.** The Express API returns JSON responses exclusively. No HTML rendering.

## 6. Security & Reliability

### Admin Authentication
- JWT access tokens (15-minute expiry) + refresh tokens (7-day expiry)
- bcrypt password hashing with account lockout (5 failed attempts, 30-minute lock)
- Role-based access: admin/superadmin hierarchy
- CSRF protection on state-changing requests
- Frontend admin routes protected by Next.js middleware JWT verification (via jose)

### Rate Limiting
- Quotes: 3/15min, Calculations: 30/min, Scheduling: 5/15min
- File uploads: 20/15min, Admin API: 100/15min
- Consultations: 3/15min

### Core Security Practices
- Never store or commit credentials. Use env vars or external secret stores
- Sanitize external inputs. All user input is validated and escaped
- Serve over HTTPS in production (Cloudflare Tunnel)
- Audit and periodically review dependencies for vulnerabilities
- Health endpoint `/healthz` includes database connectivity verification
- MongoDB authentication required with strong passwords (12+ characters)
- Email uses app-specific passwords, never account passwords

## 7. Deployment Guidance

After a change is merged to the main branch:

1. **Pre-deploy**: Ensure `npm test` and `cd frontend && npm test` passed
2. Pull latest changes on the host
3. Rebuild and restart: `docker compose up --build -d`
4. Verify health: `docker compose ps` (all services healthy), `/healthz` returns 200
5. **Post-deploy testing**: Smoke test both domain variants
6. If using a webhook-based auto-deploy, ensure the webhook triggered a successful pull/build
7. Log any failures and, if needed, initiate rollback via git

**Docker architecture** (3 services):
- **mongo** (arm64v8/mongo:4.4.18) — port 27017, persistent volume
- **api** (custom Dockerfile) — port 3001 (internal), depends on mongo
- **frontend** (custom Dockerfile in ./frontend) — port 3000, depends on api, Cloudflare Tunnel labels

## 8. Contribution Process

- Fork/branch
- Implement and write tests for new functionality
- Test locally: `npm test` (backend) and `cd frontend && npm test` (frontend), then Docker build verification
- Commit with clear message
- Open PR with: what changed, why, how it was tested, and any side effects
- Await review before merging into main

## 9. Current System Status & Capabilities

### Implemented Features
- **Next.js Frontend**: React 18 + TypeScript + Tailwind CSS with App Router, domain-based routing via middleware
- **Admin Dashboard**: JWT-authenticated management for quotes, schedules, invoices, consultations, cost items, and settings
- **Consultation System**: Intake form with property details, service interests, status tracking, and admin notes
- **Cost Item Management**: Equipment/service catalog with categories, bill of materials, and configurable labor rates
- **Advanced Quote System**: Multi-step process with equipment catalog, real-time pricing, final summary
- **Professional Scheduling**: Conflict detection, business hours validation, email confirmations
- **Invoice Management**: Quote integration, auto-generated numbers, API security
- **File Storage**: MinIO/S3 integration with comprehensive security and audit trails
- **Enhanced Security**: JWT auth, rate limiting, input validation, spam protection, audit trails

### Available Services
- **Device mounting** ($10/device) - Physical equipment mounting
- **Client device setup** ($10/device) - End-user device configuration
- **Host/server device setup** ($50/device) - Server and network appliance setup
- **Media panel install** ($50/device) - Media distribution panel installation

### Equipment Catalog
- **Categories**: Gateways, Switches, Access Points, Cameras
- **Speed Tiers**: 1 Gig, 2.5 Gig, 5 Gig, 10 Gig compatibility matching
- **Smart Recommendations**: Automatic suggestions based on speed tier

### Domain Routing
- Next.js middleware (`frontend/middleware.ts`) handles domain detection
- `actionjacksoninstalls.com` → `app/(business)/` route group
- `dev.actionjacksoninstalls.com` → `app/portfolio/` (transparent rewrite)
- Express backend is domain-agnostic (JSON API only)

## 10. Overrides & Extension

More specific `agents.md` files can exist in subdirectories; tools should merge guidance, giving precedence to the more granular file when conflicts arise.

## 11. Example Safe Commit Message Prefixes

- `feat:` new feature
- `fix:` bug fix
- `docs:` documentation change
- `style:` formatting/style (no logic change)
- `refactor:` internal restructure (no behavior change)
- `test:` adding or updating tests
- `chore:` maintenance tasks
- `perf:` performance improvement
- `ci:` changes to automation/deploy pipeline
