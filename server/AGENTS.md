# Server (.NET)

Commands and traps for `server/`. The SDK runs in Docker. What each feature does is in `docs/reference/` (see the map in the root `AGENTS.md`).

## Commands and tests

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

## Secrets and forwarded headers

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
  `X-Edge-Replay` marks a write the edge took in while the API was down (`docs/reference/offline.md` › Offline replays). The edge drops
  a client's own on both listeners, because it would otherwise reach the API beside the edge's key and be trusted.

## Admin accounts and migrations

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
