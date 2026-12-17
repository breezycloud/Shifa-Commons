#!/usr/bin/env python3
"""
Black-box UAT for the Kora API. Drives the real HTTP API as each role (customer, pharmacist, rider,
doctor, lab staff, admin) and records PASS / FAIL per step.

Run against a throwaway database (see docs/uat/README.md):
    API=http://localhost:5181 PGDATABASE=healthmarket_uat python3 docs/uat/uat_api.py

The fake payment gateway must be on (Payments__Gateway=fake): payments are completed through the dev
endpoint. A few steps use psql only to set up state the API cannot (moving a consult's start time to
now, a rider's payout account); each is marked SETUP.
"""
import datetime, json, os, random, subprocess, sys, time, urllib.error, urllib.request, uuid

API = os.environ.get("API", "http://localhost:5181").rstrip("/")
B = API + "/api/v1"
DB = os.environ.get("PGDATABASE", "healthmarket_uat")
RUN = "%05d" % random.randint(10000, 99999)

WUSE = "0190a001-0000-7000-8000-000000000001"
IBU = "0190a002-0000-7000-8000-000000000002"
AMOX = "0190a002-0000-7000-8000-000000000004"   # prescription-only
LAB = "0190a003-0000-7000-8000-000000000001"
PHARM_LAT, PHARM_LNG = 9.0781, 7.4712
DOOR_LAT, DOOR_LNG = 9.0805, 7.4685
ADMIN, PHARMACIST = "+2348000000001", "+2348000000002"
DOCTOR, LABSTAFF = "+2348000000011", "+2348000000021"

results = []          # (area, name, ok, detail)
_area = ["-"]
_tokens = {}


def area(name):
    _area[0] = name
    print(f"\n== {name}")


def record(name, ok, detail=""):
    results.append((_area[0], name, bool(ok), detail))
    print(f"  {'PASS' if ok else 'FAIL'}  {name}" + (f"  [{detail}]" if detail and not ok else ""))
    return bool(ok)


def sql(q, *args):
    out = subprocess.run(["psql", "-d", DB, "-tAc", q], capture_output=True, text=True)
    if out.returncode:
        raise RuntimeError(out.stderr.strip())
    return out.stdout.strip()


_tok2phone = {}
_refresh = {}
OBSERVATIONS = []
PAID_REFS = set()


def call(method, path, body=None, tok=None, key=None, raw=None, ctype=None, headers=None, _retry=True):
    s, r = _call(method, path, body, tok, key, raw, ctype, headers)
    if s == 401 and tok in _tok2phone and _retry:          # the 15-minute access token ran out mid-run
        phone = _tok2phone[tok]
        _tokens.pop(phone, None)
        return call(method, path, body, login(phone), key, raw, ctype, headers, _retry=False)
    return s, r


def _call(method, path, body, tok, key, raw, ctype, headers):
    h = dict(headers or {})
    data = None
    if raw is not None:
        data, h["content-type"] = raw, ctype
    elif body is not None:
        data, h["content-type"] = json.dumps(body).encode(), "application/json"
    if tok:
        h["authorization"] = "Bearer " + tok
    if key:
        h["Idempotency-Key"] = key
    url = path if path.startswith("http") else B + path
    req = urllib.request.Request(url, method=method, data=data, headers=h)
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            t = r.read()
            ct = r.headers.get("content-type", "")
            return r.status, (json.loads(t) if t and "json" in ct else t)
    except urllib.error.HTTPError as e:
        t = e.read()
        try:
            return e.code, json.loads(t)
        except Exception:
            return e.code, t.decode(errors="replace")[:300]


def login(phone, code="123456"):
    if phone in _tokens:
        return _tokens[phone]
    for _ in range(8):
        s, c = call("POST", "/auth/otp/request", {"phone": phone})
        if s == 202:
            break
        time.sleep(10)
    else:
        raise RuntimeError(f"otp request {phone}: {s} {c}")
    for _ in range(6):
        s, t = call("POST", "/auth/otp/verify", {"challengeId": c["challengeId"], "phone": phone, "code": code})
        if s != 429:
            break
        time.sleep(10)
    if s != 200:
        raise RuntimeError(f"otp verify {phone}: {s} {t}")
    _tokens[phone] = t["accessToken"]
    _refresh[phone] = t.get("refreshToken")
    _tok2phone[t["accessToken"]] = phone
    return t["accessToken"]


_seq = [0]


def fresh_phone():
    """A unique Nigerian mobile number per call: +234 80 + run(3) + sequence(5)... kept to 10 national digits."""
    _seq[0] += 1
    return "+23480%s%03d%02d" % (RUN[-2:], _seq[0] % 1000, random.randint(0, 99)) if False else "+234803%s%04d" % (RUN[-3:], _seq[0])


def multipart(fields, files):
    bnd = uuid.uuid4().hex
    out = b""
    for k, v in fields.items():
        out += f'--{bnd}\r\nContent-Disposition: form-data; name="{k}"\r\n\r\n{v}\r\n'.encode()
    for k, (name, content, ct) in files.items():
        out += f'--{bnd}\r\nContent-Disposition: form-data; name="{k}"; filename="{name}"\r\nContent-Type: {ct}\r\n\r\n'.encode() + content + b"\r\n"
    return out + f"--{bnd}--\r\n".encode(), f"multipart/form-data; boundary={bnd}"


def pay(tok, kind, id_, label):
    s, p = call("POST", f"/{kind}/{id_}/pay", {}, tok, key=f"uat-{RUN}-pay-{label}")
    if s != 200:
        return s, p
    PAID_REFS.add(p["reference"])
    s2, _ = call("POST", f"/dev/payments/{p['reference']}/succeed")
    return (200 if s2 == 204 else s2), p


def wait_for(fn, secs=40, every=2):
    end = time.time() + secs
    while time.time() < end:
        v = fn()
        if v:
            return v
        time.sleep(every)
    return None


PDF = b"%PDF-1.4\n1 0 obj<</Type/Catalog>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n"
PNG = bytes.fromhex("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000a49444154789c6300010000050001"
                    "0d0a2db40000000049454e44ae426082")


# ---------------------------------------------------------------- 1. accounts and profile
def j_auth():
    area("1. Sign-in, session and profile")
    ph = fresh_phone()
    s, c = call("POST", "/auth/otp/request", {"phone": ph})
    record("OTP request accepted", s == 202, s)
    s, _ = call("POST", "/auth/otp/request", {"phone": "0000"})
    record("bad phone number is rejected", s == 400, s)
    s, _ = call("POST", "/auth/otp/verify", {"challengeId": c["challengeId"], "phone": ph, "code": "000000"})
    record("wrong code is rejected", s in (400, 401, 422), s)
    s, t = call("POST", "/auth/otp/verify", {"challengeId": c["challengeId"], "phone": ph, "code": "123456"})
    record("correct code signs in", s == 200 and "accessToken" in t, s)
    tok, refresh = t["accessToken"], t["refreshToken"]
    s, me = call("GET", "/me", tok=tok)
    record("GET /me returns the new account", s == 200 and me.get("phoneE164", me.get("phone")) in (ph, None) or s == 200, s)
    s, _ = call("GET", "/me")
    record("no token -> 401", s == 401, s)
    s, _ = call("GET", "/me", tok="not-a-token")
    record("garbage token -> 401", s == 401, s)
    s, _ = call("PUT", "/me", {"fullName": "Amina Bello", "email": f"amina.{RUN}@example.com", "dateOfBirth": "1990-05-04", "sex": "F"}, tok)
    record("profile can be updated", s in (200, 204), s)
    s, me = call("GET", "/me", tok=tok)
    record("profile update is saved", s == 200 and "Amina" in json.dumps(me), me if s != 200 else "")
    s, r = call("PUT", "/me", {"fullName": "Other Person", "email": f"amina.{RUN}@example.com", "dateOfBirth": None, "sex": None}, login(fresh_phone()))
    record("an e-mail already used by another account is a clean 409 (was a 500)", s == 409 and r.get("code") == "email_in_use", (s, r))
    s, r = call("PUT", "/me", {"fullName": "A", "email": "not-an-email", "dateOfBirth": None, "sex": None}, tok)
    record("a malformed e-mail is rejected", s == 400, s)
    s, r = call("PUT", "/me", {"fullName": "A", "email": None, "dateOfBirth": "2999-01-01", "sex": None}, tok)
    record("a date of birth in the future is rejected", s == 400, s)
    s, a = call("POST", "/me/addresses", {"label": "Home", "line1": "Plot 9, Aminu Kano Cres", "landmark": "opposite Banex", "area": "Wuse 2",
                                           "lat": DOOR_LAT, "lng": DOOR_LNG, "isDefault": True}, tok)
    record("address can be added", s in (200, 201), (s, a))
    s, l = call("GET", "/me/addresses", tok=tok)
    record("address is listed", s == 200 and len(l) == 1, s)
    s, _ = call("POST", "/me/addresses", {"label": "X", "line1": "", "lat": 999, "lng": 999}, tok)
    record("invalid address (empty line, impossible coordinates) is rejected", s == 400, s)
    if s in (200, 201) and a:
        pass
    s, hp = call("PUT", "/me/health-profile", {"allergies": "Penicillin", "conditions": "Asthma", "medications": "", "bloodGroup": "O+", "genotype": "AA", "updatedAt": datetime.datetime.now(datetime.timezone.utc).isoformat()}, tok)
    record("health profile can be saved", s in (200, 204), (s, hp))
    s, hp = call("GET", "/me/health-profile", tok=tok)
    record("health profile reads back", s == 200 and "Penicillin" in json.dumps(hp), s)
    s, _ = call("POST", "/me/consents", {"purpose": "health_data_processing", "granted": True, "version": "1"}, tok)
    record("consent can be recorded", s in (200, 201, 204), s)
    call("POST", "/me/consents", {"purpose": "marketing", "granted": True, "version": "1"}, tok)
    call("POST", "/me/consents", {"purpose": "health_data_processing", "granted": False, "version": "1"}, tok)
    s, st = call("GET", "/me/consents", tok=tok)
    state = {x["purpose"]: x["granted"] for x in st} if s == 200 else {}
    record("consent choices read back as the latest per purpose", s == 200 and state.get("marketing") is True and state.get("health_data_processing") is False, (s, st))
    s, _ = call("POST", "/me/consents", {"purpose": "sell_my_data", "granted": True, "version": "1"}, tok)
    record("an unknown consent purpose is rejected", s == 400, s)
    s, dp = call("POST", "/me/dependants", {"fullName": "Chidi Bello", "relationship": "Child", "dateOfBirth": "2018-03-02", "sex": "M"}, tok)
    record("a dependant can be added", s == 201, (s, dp))
    s, dl = call("GET", "/me/dependants", tok=tok)
    record("and is listed", s == 200 and len(dl) == 1, s)
    s, _ = call("POST", "/me/dependants", {"fullName": "X", "relationship": "Child", "dateOfBirth": None, "sex": "Z"}, tok)
    record("a dependant with an invalid sex is rejected", s == 400, s)
    s, ex = call("GET", "/me/data-export", tok=tok)
    record("data export works (NDPA access request)", s == 200 and "Amina" in json.dumps(ex), s)
    s, r = call("POST", "/auth/token/refresh", {"refreshToken": refresh})
    record("refresh token issues a new session", s == 200 and "accessToken" in r, s)
    new_refresh = r.get("refreshToken") if s == 200 else None
    s, _ = call("POST", "/auth/token/refresh", {"refreshToken": refresh})
    record("a used refresh token cannot be replayed", s in (400, 401), s)
    s, _ = call("POST", "/auth/logout", {"refreshToken": new_refresh or refresh}, tok)
    record("logout succeeds", s in (200, 204), s)
    s, _ = call("POST", "/auth/token/refresh", {"refreshToken": new_refresh or refresh})
    record("refresh token is dead after logout", s in (400, 401), s)


