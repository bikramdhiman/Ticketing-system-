# Days 11 and 12: the Angular app and the chat with a seat map

A customer can browse events, pick seats on a map, hold them and watch the payment finish. A chat panel lets them
ask the assistant instead: the answer comes with a small seat map and a checkout card, and nothing is booked until
they press Confirm.

## Run it
Start the backend (`./scripts/start-infra.ps1`, then the services, including Assistant on 5007), then:
```powershell
cd frontend
npm install
npm start
```
Open http://localhost:4200. Sign in with any simple name. For the assistant, put a key in user-secrets first
(see [the Day 10 note](10-booking-assistant.md)).

## The screens
| Address | What it does |
|---|---|
| `/` | Event list, public |
| `/signin` | Development sign-in: any name gets a token from the gateway |
| `/events/:id` | Seat map, your selection and total, **Hold seats and pay** |
| `/checkout/:id` | Follows the reservation: paying, then booked, failed, cancelled or expired. Cancel while pending |
| chat panel | Any page, once signed in |

Pages that need a customer use a route guard: signed-out visitors go to `/signin` and come back afterwards.

## NgRx in one page
NgRx keeps all state in one **store**. Nothing changes it directly: a component **dispatches an action** ("the
customer clicked seat 4"), a **reducer** produces the new state, and components read it through **selectors** as
signals. Anything that talks to the network is an **effect**: it listens for an action, calls the API, and dispatches
a new action with the result.

Four slices, each a file in `src/app/store/`:

| Slice | Holds | Effects |
|---|---|---|
| `session` | who is signed in, the token (kept in the tab's sessionStorage) | sign in, sign out |
| `events` | event list, seat maps and taken seats by event | load events, load a seat map |
| `booking` | chosen seats, the reservation, its payment | hold, follow until finished, cancel |
| `assistant` | chat messages, conversation id, confirming | send, load the map for a proposal, confirm |

**Why a store at all?** Two screens need the same thing: the event page and the chat card both draw the same seat
map, and a chat Confirm must open the same checkout a manual hold opens. One store means one copy and one place that
changes it. For a one-page app it would be too much; here it earns its place.

**RxJS choices that matter in an interview**
- `exhaustMap` on **hold**: while one hold is in flight, more clicks are ignored. Without it a double click sends
  two requests.
- `switchMap` + `timer` on **track**: poll every 1.5 s, and a new reservation cancels the old polling. It stops
  itself when the reservation is no longer Pending (`takeWhile` with the last value included).
- `mergeMap` on **seat maps**: different events load side by side.

## How the chat fits
1. The customer sends a message. `POST /assistant/chat` returns text and, sometimes, a **proposal**.
2. A proposal becomes a **card**: a small seat map (the same `SeatMapComponent`, switched to compact and
   look-only) with the suggested seats highlighted, the seats with prices, the total, and a button.
3. The same seats are highlighted on the big map behind the chat, with "Select them".
4. **Confirm** is a normal button click that sends `POST /assistant/proposals/{id}/confirm`. The result is a
   reservation, and the app opens the checkout page.

The card is built from the proposal the server stored. It never uses the assistant's sentences for a price or a seat.
A suggestion expires after 5 minutes and the card stops offering Confirm.

## Tests (27, Vitest, no browser)
- **Store:** seat selection and the 6-seat limit, clearing after a hold, per-event seat maps, chat order, chat wiped on
  sign-out.
- **Effects, with a fake network:** a hold sends an `Idempotency-Key` and only **one** request however often the button
  is pressed; a failed hold shows the server's reason and reloads the seats.
- **Seat map:** taken, selected, suggested and free look and read differently (screen-reader labels); a taken seat
  cannot be clicked; a look-only map cannot be clicked at all.
- **Chat:** the card shows highlighted seats and the right total, and **no booking or confirm request is made until
  the button is pressed**; Confirm sends exactly one request; an expired suggestion has no Confirm button; failures
  are shown; the conversation id is sent back.
- **Plumbing:** the token goes to our API and to nobody else; the guard redirects with a return address.

I broke four things on purpose and each made a test fail: allow a double hold, drop the idempotency key, make the app
confirm by itself, and send the token to every address.

## Checked live
In a real browser with the real backend and Gemini: signed in, reached the seat page after the guard redirect,
asked for two seats under 8000 rupees, got a card with VIP A4 and A5 highlighted (total 16,000), pressed Confirm, saw
"Paying for your seats…" with a hold countdown, then "You are booked!". A page reload kept the sign-in, and the sold
seats showed as taken. A manual hold of VIP B2 and B3 worked the same way.

## Not done yet
- **No live seat updates.** Taken seats change only on load, on Refresh, or after a failed hold. Day 13 (SignalR)
  would push changes.
- **Dev-only sign-in** and the token lives in the tab's sessionStorage, which is readable by script on the page. A real
  identity provider would use secure cookies.
- **No ticket page.** After "You are booked!" there is no ticket list yet.
- **Development server only**: no production hosting, and no browser-level (Playwright) tests.
- **Layout is basic**: it works on a narrow screen but has not had a design pass.
- The chat shows plain text; the assistant's markdown is not rendered.

## Interview questions
- *Why NgRx and not just services with signals?* Several screens share one source of truth and one set of side
  effects. The cost is boilerplate, so I would not use it for a small app.
- *How do you stop a double click from booking twice?* Two layers: `exhaustMap` in the effect ignores the second
  click, and an `Idempotency-Key` makes the server return the same reservation if a retry gets through anyway.
- *How do you make sure the AI cannot spend money from the UI?* The assistant has no booking tool. The card only
  triggers a separate confirm endpoint when the customer clicks, and a test proves no confirm request is sent
  before the click.
- *Why does the checkout page poll?* Payment and ticket issuing happen in the background through a saga. Polling every
  1.5 seconds is simple; SignalR (Day 13) would push instead.
