"""Player container consumed by the TiP launcher, without ROM patching."""

import json
from zipfile import ZipFile

from worlds.Files import APPatch


class TiPPatch(APPatch):
    game = "Viva Pinata: Trouble in Paradise"
    # Included in the manifest so web hosts need no registered TiP handler.
    patch_file_ending = ".aptip"

    def __init__(self, *args, seed: str = "", **kwargs):
        super().__init__(*args, **kwargs)
        self.seed = seed

    def write_contents(self, opened_zipfile: ZipFile) -> None:
        super().write_contents(opened_zipfile)
        opened_zipfile.writestr(
            "session.json",
            json.dumps({"version": 1, "seed": self.seed, "slot": self.player_name}),
        )