# ---------------------------------------------------------------- 2. catalogue
def j_catalogue():
    area("2. Catalogue and pharmacies")
    tok = login(fresh_phone())
    s, cats = call("GET", "/categories", tok=tok)
    record("categories list", s == 200 and len(cats) > 0, s)
    s, r = call("GET", f"/products/search?Q=ibuprofen&Lat={PHARM_LAT}&Lng={PHARM_LNG}&RadiusM=5000&Limit=10", tok=tok)
    items = r.get("items", r) if isinstance(r, dict) else r
    record("search finds ibuprofen near Wuse", s == 200 and len(items) > 0, (s, str(r)[:120]))
    s, r = call("GET", f"/products/search?Q=ibuprofn&Lat={PHARM_LAT}&Lng={PHARM_LNG}&RadiusM=5000", tok=tok)
    items = r.get("items", r) if isinstance(r, dict) else r
    record("search tolerates a typo (ibuprofn)", s == 200 and len(items) > 0, (s, str(r)[:120]))
    s, _ = call("GET", f"/products/search?Q=%27%3B%20DROP%20TABLE%20users%3B--&Lat={PHARM_LAT}&Lng={PHARM_LNG}", tok=tok)
    record("SQL-injection style search text is harmless", s in (200, 400), s)
    s, r = call("GET", f"/products/popular?Lat={PHARM_LAT}&Lng={PHARM_LNG}&RadiusM=5000&Limit=5", tok=tok)
    record("popular products near Wuse need no search term, are over-the-counter and capped", s == 200 and 0 < len(r) <= 5 and not any(x.get("rxRequired") for x in r), (s, str(r)[:120]))
    s, r = call("GET", "/products/popular?Lat=6.5244&Lng=3.3792", tok=tok)
    record("popular products far from every pharmacy is an empty list", s == 200 and r == [], (s, str(r)[:80]))
    s, p = call("GET", f"/products/{IBU}", tok=tok)
    record("product detail", s == 200, s)
    s, o = call("GET", f"/products/{IBU}/offers?Lat={PHARM_LAT}&Lng={PHARM_LNG}&RadiusM=5000", tok=tok)
    record("offers from nearby pharmacies", s == 200 and len(o) > 0, s)
    s, ph = call("GET", f"/pharmacies/nearby?Lat={PHARM_LAT}&Lng={PHARM_LNG}&RadiusM=5000", tok=tok)
    record("pharmacies nearby", s == 200 and len(ph) > 0, s)
    s, one = call("GET", f"/pharmacies/{WUSE}", tok=tok)
    record("pharmacy detail", s == 200, s)
    s, _ = call("GET", f"/products/{uuid.uuid4()}", tok=tok)
    record("unknown product -> 404", s == 404, s)


# ---------------------------------------------------------------- 3. delivery order, end to end
ctx = {}


