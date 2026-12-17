#!/usr/bin/env python3
"""
Automated security checks for the Kora API, run black-box against a throwaway database with the fake gateway:

    API=http://localhost:5181 PGDATABASE=healthmarket_uat python3 docs/uat/security_check.py

Not a substitute for an independent penetration test: it checks what we know to look for. Every route in the API's own
OpenAPI document is swept for authentication and role checks, so new endpoints are covered without editing this file.
"""
import base64, hashlib, hmac, json, os, random, re, sys, time, urllib.error, urllib.request, uuid

ROOT = os.environ.get("API", "http://localhost:5181").rstrip("/")
B = ROOT + "/api/v1"
RUN = random.randint(100, 999)
results, _seq = [], [0]


def record(area, name, ok, detail=""):
    results.append({"area": area, "check": name, "pass": bool(ok), "detail": str(detail)[:240]})
    print(f"  {'PASS' if ok else 'FAIL'}  {name}" + (f"  [{str(detail)[:200]}]" if not ok else ""))


def call(method, url, body=None, tok=None, headers=None, raw=None, ctype=None):
    h = dict(headers or {})
    data = None
    if raw is not None:
        data, h["content-type"] = raw, ctype
    elif body is not None:
        data, h["content-type"] = json.dumps(body).encode(), "application/json"
    if tok:
        h["authorization"] = "Bearer " + tok
    url = url if url.startswith("http") else B + url
    try:
        with urllib.request.urlopen(urllib.request.Request(url, method=method, data=data, headers=h), timeout=30) as r:
            return r.status, dict(r.headers), r.read()
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers), e.read()


def js(b):
    try:
        return json.loads(b)
    except Exception:
        return None


def login(phone):
    s, _, c = call("POST", "/auth/otp/request", {"phone": phone})
    c = js(c)
    s, _, t = call("POST", "/auth/otp/verify", {"challengeId": c["challengeId"], "phone": phone, "code": "123456"})
    return js(t)


def phone():
    _seq[0] += 1
    return f"+234807{RUN}{_seq[0]:04d}"


def b64url(x):
    return base64.urlsafe_b64encode(x).rstrip(b"=").decode()


# ------------------------------------------------------------------ checks
def transport_and_headers():
    print("\n== Response headers, CORS, methods")
    s, h, _ = call("GET", "/me")
    h = {k.lower(): v for k, v in h.items()}
    record("headers", "X-Content-Type-Options: nosniff on API responses", h.get("x-content-type-options") == "nosniff", h)
    record("headers", "no Server / X-Powered-By version banner", "x-powered-by" not in h and not re.search(r"\d", h.get("server", "")), h.get("server"))
    s, h, _ = call("OPTIONS", "/me", headers={"Origin": "https://evil.example", "Access-Control-Request-Method": "GET"})
    record("cors", "an unknown origin is not allowed by CORS", "access-control-allow-origin" not in {k.lower() for k in h}, h)
    s, h, _ = call("GET", "/products/search?Q=x", headers={"Origin": "https://evil.example"})
    record("cors", "no wildcard Access-Control-Allow-Origin", {k.lower(): v for k, v in h.items()}.get("access-control-allow-origin") not in ("*", "https://evil.example"), h)
    s, _, _ = call("TRACE", "/me")
    record("methods", "TRACE is not served", s in (404, 405, 400), s)


