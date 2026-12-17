import { DatePipe } from '@angular/common';
import { Component, computed, input, output } from '@angular/core';
import { MoneyPipe } from '../core/format';
import { Proposal, SeatMap } from '../core/models';
import { injectNow } from '../core/now';
import { SeatMapComponent } from '../shared/seat-map';

/**
 * The checkout card inside the chat. Everything on it comes from the proposal the server stored, never from the
 * assistant's words. Only the Confirm button, pressed by the customer, turns it into a hold.
 */
@Component({
  selector: 'app-proposal-card',
  imports: [DatePipe, MoneyPipe, SeatMapComponent],
  templateUrl: './proposal-card.html',
  styleUrl: './proposal-card.css',
})
export class ProposalCardComponent {
  readonly proposal = input.required<Proposal>();
  readonly map = input<SeatMap | null>(null);
  readonly unavailable = input<string[]>([]);
  readonly confirming = input(false);
  readonly confirmed = input(false);
  readonly confirm = output<string>();

  private readonly now = injectNow(5000);
  protected readonly expired = computed(() => new Date(this.proposal().expiresAt).getTime() <= this.now());
  protected readonly seatIds = computed(() => this.proposal().seats.map((s) => s.seatId));
  protected readonly sections = computed(() => [...new Set(this.proposal().seats.map((s) => s.section))]);
}