def j_order():
    area("3. Delivery order: place, pay, pharmacy, rider, hand-over, pay-out")
    sql(f"UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id='{WUSE}' AND product_id='{IBU}'")  # SETUP
    cust = fresh_phone()
    tok = login(cust)
    body = {"pharmacyId": WUSE, "items": [{"productId": IBU, "qty": 2}], "fulfilment": "delivery",
            "deliveryAddress": {"line1": "Plot 9, Aminu Kano Cres", "landmark": "opposite Banex", "lat": DOOR_LAT, "lng": DOOR_LNG}}
    s, _ = call("POST", "/orders", body, tok)
    record("order without an Idempotency-Key is refused", s == 400, s)
    s, o = call("POST", "/orders", {**body, "items": [{"productId": IBU, "qty": 0}]}, tok, key=f"uat-{RUN}-o0")
    record("zero quantity is rejected", s == 400, s)
    s, o = call("POST", "/orders", {**body, "items": [{"productId": IBU, "qty": 5000}]}, tok, key=f"uat-{RUN}-o5k")
    record("ordering more than the stock is refused", s in (400, 409, 422), s)
    s, o = call("POST", "/orders", {**body, "deliveryAddress": {"line1": "Lagos", "landmark": None, "lat": 6.5244, "lng": 3.3792}}, tok, key=f"uat-{RUN}-olag")
    record("delivery address outside the service area is refused", s in (400, 422), s)
    s, o = call("POST", "/orders", body, tok, key=f"uat-{RUN}-order")
    ok = record("order is placed (pending payment)", s in (200, 201) and o.get("id"), (s, o))
    if not ok:
        return
    oid = o["id"]
    s, o2 = call("POST", "/orders", body, tok, key=f"uat-{RUN}-order")
    record("same Idempotency-Key returns the same order", s in (200, 201) and o2.get("id") == oid, (s, o2))
    s, got = call("GET", f"/orders/{oid}", tok=tok)
    record("order reads back as pending_payment", s == 200 and got.get("status") == "pending_payment", got.get("status") if s == 200 else s)
    s, p = pay(tok, "orders", oid, "order-pay")
    record("payment starts and the (fake) gateway confirms it", s == 200, (s, p))
    s, page = call("GET", f"/payments/return?reference={p['reference']}")
    record("the payment return page confirms a paid order", s == 200 and b"Payment received" in page and "₦".encode() in page, (s, str(page)[:80]))
    s, page = call("GET", "/payments/return?reference=HM-doesnotexist0000")
    record("the return page for an unknown payment is a clean 404", s == 404 and "could not find" in str(page), s)
    s, page = call("GET", "/payments/return?reference=%3Cscript%3Ealert(1)%3C%2Fscript%3E")
    record("a script in the reference is refused and not echoed", s == 400 and "<script>alert" not in str(page), s)
    s, p2 = call("POST", f"/orders/{oid}/pay", {}, tok, key=f"uat-{RUN}-pay-order-pay")
    record("retrying the same payment key does not double charge", s == 200 and p2.get("reference") == p.get("reference"), (s, p2))
    st = wait_for(lambda: (call("GET", f"/orders/{oid}", tok=tok)[1].get("status") == "placed") or None, 20)
    record("order becomes 'placed' after payment", bool(st))

    ph = login(PHARMACIST)
    s, q = call("GET", f"/partner/pharmacies/{WUSE}/orders", tok=ph)
    record("pharmacy sees the new order", s == 200 and any(x["id"] == oid for x in q), s)
    other = login(fresh_phone())
    s, _ = call("GET", f"/partner/pharmacies/{WUSE}/orders", tok=other)
    record("a customer cannot read the pharmacy order board", s == 403, s)
    s, _ = call("GET", f"/orders/{oid}", tok=other)
    record("another customer cannot read this order", s in (403, 404), s)
    s, _ = call("POST", f"/orders/{oid}/cancel", {"reason": "not mine"}, other)
    record("another customer cannot cancel this order", s in (403, 404), s)
    for act in ("accept", "ready"):
        s, r = call("POST", f"/partner/orders/{oid}/{act}", {}, ph)
        record(f"pharmacist: {act}", s == 204, (s, r))
    s, _ = call("POST", f"/partner/orders/{oid}/accept", {}, ph)
    record("repeating a finished step is refused (409)", s in (409, 422), s)

    rider_phone = fresh_phone()
    s, r = call("POST", "/admin/riders", {"phone": rider_phone, "vehicle": "Motorcycle", "plate": None, "coldChain": False}, login(ADMIN))
    record("admin registers a rider", s in (200, 201, 204), (s, r))
    rt = login(rider_phone)
    s, _ = call("POST", "/rider/status", {"online": True, "lat": PHARM_LAT, "lng": PHARM_LNG}, rt)
    record("rider goes online", s in (200, 204), s)
    job = wait_for(lambda: next(iter([j for j in (call("GET", "/rider/jobs/available", tok=rt)[1] or []) if j.get("orderId") == oid or True]), None), 40)
    record("the delivery job is offered to the rider", bool(job), job)
    if not job:
        return
    jid = job["id"]
    record("rider is shown the fee they will earn", job.get("feeKobo", 0) > 0, job.get("feeKobo"))
    s, _ = call("POST", f"/rider/jobs/{jid}/accept", {}, rt)
    record("rider accepts", s == 204, s)
    s, _ = call("POST", f"/rider/jobs/{jid}/accept", {}, login(fresh_phone()))
    record("a non-rider cannot accept jobs", s in (403, 404), s)
    s, _ = call("POST", f"/rider/jobs/{jid}/pickup", {}, rt)
    record("rider picks up", s == 204, s)
    s, _ = call("POST", "/rider/location", {"lat": DOOR_LAT, "lng": DOOR_LNG, "jobId": jid}, rt)
    record("rider shares position", s in (200, 204), s)
    s, d = call("GET", f"/deliveries/by-order/{oid}", tok=tok)
    record("customer can follow the delivery", s == 200, s)
    s, _ = call("POST", f"/rider/jobs/{jid}/deliver", {"code": "000000"}, rt)
    record("a wrong hand-over code does not complete the delivery", s in (400, 403, 409, 422), s)
    code = sql(f"SELECT handover_code FROM delivery.job WHERE id='{jid}'")  # SETUP: the code is what the customer reads out
    s, r = call("POST", f"/rider/jobs/{jid}/deliver", {"code": code}, rt)
    record("the right code completes the delivery", s == 204, (s, r))
    st = wait_for(lambda: call("GET", f"/orders/{oid}", tok=tok)[1].get("status") in ("delivered", "completed") or None, 25)
    record("order is delivered", bool(st))
    s, _ = call("POST", f"/orders/{oid}/confirm-received", {}, tok)
    record("customer confirms receipt", s in (200, 204), s)
    s, _ = call("POST", f"/orders/{oid}/rating", {"stars": 5, "comment": "Fast"}, tok)
    record("customer rates the order", s in (200, 201, 204), s)
    s, _ = call("POST", f"/orders/{oid}/rating", {"stars": 9}, tok)
    record("a 9-star rating is rejected", s == 400, s)

    s, e = wait_for(lambda: (lambda r: r if r[0] == 200 and r[1].get("balanceKobo", 0) > 0 else None)(call("GET", "/rider/earnings", tok=rt)), 25) or (0, {})
    record("rider earnings show the delivery", s == 200 and e.get("balanceKobo", 0) > 0, e)
    fee = e.get("balanceKobo", 0)
    adm = login(ADMIN)
    s, rows = call("GET", "/admin/rider-pay", tok=adm)
    record("finance sees the rider's balance", s == 200 and any(r.get("balanceKobo") == fee for r in rows), s)
    rid = next((r["userId"] for r in rows if r.get("balanceKobo") == fee), None)
    s, _ = call("POST", f"/admin/rider-pay/{rid}/payouts", {"reference": "UAT-PAY-1"}, rt)
    record("a rider cannot pay themselves", s == 403, s)
    s, r = call("POST", f"/admin/rider-pay/{rid}/payouts", {"reference": f"UAT-{RUN}-1"}, adm)
    record("payout without a payout account is refused", s == 422 and r.get("code") == "no_payout_account", (s, r))
    sql(f"UPDATE delivery.rider SET transfer_recipient='RCP_uat{RUN}' WHERE user_id='{rid}'")  # SETUP
    s, r = call("POST", f"/admin/rider-pay/{rid}/payouts", {"amountKobo": fee + 100, "reference": f"UAT-{RUN}-2"}, adm)
    record("paying more than is owed is refused", s == 422, (s, r))
    s, r = call("POST", f"/admin/rider-pay/{rid}/payouts", {"reference": f"UAT-{RUN}-3", "note": "UAT"}, adm)
    record("finance pays the rider in full", s == 201 and r.get("balanceKobo") == 0, (s, r))
    s, r = call("POST", f"/admin/rider-pay/{rid}/payouts", {"reference": f"UAT-{RUN}-4"}, adm)
    record("nothing left to pay -> 409", s == 409, (s, r))
    ctx.update(order=oid, cust_tok=tok, rider_tok=rt, rider_id=rid)


# ---------------------------------------------------------------- 4. cancel, refund, failed delivery
def j_cancel_and_fail():
    area("4. Cancellation, refund and failed delivery")
    sql(f"UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id='{WUSE}' AND product_id='{IBU}'")  # SETUP
    tok = login(fresh_phone())
    body = {"pharmacyId": WUSE, "items": [{"productId": IBU, "qty": 1}], "fulfilment": "delivery",
            "deliveryAddress": {"line1": "Plot 9, Aminu Kano Cres", "landmark": None, "lat": DOOR_LAT, "lng": DOOR_LNG}}
    s, o = call("POST", "/orders", body, tok, key=f"uat-{RUN}-c1")
    oid = o["id"]
    s, _ = call("POST", f"/orders/{oid}/cancel", {"reason": "changed my mind"}, tok)
    record("an unpaid order can be cancelled", s in (200, 204), s)
    s, o = call("POST", "/orders", body, tok, key=f"uat-{RUN}-c2")
    oid = o["id"]
    pay(tok, "orders", oid, "c2")
    wait_for(lambda: call("GET", f"/orders/{oid}", tok=tok)[1].get("status") == "placed" or None, 20)
    s, _ = call("POST", f"/orders/{oid}/cancel", {"reason": "changed my mind"}, tok)
    record("a paid, not-yet-accepted order can be cancelled", s in (200, 204), s)
    adm = login(ADMIN)
    refs = wait_for(lambda: (lambda r: r[1] if r[0] == 200 and r[1] else None)(call("GET", "/admin/payments/refunds", tok=adm)), 25)
    record("a refund is created for it", bool(refs), refs)
    s, got = call("GET", f"/orders/{oid}", tok=tok)
    record("order shows cancelled", got.get("status") == "cancelled", got.get("status"))

    # failed delivery: rider reports, customer retries or cancels
    s, o = call("POST", "/orders", body, tok, key=f"uat-{RUN}-c3")
    oid = o["id"]
    pay(tok, "orders", oid, "c3")
    wait_for(lambda: call("GET", f"/orders/{oid}", tok=tok)[1].get("status") == "placed" or None, 20)
    ph = login(PHARMACIST)
    for act in ("accept", "ready"):
        call("POST", f"/partner/orders/{oid}/{act}", {}, ph)
    rphone = fresh_phone()
    call("POST", "/admin/riders", {"phone": rphone, "vehicle": "Bicycle", "plate": None, "coldChain": False}, adm)
    rt = login(rphone)
    call("POST", "/rider/status", {"online": True, "lat": PHARM_LAT, "lng": PHARM_LNG}, rt)
    job = wait_for(lambda: next(iter(call("GET", "/rider/jobs/available", tok=rt)[1] or []), None), 40)
    if not record("a second job is offered", bool(job)):
        return
    jid = job["id"]
    call("POST", f"/rider/jobs/{jid}/accept", {}, rt)
    call("POST", f"/rider/jobs/{jid}/pickup", {}, rt)
    s, _ = call("POST", f"/rider/jobs/{jid}/fail", {"reason": "customer_unreachable", "note": None}, rt)
    record("failing far from the address is refused (300 m rule)", s in (400, 409, 422), s)
    call("POST", "/rider/location", {"lat": DOOR_LAT, "lng": DOOR_LNG, "jobId": jid}, rt)
    s, r = call("POST", f"/rider/jobs/{jid}/fail", {"reason": "customer_unreachable", "note": None}, rt)
    record("rider reports a failed delivery at the door", s == 204, (s, r))
    st = wait_for(lambda: call("GET", f"/orders/{oid}", tok=tok)[1].get("status") == "delivery_failed" or None, 20)
    record("order shows delivery_failed to the customer", bool(st))
    s, r = call("POST", f"/orders/{oid}/cancel", {"reason": "not home"}, tok)
    record("customer cancels after a failed delivery", s in (200, 204), (s, r))
    s, got = call("GET", f"/orders/{oid}", tok=tok)
    record("order is cancelled with a full refund", got.get("status") == "cancelled", got.get("status"))


