# Synthetic single-LOD native V6 models; no user or game files.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.51'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $BuildPath 'JTweaks.dll'))
$checks=0
function Check([bool]$ok,[string]$name){if(!$ok){throw "FAILED $name"};$script:checks++;"PASS $name"}
function Reject([scriptblock]$action,[string]$name){try{&$action|Out-Null;$ok=$false}catch{$ok=$true};Check $ok $name}
function U16([byte[]]$b,[int]$p,[int]$x){[BitConverter]::GetBytes([uint16]$x).CopyTo($b,$p)}
function U32([byte[]]$b,[int]$p,[uint32]$x){[BitConverter]::GetBytes($x).CopyTo($b,$p)}
function F([byte[]]$b,[int]$p,[single]$x){[BitConverter]::GetBytes($x).CopyTo($b,$p)}
function G([byte[]]$b,[int]$p){[BitConverter]::ToUInt32($b,$p)}
function Fixture([bool]$reference,[string]$race='c0801'){
 $material="mt_$($race)f0001_fac_a.mtrl";$boneNames=if($reference){@('j_kubi','j_sebo_c')}else{@('j_sebo_c','j_kubi')}
 $names=@($material)+$boneNames;$string=[Text.Encoding]::ASCII.GetBytes(($names -join [char]0)+[char]0)
 $str=68+136+8;$mh=$str+$string.Length;$lod=$mh+56;$mesh=$lod+180;$mat=$mesh+36;$bone=$mat+4;$bt=$bone+8;$insert=$bt+8+4
 $morphCount=if($reference){10}else{0};$pad=$insert+32*$morphCount;$padding=(8-(($pad+1+192)%8))%8;$vb=$pad+1+$padding+192;$stride=52;$vs=20*$stride;$ib=$vb+$vs;$is=60*2
 $data=[byte[]]::new($ib+$is)
 U32 $data 0 0x01000006;U32 $data 4 136;U32 $data 8 ($vb-68-136);U16 $data 12 1;U16 $data 14 1;U32 $data 16 $vb;U32 $data 28 $ib;U32 $data 40 $vs;U32 $data 52 $is;$data[64]=1
 # Declaration: positions, normals, bitangents, primary UV, eight weights and indices.
 $decl=@(@(0,0,2,0,0),@(0,12,2,3,0),@(0,24,8,6,0),@(0,28,1,4,0),@(0,36,17,1,0),@(0,44,17,2,0))
 for($i=0;$i -lt $decl.Count;$i++){[byte[]]$entry=$decl[$i];$entry.CopyTo($data,68+8*$i)};$data[68+8*$decl.Count]=255
 U16 $data ($str-8) 3;U32 $data ($str-4) $string.Length;$string.CopyTo($data,$str)
 U16 $data ($mh+4) 1;U16 $data ($mh+10) 1;U16 $data ($mh+12) 2;U16 $data ($mh+14) 1;U16 $data ($mh+44) 2;$data[$mh+43]=[byte]$morphCount
 U16 $data ($lod+2) 1;U32 $data ($lod+32) $ib;$data[$lod+41]=[byte]$morphCount;U32 $data ($lod+44) $vs;U32 $data ($lod+48) $is;U32 $data ($lod+52) $vb;U32 $data ($lod+56) $ib
 # Unused LOD absolute values at EOF are common in mods and must still relocate.
 foreach($i in 1,2){U32 $data (16+4*$i) $data.Length;U32 $data (28+4*$i) $data.Length;U32 $data ($lod+60*$i+52) $data.Length;U32 $data ($lod+60*$i+56) $data.Length;$data[$lod+60*$i+40]=[byte]$morphCount}
 U16 $data $mesh 20;U32 $data ($mesh+4) 60;$data[$mesh+32]=[byte]$stride;$data[$mesh+35]=1
 U32 $data $mat 0;U32 $data $bone ($material.Length+1);U32 $data ($bone+4) ($material.Length+1+$boneNames[0].Length+1)
 U16 $data $bt 1;U16 $data ($bt+2) 2;U16 $data ($bt+4) 0;U16 $data ($bt+6) 1
 $data[$pad]=[byte]$padding
 $neck=if($reference){0}else{1};$spine=1-$neck
 for($i=0;$i -lt 20;$i++){
   $n=$i%10;$angle=$n*2*[Math]::PI/10;$x=.04*[Math]::Cos($angle);$z=.04*[Math]::Sin($angle);$y=if($i -lt 10){1.4}else{1.5};$p=$vb+$i*$stride
   F $data $p $x;F $data ($p+4) $y;F $data ($p+8) $z;F $data ($p+12) ([Math]::Cos($angle));F $data ($p+16) 0;F $data ($p+20) ([Math]::Sin($angle));
   $data[$p+24]=128;$data[$p+25]=255;$data[$p+26]=128;$data[$p+27]=255
   F $data ($p+28) (.5+.15*[Math]::Cos($angle));F $data ($p+32) ((.25+.1*[Math]::Sin($angle))+.35*[int]($i -ge 10))
   $data[$p+36]=153;$data[$p+37]=102;$data[$p+44]=[byte]$neck;$data[$p+45]=[byte]$spine
   if($reference -and $i -lt 10){$q=$insert+32*$i;F $data $q $x;F $data ($q+4) $y;F $data ($q+8) $z;U32 $data ($q+12) 0x6699;F $data ($q+16) ([Math]::Cos($angle));F $data ($q+20) 0;F $data ($q+24) ([Math]::Sin($angle));$data[$q+28]=[byte]$neck;$data[$q+29]=[byte]$spine}
 }
 for($i=0;$i -lt 10;$i++){$j=($i+1)%10;$indices=@($i,$j,($i+10),($j),($j+10),($i+10));for($n=0;$n -lt 6;$n++){U16 $data ($ib+12*$i+2*$n) $indices[$n]}}
 return [pscustomobject]@{Bytes=$data;Header=$mh;Lod=$lod;Insert=$insert;Vertex=$vb;Index=$ib;Stride=$stride}
}
$target=Fixture $false;$vanilla=Fixture $true
$t=$target.Bytes;$v=$vanilla.Bytes;$old=[byte[]]$t.Clone()
Check ([JTweaks.Seam.SeamNeckConnection]::Count($t) -eq 0) 'Missing neck records identified'
Check ([JTweaks.Seam.SeamNeckConnection]::Count($v) -eq 10) 'Reference connection count recognized'
$r=[JTweaks.Seam.SeamNeckConnection]::Restore($t,$v)
Check ([JTweaks.Seam.SeamNeckConnection]::Count($r) -eq 10 -and $r.Length-$t.Length -eq 320) 'Restores exactly ten connection records'
Check ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($t)) -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($old))) 'Original source remained byte-identical'
$extra=320; $tail=[byte[]]$t[$target.Insert..($t.Length-1)];$after=[byte[]]$r[($target.Insert+$extra)..($r.Length-1)]
Check ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($tail)) -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($after))) 'All original padding, bounds, vertices, weights and index bytes preserved'
Check ($r[$target.Insert+28] -eq 1 -and $r[$target.Insert+29] -eq 0) 'Neck and spine remapped by bone name, not slot index'
Check ((G $r 8) -eq (G $t 8)+320 -and (G $r 16) -eq $target.Vertex+320 -and (G $r 28) -eq $target.Index+320 -and (G $r 20) -eq $r.Length) 'Runtime size and active/unused geometry offsets moved'
Check ($r[$target.Lod+41] -eq 10 -and $r[$target.Lod+60+40] -eq 10 -and $r[$target.Lod+60+41] -eq 0) 'LOD0 owns ten neck records'
Reject {[JTweaks.Seam.SeamNeckConnection]::Restore($r,$v)} 'Reject rewriting existing connection records'
$bad=[byte[]]$t.Clone();$bad[$target.Vertex+36]=152;$bad[$target.Vertex+37]=103
Reject {[JTweaks.Seam.SeamNeckConnection]::Restore($bad,$v)} 'Reject different named bone blend'
$bad=[byte[]]$t.Clone();F $bad $target.Vertex .03
Reject {[JTweaks.Seam.SeamNeckConnection]::Restore($bad,$v)} 'Reject modified connection geometry'
$bad=[byte[]]$v.Clone();$bad[$vanilla.Insert+12]=0
Reject {[JTweaks.Seam.SeamNeckConnection]::Restore($t,$bad)} 'Reject unsupported reference connection flag'
$wrong=Fixture $true 'c0201'
Reject {[JTweaks.Seam.SeamNeckConnection]::Restore($t,$wrong.Bytes)} 'Reject different vanilla reference race'
$bad=[byte[]]$t.Clone();U32 $bad 0 0x01000005
Check ([JTweaks.Seam.SeamNeckConnection]::Count($bad) -eq 0) 'V5 scans safely without claiming support'
Reject {[JTweaks.Seam.SeamNeckConnection]::Restore($bad,$v)} 'Reject unsupported V5 restoration'
Reject {[JTweaks.Seam.SeamNeckConnection]::Count([byte[]]::new(20))} 'Reject truncated model scan'
"Seam neck connection: $checks checks passed."