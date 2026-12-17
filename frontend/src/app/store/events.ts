import { inject } from '@angular/core';
import { Actions, createEffect, ofType } from '@ngrx/effects';
import { createActionGroup, createFeature, createReducer, emptyProps, on, props } from '@ngrx/store';
import { catchError, forkJoin, map, mergeMap, of, switchMap } from 'rxjs';
import { Api, errorText } from '../core/api';
import { EventSummary, SeatMap } from '../core/models';

export const EventsActions = createActionGroup({
  source: 'Events',
  events: {
    'Load Events': emptyProps(),
    'Load Events Succeeded': props<{ events: EventSummary[] }>(),
    'Load Events Failed': props<{ error: string }>(),
    'Load Seat Map': props<{ eventId: string }>(),
    'Load Seat Map Succeeded': props<{ map: SeatMap; unavailable: string[] }>(),
    'Load Seat Map Failed': props<{ eventId: string; error: string }>(),
  },
});

export interface EventsState {
  list: EventSummary[];
  listStatus: 'idle' | 'loading' | 'failed';
  /** Seat maps by event id, kept so the chat card and the event page share one copy. */
  maps: Record<string, SeatMap>;
  /** Seats that are sold or held right now, by event id. */
  unavailable: Record<string, string[]>;
  mapStatus: 'idle' | 'loading' | 'failed';
  error: string | null;
}

export const initialEvents: EventsState = {
  list: [],
  listStatus: 'idle',
  maps: {},
  unavailable: {},
  mapStatus: 'idle',
  error: null,
};

export const eventsFeature = createFeature({
  name: 'events',
  reducer: createReducer(
    initialEvents,
    on(EventsActions.loadEvents, (s): EventsState => ({ ...s, listStatus: 'loading', error: null })),
    on(
      EventsActions.loadEventsSucceeded,
      (s, { events }): EventsState => ({ ...s, list: events, listStatus: 'idle' }),
    ),
    on(EventsActions.loadEventsFailed, (s, { error }): EventsState => ({ ...s, listStatus: 'failed', error })),
    on(EventsActions.loadSeatMap, (s): EventsState => ({ ...s, mapStatus: 'loading', error: null })),
    on(
      EventsActions.loadSeatMapSucceeded,
      (s, { map, unavailable }): EventsState => ({
        ...s,
        mapStatus: 'idle',
        maps: { ...s.maps, [map.eventId]: map },
        unavailable: { ...s.unavailable, [map.eventId]: unavailable },
      }),
    ),
    on(EventsActions.loadSeatMapFailed, (s, { error }): EventsState => ({ ...s, mapStatus: 'failed', error })),
  ),
});

export const loadEvents$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api)) =>
    actions$.pipe(
      ofType(EventsActions.loadEvents),
      switchMap(() =>
        api.events().pipe(
          map((events) => EventsActions.loadEventsSucceeded({ events })),
          catchError((error) => of(EventsActions.loadEventsFailed({ error: errorText(error) }))),
        ),
      ),
    ),
  { functional: true },
);

export const loadSeatMap$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api)) =>
    actions$.pipe(
      ofType(EventsActions.loadSeatMap),
      // Different events load side by side; asking again for the same event just refreshes it.
      mergeMap(({ eventId }) =>
        forkJoin({ map: api.seatMap(eventId), unavailable: api.unavailableSeats(eventId) }).pipe(
          map(({ map, unavailable }) => EventsActions.loadSeatMapSucceeded({ map, unavailable })),
          catchError((error) => of(EventsActions.loadSeatMapFailed({ eventId, error: errorText(error) }))),
        ),
      ),
    ),
  { functional: true },
);

export const eventsEffects = { loadEvents$, loadSeatMap$ };
