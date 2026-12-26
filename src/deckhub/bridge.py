"""Loopback TCP control bridge: Hub -> authenticated Hook latest snapshots, Hook -> events."""
import hmac
import json
import socket
import threading
import time

from .constants import MAX_FRAME_BYTES, MAX_UNAUTH_CONNS


class BridgeServer:
    def __init__(self, state, hub_instance_id, token, stop_event=None, host="127.0.0.1", port=0, log=None):
        self.state = state
        self.hub_id = hub_instance_id
        self.token = token
        self.host = host
        self.port = 0
        self.log = log or (lambda *a: None)
        self._stop = threading.Event()
        self._listener = None
        self._accept_thread = None
        self._writer_thread = None
        self._pending_cond = threading.Condition()
        self._pending = None  # (seq, frame bytes)
        self._latest = None
        self._conn_lock = threading.RLock()
        self._active = None  # (sock, gen)
        self._conn_gen = 0
        self._unauth = 0
        self._readers = set()

    @property
    def hook_connected(self):
        with self._conn_lock:
            return self._active is not None

    def start(self):
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        s.bind((self.host, self.port))
        self.port = s.getsockname()[1]
        s.listen(8)
        s.settimeout(0.25)
        self._listener = s
        self._accept_thread = threading.Thread(target=self._accept_loop, name="wcb-bridge-accept", daemon=True)
        self._writer_thread = threading.Thread(target=self._writer_loop, name="wcb-bridge-writer", daemon=True)
        self._accept_thread.start()
        self._writer_thread.start()
        return self.port

    def submit_snapshot(self, snap, seq, force=False):
        frame = json.dumps(snap, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        if len(frame) > MAX_FRAME_BYTES:
            self.log("snapshot_too_large", len(frame))
            return False
        line = frame + b"\n"
        with self._pending_cond:
            self._latest = (seq, line)
            if self._pending is None or seq >= self._pending[0] or force:
                self._pending = (seq, line)
            self._pending_cond.notify_all()
        return True

    def _trigger_latest(self):
        with self._pending_cond:
            if self._latest is not None:
                self._pending = self._latest
                self._pending_cond.notify_all()

    def _accept_loop(self):
        while not self._stop.is_set():
            try:
                sock, addr = self._listener.accept()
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
            th = threading.Thread(target=self._reader_loop, args=(sock,), name="wcb-bridge-reader", daemon=True)
            with self._conn_lock:
                self._readers.add(th)
            th.start()

    def _set_active(self, sock):
        old = None
        with self._conn_lock:
            old = self._active[0] if self._active else None
            self._conn_gen += 1
            self._active = (sock, self._conn_gen)
        if old is not None and old is not sock:
            try:
                old.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            try:
                old.close()
            except OSError:
                pass
        self._trigger_latest()

    def _clear_active(self, sock):
        with self._conn_lock:
            if self._active is not None and self._active[0] is sock:
                self._active = None

    def _reader_loop(self, sock):
        authed = False
        counted_unauth = True
        buf = bytearray()
        discarding = False
        try:
            sock.settimeout(0.25)
            hello_deadline = time.monotonic() + 2.0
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
                        continue
                    if not line.strip():
                        continue
                    if not authed:
                        try:
                            obj = json.loads(line.decode("utf-8"))
                        except Exception:
                            break
                        if (isinstance(obj, dict) and obj.get("proto") == 1 and obj.get("op") == "hello"
                                and isinstance(obj.get("token"), str)
                                and hmac.compare_digest(obj["token"], self.token)
                                and obj.get("hubInstanceId") == self.hub_id):
                            authed = True
                            with self._conn_lock:
                                if counted_unauth:
                                    self._unauth = max(0, self._unauth - 1)
                                    counted_unauth = False
                            self._set_active(sock)
                        else:
                            return
                    else:
                        try:
                            obj = json.loads(line.decode("utf-8"))
                        except Exception:
                            continue
                        try:
                            self.state.on_hook_event(obj)
                        except Exception:
                            continue
                if not authed and time.monotonic() > hello_deadline:
                    break
        finally:
            if counted_unauth:
                with self._conn_lock:
                    self._unauth = max(0, self._unauth - 1)
            if authed:
                self._clear_active(sock)
            try:
                sock.close()
            except OSError:
                pass
            with self._conn_lock:
                self._readers.discard(threading.current_thread())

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
            frame = item[1]
            with self._conn_lock:
                active = self._active[0] if self._active else None
            if active is None:
                continue
            try:
                active.settimeout(0.25)
                active.sendall(frame)
            except OSError:
                with self._conn_lock:
                    if self._active is not None and self._active[0] is active:
                        self._active = None
                try:
                    active.close()
                except OSError:
                    pass
                # send latest on next authenticated connection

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
            try:
                active.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            try:
                active.close()
            except OSError:
                pass
        with self._pending_cond:
            self._pending_cond.notify_all()
        for th in (self._accept_thread, self._writer_thread):
            if th is not None:
                th.join(timeout=2.0)
        with self._conn_lock:
            readers = list(self._readers)
        for th in readers:
            th.join(timeout=0.4)
