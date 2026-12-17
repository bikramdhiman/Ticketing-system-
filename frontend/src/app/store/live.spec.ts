import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Store } from '@ngrx/store';
import { LiveSeats } from '../core/live-seats';
import { EVENT_ID, FakeLiveSeats, configureApp, seatMap } from '../../testing/setup';
import { BookingActions, bookingFeature } from './booking';
import { EventsActions, eventsFeature } from './events';
import { SessionActions } from './session';

describe('live seat updates', () => {
  beforeEach(() => configureApp());

  const store = () => TestBed.inject(Store);
  const fake = () => TestBed.inject(LiveSeats) as unknown as FakeLiveSeats;
  const taken = () => store().selectSignal(eventsFeature.selectUnavailable)()[EVENT_ID];

  function start() {
    store().dispatch(SessionActions.signInSucceeded({ customerId: 'asha', token: 'T0KEN' }));
    store().dispatch(EventsActions.loadSeatMapSucceeded({ map: seatMap, unavailable: ['vip-a1'] }));
    store().dispatch(EventsActions.watch({ eventId: EVENT_ID }));
  }

  it('connects for the event with the customer\'s token', () => {
    start();

    expect(fake().connections).toHaveLength(1);
    expect(fake().last.eventId).toBe(EVENT_ID);
    expect(fake().last.token).toBe('T0KEN');
  });

  it('does not connect for somebody who is not signed in', () => {
    store().dispatch(EventsActions.watch({ eventId: EVENT_ID }));

    expect(fake().connections).toHaveLength(0);
  });

  it('greys out seats that are held or sold, and frees seats that are released', () => {
    start();

    fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a2'], state: 'held' });
    fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a3'], state: 'sold' });
    expect(taken()).toEqual(['vip-a1', 'vip-a2', 'vip-a3']);

    fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a2'], state: 'released' });
    expect(taken()).toEqual(['vip-a1', 'vip-a3']);
  });

  it('does not list a seat twice when the same news arrives twice', () => {
    start();

    fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a2'], state: 'held' });
    fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a2'], state: 'held' });

    expect(taken().filter((id) => id === 'vip-a2')).toHaveLength(1);
  });

  it('shows whether the screen is live', () => {
    start();
    const status = () => store().selectSignal(eventsFeature.selectLive)();

    fake().last.send.next({ kind: 'status', status: 'live' });
    expect(status()).toBe('live');
    fake().last.send.next({ kind: 'status', status: 'reconnecting' });
    expect(status()).toBe('reconnecting');
  });

  it('loads the seats again after a reconnect, because messages in the gap were missed', () => {
    start();
    const backend = TestBed.inject(HttpTestingController);

    fake().last.send.next({ kind: 'resync' });

    backend.expectOne(`/api/events/${EVENT_ID}/seats`);
    backend.expectOne(`/api/bookings/events/${EVENT_ID}/unavailable`);
  });

  it('closes the connection when the page is left', () => {
    start();
    expect(fake().last.open).toBe(true);

    store().dispatch(EventsActions.unwatch());

    expect(fake().last.open).toBe(false);
    expect(store().selectSignal(eventsFeature.selectLive)()).toBe('off');
  });

  it('replaces the old connection when another event is opened', () => {
    start();

    store().dispatch(EventsActions.watch({ eventId: 'another-event' }));

    expect(fake().connections[0].open).toBe(false);
    expect(fake().last.eventId).toBe('another-event');
  });

  describe('a seat the customer picked', () => {
    const pick = () => {
      start();
      store().dispatch(BookingActions.toggleSeat({ seatId: 'vip-a2' }));
      store().dispatch(BookingActions.toggleSeat({ seatId: 'vip-a3' }));
    };
    const selected = () => store().selectSignal(bookingFeature.selectSelected)();

    it('leaves the selection, with an explanation, when somebody else takes it', () => {
      pick();

      fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a2'], state: 'held' });

      expect(selected()).toEqual(['vip-a3']);
      expect(store().selectSignal(bookingFeature.selectError)()).toContain('taken by someone else');
    });

    it('stays selected when only a different seat changes, or a seat is released', () => {
      pick();

      fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a4'], state: 'held' });
      fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a2'], state: 'released' });

      expect(selected()).toEqual(['vip-a2', 'vip-a3']);
    });

    it('is not treated as lost when the news is about the customer\'s own hold', () => {
      pick();
      store().dispatch(BookingActions.hold({ eventId: EVENT_ID }));

      fake().last.send.next({ kind: 'seats', eventId: EVENT_ID, seatIds: ['vip-a2', 'vip-a3'], state: 'held' });

      expect(store().selectSignal(bookingFeature.selectError)()).toBeNull();
    });
  });
});
