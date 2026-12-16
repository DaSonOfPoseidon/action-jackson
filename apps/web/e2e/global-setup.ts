// Waits until the edge answers the way a client reaches it, before any spec runs: its own /healthz, and then a real
// page of every site. /healthz alone is not enough (docs/pitfalls.md, "A readiness probe that passes before the real
// service is up"): it is the edge's own answer, so it says nothing about the files being served.
//
// When a second edge with the real API behind it is given (EDGE_API_ORIGIN), the same is asked of it, and then one real
// request goes through it to the API: the price list, which the API reads from its database. A 200 means the proxy, the API
// and the migrated, seeded database all answer, which neither edge's /healthz says.
import { request } from 'node:http';
import { SITES, apiEdgeOrigin, apiEdgeTunnelOrigin, edgeOrigin, queueControlOrigin, queueEdgeOrigin, snapshotEdgeOrigin } from './sites';

const DEADLINE_MS = 60_000;

// A GET with a chosen Host header. fetch cannot set Host (it sends the URL's), and an edge that gets the wrong Host
// falls back to the main site, which would make every probe look fine.
function get(origin: string, path: string, host: string): Promise<{ status: number; body: string }> {
  return new Promise((resolve, reject) => {
    const req = request(origin + path, { headers: { Host: host }, timeout: 3_000 }, (response) => {
      const chunks: Buffer[] = [];
      response.on('data', (chunk: Buffer) => chunks.push(chunk));
      response.on('end', () => resolve({ status: response.statusCode ?? 0, body: Buffer.concat(chunks).toString('utf8') }));
    });
    req.on('timeout', () => req.destroy(new Error('timeout')));
    req.on('error', reject);
    req.end();
  });
}

function head(origin: string, path: string, host: string): Promise<{ status: number; headers: Record<string, string | string[] | undefined> }> {
  return new Promise((resolve, reject) => {
    const req = request(origin + path, { headers: { Host: host }, timeout: 3_000 }, (response) => {
      response.resume();
      response.on('end', () => resolve({ status: response.statusCode ?? 0, headers: response.headers }));
    });
    req.on('timeout', () => req.destroy(new Error('timeout')));
    req.on('error', reject);
    req.end();
  });
}

async function answers(origin: string, path: string, host: string, expected: RegExp): Promise<boolean> {
  try {
    const { status, body } = await get(origin, path, host);
    return status === 200 && expected.test(body);
  } catch {
    return false;
  }
}

async function waitFor(origin: string, probes: [string, string, RegExp][]): Promise<void> {
  const started = Date.now();
  for (const [path, host, expected] of probes) {
    while (!(await answers(origin, path, host, expected))) {
      if (Date.now() - started > DEADLINE_MS) {
        throw new Error(`the edge at ${origin} did not serve ${path} for Host ${host} within ${DEADLINE_MS / 1000}s`);
      }
      await new Promise((resolve) => setTimeout(resolve, 500));
    }
  }
}

// The lan price list through the edge that holds a snapshot: a 200 with X-Data-As-Of. (One read of its catalog-read budget.)
async function waitForSnapshotAnswer(origin: string): Promise<void> {
  const started = Date.now();
  for (;;) {
    try {
      const { status, headers } = await head(origin, '/api/lan/quotes/pricing', 'lan.localhost');
      if (status === 200 && headers['x-data-as-of']) {
        return;
      }
    } catch {
      // Not yet.
    }
    if (Date.now() - started > DEADLINE_MS) {
      throw new Error(`the edge at ${origin} did not answer /api/lan/quotes/pricing from its snapshot (X-Data-As-Of) within ${DEADLINE_MS / 1000}s`);
    }
    await new Promise((resolve) => setTimeout(resolve, 1_000));
  }
}

export default async function globalSetup(): Promise<void> {
  const probes: [string, string, RegExp][] = [['/healthz', 'localhost', /"status":"ok"/]];
  for (const site of SITES) {
    // A component's styles put an attribute on its h1 (<h1 _ngcontent-...>), so the tag is matched with any attributes.
    // The h1 is text, not a pattern: "?" and the like are escaped. A tag may sit between its words (the dev site's name is two
    // lines, the second in a <span>), so the words are joined by white space or tags.
    const h1 = site.h1
      .split(' ')
      .map((word) => word.replace(/&/g, '&amp;').replace(/[.*+?^${}()|[\]\\]/g, '\\$&'))
      .join('(?:\\s|<[^>]*>)+');
    probes.push(['/', site.host, new RegExp(`<h1[^>]*>${h1}(?:<[^>]*>)*</h1>`)]);
  }
  probes.push(['/', 'admin.localhost', /<aj-root>/]);

  await waitFor(edgeOrigin(), probes);

  const api = apiEdgeOrigin();
  if (api) {
    // The price list is JSON with the list of items: any body will do, the status is the proof.
    await waitFor(api, [...probes, ['/api/lan/quotes/pricing', 'lan.localhost', /./]]);
  }

  // The edge that holds a snapshot and has lost its API: it serves the pages, and a read must come from the snapshot (X-Data-As-Of),
  // which proves the whole chain (the edge took a snapshot, the API is cut, its breaker is Down) before any spec relies on it.
  const snapshot = snapshotEdgeOrigin();
  if (snapshot) {
    await waitFor(snapshot, probes);
    await waitForSnapshotAnswer(snapshot);
  }

  // The edge that queues what it is sent while its API is cut: it serves the pages, and its forwarder is up (the spec cuts it itself). A
  // real request through it must reach the API (the price list: the edge is Up, so it is the API's answer and not the snapshot's).
  const queue = queueEdgeOrigin();
  if (queue) {
    await waitFor(queue, [...probes, ['/api/lan/quotes/pricing', 'lan.localhost', /./]]);
    const control = queueControlOrigin();
    if (!control) {
      throw new Error('EDGE_QUEUE_ORIGIN is set but EDGE_QUEUE_CONTROL is not: the queue spec cuts and restores the API through it');
    }
    const state = await get(control, '/state', 'localhost');
    if (state.body !== 'up') {
      throw new Error(`the queue edge's forwarder says ${JSON.stringify(state.body)}, not "up"`);
    }
  }

  // The same edge's tunnel listener, which the admin specs use: it serves the admin app, and passes the API through.
  const tunnel = apiEdgeTunnelOrigin();
  if (tunnel) {
    await waitFor(tunnel, [
      ['/healthz', 'localhost', /"status":"ok"/],
      ['/', 'admin.localhost', /<aj-root>/],
      ['/api/lan/quotes/pricing', 'lan.localhost', /./],
    ]);
  }
}
