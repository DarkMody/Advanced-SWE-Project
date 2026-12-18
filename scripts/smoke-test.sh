#!/usr/bin/env bash
# End-to-end check of a running stack: pay a bill through ElectroCo, repeat the request (idempotency),
# and see the SMS and push notifications arrive through Redis and the notifications worker.
# Needs: curl, jq.   scripts/smoke-test.sh
set -euo pipefail

API="${API_URL:-http://localhost:${API_PORT:-8080}}"
command -v jq >/dev/null || { echo "jq is required for the smoke test." >&2; exit 2; }

json() { curl -fsS -H 'Content-Type: application/json' "$@"; }
fail() { echo "SMOKE TEST FAILED: $*" >&2; exit 1; }

phone="010$(( (RANDOM * 32768 + RANDOM) % 90000000 + 10000000 ))"
echo "1. Register customer ${phone}"
profile="$(json -X POST "$API/api/v1/accounts/register" -d "{\"fullName\":\"Smoke Test\",\"phoneNumber\":\"$phone\",\"password\":\"StrongPassword1\"}")"
account="$(jq -r .accountId <<<"$profile")"
user="$(jq -r .userId <<<"$profile")"

echo "2. Top up 500 EGP"
json -X POST "$API/api/v1/accounts/$account/wallet/topups/card" -H "X-User-Id: $user" \
  -d '{"amount":500,"cardNumber":"4111111111114242"}' >/dev/null

service="33333333-3333-3333-3333-333333333301"   # electricity (ElectroCo)
pay() {
  curl -sS -X POST "$API/api/v1/payments" -H 'Content-Type: application/json' -H "X-User-Id: $user" \
    -H "Idempotency-Key: $1" -d "{\"customerAccountId\":\"$account\",\"serviceId\":\"$service\",\"amount\":350,\"fields\":{\"meter_number\":\"12345678\"}}"
}

echo "3. Pay a 350 EGP electricity bill"
key="smoke-$(date +%s)-$RANDOM"
first="$(pay "$key")"
[ "$(jq -r .state <<<"$first")" = "Completed" ] || fail "payment is not Completed: $first"
jq -e '.fee == 2.5' <<<"$first" >/dev/null || fail "unexpected fee: $first"
reference="$(jq -r .paymentReference <<<"$first")"

echo "4. Send the same request again (hard case 1)"
second="$(pay "$key")"
[ "$(jq -r .paymentReference <<<"$second")" = "$reference" ] || fail "the repeat created a second payment: $second"

echo "5. Wait for the notifications (API -> Redis -> worker)"
for _ in $(seq 1 30); do
  history="$(curl -fsS "$API/api/v1/support/payments/$reference" -H 'X-User-Id: aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2' || true)"
  sent="$(jq '[.notifications[]? | select(.status=="Sent")] | length' <<<"${history:-{\}}" 2>/dev/null || echo 0)"
  [ "${sent:-0}" -ge 2 ] && break
  sleep 1
done
[ "${sent:-0}" -ge 2 ] || fail "expected an SMS and a push notification with status Sent, got: ${history:-nothing}"

balance="$(json "$API/api/v1/accounts/$account/wallet" -H "X-User-Id: $user" | jq -r .availableBalance)"
echo "6. Wallet balance is ${balance} EGP (expected 147.5)"
jq -e 'tonumber == 147.5' <<<"$balance" >/dev/null || fail "unexpected balance ${balance}"

echo "SMOKE TEST PASSED (payment ${reference})"
