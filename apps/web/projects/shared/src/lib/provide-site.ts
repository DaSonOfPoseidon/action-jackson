import { type HttpFeature, type HttpFeatureKind, provideHttpClient, withFetch, withXhr } from '@angular/common/http';
import { type EnvironmentProviders, makeEnvironmentProviders, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideClientHydration, withEventReplay } from '@angular/platform-browser';
import { provideSeo } from './seo/seo';
import { SITE_KEY } from './sites/site-key';
import type { SiteKey } from './sites/site-registry';
import { provideTelemetry } from './telemetry/telemetry';
import { provideTheme } from './theme/theme';

// What every app's app.config needs from the shared library, in one call: the app's own key, the site's theme tokens,
// an HttpClient (for the API client), and global error listeners. The public apps' HttpClient is fetch-based; the admin's is
// XMLHttpRequest-based, because the fetch backend cannot report an upload's progress and refuses a request that asks for it
// (the admin's attachments panel shows it). Change detection is zoneless (Angular
// 22's default: no zone.js is installed).
//
// A public app is prerendered, so it also gets hydration (with event replay: a click before hydration is replayed
// afterwards; incremental hydration is on by default in Angular 22) and the per-route SEO tags. The admin app is
// client-rendered, so it gets neither: it sets its own title and is marked noindex in its index.html. A public app also
// gets the telemetry beacon (page views, web vitals and errors; telemetry/beacon.ts), and the admin sends nothing.
//
// `httpFeatures` are more features for the one HttpClient (an app's interceptors): provideHttpClient is called once, here.
export function provideSite(key: SiteKey, ...httpFeatures: HttpFeature<HttpFeatureKind>[]): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: SITE_KEY, useValue: key },
    provideBrowserGlobalErrorListeners(),
    provideHttpClient(key === 'admin' ? withXhr() : withFetch(), ...httpFeatures),
    provideTheme(),
    ...(key === 'admin' ? [] : [provideClientHydration(withEventReplay()), provideSeo(), provideTelemetry()]),
  ]);
}
