<div align="center">
  <img src="world/vp_tip/VPTIP_AP_Logo_Squared.png" alt="Viva Piñata: Trouble in Paradise Archipelago logo" width="240">
  <h1>Viva Piñata: Trouble in Paradise — Archipelago</h1>
  <p>Brings Archipelago Randomizer support to Viva Piñata: Trouble in Paradise through ReTiP.</p>
</div>

## [Download Here!](https://github.com/dlueben1/Viva-Pinata-TiP-Archipelago/releases/latest)

## Setup Instructions

> [!CAUTION]
> This mod will **not work** with Archipelago Launcher v0.6.6 and below, or with ReTiP v1.14.0 and below!
>
> It is also only tested on **Windows**. Your mileage may vary on Steam Deck / Linux but it's not the official release platform, and not going to be supported by me until the mod is stable.

1. **Prerequisites**: Archipelago Launcher **v0.6.7**+ and ReTiP **v1.15.0**+. No separate .NET install is needed; the mod bundles its own private .NET 10 runtime.
2. **Installing ReTiP**: Follow the instructions on the [ReTiP repo](https://github.com/SolarCookies/TiP-Recomp#how-to-install) to set up your game.
3. **Install the Client Mod**
   - On the [latest release](https://github.com/dlueben1/Viva-Pinata-TiP-Archipelago/releases/latest) page, download `viva-client-mod-X.Y.Z.zip` file found at the bottom, where `X.Y.Z` is the version number of the mod.
   - In the same folder you installed `ReTiP` at, go into the `mods` folder and **extract the contents of the zip file**
   - Create the `mods` folder if you don't have one already
   - If you don't already have a `mods.json` file in the `mods` folder, create one with this as the contents:

   ```
   {
   "disabled": [],
   "load_order": [
      "VivaAP"
   ]
   }
   ```

   - Otherwise, if you do have one, make sure it includes `"VivaAP"` in the `load_order` array, or enable it from in-game
   - If done correctly, the mods folder should look like this:

   ```
   - `mods`
   --- `VivaAP`
   ------ `audio`
   ------ `managed`
   ------ `plugins`
   ------ `textures`
   ------ `icon.png`
   ------ `mod.toml`
   ```

4. **Install the APWorld**
   - On the same [latest release](https://github.com/dlueben1/Viva-Pinata-TiP-Archipelago/releases/latest) page, download the `.apworld` file found at the bottom.
   - Once downloaded, open your Archipelago Launcher
   - In the launcher, search for "Install APWorld" and click "Open"
   - Select the `.apworld` file
   - **Regardless of what it says, restart your launcher before continuing**

5. **Launch and Connect to your Archipelago Session**: In the Archipelago Launcher, search for "Launch TiP" and click "Open". Then, follow the instructions on the Launcher that shows up. You will need a patch file from your host/session!

> [!IMPORTANT]
> To validate that your mod is working properly, press "F5" in game and make sure the mod is enabled and shows up there!

> [!WARNING]
> The game will still run normally if you launch it directly, but the Archipelago Mod activates **only** if you launch the game through your Archipelago Launcher!

## Universal Tracker

Optional YAML-less tracking requires [Universal Tracker v0.3.9 or newer](https://github.com/FarisTheAncient/Archipelago/releases/latest).
Install `tracker.apworld` alongside the TiP APWorld, restart Archipelago, and connect Universal Tracker to your slot. You can generate and play seeds without installing the tracker.

## Gameplay

- There are in-game notifications when receiving/sending AP Items
- If you press `~` you will see the complete Archipelago log, mixed in with the TiP log

## What's Included

### Randomized Items

- Seeds, produce, garden items, candy, and Paper Pets accessories needed for Pinatas to visit/reside/romance
- Piñata home blueprints
- Chocolate Coins (filler)

### Location Checks

- Earn checks from non-legendary piñata awards, including Sour piñata awards.
- Earn checks from all 114 native plant and tree growth and bonus growth awards.
- Reach Gardener Levels to earn checks up to your selected goal level.

### Goals

- Reach a configurable Gardener Level.
  - The default goal is level 30; levels 195 and 196 are currently unavailable because legendary award XP is excluded from the progression model.

### Quality-of-Life Improvements

- Choose `professor_pester: vanilla`, `shuffle`, or `disable` (default) in your YAML. Shuffle adds the useful **Scare Away Prof. Pester** item. Your patch carries the selected option for offline play, and received ownership is cached for offline restarts. Use the matching 0.0.4 or newer launcher and client; older patches retain disable behavior. Active departure and in-flight introduction handling still need gameplay validation.
- Native in-game Archipelago notifications featuring Jeffe show received items and sent checks.
- Universal bait compatibility lets any valid bait satisfy bait requirements when trapping piñatas (will eventually be togglable, but forced on for now).
- Launch a session through the Archipelago Launcher using its player-specific patch; the launcher remembers your ReTiP executable for next time.

### Current Limitations

**This project is still in early development**. Legendary piñata awards and trapping awards are not currently included as checks. Progression logic uses some gameplay assumptions and has not been fully validated in-game; compatibility with other mods is not yet established.

Thus, I haven't yet implemented:

- Shopkeeper shuffling
- Tool shuffling
- Packet shuffling
- Requirement randomization
- Anything related to Langston/Baits
- Lots of Quality-of-Life features
- Polish

And the tutorials are still enabled and the starter garden / tutorial rewards do not account for logic.

This is an alpha, so it's not going to be perfect yet, but I appreciate your patience as I work to implement all of these things. This has been a big undertaking just to get what you see so far!

### What is NOT planned

- In-game Multiplayer/System-Link for Archipelago

## Troubleshooting

- If you use MSI Afterburner or Revatuner, make sure they're OFF before playing the game

## Credits

- [Archipelago](https://archipelago.gg/) and its contributors for the multiworld randomizer.
- [SolarCookies](https://github.com/SolarCookies) for [ReTiP](https://github.com/SolarCookies/TiP-Recomp) and for the generous help throughout the modding process.
- ReXFabric for the modding interface used by the client, as provided by ReTiP.
- [Archipelago.MultiClient.Net](https://github.com/ArchipelagoMW/Archipelago.MultiClient.Net) and its contributors for the .NET Archipelago client library.
- StarlightNebula for the amazing logo artwork!

## AI Disclosure

This project is AI-assisted, such that my Local LLM (Qwen) and occasionally Codex were used to help with the disassembly of VP TiP. It also has been used for boilerplate that would be annoying to scaffold out.

The architecture, features, and final code are all written and maintained by me. I'm not a "vibe coder", I've been a Software Engineer for most of my life, so I only use AI to help speed-up the tedious work since this is a hobby project of mine.

With respect to @SolarCookies wishes, I have not used AI to run against any of their code specific to the recomp - I've only used it against the original Xbox 360 disassembly.

I'm also a human who makes mistakes, so if anything seems wrong with the repo, please reach out and I'd be happy to resolve any issues!
