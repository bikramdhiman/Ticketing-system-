import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Store } from '@ngrx/store';
import { EVENT_ID, configureApp, proposal, reservation, seatMap } from '../../testing/setup';
import { AssistantActions, assistantFeature, latestProposalFor } from './assistant';
import { BookingActions, MAX_SEATS, bookingFeature } from './booking';
import { EventsActions, eventsFeature } from './events';
import { SessionActions, sessionFeature } from './session';

describe('booking store', () => {
  beforeEach(() => configureApp());
  const store = () => TestBed.inject(Store);
  const state = () => store().selectSignal(bookingFeature.selectBookingState)();

  it('selects a seat and unselects it on a second click', () => {
    store().dispatch(BookingActions.toggleSeat({ seatId: 'a' }));
    expect(state().selected).toEqual(['a']);
    store().dispatch(BookingActions.toggleSeat({ seatId: 'a' }));
    expect(state().selected).toEqual([]);
  });

  it('refuses a seventh seat and says why', () => {
    for (let i = 0; i < MAX_SEATS + 1; i++) {
      store().dispatch(BookingActions.toggleSeat({ seatId: `s${i}` }));
    }
    expect(state().selected.length).toBe(MAX_SEATS);
    expect(state().error).toContain(`${MAX_SEATS}`);
  });

  it('clears the selection once the seats are held', () => {
    store().dispatch(BookingActions.toggleSeat({ seatId: 'a' }));
    store().dispatch(BookingActions.holdSucceeded({ reservation }));
    expect(state().selected).toEqual([]);
    expect(state().reservation?.id).toBe(reservation.id);
  });

  it('forgets a different reservation when asked to follow a new one', () => {
    store().dispatch(BookingActions.holdSucceeded({ reservation }));
    store().dispatch(BookingActions.track({ reservationId: 'someone-else' }));
    expect(state().reservation).toBeNull();
  });
});

describe('booking effects', () => {
  beforeEach(() => configureApp());

  it('holds the chosen seats with an Idempotency-Key and only once, however often the button is pressed', () => {
    const store = TestBed.inject(Store);
    const backend = TestBed.inject(HttpTestingController);
    store.dispatch(BookingActions.toggleSeat({ seatId: 'vip-a1' }));
    store.dispatch(BookingActions.toggleSeat({ seatId: 'vip-a2' }));

    store.dispatch(BookingActions.hold({ eventId: EVENT_ID }));
    store.dispatch(BookingActions.hold({ eventId: EVENT_ID }));
    store.dispatch(BookingActions.hold({ eventId: EVENT_ID }));

    const request = backend.expectOne('/api/bookings');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ eventId: EVENT_ID, seatIds: ['vip-a1', 'vip-a2'] });
    expect(request.request.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
    request.flush(reservation);
    expect(store.selectSignal(bookingFeature.selectReservation)()?.id).toBe(reservation.id);
  });

  it('shows the reason and reloads the seats when somebody else got there first', () => {
    const store = TestBed.inject(Store);
    const backend = TestBed.inject(HttpTestingController);
    store.dispatch(BookingActions.toggleSeat({ seatId: 'vip-a1' }));
    store.dispatch(BookingActions.hold({ eventId: EVENT_ID }));

    backend.expectOne('/api/bookings').flush({ detail: 'Seat vip-a1 is already held' }, { status: 409, statusText: 'Conflict' });

    expect(store.selectSignal(bookingFeature.selectError)()).toBe('Seat vip-a1 is already held');
    expect(store.selectSignal(bookingFeature.selectHolding)()).toBe(false);
    backend.expectOne(`/api/events/${EVENT_ID}/seats`); // the seat map is fetched again
    backend.expectOne(`/api/bookings/events/${EVENT_ID}/unavailable`);
  });
});

describe('events store', () => {
  beforeEach(() => configureApp());

  it('keeps each event\'s seat map and taken seats apart', () => {
    const store = TestBed.inject(Store);
    store.dispatch(EventsActions.loadSeatMapSucceeded({ map: seatMap, unavailable: ['vip-a1'] }));
    store.dispatch(EventsActions.loadSeatMapSucceeded({ map: { ...seatMap, eventId: 'other' }, unavailable: [] }));

    expect(store.selectSignal(eventsFeature.selectMaps)()[EVENT_ID]).toEqual(seatMap);
    expect(store.selectSignal(eventsFeature.selectUnavailable)()[EVENT_ID]).toEqual(['vip-a1']);
    expect(Object.keys(store.selectSignal(eventsFeature.selectMaps)())).toHaveLength(2);
  });
});

describe('assistant store', () => {
  beforeEach(() => configureApp());
  const reply = { conversationId: 'c1', text: 'Here are seats.', proposal };

  it('lists the question, the answer and the suggestion in order', () => {
    const store = TestBed.inject(Store);
    store.dispatch(AssistantActions.send({ text: 'two seats' }));
    expect(store.selectSignal(assistantFeature.selectSending)()).toBe(true);
    store.dispatch(AssistantActions.replied(reply));

    const messages = store.selectSignal(assistantFeature.selectMessages)();
    expect(messages.map((m) => m.kind)).toEqual(['user', 'assistant']);
    expect(store.selectSignal(assistantFeature.selectSending)()).toBe(false);
  });

  it('finds the newest suggestion for an event, and none once it is confirmed or for another event', () => {
    const messages = [{ kind: 'assistant' as const, text: 'x', proposal }];
    expect(latestProposalFor(messages, EVENT_ID, [])?.proposalId).toBe('proposal-1');
    expect(latestProposalFor(messages, EVENT_ID, ['proposal-1'])).toBeNull();
    expect(latestProposalFor(messages, 'other-event', [])).toBeNull();
  });

  it('wipes the chat on sign-out, so the next customer never sees it', () => {
    const store = TestBed.inject(Store);
    store.dispatch(AssistantActions.replied(reply));
    store.dispatch(SessionActions.signOut());

    expect(store.selectSignal(assistantFeature.selectMessages)()).toEqual([]);
    expect(store.selectSignal(assistantFeature.selectConversationId)()).toBeNull();
    expect(store.selectSignal(sessionFeature.selectToken)()).toBeNull();
  });
});