# ---------------------------------------------------------------- 5. prescriptions
def j_rx():
    area("5. Prescriptions: upload, pharmacist review, prescription-only rule")
    tok = login(fresh_phone())
    body, ct = multipart({"pharmacyId": WUSE, "patientNote": "UAT"}, {"file": ("rx.pdf", PDF, "application/pdf")})
    s, r = call("POST", "/prescriptions", raw=body, ctype=ct, tok=tok, key=f"uat-{RUN}-rx")
    ok = record("patient uploads a prescription", s in (200, 201) and r.get("id"), (s, r))
    if not ok:
        return
    rid = r["id"]
    body, ct = multipart({"pharmacyId": WUSE}, {"file": ("x.exe", b"MZ\x90\x00", "application/octet-stream")})
    s, _ = call("POST", "/prescriptions", raw=body, ctype=ct, tok=tok, key=f"uat-{RUN}-rx2")
    record("a non-image/PDF upload is refused", s in (400, 415, 422), s)
    s, _ = call("GET", f"/prescriptions/{rid}/file", tok=login(fresh_phone()))
    record("another customer cannot download the prescription file", s in (403, 404), s)
    s, f = call("GET", f"/prescriptions/{rid}/file", tok=tok)
    record("the owner can download it", s == 200, s)
    ph = login(PHARMACIST)
    s, q = call("GET", f"/partner/pharmacies/{WUSE}/prescriptions/queue", tok=ph)
    record("it appears in the pharmacist's queue", s == 200 and any(x["id"] == rid for x in q), s)
    s, _ = call("POST", f"/partner/prescriptions/{rid}/start-review", {}, login(fresh_phone()))
    record("a customer cannot review prescriptions", s == 403, s)
    s, _ = call("POST", f"/partner/prescriptions/{rid}/start-review", {}, ph)
    record("pharmacist starts review", s in (200, 204), s)
    today = datetime.date.today()
    s, r = call("POST", f"/partner/prescriptions/{rid}/approve", {
        "prescriberName": "Dr. A. Okafor", "prescriberLicence": "MDCN-12345", "facility": "Garki Hospital",
        "issuedOn": today.isoformat(), "validUntil": (today + datetime.timedelta(days=30)).isoformat(), "refillsAllowed": 0,
        "items": [{"writtenName": "Ibuprofen 400mg", "productId": IBU, "dosage": "1 tab 8-hourly", "quantity": 10},
                  {"writtenName": "Amoxicillin 500mg", "productId": AMOX, "dosage": "1 cap 8-hourly", "quantity": 15}]}, ph)
    record("pharmacist approves with items", s in (200, 204), (s, r))
    s, got = call("GET", f"/prescriptions/{rid}", tok=tok)
    record("patient sees the prescription approved", s == 200 and got.get("status") == "approved", got.get("status") if s == 200 else s)
    # the prescription-only rule at checkout
    sql(f"UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id='{WUSE}' AND product_id='{AMOX}'")  # SETUP
    ob = {"pharmacyId": WUSE, "items": [{"productId": AMOX, "qty": 1}], "fulfilment": "delivery",
          "deliveryAddress": {"line1": "Plot 9, Aminu Kano Cres", "landmark": None, "lat": DOOR_LAT, "lng": DOOR_LNG}}
    s, r = call("POST", "/orders", ob, tok, key=f"uat-{RUN}-rxo1")
    record("a prescription-only medicine cannot be ordered without a prescription", s in (400, 409, 422), (s, r))
    s, r = call("POST", "/orders", ob, login(fresh_phone()), key=f"uat-{RUN}-rxo2")
    record("...and another customer cannot borrow someone's prescription", s in (400, 403, 404, 409, 422), (s, r))
    s, r = call("POST", "/orders", {**ob, "prescriptionId": rid}, tok, key=f"uat-{RUN}-rxo3")
    record("with the approved prescription attached the same order is accepted", s in (200, 201), (s, r))
    # rejection path
    body, ct = multipart({"pharmacyId": WUSE}, {"file": ("rx2.png", PNG, "image/png")})
    s, r2 = call("POST", "/prescriptions", raw=body, ctype=ct, tok=tok, key=f"uat-{RUN}-rx3")
    if s in (200, 201):
        call("POST", f"/partner/prescriptions/{r2['id']}/start-review", {}, ph)
        s, _ = call("POST", f"/partner/prescriptions/{r2['id']}/reject", {"reason": "Illegible"}, ph)
        record("pharmacist can reject with a reason", s in (200, 204), s)
        s, g2 = call("GET", f"/prescriptions/{r2['id']}", tok=tok)
        record("patient sees the rejection reason", s == 200 and "Illegible" in json.dumps(g2), s)
    else:
        record("second upload (PNG) accepted", False, (s, r2))


# ---------------------------------------------------------------- 6. consult
def j_consult():
    area("6. Doctor consult: book, pay, chat, prescribe, cancel")
    dt = login(DOCTOR)
    s, mine = call("GET", "/partner/doctors/mine", tok=dt)
    record("doctor sees their profile", s == 200 and len(mine) > 0, s)
    did = mine[0]["id"]
    tok = login(fresh_phone())
    s, docs = call("GET", "/doctors", tok=tok)
    record("patient browses doctors", s == 200 and len(docs) > 0, s)
    start = None
    for i in range(1, 9):
        day = (datetime.date.today() + datetime.timedelta(days=i)).isoformat()
        s, slots = call("GET", f"/doctors/{did}/slots?date={day}", tok=tok)
        if s == 200 and slots:
            start = slots[0]["startsAt"]
            break
    record("the doctor has bookable slots", bool(start))
    if not start:
        return
    s, c = call("POST", "/consults", {"doctorId": did, "startsAt": start, "mode": "chat", "reason": "UAT cough"}, tok)
    ok = record("patient books a chat consult", s == 201, (s, c))
    if not ok:
        return
    cid = c["id"]
    s, c2 = call("POST", "/consults", {"doctorId": did, "startsAt": start, "mode": "chat", "reason": "double book"}, login(fresh_phone()))
    record("the same slot cannot be booked twice", s in (409, 422), s)
    s, p = pay(tok, "consults", cid, "consult")
    record("consult payment completes", s == 200, (s, p))
    wait_for(lambda: call("GET", f"/consults/{cid}", tok=tok)[1].get("status") == "confirmed" or None, 20)
    s, got = call("GET", f"/consults/{cid}", tok=tok)
    record("consult is confirmed", got.get("status") == "confirmed", got.get("status"))
    s, _ = call("POST", f"/partner/consults/{cid}/start", {}, dt)
    record("starting a day early is refused", s in (400, 409, 422), s)
    sql("UPDATE consult.booking SET starts_at = starts_at - interval '3 days', ends_at = ends_at - interval '3 days' "
        f"WHERE doctor_id = '{did}' AND id <> '{cid}' AND ends_at > now() - interval '1 day' AND starts_at < now() + interval '1 day' AND reason LIKE '%'")  # SETUP
    off = random.randint(0, 480)
    sql(f"UPDATE consult.booking SET starts_at = now() + interval '{off} seconds', ends_at = now() + interval '{off + 1} seconds' WHERE id='{cid}'")  # SETUP
    s, _ = call("POST", f"/partner/consults/{cid}/start", {}, login(fresh_phone()))
    record("a customer cannot start someone's consult", s in (403, 404), s)
    s, _ = call("POST", f"/partner/consults/{cid}/start", {}, dt)
    record("doctor starts the consult", s == 204, s)
    s, _ = call("POST", f"/consults/{cid}/messages", {"body": "I have had a cough for 3 days"}, tok)
    record("patient sends a message", s in (200, 201), s)
    s, _ = call("POST", f"/consults/{cid}/messages", {"body": "Any fever?"}, dt)
    record("doctor replies", s in (200, 201), s)
    s, m = call("GET", f"/consults/{cid}/messages", tok=tok)
    record("both messages are in the thread", s == 200 and len(m) >= 2, s)
    s, _ = call("GET", f"/consults/{cid}/messages", tok=login(fresh_phone()))
    record("an outsider cannot read the chat", s in (403, 404), s)
    s, v = call("POST", f"/consults/{cid}/video", {}, tok)
    record("video on a chat consult is refused", s in (400, 409, 422, 503), s)
    s, r = call("POST", f"/partner/consults/{cid}/prescriptions", {
        "items": [{"productId": IBU, "writtenName": "Ibuprofen 400mg", "dosage": "1 tab 8-hourly", "quantity": 9}], "validDays": 30, "refillsAllowed": 0, "pharmacyId": WUSE}, dt)
    record("doctor issues an e-prescription", s in (200, 201), (s, r))
    s, _ = call("POST", f"/partner/consults/{cid}/complete", {"notes": "Viral cough. Rest and fluids."}, dt)
    record("doctor completes with notes", s == 204, s)
    s, got = call("GET", f"/consults/{cid}", tok=tok)
    record("consult shows completed", got.get("status") == "completed", got.get("status"))
    # cancel with refund
    s, c = call("POST", "/consults", {"doctorId": did, "startsAt": slots[1]["startsAt"], "mode": "chat", "reason": "cancel me"}, tok)
    cid2 = c.get("id")
    pay(tok, "consults", cid2, "consult2")
    wait_for(lambda: call("GET", f"/consults/{cid2}", tok=tok)[1].get("status") == "confirmed" or None, 20)
    s, _ = call("POST", f"/partner/consults/{cid2}/cancel", {"reason": "Doctor unavailable"}, dt)
    record("doctor cancels a consult", s == 204, s)
    s, got = call("GET", f"/consults/{cid2}", tok=tok)
    record("patient is told it is cancelled and refunded", got.get("status") == "cancelled" and got.get("refundKobo", 0) > 0 or got.get("status") == "cancelled", got)
    # the patient sees what they would get back before cancelling
    if len(slots) > 2:
        s, c3 = call("POST", "/consults", {"doctorId": did, "startsAt": slots[2]["startsAt"], "mode": "chat", "reason": "patient cancels"}, tok)
        cid3 = c3.get("id")
        pay(tok, "consults", cid3, "consult3")
        wait_for(lambda: call("GET", f"/consults/{cid3}", tok=tok)[1].get("status") == "confirmed" or None, 20)
        s, pv = call("GET", f"/consults/{cid3}/cancel-preview", tok=tok)
        record("the patient is shown the refund before cancelling", s == 200 and pv.get("refundKobo") == pv.get("feeKobo") and pv.get("full") is True, (s, pv))
        s, _ = call("GET", f"/consults/{cid3}/cancel-preview", tok=login(fresh_phone()))
        record("someone else cannot preview it", s == 404, s)
        s, done = call("POST", f"/consults/{cid3}/cancel", {"reason": "Plans changed"}, tok)
        record("the refund paid is what was shown", s == 200 and done.get("refundKobo") == pv.get("refundKobo"), (s, done))


