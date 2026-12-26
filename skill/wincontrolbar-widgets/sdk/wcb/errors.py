"""SDK exceptions."""


class HubError(Exception):
    def __init__(self, status, code, message="", extras=None):
        super().__init__(f"{status} {code}: {message}")
        self.status = status
        self.code = code
        self.message = message
        self.extras = extras or {}

    @property
    def current_state_rev(self):
        return self.extras.get("currentStateRev")

    @property
    def retry_after_ms(self):
        return self.extras.get("retryAfterMs")


class DiscoveryError(HubError):
    def __init__(self, code, message):
        super().__init__(0, code, message)
