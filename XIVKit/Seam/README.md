# Seam Fix (testing)

Enable the optional feature in XIVKit, then open /xivkit seam. The window scans the current player's worn face and upper-body models and the skin shader materials actually loaded by Penumbra. Prefer a simple outfit exposing the neck. Choose which side should change, preview, and export a separate local PMP if the effect is useful. Import the PMP with higher priority than the skin mods. Clear preview or close the window to undo the temporary effect. Preview may affect other characters using the same collection if shared preview is explicitly enabled; pause any appearance synchronization before testing.

This prototype does not modify original mods, inject new native hooks, change model geometry, alter facial makeup shader keys, or automatically change entire-material shader constants. Mesh matching uses bounded LOD0 position/index/UV data. For shared-race body models, it first verifies the body seam against the base-race vanilla face, then uses the actual face's closed lower rim for approximate correspondence. It rejects ambiguous or incompatible geometry instead of guessing. Large geometry gaps, fur, special skin shaders, incompatible connectors, 8K textures and some unusual layouts are not supported. The colour correction is an additive median sampled around the seam, with smooth UV-local feathering. It retains existing detail rather than copying the other texture wholesale, but tattoos close to the rim can still be affected. Inspect under multiple lighting conditions.

Channel choices are independent: diffuse RGB, normal blue (skin tint influence), and mask red/green (specular and roughness). Normal alpha is deliberately preserved (face lip mask and body wetness are not interchangeable). The optional normal detail control softens tangent XY near both sides instead of copying incompatible tangent-space vectors. Fine tune brightness and roughness when the displayed skin still differs due to material parameters. Material-value differences are diagnostic, not automatically overwritten.

Research references:
- Lumina model format: https://github.com/NotAdam/Lumina/blob/master/src/Lumina/Data/Files/MdlFile.cs
- Penumbra.GameData model/vertex and material format: https://github.com/Ottermandias/Penumbra.GameData/tree/main/Files
- Penumbra skin shader exporter reference: https://github.com/xivdev/Penumbra/blob/testing/Penumbra/Import/Models/Export/MaterialExporter.cs
- Existing workflow inspiration: https://github.com/link-0402/XIV-Instant-Edit/wiki/Fixing-the-Neck-Seam
- Skin shader channel reference: https://xivmodding.com/books/ff14-asset-reference-document/page/dawntrail-post-dt-shader-reference-table

The implementation uses only the existing XIVKit host and Penumbra IPC dependencies. No reference meshes, textures, private mods or generated PMP files are bundled. Tests: XIVKit.Tests/Test-Seam.ps1 uses synthetic geometry, PNGs, and material tables.
