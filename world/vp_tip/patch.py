"""Player container consumed by the TiP launcher, without ROM patching."""

import json
from zipfile import ZipFile

from worlds.Files import APPatch


# Stable wire names and retail animal tags, independent of YAML Choice values.
STARTER_TAGS = {
    "raisant": 3, "pretztail": 43, "lickatoad": 44,
    "syrupent": 54, "fudgehog": 58, "bunnycomb": 96,
}


def starter_configuration(species: str) -> dict:
    return {"species": species, "tag": None if species == "none" else STARTER_TAGS[species]}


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
    # Absent on legacy patches. Only an explicit none requests suppression.
    if "starting_pinata" in result:
        starter = result["starting_pinata"]
        if not isinstance(starter, dict) or starter.keys() != {"species", "tag"}:
            raise ValueError("Patch starting_pinata requires species and tag.")
        species, tag = starter["species"], starter["tag"]
        empty = species == "none" and tag is None
        supported = isinstance(species, str) and type(tag) is int and STARTER_TAGS.get(species) == tag
        if not (empty or supported):
            raise ValueError("Unsupported patch starting_pinata species or incorrect retail tag.")
        result["starting_pinata"] = starter_configuration(species)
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
