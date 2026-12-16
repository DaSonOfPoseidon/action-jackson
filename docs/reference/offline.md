# Offline reads and replays

Read before working on what the edge answers or takes in while the PC is down, or how a page shows it.

## The snapshot (API)

- Edge snapshot (`Offline/EdgeSnapshotEndpoint.cs`; the contract is Core's `Offline/EdgeSnapshot.cs`): `GET /internal/edge/snapshot` is what the
  edge answers the public reads from while the PC is down (the edge's half is in "The edge" below: it fetches this and keeps it). **Who may ask:** only a request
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

## The edge

- **Offline reads** (`Offline/`; the edge references Core and `Microsoft.Data.Sqlite`, pinned, whose bundle ships the native SQLite for linux-arm64 and linux-x64).
  While the PC is down the edge answers **five public reads itself**, from the snapshot of "The snapshot (API)" above, and everything else under `/api` is the 503 it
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
- The edge's state is a SQLite file, `Edge:DataDir/edge.db`, opened and stepped by `EdgeDatabase` for both stores that use it (WAL; `PRAGMA user_version` 2: step 1 is the `snapshot` table, step 2 the `queue` table of "The queue" below; a later unit adds a step, and a step that shipped is never edited). `SnapshotStore` keeps the last snapshot in memory (one immutable object, swapped whole) and in the `snapshot` table (`id = 1, json, as_of, fetched_at`, never the key and nothing about a visitor: the queue is the only table that holds one). The snapshot is read through `EdgeSnapshot.Read` at start (a row that no longer reads is logged and ignored; a database of a newer version stops startup; a damaged file
  is logged and the edge keeps the snapshot in memory only **and queues nothing**: with no database a write is the 503, never a request held in memory), and a newer snapshot is written before it replaces the held one. A snapshot with an `asOf` not after the held one's is not taken (the API's clock decides, not the order of arrival), and one more than an hour ahead of the edge's own clock is refused and logged (the PC's clock was wrong: it would shut out every correct one after it, and never age out); a stored one that far ahead is ignored at start.
  `SnapshotRefresher` (a loop of `OfflineWorker`) fetches `GET {Edge:ApiUrl}/internal/edge/snapshot` with the edge's `X-Edge-Key` (that request only, never logged) at start and every `Edge:SnapshotInterval`, and **soon after a forwarded
  write the API answered with a 2xx** (any method but GET, HEAD and OPTIONS under `/api/`, except `/api/{site}/beacon` and the POSTs that only read: the two calculates and `POST /api/car/appointments/length`),
  at most one fetch in flight and one more waiting, so a burst of writes is two fetches. The answer must be 200 `application/json`, at most `Edge:SnapshotMaxBytes`, and pass `EdgeSnapshot.Read`; anything else is logged
  (a status or an exception type, never the body or the key) and the held snapshot stays. `ApiHealth` (the breaker, the other loop) probes `GET {Edge:ApiUrl}/healthz` every `Edge:HealthInterval` and is **Up only on a 200 whose JSON has `"db":"ok"`**: a refusal, a
  3-second timeout, any other status (the API's `503 {"db":"down"}` included) or other text is Down. It starts Up, so a fresh edge with a working API never answers offline; a forward whose connection cannot be made (refused, no route, an address that does not resolve) marks it Down at once (a connect that timed
  out, a request that failed for what the client sent, and a timeout of a request the API was working on do not: the next probe decides, within `Edge:HealthInterval`), and one good probe marks it Up and asks the refresher for a fresh snapshot. Neither loop can stop the edge: each failure is logged and the loop goes on. Neither is a hosted service of its own: `OfflineWorker` runs them.

## Offline replays

The API's half is `Business/OfflineReplays.cs`, `Business/AppointmentBooking.cs` and `Platform/EdgeTrust.cs`; the edge's half is "The queue" below.
The admin's page for the refusals kept is a later unit of #1.

