"""Sets up one open video consult on the built-in call and prints what video_call_check.mjs needs (as JSON)."""
import datetime, json, sys
import uat_api as u

adm = u.login(u.ADMIN)
s, r = u.call("PUT", "/admin/integrations/video", {"values": {"provider": "builtin"}}, adm)
assert s == 200, (s, r)
dt = u.login(u.DOCTOR)
did = u.call("GET", "/partner/doctors/mine", tok=dt)[1][0]["id"]
tok = u.login(u.fresh_phone())
start = None
for i in range(1, 9):
    day = (datetime.date.today() + datetime.timedelta(days=i)).isoformat()
    s, slots = u.call("GET", f"/doctors/{did}/slots?date={day}", tok=tok)
    if s == 200 and slots:
        start = slots[-1]["startsAt"]
        break
s, c = u.call("POST", "/consults", {"doctorId": did, "startsAt": start, "mode": "video", "reason": "Built-in call check"}, tok)
assert s == 201, (s, c)
cid = c["id"]
s, p = u.pay(tok, "consults", cid, "video-" + cid[:8])
assert s == 200, (s, p)
u.wait_for(lambda: u.call("GET", f"/consults/{cid}", tok=tok)[1].get("status") == "confirmed" or None, 30)
# Earlier checks leave open consults around now: close them so this one can take the time.
u.sql(f"UPDATE consult.booking SET status = 'cancelled' WHERE doctor_id = '{did}' AND id <> '{cid}' AND status IN ('confirmed','in_progress','completed') AND ends_at > now() - interval '2 hours' AND starts_at < now() + interval '2 hours'")
u.sql(f"UPDATE consult.booking SET starts_at = now() + interval '2 minutes', ends_at = now() + interval '32 minutes' WHERE id = '{cid}'")
s, v = u.call("POST", f"/consults/{cid}/video", {}, tok)
assert s == 200 and v["provider"] == "builtin", (s, v)
json.dump({"consult": cid, "patient": tok, "doctor": dt, "check": r["check"]}, sys.stdout)
