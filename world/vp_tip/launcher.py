"""One-shot ReTiP launcher, imported only when Launch TiP runs."""

import hashlib
import json
import os
import re
import subprocess
import zipfile
import zlib
from dataclasses import dataclass, field
from pathlib import Path, PureWindowsPath
from tempfile import NamedTemporaryFile
from urllib.parse import urlsplit

from .patch import TiPPatch, normalize_configuration
from Utils import messagebox, open_filename, user_path
from kvui import (
    ThemedApp,
)  # Archipelago configures frozen resources before importing Kivy.
from kivy.core.window import Window
from kivy.clock import Clock
from kivy.metrics import dp
from kivy.uix.boxlayout import BoxLayout
from kivy.uix.button import Button
from kivy.uix.label import Label
from kivy.uix.textinput import TextInput


@dataclass(frozen=True)
class LauncherPatch:
    seed: str
    slot: str
    server: str | None = None
    port: str | None = None
    player: int | None = None
    configuration: dict = field(default_factory=lambda: normalize_configuration())


def read_patch(path) -> LauncherPatch:
    """Read session identity and optional connection defaults from either format."""
    manifest = None
    with Path(path).open("rb") as source:
        if zipfile.is_zipfile(source):
            try:
                with zipfile.ZipFile(source) as container:
                    manifest = json.loads(container.read("archipelago.json"))
                    data = json.loads(container.read("session.json"))
            except (
                KeyError, zipfile.BadZipFile, RuntimeError, NotImplementedError, zlib.error
            ) as exc:
                raise ValueError(
                    "The .aptip container is damaged or missing its manifest/session."
                ) from exc
            if not isinstance(manifest, dict):
                raise ValueError("The patch must contain a valid Archipelago manifest.")
            compatible = manifest.get("compatible_version")
            if (
                manifest.get("game") != TiPPatch.game
                or manifest.get("patch_file_ending") != TiPPatch.patch_file_ending
                or manifest.get("procedure") != "custom"
                or type(compatible) is not int
                or not 0 <= compatible <= TiPPatch.version
                or type(manifest.get("player")) is not int
                or manifest["player"] < 1
            ):
                raise ValueError("Select a compatible TiP .aptip container.")
        else:
            source.seek(0)
            data = json.load(source)
    fields = (
        {key.lower(): value for key, value in data.items()}
        if isinstance(data, dict)
        else {}
    )
    version = fields.get("version")
    if type(version) is not int or version not in (1, 2, 3):
        raise ValueError("Select a version 1, 2 or 3 .aptip patch.")
    seed, slot = fields.get("seed"), fields.get("slot")

    def validate_field(key, value) -> str:
        if not isinstance(value, str) or not value.strip() or "\0" in value:
            raise ValueError(f"The patch must contain a valid {key}.")
        value.encode(
            "utf-8"
        )  # Reject unpaired surrogates before displaying or launching.
        return value

    seed, slot = validate_field("seed", seed), validate_field("slot", slot)
    server = port = None
    if manifest is not None:
        if manifest.get("player_name") != slot:
            raise ValueError("The manifest player name does not match the session slot.")
        address = manifest.get("server")
        if address:
            if not isinstance(address, str):
                raise ValueError("The manifest server address must be text.")
            parsed = urlsplit(address if "://" in address else "ws://" + address)
            server = parsed.hostname or ""
            if ":" in server:
                server = f"[{server}]"
            if "://" in address:
                server = f"{parsed.scheme}://{server}"
            if parsed.port is not None:
                port = str(parsed.port)
            if not valid_connection(server, port if port is not None else "38281"):
                raise ValueError("The manifest contains an invalid server address.")
    if "configuration" in fields and fields["configuration"] is None:
        raise ValueError("The patch gameplay configuration must be an object.")
    configuration = normalize_configuration(fields.get("configuration"))
    if (version == 3) != ("tutorial" in configuration) or (version == 3 and manifest is None):
        raise ValueError("Tutorial policies require a complete version 3 player container.")
    return LauncherPatch(seed, slot, server, port,
                         manifest["player"] if manifest is not None else None, configuration)


def valid_connection(server, port):
    server, port = server.strip(), port.strip()
    if not re.fullmatch(r"\+?[0-9]+", port) or re.search(r"[\s\x00-\x1f\\]", server):
        return False
    try:
        address = urlsplit(server if "://" in server else "ws://" + server)
        host = address.hostname or ""
        if address.scheme not in {"ws", "wss", "http", "https"}:
            return False
        _ = address.port  # urlsplit validates an embedded port on first access.
        if ":" not in host:  # urlsplit already validated bracketed IPv6.
            domain = host.removesuffix(".").encode("idna").decode("ascii")
            if not re.fullmatch(r"[\w-]+(?:\.[\w-]+)*", domain):
                return False
        return 1 <= int(port) <= 65535
    except ValueError:
        return False


