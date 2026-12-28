# orderflow

[![ci](https://github.com/mohsinaliwork686-rgb/orderflow/actions/workflows/ci.yml/badge.svg)](https://github.com/mohsinaliwork686-rgb/orderflow/actions/workflows/ci.yml)
[![MIT licence](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)

**An order backend that doesn't lose or double an order when a service dies halfway.** Three small .NET services take
the order, the payment and the stock, and talk through Azure Service Bus.

> **Status: in progress.** Day 1 of 4: the orders service and its outbox. Payments, stock and failed messages come next,
> then a test that kills services at random and counts what was lost or doubled. See the
> [implementation plan](docs/IMPLEMENTATION_PLAN.md).

## The problem

Saving an order and telling the other services about it are two steps. If the process dies between them, the customer
has an order that nobody will ever process. And if the customer's browser gets no answer and tries again, one order
becomes two.

## What works today

**An order and its message are saved together.** The orders service writes both into its own database in one
transaction, and a background worker sends the message afterwards. So an order can be taken while the message broker is
down: the message waits in the database, and goes out by itself when the broker is back.

**A retry gives back the first order.** Every order needs an `Idempotency-Key`. The same key returns the same order, also
when 20 requests arrive at the same moment. The same key with a different basket is refused.

**Several copies can run at once.** Each takes its own batch of messages with `FOR UPDATE SKIP LOCKED`. If one dies in the
middle, PostgreSQL frees its messages at once and another copy sends them.

## Run it

You need Docker, with about 2 GB of memory free: Microsoft's Service Bus emulator brings a SQL Server along.

```bash
docker compose up --build

curl localhost:5090/products
curl -i localhost:5090/orders -H "Idempotency-Key: basket-81" -H "Content-Type: application/json" \
  -d '{"lines":[{"sku":"MUG-BLUE","quantity":2},{"sku":"TEA-GREEN","quantity":1}]}'
```

To see an outage, start only the orders service, place a few orders, and then start the broker:

```bash
docker compose up -d orders        # no broker yet; orders are accepted all the same
docker compose up -d servicebus    # ready in about half a minute, and then the waiting messages go out
docker compose logs orders
```

## Tests

You need the .NET 10 SDK and Docker.

```bash
dotnet test --solution Orderflow.slnx
```

They run on a real PostgreSQL and on the real emulator, both started by Testcontainers, because locks and transactions
are what is being tested.

## Licence

MIT
