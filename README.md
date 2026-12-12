# Jam's XIVKit

Some smol QoL tweaks for our smol indie company game!!

- **Housing:** Control guest access and set interior brightness with a small remote.
- **Room mates:** Use incoming tells to toggle guest access or set brightness.
- **Guest Remote:** Send a configured tell with one click.

## Install

1. Open /xlsettings, then go to **Experimental** > **Custom Plugin Repositories**.
2. Add this URL and save:

       https://raw.githubusercontent.com/JammerFf/JamPlugins/main/repo.json

3. Open /xlplugins and install **Jam's XIVKit**, **Fishies**, or [**Jam's Messenger**](https://github.com/JammerFf/JamMessenger). One feed lists all three.

## Commands

| Command | What it does |
| --- | --- |
| /xivkit | Opens the feature settings and Commands List. |
| /xivkit help | Prints the grouped command list in your chat. |
| /xivkit housing | Opens or closes the Housing Remote, with the current property preselected when recognized. |
| /xivkit housing brightness | Opens or closes Interior Settings. |
| /xivkit housing brightness 1–5 | Sets the brightness of the property you're inside. Replace 1–5 with one number. |
| /xivkit housing chamber | Toggles guest access for your FC private room. |
| /xivkit housing fc | Toggles guest access for your FC house. |
| /xivkit housing private | Toggles guest access for your personal house. |
| /xivkit housing apt | Toggles guest access for your apartment. |
| /xivkit guest | Opens or closes the Guest Remote without sending a tell. |

Add lock or unlock to any of the four guest-access commands to set it directly, for example: /xivkit housing chamber lock.

## Room mates and Guest Remote

1. **Receiver:** Enable Room mates in /xivkit, click **Configure**, and choose the property. Check **Shared trigger**, enter a distinct word without regex markers, and save the rule.
2. **Sender:** Enable Guest Remote in /xivkit and open /xivkit guest. Check **Use one shared trigger**, enter the receiver as First Last@World and the same word, then save.
3. **Toggle guest access** sends the word by itself. Buttons **1–5** add a digit to set brightness. The receiver must be inside the rule's property and have lighting permissions.

For manual setup, leave **Shared trigger** unchecked in Room mates and enter a regex for a guest-access toggle. In Guest Remote, turn off shared mode and right-click a button to set its individual recipient and literal tell text.

These features start off. Room mates only processes incoming tells, and the first enabled rule that matches wins. Shared words are case-sensitive and aren't tied to a sender, so share them only with people you trust. Guest Remote sends ordinary tells and does not confirm that an action succeeded.

Enable **Quiet shared-trigger tells (preview)** in Room mates to hide exact incoming and outgoing shared triggers from game chat. Outgoing tells can also match the active Guest Remote shared word. They still send and never run your own Room mates rules. This is off by default and does not change ordinary tells, legacy regex rules, or other messenger plugins.
