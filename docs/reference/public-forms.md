# Public forms

Read before working on the lan or car consultation, quote or booking forms, or their endpoints.

## API

- Booking times are in `America/Chicago`: `POST /api/lan/appointments` takes a local `date` (`YYYY-MM-DD`) and `time`
  (`HH:mm`), and stores instants. The optional `Idempotency-Key` header (a UUID) makes a retried booking return the first
  answer (`Idempotent-Replayed: true`, a 422 when the key was used for a different request); it is stored in
  `core.edge_receipts`. A consultation request (`POST /api/{lan|car}/consultations`) takes the same header the same way, and the key is
  looked up before the 10-minute cooldown, so a late retry still gets its first 201. The locks are the email's, then the key's, in
  both. A trusted replay (`X-Edge-Replay` with the edge's key) skips the cooldown: it was accepted at the edge, and the cooldown compares with the
  API's time, not the edge's. What the edge sends again after an outage follows `docs/reference/offline.md` › Offline replays.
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
  "Admin vehicle prices" in `docs/reference/catalog.md`, and it starts empty). Core's `VehiclePricing` is the one decision and prices **only** when the equipment answer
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

## Pages: the car forms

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
  date): the day stays only while it is still listed, and a length that changed drops the choice. The length call's refusal (the 404 sentence, a 400 on a field) belongs to the pair it was about: it shows on its field exactly while the panel says it was rejected, so an edit that leaves the trimmed quote number and email the same (a trailing space) keeps it, and a changed pair or choosing another kind takes it off (the Install again with the same pair shows it with the panel, and asks again). Days and times are Chicago time through `@aj/shared`'s `booking-dates`, labelled Central Time. Each
  submit sends an `Idempotency-Key` (`uuidV4`), the same while the request is the same. The 201 shows the reference, the kind and the start and end **from the answer's
  `startsAt` and `endsAt`**; a refusal with a sentence (404, 409, 422) is shown with it, the 24-hour 429 as rate-limited with its detail, and a 400 on its fields. It promises
  no email and no reminder (SMTP may be off, issue #15). The `@up` test is in `e2e/car-forms.spec.ts` (above); the API-down checks are in `e2e/car.spec.ts`.

## Pages: the lan forms

- The consultation form (`projects/lan/src/app/forms/consultation-form.ts`) posts to `POST /api/lan/consultations`. Its option
  lists are imported from `contracts/lan-options.json` (`data/options.ts`), never copied. The page is prerendered with
  the submit button disabled until the app runs (a click before that must not submit natively), and it makes no API call to
  render. Client checks state only what the contract says; the name and phone formats are the API's, shown from its 400.
  The shared library has the helpers the quote, booking and car forms reuse: `ApiClient.post(path, body, { headers })`,
  `mapFieldErrors` (the API's JSON-path errors onto a form's fields), `<aj-form-status>` (sending, sent, field errors,
  429, offline, failed, in one pair of live regions) and, for both booking pages, `lib/booking/` (`booking-dates`, `uuid` and `open-days`: the
  availability and instant parsers, which treat the API's answer as untrusted; lan and car import them from `@aj/shared`, there is no second copy). The success copy says only what the API does: the email is queued, and
  SMTP may be off (issue #15), so it promises no time and no email.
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
- **A request the edge queued** (unit 22b; the edge's side is in `docs/reference/offline-queue.md` and `docs/reference/offline.md` › The web apps): the four forms that send a request the PC replays
  (the lan and car consultation and booking forms) send an `Idempotency-Key` held by `IdempotencyKeys` (`lib/booking/idempotency-key.ts` in shared, one holder per form: the same
  key while the body, trap field included, is the same, a new one for any change, because the API refuses a key reused with another body with a 422). They call `ApiClient.postRead`, and
  an answer with `queued` (a 202 with exactly `X-Queued: true`) shows a view of its own with the heading "Request received" (focused, like a 201's) and **no number, no reference and no
  word that says booked**. A consultation says: "We have your request. Our booking system isn't answering right now, so we'll email you once it's back." A booking says, in two paragraphs:
  "We have your booking request for <kind>, <start> Central Time." and "This time isn't confirmed yet: our booking system isn't answering right now. We'll email you once it's back, to confirm it
  or to find another time." (the kind and the start come from the answer, as for a 201, and are left out when it has none: "We have your booking request." and "It isn't confirmed yet: ..."). Both
  paragraphs have the class `cf-queued`. A 202 without that header, or the header on another status or with another value, is an ordinary answer. The quote forms are never queued.