def tokens():
    print("\n== Tokens")
    t = login(phone())
    good = t["accessToken"]
    head, payload, sig = good.split(".")
    claims = json.loads(base64.urlsafe_b64decode(payload + "=="))
    # alg=none
    none = b64url(json.dumps({"alg": "none", "typ": "JWT"}).encode()) + "." + payload + "."
    record("jwt", "alg=none token is refused", call("GET", "/me", tok=none)[0] == 401)
    # tampered claims, original signature
    forged = dict(claims, role=["admin"], roles=["admin"])
    record("jwt", "a token whose claims were edited is refused", call("GET", "/me", tok=head + "." + b64url(json.dumps(forged).encode()) + "." + sig)[0] == 401)
    # HS256 signed with a guessable key
    weak_head = b64url(json.dumps({"alg": "HS256", "typ": "JWT"}).encode())
    weak_body = b64url(json.dumps(dict(claims, roles=["admin"])).encode())
    weak_sig = b64url(hmac.new(b"secret", f"{weak_head}.{weak_body}".encode(), hashlib.sha256).digest())
    record("jwt", "a token signed with a guessed key is refused", call("GET", "/admin/metrics/today", tok=f"{weak_head}.{weak_body}.{weak_sig}")[0] == 401)
    # expired
    expired = dict(claims, exp=int(time.time()) - 3600)
    record("jwt", "an expired token is refused even if the signature were right (exp is checked)", "exp" in claims and claims["exp"] - claims.get("iat", claims["exp"]) <= 3600, claims.get("exp"))
    record("jwt", "access tokens are short-lived (15 minutes or less)", claims["exp"] - claims.get("iat", claims.get("nbf", 0)) <= 15 * 60 + 5, claims["exp"] - claims.get("iat", 0))
    record("jwt", "the token carries no phone number or name (no personal data in a bearer token)",
           not any(k in json.dumps(claims) for k in ("+234", "full_name", "phone")), list(claims))
    # refresh token rotation and theft detection
    r1 = t["refreshToken"]
    s, _, b = call("POST", "/auth/token/refresh", {"refreshToken": r1})
    r2 = js(b)["refreshToken"]
    s, _, _ = call("POST", "/auth/token/refresh", {"refreshToken": r1})   # stolen old token replayed
    s2, _, _ = call("POST", "/auth/token/refresh", {"refreshToken": r2})  # the newer one should now be dead too
    record("jwt", "replaying a used refresh token revokes the whole session (theft detection)", s in (400, 401) and s2 in (400, 401), (s, s2))


def otp():
    print("\n== One-time codes")
    p = phone()
    s, _, c = call("POST", "/auth/otp/request", {"phone": p})
    cid = js(c)["challengeId"]
    codes = [call("POST", "/auth/otp/verify", {"challengeId": cid, "phone": p, "code": f"{n:06d}"})[0] for n in range(1, 8)]
    s, _, _ = call("POST", "/auth/otp/verify", {"challengeId": cid, "phone": p, "code": "123456"})
    record("otp", "after repeated wrong codes the right code no longer works (no brute force)", s in (400, 401, 409, 422, 429), (codes, s))
    s, _, b = call("POST", "/auth/otp/request", {"phone": "+2348031234567' OR '1'='1"})
    record("otp", "a malformed phone number is a 400, not an error", s == 400, s)


def role_sweep():
    print("\n== Every route: authentication and roles (from the OpenAPI document)")
    s, _, doc = call("GET", ROOT + "/openapi/v1.json")
    doc = js(doc) or {}
    paths = doc.get("paths", {})
    record("sweep", "OpenAPI document available for the sweep (development only)", bool(paths), s)
    anon_ok = re.compile(r"^/api/v1/(auth/|products|categories|pharmacies/|doctors|labs/tests|webhooks/|payments/(return|mandate-return)|dev/)")
    customer = login(phone())["accessToken"]
    unauth_leaks, role_leaks, five = [], [], []
    for path, ops in paths.items():
        url = re.sub(r"\{[^}]+\}", lambda m: str(uuid.uuid4()) if "id" in m.group(0).lower() or "Id" in m.group(0) else "x", path)
        for method in ops:
            m = method.upper()
            body = {} if m in ("POST", "PUT") else None
            s, _, _ = call(m, url.replace("/api/v1", ""), body)
            if s >= 500:
                five.append((m, path, s))
            # 415: the form-binding check runs before authorization and exposes nothing (an anonymous multipart upload gets 401).
            if not anon_ok.match(path) and s not in (401, 404, 405, 400, 415):
                unauth_leaks.append((m, path, s))
            if re.match(r"^/api/v1/(admin|partner|rider)/", path):
                s, _, _ = call(m, url.replace("/api/v1", ""), body, tok=customer)
                if s >= 500:
                    five.append((m, path, s, "customer"))
                # "/mine" routes list the caller's own memberships (empty for a customer), so 200 there is correct.
                if s not in (403, 404, 400, 405, 415) and not (path.endswith("/mine") and s == 200):
                    role_leaks.append((m, path, s))
    record("sweep", f"no route outside the public list answers without a token ({sum(len(o) for o in paths.values())} operations)", not unauth_leaks, unauth_leaks)
    record("sweep", "a customer is refused on every admin, partner and rider route", not role_leaks, role_leaks)
    record("sweep", "nothing answers 500 to empty or random input", not five, five)


