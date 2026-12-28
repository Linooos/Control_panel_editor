# E2E-only test provider for native C# Hub (not part of release; Python is only the test device-provider).
# Reads hub discovery token at runtime; never prints or logs tokens.
import datetime
import json
import os
import sys
import time
import traceback
import urllib.error
import urllib.request

HUB = r"C:\Users\pc\AppData\Local\WinControlBarDeck\v2\hub.json"
LOGPATH = r"C:\WCB\logs\v4-native-provider.jsonl"
STATEPATH = r"C:\WCB\logs\v4-native-provider-state.json"
PIDPATH = r"C:\WCB\logs\v4-native-provider.pid"
PIDV = "s1s2.demo"
OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))
STATE = {"provider": PIDV, "pid": os.getpid(), "started": None, "registered": False,
         "eventsSeen": 0, "patches": 0, "lastEvent": None, "lastPatch": None,
         "negative": {}, "lastError": None}


def now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def save_state():
    tmp = STATEPATH + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(STATE, f, ensure_ascii=False, indent=1)
    os.replace(tmp, STATEPATH)


def log(kind, **kw):
    rec = {"ts": now(), "kind": kind}
    rec.update(kw)
    with open(LOGPATH, "a", encoding="utf-8") as f:
        f.write(json.dumps(rec, ensure_ascii=False, separators=(",", ":")) + "\n")


def load_hub():
    with open(HUB, "r", encoding="utf-8") as f:
        return json.load(f)


