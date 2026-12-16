import { defineConfig, devices } from '@playwright/test';

// The e2e run goes through a real edge (server/src/ActionJackson.Edge) serving the built sites. EDGE_ORIGIN is where
// that edge listens (http://edge:8080 in scripts/web-e2e.sh, http://127.0.0.1:8080 in CI). Its API is down: it proxies to an
// address nothing listens on, so a call to /api/* gets the edge's 503. The pages are opened by their real Host names,
// http://<key>.localhost and http://localhost (main): Chromium is told to send those names to the edge's address, so the
// edge picks the site by Host exactly as it does in production.
//
// EDGE_API_ORIGIN is a second edge of the same build with the real API and a fresh database behind it. A browser maps the
// host names to one edge for its whole life, so the specs that need it (e2e/lan-forms.spec.ts, lan-quote.spec.ts, lan-book.spec.ts, lan-beacon.spec.ts) run as a project of their own
// with that edge in its mapping. Their tests are tagged: @down on the API-down edge, @up on the other.
//
// EDGE_API_TUNNEL_ORIGIN is the TUNNEL listener of that same edge (port 8081 in scripts/web-e2e.sh, 8091 in CI), for
// e2e/admin.spec.ts: only that listener tells the API the request came over https, which the admin's Secure cookies need
// (project admin-api-up; its @down tests run on the API-down edge's LAN listener, project admin-api-down).
// e2e/car-forms.spec.ts uses the same listener (project car-forms-up), but for the client IP: the API's limits are per IP, the lan forms' blocks use
// up the budget of the one address of the LAN listener, and the tunnel listener takes the IP from a CF-Connecting-IP of the test's own.
//
// EDGE_SNAPSHOT_ORIGIN is a third edge (e2e/offline-snapshot.spec.ts, project forms-snapshot): it reached the real API through a forwarder, took
// a snapshot of it, and then the forwarder was stopped, so it answers the five public reads from the snapshot (with X-Data-As-Of) and
// refuses everything else under /api. It is not set when a run has no such edge, and then that spec has no project.
//
// EDGE_QUEUE_ORIGIN is a fourth edge (e2e/offline-queue.spec.ts, project forms-queue, which runs after forms-snapshot): its API is behind a
// forwarder the spec cuts and restores during the run (EDGE_QUEUE_CONTROL), so the edge takes a consultation and a booking in while the API
// is gone and sends them when it is back. The admin's side of that spec opens its own browser on EDGE_API_TUNNEL_ORIGIN.
const edgeOrigin = process.env['EDGE_ORIGIN'];
if (!edgeOrigin) {
  throw new Error('EDGE_ORIGIN is not set: scripts/web-e2e.sh sets it, and the CI web job does too');
}
const apiEdgeOrigin = process.env['EDGE_API_ORIGIN'];
const apiTunnelOrigin = process.env['EDGE_API_TUNNEL_ORIGIN'];
const snapshotOrigin = process.env['EDGE_SNAPSHOT_ORIGIN'];
const queueOrigin = process.env['EDGE_QUEUE_ORIGIN'];

const resolverArgs = (origin: string): string[] => {
  const hostPort = new URL(origin).host;
  return [`--host-resolver-rules=MAP *.localhost ${hostPort},MAP localhost ${hostPort}`];
};

const forms = /lan-(forms|quote|book|beacon)\.spec\.ts$/;
const admin = /admin\.spec\.ts$/;
const carForms = /car-forms\.spec\.ts$/;
const snapshotSpec = /offline-snapshot\.spec\.ts$/;
const queueSpec = /offline-queue\.spec\.ts$/;

export default defineConfig({
  testDir: './e2e',
  globalSetup: './e2e/global-setup.ts',
  fullyParallel: true,
  forbidOnly: true,
  retries: 0,
  workers: 2,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: { ...devices['Desktop Chrome'] },
  projects: [
    // Every spec but the forms' and the admin's, against the API-down edge (the car forms' @up spec is all @up: it has no run here).
    { name: 'chromium', testIgnore: [forms, admin, carForms, snapshotSpec, queueSpec], use: { launchOptions: { args: resolverArgs(edgeOrigin) } } },
    // The admin's specs that need the API to be down (the offline notices).
    { name: 'admin-api-down', testMatch: admin, grep: /@down/, use: { launchOptions: { args: resolverArgs(edgeOrigin) } } },
    // The forms' specs that need the API to be down (the offline notice, and the checks that send nothing).
    { name: 'forms-api-down', testMatch: forms, grep: /@down/, use: { launchOptions: { args: resolverArgs(edgeOrigin) } } },
    // The forms' specs that submit to the real API. Only when there is a second edge to open them through.
    ...(apiEdgeOrigin
      ? [{ name: 'forms-api-up', testMatch: forms, grep: /@up/, use: { launchOptions: { args: resolverArgs(apiEdgeOrigin) } } }]
      : []),
    // The pages that show data from a snapshot, through the third edge: it held a snapshot of the real API and then lost the API. Only when
    // the run has that edge. No other project matches this file (the first one ignores it).
    ...(snapshotOrigin
      ? [{ name: 'forms-snapshot', testMatch: snapshotSpec, grep: /@snapshot/, use: { launchOptions: { args: resolverArgs(snapshotOrigin) } } }]
      : []),
    // The edge that queues what it is sent while its API is cut, and sends it when the API is restored. Only when the run has that edge and
    // the control of its forwarder. It runs after forms-snapshot (the project it depends on, when the run has one).
    ...(queueOrigin
      ? [
          {
            name: 'forms-queue',
            testMatch: queueSpec,
            grep: /@queue/,
            dependencies: snapshotOrigin ? ['forms-snapshot'] : [],
            use: { launchOptions: { args: resolverArgs(queueOrigin) } },
          },
        ]
      : []),
    // The admin's specs that sign in against the real API, through the tunnel listener of the edge in front of it.
    ...(apiTunnelOrigin
      ? [
          { name: 'admin-api-up', testMatch: admin, grep: /@up/, use: { launchOptions: { args: resolverArgs(apiTunnelOrigin) } } },
          // The car forms' specs that submit to the real API, each test with a client IP of its own (TEST-NET-2).
          { name: 'car-forms-up', testMatch: carForms, grep: /@up/, use: { launchOptions: { args: resolverArgs(apiTunnelOrigin) } } },
        ]
      : []),
  ],
});
