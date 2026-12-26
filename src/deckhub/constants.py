API = 1
PROTO = 1
MAX_FRAME_BYTES = 262144
MAX_HTTP_BODY_BYTES = 262144
MAX_PROVIDERS = 32
MAX_WIDGETS_PER_PROVIDER = 16
MAX_WIDGETS_TOTAL = 64
MAX_HTTP_CONNECTIONS = 64
MAX_UNAUTH_CONNS = 8
MAX_ACTIVE_POLLS_TOTAL = 32
LEASE_TTL_DEFAULT = 6.0
EVENT_WAIT_MAX = 25.0
RATE_CAP = 240.0
RATE_REFILL = 120.0
PROVIDER_RE = r"^[a-z0-9][a-z0-9._-]{1,47}$"
WIDGET_RE = r"^[a-z0-9][a-z0-9._-]{0,47}$"


class ApiError(Exception):
    def __init__(self, status, code, message="", **extra):
        super().__init__(message or code)
        self.status = status
        self.code = code
        self.message = message or code
        self.extra = {k: v for k, v in extra.items() if v is not None}
