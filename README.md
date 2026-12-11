# Jam's XIVKit

Some smol QoL tweaks for our smol indie company game!!

**Housing** opens a small remote for guest access and interior brightness. **Room mates** lets people toggle housing guest access by sending you a matching tell. Both features are configurable in /xivkit.

## Install

1. Open /xlsettings, then go to **Experimental** > **Custom Plugin Repositories**.
2. Add this URL and save:

       https://raw.githubusercontent.com/JammerFf/JamPlugins/main/repo.json

3. Open /xlplugins, search for **Jam's XIVKit**, and click **Install**.

## Commands

| Command | What it does |
| --- | --- |
| /xivkit | Opens the XIVKit window, where you can configure Housing and Room mates or open the Commands List tab. |
| /xivkit help | Prints the grouped command list in your chat. |
| /xivkit housing | Opens or closes the Housing Remote. On open, it preselects your property if it recognizes it. |
| /xivkit housing brightness | Opens or closes Interior Settings. Use Apply to save changes. |
| /xivkit housing chamber | Toggles guest access for your FC private room. |
| /xivkit housing fc | Toggles guest access for your FC house. |
| /xivkit housing private | Toggles guest access for your personal house. |
| /xivkit housing apt | Toggles guest access for your apartment. |

Add lock or unlock to any of the four guest-access commands to set it directly, for example: /xivkit housing chamber lock.

## Room mates

1. Open /xivkit and select **Configure** next to **Room mates**.
2. Enter a regex trigger (for example, ^porch-lantern$ for an exact match), pick one of the four housing toggle commands, and click **Add rule**.
3. Enable **Room mates** in /xivkit. Each rule has its own checkbox, plus **Edit** and **Delete**.

The feature starts off. It only listens to incoming tells, and only the first enabled rule that matches runs. It matches the message text, not the sender: anyone who sends a matching tell can trigger the toggle. Use a distinct phrase and share it only with people you trust.
