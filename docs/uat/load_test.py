#!/usr/bin/env python3
"""
Load test for the Kora API. Each virtual user (VU) is its own client IP (X-Forwarded-For, trusted from loopback only)
and its own account, the way real phones would arrive. Run it against a throwaway database with the fake gateway:

    API=http://localhost:5182 PGDATABASE=healthmarket_load python3 docs/uat/load_test.py [browse race orders riders]

Results print as a table and go to docs/uat/load-results.json. Numbers from one laptop are indicative, not capacity.
"""
import json, os, random, statistics, subprocess, sys, threading, time, urllib.error, urllib.request
from concurrent.futures import ThreadPoolExecutor

API = os.environ.get("API", "http://localhost:5182").rstrip("/") + "/api/v1"
DB = os.environ.get("PGDATABASE", "healthmarket_load")
WUSE, IBU, PARA = "0190a001-0000-7000-8000-000000000001", "0190a002-0000-7000-8000-000000000002", "0190a002-0000-7000-8000-000000000001"
ADMIN = "+2348000000001"
LAT, LNG = 9.0781, 7.4712
RUN = random.randint(100, 999)
results = {}


def sql(q):
    return subprocess.run(["psql", "-d", DB, "-tAc", q], capture_output=True, text=True, check=True).stdout.strip()


class Client:
    def __init__(self, n):
        self.ip = f"10.{(n >> 16) & 255}.{(n >> 8) & 255}.{n & 255}"
        self.tok = None

    def call(self, method, path, body=None, key=None, timeout=30):
        h = {"X-Forwarded-For": self.ip}
        data = None
        if body is not None:
            data, h["content-type"] = json.dumps(body).encode(), "application/json"
        if self.tok:
            h["authorization"] = "Bearer " + self.tok
        if key:
            h["Idempotency-Key"] = key
        t = time.perf_counter()
        try:
            with urllib.request.urlopen(urllib.request.Request(API + path, method=method, data=data, headers=h), timeout=timeout) as r:
                raw = r.read()
                status = r.status
        except urllib.error.HTTPError as e:
            raw, status = e.read(), e.code
        except Exception:
            raw, status = b"", 0   # timeout or refused
        ms = (time.perf_counter() - t) * 1000
        try:
            payload = json.loads(raw) if raw else None
        except ValueError:
            payload = None
        return status, payload, ms

    def login(self, phone):
        s, c, _ = self.call("POST", "/auth/otp/request", {"phone": phone})
        if s != 202:
            raise RuntimeError(f"otp {phone}: {s} {c}")
        s, t, _ = self.call("POST", "/auth/otp/verify", {"challengeId": c["challengeId"], "phone": phone, "code": "123456"})
        if s != 200:
            raise RuntimeError(f"verify {phone}: {s} {t}")
        self.tok = t["accessToken"]
        return self


class Stats:
    def __init__(self):
        self.lock = threading.Lock()
        self.samples = {}   # endpoint -> [(status, ms)]

    def add(self, name, status, ms):
        with self.lock:
            self.samples.setdefault(name, []).append((status, ms))

    def table(self, seconds):
        rows = []
        for name, xs in sorted(self.samples.items()):
            ms = sorted(m for _, m in xs)
            codes = {}
            for s, _ in xs:
                codes[s] = codes.get(s, 0) + 1
            pct = lambda p: ms[min(len(ms) - 1, int(len(ms) * p))]
            rows.append({"endpoint": name, "requests": len(xs), "rps": round(len(xs) / seconds, 1), "p50": round(pct(0.50)),
                         "p95": round(pct(0.95)), "p99": round(pct(0.99)), "max": round(ms[-1]),
                         "errors": sum(n for s, n in codes.items() if s == 0 or s >= 500), "codes": codes})
        return rows


