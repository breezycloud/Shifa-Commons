#!/usr/bin/env python3
"""
Real-Paystack check of saved cards and refill charging. Needs the dev API (`backend/run-dev.sh`, port 5180, your test keys)
and one person on Paystack's checkout page, because card details are never typed by a script.

  1. Prepare a checkout that saves the card:

         python3 docs/uat/real_paystack_cards.py prepare

     Open the printed link, pay with Paystack's test card (4084 0840 8408 4081, any future date, CVV 408, PIN 0000, OTP 123456).

  2. Then run the refill check, which uses the card you just saved:

         python3 docs/uat/real_paystack_cards.py refill

     It lists the saved card, makes a monthly refill plan on it, moves the plan's due date to today, waits for the refill
     worker to charge the card through Paystack, and checks the order, payment and ledger.
"""
import json, os, subprocess, sys, time, urllib.error, urllib.request

API = os.environ.get("API", "http://localhost:5180").rstrip("/") + "/api/v1"
DB = os.environ.get("PGDATABASE", "healthmarket_dev")
PHONE = "+2348039990100"           # a fixed test customer, so "refill" finds the card "prepare" saved
WUSE, PARA = "0190a001-0000-7000-8000-000000000001", "0190a002-0000-7000-8000-000000000001"


def sql(q):
    return subprocess.run(["psql", "-d", DB, "-tAc", q], capture_output=True, text=True, check=True).stdout.strip()


def call(method, path, body=None, tok=None, key=None):
    h = {}
    data = None
    if body is not None:
        data, h["content-type"] = json.dumps(body).encode(), "application/json"
    if tok:
        h["authorization"] = "Bearer " + tok
    if key:
        h["Idempotency-Key"] = key
    try:
        with urllib.request.urlopen(urllib.request.Request(API + path, method=method, data=data, headers=h), timeout=60) as r:
            raw = r.read()
            return r.status, (json.loads(raw) if raw else None)
    except urllib.error.HTTPError as e:
        raw = e.read()
        try:
            return e.code, json.loads(raw)
        except ValueError:
            return e.code, raw[:200]


def login():
    for _ in range(6):
        s, c = call("POST", "/auth/otp/request", {"phone": PHONE})
        if s == 202:
            break
        time.sleep(16)   # a resend cool-down
    else:
        sys.exit(f"could not request a code: {s} {c}")
    s, t = call("POST", "/auth/otp/verify", {"challengeId": c["challengeId"], "phone": PHONE, "code": "123456"})
    return t["accessToken"]


def check(label, ok, detail=""):
    print(f"  {'PASS' if ok else 'FAIL'}  {label}" + (f"  [{detail}]" if detail and not ok else ""))
    return ok


def prepare():
    tok = login()
    sql("UPDATE pharmacy.listing SET stock_qty = greatest(stock_qty, 100) WHERE pharmacy_id = '%s' AND product_id = '%s'" % (WUSE, PARA))
    s, o = call("POST", "/orders", {"pharmacyId": WUSE, "items": [{"productId": PARA, "qty": 1}], "fulfilment": "pickup"}, tok, key=f"cards-{int(time.time())}")
    if s != 201:
        sys.exit(f"could not place the order: {s} {o}")
    s, p = call("POST", f"/orders/{o['id']}/pay", {"saveCard": True}, tok, key=f"cards-pay-{int(time.time())}")
    if s != 200:
        sys.exit(f"could not start the payment: {s} {p}")
    print("Open this link and pay with the Paystack test card, leaving 'save card' ticked:\n\n  " + p["authorizationUrl"] + "\n")
    print("Then run:  python3 docs/uat/real_paystack_cards.py refill")


def refill():
    tok = login()
    print("\n== Saved card")
    s, methods = call("GET", "/payment-methods", tok=tok)
    cards = [m for m in (methods or []) if m.get("kind") == "card"]
    if not check("a card was saved from the Paystack payment", s == 200 and cards, methods):
        sys.exit("Pay the checkout from 'prepare' first (with 'save card' ticked), then run this again.")
    card = cards[0]
    print(f"     saved: {card.get('label')}")
    s, again = call("GET", "/payment-methods", tok=tok)
    check("the saved card's authorization code is never returned to the app", "authorization" not in json.dumps(again).lower(), again)

    print("\n== Refill plan on that card")
    tomorrow = time.strftime("%Y-%m-%d", time.localtime(time.time() + 86400))
    s, plan = call("POST", "/refill-plans", {
        "pharmacyId": WUSE, "prescriptionId": None, "items": [{"productId": PARA, "qty": 1}], "intervalDays": 30, "firstRunOn": tomorrow,
        "paymentAuthorizationId": card["id"], "deliveryAddress": {"line1": "Plot 9, Aminu Kano Cres", "landmark": None, "lat": 9.0805, "lng": 7.4685},
        "maxPriceIncreasePercent": 10}, tok)
    if not check("the plan is created", s in (200, 201), plan):
        sys.exit(1)
    plan_id = plan["id"] if isinstance(plan, dict) else plan
    sql(f"UPDATE refills.plan SET next_run_on = (now() AT TIME ZONE 'Africa/Lagos')::date WHERE id = '{plan_id}'")   # SETUP: make it due now
    print("     the plan is due today; waiting for the refill worker to charge the card through Paystack.")
    print("     The worker runs at startup and every 15 minutes, so this can take up to 16 minutes (restarting the API makes it run at once).")

    deadline, run = time.time() + 17 * 60, ""
    while time.time() < deadline and not run:
        time.sleep(5)
        run = sql(f"SELECT r.order_id FROM refills.run r WHERE r.plan_id = '{plan_id}' AND r.order_id IS NOT NULL LIMIT 1")
    if not check("the worker placed a refill order", bool(run)):
        print("     plan:", sql(f"SELECT status, coalesce(hold_reason,'-') FROM refills.plan WHERE id = '{plan_id}'"))
        sys.exit(1)

    print("\n== Charge, order and ledger")
    pay = {}
    for _ in range(30):
        row = sql(f"SELECT status, amount_kobo, gateway, reference FROM payments.payment WHERE payable_id = '{run}' ORDER BY created_at DESC LIMIT 1").split("|")
        pay = dict(zip(("status", "amount", "gateway", "reference"), row))
        if pay.get("status") in ("succeeded", "failed"):
            break
        time.sleep(4)
    check("Paystack charged the saved card (no one typed card details)", pay.get("status") == "succeeded" and pay.get("gateway") == "paystack", pay)
    status = sql(f"SELECT status FROM orders.customer_order WHERE id = '{run}'")
    check("the refill order moved on to 'placed' (paid)", status in ("placed", "accepted", "preparing", "ready"), status)
    net = sql(f"SELECT coalesce(sum(CASE WHEN direction = 'D' THEN amount_kobo ELSE -amount_kobo END), 0) FROM payments.ledger_entry "
              f"WHERE txn_id = (SELECT id FROM payments.payment WHERE reference = '{pay.get('reference')}')")
    check("the ledger for that payment balances to zero", net == "0", net)
    s, plans = call("GET", "/refill-plans", tok=tok)
    mine = next((p for p in (plans or []) if p.get("id") == plan_id), {})
    check("the plan moved its next run forward by the interval", str(mine.get("nextRunOn", "")) > tomorrow, mine.get("nextRunOn"))
    print("\nTo clean up: cancel the plan in the app, or  POST /refill-plans/{id}/cancel")


if __name__ == "__main__":
    {"prepare": prepare, "refill": refill}.get(sys.argv[1] if len(sys.argv) > 1 else "", lambda: sys.exit(__doc__))()
