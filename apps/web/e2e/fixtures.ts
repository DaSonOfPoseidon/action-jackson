// Every spec of a page uses this `test`: it records what the browser reports while the page runs, so a spec can
// fail on a Content-Security-Policy violation or a console error, whatever else it checks.
import { test as base, expect, type Page } from '@playwright/test';
import { isBeacon } from './sites';

interface Watch {
  // Every securitypolicyviolation event (the meta policy and the edge's header both raise it), and every console
  // error or uncaught page error, as short strings.
  // The telemetry beacon is the one request a page makes that may fail without the page being at fault (the API-down edge answers it 503,
  // the API's limit 429): Chromium logs a console error "Failed to load resource" for that answer, which no script can suppress, so
  // that line alone, for a URL that is a beacon (`isBeacon`), is not a problem. Any other console error of a beacon, and every
  // other failed resource, still is.
  // `knownNotFound` are URLs that are meant to answer 404 (the not-found spec's own page): the browser logs a console
  // error for such a response, and that one is not a problem.
  problems(knownNotFound?: string[]): Promise<string[]>;
}

declare global {
  interface Window {
    __ajViolations?: string[];
  }
}

function isBeaconUrl(url: string): boolean {
  try {
    return isBeacon(new URL(url).pathname);
  } catch {
    return false;
  }
}

async function watch(page: Page): Promise<Watch> {
  const reported: { text: string; url?: string }[] = [];
  page.on('console', (message) => {
    if (message.type() === 'error') {
      if (message.text().startsWith('Failed to load resource') && isBeaconUrl(message.location().url)) {
        return;
      }
      reported.push({ text: `console: ${message.text()}`, url: message.location().url });
    }
  });
  page.on('pageerror', (error) => reported.push({ text: `pageerror: ${error.message}` }));
  await page.addInitScript(() => {
    window.__ajViolations = [];
    document.addEventListener('securitypolicyviolation', (event) => {
      window.__ajViolations?.push(`csp: ${event.violatedDirective} blocked ${event.blockedURI} (${event.sample})`);
    });
  });
  return {
    problems: async (knownNotFound = []) => [
      ...(await page.evaluate(() => window.__ajViolations ?? [])),
      ...reported.filter((entry) => !(entry.url && knownNotFound.includes(entry.url))).map((entry) => entry.text),
    ],
  };
}

export const test = base.extend<{ watched: Watch }>({
  watched: async ({ page }, use) => {
    await use(await watch(page));
  },
});

export { expect };