def session_directory(root, seed, slot):
    sessions = root / "sessions"
    if sessions.resolve() != sessions:
        raise ValueError("The sessions folder points to another directory.")
    sessions.mkdir(parents=True, exist_ok=True)
    name = f"{seed}_{slot}"
    clean = re.sub(r'[<>:"/\\|?*\x00-\x1f~]', "_", name).rstrip(" .")
    # Keep ordinary WPF names. Reserve "~" for names that would alias on Windows.
    if (
        name == clean
        and "_" not in seed
        and len(name.encode("utf-8")) <= 180
        and not PureWindowsPath(name).is_reserved()
    ):
        path = sessions / name
        if path.resolve() != path:
            raise ValueError("The session folder points to another directory.")
        path.mkdir(exist_ok=True)
        if (
            path.resolve().name == name
        ):  # Windows may have matched another slot's casing.
            return path

    digest = hashlib.sha256(json.dumps([seed, slot]).encode("ascii")).hexdigest()[:20]
    path = sessions / f"~{digest}_{clean[:60].rstrip(' .')}"
    if path.resolve() != path:
        raise ValueError("The session folder points to another directory.")
    path.mkdir(exist_ok=True)
    return path


def bind_tutorial(directory: Path, patch: LauncherPatch):
    """Reserve only a new, empty session. Never adopt an unmarked native profile."""
    marker = directory / ".vivaap-tutorial.json"
    if marker.resolve() != marker:
        raise ValueError("The tutorial binding points outside the session.")
    if "tutorial" not in patch.configuration:
        if marker.exists():
            raise ValueError("This profile requires its original tutorial-aware patch.")
        return
    identity = json.dumps({
        "version": 1, "seed": patch.seed, "slot": patch.slot, "player": patch.player,
        "tutorial": patch.configuration["tutorial"],
        "tutorial_start_items": patch.configuration["tutorial_start_items"],
    }, separators=(",", ":"))
    if marker.exists():
        if marker.read_text(encoding="utf-8") != identity:
            raise ValueError("Tutorial policy or player mismatch. Use the original patch for this profile.")
        return
    if any(directory.iterdir()):
        raise ValueError("Existing unbound profile. Use its original patch or a fresh seed and slot.")
    with marker.open("x", encoding="utf-8") as target:
        target.write(identity)
        target.flush()
        os.fsync(target.fileno())


def is_game(path):
    exe = Path(path)
    return exe.is_absolute() and exe.name.lower() == "retip.exe" and exe.is_file()


