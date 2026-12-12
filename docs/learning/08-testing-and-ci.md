# Day 8: proving it, on every push

## Run it
With the infrastructure started:
```powershell
dotnet test
```
On GitHub the same tests run on every push ([ci.yml](../../.github/workflows/ci.yml)); see the Actions tab.

## Kinds of test here
| Kind | What it uses | Example |
|---|---|---|
| Unit | nothing but the code | a ledger transfer has equal sides |
| Integration | a real database, Redis, RabbitMQ and mail inbox | a paid booking gets tickets |
| End to end | every service, through the gateway | sign in, book, pay, receive one email |

There are no mocks for the database or the broker. Unique indexes, row versions, isolation levels and redelivery are
where the bugs were, and a mock has none of them.

## The two concurrency tests
[PurchaseTests.cs](../../tests/IntegrationTests/PurchaseTests.cs):

1. **100 buyers, one seat:** 1 reservation, 99 refusals, 1 payment, 1 ticket. This shows the Redis gate working.
2. **10 buyers, Redis holds removed:** all ten reach payment. The result is still 1 ticket and 9 refunds. This shows
   that correctness does not depend on Redis.

The second is the more important one. Remove the sold-seat check in `IssueTicketsConsumer` and it fails.

## Testing things that happen later
Most work happens after the request has returned. The tests wait **until** something is true
(`TestBroker.Eventually`) with a time limit, not for a fixed sleep. The exception is proving that nothing happens,
such as no second email: there is nothing to wait for, so they pause.

Each run makes its own databases, RabbitMQ virtual hosts and Redis key names, so runs do not disturb each other or
the app you have running.

## Continuous integration
The workflow starts SQL Server, Redis, RabbitMQ and smtp4dev as containers on GitHub's runner, builds, and tests.
The tests read other server addresses from environment variables, so the same code runs on a laptop and there.

A laptop and CI are not identical: locally it is Windows with LocalDB and Garnet, in CI it is Linux with SQL Server
and Redis. Passing in both is worth more than passing in one.

## Not covered
- No load test yet (k6, later), so nothing here says how fast it is.
- No test stops RabbitMQ, SQL or Redis in the middle of a purchase.
- No deployment: CI only builds and tests.

## Interview questions
- *How do you test a race condition?* Make both sides arrive at once, or hold one side open, then check the end
  state in the database. Then break the safeguard and see the test fail.
- *Why real dependencies instead of mocks?* The guarantees under test belong to them.
- *How do you avoid flaky tests?* Wait for conditions, isolate data per run, and run the suite repeatedly.

## Try this (about 1 hour)
1. Remove the unique index line from `BookingDbContext`, add a migration, run the tests, and read what fails.
2. Push a change that breaks a test on a branch, open a pull request, and read the failure on GitHub.
