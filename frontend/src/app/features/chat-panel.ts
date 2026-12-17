import { Component, ElementRef, computed, effect, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Store } from '@ngrx/store';
import { AssistantActions, assistantFeature } from '../store/assistant';
import { eventsFeature } from '../store/events';
import { ProposalCardComponent } from './proposal-card';

/** The assistant chat. It shows what the assistant proposes, and the customer decides. */
@Component({
  selector: 'app-chat-panel',
  imports: [FormsModule, ProposalCardComponent],
  templateUrl: './chat-panel.html',
  styleUrl: './chat-panel.css',
})
export class ChatPanelComponent {
  private readonly store = inject(Store);
  protected readonly messages = this.store.selectSignal(assistantFeature.selectMessages);
  protected readonly sending = this.store.selectSignal(assistantFeature.selectSending);
  protected readonly confirming = this.store.selectSignal(assistantFeature.selectConfirming);
  protected readonly confirmed = this.store.selectSignal(assistantFeature.selectConfirmed);
  protected readonly maps = this.store.selectSignal(eventsFeature.selectMaps);
  protected readonly unavailable = this.store.selectSignal(eventsFeature.selectUnavailable);

  protected readonly text = signal('');
  protected readonly maxLength = 500;
  protected readonly canSend = computed(() => this.text().trim().length > 0 && !this.sending());
  protected readonly examples = [
    'Two seats together near the front, under 8000 rupees each',
    'What events are on?',
    'The cheapest 3 seats you have',
  ];

  private readonly log = viewChild<ElementRef<HTMLElement>>('log');

  constructor() {
    // Keep the newest message in view.
    effect(() => {
      this.messages();
      this.sending();
      queueMicrotask(() => {
        const list = this.log()?.nativeElement;
        if (list) list.scrollTop = list.scrollHeight;
      });
    });
  }

  protected send(text = this.text()): void {
    if (text.trim() && !this.sending()) {
      this.store.dispatch(AssistantActions.send({ text: text.trim() }));
      this.text.set('');
    }
  }

  protected confirm(proposalId: string): void {
    this.store.dispatch(AssistantActions.confirm({ proposalId }));
  }

  protected close(): void {
    this.store.dispatch(AssistantActions.close());
  }

  protected reset(): void {
    this.store.dispatch(AssistantActions.newConversation());
  }
}