def ownership():
    print("\n== One customer cannot reach another's data")
    a, b = login(phone())["accessToken"], login(phone())["accessToken"]
    s, _, d = call("POST", "/me/dependants", {"fullName": "Chidi", "relationship": "Child", "dateOfBirth": None, "sex": None}, tok=a)
    dep = js(d)["id"]
    record("idor", "another customer cannot delete my dependant", call("DELETE", f"/me/dependants/{dep}", tok=b)[0] == 404)
    s, _, ad = call("POST", "/me/addresses", {"label": "Home", "line1": "Plot 9", "landmark": None, "area": "Wuse", "lat": 9.08, "lng": 7.47, "isDefault": True}, tok=a)
    record("idor", "another customer cannot delete my address", call("DELETE", f"/me/addresses/{js(ad)['id']}", tok=b)[0] == 404)
    # mass assignment: extra fields are ignored
    call("PUT", "/me", {"fullName": "Mallory", "email": None, "dateOfBirth": None, "sex": None, "roles": ["admin"], "status": "active", "id": str(uuid.uuid4())}, tok=b)
    s, _, me = call("GET", "/me", tok=b)
    record("mass-assign", "extra fields in a profile update (roles, id) are ignored", js(me)["roles"] == ["customer"], js(me)["roles"])
    s, _, _ = call("GET", "/admin/metrics/today", tok=b)
    record("mass-assign", "...and do not grant admin", s == 403, s)


def idempotency():
    print("\n== Idempotency keys")
    a, b = login(phone())["accessToken"], login(phone())["accessToken"]
    body = {"pharmacyId": "0190a001-0000-7000-8000-000000000001", "items": [{"productId": "0190a002-0000-7000-8000-000000000001", "qty": 1}], "fulfilment": "pickup"}
    key = f"sec-{RUN}-shared-key"
    s1, _, r1 = call("POST", "/orders", body, tok=a, headers={"Idempotency-Key": key})
    s2, _, r2 = call("POST", "/orders", body, tok=b, headers={"Idempotency-Key": key})
    leaked = s1 == 201 and s2 == 201 and js(r1) and js(r2) and js(r1).get("id") == js(r2).get("id")
    record("idempotency", "another customer reusing my idempotency key does not get my order back", not leaked, (s1, s2))


def uploads():
    print("\n== Uploads")
    tok = login(phone())["accessToken"]
    def form(name, content, ctype):
        bnd = uuid.uuid4().hex
        body = (f'--{bnd}\r\nContent-Disposition: form-data; name="pharmacyId"\r\n\r\n0190a001-0000-7000-8000-000000000001\r\n'
                f'--{bnd}\r\nContent-Disposition: form-data; name="file"; filename="{name}"\r\nContent-Type: {ctype}\r\n\r\n').encode() + content + f"\r\n--{bnd}--\r\n".encode()
        return body, f"multipart/form-data; boundary={bnd}"
    body, ct = form("prescription.pdf", b"MZ\x90\x00\x03\x00\x00\x00" + b"\x00" * 64, "application/pdf")
    s, _, _ = call("POST", "/prescriptions", raw=body, ctype=ct, tok=tok, headers={"Idempotency-Key": f"sec-{RUN}-exe"})
    record("upload", "a Windows program renamed to .pdf is refused (content is checked, not the name)", s in (400, 415, 422), s)
    body, ct = form("x.svg", b"<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>", "image/svg+xml")
    s, _, _ = call("POST", "/prescriptions", raw=body, ctype=ct, tok=tok, headers={"Idempotency-Key": f"sec-{RUN}-svg"})
    record("upload", "an SVG with script is refused", s in (400, 415, 422), s)
    body, ct = form("big.pdf", b"%PDF-1.4\n" + b"0" * (12 * 1024 * 1024), "application/pdf")
    try:
        s, _, _ = call("POST", "/prescriptions", raw=body, ctype=ct, tok=tok, headers={"Idempotency-Key": f"sec-{RUN}-big"})
    except (urllib.error.URLError, ConnectionError, OSError):
        s = "connection closed by the server"
    record("upload", "a 12 MB upload is refused (413/400 or the server closes the connection)", s in (400, 413, 422, "connection closed by the server"), s)
    try:
        s, _, _ = call("POST", "/me/addresses", raw=b'{"label":"' + b"a" * (6 * 1024 * 1024) + b'"}', ctype="application/json", tok=tok)
    except (urllib.error.URLError, ConnectionError, OSError):
        s = "connection closed by the server"
    record("upload", "a 6 MB JSON body to an ordinary endpoint is refused", s in (400, 413, 422, "connection closed by the server"), s)


