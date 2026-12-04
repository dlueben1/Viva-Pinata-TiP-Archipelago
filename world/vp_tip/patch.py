"""Player container consumed by the TiP launcher, without ROM patching."""

import json
from zipfile import ZipFile

from worlds.Files import APPatch


def normalize_configuration(raw=None) -> dict:
    """Versioned patch options; preserve unknown keys for future client options."""
    if raw is None:
        raw = {}
    if not isinstance(raw, dict):
        raise ValueError("The patch gameplay configuration must be an object.")
    result = dict(raw)
    value = result.setdefault("professor_pester", 2)
    if type(value) is not int or value not in (0, 1, 2):
        raise ValueError("The patch professor_pester option must be 0, 1 or 2.")
    return result


class TiPPatch(APPatch):
    game = "Viva Pinata: Trouble in Paradise"
    # Included in the manifest so web hosts need no registered TiP handler.
    patch_file_ending = ".aptip"

    def __init__(self, *args, seed: str = "", configuration=None, **kwargs):
        super().__init__(*args, **kwargs)
        self.seed = seed
        self.configuration = normalize_configuration(configuration)

    def write_contents(self, opened_zipfile: ZipFile) -> None:
        super().write_contents(opened_zipfile)
        opened_zipfile.writestr(
            "session.json",
            json.dumps({"version": 2, "seed": self.seed, "slot": self.player_name,
                        "configuration": self.configuration}),
        )
