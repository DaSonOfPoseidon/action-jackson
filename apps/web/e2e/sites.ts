// What each public site must show, written out here on purpose (not imported from the shared library): the specs
// check the built pages against an independent statement of what they should say.
export interface SiteExpectation {
  readonly key: 'main' | 'lan' | 'car' | 'dev';
  // The host the browser opens through the edge (http://<host>), and the production host the page names.
  readonly host: string;
  readonly production: string;
  readonly h1: string;
  readonly title: string;
  // A sentence the home page's <main> must contain.
  readonly text: string;
  // Whether the home page sits in the page frame (skip link, header, footer). The main site's hub is a
  // whole screen without it; its not-found page has the frame.
  readonly framed: boolean;
}

export const SITES: readonly SiteExpectation[] = [
  {
    key: 'main',
    host: 'localhost',
    production: 'actionjacksoninstalls.com',
    h1: 'What are you looking for?',
    title: 'Home · Action Jackson',
    text: 'Developer portfolio',
    framed: false,
  },
  {
    key: 'lan',
    host: 'lan.localhost',
    production: 'lan.actionjacksoninstalls.com',
    h1: 'Upgrade Your Home Network.',
    title: 'Home · Action Jackson Installs',
    text: 'Smart networking and automation for builder-grade homes.',
    framed: true,
  },
  {
    key: 'car',
    host: 'car.localhost',
    production: 'car.actionjacksoninstalls.com',
    h1: 'Make the drive yours.',
    title: 'Home · Action Jackson Installs',
    text: 'Car audio, remote start, security and lighting for your vehicle.',
    framed: true,
  },
  {
    key: 'dev',
    host: 'dev.localhost',
    production: 'dev.actionjacksoninstalls.com',
    h1: 'Jackson Keithley',
    title: 'Home · Action Jackson Developer Portfolio',
    text: "mostly to take repetitive work off people's hands.",
    framed: true,
  },
];

export function edgeOrigin(): string {
  const origin = process.env['EDGE_ORIGIN'];
  if (!origin) {
    throw new Error('EDGE_ORIGIN is not set');
  }
  return origin.replace(/\/+$/, '');
}

// The second edge, with the real API behind it, when the run has one (scripts/web-e2e.sh and the CI web job set it).
export function apiEdgeOrigin(): string | undefined {
  return process.env['EDGE_API_ORIGIN']?.replace(/\/+$/, '') || undefined;
}

// The third edge, which holds a snapshot of the real API's data and has lost the API (scripts/web-e2e.sh and the CI web job start it,
// wait until it answers a read with X-Data-As-Of, then set this), when the run has it. e2e/offline-snapshot.spec.ts uses it.
export function snapshotEdgeOrigin(): string | undefined {
  return process.env['EDGE_SNAPSHOT_ORIGIN']?.replace(/\/+$/, '') || undefined;
}

// The fourth edge, which takes the consultations and bookings it is sent while its API is cut and sends them once it is restored
// (e2e/offline-queue.spec.ts), and the address of the control port of the forwarder between it and the API (POST /cut and POST /restore).
// Both are set together when the run has such an edge.
export function queueEdgeOrigin(): string | undefined {
  return process.env['EDGE_QUEUE_ORIGIN']?.replace(/\/+$/, '') || undefined;
}

export function queueControlOrigin(): string | undefined {
  return process.env['EDGE_QUEUE_CONTROL']?.replace(/\/+$/, '') || undefined;
}

// The tunnel listener of that second edge, which the admin specs use (only it passes the API the https that the admin's
// Secure cookies need), when the run has it.
export function apiEdgeTunnelOrigin(): string | undefined {
  return process.env['EDGE_API_TUNNEL_ORIGIN']?.replace(/\/+$/, '') || undefined;
}

// The URL a browser opens for a site: its Host name, port 80, which Chromium maps to the edge.
export const pageUrl = (host: string, path = '/'): string => `http://${host}${path}`;

// The telemetry beacon, POST /api/<site>/beacon of a public site (apps/web/projects/shared/src/lib/telemetry). It is the one
// API call a public page makes without a user's action, and it is sent when the page is hidden or left, or 10 seconds after
// a view, never to render the page. The specs that count a page's API calls leave it out and say so; lan-beacon.spec.ts
// is where it is checked.
export const isBeacon = (pathname: string): boolean => /^\/api\/(main|lan|car|dev)\/beacon$/.test(pathname);
