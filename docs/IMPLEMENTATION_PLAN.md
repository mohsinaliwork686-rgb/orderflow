# Implementation plan — orderflow

> Written Monday 28 December 2026, before any code. Four days of work, shipping Thursday 31 December. What changed and
> why is added at the end of each day, in section 11.

## 1. Problem

A shop takes an order. Then the payment has to be taken and the stock put aside, by two other services. The simple way
is to save the order and call the other two over HTTP. That works until something falls over halfway:

- The order is saved, then the process dies before it tells anyone. The customer has an order nobody will ever process.
- Payments takes the money, then dies before it says so. Someone tries again, and the customer pays twice.
- Stock is down for two minutes, and every order placed in those two minutes fails, though nothing was wrong with them.

`orderflow` is a small order backend where none of these lose or double an order. Three services talk through messages:
an order goes in once, gets processed once, and waits its turn when something is down. The claim is measured, not just
made: a test places orders while it kills the services at random, then counts what was lost and what was doubled.

## 2. Non-goals

- **Not a framework.** MassTransit, Wolverine and NServiceBus do this for real systems, with far more in them. The parts
  are written out here because the point is to show how they work.
- **Not a full shop.** No customers, sign-in, addresses, tax or shipping. A dozen products, one currency, amounts in cents.
- **No real payment provider.** A fake one, with its own ledger, that behaves like a real one where it matters: it's
  outside our database, and it accepts an idempotency key.
- **No promise that a message arrives once.** No broker can promise that when a worker can die at any moment. The promise
  is that a message arriving twice changes nothing the second time.
- **No promise about order.** A message can overtake another one, so every service has to cope with that.
- **No always-on live demo.** It runs with `docker compose up`.
- **Nothing from work:** no code, no names, no designs.

## 3. What it does

```http
POST /orders
Idempotency-Key: 6f1c0f0e-basket-81
{ "lines": [ { "sku": "MUG-BLUE", "quantity": 2 }, { "sku": "TEA-GREEN", "quantity": 1 } ] }

202 Accepted
Location: /orders/019b6500-...
{ "id": "019b6500-...", "status": "pending", "totalCents": 3150, ... }
```

`202`, not `201`, because the answer means "we have your order and won't lose it", not "it's done". `GET /orders/{id}`
then shows it move to `confirmed`, or to `cancelled` with the reason.

```
                 topic: orders                      topic: payments
             ┌─ order.placed ───► Payments ─── payment.taken / payment.declined ──┐
 POST ► Orders                                                                    ├──► Orders
             └─ order.placed ───► Stock ────── stock.reserved / stock.rejected ───┘
                                                    topic: stock

 Both said yes:  the order is confirmed.
 One said no:    the order is cancelled, and order.cancelled tells the other to give the money or the stock back.
```

Each service has its own database, and none reads another's. What they share is the messages.

## 4. The two questions the roadmap left for Monday

### 4a. The emulator or RabbitMQ?

**Microsoft's Service Bus emulator.** I tried it on this 2014 Intel Mac before writing this. It was ready 38 seconds after
`docker compose up`, using about 125 MB, and 840 MB more for the SQL Server it needs. Topics gave each subscription its own
copy, a message given back five times went to the dead-letter queue, and 100 messages went out in 21 ms as one batch, or
826 ms one at a time. So the code that runs locally is the code that runs on Azure, and RabbitMQ would add a second
broker to support for nothing.

Two of its limits shape the design:

- **It forgets everything when it restarts.** So the crash test kills the services, and never the broker. Keeping messages
  through a broker crash is Azure's promise, and I can't test it with the emulator.
- **Ten connections at once** by default. Each service process uses one, so a few copies of each service fit.

### 4b. What does it cost?

**Nothing to build, test or run.** Everything runs in Docker and in GitHub Actions.

On Azure, topics need Service Bus Standard: $0.0134 an hour in West Europe, or $10 for a whole month (Azure's price list,
28 December 2026). Basic is cheaper but has queues only. Container Apps has a free monthly allowance, and the smallest
PostgreSQL server is $0.02 an hour. So the Azure version goes up for a few hours to prove that the files in `infra/`
work, and one command deletes it.

