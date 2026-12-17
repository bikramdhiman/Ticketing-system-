import { Component, OnDestroy, computed, effect, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Store } from '@ngrx/store';
import { MoneyPipe } from '../core/format';
import { clock, injectNow } from '../core/now';
import { BookingActions, bookingFeature } from '../store/booking';
import { EventsActions, eventsFeature } from '../store/events';

/** What the buyer sees after holding seats: the server pays and issues tickets in the background; this page follows. */
@Component({
  selector: 'app-checkout',
  imports: [MoneyPipe, RouterLink],
  templateUrl: './checkout.html',
  styleUrl: './checkout.css',
})
export class CheckoutComponent implements OnDestroy {
  readonly id = input.required<string>();

  private readonly store = inject(Store);
  private readonly now = injectNow();
  protected readonly reservation = this.store.selectSignal(bookingFeature.selectReservation);
  protected readonly payment = this.store.selectSignal(bookingFeature.selectPayment);
  protected readonly error = this.store.selectSignal(bookingFeature.selectError);
  private readonly maps = this.store.selectSignal(eventsFeature.selectMaps);

  protected readonly status = computed(() => this.reservation()?.status ?? 'Loading');
  protected readonly pending = computed(() => this.status() === 'Pending');

  protected readonly remaining = computed(() => {
    const r = this.reservation();
    return r ? clock(new Date(r.expiresAt).getTime() - this.now()) : '';
  });

  /** "VIP A2, VIP A3", once the seat map for the event is loaded. */
  protected readonly seatNames = computed(() => {
    const r = this.reservation();
    const map = r ? this.maps()[r.eventId] : undefined;
    if (!r || !map) return '';
    const wanted = new Set(r.seatIds);
    return map.sections
      .flatMap((section) => section.seats.filter((s) => wanted.has(s.seatId)).map((s) => `${section.section} ${s.row}${s.number}`))
      .join(', ');
  });

  protected readonly headline = computed(() => {
    switch (this.status()) {
      case 'Confirmed':
        return 'You are booked!';
      case 'Cancelled':
        return 'Booking cancelled';
      case 'PaymentFailed':
        return 'Payment failed';
      case 'Expired':
        return 'The hold ran out';
      case 'Pending':
        return 'Paying for your seats…';
      default:
        return 'Loading your booking…';
    }
  });

  protected readonly detail = computed(() => {
    const payment = this.payment();
    switch (this.status()) {
      case 'Confirmed':
        return 'Payment received and your tickets are issued.';
      case 'Cancelled':
        return 'The seats were released. You were not charged, or any charge is being refunded.';
      case 'PaymentFailed':
        return payment?.failureReason ?? 'The payment did not go through. The seats were released.';
      case 'Expired':
        return 'No payment arrived in time, so the seats were released.';
      case 'Pending':
        return payment ? `Payment status: ${payment.status}.` : 'Starting the payment.';
      default:
        return '';
    }
  });

  constructor() {
    effect(() => this.store.dispatch(BookingActions.track({ reservationId: this.id() })));
    effect(() => {
      const r = this.reservation();
      if (r && !this.maps()[r.eventId]) {
        this.store.dispatch(EventsActions.loadSeatMap({ eventId: r.eventId }));
      }
    });
  }

  ngOnDestroy(): void {
    this.store.dispatch(BookingActions.stopTracking());
  }

  protected cancel(): void {
    this.store.dispatch(BookingActions.cancel({ reservationId: this.id() }));
  }
}
