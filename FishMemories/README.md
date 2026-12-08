# Fishies

Fishies is a plugin that lets you create custom text plaque's for your aquariums in your housing room. U can now name your fishies. Originally I made this so I could name my fish after my friends, I'm sure you can find other uses for it aswell though. Requires Stagehand to edit and upload the plaque's to PlayerSync.

## Install Fishies

**reguires Stagehand** https://stagehandxiv.com/

`https://github.com/universalconquistador/Stagehand/releases/latest/download/repo.json`

1. In Dalamud, open **Settings → Experimental → Custom Plugin Repositories**.
2. Add `https://raw.githubusercontent.com/JammerFf/JamPlugins/main/repo.json`, click **+**, then save.
3. Open `/xlplugins`, search **Fishies**, and click **Install**.

## Use Fishies

Make and share a fish plaque
1. Add your fish. In the room where your aquarium is, type /fishies and open Fish memories. Select or add an aquarium, then add at least one fish nickname. The giver and memory fields stay in Fishies and aren’t included in the exported plaque.
2. Place the plaque. Open Stagehand plaque and click Mount on surface. Aim at a flat vertical surface near your aquarium and choose Use preview. Use the sliders to fine-tune the position, then click Save plaque position.
3. Export to Stagehand. Pick a frame for each aquarium and click **Export room to Stagehand (local only)**. This creates one stage containing every plaque with a saved mount and at least one named fish in the room. Note the stage name in the confirmation. Nothing is shared yet.
4. Preview and adjust it. Type /stagehand, select your new stage under My Stages, and click Show. If you want to move or resize it, choose Open Editor and save your changes when you’re happy. For Wooden inlay, resize the whole plaque group so the frame and lettering stay together.
5. Share through PlayerSync. Stay in the room where you placed the plaque. Type /psync and make sure Stage Features is enabled. Go to Manage Stages → Upload new Stage → Upload a stage from Stagehand and choose the stage you just previewed. Click Use Current Location, double-check the room and who can see it, then upload.
Your friend needs Stagehand and PlayerSync with Stage Features enabled, but not Fishies. They can open Find Stages from your paired-player entry in PlayerSync and subscribe to the plaque.

If you change a fish name later, save any open Stagehand edits, then export again from the same room. Fishies refreshes the room stage and keeps its Stagehand position and size adjustments for plaques that use the same frame. Check **Use saved Fishies placements instead of Stagehand edits** before exporting if you want to reset them. In PlayerSync, update the existing shared stage with the latest local version so your friends only need one subscription. Hide in Stagehand only hides your local copy.
