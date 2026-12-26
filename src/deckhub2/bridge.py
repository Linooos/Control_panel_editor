"""Loopback TCP control bridge, proto2 only.

Hub -> Hook: latest authenticated snapshots (newline-delimited JSON, identity in every frame).
Hook -> Hub: hello handshake, then ``op:"event"`` frames.

Only a hello whose token, hub instance, proto, contract, schemaVersion,
catalogVersion and catalogHash all match the running snapshot replaces the
active connection.  A rejected new connection receives one JSON reject frame
and is closed; the existing active connection is never touched or kicked.
"""
from __future__ import annotations

import hmac
import json
import socket
import threading
import time

from .constants import (
    CONTRACT, HELLO_TIMEOUT, MAX_FRAME_BYTES, MAX_UNAUTH_CONNS, PROTO,
    REJECT_LOG_INTERVAL, SCHEMA_VERSION,
)


class BridgeServer:
    def __init__(self, state, hub_instance_id, token, catalog=None, stop_event=None,
                 host="127.0.0.1", port=0, log=None):
        self.state = state
        self.hub_id = hub_instance_id
        self.token = token
        self._catalog = catalog
        self.host = host
        self.port = 0
        self._log_fn = log or (lambda *a, **k: None)
        self._stop = threading.Event()
        self._listener = None
        self._accept_thread = None
        self._writer_thread = None
        self._pending_cond = threading.Condition()
        self._pending = None   # (seq, line bytes)
        self._latest = None    # (seq, line bytes)
        self._conn_lock = threading.RLock()
        self._active = None    # (sock, gen)
        self._conn_gen = 0
        self._unauth = 0
        self._readers = set()
        self._log_lock = threading.Lock()
        self._log_state = {}   # throttle key -> [last monotonic, suppressed count]

    @property
    def hook_connected(self):
        with self._conn_lock:
            return self._active is not None

    # ------------------------------------------------------------------ logging
    def _throttled(self, key, event, **fields):
        now = time.monotonic()
        with self._log_lock:
            ent = self._log_state.get(key)
            if ent is not None and (now - ent[0]) < REJECT_LOG_INTERVAL:
                ent[1] += 1
                return
            suppressed = ent[1] if ent is not None else 0
            self._log_state[key] = [now, 0]
        try:
            self._log_fn(event, suppressed=suppressed, **fields)
        except Exception:
            pass

    # ------------------------------------------------------------------ snapshots
    @staticmethod
    def _encode_snapshot(snap):
        frame = json.dumps(snap, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
        if len(frame) > MAX_FRAME_BYTES:
            return None
        return frame + b"\n"

    def submit_snapshot(self, snap, seq, force=False):
        line = self._encode_snapshot(snap)
        if line is None:
            self._throttled("snapshot_too_large", "bridge_snapshot_too_large", seq=seq)
            return False
        with self._pending_cond:
            self._latest = (seq, line)
            if self._pending is None or seq >= self._pending[0] or force:
                self._pending = (seq, line)
            self._pending_cond.notify_all()
        return True

    def _activate(self, sock):
        """Replace active with *sock* and queue a fresh current snapshot for it."""
        snap, seq = self.state.current_snapshot()
        line = self._encode_snapshot(snap)
        if line is None:
            self._throttled("snapshot_too_large", "bridge_snapshot_too_large", seq=seq)
            return False
        old = None
        with self._pending_cond:
            # Hold the pending condition while activating so the writer cannot
            # pop an older frame between activation and the fresh snapshot.
            self._latest = (seq, line)
            self._pending = (seq, line)
            with self._conn_lock:
                old = self._active[0] if self._active else None
                self._conn_gen += 1
                self._active = (sock, self._conn_gen)
            self._pending_cond.notify_all()
        if old is not None and old is not sock:
            self._close_sock(old)
        return True

    @staticmethod
    def _close_sock(sock):
        try:
            sock.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass
        try:
            sock.close()
        except OSError:
            pass

    def _clear_active(self, sock):
        with self._conn_lock:
            if self._active is not None and self._active[0] is sock:
                self._active = None

    # ------------------------------------------------------------------ lifecycle
    def start(self):
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        s.bind((self.host, self.port))
        self.port = s.getsockname()[1]
        s.listen(8)
        s.settimeout(0.25)
        self._listener = s
        self._accept_thread = threading.Thread(target=self._accept_loop, name="wcb2-bridge-accept", daemon=True)
        self._writer_thread = threading.Thread(target=self._writer_loop, name="wcb2-bridge-writer", daemon=True)
        self._accept_thread.start()
        self._writer_thread.start()
        return self.port

    def _accept_loop(self):
        while not self._stop.is_set():
            try:
                sock, _addr = self._listener.accept()
            except socket.timeout:
                continue
            except OSError:
                break
            with self._conn_lock:
                if self._stop.is_set() or self._unauth >= MAX_UNAUTH_CONNS:
                    try:
                        sock.close()
                    except OSError:
                        pass
                    continue
                self._unauth += 1
                th = threading.Thread(target=self._reader_loop, args=(sock,), name="wcb2-bridge-reader", daemon=True)
                self._readers.add(th)
            th.start()

    # ------------------------------------------------------------------ hello
    def _handle_hello(self, line):
        """Return (action, code, extra): action in accept|reject|close."""
        try:
            obj = json.loads(line.decode("utf-8"))
        except Exception:
            return ("close", None, None)
        if not isinstance(obj, dict):
            return ("close", None, None)
        tok = obj.get("token")
        hid = obj.get("hubInstanceId")
        if not isinstance(tok, str) or not tok.isascii() or not hmac.compare_digest(tok, self.token):
            return ("close", None, None)
        if not isinstance(hid, str) or hid != self.hub_id:
            return ("close", None, None)
        proto = obj.get("proto")
        contract = obj.get("contract")
        if type(proto) is not int or proto != PROTO or type(contract) is not int or contract != CONTRACT or obj.get("op") != "hello":
            return ("reject", "unsupported_proto", None)
        if self._catalog is None:
            return ("reject", "catalog_unavailable", None)
        sv = obj.get("schemaVersion")
        cv = obj.get("catalogVersion")
        ch = obj.get("catalogHash")
        ok = (
            type(sv) is int and sv == SCHEMA_VERSION
            and isinstance(cv, str) and cv == self._catalog.catalog_version
            and isinstance(ch, str) and ch == self._catalog.catalog_hash
        )
        if not ok:
            return ("reject", "catalog_mismatch", {"hubCatalogHash": self._catalog.catalog_hash})
        return ("accept", None, None)

    @staticmethod
    def _send_reject(sock, code, extra):
        obj = {"proto": PROTO, "op": "reject", "code": code}
        if extra:
            obj.update(extra)
        data = json.dumps(obj, separators=(",", ":")).encode("utf-8") + b"\n"
        try:
            sock.settimeout(0.5)
            sock.sendall(data)
        except OSError:
            pass

    # ------------------------------------------------------------------ readers
    def _reader_loop(self, sock):
        authed = False
        counted_unauth = True
        buf = bytearray()
        discarding = False
        try:
            sock.settimeout(0.25)
            hello_deadline = time.monotonic() + HELLO_TIMEOUT
            while not self._stop.is_set():
                try:
                    chunk = sock.recv(4096)
                except socket.timeout:
                    if not authed and time.monotonic() > hello_deadline:
                        break
                    continue
                except OSError:
                    break
                if not chunk:
                    break
                buf.extend(chunk)
                while True:
                    nl = buf.find(b"\n")
                    if nl < 0:
                        if len(buf) > MAX_FRAME_BYTES:
                            discarding = True
                            buf.clear()
                        break
                    line = bytes(buf[:nl])
                    del buf[:nl + 1]
                    if discarding:
                        discarding = False
                        continue
                    if len(line) > MAX_FRAME_BYTES:
                        if not authed:
                            return
                        continue
                    if not line.strip():
                        continue
                    if not authed:
                        action, code, extra = self._handle_hello(line)
                        if action == "close":
                            self._throttled("hello_closed", "bridge_hello_closed")
                            return
                        if action == "reject":
                            self._send_reject(sock, code, extra)
                            self._throttled("hello:" + code, "bridge_hello_rejected", code=code)
                            return
                        with self._conn_lock:
                            if counted_unauth:
                                self._unauth = max(0, self._unauth - 1)
                                counted_unauth = False
                        if not self._activate(sock):
                            return
                        authed = True
                    else:
                        try:
                            obj = json.loads(line.decode("utf-8"))
                        except Exception:
                            continue
                        try:
                            accepted = self.state.on_hook_event(obj)
                        except Exception:
                            accepted = False
                        if not accepted:
                            self._throttled("event_rejected", "bridge_event_rejected")
                if not authed and time.monotonic() > hello_deadline:
                    break
        finally:
            if counted_unauth:
                with self._conn_lock:
                    self._unauth = max(0, self._unauth - 1)
            if authed:
                self._clear_active(sock)
            self._close_sock(sock)
            with self._conn_lock:
                self._readers.discard(threading.current_thread())

    # ------------------------------------------------------------------ writer
    def _writer_loop(self):
        while not self._stop.is_set():
            with self._pending_cond:
                while self._pending is None and not self._stop.is_set():
                    self._pending_cond.wait(0.25)
                if self._stop.is_set():
                    break
                item = self._pending
                self._pending = None
            if item is None:
                continue
            with self._conn_lock:
                active = self._active[0] if self._active else None
                latest = self._latest[0] if self._latest is not None else None
            if active is None:
                continue
            if latest is not None and item[0] < latest:
                continue  # a newer snapshot is already queued; never send stale state
            try:
                active.settimeout(0.25)
                active.sendall(item[1])
            except OSError:
                with self._conn_lock:
                    if self._active is not None and self._active[0] is active:
                        self._active = None
                self._close_sock(active)

    def stop(self):
        self._stop.set()
        if self._listener is not None:
            try:
                self._listener.close()
            except OSError:
                pass
        with self._conn_lock:
            active = self._active[0] if self._active else None
            self._active = None
        if active is not None:
            self._close_sock(active)
        with self._pending_cond:
            self._pending_cond.notify_all()
        for th in (self._accept_thread, self._writer_thread):
            if th is not None:
                th.join(timeout=2.0)
        with self._conn_lock:
            readers = list(self._readers)
        for th in readers:
            th.join(timeout=0.5)
