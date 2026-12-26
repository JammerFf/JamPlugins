# Tests on generated pixel maps, synthetic material and synthetic geometry.
# No running game, player configuration, or original mod modifications.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.51'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'System.Drawing.Common.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $BuildPath 'JTweaks.dll'))
$dir=Join-Path $env:TEMP ('XIVKitSeamTest-'+[Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($dir)|Out-Null
$script:checks=0
function Check([bool]$ok,[string]$what){if(!$ok){throw "FAILED $what"};$script:checks++;"PASS $what"}
function Reject([scriptblock]$action,[string]$what){try{&$action|Out-Null;$ok=$false}catch{$ok=$true};Check $ok $what}
function Vertex([float]$x,[float]$y,[float]$z,[float]$u,[float]$v){
  [JTweaks.Seam.SeamModels+Vertex]::new([Numerics.Vector3]::new($x,$y,$z),[Numerics.Vector2]::new($u,$v),[Numerics.Vector2]::new($u,$v))
}
function Material([string]$shader='skin.shpk',[uint32]$skinKey=0x2BDB45F1){
 $names=@('chara/test/base.tex','chara/test/norm.tex','chara/test/mask.tex')
 $str=[Text.Encoding]::ASCII.GetBytes(($names -join [char]0)+[char]0+$shader+[char]0)
 $table=16+4*$names.Count;$header=$table+$str.Length;$sampler=$header+20;$values=$sampler+36
 $b=[byte[]]::new($values+4)
 [BitConverter]::GetBytes([uint32]0x01030000).CopyTo($b,0)
 [BitConverter]::GetBytes([uint16]$b.Length).CopyTo($b,4)
 [BitConverter]::GetBytes([uint16]$str.Length).CopyTo($b,8)
 $b[12]=3;$offset=0
 for($i=0;$i -lt 3;$i++){[BitConverter]::GetBytes([uint16]$offset).CopyTo($b,16+4*$i);$offset+=$names[$i].Length+1}
 [BitConverter]::GetBytes([uint16]$offset).CopyTo($b,10)
 [BitConverter]::GetBytes([uint16]0x8000).CopyTo($b,18)
 $str.CopyTo($b,$table)
 [BitConverter]::GetBytes([uint16]4).CopyTo($b,$header)
 [BitConverter]::GetBytes([uint16]1).CopyTo($b,$header+2)
 [BitConverter]::GetBytes([uint16]3).CopyTo($b,$header+6)
 [BitConverter]::GetBytes([uint32]0x380CAED0).CopyTo($b,$header+12)
 [BitConverter]::GetBytes($skinKey).CopyTo($b,$header+16)
 $ids=@([uint32]0x115306BE,[uint32]0x0C5EC1F1,0x8A4E82B6u)
 for($i=0;$i -lt 3;$i++){[BitConverter]::GetBytes($ids[$i]).CopyTo($b,$sampler+12*$i);$b[$sampler+12*$i+8]=[byte]$i}
 return ,$b
}
function TileMaterial {
 $orig=Material;$p=16+4*($orig[12]+$orig[13]+$orig[14])+[BitConverter]::ToUInt16($orig,8)+$orig[15]+[BitConverter]::ToUInt16($orig,6)
 $start=$p+20;$samplerBytes=36;$values=$start+32+$samplerBytes
 $b=[byte[]]::new($values+20)
 [Array]::Copy($orig,0,$b,0,$start)
 [Array]::Copy($orig,$start,$b,$start+32,$samplerBytes)
 [BitConverter]::GetBytes([uint16]$b.Length).CopyTo($b,4)
 [BitConverter]::GetBytes([uint16]20).CopyTo($b,$p)
 [BitConverter]::GetBytes([uint16]4).CopyTo($b,$p+4)
 $ids=@([uint32]0x4255F2F4,[uint32]0x2E60B071,[uint32]0x12C6AC9F,[uint32]0x12345678)
 $offsets=@(0,4,12,16);$sizes=@(4,8,4,4)
 for($i=0;$i -lt 4;$i++){
  [BitConverter]::GetBytes($ids[$i]).CopyTo($b,$start+8*$i)
  [BitConverter]::GetBytes([uint16]$offsets[$i]).CopyTo($b,$start+8*$i+4)
  [BitConverter]::GetBytes([uint16]$sizes[$i]).CopyTo($b,$start+8*$i+6)
 }
 $floats=@(63,200,200,1,7)
 for($i=0;$i -lt $floats.Count;$i++){[BitConverter]::GetBytes([single]$floats[$i]).CopyTo($b,$values+4*$i)}
 return ,$b
}
try {
 $face=[JTweaks.Seam.SeamModels+Vertex[]]::new(12)
 $body=[JTweaks.Seam.SeamModels+Vertex[]]::new(12)
 $far=[JTweaks.Seam.SeamModels+Vertex[]]::new(12)
 for($i=0;$i -lt 12;$i++){
  $a=$i*[Math]::PI/6;$x=.05*[Math]::Cos($a);$z=.04*[Math]::Sin($a)
  $face[$i]=Vertex $x 1.4 $z (.25+.08*[Math]::Cos($a)) (.25+.08*[Math]::Sin($a))
  $body[$i]=Vertex $x 1.401 $z (.65+.08*[Math]::Cos($a)) (.65+.08*[Math]::Sin($a))
  $far[$i]=Vertex $x 1.43 $z .9 .9
 }
 $ring=[JTweaks.Seam.SeamModels]::FindRing($face,$body)
 Check ($null -ne $ring -and $ring.Points.Length -eq 12) 'Independent UVs matched by neck geometry'
 Check ($ring.Gap -lt .002 -and $ring.Gap -gt 0) 'Measured gap in model coordinates'
 Check ($null -eq [JTweaks.Seam.SeamModels]::FindRing($face,$far)) 'Reject incompatible geometry'
 Check ($null -eq [JTweaks.Seam.SeamModels]::FindRing($face[0..4],$body)) 'Reject partial ring'
 $loops=[JTweaks.Seam.SeamModels+Vertex[][]]::new(1);$loops[0]=$face
 $mesh=[JTweaks.Seam.SeamModels+Mesh]::new('mt_c0801f0001_fac_a.mtrl',$face,$loops)
 $aligned=[JTweaks.Seam.SeamModels]::AlignReference($mesh,$ring)
 Check ($null -ne $aligned -and $aligned.RaceAdjusted) 'Shared-body reference matching'
 Check ([JTweaks.Seam.SeamModels]::IsFaceModel('chara/human/c0201/obj/face/f0001/model/c0201f0001_fac.mdl')) 'Recognizes active face model'
 Check ([JTweaks.Seam.SeamModels]::IsBodyModel('chara/equipment/e0000/model/c0201e0000_top.mdl')) 'Recognizes worn body mesh'
 Check (![JTweaks.Seam.SeamModels]::SafeGamePath('chara/../../config.tex','.tex')) 'Rejects traversal'
 Reject { [JTweaks.Seam.SeamModels]::Read([byte[]]::new(100)) } 'Reject invalid model'
 $r=[JamsOverlayTool.Rgba32]::new(180,140,130,220)
 $b=[JamsOverlayTool.Rgba32]::new(100,120,110,91)
 $ref=[JamsOverlayTool.PngPixels]::new(128,128,$r);$t=[JamsOverlayTool.PngPixels]::new(256,256,$b)
 $channels=[JTweaks.Seam.SeamBlend+Channels]
 $token=[Threading.CancellationToken]::None
 try{
  $res=[JTweaks.Seam.SeamBlend]::Apply($t,$ref,$ring,$false,$channels::Color,1,.03,$token)
  Check ($res.ChangedPixels -gt 100 -and $res.ChangedPixels -lt 256*256/3) 'Colour correction is local'
  Check ($res.EstimatedAfter -lt $res.DifferenceBefore*.15) 'Matched ring colour mismatch substantially decreases'
  Check ($t[2,2] -eq $b) 'Distant pixels untouched'
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.R -gt 170 -and $sample.A -eq 91) 'RGB matched with original diffuse alpha preserved'
 }finally{$t.Dispose()}
 $t=[JamsOverlayTool.PngPixels]::new(256,256,$b)
 try{
  $res=[JTweaks.Seam.SeamBlend]::Apply($t,$ref,$ring,$false,$channels::SkinTint,1,.03,$token)
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.R -eq 100 -and $sample.G -eq 120 -and $sample.B -gt 125 -and $sample.A -eq 91) 'Normal map tint B only; tangent and lip/wetness alpha preserved'
 }finally{$t.Dispose()}
 $t=[JamsOverlayTool.PngPixels]::new(256,256,$b)
 try{
  $res=[JTweaks.Seam.SeamBlend]::Apply($t,$ref,$ring,$false,$channels::Mask,1,.03,$token)
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.R -gt 170 -and $sample.G -gt 135 -and $sample.B -eq 110 -and $sample.A -eq 91) 'Mask specular/roughness RG only; SSS and alpha preserved'
  Reject { [JTweaks.Seam.SeamBlend]::Apply($t,$ref,$ring,$false,$channels::Color,2,.03,$token) } 'Reject excessive strength'
 }finally{$t.Dispose()}
 $t=[JamsOverlayTool.PngPixels]::new(256,256,$b)
 try{
  $res=[JTweaks.Seam.SeamBlend]::Apply($t,$ref,$ring,$false,$channels::NormalDetail,1,.03,$token)
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.R -ge 125 -and $sample.R -le 130 -and $sample.G -ge 125 -and $sample.G -le 130 -and $sample.B -eq 110 -and $sample.A -eq 91) 'Optional neutral normal detail leaves data channels unchanged'
 }finally{$t.Dispose();$ref.Dispose()}
 $ref=[JamsOverlayTool.PngPixels]::new(128,128,$b);$t=[JamsOverlayTool.PngPixels]::new(256,256,$b)
 try{
  $res=[JTweaks.Seam.SeamBlend]::ApplyAdjusted($t,$ref,$ring,$false,$channels::Color,1,.03,20,$token)
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.R -gt 115 -and $sample.A -eq 91) 'Manual brightness compensation when raw textures already match'
  Check ($t[2,2] -eq $b) 'Manual compensation is localized'
 }finally{$t.Dispose();$ref.Dispose()}
 $mat=Material;$m=[JTweaks.Seam.SeamMaterial]::Parse($mat)
 Check ($null -ne $m -and $m.Color.Path -eq 'chara/test/base.tex' -and $m.Normal.Path -eq 'chara/test/norm.tex' -and $m.Mask.Path -eq 'chara/test/mask.tex') 'Correct sampler identities, not filename guesses'
 Check ($m.Color.Dx11) 'DX11 texture flag'
 Check ([JTweaks.Seam.SeamMaterial]::LoadedPath($m.Color,[string[]]@('chara/test/base.tex','chara/test/--base.tex')) -eq 'chara/test/--base.tex') 'Prefer correct DX11 variant'
 Check ($null -eq [JTweaks.Seam.SeamMaterial]::LoadedPath($m.Normal,[string[]]@('chara/test/no.tex'))) 'Missing active texture rejected'
 Check ($null -eq [JTweaks.Seam.SeamMaterial]::Parse((Material 'hair.shpk'))) 'Reject non-skin shader'
 Check ($null -eq [JTweaks.Seam.SeamMaterial]::Parse((Material 'skin.shpk' 123))) 'Reject special skin mode'
 $bad=[byte[]]$mat.Clone();$bad[4]=0;Reject { [JTweaks.Seam.SeamMaterial]::Parse($bad) } 'Reject malformed material'
 $tileMat=TileMaterial;$tile=[JTweaks.Seam.SeamMaterial]::Parse($tileMat).Pores
 Check ($null -ne $tile -and $tile.Index -eq 63 -and $tile.Scale.X -eq 200 -and $tile.Scale.Y -eq 200 -and $tile.Alpha -eq 1) 'Verified tile constants parsed from the material table'
 Check ($null -eq [JTweaks.Seam.SeamMaterial]::Parse($mat).Pores) 'Missing tile constants cannot be patched'
 $before=[byte[]]$tileMat.Clone()
 $desired=[JTweaks.Seam.SeamMaterial+Tile]::new(63,[Numerics.Vector2]::new(200,200),0)
 $patched=[JTweaks.Seam.SeamMaterial]::PatchTile($tileMat,$desired)
 $checksum=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($tileMat))
 Check ($checksum -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($before))) 'Source material never mutated'
 Check ([JTweaks.Seam.SeamMaterial]::Parse($patched).Pores.Alpha -eq 0) 'Pore isolation sets tile alpha to 0'
 $different=@(for($i=0;$i -lt $before.Length;$i++){if($before[$i] -ne $patched[$i]){$i}})
 Check ($different.Count -gt 0 -and @($different|Where-Object {$_ -lt $before.Length-8 -or $_ -ge $before.Length-4}).Count -eq 0) 'Diagnostic changes only tile alpha bytes'
 $newTile=[JTweaks.Seam.SeamMaterial+Tile]::new(12,[Numerics.Vector2]::new(71,92),.5)
 $edited=[JTweaks.Seam.SeamMaterial]::PatchTile($tileMat,$newTile)
 $after=[JTweaks.Seam.SeamMaterial]::Parse($edited)
 Check ($after.Pores -eq $newTile) 'Pore index, UV scale and strength roundtrip'
 Check ([BitConverter]::ToSingle($edited,$edited.Length-4) -eq 7) 'Unrelated shader constant preserved'
 Check ($after.Color -eq [JTweaks.Seam.SeamMaterial]::Parse($tileMat).Color) 'Texture references remain unchanged'
 Reject { [JTweaks.Seam.SeamMaterial]::PatchTile($mat,$newTile) } 'Patch rejects missing constants'
 $badTile=[byte[]]$tileMat.Clone();$header=16+4*($badTile[12]+$badTile[13]+$badTile[14])+[BitConverter]::ToUInt16($badTile,8)+$badTile[15]+[BitConverter]::ToUInt16($badTile,6)
 # Make the unrelated constant overlap tile alpha; patch must refuse.
 [BitConverter]::GetBytes([uint16]12).CopyTo($badTile,$header+20+3*8+4)
 Reject { [JTweaks.Seam.SeamMaterial]::PatchTile($badTile,$newTile) } 'Refuses overlapping material constants'
 Reject { [JTweaks.Seam.SeamMaterial]::PatchTile($tileMat,[JTweaks.Seam.SeamMaterial+Tile]::new(999,[Numerics.Vector2]::One,1)) } 'Refuses invalid tile index'
 $density=[JTweaks.Seam.SeamModels]::UvDensity([Numerics.Vector3]::Zero,[Numerics.Vector3]::UnitX,[Numerics.Vector3]::UnitY,[Numerics.Vector2]::Zero,[Numerics.Vector2]::new(2,0),[Numerics.Vector2]::new(0,3))
 Check ([Math]::Abs($density.X-2) -lt .001 -and [Math]::Abs($density.Y-3) -lt .001) 'Measured independent U/V frequency from known surface'
 Check ([JTweaks.Seam.SeamModels]::UvDensity([Numerics.Vector3]::Zero,[Numerics.Vector3]::Zero,[Numerics.Vector3]::Zero,[Numerics.Vector2]::Zero,[Numerics.Vector2]::Zero,[Numerics.Vector2]::Zero) -eq [Numerics.Vector2]::Zero) 'Degenerate geometry rejected'
 foreach($point in $ring.Points){$point.FaceDensity=[Numerics.Vector2]::new(10,20);$point.BodyDensity=[Numerics.Vector2]::new(2,4)}
 $ft=[JTweaks.Seam.SeamMaterial+Tile]::new(63,[Numerics.Vector2]::new(20,20),1)
 $bt=[JTweaks.Seam.SeamMaterial+Tile]::new(63,[Numerics.Vector2]::new(200,200),.8)
 $auto=[JTweaks.Seam.SeamMaterial]::MatchPores($bt,$ft,$ring,$false,[Numerics.Vector2]::One)
 Check ($auto.DensityMeasured -and $auto.Settings.Scale.X -eq 100 -and $auto.Settings.Scale.Y -eq 100 -and $auto.Settings.Alpha -eq 1) 'Automatic body density uses UV ratio rather than copying raw scale'
 $auto=[JTweaks.Seam.SeamMaterial]::MatchPores($ft,$bt,$ring,$true,[Numerics.Vector2]::new(2,.5))
 Check ($auto.DensityMeasured -and [Math]::Abs($auto.Settings.Scale.X-80) -lt .001 -and [Math]::Abs($auto.Settings.Scale.Y-20) -lt .001) 'Automatic face density supports independent tuning'
 foreach($point in $ring.Points){$point.FaceTileDensity=[Numerics.Vector2]::new(5,10)}
 Check ([JTweaks.Seam.SeamModels]::HasFaceTileUv($ring)) 'Valid packed secondary face tile UV detected'
 $tileRing=[JTweaks.Seam.SeamModels]::PoreRing($ring,$true)
 Check ($tileRing.Points[0].FaceDensity -eq [Numerics.Vector2]::new(5,10) -and $tileRing.Points[0].Face -eq $ring.Points[0].Face -and $ring.Points[0].FaceDensity -eq [Numerics.Vector2]::new(10,20)) 'Secondary pore density is independent of texture mapping and preserves original ring'
 $fallback=[JTweaks.Seam.SeamMaterial]::MatchPores($ft,$bt,[JTweaks.Seam.SeamModels+Ring]::new([JTweaks.Seam.SeamModels+Match[]]@(),0,$false),$true,[Numerics.Vector2]::One)
 Check (!$fallback.DensityMeasured -and $fallback.Settings.Scale -eq $ft.Scale) 'Unavailable geometry keeps target scale instead of guessing'
 # Tangent-aware normal map matching: a 90-degree UV rotation must rotate the
 # encoded tilt, and skin tint / wetness / lip data must remain byte-identical.
 $z=[Numerics.Vector3]::UnitZ;$y=[Numerics.Vector3]::UnitY;$nx=-[Numerics.Vector3]::UnitX
 $frameA=[JTweaks.Seam.SeamModels]::MakeFrame($z,$y,1)
 $frameB=[JTweaks.Seam.SeamModels]::MakeFrame($z,$nx,1)
 Check ($null -ne $frameA -and $null -ne $frameB) 'Native packed normal basis reconstructs tangent frame'
 $proj=[JTweaks.Seam.SeamSurface]::Project([Numerics.Vector2]::new(153,127.5),$frameB,$frameA)
 Check ([Math]::Abs($proj.X-127.5) -lt .01 -and [Math]::Abs($proj.Y-153) -lt .01) 'Normal map tilt rotates across different UV orientations'
 $mirror=[JTweaks.Seam.SeamModels]::MakeFrame($z,$y,-1)
 $mirrorTilt=[JTweaks.Seam.SeamSurface]::Project([Numerics.Vector2]::new(153,127.5),$mirror,$frameA)
 Check ([Math]::Abs($mirrorTilt.X-102) -lt .01 -and [Math]::Abs($mirrorTilt.Y-127.5) -lt .01) 'Mirrored tangent handedness is preserved'
 foreach($point in $ring.Points){$point.FaceBasis=$frameA;$point.BodyBasis=$frameB}
 Check ([JTweaks.Seam.SeamSurface]::Available($ring)) 'Compatible geometry exposes shading match'
 $oldPixel=[JamsOverlayTool.Rgba32]::new(128,128,189,37)
 $refPixel=[JamsOverlayTool.Rgba32]::new(153,128,42,255)
 $t=[JamsOverlayTool.PngPixels]::new(256,256,$oldPixel);$r=[JamsOverlayTool.PngPixels]::new(128,128,$refPixel)
 try{
   $res=[JTweaks.Seam.SeamSurface]::Apply($t,$r,$ring,$true,1,.03,$token)
   Check ($res.ChangedPixels -gt 100 -and $res.ChangedPixels -lt 256*256/3) 'Normal-map correction is confined to the seam'
   Check ($res.EstimatedAfter -lt $res.DifferenceBefore*.15) 'Shading tilt discrepancy decreases substantially'
   $sample=$t[[int](.33*256),[int](.25*256)]
   Check ($sample.R -ge 125 -and $sample.R -le 130 -and $sample.G -gt 149) 'Surface direction is corrected in destination tangent space'
   Check ($sample.B -eq 189 -and $sample.A -eq 37 -and $t[2,2] -eq $oldPixel) 'Skin influence, alpha, and distant pixels unchanged'
   Reject {[JTweaks.Seam.SeamSurface]::Apply($t,$r,$ring,$true,2,.03,$token)} 'Reject invalid shading strength'
 }finally{$t.Dispose();$r.Dispose()}
 $ring.Points[0].FaceBasis=[JTweaks.Seam.SeamModels]::MakeFrame([Numerics.Vector3]::UnitX,$y,1)
 Check (![JTweaks.Seam.SeamSurface]::Available($ring)) 'Refuse strongly mismatched neck mesh normals'
 $ring.Points[0].FaceBasis=$frameA
 $r=[JamsOverlayTool.PngPixels]::new(128,128,[JamsOverlayTool.Rgba32]::new(12,34,170,7))
 $t=[JamsOverlayTool.PngPixels]::new(256,256,[JamsOverlayTool.Rgba32]::new(127,121,255,255))
 try{
  $res=[JTweaks.Seam.SeamBlend]::Apply($t,$r,$ring,$false,$channels::BodyTileMask,1,.03,$token)
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.A -lt 7 -and $sample.R -eq 127 -and $sample.G -eq 121 -and $sample.B -eq 255) 'Body tile diagnostic fades alpha to zero without changing RGB'
  Check ($t[2,2].A -eq 255 -and $r[20,20].A -eq 7) 'Body tile diagnostic leaves distant pixels and face lip mask untouched'
  Reject {[JTweaks.Seam.SeamBlend]::Apply($t,$r,$ring,$true,$channels::BodyTileMask,1,.03,$token)} 'Cannot apply body tile diagnostic to face'
 }finally{$t.Dispose()}
 $t=[JamsOverlayTool.PngPixels]::new(256,256,[JamsOverlayTool.Rgba32]::new(130,100,103,91))
 try{
  $res=[JTweaks.Seam.SeamBlend]::Apply($t,$r,$ring,$false,$channels::MatteDiagnostic,1,.03,$token)
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.R -lt 5 -and $sample.G -gt 250 -and $sample.B -eq 103 -and $sample.A -eq 91) 'Matte diagnostic disables specular and raises roughness; preserves SSS and alpha'
  Check ($t[2,2].R -eq 130 -and $t[2,2].G -eq 100) 'Matte diagnostic localized'
 }finally{$t.Dispose()}
 $t=[JamsOverlayTool.PngPixels]::new(256,256,[JamsOverlayTool.Rgba32]::new(130,100,103,91))
 try{
  $res=[JTweaks.Seam.SeamBlend]::Apply($t,$r,$ring,$false,$channels::Subsurface,1,.03,$token)
  $sample=$t[[int](.73*256),[int](.65*256)]
  Check ($sample.R -eq 130 -and $sample.G -eq 100 -and $sample.B -gt 164 -and $sample.A -eq 91) 'Subsurface correction edits only blue mask channel'
 }finally{$t.Dispose();$r.Dispose()}
 $hidden=[JamsOverlayTool.Rgba32]::new(129,113,255,0)
 $png=[JamsOverlayTool.PngPixels]::new(8,8,$hidden);$path=Join-Path $dir 'packed-normal.png'
 try{$stream=[IO.File]::Create($path);try{$png.Save($stream)}finally{$stream.Dispose()};$loaded=[JamsOverlayTool.OverlayEngine]::LoadPng($path);try{Check ($loaded[2,2] -eq $hidden) 'Packed normal RG and skin influence survive PNG roundtrip at alpha zero'}finally{$loaded.Dispose()}}finally{$png.Dispose()}
 $localMat=Join-Path $dir 'generated.mtrl';[IO.File]::WriteAllBytes($localMat,$edited)
 $materialFiles=[Collections.Generic.Dictionary[string,string]]::new();$materialFiles.Add('chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_bibo.mtrl',$localMat)
 $matPmp=Join-Path $dir 'material.pmp';[JTweaks.Seam.SeamBlend]::Export($materialFiles,$matPmp)
 $matZip=[IO.Compression.ZipFile]::OpenRead($matPmp)
 try{Check ($matZip.Entries.Count -eq 3 -and $null -ne $matZip.GetEntry('materials/seam-0.mtrl')) 'Material-only PMP exports independently of texture edits'}finally{$matZip.Dispose()}
 $files=[Collections.Generic.Dictionary[string,string]]::new()
 $tex=Join-Path $dir 'generated.tex';[IO.File]::WriteAllBytes($tex,[byte[]]::new(96));$files.Add('chara/test/base.tex',$tex)
 $pmp=Join-Path $dir 'local.pmp';[JTweaks.Seam.SeamBlend]::Export($files,$pmp)
 $zip=[IO.Compression.ZipFile]::OpenRead($pmp)
 try{
  Check ($zip.Entries.Count -eq 3) 'PMP contains only manifest, redirects and corrected texture'
  $reader=[IO.StreamReader]::new($zip.GetEntry('default_mod.json').Open());try{$redirect=$reader.ReadToEnd()|ConvertFrom-Json}finally{$reader.Dispose()}
  Check ($redirect.Files.'chara/test/base.tex' -eq 'textures/seam-0.tex') 'PMP uses correct game path'
 }finally{$zip.Dispose()}
 Reject {[JTweaks.Seam.SeamBlend]::Export($files,$pmp)} 'Never overwrite existing export'
 "Seam Fix: $checks checks passed."
}finally{
 if(Test-Path -LiteralPath $dir){$resolved=(Resolve-Path -LiteralPath $dir).Path;if($resolved.StartsWith((Join-Path $env:TEMP 'XIVKitSeamTest-'),[StringComparison]::OrdinalIgnoreCase)){Remove-Item -LiteralPath $resolved -Recurse -Force}}
}