def http(method, path, body=None, timeout=5.0):
    hub = load_hub()
    url = "http://127.0.0.1:%d%s" % (int(hub["port"]), path)
    data = None if body is None else json.dumps(body, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    req = urllib.request.Request(url, data=data, method=method)
    req.add_header("Authorization", "Bearer " + hub["token"])
    if data is not None:
        req.add_header("Content-Type", "application/json")
    try:
        with OPENER.open(req, timeout=timeout) as r:
            raw = r.read().decode("utf-8")
            return r.status, (json.loads(raw) if raw else None)
    except urllib.error.HTTPError as e:
        raw = e.read().decode("utf-8", "replace")
        try:
            j = json.loads(raw)
        except Exception:
            j = {"raw": raw[:300]}
        return e.code, j


def err_code(body):
    if not isinstance(body, dict):
        return None
    e = body.get("error")
    if isinstance(e, dict):
        return e.get("code")
    if isinstance(e, str):
        return e
    return body.get("code")


def find_item(snap, gid, iid):
    for p in (snap or {}).get("providers", []):
        if p.get("id") != PIDV:
            continue
        for g in p.get("groups", []):
            if g.get("id") == gid:
                for it in g.get("items", []):
                    if it.get("id") == iid:
                        return g, it
    return None, None


def snapshot_item(gid, iid):
    st, snap = http("GET", "/v4/snapshot?provider=" + PIDV)
    if st != 200:
        return st, None
    return st, find_item(snap, gid, iid)[1]


def build_patch(it, ack_op):
    body = {"id": it["id"], "slot": it["slot"], "kind": it["kind"],
            "stateRev": int(it["stateRev"]) + 1, "props": dict(it["props"])}
    if ack_op:
        body["ackOpId"] = ack_op
    return body


def handle_event(env):
    ev = env.get("event") if isinstance(env, dict) else None
    if not isinstance(ev, dict):
        return
    typ = ev.get("type")
    gid = ev.get("groupId")
    iid = ev.get("itemId")
    STATE["eventsSeen"] += 1
    STATE["lastEvent"] = {"seq": env.get("seq"), "type": typ, "groupId": gid, "itemId": iid,
                          "value": ev.get("value"), "hasOpId": bool(ev.get("opId")), "opId": ev.get("opId")}
    log("event_received", seq=env.get("seq"), event=ev)
    if typ not in ("toggle", "commit"):
        return  # click / more / change are ephemeral preview-only events (no ack)
    st, it = snapshot_item(gid, iid)
    if it is None:
        log("patch_skipped_no_item", seq=env.get("seq"), type=typ, snapshotStatus=st)
        return
    body = build_patch(it, ev.get("opId"))
    if typ == "toggle":
        body["props"]["checked"] = bool(ev.get("value"))
    else:
        body["props"]["value"] = ev.get("value")
    pst, res = http("POST", "/v4/providers/%s/patch/%s" % (PIDV, gid), body)
    summary = {"seq": env.get("seq"), "type": typ, "groupId": gid, "itemId": iid, "httpStatus": pst,
               "result": (res or {}).get("result") if isinstance(res, dict) else None,
               "applied": (res or {}).get("applied") if isinstance(res, dict) else None,
               "acked": (res or {}).get("acked") if isinstance(res, dict) else None,
               "stateRev": (res or {}).get("stateRev") if isinstance(res, dict) else None,
               "snapshotSeq": (res or {}).get("snapshotSeq") if isinstance(res, dict) else None,
               "errorCode": err_code(res)}
    log("patch_result", **summary)
    STATE["lastPatch"] = summary
    if pst == 200:
        STATE["patches"] += 1
    _, after = snapshot_item(gid, iid)
    if after:
        p = after.get("props", {})
        alt = {"stateRev": after.get("stateRev"), "checked": p.get("checked"), "value": p.get("value"),
               "enabled": p.get("enabled"), "pending": after.get("pending")}
        log("snapshot_after_patch", seq=env.get("seq"), groupId=gid, itemId=iid, item=alt)


def main():
    with open(PIDPATH, "w", encoding="utf-8") as f:
        f.write(str(os.getpid()))
    STATE["started"] = now()
    save_state()
    # 1) negative: register must reject metadata fields (App owns title/order)
    st, body = http("POST", "/v4/providers/%s/register" % PIDV, {"title": "Provider owned title", "order": 1})
    STATE["negative"]["register_metadata"] = {"httpStatus": st, "code": err_code(body)}
    log("negative_register_metadata", httpStatus=st, code=err_code(body),
        path=(body.get("error") or {}).get("path") if isinstance(body.get("error"), dict) else None)
    # 2) negative: provider publish is permanently forbidden
    st, body = http("POST", "/v4/providers/%s/publish" % PIDV, {"groups": []})
    STATE["negative"]["publish"] = {"httpStatus": st, "code": err_code(body)}
    log("negative_publish", httpStatus=st, code=err_code(body))
    # 3) real register with empty strict JSON object and no metadata
    st, body = http("POST", "/v4/providers/%s/register" % PIDV, {})
    STATE["registered"] = st in (200, 201)
    log("register", httpStatus=st, ok=(body or {}).get("ok"), created=(body or {}).get("created"),
        online=(body or {}).get("online"), leaseEpoch=(body or {}).get("leaseEpoch"),
        hasTitle="title" in (body or {}), hasOrder="order" in (body or {}), code=err_code(body))
    save_state()
    last_register_attempt = time.time()
    while True:
        try:
            st, body = http("GET", "/v4/providers/%s/events" % PIDV)
            if st == 200:
                events = (body or {}).get("events") or []
                for env in events:
                    handle_event(env)
                if events:
                    save_state()
            else:
                code = err_code(body)
                STATE["lastError"] = {"at": now(), "eventsStatus": st, "code": code}
                log("events_error", httpStatus=st, code=code)
                if st in (404, 409) and time.time() - last_register_attempt > 0.4:
                    rst, rbody = http("POST", "/v4/providers/%s/register" % PIDV, {})
                    last_register_attempt = time.time()
                    STATE["registered"] = rst in (200, 201)
                    log("re_register", httpStatus=rst, code=err_code(rbody),
                        leaseEpoch=(rbody or {}).get("leaseEpoch") if isinstance(rbody, dict) else None)
                    save_state()
            time.sleep(0.6)
        except Exception as e:
            STATE["lastError"] = {"at": now(), "exception": repr(e)}
            log("loop_exception", error=repr(e), trace=traceback.format_exc()[-800:])
            save_state()
            time.sleep(1.0)


if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        log("fatal", error=repr(e), trace=traceback.format_exc()[-1500:])
        raise
