"""Errors shared by the bridge modules. In their own file because oni_mcp.py runs as __main__."""


class BridgeError(Exception):
    """A failure whose message is meant for the caller."""


class BridgeConnectionError(BridgeError):
    """Transport failure: game not running, loading/timed out, or disconnected."""


class BridgeTimeout(BridgeConnectionError):
    """The game is there but did not answer; asking again at once would only wait again."""
