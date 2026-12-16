# Deploy

The new stack. The legacy stack deploys from the root `docker-compose.yml`.

## PC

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

## Edge (Pi)

- The edge (`server/src/ActionJackson.Edge`) is the web tier: it picks the site from the `Host` header (`contracts/sites.json`),
  serves that site's prerendered files from `Edge:WebRoot`, answers the `www` and legacy-path redirects with a 301 that keeps
  the path and query, and proxies `/api/*` to the API with its own `X-Edge-Key`, `X-Client-IP`, `X-Client-Proto` and, on the tunnel listener, `X-Client-Country`, and drops any `X-Edge-Replay` a client sends. `/healthz` is the edge's own
  answer and never calls the API. With the API unreachable `/api/*` answers `503` (problem+json, `Retry-After: 30`), except the five offline reads (`docs/reference/offline.md`), which are answered from the snapshot (a 200 with `X-Data-As-Of`) while a usable one is held, and the four public writes the queue takes in (a consultation request or a booking of lan or car: a 202 with `X-Queued: true`); to check that the API itself is down, ask the PC's `/healthz`, never the edge's `/api/*`.
  It needs `Edge__Key` (at least 32 characters, no default) and `Edge__ApiUrl` (no default); either missing stops startup.
- The offline settings, all optional, any value outside its range stops startup naming the setting (the queue has none of its own: its limit of 500 unsent requests and the other numbers are in `docs/reference/offline.md`): `Edge:DataDir` (default `/app/data`, which must exist and take a new file), `Edge:SnapshotInterval` (5 minutes; 1 minute to 1 hour),
  `Edge:SnapshotMaxBytes` (8 MiB; 64 KiB to 64 MiB), `Edge:SnapshotMaxAge` (7 days; 1 hour to 30 days) and `Edge:HealthInterval` (10 seconds; 2 seconds to 5 minutes). The Pi's compose file keeps `/app/data` on the named volume `edge_data`
  (`docker compose down` keeps it; never add `-v`), and `deploy/pi/Dockerfile` makes the folder owned by the app's user before `USER`; `scripts/deploy-lint.sh` checks the mount. **The volume holds unsent customer requests** (the queue of consultation requests and bookings the edge took in while the PC was down, `docs/reference/offline.md` › The queue): the customer was told "we have your request", and the row on this volume is the only copy until the PC has booked it or kept its refusal. Never delete or replace `edge_data`, never `docker volume rm` it, and check `scripts/deploy.sh pi` (which only rebuilds the image and keeps the volume) before changing how it runs; a redeploy while rows wait is safe, since the new edge sends them when the PC is up. `scripts/web-e2e.sh` and CI's `web` job give each of their four edges a data folder of its own: the API-down edge's holds a file that is not a database, so it has no snapshot and no queue and keeps answering 503, and `edge-snapshot` and `edge-queue` (see `docs/reference/e2e.md`) have working ones.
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
