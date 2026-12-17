# UAT toolkit

| File | What it is |
|---|---|
| `UAT-report.md` | Results and open findings from the 3 November 2026 run |
| `uat_api.py` | Black-box API journeys across customer, pharmacist, rider, doctor, lab and admin (about 264 steps) |
| `LOAD-TEST.md`, `load_test.py` | Load test (sign-in burst, browsing, the stock race, place-and-pay, riders online): results, what it found, how to re-run |
| `SECURITY-ASSESSMENT.md`, `security_check.py` | Automated security checks over every API route, plus the list to hand an independent tester |
| `real_paystack_cards.py` | Real-Paystack check of saved cards and refill charging (needs one person to pay a test checkout) |
| `build_web.sh` | Builds the six apps for the web against the UAT API into `app/build/uat/<app>` |
| `spa_server.py` | Serves a Flutter web build with single-page routing |

## Run it

1. A scratch database and the API (fake payment gateway, higher OTP limit so many sign-ins are allowed):

```bash
createdb healthmarket_uat
cd backend
ConnectionStrings__Main="Host=localhost;Database=healthmarket_uat;Username=$USER;Command Timeout=300" \
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5181 \
Payments__Gateway=fake Notifications__PushProvider=none Notifications__SmsProvider=log \
RateLimits__OtpPerMinute=100 dotnet run --project src/HealthMarket.Api --no-launch-profile
```

2. The journeys (all of them, or name some: `j_auth j_order j_consult`):

```bash
API=http://localhost:5181 PGDATABASE=healthmarket_uat python3 docs/uat/uat_api.py
```

Results print as PASS / FAIL and are saved to `docs/uat/last-run.json`.

3. The apps in a browser:

```bash
docs/uat/build_web.sh
python3 docs/uat/spa_server.py app/build/uat/patient 8081   # rider 8082, admin 8083, doctor 8084, lab 8085 (partner needs a port in the API's Cors:Origins; add one with Cors__Origins__8=http://localhost:8086)
```

Seeded accounts (OTP is always `123456` in development): admin `+2348000000001`, Wuse Care pharmacist `+2348000000002`, doctor `+2348000000011`, lab `+2348000000021`. The script creates customers and riders itself.

The script touches the database directly only for steps marked `SETUP`. Never point it at a database you care about.
