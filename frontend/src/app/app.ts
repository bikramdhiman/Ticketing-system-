import { Component, inject } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { Store } from '@ngrx/store';
import { ChatPanelComponent } from './features/chat-panel';
import { AssistantActions, assistantFeature } from './store/assistant';
import { SessionActions, sessionFeature } from './store/session';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, ChatPanelComponent],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  private readonly store = inject(Store);
  protected readonly customer = this.store.selectSignal(sessionFeature.selectCustomerId);
  protected readonly chatOpen = this.store.selectSignal(assistantFeature.selectOpen);

  protected toggleChat(): void {
    this.store.dispatch(this.chatOpen() ? AssistantActions.close() : AssistantActions.open());
  }

  protected signOut(): void {
    this.store.dispatch(SessionActions.signOut());
  }
}
