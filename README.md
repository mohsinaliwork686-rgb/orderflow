# orderflow

[![ci](https://github.com/mohsinaliwork686-rgb/orderflow/actions/workflows/ci.yml/badge.svg)](https://github.com/mohsinaliwork686-rgb/orderflow/actions/workflows/ci.yml)
[![MIT licence](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)

**An order backend that doesn't lose or double an order when a service dies halfway.** Three small .NET services take
the order, the payment and the stock, and talk through Azure Service Bus.

> **Status: in progress.** Day 2 of 4: an order now goes all the way through payment and stock, and back if one of them says
> no. Next is a test that kills services at random and counts what was lost or doubled. See the
> [implementation plan](docs/IMPLEMENTATION_PLAN.md).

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

The page for failed messages has no sign-in, so it is only open to your own machine.

## Tests

You need the .NET 10 SDK and Docker.

```bash
dotnet test --solution Orderflow.slnx
```

They run on a real PostgreSQL and on the real emulator, both started by Testcontainers, because locks and transactions
are what is being tested.

## Licence

MIT
