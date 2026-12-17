import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { Actions, createEffect, ofType } from '@ngrx/effects';
import { Store, createActionGroup, createFeature, createReducer, emptyProps, on, props } from '@ngrx/store';
import { catchError, concatMap, exhaustMap, forkJoin, map, of, switchMap, takeUntil, takeWhile, tap, timer, withLatestFrom } from 'rxjs';
import { Api, errorText, needsWaitingRoom } from '../core/api';
import { Payment, Reservation, isFinished } from '../core/models';
import { EventsActions } from './events';
import { QueueActions, queueFeature } from './queue';

export const BookingActions = createActionGroup({
  source: 'Booking',
  events: {
    'Toggle Seat': props<{ seatId: string }>(),
    'Clear Selection': emptyProps(),
    Hold: props<{ eventId: string }>(),
    'Hold Succeeded': props<{ reservation: Reservation }>(),
    'Hold Failed': props<{ eventId: string; error: string }>(),
    Track: props<{ reservationId: string }>(),
    'Stop Tracking': emptyProps(),
    Polled: props<{ reservation: Reservation; payment: Payment | null }>(),
    'Track Failed': props<{ error: string }>(),
    Cancel: props<{ reservationId: string }>(),
    'Cancel Failed': props<{ error: string }>(),
  },
});

/** The most seats one booking can hold. Booking enforces the same limit. */
export const MAX_SEATS = 6;

export interface BookingState {
  selected: string[];
  holding: boolean;
  reservation: Reservation | null;
  payment: Payment | null;
  error: string | null;
}

export const initialBooking: BookingState = {
  selected: [],
  holding: false,
  reservation: null,
  payment: null,
  error: null,
};

export const bookingFeature = createFeature({
  name: 'booking',
  reducer: createReducer(
    initialBooking,
    on(BookingActions.toggleSeat, (s, { seatId }): BookingState => {
      if (s.selected.includes(seatId)) {
        return { ...s, selected: s.selected.filter((id) => id !== seatId), error: null };
      }
      return s.selected.length >= MAX_SEATS
        ? { ...s, error: `You can choose at most ${MAX_SEATS} seats.` }
        : { ...s, selected: [...s.selected, seatId], error: null };
    }),
    // Somebody else took a seat I had picked. (While my own hold is in flight the news is about my own seats.)
    on(EventsActions.seatsChanged, (s, { seatIds, state }): BookingState => {
      if (s.holding || state === 'released') return s;
      const lost = s.selected.filter((id) => seatIds.includes(id));
      return lost.length === 0
        ? s
        : {
            ...s,
            selected: s.selected.filter((id) => !lost.includes(id)),
            error: `${lost.length === 1 ? 'A seat you picked was' : 'Some seats you picked were'} just taken by someone else.`,
          };
    }),
    on(BookingActions.clearSelection, (s): BookingState => ({ ...s, selected: [], error: null })),
    on(BookingActions.hold, (s): BookingState => ({ ...s, holding: true, error: null })),
    on(
      BookingActions.holdSucceeded,
      (s, { reservation }): BookingState => ({ ...s, holding: false, selected: [], reservation, payment: null }),
    ),
    on(BookingActions.holdFailed, (s, { error }): BookingState => ({ ...s, holding: false, error })),
    on(BookingActions.track, (s, { reservationId }): BookingState =>
      s.reservation?.id === reservationId ? s : { ...s, reservation: null, payment: null, error: null },
    ),
    on(
      BookingActions.polled,
      (s, { reservation, payment }): BookingState => ({ ...s, reservation, payment, error: null }),
    ),
    on(BookingActions.trackFailed, BookingActions.cancelFailed, (s, { error }): BookingState => ({ ...s, error })),
  ),
});

/** Sends the hold. One in flight at a time, so a double click cannot book twice. */
export const hold$ = createEffect(
  (actions$ = inject(Actions), store = inject(Store), api = inject(Api)) =>
    actions$.pipe(
      ofType(BookingActions.hold),
      withLatestFrom(store.select(bookingFeature.selectSelected), store.select(queueFeature.selectPasses)),
      exhaustMap(([{ eventId }, seatIds, passes]) =>
        api.hold(eventId, seatIds, crypto.randomUUID(), passes[eventId] ?? null).pipe(
          map((reservation) => BookingActions.holdSucceeded({ reservation })),
          catchError((error) =>
            // The seats stay selected: after the queue, the customer comes back and presses Hold again.
            needsWaitingRoom(error)
              ? of(BookingActions.holdFailed({ eventId, error: 'This sale has a waiting room.' }), QueueActions.required({ eventId }))
              : of(BookingActions.holdFailed({ eventId, error: errorText(error) })),
          ),
        ),
      ),
    ),
  { functional: true },
);

/** A failed hold usually means somebody else got there first, so show the seats as they are now. */
export const refreshAfterFailedHold$ = createEffect(
  (actions$ = inject(Actions)) =>
    actions$.pipe(
      ofType(BookingActions.holdFailed),
      map(({ eventId }) => EventsActions.loadSeatMap({ eventId })),
    ),
  { functional: true },
);

export const openCheckout$ = createEffect(
  (actions$ = inject(Actions), router = inject(Router)) =>
    actions$.pipe(
      ofType(BookingActions.holdSucceeded),
      tap(({ reservation }) => router.navigate(['/checkout', reservation.id])),
    ),
  { functional: true, dispatch: false },
);

/**
 * Follows a reservation until it ends. The server pays and issues tickets in the background, so the page asks
 * every 1.5 seconds and stops once the reservation is no longer Pending.
 */
export const track$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api)) =>
    actions$.pipe(
      ofType(BookingActions.track),
      switchMap(({ reservationId }) =>
        timer(0, 1500).pipe(
          switchMap(() =>
            forkJoin({
              reservation: api.reservation(reservationId),
              payment: api.payment(reservationId).pipe(catchError(() => of(null))), // none exists yet at first
            }),
          ),
          map(({ reservation, payment }) => BookingActions.polled({ reservation, payment })),
          takeWhile((action) => !isFinished(action.reservation.status), true),
          takeUntil(actions$.pipe(ofType(BookingActions.stopTracking))),
          catchError((error) => of(BookingActions.trackFailed({ error: errorText(error) }))),
        ),
      ),
    ),
  { functional: true },
);

export const cancel$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api)) =>
    actions$.pipe(
      ofType(BookingActions.cancel),
      concatMap(({ reservationId }) =>
        api.cancel(reservationId).pipe(
          map(() => BookingActions.track({ reservationId })),
          catchError((error) => of(BookingActions.cancelFailed({ error: errorText(error) }))),
        ),
      ),
    ),
  { functional: true },
);

export const bookingEffects = { hold$, refreshAfterFailedHold$, openCheckout$, track$, cancel$ };
