import { DatePipe } from '@angular/common';
import { Component, OnInit, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Store } from '@ngrx/store';
import { MoneyPipe } from '../core/format';
import { EventsActions, eventsFeature } from '../store/events';

@Component({
  selector: 'app-event-list',
  imports: [DatePipe, MoneyPipe, RouterLink],
  template: `
    <h1>Upcoming events</h1>
    @if (status() === 'loading' && events().length === 0) {
      <p class="muted">Loading events…</p>
    }
    @if (status() === 'failed') {
      <p class="error" role="alert">{{ error() }} <button (click)="load()">Try again</button></p>
    }
    <div class="grid">
      @for (event of events(); track event.id) {
        <article class="card">
          <h2>{{ event.name }}</h2>
          <p class="muted">{{ event.venue }}, {{ event.city }}</p>
          <p>{{ event.startsAt | date: 'EEE d MMM y, h:mm a' }}</p>
          <p>From <strong>{{ event.fromPriceMinorUnits | money: event.currency }}</strong></p>
          <a class="button primary" [routerLink]="['/events', event.id]">Choose seats</a>
        </article>
      }
    </div>
  `,
})
export class EventListComponent implements OnInit {
  private readonly store = inject(Store);
  protected readonly events = this.store.selectSignal(eventsFeature.selectList);
  protected readonly status = this.store.selectSignal(eventsFeature.selectListStatus);
  protected readonly error = this.store.selectSignal(eventsFeature.selectError);

  ngOnInit(): void {
    this.load();
  }

  protected load(): void {
    this.store.dispatch(EventsActions.loadEvents());
  }
}
