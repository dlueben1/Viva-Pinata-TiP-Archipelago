"""Compatibility checks for YAML-less Universal Tracker regeneration."""

import sys


MINIMUM_VERSION = (0, 3, 9)
DOWNLOAD_URL = "https://github.com/FarisTheAncient/Archipelago/releases/latest"


def check_tracker_version() -> None:
    # Only inspect the running tracker. Never load another APWorld ourselves.
    tracker = sys.modules.get("worlds.tracker")
    if tracker is None:
        return
    if getattr(tracker, "UT_VERSION_TUPLE", ()) >= MINIMUM_VERSION:
        return

    required = ".".join(map(str, MINIMUM_VERSION))
    installed = getattr(tracker, "UT_VERSION", "unknown")
    message = (
        f"Viva Pinata: Trouble in Paradise requires Universal Tracker v{required} or newer "
        f"(installed version: {installed}). Update tracker.apworld from {DOWNLOAD_URL} "
        "and restart Archipelago."
    )
    if hasattr(tracker, "TrackerException"):
        raise tracker.TrackerException(message=message)
    raise RuntimeError(message)
