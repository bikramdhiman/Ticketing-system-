import { Routes } from '@angular/router';
import { signedIn } from './core/auth';
import { CheckoutComponent } from './features/checkout';
import { EventDetailComponent } from './features/event-detail';
import { EventListComponent } from './features/event-list';
import { QueueComponent } from './features/queue';
import { SignInComponent } from './features/signin';

export const routes: Routes = [
  { path: '', component: EventListComponent, title: 'Events' },
  { path: 'signin', component: SignInComponent, title: 'Sign in' },
  { path: 'events/:id', component: EventDetailComponent, canActivate: [signedIn], title: 'Choose seats' },
  { path: 'queue/:id', component: QueueComponent, canActivate: [signedIn], title: 'Waiting room' },
  { path: 'checkout/:id', component: CheckoutComponent, canActivate: [signedIn], title: 'Checkout' },
  { path: '**', redirectTo: '' },
];
