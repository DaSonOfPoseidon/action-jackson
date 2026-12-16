# End-to-end tests

Read before adding or changing a Playwright spec, its rate-limit budget or `scripts/web-e2e.sh`.

## The run

- `scripts/web-e2e.sh` (after a build) publishes the edge and the API, stages `build/e2e/sites`, and starts in containers, with a
  random key: an edge whose API is down, a real API on a fresh database of the throwaway Postgres (`scripts/test-db.sh`; the throwaway Garage, `scripts/test-s3.sh`,
  gives it its `S3__*` values, read from its `env` and handed over by name, never printed; CI's `web` job does the same with the
  container's address; the script waits for `/healthz` to say `"db":"ok"`, the database is dropped on exit, and the deployed stack is never
  touched), a second edge in front of it, a third, `edge-snapshot` (below), and a fourth, `edge-queue` (below). **The API-down edge has no queue:** its data folder holds a file that is not a database (a bind-mounted folder in the script, a temporary one in CI), so the edge logs a damaged database and runs without one, and a consultation or a booking sent to it is the offline 503 the specs expect (docs/reference/offline-queue.md: with no database a write is the 503); the queue is run by `edge-queue`. It runs Playwright (Chromium, image `playwright:v<version>-noble`) by Host
  name, with axe `wcag2aaa`, and removes its containers and network on exit. `EDGE_ORIGIN` is the API-down edge, which every
  spec uses; `EDGE_API_ORIGIN` is the edge with the API, used by `e2e/lan-forms.spec.ts`, `lan-quote.spec.ts`,
  `lan-book.spec.ts` and `lan-beacon.spec.ts` (Playwright projects `forms-api-down` and `forms-api-up`, chosen by the `@down` and `@up` tags in the test
  titles). `EDGE_SNAPSHOT_ORIGIN` is the third edge, used by `e2e/offline-snapshot.spec.ts` (project `forms-snapshot`, tag `@snapshot`, only when the variable is set; no other project runs that file). `e2e/car-forms.spec.ts` is the exception: it goes through the tunnel listener with an address of its own (see "Pages: the car forms" in `docs/reference/public-forms.md`), so it takes none of this budget. The API rate-limits per client IP and all e2e traffic shares one, so each `@up` block is one serial block with a
  budget written in a comment: consultations 3 of 3 (`lan-forms.spec.ts`), quote creates 2 of 3 and booking POSTs 3 of 5
  (`lan-quote.spec.ts`, which also holds the booking steps, because they need its quote), calculate and availability calls a
  handful of 30 a minute, beacons 3 of 60 a minute (`lan-beacon.spec.ts`; every page left sends one more, which the others' budgets leave room for). A new `@up` test that posts must be added to that budget. CI's `web` job runs the same specs against plain `dotnet` processes: the API on a Postgres
  service container, and the four edges.
- **`edge-queue`**, the fourth edge, takes the consultations and bookings it is sent while its API is cut and sends them when the API is restored (`e2e/offline-queue.spec.ts`, project `forms-queue`, tag `@queue`, which runs after `forms-snapshot`; set by `EDGE_QUEUE_ORIGIN` and `EDGE_QUEUE_CONTROL`, and
  only when they are set). Its API is behind a forwarder started with a control port (`tcp-forward.mjs <listen> <host> <port> <bind> <control-port>`: `POST /cut` refuses new connections and drops the open ones, `POST /restore` listens on the same port again, `GET /state` says `up` or `cut`; a test tool on the run's own network, in the script's `api-queue:9000` and CI's `127.0.0.1:8131`).
  The run waits for the forwarder's control line and for the edge's `The snapshot as of ... was taken` before Playwright starts (a booking needs a usable snapshot), and the spec waits on its own proofs: after the cut, an answer to a read with `X-Data-As-Of` (the edge's breaker is Down); after the restore, polls as the admin until the consultation is in `GET /api/admin/consultations` and the booking (a quote that does not exist, so the API refuses it for good) in `GET /api/admin/offline-refusals`. The admin's side signs in in a browser of its own (a second `chromium.launch` that maps the host names to the tunnel listener of the edge with the API) with the client address `192.0.2.30`. The edge's own limits are its alone (3 consultations and 5 bookings in 15 minutes for each client; the spec makes 1 and 1), and the API skips its own for what the edge replays. `edge-snapshot` takes a booking in too (1 of its 5), and never sends it on.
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

## The admin specs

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