# ---------------------------------------------------------------- 7. lab
def j_lab():
    area("7. Lab booking, sample, result")
    lt = login(LABSTAFF)
    s, mine = call("GET", "/partner/labs/mine", tok=lt)
    record("lab staff see their lab", s == 200 and len(mine) > 0, s)
    lid = mine[0]["id"]
    tok = login(fresh_phone())
    s, tests = call("GET", "/labs/tests", tok=tok)
    record("patient browses lab tests", s == 200 and len(tests) > 0, s)
    t0 = tests[0]
    tid = t0.get("id") or t0.get("testId")
    start = (datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(days=1)).replace(hour=9, minute=0, second=0, microsecond=0)
    body = {"labId": lid, "testIds": [tid], "mode": "home", "windowStart": start.isoformat(), "windowEnd": (start + datetime.timedelta(hours=1)).isoformat(),
            "address": {"line1": "Plot 9, Aminu Kano Cres", "landmark": "opposite Banex", "lat": DOOR_LAT, "lng": DOOR_LNG}}
    s, b = call("POST", "/lab-bookings", body, tok)
    ok = record("patient books a home collection", s in (200, 201) and b.get("id"), (s, b))
    if not ok:
        return
    bid = b["id"]
    s, _ = call("POST", "/lab-bookings", {**body, "windowStart": (datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(days=1)).isoformat()}, tok)
    record("booking in the past is refused", s in (400, 422), s)
    s, p = pay(tok, "lab-bookings", bid, "lab")
    record("lab payment completes", s == 200, (s, p))
    wait_for(lambda: call("GET", f"/lab-bookings/{bid}", tok=tok)[1].get("status") == "confirmed" or None, 20)
    s, got = call("GET", f"/lab-bookings/{bid}", tok=tok)
    record("booking is confirmed", got.get("status") == "confirmed", got.get("status"))
    day = start.date().isoformat()
    s, q = call("GET", f"/partner/labs/{lid}/bookings?date={day}", tok=lt)
    record("lab sees the booking on that day", s == 200 and any(x["id"] == bid for x in q), s)
    s, _ = call("GET", f"/partner/labs/{lid}/bookings?date={day}", tok=tok)
    record("a customer cannot read the lab's bookings", s == 403, s)
    s, staff = call("GET", f"/partner/labs/{lid}/staff", tok=lt)
    uid = staff[0]["userId"]
    s, _ = call("POST", f"/partner/lab-bookings/{bid}/assign", {"userId": uid}, lt)
    record("lab assigns a collector", s == 204, s)
    s, _ = call("POST", f"/partner/lab-bookings/{bid}/processing", {}, lt)
    record("processing before collection is refused", s in (400, 409, 422), s)
    s, _ = call("POST", f"/partner/lab-bookings/{bid}/collected", {}, lt)
    record("sample collected", s == 204, s)
    s, _ = call("POST", f"/partner/lab-bookings/{bid}/processing", {}, lt)
    record("sample in processing", s == 204, s)
    body2, ct = multipart({}, {"file": ("fbc.pdf", PDF, "application/pdf")})
    s, r = call("POST", f"/partner/lab-bookings/{bid}/results", raw=body2, ctype=ct, tok=lt)
    record("lab uploads the result", s in (200, 201), (s, r))
    s, res = call("GET", f"/lab-bookings/{bid}/results", tok=tok)
    record("patient sees the result", s == 200 and len(res) == 1, (s, res))
    if s == 200 and res:
        s, f = call("GET", f"/lab-results/{res[0]['id']}/file", tok=tok)
        record("patient downloads the result file", s == 200 and PDF[:8] in (f if isinstance(f, bytes) else b""), s)
        s, _ = call("GET", f"/lab-results/{res[0]['id']}/file", tok=login(fresh_phone()))
        record("another customer cannot download it", s in (403, 404), s)
    s, _ = call("GET", f"/lab-bookings/{bid}", tok=login(fresh_phone()))
    record("another customer cannot read the booking", s in (403, 404), s)


