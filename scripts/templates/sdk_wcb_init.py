"""Release-package namespace for the v4 Provider SDK.

Only ``wcb.v4`` is bundled here. Legacy v1/v2 provider SDK modules and the
frozen M2 custom-control payload are intentionally not shipped in the release
package.
"""
__all__ = ["v4"]
