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

## Map

```
server/        ASP.NET Core: src/ActionJackson.{Api,Core,Data,Edge}, tests/. Edge is the Pi's web tier
apps/web/      Angular workspace: apps main, lan, car, dev (prerendered) and admin (client-rendered), library shared
contracts/     files shared by the API, the edge and the Angular apps (options, limits, sites)
deploy/        pc/ (api, postgres, redis, garage), pi/ (the edge)
scripts/       checks, deploys, and the Docker wrappers for dotnet and node
docs/          reference/ (below), pitfalls, false positives, labels, specs
```

Before you work on one of these, read its file. Read only what the task needs.

| Working on | Read |
|---|---|
| anything in `server/` | `server/AGENTS.md` |
| anything in `apps/web/` | `apps/web/AGENTS.md` |
| anything in `deploy/`, or a deploy | `deploy/AGENTS.md` |
| the lan or car consultation, quote and booking forms, and their endpoints | `docs/reference/public-forms.md` |
| the pages, look or content of main, lan, car or dev; a blog post | `docs/reference/sites.md` |
| the admin's sign-in, routes, frame or look | `docs/reference/admin-shell.md` |
| admin consultations, appointments, opening hours | `docs/reference/consultations-appointments.md` |
| admin quotes and the quote builder | `docs/reference/quotes.md` |
| invoices and payments | `docs/reference/invoices.md` |
| file uploads and storage | `docs/reference/attachments.md` |
| settings, the catalog, vehicle prices | `docs/reference/catalog.md` |
| the beacon, retention, visits, errors, performance, host status | `docs/reference/telemetry.md` |
| what works while the PC is down (snapshot, edge, replays, banner) | `docs/reference/offline.md` |
| the edge's queue of requests taken in while the PC is down (intake, held times, replay) | `docs/reference/offline-queue.md` |
| a file in `contracts/` | `docs/reference/contracts.md` |
| a Playwright spec or `scripts/web-e2e.sh` | `docs/reference/e2e.md` |

## Commands

- `scripts/check.sh` runs every check for the stacks in this checkout. CI runs the same checks as separate jobs.
- `scripts/dotnet.sh <args>` and `scripts/node.sh <command>` run .NET and Node in Docker. Never use the host's Node for `apps/web`.
- `scripts/deploy.sh pc` deploys the backend, `scripts/deploy.sh pi` the edge.

## Where docs go

- A feature PR documents its behaviour in code comments and tests, not here.
- `docs/reference/` takes only what the code can't show: a decision and its reason, a contract between components, an
  operational trap. Update the file when a change makes a sentence in it wrong.
- A nested `AGENTS.md` takes commands and traps for its folder, and has a `CLAUDE.md` beside it holding only `@AGENTS.md`.
- This file loads into every session, so it takes no feature text. The `doc-size` lint rule warns at 24 KiB and refuses
  32 KiB, counting this file and a nested one together.

## Legacy stack

`frontend/` (Next.js), `server.js` with its folders (Express) and Mongo still serve production until the cutover of #1.
They are frozen (rule 10).

- Tests: `npm test` and `cd frontend && npm test`. Run: `docker compose up --build -d`.
- `frontend/middleware.ts` rewrites the `dev.` subdomain to `/portfolio`; every other host gets the business site. The
  Express API returns JSON only and knows no domains.
- The root `portfolio/` is a stale copy, superseded by `frontend/app/portfolio/`. The root `public/` holds assets from before
  Next.js, which `server.js` still serves.
