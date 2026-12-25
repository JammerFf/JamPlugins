# Tests on generated pixel maps, synthetic material and synthetic geometry.
# No running game, player configuration, or original mod modifications.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.48'))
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
