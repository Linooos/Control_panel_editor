"""WinControlDeck v2 Hub: catalog-driven rows + fixed native tiles, proto2 only."""
__version__ = "2.0.0"

from .api import Hub
from .catalog import CatalogError, CatalogSnapshot, default_catalog_path, load_catalog, load_catalog_bytes
from .constants import API, PROTO, SCHEMA_VERSION
from .state import HubState, Provider

__all__ = [
    "__version__", "Hub", "HubState", "Provider", "CatalogError", "CatalogSnapshot",
    "default_catalog_path", "load_catalog", "load_catalog_bytes", "API", "PROTO", "SCHEMA_VERSION",
]
