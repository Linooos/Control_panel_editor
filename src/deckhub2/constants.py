"""Frozen protocol constants and compile-time kernel capability bounds for deckhub v2.

Nothing in a readable catalog can widen the values in this module: the catalog
only selects and narrows the kernels declared here.
"""

API = 2
PROTO = 2
SCHEMA_VERSION = 2
CONTRACT = 2
HUB_NAME = "wincontrolbar-deck"

MAX_FRAME_BYTES = 262144
MAX_HTTP_BODY_BYTES = 262144
MAX_CATALOG_BYTES = 131072
MAX_CATALOG_DEPTH = 16
MAX_CATALOG_PRIMITIVES = 128
MAX_CATALOG_TEMPLATES = 64

MAX_PROVIDERS = 32
MAX_ROWS_PER_PROVIDER = 16
MAX_ROWS_TOTAL = 64
MAX_ITEMS_PER_ROW = 4
MAX_PRIMITIVES_TOTAL = 128
MAX_TILES_PER_PROVIDER = 4
MAX_TILES_TOTAL = 16
MAX_SLIDER_SLOTS_TOTAL = 128
MAX_DISCRETE_SLOTS_TOTAL = 128
MAX_DISCRETE_SLOT_FIFO = 16
MAX_DISCRETE_PENDING = 256
MAX_SLIDER_SLOTS_PENDING = 128

MAX_HTTP_CONNECTIONS = 64
MAX_UNAUTH_CONNS = 8
MAX_ACTIVE_POLLS_TOTAL = 32
LEASE_TTL_DEFAULT = 6.0
EVENT_WAIT_MAX = 25.0
RATE_CAP = 240.0
RATE_REFILL = 120.0

HELLO_TIMEOUT = 2.0
REJECT_LOG_INTERVAL = 5.0

PROVIDER_RE = r"^[a-z0-9][a-z0-9._-]{1,47}$"
ROW_ID_RE = r"^[a-z0-9][a-z0-9._-]{0,47}$"
TILE_ID_RE = ROW_ID_RE
INSTANCE_RE = r"^[A-Za-z0-9._-]{1,64}$"
CATALOG_VERSION_RE = r"^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$"
PRESET_ID_RE = r"^[a-z][a-z0-9-]{0,15}\.[a-z][a-z0-9-]{0,15}$"
TEMPLATE_ID_RE = r"^[a-z][a-z0-9-]{0,31}$"
SLOT_RE = r"^[a-z][a-z0-9-]{0,15}$"

# ---- compile-time kernel capability table (upper bound only) -----------------
KERNEL_NAMES = ("icon", "slider", "text.detail", "button.icon")
TILE_KINDS = ("action", "toggle", "toggle-split")
TOGGLE_KINDS = ("toggle", "toggle-split")
FIXED_KIND = "fixed"
FLEX_KIND = "flex"

SLIDER_LENGTH_ABS_MIN = 96
SLIDER_LENGTH_ABS_MAX = 480
SLIDER_LENGTH_KERNEL_DEFAULT = {
    "default": "fill", "min": SLIDER_LENGTH_ABS_MIN,
    "max": SLIDER_LENGTH_ABS_MAX, "allowFixed": True,
}
KERNEL_FLEX_MAX_ITEMS = MAX_ITEMS_PER_ROW
KERNEL_FLEX_MAX_SLIDER = 1
KERNEL_FLEX_MAX_BUTTONS = 2
KERNEL_FLEX_MIN_ITEMS = 1

# Kernel -> manifest props / patchable state fields. Events are listed per kernel.
KERNEL_PROPS = {
    "icon": ("glyph",),
    "slider": ("label", "min", "max", "step", "value", "unit"),
    "text.detail": ("text",),
    "button.icon": ("glyph", "label"),
}
KERNEL_REQUIRED_PROPS = {
    "icon": ("glyph",),
    "slider": ("min", "max", "step", "value"),
    "text.detail": ("text",),
    "button.icon": ("glyph", "label"),
}
# Only these fields may ever be changed by POST /state; everything else is
# manifest-only. Empty tuple => no patchable field at all.
KERNEL_PATCH_FIELDS = {
    "icon": (),
    "slider": ("value", "enabled"),
    "text.detail": ("text",),
    "button.icon": ("enabled",),
}
KERNEL_EVENTS = {
    "icon": (),
    "slider": ("change", "commit"),
    "text.detail": (),
    "button.icon": ("click",),
}


class ApiError(Exception):
    def __init__(self, status, code, message="", **extra):
        super().__init__(message or code)
        self.status = status
        self.code = code
        self.message = message or code
        self.extra = {k: v for k, v in extra.items() if v is not None}
