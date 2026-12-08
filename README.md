# Jam's Dalamud Repo

One custom plugin repository for **Fishies** and **Jam's XIVKit**, by JammerFf.

- **Fishies**: Name your fish and export aquarium plaques to Stagehand. Type /fishies to get started. [Fishies instructions](FishMemories/README.md).
- **Jam's XIVKit**: Shortcuts for housing guest access and interior brightness. Type /xivkit for the feature window, or /xivkit housing for the remote.

## Install

In /xlsettings, open Experimental, add this URL under Custom Plugin Repositories, and save:

    https://raw.githubusercontent.com/JammerFf/jam-repo/main/repo.json

Open /xlplugins and search for the plugin you want. The URL is installable only when this repository is public.

If you installed Fishies or XIVKit from an older feed, back up your plugin settings first. Then uninstall the plugin, remove its old feed, and reinstall it from this feed. Use only one feed for future updates.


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
