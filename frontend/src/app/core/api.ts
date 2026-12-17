import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';
import { ChatReply, EventSummary, Payment, Reservation, SeatMap } from './models';

/** Every call the app makes. The dev server forwards /api to the gateway, which is the only door in. */
@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  signIn(customerId: string): Observable<string> {
    return this.http.post<{ token: string }>('/api/auth/token', { customerId }).pipe(map((r) => r.token));
  }

  events(): Observable<EventSummary[]> {
    return this.http.get<EventSummary[]>('/api/events');
  }

  seatMap(eventId: string): Observable<SeatMap> {
    return this.http.get<SeatMap>(`/api/events/${eventId}/seats`);
  }

  unavailableSeats(eventId: string): Observable<string[]> {
    return this.http
      .get<{ seatIds: string[] }>(`/api/bookings/events/${eventId}/unavailable`)
      .pipe(map((r) => r.seatIds));
  }

  /** The key makes a repeated request (double click, retry) return the same reservation, not a second one. */
  hold(eventId: string, seatIds: string[], idempotencyKey: string): Observable<Reservation> {
    return this.http.post<Reservation>(
      '/api/bookings',
      { eventId, seatIds },
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }

  reservation(id: string): Observable<Reservation> {
    return this.http.get<Reservation>(`/api/bookings/${id}`);
  }

  payment(reservationId: string): Observable<Payment> {
    return this.http.get<Payment>(`/api/payments/${reservationId}`);
  }

  cancel(id: string): Observable<void> {
    return this.http.delete<void>(`/api/bookings/${id}`);
  }

  chat(message: string, conversationId: string | null): Observable<ChatReply> {
    return this.http.post<ChatReply>('/api/assistant/chat', { message, conversationId });
  }

  confirmProposal(proposalId: string): Observable<Reservation> {
    return this.http.post<Reservation>(`/api/assistant/proposals/${proposalId}/confirm`, {});
  }
}

/** Turns a failed call into a sentence a customer can read. */
export function errorText(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) {
    return 'Something went wrong. Please try again.';
  }
  if (error.status === 0) {
    return 'Cannot reach the server. Is the gateway running?';
  }
  if (error.status === 401) {
    return 'Your session has ended. Please sign in again.';
  }
  if (error.status === 429) {
    return 'Too many requests. Please wait a few seconds.';
  }
  const body = error.error;
  const text = typeof body === 'string' ? body : (body?.detail ?? body?.error ?? body?.title ?? body?.message);
  return typeof text === 'string' && text.length > 0 ? text : `The request failed (${error.status}).`;
}
