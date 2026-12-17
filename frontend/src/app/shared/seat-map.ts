import { Component, computed, input, output } from '@angular/core';
import { MoneyPipe } from '../core/format';
import { SeatMap } from '../core/models';

/**
 * Draws the seats. It knows nothing about the store: it is given what to show and says which seat was clicked.
 * The same component is the big map on the event page and the small map inside a chat proposal.
 */
@Component({
  selector: 'app-seat-map',
  imports: [MoneyPipe],
  templateUrl: './seat-map.html',
  styleUrl: './seat-map.css',
})
export class SeatMapComponent {
  readonly map = input<SeatMap | null>(null);
  readonly unavailable = input<string[]>([]);
  readonly selected = input<string[]>([]);
  /** Seats the assistant suggested. */
  readonly suggested = input<string[]>([]);
  readonly interactive = input(true);
  readonly compact = input(false);
  /** Show only these sections. Empty means all. */
  readonly onlySections = input<string[]>([]);
  readonly toggled = output<string>();

  private readonly takenSet = computed(() => new Set(this.unavailable()));
  private readonly selectedSet = computed(() => new Set(this.selected()));
  private readonly suggestedSet = computed(() => new Set(this.suggested()));

  protected readonly sections = computed(() => {
    const only = this.onlySections();
    return (this.map()?.sections ?? [])
      .filter((section) => only.length === 0 || only.includes(section.section))
      .map((section) => {
        const rows = new Map<string, typeof section.seats>();
        for (const seat of section.seats) {
          rows.set(seat.row, [...(rows.get(seat.row) ?? []), seat]);
        }
        return {
          ...section,
          rows: [...rows].map(([row, seats]) => ({ row, seats: [...seats].sort((a, b) => a.number - b.number) })),
        };
      });
  });

  protected state(seatId: string): 'taken' | 'selected' | 'suggested' | 'free' {
    if (this.takenSet().has(seatId)) return 'taken';
    if (this.selectedSet().has(seatId)) return 'selected';
    if (this.suggestedSet().has(seatId)) return 'suggested';
    return 'free';
  }

  protected label(section: string, row: string, number: number, seatId: string): string {
    const state = this.state(seatId);
    const words = { taken: 'not available', selected: 'selected', suggested: 'suggested for you', free: 'available' };
    return `${section} row ${row} seat ${number}, ${words[state]}`;
  }
}
