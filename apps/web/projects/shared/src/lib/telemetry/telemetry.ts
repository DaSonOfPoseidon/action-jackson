import { type EnvironmentProviders, ErrorHandler, Injectable, Injector, inject, makeEnvironmentProviders, provideEnvironmentInitializer } from '@angular/core';
import { Beacon } from './beacon';

// Angular's own handler (it logs to the console), plus the beacon's report of the error. The report is best effort and
// can never make the handler throw or call itself: an error inside the beacon is swallowed there.
@Injectable()
export class BeaconErrorHandler extends ErrorHandler {
  // Looked up when an error happens, not injected here: the router asks for the error handler while it is built, and the
  // beacon asks for the router, so injecting it here would be a circular dependency.
  private readonly injector = inject(Injector);
  private reporting = false;

  override handleError(error: unknown): void {
    super.handleError(error);
    if (this.reporting) {
      return;
    }
    this.reporting = true;
    try {
      this.injector.get(Beacon).reportError(error);
    } catch {
      // Telemetry never throws into the page.
    } finally {
      this.reporting = false;
    }
  }
}

// The public sites' beacon: page views, web vitals and errors to /api/<site>/beacon (see beacon.ts). The admin app does not get it.
export function provideTelemetry(): EnvironmentProviders {
  return makeEnvironmentProviders([
    { provide: ErrorHandler, useClass: BeaconErrorHandler },
    provideEnvironmentInitializer(() => inject(Beacon).start()),
  ]);
}
