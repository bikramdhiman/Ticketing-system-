import { DatePipe } from '@angular/common';
import { Component, OnDestroy, computed, effect, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Store } from '@ngrx/store';
import { MoneyPipe } from '../core/format';
import { SeatMapComponent } from '../shared/seat-map';
import { assistantFeature, latestProposalFor } from '../store/assistant';
import { BookingActions, MAX_SEATS, bookingFeature } from '../store/booking';
import { EventsActions, eventsFeature } from '../store/events';

@Component({
  selector: 'app-event-detail',
  imports: [DatePipe, MoneyPipe, RouterLink, SeatMapComponent],
  templateUrl: './event-detail.html',
  styleUrl: './event-detail.css',
})
export class EventDetailComponent implements OnDestroy {
  /** From the address, thanks to withComponentInputBinding. */
  readonly id = input.required<string>();

  private readonly store = inject(Store);
  protected readonly maxSeats = MAX_SEATS;
  private readonly events = this.store.selectSignal(eventsFeature.selectList);
  private readonly maps = this.store.selectSignal(eventsFeature.selectMaps);
  private readonly taken = this.store.selectSignal(eventsFeature.selectUnavailable);
  private readonly messages = this.store.selectSignal(assistantFeature.selectMessages);
  private readonly confirmed = this.store.selectSignal(assistantFeature.selectConfirmed);

  protected readonly selected = this.store.selectSignal(bookingFeature.selectSelected);
  protected readonly holding = this.store.selectSignal(bookingFeature.selectHolding);
  protected readonly error = this.store.selectSignal(bookingFeature.selectError);
  protected readonly mapError = this.store.selectSignal(eventsFeature.selectError);
  protected readonly live = this.store.selectSignal(eventsFeature.selectLive);

  protected readonly event = computed(() => this.events().find((e) => e.id === this.id()));
  protected readonly map = computed(() => this.maps()[this.id()] ?? null);
  protected readonly unavailable = computed(() => this.taken()[this.id()] ?? []);
  protected readonly suggested = computed(
    () => latestProposalFor(this.messages(), this.id(), this.confirmed())?.seats.map((s) => s.seatId) ?? [],
  );

  /** The chosen seats with their section, row and price, looked up in the map. */
  protected readonly chosen = computed(() => {
    const chosen = new Set(this.selected());
    return (this.map()?.sections ?? []).flatMap((section) =>
      section.seats
        .filter((seat) => chosen.has(seat.seatId))
        .map((seat) => ({ ...seat, section: section.section, price: section.priceMinorUnits, currency: section.currency })),
    );
  });
  protected readonly total = computed(() => this.chosen().reduce((sum, seat) => sum + seat.price, 0));

  constructor() {
    effect(() => {
      this.store.dispatch(EventsActions.loadSeatMap({ eventId: this.id() }));
      this.store.dispatch(EventsActions.watch({ eventId: this.id() }));
      if (this.events().length === 0) {
        this.store.dispatch(EventsActions.loadEvents());
      }
    });
  }

  ngOnDestroy(): void {
    this.store.dispatch(EventsActions.unwatch());
  }

  protected toggle(seatId: string): void {
    this.store.dispatch(BookingActions.toggleSeat({ seatId }));
  }

  protected useSuggestion(): void {
    this.store.dispatch(BookingActions.clearSelection());
    for (const seatId of this.suggested()) {
      this.store.dispatch(BookingActions.toggleSeat({ seatId }));
    }
  }

  protected hold(): void {
    this.store.dispatch(BookingActions.hold({ eventId: this.id() }));
  }

  protected clear(): void {
    this.store.dispatch(BookingActions.clearSelection());
  }

  protected refresh(): void {
    this.store.dispatch(EventsActions.loadSeatMap({ eventId: this.id() }));
  }
}
