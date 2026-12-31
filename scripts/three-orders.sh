#!/usr/bin/env bash
# Places three orders on a running "docker compose up" and checks how each one ends:
#   - one that works,
#   - one over the card's limit, whose stock has to come back,
#   - one for more than is in stock, whose money has to come back.
#
# With an address, it checks the orders service there: scripts/three-orders.sh https://orders.example.com
# In Azure the other two can't be reached from outside, so there it only sees how each order ends.
set -euo pipefail

orders=${1:-http://localhost:5090}
payments=http://localhost:5092
stock=http://localhost:5093

# Tries a command every second until it works.
wait_for() {
  local what=$1 tries=120
  shift
  until "$@"; do
    ((tries-- > 0)) || { echo "gave up waiting for: $what" >&2; exit 1; }
    sleep 1
  done
}

is_up() { curl --silent --fail "$1/health" >/dev/null; }
available() { curl --silent --fail "$stock/stock" | sed -E "s/.*\"sku\":\"$1\",\"available\":([0-9]+).*/\1/"; }
has_left() { [[ $(available "$1") == "$2" ]]; }
field() { sed -E "s/.*\"$1\":\"([^\"]*)\".*/\1/"; }
order_is() { [[ $(curl --silent --fail "$orders/orders/$1" | field status) == "$2" ]]; }
payment_is() { [[ $(curl --silent --fail "$payments/payments/$1" | field status) == "$2" ]]; }

# place SKU QUANTITY prints the new order's id.
place() {
  curl --silent --show-error --fail "$orders/orders" \
    --header "Idempotency-Key: $RANDOM-$RANDOM-$RANDOM" --header "Content-Type: application/json" \
    --data "{\"lines\":[{\"sku\":\"$1\",\"quantity\":$2}]}" | field id
}

if (($# > 0)); then
  wait_for "$orders" is_up "$orders"
  good=$(place MUG-BLUE 2)
  too_expensive=$(place KETTLE-STEEL 16)
  too_many=$(place GRINDER-HAND 12) # There were 5 to begin with, and 12 are still under the card's limit.
  wait_for "the good order to be confirmed" order_is "$good" confirmed
  wait_for "the order over the limit to be cancelled" order_is "$too_expensive" cancelled
  wait_for "the order for too many to be cancelled" order_is "$too_many" cancelled
  echo "ok: one order is confirmed, and the two that can't be are cancelled"
  exit
fi

for service in "$orders" "$payments" "$stock"; do
  wait_for "$service" is_up "$service"
done

mugs=$(available MUG-BLUE) kettles=$(available KETTLE-STEEL) grinders=$(available GRINDER-HAND)

good=$(place MUG-BLUE 2)
too_expensive=$(place KETTLE-STEEL 16)
too_many=$(place GRINDER-HAND $((grinders + 1)))

wait_for "the good order to be confirmed" order_is "$good" confirmed
wait_for "its payment" payment_is "$good" taken
wait_for "its two mugs to be put aside" has_left MUG-BLUE $((mugs - 2))
echo "ok: a good order is confirmed, paid and its stock put aside"

wait_for "the order over the limit to be cancelled" order_is "$too_expensive" cancelled
wait_for "its payment to be declined" payment_is "$too_expensive" declined
wait_for "its kettles to come back" has_left KETTLE-STEEL "$kettles"
echo "ok: an order over the card's limit is cancelled, and its stock is back"

wait_for "the order for too many to be cancelled" order_is "$too_many" cancelled
wait_for "its money to be given back" payment_is "$too_many" refunded
wait_for "the grinders to be untouched" has_left GRINDER-HAND "$grinders"
echo "ok: an order for more than is in stock is cancelled, and its money is back"
