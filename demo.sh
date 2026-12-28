#!/usr/bin/env bash
# Walks through the API: two customers, a deposit, a transfer, a retry, a reversal and the reconciliation.
# Needs curl and jq. Start the API first: docker compose up --build
set -euo pipefail

url=${1:-http://localhost:8080}

curl --silent --fail --retry 60 --retry-delay 1 --retry-all-errors --output /dev/null "$url/health/ready"

token() {
  curl -sf "$url/dev/token" --json "{\"userId\":\"$1\",\"role\":\"$2\"}" | jq -r .accessToken
}

# call TOKEN METHOD PATH [BODY] [IDEMPOTENCY_KEY]
call() {
  curl -s -X "$2" "$url/api/v1$3" -H "Authorization: Bearer $1" -H "Content-Type: application/json" \
    ${4:+--data "$4"} ${5:+-H "Idempotency-Key: $5"}
}

step() { printf '\n\033[1m%s\033[0m\n' "$*"; }

run=$(date +%s)
ayse=$(token "ayse-$run" customer)
mehmet=$(token "mehmet-$run" customer)
teller=$(token teller-1 teller)
auditor=$(token auditor-1 auditor)

step "1. Ayşe and Mehmet open an account"
from=$(call "$ayse" POST /accounts '{"currency":"TRY"}')
to=$(call "$mehmet" POST /accounts '{"currency":"TRY"}')
jq -c '{iban, balance}' <<<"$from $to"
from_id=$(jq -r .id <<<"$from")
to_iban=$(jq -r .iban <<<"$to")

step "2. A teller deposits 1,000 TRY for Ayşe"
call "$teller" POST "/accounts/$from_id/deposits" '{"amount":1000}' "deposit-$run" | jq -c '{type, status, amount}'

step "3. Ayşe sends 250.50 TRY to Mehmet, three times with the same idempotency key"
body="{\"fromAccountId\":\"$from_id\",\"toIban\":\"$to_iban\",\"amount\":250.50,\"currency\":\"TRY\",\"description\":\"Rent\"}"
for _ in 1 2 3; do
  transfer=$(call "$ayse" POST /transfers "$body" "transfer-$run")
  jq -c '{id, status, amount}' <<<"$transfer"
done
transfer_id=$(jq -r .id <<<"$transfer")

step "4. The money moved once"
balance=$(call "$ayse" GET "/accounts/$from_id" | jq .balance)
echo "Ayşe: $balance"
[[ $(jq -n "$balance == 749.5") == true ]]

step "5. Too much money is refused"
call "$ayse" POST /transfers "${body/250.50/9999}" "too-much-$run" | jq -c '{status, code, detail}'

step "6. A teller reverses the transfer"
call "$teller" POST "/transfers/$transfer_id/reversal" '{"reason":"Wrong IBAN"}' "reversal-$run" | jq -c '{type, status, amount}'

step "7. Ayşe's statement"
call "$ayse" GET "/accounts/$from_id/statement" | jq -c '.lines[] | {type, amount, balanceAfter, description}'

step "8. An auditor compares every balance with the ledger"
report=$(call "$auditor" GET /reconciliation)
jq -c . <<<"$report"
[[ $(jq .isBalanced <<<"$report") == true ]]
