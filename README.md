# Jam's Dalamud Repo

One custom plugin repository for **Fishies** and **Jam's XIVKit**, by JammerFf.

- **Fishies**: Name your fish and export aquarium plaques to Stagehand. Type /fishies to get started. [Documentation and source](https://github.com/JammerFf/fishies-release).
- **Jam's XIVKit**: Shortcuts for housing guest access and interior brightness. Type /xivkit for the feature window, or /xivkit housing for the remote.

## Install

In /xlsettings, open Experimental, add this URL under Custom Plugin Repositories, and save:

    https://raw.githubusercontent.com/JammerFf/jam-repo/main/repo.json

Open /xlplugins and search for the plugin you want. The URL is installable only when this repository is public.

If Fishies is already installed from its original repository, you can leave that installation and feed alone. To switch it to the combined feed, back up your plugin settings first, then uninstall it, remove the old Fishies feed, and reinstall Fishies from this feed. For XIVKit installed from a local test feed, follow the same steps for that plugin and its old feed. Avoid installing duplicate copies.

Fishies keeps using the original release packages; when publishing Fishies updates, keep its entry in repo.json in sync with the original release feed.

## XIVKit housing commands

- /xivkit: Enable or disable Housing.
- /xivkit housing: Open the Housing Remote.
- /xivkit housing brightness: Open or close Interior Settings. Use Apply to save brightness.
- /xivkit housing chamber, fc, private, or apt: Toggle guest access. Add lock or unlock to set a specific state.

Housing shortcuts recognize English menu labels and do not bypass the game's permission checks.

## Build XIVKit

Build with .NET 10 and matching Dalamud API 15 client assemblies:

    dotnet build JTweaks/JTweaks.csproj -c Release -p:DalamudLibPath="PATH_TO_DALAMUD_ASSEMBLIES"
    dotnet run --project JTweaks.Tests