- **What is replayed:** consultation requests (lan, car) and bookings (the lan kinds, and car's `car-consult`), sent again in order once the API is
  back. Quotes never are: a quote's number comes from the database and a quote sends no customer email, so a queued one could not reach the
  customer.
- **The contract:** a replay carries the edge's key, `Idempotency-Key` and `X-Edge-Replay`, the instant the edge received the request
  (`YYYY-MM-DDTHH:mm:ss`, up to 7 fraction digits, `Z`). It counts only with exactly one valid key and exactly one such instant, not more than 5
  minutes after the API's clock. Anything else is an ordinary request, never an error. A booking replay without an `Idempotency-Key` is a 400; a
  consultation may go without.
- **Rate limits:** a replay skips `consultation-create` and `booking`, because the edge must count them at intake, per client address.
- **The cooldown:** a trusted replay of a consultation skips the 10-minute cooldown too. The cooldown compares with the time of the request, which
  for a replay is the API's time after the outage, not the time the edge told the customer "received"; the edge applies the rule at intake.
  An ordinary request, and one whose `X-Edge-Replay` is not trusted, keeps it. A booking replay keeps the 24-hour and one-per-quote rules.
- **A booking refused only for its time is kept** as `NeedsReview` at the requested time, a clash that only the database's overlap constraint
  catches included: the customer was told we have the request. It holds no time. Its 201 has `status` (`Scheduled` or `NeedsReview`); an ordinary
  booking's has none. The customer's email says no time is booked yet. Every other refusal is answered as for any request.
- **Any other 4xx is kept** in `<site>.offline_refusals`, in the same request, for the admin to answer by hand. The key is unique there, so one
  sent again is one row. If the row cannot be written the answer is a 500, so the edge keeps the request and sends it again. Nothing is
  written for an ordinary request, a 2xx or a 5xx.
- **`X-Refusal-Kept: true`** (`RefusalKept` in Core) is on the answer to a trusted replay once its 4xx is kept (the row is saved, or this key's row
  was already there): a validation 400, a missing or bad key, a 404, a 409, a 422 (the key used for another request), a 429 and a refusal of
  the body itself (413, 415). It is on nothing else: not an ordinary request, an untrusted replay, a 2xx or a 5xx, and not an answer whose
  save failed. The edge finishes a queued request only on a **201** or on a 4xx carrying it (any other 2xx, a 3xx, a 5xx and any other 4xx leave it queued: a 4xx without the header was not saved).
- **What Core holds for both sides:** `IdempotencyKeys` (the key's shape, its hash, the endpoint strings that are hashed, the two header
  names and the key sentences) and `PublicRefusals` (the cooldown and the 24 hours, the refusal sentences, and `ForTime`, which field and which
  sentence a start's check gives), so the edge repeats the API's answers from the same code.
- **Admin** (`Admin/OfflineRefusalAdmin.cs`): `GET /api/admin/offline-refusals` lists both sites without the bodies;
  `GET /api/admin/{site}/offline-refusals/{id}` adds `errors`, `body` and `idempotencyKey`. The body is untrusted: show it as text. `DELETE` there
  resolves one (the customer has been answered), and its audit row holds only the kind and status, never personal text.

## The queue (edge)

`Offline/OfflineIntake.cs`, `QueueStore.cs`, `OfflineReplayer.cs`, `HeldTimes.cs`. **The promise: a 202 is given only for a request that is on disk, and a
request leaves the disk only when the API has booked it or kept its refusal.** Customers are told "we have your request" on the strength of it.

- **What is taken in:** `POST /api/{lan|car}/consultations` and `POST /api/{lan|car}/appointments` (exact path, any case, one trailing slash), when the breaker says
  Down, or when the forward failed **before the request was sent**: the connection could not be made (`CouldNotConnect`), or the handler's connect timed out
  (`ApiProxy.RequestNotSent`). YARP reports a connect timeout and an **activity timeout alike as `RequestTimedOut`**, so the error says nothing and the exception decides:
  a connect timeout is a `TimeoutException` that names `ConnectTimeout` with no `IOException` or `SocketException` under it. An activity timeout (the API got the request
  and is slow), a reset or a failure of the body or the response is never taken in, because the API may have done the work: that stays the 503, and the form's retry
  has the same key. A test sends a request to an API that is slow, one that resets, and a connect that times out.
- **Headers.** The proxy removes an upstream `X-Queued` and `X-Refusal-Kept` from every answer it relays, as it does `X-Data-As-Of`: a page that reads `X-Queued` knows the edge wrote it.
- **What is not (the 503 stays, with no `X-Queued`):** quotes, `car-install` (its length needs the quote), every other write, a booking with no usable snapshot (older than
  `Edge:SnapshotMaxAge` or none), anything when the database is unavailable (never a queue in memory), when an insert fails (a full disk), and when the queue already
  holds 500 unsent requests. A write the intake does not take is still forwarded when the breaker is wrong and the API is up.
- **Intake, in the API's order** (the API's own documents: parity tests run both for the 400, 413, 415 and 429): the rate limit (`consultation-create`, `booking`; per client
  address, counted at the edge because the API skips them for a replay), the key (a bad one is the API's 400; a missing one gets a new UUID, which the replay sends),
  the body (`JsonBodyReader`: 413, 415, 400), the key's existing row (the same request is the same 202, whatever the row's state; another request is the 422), the
  parse and Core's validator (the 400), and then, in one critical section with the insert (`QueueStore.Admit`, so two requests that cannot both be told "received" never
  are): for a consultation the 10-minute cooldown (a waiting or sent one of this site and email received in the last 10 minutes); for a booking the quote's one booking
  (a waiting one for the quote number: the 409 `QuoteBooked`), the 24 hours (a waiting one of this site and email of any age, or a booked one received in the last 24 hours:
  the 429), and `BookingRules` over the snapshot plus the times the queue holds, by the edge's clock (`PublicRefusals.ForTime`: a 400 on the date or the time, or the 409), then
  the limit of 500 and the insert. The answers: 202 `X-Queued: true`, `no-store`, `{"queued":true}` or `{"queued":true,"kind","startsAt","endsAt"}` (UTC); every refusal here
  has `X-Queued: false`. **The API's mail library refuses a few addresses the validator takes** (`PublicForms.CheckRecipient`, not in Core): such a request is taken in and the
  API keeps its refusal for the admin. A queued request's email, quote number and times have no effect on the other site.