def show(title, rows, extra=None):
    print(f"\n== {title}")
    print(f"  {'endpoint':38} {'req':>6} {'rps':>7} {'p50':>6} {'p95':>6} {'p99':>6} {'max':>7} {'5xx/err':>8}  codes")
    for r in rows:
        print(f"  {r['endpoint']:38} {r['requests']:6} {r['rps']:7} {r['p50']:6} {r['p95']:6} {r['p99']:6} {r['max']:7} {r['errors']:8}  {r['codes']}")
    for k, v in (extra or {}).items():
        print(f"  {k}: {v}")
    results[title] = {"rows": rows, **(extra or {})}


def users(n, base):
    """n signed-in customers, created in parallel (this is itself the sign-in burst)."""
    st = Stats()

    def one(i):
        c = Client(base + i)
        t = time.perf_counter()
        c.login(f"+23480{base // 10000}{RUN}{i:04d}")   # a distinct number range per scenario
        st.add("sign-in (request + verify)", 200, (time.perf_counter() - t) * 1000)
        return c

    t0 = time.perf_counter()
    with ThreadPoolExecutor(50) as ex:
        clients = list(ex.map(one, range(n)))
    return clients, st, time.perf_counter() - t0


# ------------------------------------------------------------------ scenarios
def browse(vus=150, seconds=60):
    clients, signin, took = users(vus, 10_000)
    show(f"Sign-in burst ({vus} users at once)", signin.table(took))
    st, stop = Stats(), time.time() + seconds
    terms = ["paracetamol", "ibuprofen", "amoxicillin", "vitamin c", "malaria", "cough syrup", "loratadine", "metformin"]

    def loop(c):
        while time.time() < stop:
            r = random.random()
            if r < 0.45:
                s, _, ms = c.call("GET", f"/products/search?Q={random.choice(terms).replace(' ', '%20')}&Lat={LAT}&Lng={LNG}&RadiusM=5000&Limit=20")
                st.add("GET /products/search", s, ms)
            elif r < 0.65:
                s, _, ms = c.call("GET", f"/products/{random.choice([IBU, PARA])}/offers?Lat={LAT}&Lng={LNG}&RadiusM=5000")
                st.add("GET /products/{id}/offers", s, ms)
            elif r < 0.8:
                s, _, ms = c.call("GET", f"/pharmacies/nearby?Lat={LAT}&Lng={LNG}&RadiusM=5000")
                st.add("GET /pharmacies/nearby", s, ms)
            elif r < 0.9:
                s, _, ms = c.call("GET", "/orders")
                st.add("GET /orders", s, ms)
            else:
                s, _, ms = c.call("GET", "/me")
                st.add("GET /me", s, ms)
            time.sleep(random.uniform(1, 3))   # a person reading, then tapping

    with ThreadPoolExecutor(vus) as ex:
        list(ex.map(loop, clients))
    show(f"Browsing ({vus} users for {seconds}s)", st.table(seconds))


def race(vus=100, stock=20):
    sql(f"UPDATE pharmacy.listing SET stock_qty = {stock} WHERE pharmacy_id = '{WUSE}' AND product_id = '{IBU}'")
    clients, _, _ = users(vus, 20_000)
    st, gate = Stats(), threading.Barrier(vus)

    def buy(ic):
        i, c = ic
        gate.wait()   # everyone presses "Place order" at the same moment
        s, _, ms = c.call("POST", "/orders", {"pharmacyId": WUSE, "items": [{"productId": IBU, "qty": 1}], "fulfilment": "pickup"}, key=f"race-{RUN}-{i}")
        st.add("POST /orders (last units)", s, ms)
        return s

    t0 = time.perf_counter()
    with ThreadPoolExecutor(vus) as ex:
        codes = list(ex.map(buy, enumerate(clients)))
    left = sql(f"SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = '{WUSE}' AND product_id = '{IBU}'")
    show(f"Race for the last {stock} units ({vus} buyers at once)", st.table(time.perf_counter() - t0),
         {"orders created": codes.count(201), "refused (out of stock)": sum(1 for s in codes if s in (409, 422)),
          "stock left": left, "oversold": codes.count(201) > stock})


