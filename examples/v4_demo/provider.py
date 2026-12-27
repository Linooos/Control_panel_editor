#!/usr/bin/env python3
"""Runnable wcb.v4 Provider demo: slider + state button with correct ack.

It publishes one ``v4.slider_with_state`` group, pulls toggle/commit/change
events, and answers toggle/commit with an authoritative patch that carries a
new ``stateRev`` and the event's ``ackOpId`` in the same item.

Usage:
    python examples/v4_demo/provider.py --hub-file <state-dir>/hub.json
    python examples/v4_demo/provider.py --base-url http://127.0.0.1:PORT --token TOKEN
"""
from __future__ import annotations

import argparse
import json
import os
import signal
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, os.path.join(ROOT, "src", "sdk"))

import wcb.v4 as v4  # noqa: E402
from wcb.v4 import ProviderError, RevisionConflictError  # noqa: E402

GROUP_ID = "fan"
AUTOMATION_SLIDER = "Fan duty"
AUTOMATION_SWITCH = "WiFi"


def emit(event, **fields):
    obj = {"event": event, **fields}
    print(json.dumps(obj, ensure_ascii=True, separators=(",", ":")), flush=True)


def _number(value):
    return int(value) if isinstance(value, float) and value.is_integer() else value


def main(argv=None):
    ap = argparse.ArgumentParser(description="wcb.v4 Provider demo")
    ap.add_argument("--hub-file", help="path to Hub state_dir/hub.json")
    ap.add_argument("--base-url", help="explicit Hub base_url (http://127.0.0.1:<port>)")
    ap.add_argument("--token", help="explicit Hub write token (with --base-url)")
    ap.add_argument("--provider-id", default="v4.demo")
    ap.add_argument("--title", default="V4 演示控件")
    ap.add_argument("--order", type=int, default=30)
    ap.add_argument("--duration", type=float, default=None,
                    help="optional run time in seconds; default runs until interrupted")
    ap.add_argument("--poll-interval", type=float, default=0.05)
    ap.add_argument("--event-log", help="optional JSONL file for raw polled envelopes")
    args = ap.parse_args(argv)

    if (args.base_url is None) != (args.token is None):
        ap.error("--base-url and --token must be provided together")
    if args.duration is not None and args.duration < 0:
        ap.error("--duration must be >= 0")
    if args.poll_interval <= 0:
        ap.error("--poll-interval must be > 0")

    if args.base_url is not None:
        hub = v4.Hub(args.base_url, args.token)
    else:
        hub = v4.Hub.discover(args.hub_file)

    provider = hub.provider(args.provider_id, title=args.title, order=args.order)
    state = {"duty": 40, "wifi": False}
    rev = {"duty": 1, "wifi": 1}

    def slider(rev_value=None, ack_op_id=None):
        return v4.slider_item(
            "duty", min=0, max=100, step=5, value=state["duty"], unit="%",
            state_rev=rev["duty"] if rev_value is None else rev_value,
            ack_op_id=ack_op_id, automationName=AUTOMATION_SLIDER,
        )

    def switch(rev_value=None, ack_op_id=None):
        return v4.state_button_item(
            "wifi", label="WiFi", checked=state["wifi"],
            state_rev=rev["wifi"] if rev_value is None else rev_value,
            ack_op_id=ack_op_id, automationName=AUTOMATION_SWITCH,
        )

    def group_doc():
        return v4.group(
            GROUP_ID,
            title="风扇控制",
            template="v4.slider_with_state",
            items=[slider(), switch()],
        )

    def resync_from_snapshot():
        snap = provider.snapshot()
        for prov in snap.get("providers", []):
            if prov.get("id") != provider.id:
                continue
            for item_group in prov.get("groups", []):
                if item_group.get("id") != GROUP_ID:
                    continue
                for item in item_group.get("items", []):
                    props = item.get("props", {})
                    if item.get("id") == "duty":
                        state["duty"] = props.get("value", state["duty"])
                        rev["duty"] = max(rev["duty"], int(item.get("stateRev", 0)))
                    elif item.get("id") == "wifi":
                        state["wifi"] = bool(props.get("checked", state["wifi"]))
                        rev["wifi"] = max(rev["wifi"], int(item.get("stateRev", 0)))

    def handle(envelope):
        event = envelope["event"]
        etype = event.get("type")
        item_id = event.get("itemId")
        if event.get("groupId") != GROUP_ID:
            return
        if etype == "change" and item_id == "duty":
            emit("preview", gestureId=event.get("gestureId"), value=_number(event.get("value")))
            return
        if etype == "toggle" and item_id == "wifi":
            desired = bool(event["value"])
            new_rev = rev["wifi"] + 1
            previous = state["wifi"]
            state["wifi"] = desired
            try:
                result = provider.patch_item(
                    GROUP_ID, switch(new_rev, event["opId"])
                )
            except ProviderError:
                state["wifi"] = previous
                raise
            if result.get("applied"):
                rev["wifi"] = new_rev
            emit(
                "ack", type="toggle", itemId="wifi", opId=event["opId"],
                value=desired, stateRev=new_rev, result=result.get("result"),
                acked=result.get("acked"),
            )
            return
        if etype == "commit" and item_id == "duty":
            value = _number(event["value"])
            new_rev = rev["duty"] + 1
            previous = state["duty"]
            state["duty"] = value
            try:
                result = provider.patch_item(
                    GROUP_ID, slider(new_rev, event["opId"])
                )
            except ProviderError:
                state["duty"] = previous
                raise
            if result.get("applied"):
                rev["duty"] = new_rev
            emit(
                "ack", type="commit", itemId="duty", opId=event["opId"],
                gestureId=event.get("gestureId"), value=value,
                stateRev=new_rev, result=result.get("result"),
                acked=result.get("acked"),
            )
            return
        emit("ignored", type=etype, itemId=item_id)

    stop = False

    def _signal(_signum, _frame):
        nonlocal stop
        stop = True

    for sig in (signal.SIGINT, signal.SIGTERM):
        try:
            signal.signal(sig, _signal)
        except (ValueError, OSError):
            pass

    event_fh = None
    if args.event_log:
        parent = os.path.dirname(os.path.abspath(args.event_log))
        if parent:
            os.makedirs(parent, exist_ok=True)
        event_fh = open(args.event_log, "a", encoding="utf-8")

    deadline = time.monotonic() + args.duration if args.duration is not None else None
    try:
        reg = provider.register()
        emit("provider_registered", provider=provider.id, created=reg.get("created"),
             title=reg.get("title"), order=reg.get("order"))
        pub = provider.publish_group(group_doc())
        emit("group_published", provider=provider.id, groupId=GROUP_ID,
             result=pub.get("result"), template=pub.get("template"))

        while not stop:
            try:
                envelopes = provider.poll_events()
            except ProviderError as exc:
                emit("poll_error", status=exc.status, code=exc.code, message=exc.message)
                if exc.code in ("unknown_provider", "unauthorized"):
                    break
                envelopes = []
            for envelope in envelopes:
                if event_fh is not None:
                    event_fh.write(json.dumps(
                        envelope, ensure_ascii=False, separators=(",", ":")
                    ) + "\n")
                    event_fh.flush()
                try:
                    handle(envelope)
                except RevisionConflictError as exc:
                    emit("revision_conflict", opId=envelope["event"].get("opId"),
                         status=exc.status, code=exc.code,
                         currentStateRev=exc.current_state_rev, message=exc.message)
                    try:
                        resync_from_snapshot()
                    except ProviderError as sync_exc:
                        emit("resync_error", status=sync_exc.status, code=sync_exc.code)
                except ProviderError as exc:
                    emit("patch_error", opId=envelope["event"].get("opId"),
                         status=exc.status, code=exc.code, path=exc.path,
                         message=exc.message)
            if deadline is not None and time.monotonic() >= deadline:
                break
            if not envelopes:
                time.sleep(args.poll_interval)
    except ProviderError as exc:
        emit("fatal", status=exc.status, code=exc.code, path=exc.path,
             message=exc.message)
        return 1
    finally:
        if event_fh is not None:
            event_fh.close()

    try:
        off = provider.online(False)
        emit("provider_offline", provider=provider.id, online=off.get("online"),
             changed=off.get("changed"))
    except ProviderError as exc:
        emit("offline_error", status=exc.status, code=exc.code, message=exc.message)
    emit("stopped", provider=provider.id, duty=state["duty"], wifi=state["wifi"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