## 5. How nothing gets lost: the outbox

Saving the order and sending the message are two systems, and a crash can come between them. Whichever goes first, one
can happen without the other. So Orders doesn't send anything while it handles the request. It writes the order **and** the
message into its own database, in one transaction: both are saved, or neither is. A background worker then sends what is
in the outbox and marks it sent.

**Several copies of the service can send at once.** A worker takes a batch with `FOR UPDATE SKIP LOCKED`, so the rows it
holds are passed over by the others, not waited for.

**The transaction stays open while the batch is sent.** In `hookline` I did the opposite and used a lease, because an HTTP
call to a stranger's server can hang for a long time. Here it's one call to a broker, which takes milliseconds. In return,
a worker that dies lets go of its rows at once, because PostgreSQL rolls back when the connection drops. With a lease,
those messages would wait until it ran out.

**It can still send a message twice:** the broker has the batch, and the worker dies before it marks the rows. That is the
right way round. A second copy can be recognised by its id; a message that was never sent can't be recognised by anyone.

**No waiting for the next poll.** The worker looks every second, but a new order also wakes it at once. Polling alone would
add half a second on average, at every step.

## 6. How nothing gets doubled

There are three places where one order can turn into two:

| Where | What happens | What stops it |
|---|---|---|
| The shop's page | The answer gets lost, so the browser sends the order again | `Idempotency-Key`: the same key gives back the first order |
| The broker | The worker finishes but dies before saying so, so the message comes again | An inbox: the message's id is saved in the same transaction as its effect |
| The payment provider | The money is taken, then the worker dies before saving that | The order's id goes to the provider as its idempotency key |

**The key is required.** Without one, there's no way to tell a retry from a second order, and guessing is how people get
charged twice. The same key with a different basket is refused with `422`, because one of the two must be a mistake.

**The provider is the hard one.** Taking money is not part of our database transaction and can't be rolled back. So the
fake provider writes to its own ledger, on its own connection, and the crash test counts the charges there and not in our
own table.

## 7. When things go wrong

- **A failure that passes** (a lost connection, a deadlock): the message goes back and is tried again, five times.
- **A message that always fails** goes to the dead-letter queue with the reason. A small page lists those, shows the message
  and why it failed, and sends it again.
- **A "no" is not a failure.** A declined card or an empty shelf is an answer: the message was handled, and the result is
  `payment.declined` or `stock.rejected`.
- **`order.cancelled` can overtake `order.placed`.** Stock says no and the order is cancelled while Payments is still down.
  Payments must then not take the money when it finally reads `order.placed`. So it remembers cancelled orders, even ones
  it has never heard of.
- **Stock takes all lines or none,** always locking products in the same sequence, so two orders can't block each other.

## 8. The result to measure

`chaos/` places orders at a steady rate while it kills a random service (`docker kill`, no chance to clean up) every
few seconds, then waits for things to settle and reads the databases and the provider's ledger:

- **Lost:** orders that got a `202` but never reached `confirmed` or `cancelled`. Target: 0.
- **Doubled:** orders charged twice, stock taken twice, or two orders for one key. Target: 0.
- **Wrong:** cancelled orders that kept the money or the stock, or stock that doesn't add up. Target: 0.
- **Time from order to answer,** with nothing being killed: median and 95th percentile.

**A test that can't fail proves nothing.** So the same run is done with the inbox and the provider's key switched off. It
must find doubled orders, or the zero above means only that the test isn't looking.

## 9. Layout and stack

| Part | Job |
|---|---|
| `src/Orderflow.Messaging` | The messages, the outbox and its worker, the inbox, sending to and reading from Service Bus |
| `src/Orderflow.Orders` | The API, the orders and their status |
| `src/Orderflow.Payments` | Takes and refunds money through the fake provider |
| `src/Orderflow.Stock` | Reserves and releases stock |
| `src/Orderflow.DeadLetters` | The page for failed messages |
| `chaos/` | Places orders, kills services, counts |
| `infra/` | Bicep for every Azure resource |
| `tests/` | One project per service, plus one that talks to the real emulator |

