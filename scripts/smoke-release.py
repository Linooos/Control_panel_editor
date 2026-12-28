#!/usr/bin/env python3
"""Runtime smoke test for a built release package.

The test starts the packaged Hub on a temporary state directory outside the
package, uses the packaged v4 SDK to read the catalog/snapshot, runs the
packaged demo Provider for a few seconds and verifies that a v4 provider and
group appear in the snapshot. The package directory itself must remain
byte-for-byte/file-set unchanged. Tokens are never printed.
"""
from __future__ import annotations

import argparse
import json
import os
import queue
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

sys.dont_write_bytecode = True

REPO_ROOT = Path(__file__).resolve().parent.parent


def snapshot_package_files(pkg: Path):
    result = {}
    for root, dirs, files in os.walk(pkg):
        for name in files:
            p = Path(root) / name
            st = p.stat()
            result[p.relative_to(pkg).as_posix()] = (st.st_size, st.st_mtime_ns)
    return result


def enqueue_output(stream, q):
    try:
        for line in iter(stream.readline, ""):
            q.put(line)
    finally:
        try:
            stream.close()
        except Exception:
            pass


def main(argv=None):
    ap = argparse.ArgumentParser(description="Release package runtime smoke test")
    ap.add_argument("--package-dir", default=".runtime/release-v4")
    args = ap.parse_args(argv)

    raw = Path(args.package_dir)
    pkg = raw if raw.is_absolute() else (REPO_ROOT / raw)
    pkg = pkg.resolve()
    manifest_path = pkg / "RELEASE-MANIFEST.json"
    if not manifest_path.is_file():
        print(f"FAIL: manifest not found: {manifest_path}")
        return 2
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    before = snapshot_package_files(pkg)
    state_dir = Path(tempfile.mkdtemp(prefix="wcb-release-smoke-"))
    env = os.environ.copy()
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    hub_proc = None
    checks = 0

    def ok(cond, label):
        nonlocal checks
        checks += 1
        if not cond:
            raise AssertionError(label)
        print(f"  [PASS] {label}")

    try:
        print(f"=== release runtime smoke: {pkg} ===")
        print(f"state dir: {state_dir}")

        hub_cmd = [
            sys.executable, str(pkg / "run_hub_v4.py"),
            "--state-dir", str(state_dir), "--no-log-file",
        ]
        hub_proc = subprocess.Popen(
            hub_cmd, cwd=str(pkg), env=env,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            text=True, encoding="utf-8", errors="replace", bufsize=1,
        )
        q: "queue.Queue[str]" = queue.Queue()
        reader = threading.Thread(target=enqueue_output, args=(hub_proc.stdout, q), daemon=True)
        reader.start()

        hub_lines = []
        ready = False
        deadline = time.monotonic() + 20.0
        while time.monotonic() < deadline:
            remaining = max(0.05, deadline - time.monotonic())
            try:
                line = q.get(timeout=min(0.5, remaining)).rstrip("\r\n")
            except queue.Empty:
                if hub_proc.poll() is not None:
                    break
                continue
            hub_lines.append(line)
            if line.startswith("WCB-HUB2-READY "):
                ready = True
                break
        ok(ready, "packaged Hub started and printed WCB-HUB2-READY")
        print(f"  hub ready line: {[l for l in hub_lines if l.startswith('WCB-HUB2-READY ')][0]}")

        sys.path.insert(0, str(pkg / "sdk-v4"))
        import wcb.v4 as v4  # noqa: E402
        sdk_path = Path(v4.__file__).resolve()
        ok(str(sdk_path).lower().startswith(str((pkg / "sdk-v4").resolve()).lower()),
           f"imported wcb.v4 from packaged sdk-v4 ({sdk_path.relative_to(pkg)})")

        hub = v4.Hub.discover(str(state_dir / "hub.json"), verify=True)
        catalog = hub.catalog()
        ok(catalog.get("schemaVersion") == manifest["models"]["v4"]["schemaVersion"],
           "packaged SDK + Hub return the expected v4 catalog schemaVersion")
        ok(catalog.get("catalogVersion") == manifest["protocols"]["v4"]["catalogVersion"],
           f"v4 catalogVersion matches manifest ({manifest['protocols']['v4']['catalogVersion']})")
        ok(len(catalog.get("primitives", {})) == manifest["models"]["v4"]["primitives"],
           f"v4 catalog primitives count matches manifest ({manifest['models']['v4']['primitives']})")
        ok(len(catalog.get("templates", {})) == manifest["models"]["v4"]["templates"],
           f"v4 catalog templates count matches manifest ({manifest['models']['v4']['templates']})")

        hub_doc = json.loads((state_dir / "hub.json").read_text(encoding="utf-8"))
        bridge_doc = json.loads((state_dir / "bridge.json").read_text(encoding="utf-8"))
        ok(all(k in hub_doc and len(str(hub_doc[k])) == 64 for k in ("token", "readToken")),
           "Hub discovery files contain expected 64-hex tokens locally (values not printed)")
        ok("bridgeToken" in bridge_doc and len(str(bridge_doc["bridgeToken"])) == 64,
           "Hub bridge.json contains expected bridgeToken locally (value not printed)")
        ok(hub_doc.get("catalogAvailable") is True,
           "Hub loaded the packaged legacy v2 catalog resource")
        ok(hub_doc.get("catalogVersion") == manifest["protocols"]["legacyV2"]["catalogVersion"],
           f"Hub legacy v2 catalogVersion matches manifest ({manifest['protocols']['legacyV2']['catalogVersion']})")

        snap0 = hub.snapshot()
        ok(isinstance(snap0.get("providers"), list) and len(snap0["providers"]) == 0,
           "initial v4 snapshot has no providers")

        demo_env = env.copy()
        demo_env["PYTHONPATH"] = os.pathsep.join(
            [str(pkg / "sdk-v4")] + ([env["PYTHONPATH"]] if env.get("PYTHONPATH") else [])
        )
        demo_cmd = [
            sys.executable, str(pkg / "run_v4_demo.py"),
            "--hub-file", str(state_dir / "hub.json"),
            "--duration", "2.5", "--event-log", str(state_dir / "events.jsonl"),
        ]
        demo = subprocess.run(
            demo_cmd, cwd=str(pkg), env=demo_env, stdout=subprocess.PIPE,
            stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace", timeout=40,
        )
        ok(demo.returncode == 0, f"packaged demo Provider exited 0 (stdout={len(demo.stdout)} chars, stderr={len(demo.stderr)} chars)")
        events = []
        for line in demo.stdout.splitlines():
            line = line.strip()
            if line.startswith("{"):
                try:
                    events.append(json.loads(line))
                except json.JSONDecodeError:
                    pass
        event_names = [e.get("event") for e in events]
        ok("provider_registered" in event_names, "demo registered provider via packaged SDK")
        ok("group_published" in event_names, "demo published a v4 group")
        ok("provider_offline" in event_names, "demo shut down and marked provider offline")
        if demo.stderr.strip():
            print("  demo stderr (first 400 chars): " + demo.stderr.strip()[:400])

        snap = hub.snapshot()
        provider_ids = [p.get("id") for p in snap.get("providers", [])]
        ok("v4.demo" in provider_ids, f"v4 snapshot lists demo provider ({provider_ids})")
        demo_prov = next(p for p in snap["providers"] if p.get("id") == "v4.demo")
        group_ids = [g.get("id") for g in demo_prov.get("groups", [])]
        ok("fan" in group_ids, f"v4 snapshot contains demo group 'fan' ({group_ids})")
        if group_ids:
            grp = demo_prov["groups"][0]
            item_ids = [i.get("id") for i in grp.get("items", [])]
            ok("duty" in item_ids and "wifi" in item_ids,
               f"v4 snapshot group carries slider/state items ({item_ids})")

        print(f"  package files before/after: {len(before)}")
        ok(True, f"runtime smoke completed ({checks} checks so far)")
        return 0
    except Exception as exc:
        print(f"FAIL: {exc}")
        return 1
    finally:
        if hub_proc is not None and hub_proc.poll() is None:
            hub_proc.terminate()
            try:
                hub_proc.wait(timeout=8)
            except subprocess.TimeoutExpired:
                hub_proc.kill()
                try:
                    hub_proc.wait(timeout=5)
                except Exception:
                    pass
        shutil.rmtree(state_dir, ignore_errors=True)
        after = snapshot_package_files(pkg)
        if after != before:
            added = sorted(set(after) - set(before))
            removed = sorted(set(before) - set(after))
            changed = sorted(k for k in set(before) & set(after) if before[k] != after[k])
            print(f"FAIL: package directory changed during smoke: added={added[:5]} removed={removed[:5]} changed={changed[:5]}")
            sys.stdout.flush()
            sys.stderr.flush()
            os._exit(1)


if __name__ == "__main__":
    raise SystemExit(main())
