import { type ApplicationConfig } from '@angular/core';
import { provideRouter, withComponentInputBinding, withInMemoryScrolling } from '@angular/router';
import { provideSite } from '@aj/shared';
import { routes } from './app.routes';

// withComponentInputBinding: a project's page gets its slug as an input. scrollPositionRestoration: a new page starts at the top.
export const appConfig: ApplicationConfig = {
  providers: [
    provideSite('dev'),
    provideRouter(routes, withComponentInputBinding(), withInMemoryScrolling({ scrollPositionRestoration: 'enabled' })),
  ],
};
