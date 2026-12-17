import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { seatMap } from '../../testing/setup';
import { SeatMapComponent } from './seat-map';

@Component({
  imports: [SeatMapComponent],
  template: `<app-seat-map
    [map]="map"
    [unavailable]="['vip-a1']"
    [selected]="['vip-a2']"
    [suggested]="['vip-a3']"
    [interactive]="interactive()"
    [onlySections]="only()"
    (toggled)="clicked.push($event)"
  />`,
})
class Host {
  map = seatMap;
  interactive = signal(true);
  only = signal<string[]>([]);
  clicked: string[] = [];
}

describe('SeatMapComponent', () => {
  function render() {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    const seat = (name: string) =>
      (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(`[aria-label^="${name}"]`)!;
    return { fixture, seat, host: fixture.componentInstance };
  }

  it('shows taken, selected, suggested and free seats differently, and says so to screen readers', () => {
    const { seat } = render();

    expect(seat('VIP row A seat 1').disabled).toBe(true);
    expect(seat('VIP row A seat 1').getAttribute('aria-label')).toContain('not available');
    expect(seat('VIP row A seat 2').getAttribute('aria-pressed')).toBe('true');
    expect(seat('VIP row A seat 3').classList).toContain('suggested');
    expect(seat('VIP row A seat 3').getAttribute('aria-label')).toContain('suggested for you');
    expect(seat('VIP row A seat 4').classList).toContain('free');
  });

  it('reports a click on a free seat, but never on a taken one', () => {
    const { seat, host } = render();

    seat('VIP row A seat 4').click();
    seat('VIP row A seat 1').click();

    expect(host.clicked).toEqual(['vip-a4']);
  });

  it('cannot be clicked at all when it is only for looking at', () => {
    const { fixture, seat, host } = render();
    host.interactive.set(false);
    fixture.detectChanges();

    seat('VIP row A seat 4').click();

    expect(host.clicked).toEqual([]);
    expect(seat('VIP row A seat 4').disabled).toBe(true);
  });

  it('can show only some sections', () => {
    const { fixture, host } = render();
    host.only.set(['Floor']);
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent;
    expect(text).toContain('Floor');
    expect(text).not.toContain('VIP');
  });
});