.NET 10, ASP.NET Core minimal APIs, EF Core on PostgreSQL 17, `Azure.Messaging.ServiceBus`, OpenTelemetry with Jaeger,
Bicep, GitHub Actions, Azure Container Apps. Tests use xUnit v3 and Testcontainers: a real PostgreSQL and the real
emulator, no mocked database and no in-memory one, because locks and transactions are what is being tested.

## 10. Build order and tests

**Monday: orders and the outbox**
- An order and its message are saved together or not at all, with the database made to refuse either one.
- The same key gives back the same order, also when 20 requests arrive at once. A different basket gets `422`.
- Prices come from the catalogue, never from the request, and stay as they were when the order was placed.
- Two workers never send the same row at the same time; a worker that dies lets go of its rows at once; a failed send is
  tried again; messages go out in the sequence they were saved.
- On the real emulator: both subscriptions get their copy, with the id, type and order id on it.

**Tuesday: payments, stock and failed messages**
- A message delivered twice changes nothing the second time.
- The provider charged and the worker died before saving: the retry finds the same charge.
- Stock takes all or nothing; many orders for the last item sell it once.
- The order is confirmed when both say yes, in either sequence, and cancelled when one says no, with the other side undone.
- `order.cancelled` before `order.placed` takes no money and no stock.
- A message that always fails is dead-lettered after five tries, shows on the page, and works when sent again after a fix.

**Wednesday: the crash test and tracing**
- The chaos run and its control run, with the numbers saved in `docs/`.
- One order followed through all three services in one trace, across the outbox.

**Thursday: Azure and publishing**
- Bicep for everything, built in CI; a workflow that deploys without a stored password (OIDC).
- The README with the measured result.

### Done means

- [x] Zero lost, zero doubled and zero wrong in the crash test, and a control run that does find doubled orders
- [ ] `docker compose up` runs everything on a clean machine
- [x] CI green: formatting, build, every test, the emulator tests, the images
- [x] `bicep build` passes in CI
- [x] README with the problem, a real result, how to run it, and the non-goals
- [ ] Deployed once, with the three orders placed there

## 11. What changed, day by day

**Monday 28 December.** The orders service, the outbox and the emulator setup are done, and everything on Monday's list is
tested.

- **The emulator slows a sender down, as Azure does.** My first test sent 602 messages at once, and some seemed to be
  missing. None were. After about 1,000 operations in a second, the emulator answers "being throttled, wait 10 seconds",
  and the messages came after the wait. Azure's Standard tier has a similar limit: 1,000 credits a second. By
  [its rules](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-throttling), one order here costs
  about 14: 6 for `order.placed`, which goes to two services, and 4 for each answer. So the ceiling is about 70 orders a
  second, and Wednesday's test has to stay well below it, or it measures the throttling.
- **An order can be taken with no broker at all.** In Docker I placed 21 orders with only the service and its database
  running. All 21 were accepted, and all 21 messages went out by themselves once the broker was started.
- **I broke the code on purpose in 13 ways to see whether the tests notice.** They caught 12. With the wake-up disabled, the
  test for it still passed, because the worker's first look happened to find the message. That test now proves the worker
  has had its look before it saves the next message, and all 13 are caught.
- **One message the broker can never accept would block the ones behind it,** because the outbox keeps its sequence. Orders
  can't write such a message (50 lines at most, so a few KB against a limit of 256), so I left it at that.

**Tuesday 29 December.** Payments, stock, the inbox and the page for failed messages are done. An order goes all the way
through, and everything on Tuesday's list is tested.

- **An inbox alone isn't enough for the two answers.** Payments and Stock often answer in the same moment. Handled side by
  side, each answer finds the other one missing, and nobody confirms the order. So a service handles one message at a time
  for each order, with a PostgreSQL advisory lock that goes away by itself if the process dies.
- **Money can be taken without a trace in our own database.** A copy charges the card and is killed. The broker keeps its
  message locked for 30 seconds, and meanwhile the order can be cancelled for lack of stock. Payments then hears of the
  cancellation first and has nothing on record to give back. So when `order.placed` finally arrives for a cancelled order,
  it asks the provider to give back whatever was taken, which is usually nothing.
- **A message without an amount used to be a message about 0.00.** That is the default when .NET reads JSON. Now a missing
  field makes the message unreadable, and it goes to the page at once, because trying again can't help.
