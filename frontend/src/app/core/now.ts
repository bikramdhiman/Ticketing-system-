import { DestroyRef, Signal, inject, signal } from '@angular/core';

/** The current time as a signal that ticks, for countdowns. Stops by itself when the component goes away. */
export function injectNow(everyMs = 1000): Signal<number> {
  const now = signal(Date.now());
  const timer = setInterval(() => now.set(Date.now()), everyMs);
  inject(DestroyRef).onDestroy(() => clearInterval(timer));
  return now.asReadonly();
}

/** "2:05" for 125 seconds. Never negative. */
export function clock(milliseconds: number): string {
  const total = Math.max(0, Math.floor(milliseconds / 1000));
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, '0')}`;
}
