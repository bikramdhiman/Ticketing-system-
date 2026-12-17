import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { Actions, createEffect, ofType } from '@ngrx/effects';
import { createActionGroup, createFeature, createReducer, emptyProps, on, props } from '@ngrx/store';
import { catchError, exhaustMap, map, of, tap } from 'rxjs';
import { Api, errorText } from '../core/api';

export const SessionActions = createActionGroup({
  source: 'Session',
  events: {
    'Sign In': props<{ customerId: string }>(),
    'Sign In Succeeded': props<{ customerId: string; token: string }>(),
    'Sign In Failed': props<{ error: string }>(),
    'Sign Out': emptyProps(),
  },
});

export interface SessionState {
  customerId: string | null;
  token: string | null;
  busy: boolean;
  error: string | null;
}

const STORAGE_KEY = 'ticketing.session';

/** A tab keeps its sign-in across reloads, but a new tab starts signed out. */
function restore(): Pick<SessionState, 'customerId' | 'token'> {
  try {
    const saved = JSON.parse(sessionStorage.getItem(STORAGE_KEY) ?? 'null');
    if (saved?.customerId && saved?.token) {
      return saved;
    }
  } catch {
    // unreadable storage: start signed out
  }
  return { customerId: null, token: null };
}

export const initialSession = (): SessionState => ({ ...restore(), busy: false, error: null });

export const sessionFeature = createFeature({
  name: 'session',
  reducer: createReducer(
    initialSession(),
    on(SessionActions.signIn, (state): SessionState => ({ ...state, busy: true, error: null })),
    on(
      SessionActions.signInSucceeded,
      (state, { customerId, token }): SessionState => ({ ...state, customerId, token, busy: false }),
    ),
    on(SessionActions.signInFailed, (state, { error }): SessionState => ({ ...state, busy: false, error })),
    on(SessionActions.signOut, (): SessionState => ({ customerId: null, token: null, busy: false, error: null })),
  ),
});

export const signIn$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api)) =>
    actions$.pipe(
      ofType(SessionActions.signIn),
      exhaustMap(({ customerId }) =>
        api.signIn(customerId).pipe(
          map((token) => SessionActions.signInSucceeded({ customerId, token })),
          catchError((error) => of(SessionActions.signInFailed({ error: errorText(error) }))),
        ),
      ),
    ),
  { functional: true },
);

export const afterSignIn$ = createEffect(
  (actions$ = inject(Actions), router = inject(Router)) =>
    actions$.pipe(
      ofType(SessionActions.signInSucceeded),
      tap(({ customerId, token }) => sessionStorage.setItem(STORAGE_KEY, JSON.stringify({ customerId, token }))),
      tap(() => router.navigateByUrl(router.parseUrl(router.url).queryParams['returnUrl'] ?? '/')),
    ),
  { functional: true, dispatch: false },
);

export const afterSignOut$ = createEffect(
  (actions$ = inject(Actions), router = inject(Router)) =>
    actions$.pipe(
      ofType(SessionActions.signOut),
      tap(() => sessionStorage.removeItem(STORAGE_KEY)),
      tap(() => router.navigateByUrl('/')),
    ),
  { functional: true, dispatch: false },
);

/** The effects to register. A short list of names, so only effects are registered. */
export const sessionEffects = { signIn$, afterSignIn$, afterSignOut$ };
