import { Pipe, PipeTransform } from '@angular/core';

/** Amounts travel as whole minor units (paise) so no rounding error can creep in; only the screen divides. */
export function formatMoney(minorUnits: number, currency: string): string {
  return new Intl.NumberFormat('en-IN', { style: 'currency', currency, maximumFractionDigits: 2 }).format(
    minorUnits / 100,
  );
}

@Pipe({ name: 'money' })
export class MoneyPipe implements PipeTransform {
  transform(minorUnits: number | null | undefined, currency: string | null | undefined): string {
    return minorUnits == null ? '' : formatMoney(minorUnits, currency ?? 'INR');
  }
}
