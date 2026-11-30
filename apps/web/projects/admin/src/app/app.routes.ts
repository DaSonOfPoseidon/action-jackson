import { type Routes } from '@angular/router';
import { NotFound } from '@aj/shared';
import { signedInGuard, signedOutGuard } from './session/guards';
import { Home } from './pages/home';

const SUFFIX = 'Action Jackson Admin';

// The admin is client-rendered, and every page but the sign-in page needs a session. An unknown path is no exception: a
// visitor with no session is sent to sign in first, so the admin's paths are not told to anyone who is not signed in.
// The sign-in page is loaded when opened: it brings Angular's forms package, which the home page does not need.
export const routes: Routes = [
  {
    path: 'login',
    canActivate: [signedOutGuard],
    loadComponent: () => import('./pages/login').then((m) => m.Login),
    title: `Sign in · ${SUFFIX}`,
  },
  {
    path: '',
    canActivate: [signedInGuard],
    children: [
      { path: '', component: Home, title: `Home · ${SUFFIX}` },
      { path: '**', component: NotFound, title: `Page not found · ${SUFFIX}` },
    ],
  },
];
