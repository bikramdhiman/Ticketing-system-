import { inject } from '@angular/core';
import { HttpInterceptorFn } from '@angular/common/http';
import { CanActivateFn, Router } from '@angular/router';
import { Store } from '@ngrx/store';
import { sessionFeature } from '../store/session';

/** Adds the customer's token to calls to our own API. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const token = inject(Store).selectSignal(sessionFeature.selectToken)();
  return next(
    token && request.url.startsWith('/api/')
      ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } })
      : request,
  );
};

/** Pages that need a customer send everybody else to the sign-in page and bring them back afterwards. */
export const signedIn: CanActivateFn = (_route, state) => {
  const store = inject(Store);
  return store.selectSignal(sessionFeature.selectToken)()
    ? true
    : inject(Router).createUrlTree(['/signin'], { queryParams: { returnUrl: state.url } });
};
