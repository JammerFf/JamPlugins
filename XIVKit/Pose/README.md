# LivePose to Mod (Testing)

1. Enable the feature under /xivkit > Features, then Open or /jampose.
2. Select the original Penumbra animation mod and matching .livepose. By default, the tool uses the local player's current race and effective Penumbra configuration; every supported clip in matching active animation files is edited. Refresh if options change. Manual file selection is available for advanced use.
3. Confirm that the pose matches the animation. The source skeleton is taken from each original PAP header. Older race-qualified root names and the generic skeleton label are recognized for the matching game base skeleton; implicit identity track maps are validated and preserved. Unnamed bindings require a complete base-bone map.
4. Export a new .pmp, import it, and enable its priority above the original animation mod. Keep the original mod enabled. Disable that LivePose tweak in Heels to avoid doubling the change.

Experimental build: supports human body spline/interleaved animation clips and non-positional-IK pose offsets. Full .pose snapshots, positional IK, additive/predictive/quantized clips, multi-race conversion and editing existing mods are not supported. If any clip in a batch fails validation, no PMP is written. Head/neck/root offsets are excluded and original track mappings preserved. Test head targeting in-game. Native game animation baking can crash the client; only use trusted installed animation files and save your work before testing. Original files are not changed.
