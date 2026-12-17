import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Store } from '@ngrx/store';
import { HttpClient } from '@angular/common/http';
import { configureApp } from '../../testing/setup';
import { SessionActions } from '../store/session';
import { errorText } from './api';
import { signedIn } from './auth';
import { formatMoney } from './format';
import { clock } from './now';

describe('formatMoney', () => {
  it('shows minor units as rupees', () => {
    expect(formatMoney(800000, 'INR')).toContain('8,000');
    expect(formatMoney(99, 'INR')).toContain('0.99');
  });
});

describe('clock', () => {
  it('counts down and never goes negative', () => {
    expect(clock(125_000)).toBe('2:05');
    expect(clock(-5_000)).toBe('0:00');
  });
});

describe('errorText', () => {
  const fail = (status: number, error?: unknown) => new HttpErrorResponse({ status, error, headers: new HttpHeaders() });

  it('explains the common failures in plain words', () => {
    expect(errorText(fail(0))).toContain('Cannot reach');
    expect(errorText(fail(401))).toContain('sign in');
    expect(errorText(fail(429))).toContain('Too many');
  });

  it('uses the server\'s own explanation when it gives one', () => {
    expect(errorText(fail(409, { detail: 'A seat is already taken' }))).toBe('A seat is already taken');
    expect(errorText(fail(410, { error: 'This proposal has expired.' }))).toBe('This proposal has expired.');
    expect(errorText(fail(500))).toBe('The request failed (500).');
  });
});

describe('sign-in plumbing', () => {
  beforeEach(() => configureApp());

  it('sends the token to our API and to nobody else', () => {
    TestBed.inject(Store).dispatch(SessionActions.signInSucceeded({ customerId: 'asha', token: 'T0KEN' }));
    const http = TestBed.inject(HttpClient);
    const backend = TestBed.inject(HttpTestingController);

    http.get('/api/events').subscribe();
    http.get('https://elsewhere.example/data').subscribe();

    expect(backend.expectOne('/api/events').request.headers.get('Authorization')).toBe('Bearer T0KEN');
    expect(backend.expectOne('https://elsewhere.example/data').request.headers.has('Authorization')).toBe(false);
  });

  it('sends a signed-out visitor to the sign-in page and remembers where they were going', () => {
    const result = TestBed.runInInjectionContext(() => signedIn({} as never, { url: '/events/42' } as never));

    expect(TestBed.inject(Router).serializeUrl(result as never)).toBe('/signin?returnUrl=%2Fevents%2F42');
  });

  it('lets a signed-in customer through', () => {
    TestBed.inject(Store).dispatch(SessionActions.signInSucceeded({ customerId: 'asha', token: 'T' }));

    expect(TestBed.runInInjectionContext(() => signedIn({} as never, { url: '/events/42' } as never))).toBe(true);
  });
});
