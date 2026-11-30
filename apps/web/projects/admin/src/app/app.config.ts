import { withInterceptors } from '@angular/common/http';
import { type ApplicationConfig } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { routes } from './app.routes';
import { adminUnauthorizedInterceptor } from './session/unauthorized.interceptor';

// Angular's HttpClient sends the XSRF-TOKEN cookie back as X-XSRF-TOKEN on every same-origin call but a GET, which is the
// API's antiforgery check (invariant 3); nothing here switches it off or sends the token by hand.
export const appConfig: ApplicationConfig = {
  providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideRouter(routes)],
};
