import { Injectable } from '@angular/core';
import { HubConnection, HubConnectionBuilder, HubConnectionState } from '@microsoft/signalr';
import { Observable } from 'rxjs';

export type LiveStatus = 'off' | 'connecting' | 'live' | 'reconnecting';
export type SeatState = 'held' | 'released' | 'sold';

export type LiveEvent =
  | { kind: 'status'; status: LiveStatus }
  | { kind: 'seats'; eventId: string; seatIds: string[]; state: SeatState }
  /** The connection came back after a gap. Messages sent meanwhile were missed, so reload the seats. */
  | { kind: 'resync' };

/**
 * A live connection that tells the app when seats of one event change. Subscribing opens it and unsubscribing
 * closes it. Behind an interface-like class so tests can swap in a fake that needs no network.
 */
@Injectable({ providedIn: 'root' })
export class LiveSeats {
  watch(eventId: string, token: string): Observable<LiveEvent> {
    return new Observable<LiveEvent>((subscriber) => {
      const connection: HubConnection = new HubConnectionBuilder()
        .withUrl('/api/hubs/seats', { accessTokenFactory: () => token })
        .withAutomaticReconnect([0, 1000, 3000, 5000, 10000, 20000])
        .build();

      connection.on('seatsChanged', (change: { eventId: string; seatIds: string[]; state: SeatState }) =>
        subscriber.next({ kind: 'seats', ...change }),
      );
      connection.onreconnecting(() => subscriber.next({ kind: 'status', status: 'reconnecting' }));
      connection.onreconnected(async () => {
        // A new connection has forgotten which event it was watching.
        await connection.invoke('Watch', eventId);
        subscriber.next({ kind: 'status', status: 'live' });
        subscriber.next({ kind: 'resync' });
      });
      connection.onclose(() => subscriber.next({ kind: 'status', status: 'off' }));

      subscriber.next({ kind: 'status', status: 'connecting' });
      connection
        .start()
        .then(() => connection.invoke('Watch', eventId))
        .then(() => subscriber.next({ kind: 'status', status: 'live' }))
        .catch(() => subscriber.next({ kind: 'status', status: 'off' }));

      return () => {
        if (connection.state !== HubConnectionState.Disconnected) {
          void connection.stop();
        }
      };
    });
  }
}