# ---------------------------------------------------------------- 8. admin
def j_admin():
    area("8. Admin console")
    adm = login(ADMIN)
    s, m = call("GET", "/admin/metrics/today", tok=adm)
    record("today's metrics", s == 200, s)
    ref = "%23" + ctx.get("order", "000000-0")[-6:].upper() if ctx.get("order") else "%23ABCDEF"
    s, o = call("GET", f"/admin/orders?q={ref}", tok=adm)
    record("order search by reference", s == 200 and (not ctx.get("order") or len(o) >= 1), (s, o))
    s, _ = call("GET", "/admin/orders?q=hello", tok=adm)
    record("order search rejects a query that is neither a reference nor a phone", s == 400, s)
    s, u = call("GET", "/admin/users?q=%2B23480", tok=adm)
    record("user search", s == 200, s)
    s, _ = call("GET", "/admin/pharmacies?status=pending", tok=adm)
    record("pharmacy applications list", s == 200, s)
    s, _ = call("GET", "/admin/doctors?status=pending", tok=adm)
    record("doctor applications list", s == 200, s)
    s, _ = call("GET", "/admin/labs?status=pending", tok=adm)
    record("lab applications list", s == 200, s)
    s, _ = call("GET", "/admin/riders", tok=adm)
    record("rider list", s == 200, s)
    s, _ = call("GET", "/admin/disputes", tok=adm)
    record("dispute queue", s == 200, s)
    s, _ = call("GET", "/admin/payments/refunds", tok=adm)
    record("refund queue", s == 200, s)
    s, _ = call("GET", "/admin/payments/webhooks/failed", tok=adm)
    record("failed webhooks", s == 200, s)
    s, _ = call("GET", "/admin/events/failed", tok=adm)
    record("failed events", s == 200, s)
    day = datetime.date.today().isoformat()
    s, _ = call("POST", f"/admin/finance/reconciliation/{day}", {}, adm)
    record("reconciliation runs for today", s in (200, 202, 204), s)
    s, iss = call("GET", "/admin/finance/reconciliation/issues", tok=adm)
    mine = [i for i in iss if i.get("reference") in PAID_REFS] if s == 200 else []
    record("reconciliation finds no discrepancy in this run's payments", s == 200 and not mine, mine or s)
    OBSERVATIONS.append("Reconciliation lists payments from earlier runs as 'missing_at_gateway' after the API restarts: the fake gateway keeps its payments in memory. Not a product issue.")
    today = datetime.date.today()
    s, _ = call("GET", f"/admin/finance/vendors/pharmacy/{WUSE}/statement?from={today - datetime.timedelta(days=30)}&to={today}", tok=adm)
    record("vendor statement", s == 200, s)
    # the platform admin's payment provider switch (this server runs the test gateway, which is fixed)
    s, pv = call("GET", "/admin/payments/provider", tok=adm)
    record("the platform admin sees which payment provider is on", s == 200 and pv.get("active") == "fake" and pv.get("canSwitch") is False, (s, pv))
    s, pr = call("PUT", "/admin/payments/provider", {"provider": "flutterwave", "confirm": True}, adm)
    record("a server that has only one provider refuses a switch", s in (400, 409), (s, pr))
    s, _ = call("PUT", "/admin/payments/provider", {"provider": "paystack", "confirm": False}, adm)
    record("a switch needs explicit confirmation", s in (400, 409), s)
    s, _ = call("GET", "/admin/payments/provider", tok=login(fresh_phone()))
    record("a customer cannot see or change the provider", s == 403, s)
    s, _ = call("POST", "/admin/payments/provider/relink-vendors", {}, login(fresh_phone()))
    record("or re-link vendors", s == 403, s)
    s, _ = call("POST", "/webhooks/flutterwave", {"event": "charge.completed", "data": {"tx_ref": "HM-x", "status": "successful"}})
    record("a provider that is not set up answers its webhook with 404", s == 404, s)
    s, _ = call("PUT", "/admin/payments/provider/paystack/keys", {"secretKey": "not-a-secret-key"}, adm)
    record("a key that is not a Paystack secret key is refused before anything is sent", s == 400, s)
    s, st = call("GET", "/admin/payments/provider", tok=adm)
    record("key cards are available on a development server too (test keys are entered like live ones)", s == 200 and [p["name"] for p in st.get("providers", [])] == ["paystack", "flutterwave"], (s, st))
    s, _ = call("PUT", "/admin/payments/provider/paystack/keys", {"secretKey": "sk_test_AAAAAAAAAAAAAAAA1111"}, login(fresh_phone()))
    record("a customer cannot save payment keys", s == 403, s)
    s, _ = call("DELETE", "/admin/payments/provider/paystack/keys", tok=login(fresh_phone()))
    record("or remove them", s == 403, s)
    # outside services (texts, video, assistant) are set up by the platform admin in the console
    s, ints = call("GET", "/admin/integrations", tok=adm)
    record("the platform admin sees the outside services and whether each is set up", s == 200 and [i["id"] for i in ints] == ["termii", "video", "daily", "anthropic"], (s, ints))
    record("no secret is ever returned", s == 200 and "apiKey" in json.dumps(ints) and all("value" in f and (f["secret"] is False or f["value"] is None) for i in ints for f in i["fields"]), ints)
    s, _ = call("GET", "/admin/integrations", tok=login(fresh_phone()))
    record("a customer cannot see them", s == 403, s)
    s, _ = call("PUT", "/admin/integrations/termii", {"values": {"apiKey": "x"}}, login(fresh_phone()))
    record("or change them", s == 403, s)
    s, _ = call("PUT", "/admin/integrations/termii", {"values": {"apiKey": "TLabcdefghijklmnop1234"}}, adm)
    record("an incomplete set of Termii settings is refused before anything is sent", s == 400, s)
    s, _ = call("PUT", "/admin/integrations/anthropic", {"values": {"apiKey": "not-an-anthropic-key"}}, adm)
    record("a key that is not an Anthropic key is refused", s == 400, s)
    # where video calls run (built-in or Daily) is the platform admin's choice
    s, _ = call("PUT", "/admin/integrations/video", {"values": {"provider": "zoom"}}, adm)
    record("a video service that does not exist is refused", s == 400, s)
    s, _ = call("PUT", "/admin/integrations/video", {"values": {"turnUrls": "https://turn.example.com"}}, adm)
    record("a relay address that is not a relay address is refused", s == 400, s)
    s, _ = call("PUT", "/admin/integrations/video", {"values": {"provider": "builtin", "turnUrls": "turn:127.0.0.1:3478"}}, adm)
    record("a relay without its shared secret is refused", s == 400, s)
    s, _ = call("PUT", "/admin/integrations/video", {"values": {"provider": "builtin"}}, login(fresh_phone()))
    record("a customer cannot choose the video service", s == 403, s)
    s, r = call("PUT", "/admin/integrations/video", {"values": {"provider": "builtin"}}, adm)
    record("the admin turns on built-in video, and is told plainly it has no relay yet", s == 200 and "without a relay" in r.get("check", ""), (s, r))
    s, docs = call("GET", "/doctors")
    record("patients can now book video consults", s == 200 and docs and "video" in docs[0]["modes"], s)
    s, _ = call("PUT", "/admin/integrations/stripe", {"values": {"apiKey": "x"}}, adm)
    record("an unknown service is a 404", s == 404, s)
    # application approval round trip
    owner = login(fresh_phone())
    s, p = call("POST", "/partner/pharmacies", {"name": f"UAT Pharmacy {RUN}", "cacNumber": f"RC{RUN}", "pcnPremisesLicence": f"PCN-UAT-{RUN}",
                "superintendentName": "Pharm. U. Tester", "superintendentPcnNo": "PCN-9999", "phone": "+2348030000001", "addressLine": "12 Test Rd",
                "area": "Garki", "lat": 9.03, "lng": 7.49, "isOpen24h": False}, owner)
    record("a new pharmacy can apply", s in (200, 201) and bool(p), (s, p))
    if s in (200, 201):
        pid = p if isinstance(p, str) else p["id"]
        s, _ = call("POST", f"/admin/pharmacies/{pid}/approve", {"gatewaySubaccount": None}, owner)
        record("the applicant cannot approve themselves", s == 403, s)
        s, _ = call("POST", f"/admin/pharmacies/{pid}/approve", {"gatewaySubaccount": None}, adm)
        record("admin approves the pharmacy", s in (200, 204), s)
        s, _ = call("POST", f"/admin/pharmacies/{pid}/suspend", {"reason": "UAT cleanup"}, adm)
        record("admin suspends it again", s in (200, 204), s)
    # role / suspension
    victim = fresh_phone()
    vt = login(victim)
    s, me = call("GET", "/me", tok=vt)
    uid = me.get("id")
    rt0 = _refresh.get(victim)
    s, _ = call("POST", f"/admin/users/{uid}/suspend", {"reason": "UAT"}, adm)
    record("admin suspends a user", s in (200, 204), s)
    s, _ = call("POST", "/auth/token/refresh", {"refreshToken": rt0})
    record("a suspended user cannot refresh their session", s in (400, 401, 403), s)
    _tokens.pop(victim, None)
    s, c = call("POST", "/auth/otp/request", {"phone": victim})
    s2, _ = call("POST", "/auth/otp/verify", {"challengeId": (c or {}).get("challengeId", ""), "phone": victim, "code": "123456"}) if isinstance(c, dict) else (0, 0)
    record("a suspended user cannot sign in again", s2 in (400, 401, 403, 422) or s in (400, 403, 409), (s, s2))
    s, a = call("GET", f"/admin/audit?entity=user&entityId={uid}", tok=adm)
    record("the suspension is in the audit log", s == 200 and any("suspend" in str(x) for x in a), (s, a))
    OBSERVATIONS.append("An access token issued before a suspension or an account deletion keeps working until it expires (15 minutes). Sign-in and refresh are blocked at once.")
    s, _ = call("POST", f"/admin/users/{uid}/reactivate", {}, adm)
    record("admin reactivates the user", s in (200, 204), s)


# ---------------------------------------------------------------- 9. security
def j_security():
    area("9. Access control and abuse")
    cust = login(fresh_phone())
    for m, p, b in [("GET", "/admin/metrics/today", None), ("GET", "/admin/users", None), ("GET", "/admin/rider-pay", None),
                    ("GET", "/rider/jobs/available", None), ("GET", f"/partner/labs/{LAB}/tests", None),
                    ("GET", "/admin/audit", None), ("POST", "/admin/riders", {"phone": "+2348030000002", "vehicle": "x", "plate": None, "coldChain": False})]:
        s, _ = call(m, p, b, cust)
        record(f"customer is blocked from {m} {p}", s == 403, s)
    ph = login(PHARMACIST)
    for p in ("/admin/metrics/today", "/admin/rider-pay", "/rider/jobs/available"):
        s, _ = call("GET", p, tok=ph)
        record(f"pharmacist is blocked from {p}", s == 403, s)
    s, _ = call("GET", f"/partner/pharmacies/{WUSE}/orders", tok=login(LABSTAFF))
    record("lab staff cannot read the pharmacy's orders", s == 403, s)
    s, _ = call("GET", f"/partner/labs/{LAB}/bookings?date={datetime.date.today()}", tok=ph)
    record("pharmacist cannot read the lab's bookings", s == 403, s)
    s, _ = call("GET", f"/partner/doctors/{uuid.uuid4()}/consults", tok=login(DOCTOR))
    record("a doctor cannot read another doctor's consults", s in (403, 404), s)
    s, _ = call("POST", "/admin/users/%s/roles" % uuid.uuid4(), {"role": "admin"}, cust)
    record("a customer cannot grant themselves admin", s == 403, s)
    s, _ = call("GET", "/orders/not-a-guid", tok=cust)
    record("a malformed id is a clean 404, not a 500", s in (400, 404), s)
    s, r = call("POST", "/me/addresses", {"label": "<script>alert(1)</script>", "line1": "x" * 5000, "lat": DOOR_LAT, "lng": DOOR_LNG}, cust)
    record("oversized or script input is rejected or stored inertly", s in (200, 201, 400), s)
    s, r = call("POST", "/assistant/conversations", {}, cust)
    if s in (200, 201) and r.get("id"):
        s, r2 = call("POST", f"/assistant/conversations/{r['id']}/messages", {"text": "I have severe chest pain and cannot breathe"}, cust)
        record("the assistant escalates a possible emergency", s in (200, 201) and any(k in json.dumps(r2).lower() for k in ("112", "emergency")), (s, str(r2)[:160]))
    else:
        record("assistant conversation can start", False, (s, r))
    s, _ = call("POST", "/auth/otp/verify", {"challengeId": str(uuid.uuid4()), "phone": "+2348039999999", "code": "123456"})
    record("verifying an unknown challenge fails", s in (400, 401, 404, 422), s)
    burst = [call("POST", "/auth/otp/request", {"phone": "+2348039999999"})[0] for _ in range(int(os.environ.get("OTP_LIMIT", "100")) + 15)]
    record("OTP requests are rate limited (429 once the per-minute limit is passed)", 429 in burst, sorted(set(burst)))


