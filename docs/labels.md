# Issue labels

The rules decide from facts anyone can look up: the issue's labels, body and comments, the repo (AGENTS.md,
`.env.example`, a setting's default in the code) and the next unit of the master plan of #1. Two triagers with the same
facts get the same labels. AGENTS.md › `## PR loop` holds the settings and the `triage` step through which the PR loop
uses them.

A **tracking issue** is one whose body holds an `<!-- implementation-checklist` comment (#1). It gets a type and a
priority, and no area, status or launch label: its units are worked from the master plan, not from the issue queue.

## Families

Every open issue that is not a tracking issue carries exactly one label of each of the first five families.

| family | labels | rule |
|---|---|---|
| type | `documentation`, `bug`, `enhancement` | the first that matches: `documentation` when the fix touches only Markdown; `bug` when the code or a doc breaks a promise it makes (every review finding is one); `enhancement` otherwise (new work, design, content) |
| priority | `priority:p0` … `priority:p3` | the P0–P3 scale in AGENTS.md › Code Review Rules. A finding filed by the gate or Codex keeps the priority it was filed with |
| area | `area:*` | for each file the fix touches, the area of the last matching rule in `.github/claude-ship/p3-labels` (the one copy of the path table; a path no other rule names is `area:ci`). A fix that touches no file of the repo (an account, hardware, a setting outside it) is `area:deploy`. When the files give several, the first in this order: `api`, `core`, `data`, `edge`, `web`, `deploy`, `ci`, `docs`, `legacy`. An e2e spec or a script under `apps/web` is `area:web` |
| status | `status:ready`, `status:blocked` | `status:blocked` when work cannot start without something only Jackson can give (content, an account, hardware, a decision or a waiver), and the body or a comment says `Waits on:` and what; `status:ready` otherwise. A design unit that starts with comps for Jackson's OK is ready: the OK comes inside the unit |
| launch | `launch:now`, `launch:before`, `launch:after` | the launch table below |

`review:p3` is not a family every issue has: the gate's and Codex's filers add it to the P3s they file, and nobody
adds or removes it by hand.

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

## Triage

An issue is **triaged** when it has one label of each family and its latest comment, of any author, is by someone with
write access to the repo (GitHub's `authorAssociation` `OWNER`, `MEMBER` or `COLLABORATOR`), starts with
`Go-live triage` and names its current launch label and a rule id (of the launch table, or `J` from the table below) (``Go-live triage: `launch:before` by rule B3: …``). Anything else is
**untriaged**, whatever labels it has: an issue that got any comment after its triage comment (a new failure scenario
goes in a comment, never only in an edit of the body), a hand-filed issue (the issue forms add only a type), and a gate or Codex P3,
which `.github/claude-ship/p3-labels` files with `priority:p3`, `status:ready`, the area of its file and the fallback `launch:after`
but no triage comment. This lists the untriaged issues (GraphQL, because `gh issue list --json comments` reads only an issue's first 100 comments, and the latest is the one that counts):

```sh
gh api graphql --paginate -F owner='{owner}' -F name='{repo}' -f query='
  query($owner: String!, $name: String!, $endCursor: String) {
    repository(owner: $owner, name: $name) {
      issues(states: OPEN, first: 100, after: $endCursor) {
        pageInfo { hasNextPage endCursor }
        nodes {
          number body
          labels(first: 100) { totalCount nodes { name } }
          comments(last: 1) { nodes { body authorAssociation } }
        } } } }' --jq '
  .data.repository.issues.nodes[]
  | select(.body | contains("<!-- implementation-checklist") | not)
  | [.labels.nodes[].name] as $l
  | (.comments.nodes | last // {}) as $c
  | (if ($c.authorAssociation // "") | IN("OWNER", "MEMBER", "COLLABORATOR") then $c.body else "" end) as $t
  | ([$l[] | select(startswith("launch:"))]) as $launch
  | select(
      .labels.totalCount > 100
      or ([$l[] | select(. == "bug" or . == "enhancement" or . == "documentation")] | length) != 1
      or ([$l[] | select(startswith("priority:"))] | length) != 1
      or ([$l[] | select(startswith("area:"))] | length) != 1
      or ([$l[] | select(startswith("status:"))] | length) != 1
      or ($launch | length) != 1
      or ($t | startswith("Go-live triage") | not)
      or ($t | test("`" + $launch[0] + "` by rule (N[1-3]|B[1-6]|A1|J)\\b") | not))
  | .number'
```

**Triaging an issue.** Apply every family's rule above: add a missing label and replace a wrong or second one (a
form's `bug` on a Markdown-only fix becomes `documentation`). Then check the launch rules from N1, set the launch
label by this table and write a triage comment naming that label and the rule id that gave it:

| the issue's launch label now | the launch rules give | launch label to set | the comment |
|---|---|---|---|
| none | any label | the one the rules give | ``Go-live triage: `launch:X` by rule R: …`` |
| a label (set by a triage, by hand or by a filer's fallback `launch:after`) | the same label, or an earlier one | the one the rules give | ``Go-live triage: `launch:X` by rule R: …`` |
| a label | a later label | the current one, kept until Jackson writes his OK on the issue; then the later one, with a new comment | ``Go-live triage: `launch:Y` by rule R kept; rule R2 now matches and needs Jackson's OK``, where R is the rule of the issue's latest triage comment, or `J` when it has none (the label was set by hand) |

So every triage comment names the label the issue carries and a rule id, and the issue is triaged after any of the
three rows. A launch label never moves later without Jackson's OK, and the filer's fallback, `launch:after`, can only
move earlier.

| when | what happens |
|---|---|
| the issue gets a comment that is not a triage comment (a new failure scenario, a `Waits on:` answer) | it is untriaged again, so the next triage run, by the loop or a human, triages it by the table above |
| the issue is `status:blocked` | its launch label follows the table above like any other (being blocked never moves it); a blocked `now` or `before` issue is on Jackson's go-live list |
| the PR loop is about to start a unit or pick an issue | it first triages every untriaged issue (the command above), since the skip labels would otherwise hide one that belongs earlier: the `triage` step of AGENTS.md › `## PR loop` |
| the Cutover of #1 is about to start | it waits while any issue is untriaged or any open issue has `launch:now` or `launch:before` |
| the Cutover is done | the last unit of #1 (unit 23) takes `launch:after` out of the loop's skip labels; the labels stay as history |

## The PR loop

The loop takes the open `status:ready` issues, skips `status:blocked` and `launch:after` (until unit 23, after the Cutover, takes it out), and ranks
an issue by the first label of AGENTS.md's `priority labels` list that it carries, then oldest first. Before the
cutover every issue it takes has `launch:now` or `launch:before`, which come first in that list, so the order is
`launch:now`, then `launch:before`, each oldest first; priority decides the launch label through N1 and B1. Once unit
23 has lifted the skip, a `launch:after` issue, which is not in the list, ranks by its `priority:*` label, then oldest first.

While the master plan of #1 exists, the loop works the open `launch:now` issues before its next unit, and the open
`launch:before` issues after the last unit that comes before the Cutover (unit 22). The unit after the Cutover (23,
which removes the legacy code) is the "last unit of #1" that takes `launch:after` out of the skip labels.
