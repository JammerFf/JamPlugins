# Jam's XIVKit

Some smol QoL tweaks for our smol indie company game!!

- **Housing:** Control guest access and set interior brightness with a small remote. `/jm room` (experimental) travels to your own FC private chambers on your home world; `/jm room stop` cancels. Requires Lifestream for estate travel and MappingTheRealm or a saved Lifestream workshop path to reach the door. English menus only. `/xivkit room` is an alternative if `/jm` is occupied. **Bed route:** in your private room, open `/xivkit` > Features > Private room bed route. Start at the entrance, add a point at each turn, and add the last point where `/doze` works. `/jm bed` enters the room, walks the locally saved route with Lifestream and sends `/doze`; `/jm bed stop` cancels. Test from the room entrance first. `/xivkit bed` is the fallback.
- **Room mates:** Use incoming tells to toggle guest access or set brightness.
- **Guest Remote:** Send a configured tell with one click.
- **Friend List:** Search and sort friends, with optional automatic refresh every 5 or 10 minutes. (/jfl)
- **Zone Quantity:** Set a default character and object quantity with per-zone overrides. (/xivkit quantity)
- **Livepose toggles:** Bake LivePose tweaks into the active animation, export a local PMP or add a toggle. (/jampose)
- **Overlay Tool:** Layer and edit transparent body tattoo PNGs and normal maps, preview and export a local PMP, optionally bake to compatible Bibo+, Gen3/Eve and Gen2 female-body UVs. Requires Penumbra. (/jamoverlay or /xivkit overlay)
- **Live Hair Correction (experimental):** One toggle applies adaptive correction to compatible back-hair rigs, remembers settings, and stays enabled after the window closes. Requires Penumbra. (/xivkit hair)
  - Optional **Sync via PlayerSync** uses SimpleHeels (API 2.4+) tags. Both players need XIVKit, SimpleHeels, PlayerSync, and enabled live hair correction/sync. Only matching synchronized hair assets are accepted; the receiver calculates corrections locally for up to four nearby paired characters. No separate server, pose streaming, or replacement of LivePose's pose data. End-to-end compatibility is experimental.
  - Optional **Broadcast actual bone offsets via Heels LivePose** is a compatibility alternative to recipe sync. Recipients need Heels LivePose and PlayerSync, but not XIVKit. A rate-limited outgoing copy of the authoritative manual pose includes additive hair offsets only; saved poses are not edited. Remote motion may lag or look less smooth. Turn this option off to return to recipe sync.
- [XIVKit GPLv3 license](XIVKit/LICENSE) · [Credits](XIVKit/THIRD-PARTY-NOTICES.md)


# Fishies

Create custom text plaque's for your aquariums in your housing room. U can now name your fishies!!

Fishies requires Stagehand for exporting the plaque to and sharing it through Playersync.
       - **Stagehand repository** >
       
       https://github.com/universalconquistador/Stagehand/releases/latest/download/repo.json

# Jam's Messenger

An unofficial fork of XIV Instant Messenger by NightmareXIV for FINAL FANTASY XIV. Jam's Messenger adds optional quiet handling for shared XIVKit Room mates tells.


# Jam's Overlay Tool

Combine your skin and tattoo mods in game! Now also available as an optional XIVKit feature. Disable the standalone plugin before using the integrated version. Requires Penumbra.

## Install

Install like any other plugin. All plugins are in the main repository >

       https://raw.githubusercontent.com/JammerFf/JamPlugins/main/repo.json

Usage instructions for all the plugins are inside the menu's
