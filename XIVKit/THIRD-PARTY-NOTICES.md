# XIVKit license and credits

Jam's XIVKit 0.1.35 and later are licensed under GNU GPL version 3 or later (see LICENSE). This applies to XIVKit, not the other independent plugins in this repository. Corresponding source, including build scripts and tests, is available in the XIVKit and XIVKit.Tests directories of https://github.com/JammerFf/JamPlugins. The binary release is built from the corresponding release commit.

AnimationPap.cs and AnimationNative.cs adapted from [XIV Instant Edit](https://github.com/link-0402/XIV-Instant-Edit), commit c160d233d81161f842aa01862fe9fec624d34e62, by link-0402 and contributors (GPL-3.0-or-later); these in turn adapt [VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) by 0ceal0t and contributors (GPL-3.0), revision cebfba38a0b09ef5318f1a86e90c6d96d41a2717. Native animation reader/writer, sampler and PAP envelope source retained with minor dependency/name-helper adjustments. Model-space pose operations follow [Caraxi/LivePose](https://github.com/Caraxi/LivePose) revision a15782d12c4ab8e3f3d384456d959974087fc072 (GPL-3.0), including ordered offset stack and propagation semantics; the optional hair post-physics preview uses its documented UpdateBonePhysics signature and calls the original before applying model-space corrections. No upstream art or binary included. Dalamud, FFXIVClientStructs and Lumina are host-provided. Penumbra IPC invoked using public signatures, no bundled Penumbra.Api DLL. No external Havok SDK, license key, paid library, or Blender required.

Build: use .NET 10 SDK and the compatible Dalamud API 15 host references (set DalamudLibPath in JTweaks.csproj), or PowerShell 7.6 with .NET 10 and Roslyn reference assemblies, running XIVKit/Build.ps1 with a matching DalamudPath. No proprietary Havok SDK is distributed. Offline pose tests: XIVKit.Tests/PoseTests.csproj targets .NET 10 and contains synthetic input only.

Overlay Tool incorporates Jam's Overlay Tool 0.1.0.13 source (color/normal compositing, PNG handling and non-destructive piece editor). It uses the Windows .NET System.Drawing implementation and public Penumbra IPC; no additional package, external license key, image library, artwork, or generated texture is distributed. The original standalone distribution is independent. Offline regression fixtures are synthetic. Run XIVKit.Tests/Test-Overlay.ps1 with PowerShell 7.6 against a completed XIVKit build to exercise the exact compiled compositor and editor.

UV baking uses pre-calculated Bibo+ and Gen3 transfer-coordinate maps by Sebastina/Sebane1 (LooseTextureCompilerCore, MIT, https://github.com/Sebane1/LooseTextureCompilerCore), distributed by Proteus at https://github.com/solona-m/proteus/releases/tag/uvmaps-v1. The files are downloaded only for an explicitly requested bake if no verified local copy exists, and checked by exact length and SHA-256. No map data, model geometry, or external image library is bundled. The MIT notice follows. See the Proteus UV maps documentation for provenance: https://github.com/solona-m/proteus/blob/main/docs/uvmaps.md. Proteus is not a runtime dependency.

### MIT license (UV transfer map data)

Copyright (c) 2023 Sebastina

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

This program is distributed WITHOUT ANY WARRANTY; see GPLv3 for details. FFXIV and the referenced plugins are independent projects.

Hair/PhybFile.cs adapted from [XIV Instant Edit](https://github.com/link-0402/XIV-Instant-Edit), commit c160d233d81161f842aa01862fe9fec624d34e62, by link-0402 and contributors (GPL-3.0-or-later). Native physics reader/writer retained; namespace and attribution adjusted. XIVKit's hair collision patch is independent, uses only local resources and public Penumbra IPC, and has no additional runtime dependency.

Optional hair sync uses the documented tag IPC of [SimpleHeels](https://github.com/Caraxi/SimpleHeels) (API 2.4+) and the PlayerSync handled-actor IPC. The independent, versioned XIVKit hair tag contains bounded settings and model/physics fingerprints, not poses, native addresses or files; it is relayed by the existing sync connection. Receiving clients must opt in and run compatible XIVKit, SimpleHeels and PlayerSync. Neither Simple Heels nor PlayerSync is bundled or required for local hair correction.

The optional LivePose compatibility broadcaster follows the public LivePose_v2 format from [LivePose](https://github.com/Caraxi/LivePose/tree/a15782d12c4ab8e3f3d384456d959974087fc072), using its GetPose and SimpleHeels tag IPC to compose a rate-limited outgoing copy with additional verified hair offsets. It does not call SetPose locally, replace saved manual poses or replace unrelated manual pose entries. Hybrid mode sends a separately versioned recipe together with marked compatibility snapshots; only a verified opted-in receiver filters the marked hair additions. No user pose data is distributed.

The optional LivePose receiver filter is a modified GPLv3 build of [Caraxi/LivePose](https://github.com/Caraxi/LivePose/tree/a15782d12c4ab8e3f3d384456d959974087fc072), version 0.0.0.3 as bundled by Simple Heels 0.11.1.14. Copyright Caraxi and contributors. Exact corresponding source snapshot, modified IPC source files, license, and build instructions are in `XIVKit/ThirdParty/LivePosePatch/LivePose-filter-corresponding-source.zip` in the same public JamPlugins repository. The embedded compressed payload is inert unless the user explicitly prepares installation, allows the installer to request normal temporary Dalamud unload/reload (or completes manual unload), and the completed unload is verified. Reversible original backup; no SimpleHeels or PlayerSync binary is changed.
