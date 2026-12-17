# Load test: Kora API

Run on 4 November 2026 with `docs/uat/load_test.py`, against a Release build of the API and a throwaway database (fake payment gateway), on a laptop that was also running a browser, an IDE and other projects (load average 14 to 20). Every virtual user is its own account and its own client IP, the way phones arrive. **These numbers are indicative, not capacity planning**: one machine runs the API, PostgreSQL and the load generator together.

## Final results (after the fixes below)

| Scenario | Load | Result |
|---|---|---|
| Sign-in burst | 150 people sign in at once | 150 / 150 succeeded, median 67 ms, slowest 403 ms |
| Browsing | 150 people for 60 s: search, offers, nearby pharmacies, orders, profile | about 4,500 requests, **0 errors**; search median 4 ms, p95 71 ms |
| Last 20 units | 100 buyers press "Place order" at the same instant | **exactly 20 orders created, 80 told "out of stock", stock left 0, nothing oversold**; median 93 ms |
| Place and pay | 80 customers place an order, pay, and the payment is confirmed | 240 requests, **0 errors**; every order shown as `placed` within 2.1 s |
| Riders online | 60 riders send their position every second for 40 s, and poll for jobs | about 4,700 requests, **0 errors**; location median 7 ms, p95 33 ms |

## What the load test found, and what was done

| # | Finding | Fix |
|---|---|---|
| L1 | **Anonymous reads were throttled per IP at 1 request a second.** Realistic browsing by 60 people behind one address got `429` on more than half of search requests. Nigerian mobile networks put many phones behind one carrier IP, so real users would have hit this | Signed-in people get their own limit; anonymous reads share a bucket per IP five times larger |
| L2 | **The database ran out of connections at 150 users** (`too many clients`): each API instance could take all 100 PostgreSQL connections, and a few requests failed with a 500 | Each instance now keeps at most 30 (`Database__MaxPoolSize`); running out answers `503` with `Retry-After`, not `500` |
| L3 | **Placing and paying an order with 80 people at once stalled for 15 seconds and failed** (`connection pool exhausted`). Three code paths held one database connection open while waiting for another (confirming a payment, starting a payment, and the payment lookup), so under load every connection waited on a connection that none could free | Each path now reads what it needs on a short connection, releases it, and only then calls the next service or Paystack. The same scenario now finishes with no errors |

L2 and L3 would have shown up in production the first busy morning. The stock race, the correctness test that matters most for a pharmacy marketplace, held at every run.

## Reading the numbers

- The API itself is fast: typical reads are 2 to 5 ms. The slowest steps are the ones that write several tables (placing an order: about 100 ms median under 80-way concurrency).
- No test ran long enough to find memory leaks, and none used a real network or a database on another machine. Before launch, repeat with the API and PostgreSQL on separate machines, at the volume you expect on a busy day, for at least an hour.
- Connection budgeting for production is in `backend/docs/PRODUCTION.md`: keep `replicas × MaxPoolSize + 10` below PostgreSQL's `max_connections`, and use PgBouncer beyond about three replicas.

## How to re-run

```bash
createdb healthmarket_load
cd backend
ConnectionStrings__Main="Host=localhost;Database=healthmarket_load;Username=$USER;Command Timeout=300" \
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5182 \
Payments__Gateway=fake Notifications__PushProvider=none Notifications__SmsProvider=log \
dotnet run -c Release --project src/HealthMarket.Api --no-launch-profile
# in another terminal, from the project root
API=http://localhost:5182 PGDATABASE=healthmarket_load python3 docs/uat/load_test.py          # all scenarios
API=http://localhost:5182 PGDATABASE=healthmarket_load python3 docs/uat/load_test.py orders race
```

Results are saved to `docs/uat/load-results.json`.
