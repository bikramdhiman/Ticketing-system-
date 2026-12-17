import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Store } from '@ngrx/store';
import { EVENT_ID, configureApp, proposal, reservation, seatMap } from '../../testing/setup';
import { AssistantActions, assistantFeature } from '../store/assistant';
import { bookingFeature } from '../store/booking';
import { SessionActions } from '../store/session';
import { ChatPanelComponent } from './chat-panel';

describe('the assistant chat', () => {
  beforeEach(() => configureApp());

  function open() {
    const store = TestBed.inject(Store);
    store.dispatch(SessionActions.signInSucceeded({ customerId: 'asha', token: 'T' }));
    const fixture = TestBed.createComponent(ChatPanelComponent);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    return { fixture, el, store, backend: TestBed.inject(HttpTestingController) };
  }

  async function ask(ctx: ReturnType<typeof open>, text: string) {
    ctx.store.dispatch(AssistantActions.send({ text }));
    ctx.backend.expectOne('/api/assistant/chat').flush({ conversationId: 'c1', reply: 'I found two seats.', proposal });
    ctx.backend.expectOne(`/api/events/${EVENT_ID}/seats`).flush(seatMap);
    ctx.backend.expectOne(`/api/bookings/events/${EVENT_ID}/unavailable`).flush({ seatIds: ['vip-a1'] });
    ctx.fixture.detectChanges();
    await ctx.fixture.whenStable();
    ctx.fixture.detectChanges();
  }

  it('shows the suggestion as a card with a seat map, and books NOTHING until Confirm is pressed', async () => {
    const ctx = open();

    await ask(ctx, 'two seats together');

    expect(ctx.el.textContent).toContain('I found two seats.');
    expect(ctx.el.textContent).toContain('Midnight Static Live');
    expect(ctx.el.querySelectorAll('.seat.suggested').length).toBe(2); // the suggested seats are highlighted
    expect(ctx.el.textContent).toContain('16,000');
    expect(ctx.store.selectSignal(bookingFeature.selectReservation)()).toBeNull();
    ctx.backend.expectNone('/api/bookings'); // no hold was made
    ctx.backend.expectNone(`/api/assistant/proposals/${proposal.proposalId}/confirm`); // and nothing was confirmed
  });

  it('turns the suggestion into a reservation only when the customer presses Confirm, and only once', async () => {
    const ctx = open();
    await ask(ctx, 'two seats together');
    const confirm = [...ctx.el.querySelectorAll('button')].find((b) => b.textContent?.includes('Confirm and hold'))!;

    confirm.click();
    confirm.click();
    ctx.fixture.detectChanges();

    const request = ctx.backend.expectOne(`/api/assistant/proposals/${proposal.proposalId}/confirm`);
    request.flush(reservation);
    expect(ctx.store.selectSignal(bookingFeature.selectReservation)()?.id).toBe(reservation.id);
    expect(ctx.store.selectSignal(assistantFeature.selectConfirmed)()).toEqual([proposal.proposalId]);
  });

  it('says why when the proposal can no longer be confirmed', async () => {
    const ctx = open();
    await ask(ctx, 'two seats together');

    ctx.store.dispatch(AssistantActions.confirm({ proposalId: proposal.proposalId }));
    ctx.backend
      .expectOne(`/api/assistant/proposals/${proposal.proposalId}/confirm`)
      .flush({ error: 'This proposal has expired. Ask the assistant again.' }, { status: 410, statusText: 'Gone' });
    ctx.fixture.detectChanges();

    expect(ctx.el.querySelector('.bubble.error')?.textContent).toContain('expired');
    expect(ctx.store.selectSignal(bookingFeature.selectReservation)()).toBeNull();
  });

  it('does not offer to confirm a suggestion that has expired', async () => {
    const ctx = open();
    ctx.store.dispatch(AssistantActions.send({ text: 'seats' }));
    ctx.backend
      .expectOne('/api/assistant/chat')
      .flush({ conversationId: 'c1', reply: 'Here.', proposal: { ...proposal, expiresAt: new Date(Date.now() - 1000).toISOString() } });
    ctx.backend.expectOne(`/api/events/${EVENT_ID}/seats`).flush(seatMap);
    ctx.backend.expectOne(`/api/bookings/events/${EVENT_ID}/unavailable`).flush({ seatIds: [] });
    ctx.fixture.detectChanges();

    expect([...ctx.el.querySelectorAll('button')].some((b) => b.textContent?.includes('Confirm and hold'))).toBe(false);
    expect(ctx.el.textContent).toContain('expired');
  });

  it('keeps the message box shut while waiting, and shows a failure as a message', async () => {
    const ctx = open();
    ctx.store.dispatch(AssistantActions.send({ text: 'hello' }));
    ctx.fixture.detectChanges();

    expect(ctx.el.querySelector<HTMLButtonElement>('button[type=submit]')!.disabled).toBe(true);
    expect(ctx.el.textContent).toContain('Thinking');

    ctx.backend.expectOne('/api/assistant/chat').flush({ error: 'The assistant could not answer just now, try again.' }, { status: 502, statusText: 'Bad Gateway' });
    ctx.fixture.detectChanges();
    expect(ctx.el.querySelector('.bubble.error')?.textContent).toContain('could not answer');
    expect(ctx.el.textContent).not.toContain('Thinking');
  });

  it('sends the conversation id back so the assistant remembers what was said', async () => {
    const ctx = open();
    await ask(ctx, 'two seats together');

    ctx.store.dispatch(AssistantActions.send({ text: 'a bit cheaper' }));

    expect(ctx.backend.expectOne('/api/assistant/chat').request.body).toEqual({
      message: 'a bit cheaper',
      conversationId: 'c1',
    });
  });
});