- **Held times.** A queued booking holds its time while it is unsent, and after the API's 201 `Scheduled` until a snapshot whose `asOf` is at least 5 minutes after the answer is
  held (the two clocks differ). `NeedsReview` and refused ones hold none. The offline availability list (`OfflineReads.AvailabilityList`) leaves out the same times
  (`HeldTimes.Rules`), so a page never offers a time the intake refuses. A live availability answer (the API up) does not know the times of requests still waiting: one of
  those can be chosen and then be a 409 at the replay, which is a kept refusal.
- **The row** (`queue`): id, the key (unique), site, kind, the request hash, the body (the exact bytes), the normalised email, the quote number, the appointment kind, start and
  end, the client address and user agent, when it was received, `state` (`pending`, `done`, `refused`), attempts, when it is next due, when it was answered, the answer's status
  and a booking's status. Every write is committed with `PRAGMA synchronous=FULL` before the 202 (in WAL a lower level can lose a committed row at a power cut). Check
  constraints hold the promises: a row that is not waiting has no body, address or user agent, and one that waits has all three. The user agent is printable ASCII, cut at 200
  (Kestrel takes bytes `HttpClient` refuses to send, and a row that could not be sent would never leave).
- **The replay** (`OfflineReplayer`, the third loop of `OfflineWorker`): when the breaker turns Up (`ApiHealth.CameUp`), at start, and every `Edge:HealthInterval` while
  something is due. A pass sends the due rows one at a time, oldest first, with the stored bytes, `Content-Type: application/json`, `X-Edge-Key`, `X-Client-IP` (the original),
  `X-Edge-Replay` (when the edge received it, UTC, 7 digits, `Z`), `Idempotency-Key` and `User-Agent`, limited by `Edge:ApiActivityTimeout` (the body of the answer too).
  A **201** is done (a booking's `status`; an unreadable body counts as `Scheduled`, which holds the time); a **4xx with exactly one `X-Refusal-Kept: true`** is refused; **no connection**
  marks the breaker Down and stops the pass, and is not an attempt; **anything else** (any other 2xx or 3xx, a 5xx, a 4xx without the header, a timeout) leaves the row: the API is
  probed, and if it is down the pass stops and it is not an attempt (a failure true of every row is never charged to one: docs/pitfalls.md), and if it is up the row counts an attempt, waits
  1, 2, 4 ... up to 60 minutes and the pass goes on with the next, so a row that always gets a 500 blocks none. There is no limit of attempts: **a row is never given up.** From the
  fifth attempt each failure is an Error in the log (the row's id, site, kind and status; never the body, email, address or key). After a pass that sent something the snapshot is asked for.
  If the edge's clock is over 5 minutes ahead of the API's, the API takes the replay for an ordinary request: its refusals have no kept header, and the row stays (a 201 is still a 201).
- **Safe to repeat.** The API's receipt for the key answers a second send with the first answer, so an edge killed between the API's 201 and its own update, a restart with rows
  waiting, and a visitor's retry that arrives while the row is being replayed are one booking.
- **Every path on which a row leaves the queue:** `QueueStore.Answer` (`done` on a 201, `refused` on a kept 4xx: the row stays 48 hours, its body, address and user agent gone at once), and
  `QueueStore.DeleteOld` (only rows that are not waiting and were answered more than 48 hours ago; until then the key answers a late retry and the email feeds the 24 hours). Nothing
  deletes a waiting row.
- **For the admin's page of refusals (the next unit):** a refusal is kept only for a request the customer was told "received" for, and the page is the only place they hear back, so
  every one needs an answer by hand. What lands there from this queue: a booking whose quote does not exist (404, the common one, since the edge cannot know), one for a quote that
  cannot be booked, a second one within 24 hours or for a quote that already has an appointment (409, 429: the edge checks them against its own queue only), a 400 the
  edge's validator did not catch (the mail library's addresses), a 422, and a 429 or 413 the API gave a replay. A booking refused only for its time is not here: it is a
  `NeedsReview` appointment. A consultation is refused for the same bad-body reasons. The list shows the kind, the status, the title and detail, the name, email and phone from the body,
  and `receivedAt` (when the edge received it); the body and the key are in the detail.

## The web apps

- The web app's `ApiClient` (`@aj/shared`) treats an answer with `X-Data-As-Of` or `X-Queued` (any value, an error answer too) as offline (`online` is false), so the offline banner stays on while the PC is down even when the edge answered a read or queued a write, and `getRead` and `postRead` (the same calls, for the five reads the edge can answer from its snapshot and the forms that can be queued) give the body together with `{ fromSnapshot, asOf, queued }` for that one answer. `queued` is true only for a 202 whose `X-Queued` is exactly one value, `true`: the headers are untrusted, so a 202 without it, or the header on another status, is an ordinary answer. `X-Data-As-Of` is untrusted too: `asOf` is a date only for exactly one value of the form `YYYY-MM-DDTHH:mm:ss` with up to 7 fraction digits and `Z` that is a real instant (`parseAsOf`); any other value is still `fromSnapshot: true` with `asOf: null`, and no time is shown. `formatAsOf` writes the time in Chicago (`Intl.DateTimeFormat` with the zone, never `toISOString()`), "Monday, November 23, 2026 at 12:00 PM Central Time". **The banner** (`OfflineBanner`) says, with or without a snapshot: "We can't reach our booking system right now. You can still browse and send us a consultation request, and we'll answer once it's back. Other requests may not go through, so please try again later, or email us at" and the address, a `mailto:` link built from the email entry of `lib/sites/socials.ts`. The sites publish no phone number, so none is shown and nothing stands in for one. The forms keep the shorter `OFFLINE_COPY` in their own slots (a failed submit, an unreachable list); it stays true where it is shown, since a submit fails only when the edge could not take it in (a quote, a car install, no snapshot for a booking, no database, a full queue) and a consultation it took in is the received view, not a failure.
- **Data from the edge's snapshot.** While the PC is down the edge answers `quotes/calculate` and `availability` (and, for lan, `quotes/pricing`) from its snapshot, and a form that shows
  such an answer says so in one plain sentence next to the data, with the snapshot's time in Central Time (`ApiClient.getRead` and `postRead`, above): lan's quote and car's quote say "These prices are from our
  last update, <time>, because our booking system isn't answering right now." (car: "This answer is ...", under a priced answer or a request alike), and both booking pages say "These open times are from our last update, ...".
  With no usable time it reads "from our last update because ..." with none. The note lives in the same state object as the price or the days it came with (lan quote `PriceResult`, car quote
  `PriceResult`, lan and car booking `Slots`), so it is never next to the answer of another request, a live answer carries none, an answer being waited for shows none, and a failed
  reload drops it. It is a paragraph of text (never colour alone), in the notes' own pair, and the quote pages also read it out with the total. It promises nothing: a quote or a booking
  is still the edge's 503 while the PC is down for a quote and a car install (the offline submit status is as it was), so it says nothing is saved, queued or emailed (a quote and a car install are never queued; a consultation or another booking the edge takes in says so in its own view, below). A car install's length is not an offline
  read (`POST /api/car/appointments/length`): offline an install shows its length-unavailable state and asks for no days. Car's words are `QUOTE.snapshotNote` (`data/form-copy.ts`) and
  `BOOKING.snapshotNote` (`data/booking-copy.ts`).
- **A request the edge queued** (the contract of unit 22b: 202, `X-Queued: true`, `Cache-Control: no-store`, `{ "queued": true }` for a consultation and `{ "queued": true, "kind", "startsAt", "endsAt" }` for a booking, the instants in UTC; no number and no reference; a refusal the edge makes itself is the API's problem document with `X-Queued: false`). The lan and car consultation and booking forms (four forms) show it as "Request received": the request is received, **nothing is confirmed or booked**, and we email once the booking system is back. The sentences are in the last bullet of `docs/reference/public-forms.md` › Pages: the lan forms (the car forms say the same). The banner's text and the offline submit status are as before. The quote forms are never queued, so they take no part. A form sends an `Idempotency-Key` (`IdempotencyKeys`, shared) and changes it with the body, since the queued request is replayed with its key.
