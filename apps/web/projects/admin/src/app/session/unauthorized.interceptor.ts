import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse, type HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AdminSession } from './admin-session';
import { loginUrl } from './next-path';

const ADMIN_API = '/api/admin/';
// The sign-in, the sign-out and the session check handle their own 401 (it is their answer, not a lost session).
const AUTH_API = '/api/admin/auth/';
const ON_LOGIN = /^\/login(?:[/?#]|$)/;

// An admin call that is answered 401 means the session is gone (it ended, or it timed out): the page forgets the admin and
// goes to the sign-in page, which brings the admin back to this page afterwards. The failure still reaches the caller.
export const adminUnauthorizedInterceptor: HttpInterceptorFn = (request, next) => {
  const router = inject(Router);
  const session = inject(AdminSession);
  const document = inject(DOCUMENT);
  return next(request).pipe(
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse && error.status === 401 && request.url.startsWith(ADMIN_API) && !request.url.startsWith(AUTH_API)) {
        session.clear();
        if (!ON_LOGIN.test(router.url)) {
          void router.navigateByUrl(loginUrl(router.url, document.location.origin));
        }
      }
      return throwError(() => error);
    }),
  );
};
