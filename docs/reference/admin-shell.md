# Admin sign-in, frame and look

Read before working on the admin's sign-in, routes, frame or shared look.

## API

- Admin auth (`/api/admin/*`): ASP.NET Core Identity on the `core` tables, roles `admin` and `superadmin` (`AdminRoles`). The
  session is the cookie `__Host-aj-admin` (HttpOnly, Secure, SameSite=Strict, no Expires, 8 hours sliding). It is Secure only,
  so the admin works only over https, i.e. through the tunnel; the LAN edge on plain http cannot sign in, by design. Every
  POST, PUT, PATCH and DELETE needs an antiforgery token: `GET /api/admin/auth/antiforgery` (204) sets `__Host-aj-af` and a
  readable `XSRF-TOKEN`, and the page sends that back as `X-XSRF-TOKEN`, which Angular's `HttpClient` does by itself. The token
  is bound to the user, so the sign-in and the sign-out each answer with a new `XSRF-TOKEN`. `POST /api/admin/auth/login`
  (`{ "email", "password" }`) is 204, or 401 `Email or password is incorrect.` for every failure (unknown email, wrong password,
  locked, no admin role), so no answer tells whether an account exists. `POST /api/admin/auth/logout` also ends the user's other
  sessions. `GET /api/admin/auth/me` is `{ email, roles }`. Five wrong passwords lock an account for 30 minutes. Three failed
  sign-ins from one client IP in 15 minutes make the fourth a 429 (successes do not count; `LoginThrottle`). Each sign-in, failed
  sign-in, lockout and sign-out is a row in `core.audit_log`. Cookie keys are kept in `core.data_protection_keys`. Every admin
  endpoint is mapped on the group `MapAdmin()` returns, which holds the `Admin` policy, the `admin` rate limit and the antiforgery
  filter; `AdminRouteInvariantTests` fails for a route under `/api/admin` that skips any of them.

## Pages

- The admin app (`projects/admin`, client-rendered, noindex) has these routes behind the edge's SPA fallback: `/login` (public),
  `/` (the home page), `/consultations` and `/consultations/:site/:requestNumber`, `/quotes` and `/quotes/:site/:quoteNumber`,
  `/invoices` and `/invoices/:site/:invoiceNumber`, `/appointments`, `/appointments/:site/:id`, `/refused-requests`, `/refused-requests/:site/:id`, `/availability`, `/catalog`, `/catalog/:site/new`, `/catalog/:site/:id`, `/vehicle-prices`, `/vehicle-prices/new`, `/vehicle-prices/:id`, `/visits`, `/errors`, `/errors/:source/:id`, `/performance` and `/settings`, and a `**` wildcard that is the shared not-found page. All sit in `AdminFrame` (skip link, header with the site name, the sections nav (`ADMIN_NAV`) and, when signed in, the email
  and a Sign out button, an offline notice in the admin's own words, `<main>`, footer). `signedInGuard` asks `GET auth/me` once, keeps `{ email, roles }` in `AdminSession` (a signal), and sends a 401 to
  `/login?next=<path+query+fragment>`; an answer it cannot get (the edge's 503, no connection, a 5xx) opens the page and says
  it cannot tell, never a redirect loop. `signedOutGuard` sends a signed-in admin from `/login` to `/`. An admin call that is
  answered 401 (anything under `/api/admin/` but `auth/*`) clears the session and goes to `/login?next=<current page>`
  (`adminUnauthorizedInterceptor`). `next` is untrusted: `safeNextPath` (`session/next-path.ts`) accepts only a path that
  starts with exactly one `/`, has no backslash or control character before or after decoding, resolves to this origin, and is
  not `/login`; anything else is `/`. The sign-in asks `GET auth/antiforgery` first, every time, then `POST auth/login`
  (Angular's `HttpClient` sends the `XSRF-TOKEN` cookie back as `X-XSRF-TOKEN`; the app's http features come in through
  `provideSite('admin', ...features)`), then `GET auth/me`; a 401 shows the API's sentence and clears the password, a 429 shows
  its sentence, an offline answer says so. Sign-out asks for a token, posts `auth/logout` (a 401 counts as signed out) and goes
  to `/login`; if it fails the page says the admin is still signed in. The page works only over https, i.e. through the tunnel: on
  the LAN listener a correct sign-in cannot keep a session (the API fails it, or the browser drops the Secure cookie, and the
  page then says the session was not kept or that the sign-in did not work), while a wrong one still gets its 401 sentence. `<aj-form-status>` and the shared offline banner carry lan's
  copy ("booking system"), so the admin has its own status text.
- Admin (web), the look and the consultations. The admin has its own theme, set in `lib/theme/tokens-admin.ts` and unlike any public
  site's: "graphite", a dark true-neutral charcoal with off-white ink and one soft sky blue as its only accent (not green, purple or
  orange, which are lan, dev and car, and not slate with petrol blue), every pair AAA. The light palette is in issue #51. The one place a site's colour appears is the site badge on a row (`lanAccent` and `carAccent`),
  always with the site's word on it. Fonts are Outfit (self-hosted, `fonts-lan.css`) only. The shared look is `projects/admin/src/styles.css`
  (buttons, fields, notices, panels, badges, and `.aj-table`, which becomes stacked rows below 48rem: give each `<td>` a
  `data-label`); a component's own stylesheet holds only its layout. The pieces later admin sections reuse are in
  `projects/admin/src/app/ui/`: `AdminFrame`, `AdminStatus` (the admin's own status and error regions, with `reload` for a 409
  and `retry`), `StatusBadge` and `SiteBadge` (the word is always on them), `StatusTrack` (the progress marks, compact in a row,
  labelled on a detail page), `FilterBar` and `DetailPanel`. `ApiClient` has `patch`.
