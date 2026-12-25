# LivePose to Mod (Testing)

1. Enable the feature under /xivkit > Features, then Open or /jampose.
2. Select the original Penumbra animation mod, its exact option/PAP and animation clip. Both legacy and version 4 mod manifests are supported; use the filter to narrow the animation list. Choose the saved .livepose file made for that clip.
3. Confirm the matching source skeleton (defaults to the original PAP's declared human race).
4. Export a new .pmp, import it, and enable its priority above the original animation mod. Keep the original mod enabled. Disable that LivePose tweak in Heels to avoid doubling the change.

First experimental build: supports human body spline/interleaved animation clips and non-positional-IK pose offsets. Full .pose snapshots, positional IK, additive/predictive/quantized clips, multi-race conversion and editing existing mods are not supported. Head/neck/root offsets are excluded and original track mappings preserved. Test head targeting in-game. Native game animation baking can crash the client; only use trusted installed animation files and save your work before testing. Original files are not changed.
