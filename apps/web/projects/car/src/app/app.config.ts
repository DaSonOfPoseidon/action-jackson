import { type ApplicationConfig } from '@angular/core';
import { provideRouter, withInMemoryScrolling } from '@angular/router';
import { provideSite } from '@aj/shared';
import { routes } from './app.routes';

export const appConfig: ApplicationConfig = {
  providers: [provideSite('car'), provideRouter(routes, withInMemoryScrolling({ anchorScrolling: 'enabled', scrollPositionRestoration: 'enabled' }))],
};
