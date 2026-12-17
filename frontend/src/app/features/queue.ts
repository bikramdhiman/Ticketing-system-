import { Component, OnDestroy, computed, effect, inject, input } from '@angular/core';
import { Store } from '@ngrx/store';
import { eventsFeature } from '../store/events';
import { QueueActions, queueFeature } from '../store/queue';

/**
 * The waiting room. The customer takes a place in line and this page shows where they stand. Nothing here decides
 * who gets in: the server lets people in a few at a time, in order, and this page only follows.
 */
@Component({
  selector: 'app-queue',
  templateUrl: './queue.html',
  styleUrl: './queue.css',
})
export class QueueComponent implements OnDestroy {
  readonly id = input.required<string>();

  private readonly store = inject(Store);
  protected readonly status = this.store.selectSignal(queueFeature.selectStatus);
  protected readonly error = this.store.selectSignal(queueFeature.selectError);
  private readonly events = this.store.selectSignal(eventsFeature.selectList);

  protected readonly eventName = computed(() => this.events().find((e) => e.id === this.id())?.name ?? 'this event');
  protected readonly minutes = computed(() => Math.max(1, Math.ceil((this.status()?.estimatedSeconds ?? 0) / 60)));

  constructor() {
    effect(() => this.store.dispatch(QueueActions.enter({ eventId: this.id() })));
  }

  ngOnDestroy(): void {
    this.store.dispatch(QueueActions.stop());
  }

  protected leave(): void {
    this.store.dispatch(QueueActions.leave({ eventId: this.id() }));
  }
}
