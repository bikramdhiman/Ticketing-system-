import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, isDevMode, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { provideEffects } from '@ngrx/effects';
import { provideState, provideStore } from '@ngrx/store';
import { provideStoreDevtools } from '@ngrx/store-devtools';
import { routes } from './app.routes';
import { authInterceptor } from './core/auth';
import { assistantEffects, assistantFeature } from './store/assistant';
import { bookingEffects, bookingFeature } from './store/booking';
import { eventsEffects, eventsFeature } from './store/events';
import { queueEffects, queueFeature } from './store/queue';
import { sessionEffects, sessionFeature } from './store/session';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(withInterceptors([authInterceptor])),
    provideStore(),
    provideState(sessionFeature),
    provideState(eventsFeature),
    provideState(bookingFeature),
    provideState(assistantFeature),
    provideState(queueFeature),
    provideEffects(sessionEffects, eventsEffects, bookingEffects, assistantEffects, queueEffects),
    provideStoreDevtools({ maxAge: 30, logOnly: !isDevMode() }),
  ],
};