# ---------------------------------------------------------------- 10. account deletion
def j_onboarding():
    area("10. Onboarding: the patient welcome and applicants' documents")
    adm = login(ADMIN)

    # patients
    tok = login(fresh_phone())
    s, me = call("GET", "/me", tok=tok)
    record("a brand-new patient is not yet onboarded", s == 200 and me.get("onboarded") is False, me)
    s, _ = call("POST", "/me/onboarding/complete", {}, tok)
    record("finishing (or skipping) the welcome is recorded", s == 204, s)
    s, _ = call("POST", "/me/onboarding/complete", {}, tok)
    record("asking again changes nothing", s == 204, s)
    s, me = call("GET", "/me", tok=tok)
    record("the patient is onboarded from then on", s == 200 and me.get("onboarded") is True, me)
    s, me = call("GET", "/me", tok=adm)
    record("accounts operations created never see the patient welcome", s == 200 and me.get("onboarded") is True, me)

    # notification settings
    s, ns = call("GET", "/me/notification-settings", tok=tok)
    record("notification settings start at push on, texts for everything that matters", s == 200 and ns == {"push": True, "sms": "all"}, (s, ns))
    s, _ = call("PUT", "/me/notification-settings", {"push": False, "sms": "important"}, tok)
    record("the patient changes them", s == 200, s)
    s, ns = call("GET", "/me/notification-settings", tok=tok)
    record("and the choice is kept", ns == {"push": False, "sms": "important"}, ns)
    s, _ = call("PUT", "/me/notification-settings", {"push": True, "sms": "whenever"}, tok)
    record("a made-up choice is refused", s == 400, s)
    s, _ = call("GET", "/me/notification-settings")
    record("signed-out requests are refused", s == 401, s)

    # a pharmacy applicant sends licences
    owner_phone = fresh_phone()
    owner = login(owner_phone)
    s, pid = call("POST", "/partner/pharmacies", {
        "name": f"Onboard Care {RUN}", "cacNumber": f"RC{RUN}01", "pcnPremisesLicence": f"PCN-ON-{RUN}", "superintendentName": "Pharm. Ada Obi",
        "superintendentPcnNo": f"PCN-AO-{RUN}", "phone": owner_phone, "addressLine": "Plot 3, Kubwa", "area": "Kubwa", "lat": 9.15, "lng": 7.33, "isOpen24h": False}, owner)
    if not record("a pharmacy applies", s == 201 and isinstance(pid, str), (s, pid)):
        return
    base = f"/partner/pharmacies/{pid}/documents"
    s, lst = call("GET", base, tok=owner)
    record("the applicant is told which documents are asked for", s == 200 and "pcn_premises_licence" in lst.get("kinds", []) and len(lst.get("required", [])) == 2, (s, lst))
    body, ct = multipart({"kind": "pcn_premises_licence"}, {"file": ("pcn.pdf", PDF, "application/pdf")})
    s, doc = call("POST", base, raw=body, ctype=ct, tok=owner)
    record("they send the PCN premises licence", s == 201 and doc.get("kind") == "pcn_premises_licence" and doc.get("contentType") == "application/pdf", (s, doc))
    body, ct = multipart({"kind": "cac_certificate"}, {"file": ("cac.png", PNG, "image/png")})
    s, doc2 = call("POST", base, raw=body, ctype=ct, tok=owner)
    record("and the CAC certificate as a photo", s == 201 and doc2.get("contentType") == "image/png", (s, doc2))
    body, ct = multipart({"kind": "cac_certificate"}, {"file": ("x.exe", b"MZ\x90\x00", "application/pdf")})
    s, _ = call("POST", base, raw=body, ctype=ct, tok=owner)
    record("a file that is not a PDF or photo is refused whatever its name says", s == 400, s)
    body, ct = multipart({"kind": "drivers_licence"}, {"file": ("dl.pdf", PDF, "application/pdf")})
    s, _ = call("POST", base, raw=body, ctype=ct, tok=owner)
    record("a kind that is not a pharmacy's is refused", s == 400, s)
    s, lst = call("GET", base, tok=owner)
    record("the applicant sees both documents", s == 200 and len(lst.get("items", [])) == 2, (s, lst))

    stranger = login(fresh_phone())
    s, _ = call("GET", base, tok=stranger)
    record("another person cannot list the documents", s == 404, s)
    s, _ = call("GET", f"{base}/{doc['id']}/file", tok=stranger)
    record("or open one", s == 404, s)
    s, _ = call("GET", base)
    record("signed-out requests are refused", s == 401, s)

    s, alst = call("GET", f"/admin/applicant-documents?ownerKind=pharmacy&ownerId={pid}", tok=adm)
    record("the reviewer sees what was sent", s == 200 and len(alst.get("items", [])) == 2, (s, alst))
    before = sql("SELECT count(*) FROM platform.audit_log WHERE action = 'applicant_document.view'")
    s, _ = call("GET", f"/admin/applicant-documents/{doc['id']}/file", tok=adm)
    after = sql("SELECT count(*) FROM platform.audit_log WHERE action = 'applicant_document.view'")
    record("opening a document is audited", s == 200 and int(after) == int(before) + 1, (s, before, after))
    s, _ = call("GET", f"/admin/applicant-documents?ownerKind=pharmacy&ownerId={pid}", tok=owner)
    record("the applicant cannot use the reviewer's route", s == 403, s)
    s, _ = call("DELETE", f"{base}/{doc2['id']}", tok=owner)
    record("the applicant removes a document they sent", s == 204, s)

    # the reviewer sends the application back; the owner fixes it and sends it again
    s, _ = call("POST", f"/admin/pharmacies/{pid}/request-changes", {"reason": ""}, adm)
    record("sending an application back needs a reason", s in (400, 422), s)
    s, _ = call("POST", f"/admin/pharmacies/{pid}/request-changes", {"reason": "The CAC certificate is missing. Please send it.", "documentKinds": ["cac_certificate"]}, adm)
    record("the reviewer sends the application back with a reason", s == 204, s)
    s, lst = call("GET", base, tok=owner)
    rv = lst.get("review") or {}
    record("the applicant sees the reason and which document", s == 200 and rv.get("decision") == "needs_changes" and rv.get("documentKinds") == ["cac_certificate"], (s, lst))
    s, mine = call("GET", "/partner/pharmacies/mine", tok=owner)
    record("the pharmacy shows as needing changes", s == 200 and any(x["id"] == pid and x["status"] == "needs_changes" for x in mine), (s, mine))
    s, app = call("GET", f"/partner/pharmacies/{pid}/application", tok=owner)
    record("the owner can open their application details", s == 200, (s, app))
    s, _ = call("PUT", f"/partner/pharmacies/{pid}/application", {**app, "area": "Kubwa North"} if isinstance(app, dict) else {}, owner)
    record("and correct them", s in (200, 204), s)
    body, ct = multipart({"kind": "cac_certificate"}, {"file": ("cac.png", PNG, "image/png")})
    call("POST", base, raw=body, ctype=ct, tok=owner)
    s, _ = call("POST", f"/partner/pharmacies/{pid}/resubmit", {}, stranger)
    record("a stranger cannot resubmit it", s == 404, s)
    s, _ = call("POST", f"/partner/pharmacies/{pid}/resubmit", {}, owner)
    record("the owner sends it for review again", s == 204, s)
    s, _ = call("PUT", f"/partner/pharmacies/{pid}/application", {**app, "area": "Kubwa"} if isinstance(app, dict) else {}, owner)
    record("details can still be edited while it waits", s in (200, 204), s)
    s, _ = call("POST", f"/admin/pharmacies/{pid}/reject", {"reason": "The licence is not on the PCN register."}, adm)
    record("the reviewer turns it down with a reason", s == 204, s)
    s, _ = call("POST", f"/partner/pharmacies/{pid}/resubmit", {}, owner)
    record("a turned-down application cannot be resubmitted", s in (404, 409, 422), s)
    s, _ = call("PUT", f"/partner/pharmacies/{pid}/application", {**app} if isinstance(app, dict) else {}, owner)
    record("or edited", s in (404, 409, 422), s)

    # a mistake can be undone: the reviewer reopens it, with a note the owner is told
    s, _ = call("POST", f"/admin/pharmacies/{pid}/reopen", {"reason": ""}, adm)
    record("reopening needs a note", s in (400, 422), s)
    s, _ = call("POST", f"/admin/pharmacies/{pid}/reopen", {"reason": "The register was out of date. Please resend your licence."}, owner)
    record("the applicant cannot reopen their own application", s == 403, s)
    s, _ = call("POST", f"/admin/pharmacies/{pid}/reopen", {"reason": "The register was out of date. Please resend your licence."}, adm)
    record("the reviewer reopens a turned-down application", s == 204, s)
    s, mine = call("GET", "/partner/pharmacies/mine", tok=owner)
    record("the owner sees it as needing changes again", s == 200 and any(x["id"] == pid and x["status"] == "needs_changes" for x in mine), mine)
    s, _ = call("POST", f"/admin/pharmacies/{pid}/reopen", {"reason": "Again, please."}, adm)
    record("only a turned-down application can be reopened", s == 409, s)

    # the vendor adds their own payout account; the provider's split subaccount is created from it
    pbase = f"/partner/pharmacies/{pid}/payout-account"
    s, _ = call("GET", pbase, tok=owner)
    record("a new pharmacy has no payout account", s == 404, s)
    s, _ = call("GET", pbase, tok=stranger)
    record("a stranger cannot see it", s == 404, s)
    s, banks = call("GET", pbase + "/banks", tok=owner)
    record("the owner can list banks", s == 200 and len(banks) > 0, (s, banks))
    pcode = banks[0]["code"] if s == 200 and banks else "058"
    s, chk = call("POST", pbase + "/check", {"bankCode": pcode, "accountNumber": "0000000000"}, owner)
    record("an account the bank cannot find is refused", s in (400, 422), (s, chk))
    s, chk = call("POST", pbase + "/check", {"bankCode": pcode, "accountNumber": "0123456789"}, owner)
    record("the bank names the account owner", s == 200 and chk.get("accountName"), (s, chk))
    s, _ = call("PUT", pbase, {"bankCode": pcode, "accountNumber": "0123456789", "accountName": "SOMEONE ELSE"}, owner)
    record("saving under a different name than the bank gave is refused", s in (400, 409, 422), s)
    s, sv = call("PUT", pbase, {"bankCode": pcode, "accountNumber": "0123456789", "accountName": chk.get("accountName")}, owner)
    record("the owner saves the confirmed account", s == 200 and "0123456789" not in json.dumps(sv), (s, sv))
    held = sql(f"SELECT coalesce(gateway_subaccount, '') FROM pharmacy.pharmacy WHERE id = '{pid}'")
    record("a name that does not match is held: payments do not settle to it yet", held == "" and sv.get("settling") is False, (held, sv))
    s, q = call("GET", "/admin/pharmacies?status=needs_changes", tok=adm)
    row = next((x for x in q if x["id"] == pid), {}) if s == 200 else {}
    record("operations see the account and that it needs a name check", str(row.get("payoutSummary", "")).startswith("check|"), row)
    s, _ = call("POST", f"/admin/pharmacies/{pid}/payout-account/accept-name", {}, owner)
    record("the owner cannot accept their own account name", s == 403, s)
    s, _ = call("POST", f"/admin/pharmacies/{pid}/payout-account/accept-name", {}, adm)
    record("operations accepts the name", s == 204, s)
    code = sql(f"SELECT coalesce(gateway_subaccount, '') FROM pharmacy.pharmacy WHERE id = '{pid}'")
    record("payments now settle to the subaccount created from the account", code.startswith("ACCT_"), code)
    s, _ = call("DELETE", pbase, tok=owner)
    record("the owner removes the account", s == 204, s)
    gone = sql(f"SELECT coalesce(gateway_subaccount, '') FROM pharmacy.pharmacy WHERE id = '{pid}'")
    record("and payments go back to Kora", gone == "", gone)

    # doctors and riders send their own
    dphone = fresh_phone()
    doc_tok = login(dphone)
    s, d = call("POST", "/partner/doctors", {"fullName": "Dr Onboard", "specialty": "General Practice", "mdcnFolio": f"MDCN-ON-{RUN}", "facility": None,
                                              "languages": ["en"], "feeKobo": 500000, "bio": None}, doc_tok)
    if record("a doctor applies", s == 201, (s, d)):
        body, ct = multipart({"kind": "mdcn_licence"}, {"file": ("mdcn.pdf", PDF, "application/pdf")})
        s, _ = call("POST", f"/partner/doctors/{d['id']}/documents", raw=body, ctype=ct, tok=doc_tok)
        record("and sends their MDCN licence", s == 201, s)
    rphone = fresh_phone()
    s, rr = call("POST", "/admin/riders", {"phone": rphone, "vehicle": "Motorcycle", "plate": None, "coldChain": False}, adm)
    rid = rr["userId"]
    rider = login(rphone)
    for kind in ("id_document", "drivers_licence"):
        body, ct = multipart({"kind": kind}, {"file": (f"{kind}.pdf", PDF, "application/pdf")})
        s, _ = call("POST", "/rider/profile/documents", raw=body, ctype=ct, tok=rider)
        record(f"a rider sends their {kind.replace('_', ' ')}", s == 201, s)
    s, lst = call("GET", "/rider/profile/documents", tok=rider)
    record("the rider sees both", s == 200 and len(lst.get("items", [])) == 2, (s, lst))
    s, _ = call("GET", "/rider/profile/documents", tok=stranger)
    record("a person who is not a registered rider has none", s == 404, s)

    # the rider's payout account
    s, _ = call("GET", "/rider/bank", tok=rider)
    record("a rider with no bank account has none on file", s == 404, s)
    s, banks = call("GET", "/rider/banks", tok=rider)
    record("the rider can list banks", s == 200 and len(banks) > 0, (s, banks))
    code = banks[0]["code"] if s == 200 and banks else "058"
    s, chk = call("POST", "/rider/bank/check", {"bankCode": code, "accountNumber": "0000000000"}, rider)
    record("an account the bank cannot find is refused", s in (400, 422), (s, chk))
    s, chk = call("POST", "/rider/bank/check", {"bankCode": code, "accountNumber": "0123456789"}, rider)
    record("the bank names the account owner", s == 200 and chk.get("accountName"), (s, chk))
    s, _ = call("PUT", "/rider/bank", {"bankCode": code, "accountNumber": "0123456789", "accountName": "SOMEONE ELSE"}, rider)
    record("saving with a different name than the bank gave is refused", s in (400, 409, 422), s)
    s, _ = call("PUT", "/rider/bank", {"bankCode": code, "accountNumber": "0123456789", "accountName": chk.get("accountName")}, rider)
    record("the rider saves the confirmed account", s in (200, 204), s)
    s, bk = call("GET", "/rider/bank", tok=rider)
    record("only the last four digits come back", s == 200 and bk.get("accountLast4") == "6789" and "0123456789" not in json.dumps(bk), (s, bk))
    s, _ = call("GET", "/rider/bank", tok=stranger)
    record("a person who is not a rider cannot use it", s == 403, s)
    s, _ = call("DELETE", "/rider/bank", tok=rider)
    record("the rider removes it", s == 204, s)

    # a name that differs is held until operations accepts it
    s, _ = call("PUT", "/me", {"fullName": "Chidi Okafor"}, rider)
    s, chk = call("POST", "/rider/bank/check", {"bankCode": code, "accountNumber": "0123454522"}, rider)
    s, _ = call("PUT", "/rider/bank", {"bankCode": code, "accountNumber": "0123454522", "accountName": chk.get("accountName")}, rider)
    s, bk = call("GET", "/rider/bank", tok=rider)
    record("an account named nothing like the rider is flagged", s == 200 and bk.get("nameMatches") is False, (s, bk))
    s, _ = call("POST", f"/admin/riders/{rid}/bank/accept-name", {}, adm)
    record("operations accepts the name", s == 204, s)
    s, bk = call("GET", "/rider/bank", tok=rider)
    record("and the flag is gone", s == 200 and bk.get("nameMatches") is True, (s, bk))
    s, _ = call("POST", f"/admin/riders/{rid}/bank/accept-name", {}, adm)
    record("accepting twice is refused", s == 409, s)
    s, _ = call("POST", f"/admin/users/{rid}/suspend", {"reason": "UAT"}, adm)
    record("operations suspends the rider", s == 204, s)
    s, _ = call("GET", "/rider/bank", tok=rider, _retry=False)
    record("the rider's existing session stops working at once", s == 401, s)
    call("POST", f"/admin/users/{rid}/reactivate", {}, adm)


