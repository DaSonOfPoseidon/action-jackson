# Action Jackson Installs

The websites and back office of Action Jackson Installs: home networking (lan), car electronics (car), the main site that
links them, and a developer portfolio (dev).

The repo is moving from Next.js, Express and MongoDB to the stack below
([#1](https://github.com/DaSonOfPoseidon/action-jackson/issues/1)). Until that cutover the old stack still serves production.

## Stack

- **Sites and admin:** Angular. The public sites are prerendered; the admin app runs in the browser.
- **API:** ASP.NET Core with Postgres, Redis, and Garage for uploaded files.
- **Edge:** an ASP.NET Core web tier on a Raspberry Pi. It serves the sites, forwards API calls to the PC, and keeps the
  public pages up when the PC is down.

## Layout

| Folder | What it holds |
|---|---|
| `apps/web/` | the Angular workspace: main, lan, car, dev, admin and the shared library |
| `server/` | the API, the edge and their tests |
| `contracts/` | options, limits and sites shared by all of them |
| `deploy/` | the compose files for the PC and the Pi |
| `docs/` | reference per feature, pitfalls, labels, design specs, the business plan |
| `frontend/`, `server.js`, `routes/`, `models/`, … | the old stack, frozen and deleted at the end of #1 |

## Working on it

You need Docker. .NET and Node run in containers, through `scripts/dotnet.sh` and `scripts/node.sh`.

- `scripts/check.sh` runs every check: builds, formatting, tests, deploy lint and the browser tests.
- `scripts/deploy.sh pc` deploys the API and its services, `scripts/deploy.sh pi` the edge. Read
  [`deploy/AGENTS.md`](deploy/AGENTS.md) first: it covers the `.env` files and the first deploy.

[`AGENTS.md`](AGENTS.md) has the rules a change must follow and a map of which doc to read for which task.