- **Service Bus gives a returned message straight back,** so five tries would be over in a moment. The worker holds on to
  the message between tries instead: 1, 5, 15 and 40 seconds.
- **"Send all again" could have gone on for ever.** A message nobody can read is back on the page a moment after it was sent,
  and the loop would have picked it up again. Now each message goes once per click.
- **One failure I couldn't repeat.** In one run the emulator said that the lock on a failed message was gone, right after
  handing it over. I tried 85 more rounds, 30 of them with the machine under load, and it never came back. Losing a lock is normal
  on a real broker too, so the page now carries on when it happens: the message was already sent, and the worst that
  can follow is one more copy, which is dropped.
- **I broke the code on purpose in 21 ways.** The tests caught 20. An unreadable message was still put aside in the end, but
  only after four tries, and the test let that pass. Another test turned out to prove nothing: it was supposed to show the
  lock on an order, and it passed without the lock, because its own pause stopped the second message. Both are fixed.

**Wednesday 30 December.** The crash test and tracing are done. The numbers are in the README, and the saved results in
[`docs/crash-test`](crash-test).

- **Monday's limit for the emulator was ten times too high.** At 10 orders a second, with nothing being killed, the emulator
  throttled and the median order took 24 seconds. Then I sent it nothing but single messages, at five speeds from 60 to 400 a
  second. It refused after 501 to 952 of them, never earlier, and the fastest and one of the slower runs both stopped at 501. By Azure's rules
  such a send costs two credits, so this looks like 1,000 credits in about ten seconds, where Azure's Standard tier allows
  that every second. I found nothing written about it. It makes about 7 orders a second on the emulator, and the crash test places 3.
- **The first version measured the start and not the crashes.** It opened the shop as soon as the services answered, 15 seconds
  before the broker was awake. The orders that had piled up then hit the limit all at once. Now one order has to go all the
  way through first.
- **Random kills missed the service that matters.** In the first run, Payments was killed once and the other two 13 times. Now
  every service gets its turn, in random order, before one is killed again.
- **Without the safeguards, a retry makes it worse.** Most of the 24 in the control run were charged twice: Payments was killed after
  the charge and before it could save. But in an early run, ten orders were charged six times. Their payment was already
  saved when the message came again, so saving it a second time failed. A failure is tried five times, and each try charged the card again.
- **I broke the audit in 12 ways and the tracing in 5.** The tests caught all of them.

**Thursday 31 December.** The Azure part is written, CI compiles it, and it ran on Azure for a test.

- **Two copies can't start together on an empty server.** In Docker I started two copies of each service at the same moment, three
  times. In one round, all three services lost a copy: both had created the same database, or run the same migration. EF Core
  has a lock of its own for migrations, but it prevented neither. Now a service takes a PostgreSQL advisory lock first, and a test starts
  six copies at once. Without the lock, it fails.
- **No passwords, also not for the database.** The first plan was a password in a secret. A token from the service's own identity
  is one small change, and the tests check it with a real PostgreSQL, which can't tell a token from a password.
- **The services share one server, and each is an administrator there.** That is the price of making their own databases
  when they start. A real shop would have a server for each, or make the databases beforehand.
- **A misspelt property in Bicep is only a warning,** and would show up as a setting that silently isn't there.
  `scripts/check-infra.sh` fails on every warning.
- **The smallest PostgreSQL allows 35 connections.** Two copies with four pools between them get four connections for each pool, and
  each copy handles two messages at a time instead of eight.
- **Messages live for six days in Azure, not one hour.** An hour is the emulator's limit. It must stay below the seven days
  that the inbox remembers a message.
- **The first deployment worked, and took eleven minutes.** 200 orders on the real broker were all confirmed, 100 of them while
  all three services were restarted. Over all 203 orders, with the three that the workflow places, half were done 0.22 seconds after
  the request, inside Azure. Every one can be followed through all three services in one trace.
- **A new account can't use every region.** West Europe refuses a PostgreSQL server for a free account, and North Europe allows it.
- **A message that is sent again can stay on the page.** CI found this one: the broker had taken back its lock, so the message
  was sent but not deleted. Now it is deleted on the second try.
