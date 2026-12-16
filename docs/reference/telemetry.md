# Telemetry

Read before working on the beacon, retention, or the admin's visits, errors, performance and status pages.

## API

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
  rows that are `Sent` with `sent_at` older than `Telemetry:SentEmailDays` (30); and each business site's `offline_refusals` whose `received_at` is older than `Telemetry:RetentionDays`
  (one step for `lan`, one for `car`). **Never** `audit_log`, never a `Pending` or `Failed` email, and never an `edge_receipts` row: the edge sends a request again for as
  long as it has no recorded answer, and the run starts 30 seconds after the API does, so after a long outage a receipt deleted just before
  the resend that needs it would make a second consultation. A receipt holds no personal data of its own (a key, a hash, the number or the
  booked times) and belongs to a request or booking row that is kept anyway, so they do not grow on their own; `ix_edge_receipts_created_at`
  is no longer used by a step and stays (no migration). Each table is its own step, so a
  failure in one is logged and the rest still run, and it is tried again at the next run; it never stops the API. The time is the app's
  `TimeProvider`. The indexes it uses are `ix_page_views_site_at`, `ix_web_vitals_site_at`, `ix_request_metrics_at`,
  `ix_client_errors_last_seen`, `ix_server_errors_last_seen`, `ix_email_outbox_status_sent_at`, `ix_edge_receipts_created_at` and `ix_offline_refusals_received_at`.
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

## Browser beacon

- The telemetry beacon (`projects/shared/src/lib/telemetry/`, wired by `provideSite` for `main`, `lan`, `car` and `dev`; the admin sends
  nothing) reports to `POST /api/<site>/beacon` (the API side is "API" above, whose limits the browser builds to:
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

## Admin pages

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
