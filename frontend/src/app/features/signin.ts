import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Store } from '@ngrx/store';
import { SessionActions, sessionFeature } from '../store/session';

/** A development sign-in: any simple name gets a token from the gateway. A real identity service comes later. */
@Component({
  selector: 'app-signin',
  imports: [FormsModule],
  template: `
    <section class="card narrow">
      <h1>Sign in</h1>
      <p class="muted">Development sign-in. Pick any name made of letters, digits, dashes or underscores.</p>
      <form (ngSubmit)="submit()">
        <label for="name">Your name</label>
        <input id="name" name="name" [(ngModel)]="name" required maxlength="40" pattern="[A-Za-z0-9_\-]+" autocomplete="off" />
        @if (error(); as message) {
          <p class="error" role="alert">{{ message }}</p>
        }
        <button class="primary" type="submit" [disabled]="busy() || !name()">
          {{ busy() ? 'Signing in…' : 'Sign in' }}
        </button>
      </form>
    </section>
  `,
})
export class SignInComponent {
  private readonly store = inject(Store);
  protected readonly name = signal('');
  protected readonly busy = this.store.selectSignal(sessionFeature.selectBusy);
  protected readonly error = this.store.selectSignal(sessionFeature.selectError);

  protected submit(): void {
    if (this.name()) {
      this.store.dispatch(SessionActions.signIn({ customerId: this.name() }));
    }
  }
}
