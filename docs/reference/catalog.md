# Settings, catalog and vehicle prices (admin)

Read before working on the labor rate, install times, the catalog or the car site's vehicle prices.

## API

- Admin settings and catalog (`Admin/SettingsAdmin.cs`, `Admin/CatalogAdmin.cs`; the rules are Core's `CatalogRules` and the validators
  in `Validation/CatalogAdminValidator.cs` and `SettingsAdminValidator.cs`). Every call names one site that is exactly `lan` or `car`
  (and, for an item, a hyphenated GUID), else a 404, and reads that site's own context. `GET /api/admin/{site}/settings` is `{ site,
  laborRate, updatedAt }` (`laborRate` null when the stored value is not usable: `LaborRate.FromSettings`, the one copy the quote
  builder reads too); `PUT { laborRate, expectedUpdatedAt }` takes a rate over 0 and at most 9999.99 with at most 2 decimals, writes
  only that key with `jsonb_set` (the row's other keys stay) `WHERE site AND updated_at = expected` (a 409 "reload them"), and
  audits `settings-update` `{ fromLaborRate, toLaborRate }`; the same rate again is a 200 with no write and no audit row. **For car
  only**, the GET also has `installMinutes` (every service of `contracts/car-options.json`, in the contract's order, as they are in
  effect: a service with no usable stored time shows the default 120; lan's answer has no such member) and the PUT takes an optional
  `installMinutes` object of service to minutes (a service left out keeps its time): each key must be a service of the contract (else a
  400 on `installMinutes`, never echoing the key) and each value a whole number from 0 to 480 in steps of 15 (a 400 keyed
  `installMinutes.<service>`; a value sent as text is a 400 for the body); lan's PUT with `installMinutes` is a 400 on `installMinutes`.
  Only the keys that change are written (the object is merged from the row read, which the same version condition keeps current, and every
  other key in it stays), a PUT that changes neither the rate nor any time is a 200 with no write and no audit row, and the audit row says
  `installMinutesChanged: [services]` (car's only; never the minutes' text beyond the service names). Any admin may save. `GET .../catalog` (`q` over name and code, `active` = `all|on|off`, `category`) is `{ site, items, categories,
  unitTypes }`, each item with `protected`, `seeded`, `canDelete` (for the signed-in user) and its parts count; `GET .../catalog/{id}`
  is the item, its `components` and the items that use it (`usedBy`), the reason it cannot be deleted (`deleteBlockedReason`) and
  its version `updatedAt`, read in one snapshot. `POST .../catalog` makes an item (a 201 with the detail); `PUT .../catalog/{id}`
  replaces every editable field; `PATCH .../catalog/{id}/active { isActive, expectedUpdatedAt }`; `PUT
  .../catalog/{id}/components { components: [{ componentId, quantity }], expectedUpdatedAt }` replaces the whole parts list;
  `DELETE .../catalog/{id} { expectedUpdatedAt }` is **superadmin only** (the route carries `AdminPolicies.SuperAdmin` on top of the
  group's, and `AdminRouteInvariantTests` lists it: an admin gets a 403). Every write is one transaction with its audit row
  (`catalog-create`, `catalog-update` with the names of the changed fields and the price before and after, `catalog-active`,
  `catalog-components` with the count, `catalog-delete`; entity `catalog-item`, id the code; never a field's text beyond the code and
  the name) and lands only while the item is still the one the admin saw (`WHERE id AND updated_at = expected`, a 409 "reload it";
  a write that changes nothing is a 200 with no write). **The public quote needs the items of `PriceCodes` (a missing or inactive
  one is a 503 for every customer), so those cannot be turned off, deleted, or given another code or unit type (a 409 with the
  reason), and the deposit threshold item always keeps a threshold amount; their prices may change.** An item the seeder would
  bring back at the next start (`DatabaseSeed.IsSeededCatalogCode`, read from the embedded file the seeder uses) cannot be deleted
  (a 409: turn it off instead), nor can an item that is a part of another (a 409 naming the item that uses it), nor, on car, an item a
  vehicle price uses as a part (a 409 naming the price, "2018–2022 Honda Civic (Car audio)", from `deleteBlockedReason` and `canDelete` too;
  `vehicle_price_parts` keeps `ON DELETE RESTRICT`, and the delete asks before and after the parts lock); its own parts go with
  it, and quote and invoice lines that used it keep their text and prices (`catalog_item_id` is set to null). A code is chosen at
  create, `^[A-Z0-9][A-Z0-9-]{1,39}$`, unique per site (the index decides a race: the same 400 on `code`), never starting with
  `DEPOSIT-`, and never changes; a new item is never a `Threshold`; a unit type is the enum's name, exactly. Money is at most
  1000000.00 with 2 decimals (a larger price could overflow a public quote's total), labor hours and a part's quantity at most
  9999.99; the purchase link is an absolute http or https address (it is shown as a link). A parts list has 0 to 50 parts of this
  site, none twice, none the item itself, and **no loop** (an item that already needs this one, directly or through others, is a 400
  on `components[i].componentId`); a save takes the site's parts lock first and reads the other lists after it, so two saves cannot
  each pass against the other's old list, and **a delete takes the same lock first**, so a delete and a save of a parts list that names the item take
  turns (a delete that waits finds the part and is a 409; a save that waits finds the item gone, a 400) and never end as a 500; **the saves of a vehicle price take that same lock** (after their own, below). The table keeps no order, so parts are listed by code. **Effects:** a price change applies
  at once to the public calculator and to new quotes; a quote already saved keeps its prices until an admin saves it again in the
  builder, and an invoice never changes; **no email** is queued for any of it.
- Admin vehicle prices (`Admin/VehiclePriceAdmin.cs`; the rules are Core's `VehicleKey`, `VehiclePricing` and
  `Validation/VehiclePriceAdminValidator.cs`, the tables `car.vehicle_prices` and `car.vehicle_price_parts`, which lan has too, empty and
  with no route). The car site's list of vehicles that get an instant price (see `docs/reference/public-forms.md`). Every route is on `MapAdmin()` and
  names a site that is exactly `car` (lan and anything else is a 404, as is an id that is not a non-zero hyphenated GUID); any admin may
  write; every answer is `Cache-Control: no-store`. An entry is a make, a model, **a range of model years** (`yearFrom` to `yearTo`,
  inclusive, `vehicleYearMin` to next year by the clock, from not after to), **one service** from `contracts/car-options.json`, the labor
  hours (0 to 9999.99, 2 decimals), an optional **install time adjustment** (`installMinutesAdjust`, whole minutes from -240 to 240 in steps
  of 15, 0 when not sent, so a PUT that leaves it out puts it back to 0; the minutes a car install of a vehicle this entry applies to takes
  more or less, see `docs/reference/public-forms.md`; a 400 on `installMinutesAdjust`; it is not a price) and 0 to 20 catalog parts of the car site (each
  lineable and active, none twice, a quantity over 0 and at most 9999.99, 2 decimals), with at least one part or labor hours over 0 (an
  adjustment alone is not an entry). The make and model are kept as typed (trimmed, 1 to 40 and 1 to
  60) and matched by their **keys**: `VehicleKey.Normalize` (only letters and digits, lower case, accents folded by hand to the base letter and full-width forms to ASCII, since `string.Normalize` does nothing under `InvariantGlobalization`), so "F-150", "f 150" and "F150"
  are one model and a make or model with no letter or digit is a 400. `GET /api/admin/car/vehicle-prices?q=&service=&active=all|on|off`
  is `{ items, truncated }` cut at 1000, ordered by make key, model key, service (bytewise) and first year; `q` is the make or the model
  (case-insensitive, `%`, `_` and `\` escaped), a bad `service` or `active` is a 400 keyed by its name. An item has `serviceLabel`,
  `laborHours`, `installMinutesAdjust`, `partCount`, `isActive` and `updatedAt` (the detail has `installMinutesAdjust` too). `GET .../vehicle-prices/{id}` is read in one repeatable-read snapshot, with the labor rate read through the same site context (`core.settings` is in the same database): the parts (code, name,
  price now, quantity, `isActive`, `isLineable`), the car labor rate (null when it has none), the version `updatedAt` and **`priceable`
  with its `reason`** (Core's `VehiclePricing.Problem`, the one copy the public matcher uses: turned off, a part turned off or not
  lineable, labor hours with no rate, or an entry that comes to $0.00 or too much for a quote, each line rounded to cents). `POST` (a 201 with the detail, active), `PUT .../{id}` (every field and the whole parts list,
  with `expectedUpdatedAt`), `PATCH .../{id}/active { isActive, expectedUpdatedAt }` and `DELETE .../{id} { expectedUpdatedAt }` (a 204;
  the parts go with the entry, and quotes keep their lines: a quote line has no link to the list). A write lands only while the entry is
  still the one the admin saw (`WHERE id AND updated_at`, a 409 "This price changed since you opened it; reload it."), writes one
  `core.audit_log` row in the same transaction (`vehicle-price-create|update|active|delete`, entity `vehicle-price`, id the GUID, data
  the make, model, years, service, part count, labor hours and install time adjustment, never more), and a write that changes nothing is a 200 with no write and
  no row. **The entries of one make key, model key and service never overlap** (inclusive, **a turned-off entry counts**, so it can
  be turned on again): there is no `btree_gist`, so every write that creates or moves an entry takes the transaction-scoped advisory
  lock `car:vehicle-prices` first and asks under it (two saves cannot each pass against the other's old rows); an overlap is a 400 on
  `yearFrom` naming the other entry ("2018–2022 Honda Civic (Car audio) already has a price."). **The one lock order is
  `car:vehicle-prices`, then `car:catalog-parts`** (a POST or PUT names catalog items, so it takes both and reads the catalog after
  them; the catalog's delete and a parts-list save take only the second): a delete of an item and a save that names it take turns (the
  delete that waits finds the part, a 409; the save that waits finds the item gone, a 400 on `parts[i].catalogItemId`), and a foreign
  key refusal at the save (23503 or 23001) is the same 400 and never a 500. Turning a catalog item off is allowed: the entries that
  use it stop pricing (`priceable` false) and the customer gets a request, and turning it on prices again. **No email** is queued for
  any of it, and the list is never published: `GET /api/car/quotes/pricing` stays unmapped.

## Pages

- Admin (web), the settings and the catalog (`settings/`, `catalog/`). `/settings?site=` has the site's labor rate in one field, formatted
  from the API's answer, saved with the version (`expectedUpdatedAt`; a 409 offers Reload, a 400 puts the API's sentence under the
  field); the page checks only that the text is a number. **For car** the same form has the **install times**: a field "Install time:
  <service label> (minutes)" for each service of the contract (imported, never copied, with the contract's limits in the hint: whole
  minutes from 0 to 480 in steps of 15), filled from the API's `installMinutes`, saved in the same PUT as the rate (only the times that
  changed are sent; a time that is not whole digits is said under its field without a call, the API's sentence for the range and the
  steps, `installMinutes.<service>` on that field), with a line that says what they do: the length of a car install booking is the sum of
  its services' times plus the vehicle's adjustment, rounded up to the whole hour and held to 1 to 8 hours, the customer never chooses it,
  a change applies to the next booking and a booked appointment keeps its length, no email. Lan's page is as it was (no times, the
  button says "Save labor rate"). `/catalog?site=&active=&q=&category=` lists a site's items (name and code, category,
  unit, price, and On or Off in words; an item the public quote needs carries "Needed by the public quote"); the filters live in the address,
  the categories and unit types come from the API. `/catalog/:site/new` and `/catalog/:site/:id` are one page: the item's fields, an
  **Active** checkbox on the same line as its label (it applies at once, and is disabled with the API's reason while an item the public quote
  needs is on), the parts editor (pick an item, a quantity, Remove; **no up or down buttons, because the table keeps no order**; saved whole
  with the version, each 400 said under the part's code), the items that use this one, and Delete, offered only when the API says
  `canDelete` (with its reason when it does not) and confirmed in the page, never with `window.confirm`. The unit type of an item the
  public quote needs is disabled with the API's reason. What the admin types is kept through a failed save, and a 409 offers Reload. Both
  pages say what a change does (a price applies at once to the public calculator and to new quotes; a saved quote keeps its prices until
  it is saved again in the builder; invoices never change; no email). Every amount shown comes from the API and is only formatted. The site, the
  id and the filters in the address are untrusted: an id that is not a hyphenated GUID, or a site that is not `lan` or `car`, is "not found" without
  a call.
- Admin (web), the vehicle prices (`vehicle-prices/`). The nav has **Vehicle prices** (`/vehicle-prices`), the car site's list of vehicles that
  get an instant price (the API is "Admin vehicle prices" above; the site is always `car`, so no route or call names one).
  `/vehicle-prices?q=&service=&active=` lists the entries (make and model, years as "2018–2022" or one year, service, labor hours, parts and On
  or Off in words, and the **install time** as "+30 min" or "−15 min", empty for 0); the filters live in the address (a select applies when changed (with the search text typed so far), the search when submitted), a `service` that is not in
  `contracts/car-options.json` or a state that is not all, on or off falls back to "all" with no error, an answer for filters the admin has since
  changed is dropped, the list says in words when the API cut it ("Showing the first 1,000 prices"), and an empty list says a car quote for a
  vehicle not on it stays a request. `/vehicle-prices/new` and `/vehicle-prices/:id` are one page: make, model, year from and to (number inputs;
  the contract's `vehicleYearMin` is a hint only), the service (a select of the contract's labels, which are imported, never copied, and so are the
  make and model limits), the labor hours, the **install time adjustment** ("Install time adjustment (minutes)", a signed whole number as text:
  empty is 0, text that is not a whole number is said under the field without a call, the range and the steps are the API's to say, with the
  contract's limits in the hint and a link to the car settings where the base times are), and the **parts** editor, all saved whole with the version (`expectedUpdatedAt`) in one PUT (a new entry is
  one POST, then the page goes to `/vehicle-prices/<id>` in place of itself, carrying whatever was typed while the POST was out, which shows
  there as unsaved changes: `VehiclePriceCarry`). The parts are picked from `GET car/quotes/builder` (the items the API
  accepts as a part), with a quantity and Remove, **no up or down buttons, because the table keeps no order**, at most 20; a stored part the API no
  longer accepts (its item was turned off) keeps its row with its code and name, says so in words and can only be removed; when the builder cannot be
  read the stored parts still show and save, and adding a part says it can't be done now. **Active** is a checkbox on the same line as its label,
  applies at once and goes back when refused (not shown for a new entry). The **Instant price** panel is the API's own verdict on the saved
  entry: "Gives an instant price" with a check mark, or "Does not price: <the API's reason>" in words, never by colour alone, the car labor
  rate formatted or "The car labor rate is not set" with a link to `/settings?site=car`, and each part's price now; **the page decides nothing and
  computes nothing** (no total, no priceability rule, an unread amount is never $0.00). The page says what an entry does, and only that: a car quote
  gets the price at once when its vehicle matches, the customer says we supply the parts and every service they chose has an active price, any other
  stays a request, a saved quote keeps its prices, no email. A 400 goes on its field (`yearFrom` for the overlap sentence, a part's under that
  part), a 409 shows the API's sentence with Reload, what was typed is kept through a failed save, and Delete is confirmed in the page, never with
  `window.confirm`. The id in the address is untrusted: one that is not a non-zero hyphenated GUID is "not found" without a call.
