# Issue labels

Every open issue carries one label of each family below. The rules use only facts written on the issue (its labels,
body and comments), so two people applying them to the same issue get the same labels. The PR loop reads them through
AGENTS.md › `## PR loop`.

A **tracking issue** is one whose body holds an `<!-- implementation-checklist` comment (#1). It gets a type and a
priority, and no `launch:*` or `status:*` label: its units are worked from the master plan, not from the issue queue.

## Families

| family | labels | rule |
|---|---|---|
| type | `bug`, `enhancement`, `documentation` | exactly one. `bug`: the code or a doc breaks a promise it makes. `documentation`: the fix touches only Markdown. `enhancement`: everything else (new work, design, content) |
| priority | `priority:p0` … `priority:p3` | exactly one, from the P0–P3 scale in AGENTS.md › Code Review Rules. A finding filed by the gate or Codex keeps the priority it was filed with |
| area | `area:*` | exactly one: the folder the fix touches, by the label's description. When the fix touches several, the first in this order: `api`, `core`, `data`, `edge`, `web`, `deploy`, `ci`, `docs`, `legacy`. An e2e spec or a script under `apps/web` is `area:web` |
| status | `status:ready`, `status:blocked` | exactly one. `status:blocked` when work cannot start without something only Jackson can give (content, an account, hardware, a decision or a waiver); the body or a comment then says `Waits on:` and what. `status:ready` otherwise. A design unit that starts with comps for Jackson's OK is ready: the OK comes inside the unit |
| launch | `launch:now`, `launch:before`, `launch:after` | exactly one: the table below |
| review | `review:p3` | set only by the gate's and Codex's filers (`p3-issue.sh`, `p3-pending.sh`); never added or removed by hand |

## Launch

"Go-live" is the **Cutover** box of #1: tunnel hostnames, DNS and the old stack stopped. Check the rules in order;
the **first match wins**.

| id | label | the issue matches when |
|---|---|---|
| N1 | `launch:now` | it is `priority:p0` |
| N2 | `launch:now` | it is a test or check that failed on a PR that did not touch the code it covers (a flake that turns unrelated PRs red) |
| N3 | `launch:now` | the next unit of the master plan cannot be built or merged until it is fixed |
| B1 | `launch:before` | it is `priority:p1` |
| B2 | `launch:before` | it breaks a project invariant (AGENTS.md 1–9) in code that serves a public site, the admin or the API |
| B3 | `launch:before` | a visitor or customer can hit it through the sites' own links and forms, the PC-down path included: a wrong price or fee, placeholder or false text on a published page, a form that misbehaves |
| B4 | `launch:before` | running the new stack with real customer data needs it: data that could be lost, delivery of what the stack queues for customers, or a deploy that goes wrong with the setup `.env.example` documents |
| B5 | `launch:before` | it is a bug in a feature that B4 puts on the go-live path, reachable with that feature's default settings |
| B6 | `launch:before` | personal data is stored, or sent to a third party, beyond what the sites promise |
| A1 | `launch:after` | none of the above. Typical: dev tooling and lint, test quality, code reachable only through an operator setting outside its documented range, look-and-feel polish with no wrong content and no failed check, enhancements, a renderer edge case no published content uses |

### Keeping the labels right

| event | what happens |
|---|---|
| an issue is filed without a `launch:*` label (the gate's and Codex's filers add none) | it takes the fallback from its priority: `p0` → `now`, `p1` → `before`, `p2` and `p3` → `after`. The next one to touch it (the PR loop at **Pick**, or a human) checks it against N1–B6 |
| a launch label is set or changed | a one-line comment on the issue names the rule: ``Go-live triage: `launch:before` by rule B3: …`` |
| a new failure scenario or comment matches an earlier rule than the issue's | the issue moves to that label, with the comment |
| a rule would move an issue to a later label | only with Jackson's OK, written on the issue |
| the issue is `status:blocked` | it keeps its launch label; a blocked `now` or `before` issue is on Jackson's go-live list |
| the Cutover of #1 is about to start | it waits while any open issue has `launch:now` or `launch:before` |
| the Cutover is done | the last unit of #1 takes `launch:after` out of the loop's skip labels; the labels stay as history |

## The PR loop

The loop picks the open `status:ready` issues, skips `status:blocked` and `launch:after` (until the cutover), and
orders the rest by `launch:now`, `launch:before`, then priority, then oldest first. While the master plan of #1 exists,
it works the open `launch:now` issues before its next unit, and the open `launch:before` issues after its last unit
before the Cutover.
