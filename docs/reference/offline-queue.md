# The edge's queue of requests taken in while the PC is down

Read before working on `Offline/OfflineIntake.cs`, `QueueStore.cs`, `OfflineReplayer.cs` or `HeldTimes.cs`, on what the edge answers for a consultation request or a
booking while the PC is down, or on the admin's page of kept refusals. The API's side of a replay, the snapshot and the offline reads are in `docs/reference/offline.md`.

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
  held (the two clocks differ), or until its end has passed. `NeedsReview` and refused ones hold none. The offline availability list (`OfflineReads.AvailabilityList`) leaves out the same times
  (`HeldTimes.Rules`), so a page never offers a time the intake refuses. A live availability answer (the API up) does not know the times of requests still waiting: one of
  those can be chosen and then be a 409 at the replay, which is a kept refusal.
- **The row** (`queue`): id, the key (unique), site, kind, the request hash, the body (the exact bytes), the normalised email, the quote number, the appointment kind, start and
  end, the client address and user agent, when it was received, `state` (`pending`, `done`, `refused`), attempts, when it is next due, when it was answered, the answer's status
  and a booking's status. Every write is committed with `PRAGMA synchronous=FULL` before the 202 (in WAL a lower level can lose a committed row at a power cut). Check
  constraints hold the promises: a row that is not waiting has no body, address or user agent, and one that waits has all three and its email (the email is `NULL` only once cleared, 48 hours after the answer). The user agent is printable ASCII, cut at 200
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
  waiting, and a visitor's retry that arrives while the row is being replayed are one booking. The API never deletes a receipt (`docs/reference/telemetry.md` › Retention): the edge sends a row again for as long as it has no answer recorded, and a receipt deleted after a long outage would make a second one.
- **Every path on which a row leaves the queue:** `QueueStore.Answer` (`done` on a 201, `refused` on a kept 4xx: its body, address and user agent gone at once) and
  `QueueStore.DeleteOld` (only rows that are not waiting and were answered more than 48 hours ago; until then the key answers a late retry and the email feeds the 24 hours, which
  look back a day at most). At 48 hours the row's **email and quote number are always cleared**, so nothing that identifies the customer outlives it. The row is then deleted,
  **unless it still holds a time**: a `Scheduled` booking whose end is ahead and for which no snapshot is held that is as of 5 minutes or more after its answer (the same test as
  Held times, above, but for a snapshot **on disk**: one that only reached memory because its write failed is gone at a restart, which loads the older one; with none on disk it holds). That row stays, with the key, the hash and the times only, until such a snapshot is held or its end has passed, so a
  booking the API took while the edge's snapshot could not know it is never offered and taken twice, however long the API stays down. A `NeedsReview` or refused row, and a
  consultation, hold nothing and go at 48 hours. The loop runs it before every pass (`OfflineReplayer.DeleteOld`, with `SnapshotStore.PersistedAsOf`, usable or not). Nothing deletes a waiting row.
- **For the admin's page of refusals (`/refused-requests`, built):** a refusal is kept only for a request the customer was told "received" for, and the page is the only place they hear back, so
  every one needs an answer by hand. What lands there from this queue: a booking whose quote does not exist (404, the common one, since the edge cannot know), one for a quote that
  cannot be booked, a second one within 24 hours or for a quote that already has an appointment (409, 429: the edge checks them against its own queue only), a 400 the
  edge's validator did not catch (the mail library's addresses), a 422, and a 429 or 413 the API gave a replay. A booking refused only for its time is not here: it is a
  `NeedsReview` appointment. A consultation is refused for the same bad-body reasons. The list shows the kind, the status, the title and detail, the name, email and phone from the body,
  and `receivedAt` (when the edge received it); the body and the key are in the detail.
