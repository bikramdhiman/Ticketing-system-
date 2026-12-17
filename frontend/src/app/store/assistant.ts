import { inject } from '@angular/core';
import { Actions, createEffect, ofType } from '@ngrx/effects';
import { Store, createActionGroup, createFeature, createReducer, emptyProps, on, props } from '@ngrx/store';
import { catchError, exhaustMap, filter, map, mergeMap, of, withLatestFrom } from 'rxjs';
import { Api, errorText, needsWaitingRoom } from '../core/api';
import { Proposal, Reservation } from '../core/models';
import { BookingActions } from './booking';
import { EventsActions } from './events';
import { QueueActions, queueFeature } from './queue';
import { SessionActions } from './session';

export const AssistantActions = createActionGroup({
  source: 'Assistant',
  events: {
    Open: emptyProps(),
    Close: emptyProps(),
    Send: props<{ text: string }>(),
    Replied: props<{ conversationId: string; text: string; proposal: Proposal | null }>(),
    'Send Failed': props<{ error: string }>(),
    Confirm: props<{ proposalId: string }>(),
    Confirmed: props<{ proposalId: string; reservation: Reservation }>(),
    'Confirm Failed': props<{ proposalId: string; error: string }>(),
    'New Conversation': emptyProps(),
  },
});

export type ChatMessage =
  | { kind: 'user'; text: string }
  | { kind: 'assistant'; text: string; proposal: Proposal | null }
  | { kind: 'error'; text: string };

export interface AssistantState {
  open: boolean;
  messages: ChatMessage[];
  conversationId: string | null;
  sending: boolean;
  /** The proposal being confirmed right now, so its button cannot be pressed twice. */
  confirming: string | null;
  /** Proposals already confirmed. */
  confirmed: string[];
}

export const initialAssistant: AssistantState = {
  open: false,
  messages: [],
  conversationId: null,
  sending: false,
  confirming: null,
  confirmed: [],
};

export const assistantFeature = createFeature({
  name: 'assistant',
  reducer: createReducer(
    initialAssistant,
    on(AssistantActions.open, (s): AssistantState => ({ ...s, open: true })),
    on(AssistantActions.close, (s): AssistantState => ({ ...s, open: false })),
    on(
      AssistantActions.send,
      (s, { text }): AssistantState => ({ ...s, sending: true, messages: [...s.messages, { kind: 'user', text }] }),
    ),
    on(
      AssistantActions.replied,
      (s, { conversationId, text, proposal }): AssistantState => ({
        ...s,
        sending: false,
        conversationId,
        messages: [...s.messages, { kind: 'assistant', text, proposal }],
      }),
    ),
    on(
      AssistantActions.sendFailed,
      (s, { error }): AssistantState => ({
        ...s,
        sending: false,
        messages: [...s.messages, { kind: 'error', text: error }],
      }),
    ),
    on(AssistantActions.confirm, (s, { proposalId }): AssistantState => ({ ...s, confirming: proposalId })),
    on(
      AssistantActions.confirmed,
      (s, { proposalId }): AssistantState => ({
        ...s,
        confirming: null,
        confirmed: [...s.confirmed, proposalId],
        open: false,
      }),
    ),
    on(
      AssistantActions.confirmFailed,
      (s, { error }): AssistantState => ({
        ...s,
        confirming: null,
        messages: [...s.messages, { kind: 'error', text: error }],
      }),
    ),
    // A different customer must never see the last one's chat.
    on(
      AssistantActions.newConversation,
      SessionActions.signOut,
      (s): AssistantState => ({ ...initialAssistant, open: s.open }),
    ),
  ),
});

/** The newest suggestion for this event that the customer has not already confirmed. */
export function latestProposalFor(messages: ChatMessage[], eventId: string, confirmed: string[]): Proposal | null {
  for (let i = messages.length - 1; i >= 0; i--) {
    const message = messages[i];
    if (message.kind === 'assistant' && message.proposal?.eventId === eventId) {
      return confirmed.includes(message.proposal.proposalId) ? null : message.proposal;
    }
  }
  return null;
}

export const send$ = createEffect(
  (actions$ = inject(Actions), store = inject(Store), api = inject(Api)) =>
    actions$.pipe(
      ofType(AssistantActions.send),
      withLatestFrom(store.select(assistantFeature.selectConversationId)),
      // The box is disabled while a reply is awaited, so a second message cannot overtake the first.
      exhaustMap(([{ text }, conversationId]) =>
        api.chat(text, conversationId).pipe(
          map((reply) =>
            AssistantActions.replied({
              conversationId: reply.conversationId,
              text: reply.reply,
              proposal: reply.proposal,
            }),
          ),
          catchError((error) => of(AssistantActions.sendFailed({ error: errorText(error) }))),
        ),
      ),
    ),
  { functional: true },
);

/** Makes sure the seat map for a proposal is loaded, so the card can show where the seats are. */
export const loadMapForProposal$ = createEffect(
  (actions$ = inject(Actions)) =>
    actions$.pipe(
      ofType(AssistantActions.replied),
      map(({ proposal }) => proposal),
      filter((proposal): proposal is Proposal => proposal !== null),
      map((proposal) => EventsActions.loadSeatMap({ eventId: proposal.eventId })),
    ),
  { functional: true },
);

/** The one place the assistant's suggestion becomes a real hold. Only the customer's click gets here. */
export const confirm$ = createEffect(
  (actions$ = inject(Actions), api = inject(Api), store = inject(Store)) =>
    actions$.pipe(
      ofType(AssistantActions.confirm),
      withLatestFrom(store.select(assistantFeature.selectMessages), store.select(queueFeature.selectPasses)),
      exhaustMap(([{ proposalId }, messages, passes]) => {
        const eventId = proposalOf(messages, proposalId)?.eventId;
        return api.confirmProposal(proposalId, (eventId && passes[eventId]) || null).pipe(
          mergeMap((reservation) => [
            AssistantActions.confirmed({ proposalId, reservation }),
            BookingActions.holdSucceeded({ reservation }),
          ]),
          catchError((error) =>
            needsWaitingRoom(error) && eventId
              ? of(
                  AssistantActions.confirmFailed({ proposalId, error: 'This sale has a waiting room. Join the queue, then confirm again.' }),
                  QueueActions.required({ eventId }),
                )
              : of(AssistantActions.confirmFailed({ proposalId, error: errorText(error) })),
          ),
        );
      }),
    ),
  { functional: true },
);

function proposalOf(messages: ChatMessage[], proposalId: string): Proposal | null {
  for (const message of messages) {
    if (message.kind === 'assistant' && message.proposal?.proposalId === proposalId) return message.proposal;
  }
  return null;
}

export const assistantEffects = { send$, loadMapForProposal$, confirm$ };