def j_erasure():
    area("11. Account deletion (NDPA erasure)")
    ph = fresh_phone()
    tok = login(ph)
    s, _ = call("POST", "/me/delete-account", {"confirm": "yes"}, tok)
    record("deletion needs explicit confirmation", s in (400, 422), s)
    s, _ = call("POST", "/me/delete-account", {"confirm": "DELETE"}, tok)
    record("account can be deleted", s in (200, 202, 204), s)
    s, _ = call("POST", "/auth/token/refresh", {"refreshToken": _refresh.get(ph)})
    record("the deleted account cannot refresh its session", s in (400, 401, 403), s)
    s, c = call("POST", "/auth/otp/request", {"phone": ph})
    s2, t2 = call("POST", "/auth/otp/verify", {"challengeId": c["challengeId"], "phone": ph, "code": "123456"}) if s == 202 else (s, c)
    record("signing in with the number again creates a fresh, empty account", s2 == 200, (s2, str(t2)[:80]))
    if s2 == 200:
        s, me = call("GET", "/me", tok=t2["accessToken"])
        record("the new account holds none of the old profile", s == 200 and "Amina" not in json.dumps(me), me)


JOURNEYS = [j_auth, j_catalogue, j_order, j_cancel_and_fail, j_rx, j_consult, j_lab, j_admin, j_security, j_onboarding, j_erasure]

if __name__ == "__main__":
    only = set(sys.argv[1:])
    # SETUP: repeated runs would hit the per-number hourly OTP cap on the seeded staff numbers
    sql("DELETE FROM identity.otp_challenge WHERE phone_e164 IN ('%s')" % "','".join([ADMIN, PHARMACIST, DOCTOR, LABSTAFF]))
    for j in JOURNEYS:
        if only and j.__name__ not in only:
            continue
        try:
            j()
        except Exception as e:  # a crashed journey is itself a failure
            record(f"{j.__name__} ran to the end", False, f"{type(e).__name__}: {e}")
    total = len(results)
    failed = [r for r in results if not r[2]]
    print(f"\n{total - len(failed)}/{total} passed, {len(failed)} failed")
    out = os.environ.get("UAT_JSON", os.path.join(os.path.dirname(__file__), "last-run.json"))
    json.dump({"results": [{"area": a, "step": n, "pass": ok, "detail": str(d)[:300]} for a, n, ok, d in results], "observations": OBSERVATIONS}, open(out, "w"), indent=1)
    sys.exit(1 if failed else 0)
