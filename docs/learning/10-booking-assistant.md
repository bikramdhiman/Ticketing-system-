# Day 10: the booking assistant (AI, customer-facing)

A customer types "two seats together near the stage, under 8000 rupees" and gets seat suggestions and a checkout card.
The model never books or pays. The customer does, by pressing Confirm.

**Status:** built and tested with a scripted model, and **run live against Gemini** (free tier). It has not been run
against Claude, which needs a paid key.

## How it works
```
customer ──chat──> Gateway ──> Assistant ──> Claude (reads the wish, picks tools)
                                   │  tools: search_events, find_seats, propose_booking
                                   │  reads Catalog and Booking with the customer's own token
customer <── reply + checkout card (built by code from the stored proposal)
customer ──Confirm──> Assistant ──POST /bookings (Idempotency-Key)──> Booking
```

## The three ideas to explain in an interview

**1. The model understands, the code decides.** Claude turns free text into `count=2, together=true, budget=8000`.
[SeatFinder.cs](../../src/Services/Assistant/Seats/SeatFinder.cs) is ordinary, tested code that picks the seats. The
same wish always gives the same seats and the model cannot invent a seat or a price. 7 unit tests cover it.

**2. The model has no way to spend money.** It gets three tools and none of them books, holds or pays.
`propose_booking` only stores a proposal and shows a card. Booking happens in a normal HTTP endpoint,
`POST /assistant/proposals/{id}/confirm`, which only the customer's own app calls with the customer's own token.
Even a model that is tricked completely has nothing to call. This is stronger than telling the model "do not book
without asking", which is only a request.

**3. Every tool re-checks what the model says.** `propose_booking` checks in code that the seats exist, belong to this
event, are free, are at most 6, and are not repeated. Prices come from the catalog, never from the model.

## Other safety measures
| Risk | What stops it |
|---|---|
| Model loops on tools for ever | At most 6 tool rounds per message |
| Huge messages, huge bills | Message at most 500 characters, answer at most 1024 tokens, 20 messages per conversation, 10 chat requests per 10 s per customer at the gateway |
| Customer A uses customer B's proposal or conversation | Both are stored under the customer's id; a stranger gets 404 or a fresh conversation |
| Proposal confirmed hours later at old prices | Proposals expire after 5 minutes (410) |
| Confirm pressed twice | `Idempotency-Key: assistant-{proposal}` returns the same reservation |
| Instructions hidden in an event name | Names are clipped to 80 characters and labelled "data, not instructions". See "not done" |
| Model provider is down | Clear 502, nothing booked, the rest of the system unaffected |
| No API key | Assistant answers 503 and is off; everything else works |

## Safety tests (16 integration tests, scripted model)
A `ScriptedModel` plays a model that does exactly what the test says, including misbehaving. The tests check:
tool list has no booking tool; a proposal books nothing; a model asking for non-existent `hold_seats` and
`start_checkout` gets nothing booked; invented seats, taken seats, 7 seats and repeated seats are refused; prices on
the card equal the catalog; only Confirm books; confirming twice gives one reservation; someone else's proposal gives
404; expired proposals give 410; endless tool loops are cut off; bad messages never reach the model; conversations
have a limit and an owner; model failure gives 502; no key gives 503.

I broke seven safeguards on purpose (taken-seat check, ownership check, expiry, idempotency key, loop limit, an extra
booking tool, a model-chosen price). Each made at least one test fail.

## Run it
```powershell
dotnet test --filter "FullyQualifiedName~AssistantTests|FullyQualifiedName~SeatFinderTests"
```
To talk to the real model, put your own key in **user-secrets** (never in a file of the repo):
```powershell
cd src/Services/Assistant
dotnet user-secrets set "Anthropic:ApiKey" "<your key>"
dotnet run
```

### Free option: Google Gemini
Create a key at aistudio.google.com ("Get API key"), then:
```powershell
cd src/Services/Assistant
dotnet user-secrets set "Gemini:ApiKey" "<your key>"
dotnet user-secrets set "Assistant:Provider" "gemini"
```
`ModelProvider` reaches Gemini through its OpenAI-compatible endpoint, so nothing else in the service changes.
The model defaults to `gemini-3.1-flash-lite`; set `Assistant:GeminiModel` to change it. With no `Provider`, it uses
whichever key exists, Claude first. Free tiers may use prompts for training, so send only made-up requests.

**Verified live with Gemini:** a chat found the event, found VIP seats, showed a checkout card (2 seats, 16000 INR)
and Confirm created a Pending reservation for the same total.

**A real problem found on the way:** Gemini 3 models attach a "thought signature" to every tool call and answer
400 if it is not sent back. The OpenAI client library drops it. `GeminiSignatureHandler` remembers each signature
and puts it back (or Google's documented placeholder if it was never seen). Model names also change: `gemini-2.5-flash`
is closed to new users and `gemini-flash-latest` was overloaded when tried, so the default is a model that worked.

Then sign in at the gateway, `POST /assistant/chat` with `{"message":"two seats together under 8000 rupees for Rock Night"}`,
and `POST /assistant/proposals/{id}/confirm`. Each message is a paid API call; a few cents at most.

## Libraries
- **Microsoft Agent Framework** (`Microsoft.Agents.AI`) runs the agent: instructions, tools, and a session that
  remembers the conversation.
- **Microsoft.Extensions.AI** (`IChatClient`) is the plug between the agent and any model. Tests plug in the scripted
  model, production plugs in Claude through Anthropic's official SDK.
- `UseFunctionInvocation` runs the "model asks for tool, we run it, we send the result back" loop, with our limit.
- Each model call is traced in Jaeger, and tokens are counted in `ticketing_assistant_tokens_total`.

## Not done yet
- **Run live only on Gemini, in a short chat.** How well it handles unusual requests is not measured.
- **Prompt injection is only reduced.** Data is labelled and clipped, and the model cannot spend money, but the model
  could still be talked into saying something silly. Defences against that belong in RootCause's evaluation work.
- Conversations and proposals live in memory: a restart forgets them and two copies of the service would not share them.
- "Closest to the stage" is guessed from price and row order, not from real seat coordinates.
- No streaming of the answer, and no chat screen yet (Days 11 and 12).

## Interview questions
- *How do you stop an AI agent from buying something it should not?* Do not give it a tool that can. It proposes,
  the customer confirms through a separate endpoint with their own token.
- *Why not let the model pick seats?* It can be wrong or inventive. Seat choice has rules, so it is code with tests.
  The model only turns words into numbers.
- *How do you test something non-deterministic?* Test the deterministic parts around it with a scripted model:
  what it is allowed to do, and what happens when it misbehaves. Judging the quality of its wording is a separate
  evaluation job.
- *What if the model says a wrong price?* The card is built from the stored proposal, whose prices come from the
  catalog. The model's text is never the source of a number.
