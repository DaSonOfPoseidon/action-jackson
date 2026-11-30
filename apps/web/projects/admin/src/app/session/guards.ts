import { DOCUMENT } from '@angular/common';
import { inject } from '@angular/core';
import { type CanActivateFn, Router } from '@angular/router';
import { AdminSession } from './admin-session';
import { loginUrl } from './next-path';

// The admin's pages need a session. A session the page already knows is not asked about again on every navigation: if it
// has ended, the next admin call answers 401, and the interceptor sends the admin to the sign-in page. With no answer at all
// (the API is down) the page opens anyway and says it cannot tell, rather than send the admin round in a loop.
export const signedInGuard: CanActivateFn = async (_route, state) => {
  const session = inject(AdminSession);
  const router = inject(Router);
  const origin = inject(DOCUMENT).location.origin;
  if (session.user()) {
    return true;
  }
  return (await session.check()) === 'signed-out' ? router.parseUrl(loginUrl(state.url, origin)) : true;
};

// The sign-in page is for someone who is not signed in: an admin who opens it goes to the home page.
export const signedOutGuard: CanActivateFn = async () => {
  const session = inject(AdminSession);
  const router = inject(Router);
  if (session.user() || (await session.check()) === 'signed-in') {
    return router.parseUrl('/');
  }
  return true;
};
