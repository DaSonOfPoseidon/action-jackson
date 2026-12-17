# Consultations, appointments and availability (admin)

Read before working on the admin's consultations, appointments or opening hours.

## API

- Admin consultations (`Admin/ConsultationAdmin.cs`): `GET /api/admin/consultations` lists the requests of both business sites,
  newest first, as `{ items, next }` (`site`, `status`, `q` (name, email or request number, case-insensitive, with `%`, `_` and `\`
  escaped), `limit` 1 to 100 (default 50) and `before`, an opaque cursor of created at, site and number). Each site is read through
  its own `BusinessDbContext` and the pages are merged in memory, never joined; a bad parameter is a 400 `ValidationProblem` keyed
  by its name. `GET` and `PATCH /api/admin/{site}/consultations/{requestNumber}` take a site that is exactly `lan` or `car` and an
  8-digit number, else a 404. Every detail carries `allowedStatuses`, from `ConsultationWorkflow` (Core), the only copy of the
  rules: the line New, Contacted, ConsultationScheduled, Quoted, Booked, Completed may be jumped forward or stepped back one;
  Completed is final; any other status may be Closed; Closed may only be reopened as New. `PATCH { expectedStatus,
  expectedUpdatedAt, status?, adminNotes? }` validates the status against the enum and the workflow (a refused move is a 409 with a
  sentence), writes with `WHERE status = expectedStatus AND updated_at = expectedUpdatedAt` (a request that changed meanwhile, notes
  at the same status included, is a 409 "reload it"; `updatedAt` is the request's version and every write moves it), sets `updated_at`, and writes a
  `core.audit_log` row (`consultation-update`, the site, `{ from, to, notesChanged }`) in the same transaction, never the notes'
  text. Notes are at most 4000 characters (`admin_notes`, a check constraint in both schemas); blank clears them; omitted keeps them.
  **A car request has its own shape** (`Admin/CarRequestViews.cs`, read by the record's schema, never by what its details look like or by a
  header): the detail's `details` has `car: { vehicle: { year, make, model, trim }, interestedServices: [labels], message }` and the lan-typed
  members (`squareFootage`, `isp`, `interestedPackage`) are null and `currentIssues` and `interestedServices` empty; for a lan record `car` is
  null and nothing else changes. The labels come from `contracts/car-options.json`, and a value the contract no longer lists is shown as stored.
- Admin appointments (`Admin/AppointmentAdmin.cs`): `GET /api/admin/appointments?from=&to=` (both required, Chicago dates
  `YYYY-MM-DD`, `to` at most 62 days after `from`, years 2000 to 2099; optional `site`, `status`, `q`: the customer's name, email
  or phone, or the quote number, `%`, `_` and `\` escaped) lists the appointments that start on those Chicago days, soonest first,
  as `{ items, truncated }`, cut at 1000. Each site is read through its own context and merged in memory. `GET` and `PATCH
  /api/admin/{site}/appointments/{id}` take a site that is exactly `lan` or `car` and a hyphenated GUID, else a 404. The detail has
  the customer (phone from the customer, else the one given when booking), the quote number, the history newest first,
  `allowedStatuses` and `rescheduleStatuses` (both from `AppointmentWorkflow` in Core, the only copy: Scheduled to Confirmed to
  InProgress to Completed, jumped forward or stepped back one, Completed final; Scheduled and Confirmed may be Cancelled or NoShow,
  which may only be reopened as Scheduled; a holding status that is not Completed may go to NeedsReview, which lets go of the time
  and is settled as Scheduled, Confirmed or Cancelled; only Scheduled, Confirmed and NeedsReview may be given a new time).
  `GET .../appointments/{id}/availability?date=` lists the open starts of that day for this appointment's kind and length, with the
  appointment itself left out of the ones that take time. `PATCH { expectedStatus, expectedUpdatedAt, status?, notes?, date?, time? }`
  (`date` and `time` together, Chicago, the length is kept) writes with `WHERE status AND updated_at` like the consultations (a
  409 "reload it"), adds one `appointment_history` row (actor: the admin's email; both statuses; both starts when the time moved;
  never the notes) and one `core.audit_log` row (`appointment-update`, `{ from, to, fromStartsAt, toStartsAt, notesChanged }`) in the
  same transaction. A new time, or a move into a status that holds a time, takes the day locks of the old and the new date,
  earliest first (a booking takes one), and asks `BookingRules` like the public booking does: **an admin follows the same opening
  rules and blackout dates as a customer**, and an exception is made by changing the rules. A new time that is past, too far
  ahead, on a blackout date or off the grid is a 400 on `date` or `time`; one that clashes is a 409 "That time isn't available."; a
  time that is kept is checked only for a clash. The database's refusals (the overlap constraint, a second appointment for a quote)
  are the same 409s, and a deadlock is retried, three attempts in all, as in the booking (`Business/BookingData.cs` holds what the
  two share). The `notes` are the appointment's one notes column: what the customer wrote when booking, and what an admin makes of
  them. **No email is queued for an admin's change**: SMTP may be off (issue #15) and nothing promises one.
- Admin availability (`Admin/AvailabilityAdmin.cs`): `GET /api/admin/{site}/availability` is the rules, the blackout dates from today
  on and a `version` (the SHA-256 of the canonical rules). `PUT .../availability/rules { rules, expectedVersion }` replaces the whole
  set in one transaction under the site's `rules` advisory lock; a stale version is a 409; each rule is a day 0 to 6 (once), `opens` and
  `closes` as `HH:mm` (closes after opens) and `slotMinutes` 15 to 240; **an empty set is a 400**, because the lan rules are seeded
  again into an empty table at the next start, so a day is closed with a blackout date. Appointments already booked are not touched.
  `POST .../availability/blackouts { date, reason? }` (today or later) takes the date's day lock and is a 409 when blocking appointments
  start that Chicago date ("N appointments are booked on <date>; move or cancel them first.") or the date is already a blackout date;
  `DELETE .../blackouts/{date}` is a 404 for a date that is not one. Every write is an audit row (`availability` entity; never the
  reason's text).

## Pages

- The consultations pages (`consultations/`):
  `/consultations` keeps `site`, `status` and `q` in the address (a select applies when changed, the search when submitted),
  pages through the API's cursor with "Load more", and drops an answer for filters the admin has since changed;
  `/consultations/:site/:requestNumber` shows what the customer sent, a status select that offers the current status and exactly
  `allowedStatuses` (the page has no rules of its own), and the notes (4000 characters). A save sends `expectedStatus` and the detail's `updatedAt` as `expectedUpdatedAt`; a 409 shows
  the API's sentence with a Reload button, a 400 puts its messages on the field. The home page counts the New requests of each site
  from the list endpoint and links to the list filtered to it. Dates are Chicago time. The route values are untrusted: a site
  that is not `lan` or `car`, or a number that is not 8 digits, is "not found" without a call.
- Admin (web), the appointments and the availability (`appointments/`, `availability/`). `/appointments` has two views in the
  address (`view=list|week`, with `site`, `status`, `q`, `from` and, for a list, `to`): the list is grouped by Chicago day, the week
  is seven columns Monday to Sunday (a phone gets them one after the other) with each appointment a block of its time, customer,
  site badge and status word; Previous week, Today and Next week step the days, and the page asks the list endpoint for the days it
  shows. Days and times are Chicago time through `Intl.DateTimeFormat` with the zone (`appointment-models.ts`), never
  `toISOString()`. `AppointmentStatusBadge` is the status pill. `/appointments/:site/:id` has a status select of exactly
  `allowedStatuses`, the notes, a "new time" fieldset offered while the chosen status is in `rescheduleStatuses` (a date, then the
  open starts the API lists for it, labelled Central Time) and the history; a save sends the version, a 409 shows the API's
  sentence with Reload, and what the admin types while a save is out is kept. `/availability?site=` has a row for each day (a
  checkbox on one line with its label, then first start, last start and the minutes between starts), saved with `expectedVersion`
  and refused in the page, with the API's sentence, when no day is open, and the blackout dates with add and remove. The home page
  counts each site's appointments today and the ones needing review, and a site that has any gets a line for the ones needing review whose
  day has already passed (from 62 days back to yesterday, never today: an outage makes them, when a booking the edge took in is
  replayed for a time that has gone by since; today's own are in the other line, and a list cut off at 1000 keeps a site's line as "0+"). The site, the id and the dates in the address are untrusted.
