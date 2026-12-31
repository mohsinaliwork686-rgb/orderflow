# orderflow

[![ci](https://github.com/mohsinaliwork686-rgb/orderflow/actions/workflows/ci.yml/badge.svg)](https://github.com/mohsinaliwork686-rgb/orderflow/actions/workflows/ci.yml)
[![MIT licence](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)

**An order backend that doesn't lose or double an order when a service dies halfway.** Three small .NET services take
the order, the payment and the stock, and talk through Azure Service Bus.

**Result:** I placed 900 orders while a service was killed every four seconds or so, 73 times in all. None was lost, charged twice
or left half done. The same test with the safeguards switched off found 24 orders charged more than once.

> **Status:** every change is tested with Microsoft's emulator as the broker. On 31 December 2026 it also ran on Azure, with
> the real one, and I deleted it after [the test](#run-it-on-azure). It isn't online now.

## The problem

Saving an order and telling the other services about it are two steps. If the process dies between them, the customer
has an order that nobody will ever process. If the customer's browser gets no answer and tries again, one order becomes
two. And if the payment service takes the money and dies before it says so, the next try takes it again.

## How it works

```
                 topic: orders                      topic: payments
             ┌─ order.placed ───► Payments ─── payment.taken / payment.declined ──┐
 POST ► Orders                                                                    ├──► Orders
             └─ order.placed ───► Stock ────── stock.reserved / stock.rejected ───┘
                                                    topic: stock
```

Both said yes: the order is confirmed. One said no: it is cancelled, and `order.cancelled` tells the other one to give the
money or the stock back. Each service has a database of its own.

**Nothing is lost, because a change and its message are saved together.** A service writes both into its own database in
one transaction (an *outbox*), and a background worker sends the message afterwards. So an order can be taken while the
broker is down: the message waits, and goes out by itself when the broker is back.

**Nothing is done twice, because a message's id is saved together with what the message did** (an *inbox*). A message that
comes again is recognised and dropped. The order's id is also the payment provider's idempotency key, since taking money is
the one step that a database can't roll back.

**A retry from the shop gives back the first order.** Every order needs an `Idempotency-Key`. The same key returns the same
order, also when 20 requests arrive at the same moment. The same key with a different basket is refused.

**Messages can overtake each other.** An order can be cancelled before Payments has even read about it, and then no money is
taken. If a copy had already taken it and was killed before it could save that, it goes back.

**Any number of copies can run.** Each takes its own batch from the outbox with `FOR UPDATE SKIP LOCKED`, and only one
message about the same order is handled at a time.

## Killing it at random

`chaos/` places three orders a second and kills Orders, Payments and Stock in random order with `docker kill`, which gives a
process no chance to finish anything. Afterwards it reads all four databases and compares every order with the
payment provider's own books and with the shelf.

| Run | Kills | Orders | Lost | Doubled | Wrong | Median | 95th percentile |
|---|---|---|---|---|---|---|---|
| Nothing killed | 0 | 300 | 0 | 0 | 0 | 1.1 s | 1.1 s |
| Killing, seed 1 | 24 | 300 | 0 | 0 | 0 | 4.8 s | 32.2 s |
| Killing, seed 2 | 25 | 300 | 0 | 0 | 0 | 5.2 s | 34.3 s |
| Killing, seed 3 | 24 | 300 | 0 | 0 | 0 | 4.2 s | 33.6 s |
| Killing, safeguards off | 24 | 300 | 0 | 24 | 0 | 5.1 s | 32.3 s |

*Lost* is an order that was accepted and never got its answer. *Doubled* was charged twice, or one key became two orders. *Wrong* is an
order that was cancelled and kept the money or the stock, or a product whose count doesn't add up.

- **The last row is there to prove that the test can fail.** It switches off the inbox and the provider's idempotency key.
- **An order takes about a second when nothing breaks,** and that is the pretend payment provider, which takes one second to answer.
- **The slow ones wait for the broker.** It keeps a message for the reader that took it, and hands it to another one only after 30
  seconds.

The broker itself is never killed. The emulator forgets everything when it restarts, so that would test the emulator.

## One order, one trace

A trace is saved with each message in the outbox, so it survives the wait there, and a crash too. In Jaeger you see an order go
through all three services:

![One order in Jaeger: the request to Orders, then Payments and Stock handling it, then Orders again for each answer](docs/images/trace.png)

## When a message keeps failing

It is tried five times in about a minute, and then put aside with the reason. Everything else carries on. A small page shows
these messages and sends them again once the cause is fixed:

![Two failed order.placed messages, each with its error, its order and a button to send it again](docs/images/failed-messages.png)

That page is from a real try: I renamed a table in the payment provider's database, placed two orders, renamed it back and
pressed "Send all again". Both orders were then confirmed and charged once. Their stock, which had been taken a minute
before, was not taken again.

## Run it

You need Docker, with about 2 GB of memory free: Microsoft's Service Bus emulator brings a SQL Server along.

```bash
docker compose up --build --detach
scripts/three-orders.sh
```

The script waits for the services and places three orders: one that works, one over the card's limit and one for more
than is in stock. It checks that each ends as it should, with the money and the stock back where they belong. To place one
yourself:

```bash
curl -i localhost:5090/orders -H "Idempotency-Key: basket-81" -H "Content-Type: application/json" \
  -d '{"lines":[{"sku":"MUG-BLUE","quantity":2},{"sku":"TEA-GREEN","quantity":1}]}'
```

| Address | What is there |
|---|---|
| `localhost:5090` | Orders: `/products`, `POST /orders`, `/orders/{id}` |
| `localhost:5091` | The page for failed messages |
| `localhost:5092` | Payments: `/payments/{orderId}` |
| `localhost:5093` | Stock: `/stock` |
| `localhost:16686` | Jaeger, with a trace for every order |

The page for failed messages and Jaeger have no sign-in, so they are only open to your own machine.

## Run it on Azure

[`infra/`](infra) has everything as Bicep: Service Bus, a small PostgreSQL, and Container Apps with two copies of each
service. You need an Azure subscription, and `az` and `gh` signed in:

```bash
scripts/azure-setup.sh                        # once: lets this repository's workflow deploy to one resource group
gh workflow run azure.yml -f action=deploy    # places three orders at the end to see that it works
gh workflow run azure.yml -f action=delete    # deletes everything again
```

**It has run there once,** on 31 December 2026 ([the deployment](https://github.com/mohsinaliwork686-rgb/orderflow/actions/runs/52953730784)):

- I placed 100 orders from my laptop in Pakistan. All were confirmed, half of them within 1.8 seconds. Inside Azure, an order took
  0.2 seconds from the request until every service was done with it.
- I placed another 100 and restarted all three services meanwhile. All were confirmed, the slowest after 2.8 seconds. This is
  an easier test than [the crash test](#killing-it-at-random), because Azure starts the new copies before it stops the old ones.

How it is set up:

- **No password anywhere.** Each service signs in to the broker and the database with an identity of its own, and the broker
  and the database refuse passwords. GitHub signs in with a token that Azure trusts for this repository only.
- **Each service may do little.** It sends to its own topic and reads its own subscriptions. The workflow can change
  one resource group, and can hand out only the two roles that this takes.
- **The topics come from the emulator's file,** [`servicebus/config.json`](servicebus/config.json), so the two can't drift apart.
- **Only Orders can be reached from outside.** The page for failed messages opens for one address, if you give the workflow
  yours.
- **It costs about 25 US cents an hour** at the list prices for North Europe, so delete it when you are done.

**What is missing for a real shop:** Orders has no sign-in. The three services share one small PostgreSQL server and are all
administrators on it. The number of copies is fixed and doesn't follow the load.

## Tests

You need the .NET 10 SDK and Docker.

```bash
dotnet test --solution Orderflow.slnx
```

They run on a real PostgreSQL and on the real emulator, both started by Testcontainers, because locks and transactions
are what is being tested.

The crash test takes about three minutes and uses the same ports as `docker compose up`, so stop that one first:

```bash
dotnet run --project chaos -- --seconds 100 --seed 1
dotnet run --project chaos -- --seconds 100 --seed 1 --control   # safeguards off: it has to find doubled orders
```

## Licence

MIT