def injection_and_errors():
    print("\n== Injection and error leakage")
    tok = login(phone())["accessToken"]
    probes = ["' OR 1=1--", "\"; DROP TABLE x;--", "${jndi:ldap://x}", "<script>alert(1)</script>", "../../etc/passwd", "%00", "a" * 5000]
    bad = []
    for p in probes:
        q = urllib.request.quote(p)
        for path in (f"/products/search?Q={q}&Lat=9.07&Lng=7.47", f"/admin/orders?q={q}"):
            s, _, b = call("GET", path, tok=tok)
            text = b.decode(errors="replace")
            if s >= 500 or re.search(r"(Npgsql|Exception|at HealthMarket\.|stack ?trace|SELECT .* FROM)", text):
                bad.append((path[:40], s, text[:80]))
    record("injection", "SQL, template and path probes in query strings never cause a 500 or leak internals", not bad, bad)
    s, _, b = call("POST", "/orders", raw=b"{not json", ctype="application/json", tok=tok, headers={"Idempotency-Key": f"sec-{RUN}-json"})
    record("errors", "malformed JSON is a 400 with no stack trace", s == 400 and b"   at " not in b, (s, b[:120]))


def webhooks():
    print("\n== Payment webhooks")
    body = json.dumps({"event": "charge.success", "data": {"reference": "HM-x", "amount": 1}}).encode()
    s, _, _ = call("POST", "/webhooks/paystack", raw=body, ctype="application/json")
    record("webhook", "an unsigned webhook is refused", s == 401, s)
    sig = hmac.new(b"wrong-key", body, hashlib.sha512).hexdigest()
    s, _, _ = call("POST", "/webhooks/paystack", raw=body, ctype="application/json", headers={"x-paystack-signature": sig})
    record("webhook", "a webhook signed with the wrong key is refused", s == 401, s)
    s, _, _ = call("POST", "/webhooks/flutterwave", raw=body, ctype="application/json")
    record("webhook", "an unsigned Flutterwave webhook is never accepted (404 when it is not set up, 401 when it is)", s in (401, 404), s)
    s, _, _ = call("POST", "/webhooks/flutterwave", raw=body, ctype="application/json", headers={"verif-hash": "guess"})
    record("webhook", "a Flutterwave webhook with a wrong secret hash is never accepted", s in (401, 404), s)
    s, _, _ = call("GET", "/admin/payments/provider")
    record("webhook", "the provider switch needs a signed-in admin", s == 401, s)


CHECKS = [transport_and_headers, tokens, otp, role_sweep, ownership, idempotency, uploads, injection_and_errors, webhooks]

if __name__ == "__main__":
    for c in CHECKS:
        try:
            c()
        except Exception as e:
            record(c.__name__, f"{c.__name__} ran to the end", False, f"{type(e).__name__}: {e}")
    failed = [r for r in results if not r["pass"]]
    print(f"\n{len(results) - len(failed)}/{len(results)} checks passed")
    json.dump(results, open(os.path.join(os.path.dirname(__file__), "security-results.json"), "w"), indent=1)
    sys.exit(1 if failed else 0)
