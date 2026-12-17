import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { Actions, createEffect, ofType } from '@ngrx/effects';
import { createActionGroup, createFeature, createReducer, emptyProps, on, props } from '@ngrx/store';
import { catchError, filter, map, of, switchMap, takeUntil, takeWhile, tap, timer, concat } from 'rxjs';
import { Api, errorText } from '../core/api';
import { QueueStatus } from '../core/models';
import { SessionActions } from './session';

export const QueueActions = createActionGroup({
  source: 'Queue',
  events: {
    /** Booking said this event has a waiting room. */
    Required: props<{ eventId: string }>(),
    Enter: props<{ eventId: string }>(),
    Leave: props<{ eventId: string }>(),
    /** The page closed. The place in line is kept; only the polling stops. */
    Stop: emptyProps(),
    'Status Received': props<{ eventId: string; status: QueueStatus }>(),
    Failed: props<{ error: string }>(),
    Reset: emptyProps(),
  },
});

export interface QueueState {
  /** The event whose line the customer is in, and where they stand. */
  eventId: string | null;
  status: QueueStatus | null;
  /** Passes by event. A pass is for one event, so one cannot be used on another. */
  passes: Record<string, string>;
  error: string | null;
}

export const initialQueue: QueueState = { eventId: null, status: null, passes: {}, error: null };

export const queueFeature = createFeature({
  name: 'queue',
  reducer: createReducer(
    initialQueue,
    on(QueueActions.enter, (s, { eventId }): QueueState => ({ ...s, eventId, status: null, error: null })),
    on(QueueActions.statusReceived, (s, { eventId, status }): QueueState => ({
      ...s,
      status,
      error: null,
      passes: status.pass ? { ...s.passes, [eventId]: status.pass } : s.passes,
    })),
    on(QueueActions.failed, (s, { error }): QueueState => ({ ...s, error })),
    // Booking refused a pass (it ran out, or was never there): forget it, so the queue page asks for a fresh one.
    on(QueueActions.required, (s, { eventId }): QueueState => {
      const { [eventId]: _dropped, ...rest } = s.passes;
      return { ...s, passes: rest };
    }),
    on(QueueActions.leave, (s): QueueState => ({ ...s, eventId: null, status: null })),
    // A different customer must never use the last one's place or pass.
    on(QueueActions.reset, SessionActions.signOut, (): QueueState => initialQueue),
  ),
});

/** Booking turned the customer away, so send them to the line for that event. */
export const goToQueue$ = createEffect(
  (actions$ = inject(Actions), router = inject(Router)) =>
    actions$.pipe(
      ofType(QueueActions.required),
      tap(({ eventId }) => router.navigate(['/queue', eventId])),
    ),
  { functional: true, dispatch: false },
);

/**
 * Takes a place in line, then asks where it stands every 2 seconds. Joining twice is harmless: the server keeps
 * the first place. Stops once admitted, and leaves the line when the customer leaves the page.
 */
export const poll$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api)) =>
    actions$.pipe(
      ofType(QueueActions.enter),
      switchMap(({ eventId }) =>
        concat(api.joinQueue(eventId), timer(2000, 2000).pipe(switchMap(() => api.queueStatus(eventId)))).pipe(
          map((status) => QueueActions.statusReceived({ eventId, status })),
          takeWhile((action) => action.status.state === 'waiting' || action.status.state === 'not-queued', true),
          takeUntil(actions$.pipe(ofType(QueueActions.leave, QueueActions.stop, SessionActions.signOut))),
          catchError((error) => of(QueueActions.failed({ error: errorText(error) }))),
        ),
      ),
    ),
  { functional: true },
);

/** Whoever gives up their place stops holding up the people behind them. */
export const leave$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api)) =>
    actions$.pipe(
      ofType(QueueActions.leave),
      switchMap(({ eventId }) => api.leaveQueue(eventId).pipe(catchError(() => of(null)))),
    ),
  { functional: true, dispatch: false },
);

/** In: back to the seats, which now carry the pass. */
export const proceed$ = createEffect(
  (actions$ = inject(Actions), router = inject(Router)) =>
    actions$.pipe(
      ofType(QueueActions.statusReceived),
      filter(({ status }) => status.state === 'admitted' || status.state === 'open'),
      tap(({ eventId }) => router.navigate(['/events', eventId])),
    ),
  { functional: true, dispatch: false },
);

export const queueEffects = { goToQueue$, poll$, leave$, proceed$ };
