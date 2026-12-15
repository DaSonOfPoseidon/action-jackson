# Web (Angular)

Commands and traps for `apps/web/`. What each site and page does is in `docs/reference/` (see the map in the root `AGENTS.md`).

## Workspace

- `apps/web/` is an Angular 22 workspace: the apps `main`, `lan`, `car`, `dev` and `admin` (project names equal the site
  keys of `contracts/sites.json`) and the library `shared` (`@aj/shared`, consumed by path mapping, never built alone).
  Node commands never run on the host (its Node is older than Angular's engines): `scripts/node.sh <command>` runs them in
  a pinned Node 24 container, in `apps/web`, e.g. `scripts/node.sh npm ci --ignore-scripts`, `scripts/node.sh npm test`.
- Every version is pinned exactly (`.npmrc` has `save-exact=true`); install with `npm ci --ignore-scripts`, then
  `npm audit signatures`. Runtime dependencies are Angular (`@angular/forms` included: the lan form uses Signal Forms, a stable API in 22.3, so its own `@standard-schema/spec` and `zod` come with it), rxjs and tslib only. No zone.js, no external fonts, icon kits or CDNs (a site may self-host its own fonts: Syne and Figtree are main's, Unbounded
  and Outfit are lan's, Bricolage Grotesque and Instrument Sans are dev's, Archivo is car's; they live in `apps/web/projects/shared/src/fonts/` as woff2 with their OFL licences, wired in by
  `shared/src/styles/fonts.css`, `fonts-lan.css`, `fonts-dev.css` and `fonts-car.css`, and served from the site's own origin; lan sets no monospace type at all).
- npm scripts: `npm test` (Vitest for `shared`, `main`, `lan`, `car`, `dev` and `admin`, then `node --test` for the build scripts), `npm run build` (every app, then
  `scripts/csp.mjs`, `scripts/seo.mjs` and `scripts/feed.mjs`), `npm run blog` (the blog's Markdown; see `docs/reference/sites.md`), `npm run test:dist` (checks the build output). The output is
  `apps/web/dist/<key>/browser`, which `scripts/stage-sites.sh` stages for the edge (the Pi deploy and the e2e run use it). The admin's
  unit tests run six files at a time (`projects/admin/vitest.config.mts`): vitest starts a jsdom worker per core, and with the
  admin's 35 spec files on 24 cores they went over the 4 GiB of `scripts/node.sh`.
- The public apps are prerendered (static output, route `/404` becomes `404.html`, `sitemap.xml` and `robots.txt` per site);
  admin is client-rendered, noindex, with a `Disallow: /` `robots.txt`. A public page makes no API call at render time.
- CSP: Angular's `autoCsp` refuses to combine with prerender, so `scripts/csp.mjs` adds, to every built page, a
  `<meta http-equiv="Content-Security-Policy">` with `script-src 'self'` and the SHA-256 of each inline script, and fails
  the build on an inline event handler or `javascript:` URL. The edge adds the rest as a header (no `script-src`): both
  policies are enforced, so scripts are controlled by the meta and everything else by the header.
- Each site stands alone: there is no cross-site navigation, and only the main hub's tiles, and the one link in main's About page to the
  developer portfolio (the resume and work history live there, and are not copied), link to the other sites.
