import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideEffects } from '@ngrx/effects';
import { provideState, provideStore } from '@ngrx/store';
import { authInterceptor } from '../app/core/auth';
import { LiveEvent, LiveSeats } from '../app/core/live-seats';
import { Observable, Subject, finalize } from 'rxjs';
import { Proposal, Reservation, SeatMap } from '../app/core/models';
import { assistantEffects, assistantFeature } from '../app/store/assistant';
import { bookingEffects, bookingFeature } from '../app/store/booking';
import { eventsEffects, eventsFeature } from '../app/store/events';
import { queueEffects, queueFeature } from '../app/store/queue';
import { sessionEffects, sessionFeature } from '../app/store/session';

/** A live connection a test controls: it can "send" seat changes and see whether the app closed it. */
export class FakeLiveSeats {
  readonly connections: { eventId: string; token: string; open: boolean; send: Subject<LiveEvent> }[] = [];

  watch(eventId: string, token: string): Observable<LiveEvent> {
    const connection = { eventId, token, open: true, send: new Subject<LiveEvent>() };
    this.connections.push(connection);
    return connection.send.pipe(finalize(() => (connection.open = false)));
  }

  get last() {
    return this.connections[this.connections.length - 1];
  }
}

/** The real store and effects with a fake network, so a test can see exactly which calls the app makes. */
export function configureApp(): void {
  sessionStorage.clear();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(withInterceptors([authInterceptor])),
      provideHttpClientTesting(),
      provideRouter([{ path: '**', children: [] }]),
      provideStore(),
      provideState(sessionFeature),
      provideState(eventsFeature),
      provideState(bookingFeature),
      provideState(assistantFeature),
      provideState(queueFeature),
      provideEffects(sessionEffects, eventsEffects, bookingEffects, assistantEffects, queueEffects),
      { provide: LiveSeats, useClass: FakeLiveSeats },
    ],
  });
}

export const EVENT_ID = '22222222-0000-0000-0000-000000000001';

export const seatMap: SeatMap = {
  eventId: EVENT_ID,
  sections: [
    {
      section: 'VIP',
      priceMinorUnits: 800000,
      currency: 'INR',
      seats: [1, 2, 3, 4].map((number) => ({ seatId: `vip-a${number}`, row: 'A', number })),
    },
    {
      section: 'Floor',
      priceMinorUnits: 500000,
      currency: 'INR',
      seats: [1, 2].map((number) => ({ seatId: `floor-a${number}`, row: 'A', number })),
    },
  ],
};

export const proposal: Proposal = {
  proposalId: 'proposal-1',
  eventId: EVENT_ID,
  eventName: 'Midnight Static Live',
  seats: [
    { seatId: 'vip-a2', section: 'VIP', row: 'A', number: 2, priceMinorUnits: 800000 },
    { seatId: 'vip-a3', section: 'VIP', row: 'A', number: 3, priceMinorUnits: 800000 },
  ],
  totalMinorUnits: 1600000,
  currency: 'INR',
  expiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
};

export const reservation: Reservation = {
  id: 'reservation-1',
  eventId: EVENT_ID,
  status: 'Pending',
  expiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
  totalMinorUnits: 1600000,
  currency: 'INR',
  seatIds: ['vip-a2', 'vip-a3'],
};
