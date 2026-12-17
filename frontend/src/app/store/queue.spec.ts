import { HttpErrorResponse } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Store } from '@ngrx/store';
import { EVENT_ID, configureApp, proposal, reservation } from '../../testing/setup';
import { QueueStatus, WAITING_ROOM_REQUIRED } from '../core/models';
import { AssistantActions, assistantFeature } from './assistant';
import { BookingActions, bookingFeature } from './booking';
import { QueueActions, queueFeature } from './queue';
import { SessionActions } from './session';

const waiting = (position: number): QueueStatus => ({ state: 'waiting', position, estimatedSeconds: 10, pass: null });
const admitted: QueueStatus = { state: 'admitted', position: null, estimatedSeconds: null, pass: 'THE-PASS' };
const refusal = { code: WAITING_ROOM_REQUIRED, message: 'This event has a waiting room.' };

describe('waiting room', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    configureApp();
  });
  afterEach(() => vi.useRealTimers());

  const store = () => TestBed.inject(Store);
  const backend = () => TestBed.inject(HttpTestingController);
  const navigated = () => vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const queue = () => store().selectSignal(queueFeature.selectQueueState)();
  const url = `/api/queue/${EVENT_ID}`;

  /** Joins, and answers the join with "waiting". */
  function enter(position = 7) {
    store().dispatch(QueueActions.enter({ eventId: EVENT_ID }));
    backend().expectOne({ method: 'POST', url }).flush(waiting(position));
  }

  describe('the queue page', () => {
    it('takes a place in line and shows where the customer stands', () => {
      enter(7);

      expect(queue().status?.position).toBe(7);
    });

    it('asks again every two seconds, and shows the new place', () => {
      enter(7);

      vi.advanceTimersByTime(2000);
      backend().expectOne({ method: 'GET', url }).flush(waiting(4));

      expect(queue().status?.position).toBe(4);
    });

    it('keeps the pass and goes to the seats when it is the customer\'s turn, and then stops asking', () => {
      const go = navigated();
      enter(1);

      vi.advanceTimersByTime(2000);
      backend().expectOne({ method: 'GET', url }).flush(admitted);

      expect(queue().passes[EVENT_ID]).toBe('THE-PASS');
      expect(go).toHaveBeenCalledWith(['/events', EVENT_ID]);
      vi.advanceTimersByTime(10_000);
      backend().expectNone(url);
    });

    it('goes straight to the seats when the event has no waiting room', () => {
      const go = navigated();
      store().dispatch(QueueActions.enter({ eventId: EVENT_ID }));

      backend().expectOne({ method: 'POST', url }).flush({ state: 'open', position: null, estimatedSeconds: null, pass: null });

      expect(go).toHaveBeenCalledWith(['/events', EVENT_ID]);
    });

    it('gives up the place when the customer leaves the line, and stops asking', () => {
      enter(3);

      store().dispatch(QueueActions.leave({ eventId: EVENT_ID }));

      backend().expectOne({ method: 'DELETE', url }).flush(null);
      vi.advanceTimersByTime(10_000);
      backend().expectNone(url);
    });

    it('only stops asking, and keeps the place, when the page is closed', () => {
      enter(3);

      store().dispatch(QueueActions.stop());

      vi.advanceTimersByTime(10_000);
      backend().expectNone(url); // no polling and no DELETE
    });

    it('says so when the waiting room cannot be reached', () => {
      store().dispatch(QueueActions.enter({ eventId: EVENT_ID }));

      backend().expectOne({ method: 'POST', url }).flush({ error: 'The waiting room is not available right now.' }, { status: 503, statusText: 'x' });

      expect(queue().error).toContain('not available');
    });
  });

  describe('booking with the pass', () => {
    function holdWith(passes: Record<string, string>) {
      store().dispatch(QueueActions.statusReceived({ eventId: EVENT_ID, status: admitted }));
      for (const [eventId, pass] of Object.entries(passes)) {
        store().dispatch(QueueActions.statusReceived({ eventId, status: { ...admitted, pass } }));
      }
      store().dispatch(BookingActions.toggleSeat({ seatId: 'vip-a2' }));
      store().dispatch(BookingActions.hold({ eventId: EVENT_ID }));
      return backend().expectOne({ method: 'POST', url: '/api/bookings' });
    }

    it('shows the pass for the event being booked', () => {
      const request = holdWith({});

      expect(request.request.headers.get('X-Admission')).toBe('THE-PASS');
    });

    it('does not show the pass of another event', () => {
      store().dispatch(QueueActions.statusReceived({ eventId: 'another-event', status: { ...admitted, pass: 'OTHER' } }));
      store().dispatch(BookingActions.toggleSeat({ seatId: 'vip-a2' }));
      store().dispatch(BookingActions.hold({ eventId: EVENT_ID }));

      expect(backend().expectOne({ method: 'POST', url: '/api/bookings' }).request.headers.has('X-Admission')).toBe(false);
    });

    it('sends no pass header for an event without a waiting room', () => {
      store().dispatch(BookingActions.toggleSeat({ seatId: 'vip-a2' }));
      store().dispatch(BookingActions.hold({ eventId: EVENT_ID }));

      expect(backend().expectOne({ method: 'POST', url: '/api/bookings' }).request.headers.has('X-Admission')).toBe(false);
    });

    it('is sent to the waiting room when booking is refused, with the seats still chosen', () => {
      const go = navigated();
      const request = holdWith({});
      go.mockClear(); // being let in sent the customer to the seats; only what happens after the refusal counts

      request.flush(refusal, { status: 403, statusText: 'Forbidden' });

      expect(go).toHaveBeenCalledWith(['/queue', EVENT_ID]);
      expect(store().selectSignal(bookingFeature.selectSelected)()).toEqual(['vip-a2']);
      expect(queue().passes[EVENT_ID]).toBeUndefined(); // the refused pass is forgotten
    });

    it('is not sent to the waiting room for other refusals', () => {
      const go = navigated();
      const request = holdWith({});
      go.mockClear();

      request.flush({ code: 'seats.unavailable', message: 'One of these seats is held or sold' }, { status: 409, statusText: 'Conflict' });

      expect(go).not.toHaveBeenCalled();
    });
  });

  describe('the assistant\'s confirm button', () => {
    function confirm() {
      store().dispatch(AssistantActions.replied({ conversationId: 'c1', text: 'Found two seats', proposal }));
      store().dispatch(AssistantActions.confirm({ proposalId: proposal.proposalId }));
      return backend().expectOne({ method: 'POST', url: `/api/assistant/proposals/${proposal.proposalId}/confirm` });
    }

    it('carries the customer\'s pass for the proposal\'s event', () => {
      store().dispatch(QueueActions.statusReceived({ eventId: EVENT_ID, status: admitted }));

      const request = confirm();

      expect(request.request.headers.get('X-Admission')).toBe('THE-PASS');
      request.flush(reservation);
    });

    it('sends the customer to the waiting room when there is no valid pass', () => {
      const go = navigated();

      confirm().flush(refusal, { status: 403, statusText: 'Forbidden' });

      expect(go).toHaveBeenCalledWith(['/queue', EVENT_ID]);
      expect(store().selectSignal(assistantFeature.selectConfirming)()).toBeNull(); // the button works again
    });
  });

  it('forgets places and passes when the customer signs out', () => {
    store().dispatch(QueueActions.statusReceived({ eventId: EVENT_ID, status: admitted }));

    store().dispatch(SessionActions.signOut());

    expect(queue().passes).toEqual({});
    expect(queue().status).toBeNull();
  });
});
