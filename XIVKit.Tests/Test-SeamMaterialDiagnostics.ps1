# Synthetic materials only. No installed mod, game, or user data is accessed.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.52'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $BuildPath 'JTweaks.dll'))
$script:checks=0
function Check([bool]$ok,[string]$what){if(!$ok){throw "FAILED $what"};$script:checks++;"PASS $what"}
function Reject([scriptblock]$action,[string]$what){try{&$action|Out-Null;$ok=$false}catch{$ok=$true};Check $ok $what}
function Material([string]$mode='Body',[float]$red=1.4,[float]$green=1.3,[float]$blue=1.2,[float]$normal=1,[float]$shaderId=1,[bool]$includeShader=$true,[string[]]$names=@('chara/test/base.tex','chara/test/norm.tex','chara/test/mask.tex')) {
 $str=[Text.Encoding]::ASCII.GetBytes(($names -join [char]0)+[char]0+'skin.shpk'+[char]0)
 $table=16+4*$names.Count;$header=$table+$str.Length
 $keys=if($mode -eq 'Default'){0}else{1}
 $constants=$header+12+8*$keys
 $count=if($includeShader){4}else{3}
 $sampler=$constants+8*$count;$values=$sampler+36
 $b=[byte[]]::new($values+24)
 [BitConverter]::GetBytes([uint32]0x01030000).CopyTo($b,0)
 [BitConverter]::GetBytes([uint16]$b.Length).CopyTo($b,4)
 [BitConverter]::GetBytes([uint16]$str.Length).CopyTo($b,8)
 $b[12]=3;$offset=0
 for($i=0;$i -lt 3;$i++){[BitConverter]::GetBytes([uint16]$offset).CopyTo($b,16+4*$i);$offset+=$names[$i].Length+1}
 [BitConverter]::GetBytes([uint16]$offset).CopyTo($b,10)
 $str.CopyTo($b,$table)
 [BitConverter]::GetBytes([uint16]24).CopyTo($b,$header)
 [BitConverter]::GetBytes([uint16]$keys).CopyTo($b,$header+2)
 [BitConverter]::GetBytes([uint16]$count).CopyTo($b,$header+4)
 [BitConverter]::GetBytes([uint16]3).CopyTo($b,$header+6)
 if($keys){
   $skin=if($mode -eq 'Face'){0xF5673524u}elseif($mode -eq 'Body'){0x2BDB45F1u}else{0xABCDE123u}
   [BitConverter]::GetBytes([uint32]0x380CAED0).CopyTo($b,$header+12)
   [BitConverter]::GetBytes([uint32]$skin).CopyTo($b,$header+16)
 }
 $ids=@(0x2C2A34DDu,0xB5545FBBu,0x73981422u,0x59BDA0B1u)
 $offsets=@(0,12,16,20);$sizes=@(12,4,4,4)
 for($i=0;$i -lt $count;$i++){
   [BitConverter]::GetBytes([uint32]$ids[$i]).CopyTo($b,$constants+8*$i)
   [BitConverter]::GetBytes([uint16]$offsets[$i]).CopyTo($b,$constants+8*$i+4)
   [BitConverter]::GetBytes([uint16]$sizes[$i]).CopyTo($b,$constants+8*$i+6)
 }
 $samplerIds=@(0x115306BEu,0x0C5EC1F1u,0x8A4E82B6u)
 for($i=0;$i -lt 3;$i++){
   [BitConverter]::GetBytes([uint32]$samplerIds[$i]).CopyTo($b,$sampler+12*$i)
   $b[$sampler+12*$i+8]=[byte]$i
 }
 [BitConverter]::GetBytes($red).CopyTo($b,$values)
 [BitConverter]::GetBytes($green).CopyTo($b,$values+4)
 [BitConverter]::GetBytes($blue).CopyTo($b,$values+8)
 [BitConverter]::GetBytes($normal).CopyTo($b,$values+12)
 [BitConverter]::GetBytes([float]23.75).CopyTo($b,$values+16)
 [BitConverter]::GetBytes($shaderId).CopyTo($b,$values+20)
 return ,$b
}
function ConstantStart([byte[]]$b){$h=16+4*($b[12]+$b[13]+$b[14])+[BitConverter]::ToUInt16($b,8)+$b[15]+[BitConverter]::ToUInt16($b,6);return $h+12+8*[BitConverter]::ToUInt16($b,$h+2)}
$t=Material -mode Body -red 1.4 -green 1.1 -blue .9 -normal 1
$r=Material -mode Default -red .9 -green 1.2 -blue 1.3 -normal .7
# Unrecognized constant intentionally differs on reference, and must not be copied.
[BitConverter]::GetBytes([float]7.5).CopyTo($r,$r.Length-8)
$m=[JTweaks.Seam.SeamMaterial]
$tp=$m::Parse($t);$rp=$m::Parse($r)
Check ($tp.IsStandardBody -and !$tp.IsStandardFace -and $tp.IsOrdinarySkinLighting) 'Explicit ordinary body shader recognizes body-specific tile mask'
Check (!$rp.IsStandardBody -and $rp.IsStandardFace -and $rp.IsOrdinarySkinLighting) 'Omitted skin type resolves default face, never body'
$fp=$m::Parse((Material -mode Face))
Check ($fp.IsStandardFace -and !$fp.IsStandardBody) 'Explicit face shader is recognized'
Check ($null -eq $m::Parse((Material -mode Special))) 'Reject special skin mode'
Check ($null -ne $tp.Lighting -and [Math]::Abs($tp.Lighting.DiffuseColor.X-1.4) -lt .001 -and $tp.Lighting.NormalScale -eq 1) 'Read verified diffuse multiplier and normal scale'
$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($t))
$match=$m::MatchLighting($t,$r);$mp=$m::Parse($match.Bytes)
Check ($match.ComparedFields -eq 2 -and $match.ChangedFields -eq 2 -and $mp.Lighting -eq $rp.Lighting) 'Only two verified lighting constants are matched'
Check ($mp.IsStandardBody -and !$mp.IsStandardFace) 'Do not copy face shader key onto body'
Check ($hash -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($t))) 'Original source is unchanged'
$diffs=@(for($i=0;$i -lt $t.Length;$i++){if($t[$i] -ne $match.Bytes[$i]){$i}})
Check ($diffs.Count -gt 0 -and @($diffs|Where-Object {$_ -lt $t.Length-24 -or $_ -ge $t.Length-8}).Count -eq 0) 'Unknown constants, shader ID, texture bindings and all other bytes survive'
$same=$m::MatchLighting($match.Bytes,$r)
Check ($same.ComparedFields -eq 2 -and $same.ChangedFields -eq 0) 'Equal fields are reported without rewriting'
$special=Material -mode Body -shaderId 10
Check (!$m::Parse($special).IsOrdinarySkinLighting -and $null -eq $m::Parse($special).Lighting) 'Special metallic shader ID is never ordinary'
Reject { $m::MatchLighting($special,$r) } 'Special metallic shader ID refuses lighting patch'
$omitted=Material -mode Body -includeShader $false
Check (!$m::Parse($omitted).IsOrdinarySkinLighting) 'Missing shader ID is not treated as verified'
Reject { $m::MatchLighting($omitted,$r) } 'Missing shader ID rejects lighting match'
$bad=[byte[]]$t.Clone();$start=ConstantStart $bad
[BitConverter]::GetBytes([uint16]12).CopyTo($bad,$start+2*8+4)
Check (!$m::Parse($bad).IsOrdinarySkinLighting) 'Unrelated overlapping field blocks lighting support'
Reject { $m::MatchLighting($bad,$r) } 'Overlapping unknown constant refuses patch'
$bad=[byte[]]$t.Clone();$start=ConstantStart $bad
[BitConverter]::GetBytes([uint32]0xB5545FBBu).CopyTo($bad,$start+2*8)
Reject { $m::MatchLighting($bad,$r) } 'Duplicated known constant refuses patch'
$bad=[byte[]]$t.Clone();$start=ConstantStart $bad
[BitConverter]::GetBytes([uint16]8).CopyTo($bad,$start+6)
Reject { $m::MatchLighting($bad,$r) } 'Unknown width for known constant refuses patch'
$bad=Material -normal ([float]::NaN)
Reject { $m::MatchLighting($bad,$r) } 'Nonfinite normal scale refuses patch'
function AddSheen([byte[]]$src,[float]$ssao,[float]$rate,[float]$tint,[float]$aperture){
 $h=16+4*($src[12]+$src[13]+$src[14])+[BitConverter]::ToUInt16($src,8)+$src[15]+[BitConverter]::ToUInt16($src,6)
 $c=ConstantStart $src
 $oldSampler=$c+32
 $values=$oldSampler+32+36
 $b=[byte[]]::new($src.Length+48)
 [Array]::Copy($src,0,$b,0,$oldSampler)
 [Array]::Copy($src,$oldSampler,$b,$oldSampler+32,$src.Length-$oldSampler)
 [BitConverter]::GetBytes([uint16]$b.Length).CopyTo($b,4)
 [BitConverter]::GetBytes([uint16]40).CopyTo($b,$h)
 [BitConverter]::GetBytes([uint16]8).CopyTo($b,$h+4)
 $ids=@(0xB7FA33E2u,0x800EE35Fu,0x1F264897u,0xF490F76Eu)
 $data=@($ssao,$rate,$tint,$aperture)
 for($i=0;$i -lt 4;$i++){
   [BitConverter]::GetBytes([uint32]$ids[$i]).CopyTo($b,$oldSampler+8*$i)
   [BitConverter]::GetBytes([uint16](24+4*$i)).CopyTo($b,$oldSampler+8*$i+4)
   [BitConverter]::GetBytes([uint16]4).CopyTo($b,$oldSampler+8*$i+6)
   [BitConverter]::GetBytes([float]$data[$i]).CopyTo($b,$values+24+4*$i)
 }
 return ,$b
}
$ts=AddSheen $t .5 .1 .2 .9
$rs=AddSheen $r .9 .2 .3 1
$sh=$m::MatchLighting($ts,$rs)
Check ($sh.ComparedFields -eq 6 -and $sh.ChangedFields -eq 6) 'Compare verified common SSAO, sheen and base lighting'
Check ($m::Parse($sh.Bytes).Lighting -eq $m::Parse($rs).Lighting) 'All six verified common fields match'
Check ([BitConverter]::ToSingle($sh.Bytes,$sh.Bytes.Length-24) -eq 23.75) 'Unrelated constant remains unchanged with extended lighting fields'
$partial=$m::MatchLighting($t,$rs)
Check ($partial.ComparedFields -eq 2 -and $partial.Bytes.Length -eq $t.Length -and $null -eq $m::Parse($partial.Bytes).Lighting.SheenRate) 'Do not insert fields that are absent from target'
$bad=AddSheen $t 2 .3 .2 1
Reject { $m::MatchLighting($bad,$rs) } 'Out-of-range SSAO mask refuses patch'
$paths=[string[]]@('chara/test/long_face_base.tex','chara/test/long_face_norm.tex','chara/test/long_face_mask.tex')
$face=Material -mode Face -names $paths;$faceHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($face));$files=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal);$files.Add($paths[0],'synthetic-base.tex');$files.Add($paths[1],'synthetic-normal.tex')
$alias=$m::AliasCorrectedFaceMaps($face,'chara/test/face.mtrl',$paths,$files,$paths);$ap=$m::Parse($alias.Bytes)
Check ($alias.Count -eq 2 -and $files.Count -eq 4 -and !$files.ContainsKey($paths[0]) -and !$files.ContainsKey($paths[1])) 'Face-only aliases remove original shared texture redirects'
Check ($files.ContainsKey($ap.Color.Path) -and $files.ContainsKey($ap.Normal.Path) -and $ap.Mask.Path -eq $paths[2]) 'Aliased material references corrected maps only'
Check ($ap.Lighting -eq $m::Parse($face).Lighting -and $alias.Bytes.Length -eq $face.Length -and $faceHash -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($face))) 'Alias preserves other material data and original source'
$bad=Material -mode Face;$files=[Collections.Generic.Dictionary[string,string]]::new();$files.Add('chara/test/base.tex','synthetic.tex');$short=[string[]]@('chara/test/base.tex','chara/test/norm.tex','chara/test/mask.tex')
Reject {$m::AliasCorrectedFaceMaps($bad,'chara/test/face.mtrl',$short,$files,$short)} 'Reject alias when name is too short'
Check ($files.Count -eq 1 -and $files.ContainsKey($short[0])) 'Rejected alias leaves redirects untouched'
"Seam material diagnostics: $checks checks passed."