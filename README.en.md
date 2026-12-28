# Money Transfer API

[![CI](https://github.com/Oguzhancilesiz/money-transfer-api/actions/workflows/ci.yml/badge.svg)](https://github.com/Oguzhancilesiz/money-transfer-api/actions/workflows/ci.yml)

🇹🇷 [Türkçe](README.md)

A small banking API that moves money between accounts. It has few features, but it handles the hard part of moving money properly: if the same request arrives twice, if fifty requests arrive at once, or if the connection drops halfway, no money is lost or created.

**.NET 10 · ASP.NET Core Minimal API · EF Core · SQL Server 2022 · Docker · xUnit · Testcontainers**

> This is a portfolio project. It is not connected to a real bank and contains no real data. The bank code `99999` in the IBANs is made up.

## Which problems does it solve, and how?

| Problem | Solution |
|---|---|
| The client gets no answer, sends the request again, and the money goes out twice | Every money movement needs an `Idempotency-Key`. The key is stored in the same row and the same transaction as the transfer, and a unique index makes a second row impossible. A repeated request gets the first answer. |
| Two requests at the same time spend the same balance | Both accounts are locked with `UPDLOCK`. The balance and the daily limit are checked under the lock. |
| A→B and B→A at the same time deadlock | Locks are always taken in the same order (by account id). |
| A balance changes and nobody can tell why | Double-entry ledger: each transfer writes two rows that add up to zero. Each row also stores the balance after it. |
| Someone changes history | The ledger is append-only. A database trigger blocks `UPDATE` and `DELETE`. Mistakes are corrected with a reversal. |
| A bug in the code overdraws an account | A `CHECK` constraint in the database is the last line of defence. |
| The connection drops during `COMMIT` and the result is unknown | The operation is retried automatically. If the first attempt succeeded, the retry finds the key and the money does not move again. |

## How does a transfer work?

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant D as SQL Server
    C->>A: POST /transfers + Idempotency-Key
    A->>D: Was this key used before?
    Note over A,D: If so, the first answer is returned
    A->>D: BEGIN TRANSACTION
    A->>D: Lock both accounts in a fixed order (UPDLOCK)
    A->>D: Check the key again under the lock
    A->>A: Rules: status, currency, limits, balance
    A->>D: Transfer + 2 ledger rows + new balances
    A->>D: COMMIT
    A->>C: 201 Created
```

Rejected requests (insufficient funds, for example) are stored too, with the reason. A request retried with the same key does not suddenly go through because money arrived later; the customer has to send a new one.

## Run it

You need Docker, curl and jq.

```bash
cp .env.example .env        # put a password of your choice in it
docker compose up --build -d
./demo.sh                   # shows the whole flow end to end
```

Demo page to click through (in Turkish): <http://localhost:8080> · API documentation: <http://localhost:8080/docs>

Part of the output of `demo.sh`. The same request is sent three times and the money moves once:

```text
3. Ayşe sends 250.50 TRY to Mehmet, three times with the same idempotency key
{"id":"01a2bd47-4397-7a83-a9c2-9ad9a0d6d081","status":"Completed","amount":250.50}
{"id":"01a2bd47-4397-7a83-a9c2-9ad9a0d6d081","status":"Completed","amount":250.50}
{"id":"01a2bd47-4397-7a83-a9c2-9ad9a0d6d081","status":"Completed","amount":250.50}

4. The money moved once
Ayşe: 749.50
```

## Endpoints

| Method | Path | Role | Description |
|---|---|---|---|
| POST | `/api/v1/accounts` | customer | Open an account with a new IBAN |
| GET | `/api/v1/accounts` | customer | My accounts |
| GET | `/api/v1/accounts/{id}` | customer | Account and balance |
| GET | `/api/v1/accounts/{id}/statement` | customer | Account history, paged |
| POST | `/api/v1/transfers` 🔑 | customer | Send money to an IBAN |
| GET | `/api/v1/transfers/{id}` | both parties, staff | Transfer details |
| POST | `/api/v1/accounts/{id}/deposits` 🔑 | teller | Cash deposit |
| POST | `/api/v1/transfers/{id}/reversal` 🔑 | teller | Reverse a transfer |
| PUT | `/api/v1/accounts/{id}/status` | teller | Freeze or unfreeze an account |
| GET | `/api/v1/reconciliation` | auditor | Compare every balance with the ledger |
| GET | `/health/live`, `/health/ready` | anyone | Health checks |

🔑 Needs an `Idempotency-Key` header. Errors use RFC 9457 `problem+json` and carry a stable `code` such as `insufficient_funds`.

## Tests

```bash
dotnet test
```

The integration tests run against a **real SQL Server**, started with Testcontainers. In-memory databases have no locks, so they cannot prove anything about concurrency. Highlights:

- 50 parallel transfers of 100 TRY from an account with 1,000 TRY: exactly 10 succeed and the balance is 0.
- 30 parallel requests with the same key: one transfer, 30 identical answers.
- 100 parallel transfers in opposite directions: 0 deadlocks according to SQL Server's own counter.
- 300 random transfers between 5 accounts: the total does not change and the reconciliation is clean.

I also checked that the tests really catch the bugs: without `UPDLOCK`, 4 of the 6 concurrency tests fail; without the lock order, 2 fail.

## Security

- JWT authentication and role-based authorization. A customer who asks for someone else's account gets `404`, so they do not even learn that it exists.
- No passwords or keys in the repository. In production the application refuses to start without `Jwt:SigningKey`.
- No IBANs, amounts or customer data in the logs, only record ids. One exception: freezing an account is logged with the id of the staff member.
- Request limit per user, 16 KB body limit, non-root container user.
- A NuGet package with a known vulnerability fails the build.

`/dev/token` only exists in Development and stands in for the bank's identity provider.

## Code structure

```text
src/MoneyTransfer.Domain          Rules: account, transfer, ledger, limits, IBAN. Depends on no package.
src/MoneyTransfer.Infrastructure  Transactions and locking (TransferService), database model, reconciliation
src/MoneyTransfer.Api             HTTP endpoints, authentication, error format
tests/                            Unit and integration tests
```

[`TransferService.cs`](src/MoneyTransfer.Infrastructure/TransferService.cs) is a good place to start reading.

## Trade-offs and limits

- **Pessimistic locking:** on a busy account, optimistic locking produces constant conflicts and retries. Here requests wait briefly in line.
- **The balance is also stored on the account row:** adding up the ledger every time is slow. The reconciliation endpoint proves that the two agree.
- **The cash account is a bottleneck:** all cash deposits lock one cash account per currency. At scale it would be split by branch.
- **Out of scope:** FAST/EFT and other banks, currency conversion, fees, notifications. Production would also need a corporate identity provider, a least-privilege database user, metrics and a tamper-proof audit log.

## License

[MIT](LICENSE)
