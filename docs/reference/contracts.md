# Contracts

Read before changing a file in `contracts/`.

## The files

- `contracts/` holds files shared by the API and the Angular app. `contracts/lan-options.json` has the lan forms' option
  lists and limits: `ActionJackson.Core` embeds it (`SiteOptions`) and the Angular app imports the same file. Edit it
  there, never in a second copy. `contracts/car-options.json` is the same for the car forms (the services, the equipment, the booking
  kinds and the limits): `ActionJackson.Core` embeds it (`CarOptions`) and the car app imports it (`projects/car/src/app/data/options.ts`).
  Its `limits.booking` also has `installMinutes` (`min` 0, `max` 480, `step` 15, `default` 120: the base time of a service) and
  `installAdjustMinutes` (`min` -240, `max` 240, `step` 15: a vehicle's adjustment), which Core refuses to start without and the admin
  imports. `contracts/sites.json` is the registry of sites: each site's key, its hosts (production and
  `.localhost`), whether it is a single-page app, the `www` host redirects and the legacy path redirects. A path redirect
  matches whole segments (`/admin` is not `/administrator`) and may have `"strip": true`, which drops the prefix from the
  Location (`/admin/x?y` becomes `/x?y`): `main` and `admin` both have one for `/admin`, so `actionjacksoninstalls.com/admin/x`
  goes in one 301 to `admin.actionjacksoninstalls.com/x`, and the same path on the admin host loses its prefix on the same
  host. A stripping rule is the only kind that may name its own site. `ActionJackson.Edge`
  embeds it and refuses to start on a bad one; the Angular apps import the same file.
