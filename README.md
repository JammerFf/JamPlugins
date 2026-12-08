# Jam's XIVKit

Some smol QoL tweaks for our smol indie company game.

Housing is the first feature: open a small remote for guest access and interior brightness. Turn it on or off anytime from the XIVKit window.

## Install

1. Open /xlsettings, then go to **Experimental** > **Custom Plugin Repositories**.
2. Add this URL and save:

       https://raw.githubusercontent.com/JammerFf/JamPlugins/main/repo.json

3. Open /xlplugins, search for **Jam's XIVKit**, and click **Install**.

Coming from the local preview? Back up your settings, uninstall the preview, and remove the old preview feed before reinstalling from the URL above.

## Commands

| Command | What it does |
| --- | --- |
| /xivkit | Opens the XIVKit window, where you can turn Housing on or off. |
| /xivkit housing | Opens the remote and preselects your property if it recognizes it. |
| /xivkit housing brightness | Opens or closes Interior Settings. Use Apply to save changes. |
| /xivkit housing chamber | Toggles guest access for your FC private room. |
| /xivkit housing fc | Toggles guest access for your FC house. |
| /xivkit housing private | Toggles guest access for your personal house. |
| /xivkit housing apt | Toggles guest access for your apartment. |

Add lock or unlock to any of the four guest-access commands to set it directly, for example: /xivkit housing chamber lock.

Housing shortcuts recognize English menu labels and follow the game's usual permission checks.

## Build

Build with .NET 10 and matching Dalamud API 15 client assemblies:

    dotnet build JTweaks/JTweaks.csproj -c Release -p:DalamudLibPath="PATH_TO_DALAMUD_ASSEMBLIES"
    dotnet run --project JTweaks.Tests