class TiPLauncher(ThemedApp):
    title = "TiP Archipelago Launcher"
    patch: LauncherPatch | None = None
    launching = False

    def build(self):
        self.data_root = Path(user_path("VivaAP")).resolve()
        self.ini = self.data_root / "launcher.ini"
        self.set_colors()
        Window.minimum_width, Window.minimum_height = dp(460), dp(470)
        Window.size = (dp(550), dp(490))
        Window.clearcolor = (0.12, 0.16, 0.21, 1)
        form = BoxLayout(orientation="vertical", padding=dp(20), spacing=dp(6))
        form.add_widget(
            Label(
                text="[color=ff966e]TiP[/color] [color=94dec6]Archipelago[/color] "
                "[color=a8bcff]Launcher[/color]",
                markup=True,
                bold=True,
                font_size="24sp",
                size_hint_y=None,
                height=dp(46),
            )
        )

        def caption(parent, text):
            label = Label(
                text=text,
                halign="left",
                valign="middle",
                size_hint_y=None,
                height=dp(22),
            )
            label.bind(size=label.setter("text_size"))
            parent.add_widget(label)
            return label

        def field(parent, title, **options):
            caption(parent, title)
            widget = TextInput(multiline=False, write_tab=False, **options)
            parent.add_widget(widget)
            return widget

        def picker(title, browse):
            caption(form, title)
            row = BoxLayout(spacing=dp(8))
            path = TextInput(readonly=True, multiline=False, write_tab=False)
            row.add_widget(path)
            row.add_widget(
                Button(
                    text="Browse…", size_hint_x=None, width=dp(98), on_release=browse
                )
            )
            form.add_widget(row)
            return path

        self.patch_path = picker("Patch file (.aptip)", self.browse_patch)
        self.details = caption(form, "No patch selected")
        self.details.shorten = True
        self.game_path = picker("ReTiP executable", self.browse_game)
        connection = BoxLayout(spacing=dp(8), size_hint_y=None, height=dp(59))
        server_column = BoxLayout(orientation="vertical")
        port_column = BoxLayout(orientation="vertical", size_hint_x=None, width=dp(98))
        self.server = field(server_column, "Server URL / IP")
        self.port = field(port_column, "Port", text="38281")
        connection.add_widget(server_column)
        connection.add_widget(port_column)
        form.add_widget(connection)
        self.password = field(form, "Password (optional)", password=True)
        try:
            for line in self.ini.read_text(encoding="utf-8-sig").splitlines():
                key, _, path = line.partition("=")
                if key.strip().lower() == "gamepath" and is_game(path.strip()):
                    self.game_path.text = path.strip()
                    break
        except (OSError, ValueError):
            pass  # A missing or unreadable preference leaves the picker available.

        self.start = Button(
            text="Start",
            bold=True,
            disabled=True,
            size_hint_y=None,
            height=dp(42),
            on_release=self.start_game,
        )
        form.add_widget(self.start)
        self.server.bind(text=self.refresh)
        self.port.bind(text=self.refresh)
        return form

    def refresh(self, *_args):
        self.start.disabled = not (
            not self.launching
            and self.patch
            and Path(self.patch_path.text).is_file()
            and is_game(self.game_path.text)
            and valid_connection(self.server.text, self.port.text)
        )

    def browse_patch(self, *_args):
        path = open_filename(
            "Select Archipelago Patch", (("TiP Archipelago Patch", (".aptip",)),)
        )
        if not path:
            return
        try:
            self.patch = read_patch(path)
            self.patch_path.text = path
            self.details.text = f"Seed: {self.patch.seed}    |    Slot: {self.patch.slot}"
            # Connection information is only a default at selection time.
            if self.patch.server is not None:
                self.server.text = self.patch.server
            if self.patch.port is not None:
                self.port.text = self.patch.port
        except (OSError, ValueError, RecursionError) as exc:
            self.patch = None
            self.patch_path.text = ""
            self.details.text = "No valid patch selected"
            messagebox("Unable to load patch", str(exc), error=True)
        self.refresh()

    def browse_game(self, *_args):
        path = open_filename("Select ReTiP Executable", (("ReTiP", ("retip.exe",)),))
        if not path:
            return
        if not is_game(path):
            messagebox(
                "Invalid game location", "Select an existing retip.exe.", error=True
            )
            return
        self.game_path.text = path
        self.refresh()
        try:
            self.data_root.mkdir(parents=True, exist_ok=True)
            pending = NamedTemporaryFile(
                mode="w", encoding="utf-8", dir=self.data_root, delete=False
            )
            try:
                with pending:
                    pending.write(f"GamePath={path}\n")
                os.replace(pending.name, self.ini)
            finally:
                Path(pending.name).unlink(missing_ok=True)
        except OSError as exc:
            messagebox("Unable to remember game location", str(exc), error=True)

    def start_game(self, *_args):
        self.refresh()
        patch = self.patch
        if self.start.disabled or patch is None:
            messagebox(
                "Unable to start",
                "Check the connection and select both files again.",
                error=True,
            )
            return
        seed, slot = patch.seed, patch.slot
        exe = Path(self.game_path.text)
        try:
            managed = "tutorial" in patch.configuration
            if managed:
                mod = exe.parent / "mods/VivaAP"
                bridge = mod / "plugins/VivaAP.Bridge.dll"
                client = mod / "managed/VivaAP.Client.dll"
                if (not (mod / "mod.toml").is_file() or not bridge.is_file() or not client.is_file()
                        or "VivaApTutorialV3".encode("utf-16le") not in bridge.read_bytes()
                        or b"VivaApTutorialV3" not in client.read_bytes()):
                    raise ValueError("Install the matching tutorial-aware VivaAP bridge and client first.")
            directory = session_directory(self.data_root, seed, slot)
            bind_tutorial(directory, patch)
            launch_id = os.urandom(16).hex() if managed else ""
            env: dict[str, str] = dict(
                os.environ,
                AP_LAUNCHED="1",
                AP_SESSION_VERSION="3" if managed else "2",
                AP_LAUNCH_ID=launch_id,
                REX_USER_DATA_ROOT=str(directory),
                AP_SERVER=self.server.text.strip(),
                AP_PASSWORD=self.password.text,
                AP_PORT=self.port.text.strip(),
                AP_SLOT=slot,
                AP_SEED=seed,
                AP_WORLD_CONFIG=json.dumps(patch.configuration, separators=(",", ":")),
                AP_PLAYER=str(patch.player) if patch.player is not None else "",
            )
            process = subprocess.Popen([str(exe)], cwd=exe.parent, env=env)
        except (OSError, ValueError) as exc:
            messagebox("Unable to launch ReTiP", str(exc), error=True)
            return
        if not managed:
            self.stop()
            return
        self.launching = True
        self.refresh()
        self.details.text = "Waiting for local VivaAP policy. Please wait before opening a garden."
        ready = directory / f".vivaap-ready-{launch_id}"
        elapsed = 0.0

        def check_startup(dt):
            nonlocal elapsed
            elapsed += dt
            if ready.is_file():
                self.stop()
                return False
            if process.poll() is not None or elapsed >= 45:
                messagebox("VivaAP startup unconfirmed",
                           "Do not open or save a garden. Close ReTiP and check that the matching "
                           "VivaAP mod is enabled. See the local client logs for details.", error=True)
                self.stop()
                return False
            return True

        Clock.schedule_interval(check_startup, 0.25)