def orders(vus=80):
    sql(f"UPDATE pharmacy.listing SET stock_qty = 100000 WHERE pharmacy_id = '{WUSE}' AND product_id = '{PARA}'")
    clients, _, _ = users(vus, 30_000)
    st, placed = Stats(), []

    def flow(ic):
        i, c = ic
        s, o, ms = c.call("POST", "/orders", {"pharmacyId": WUSE, "items": [{"productId": PARA, "qty": 2}], "fulfilment": "pickup"}, key=f"ord-{RUN}-{i}")
        st.add("POST /orders", s, ms)
        if s != 201:
            return
        s, p, ms = c.call("POST", f"/orders/{o['id']}/pay", {}, key=f"pay-{RUN}-{i}")
        st.add("POST /orders/{id}/pay", s, ms)
        if s != 200:
            return
        s, _, ms = c.call("POST", f"/dev/payments/{p['reference']}/succeed")
        st.add("payment confirmed (webhook path)", s, ms)
        placed.append((c, o["id"]))

    t0 = time.perf_counter()
    with ThreadPoolExecutor(vus) as ex:
        list(ex.map(flow, enumerate(clients)))
    took = time.perf_counter() - t0
    # How long until every paid order is 'placed' (the outbox has delivered OrderPaid).
    deadline, waiting = time.time() + 120, set(oid for _, oid in placed)
    t1 = time.perf_counter()
    while waiting and time.time() < deadline:
        ids = "','".join(waiting)
        done = sql(f"SELECT id FROM orders.customer_order WHERE id IN ('{ids}') AND status = 'placed'").split()
        waiting -= set(done)
        time.sleep(0.5)
    show(f"Place and pay ({vus} customers at once)", st.table(took),
         {"orders paid": len(placed), "all shown as placed after": f"{time.perf_counter() - t1:.1f}s" if not waiting else f"{len(waiting)} still waiting after 120s"})


def riders(n=60, seconds=40):
    admin = Client(1).login(ADMIN)
    phones = [f"+234809{RUN}{i:04d}"[:14] for i in range(n)]
    with ThreadPoolExecutor(20) as ex:
        list(ex.map(lambda p: admin.call("POST", "/admin/riders", {"phone": p, "vehicle": "Motorcycle", "plate": None, "coldChain": False}), phones))
    clients = []
    with ThreadPoolExecutor(30) as ex:
        clients = list(ex.map(lambda ip: Client(40_000 + ip[0]).login(ip[1]), enumerate(phones)))
    st, stop = Stats(), time.time() + seconds

    def ride(c):
        lat, lng = LAT + random.uniform(-0.02, 0.02), LNG + random.uniform(-0.02, 0.02)
        s, _, ms = c.call("POST", "/rider/status", {"online": True, "lat": lat, "lng": lng})
        st.add("POST /rider/status", s, ms)
        while time.time() < stop:
            lat, lng = lat + random.uniform(-0.0005, 0.0005), lng + random.uniform(-0.0005, 0.0005)
            s, _, ms = c.call("POST", "/rider/location", {"lat": lat, "lng": lng, "jobId": None})
            st.add("POST /rider/location", s, ms)
            s, _, ms = c.call("GET", "/rider/jobs/available")
            st.add("GET /rider/jobs/available", s, ms)
            time.sleep(1)   # the app sends about once a second when moving

    with ThreadPoolExecutor(n) as ex:
        list(ex.map(ride, clients))
    show(f"Riders online ({n} sending location every second for {seconds}s)", st.table(seconds))


SCENARIOS = {"browse": browse, "race": race, "orders": orders, "riders": riders}

if __name__ == "__main__":
    for name in sys.argv[1:] or list(SCENARIOS):
        SCENARIOS[name]()
    json.dump(results, open(os.path.join(os.path.dirname(__file__), "load-results.json"), "w"), indent=1)
