# Synthetic native V6 neck charts; no player/game assets or private identifiers.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.52'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $BuildPath 'JTweaks.dll'))
$checks=0
function Check([bool]$ok,[string]$name){if(!$ok){throw "FAILED $name"};$script:checks++;"PASS $name"}
function Reject([scriptblock]$action,[string]$name){try{&$action|Out-Null;$ok=$false}catch{$ok=$true};Check $ok $name}
function U16([byte[]]$b,[int]$p,[int]$x){[BitConverter]::GetBytes([uint16]$x).CopyTo($b,$p)}
function U32([byte[]]$b,[int]$p,[uint32]$x){[BitConverter]::GetBytes($x).CopyTo($b,$p)}
function F([byte[]]$b,[int]$p,[single]$x){[BitConverter]::GetBytes($x).CopyTo($b,$p)}
function G([byte[]]$b,[int]$p){[BitConverter]::ToUInt32($b,$p)}
function Fixture([bool]$connector){
 # Face chart uses four rings, with a large local UV stretch. Connector has
 # two rings and a 0.6mm upper offset with identical bone weights.
 $matName=if($connector){'mt_c0201b0001_bibo.mtrl'}else{'mt_c0801f0001_fac_a.mtrl'}
 $attr=if($connector){'atr_cn_neck'}else{'atr_face'}
 $names=@($attr,$matName,'j_sebo_c','j_kubi');$strBytes=[Text.Encoding]::ASCII.GetBytes(($names -join [char]0)+[char]0)
 $str=68+136+8;$mh=$str+$strBytes.Length;$lod=$mh+56;$mesh=$lod+180;$at=$mesh+36;$sub=$at+4;$mat=$sub+16;$bone=$mat+4;$bt=$bone+8;$pad=$bt+8+4;$padding=(8-(($pad+1+192)%8))%8;$vb=$pad+1+$padding+192;$stride=60;$rings=if($connector){2}else{4};$vertexCount=$rings*10;$indexCount=($rings-1)*60;$vs=$vertexCount*$stride;$ib=$vb+$vs;$is=$indexCount*2;$data=[byte[]]::new($ib+$is)
 U32 $data 0 0x01000006;U32 $data 4 136;U32 $data 8 ($vb-68-136);U16 $data 12 1;U16 $data 14 1;U32 $data 16 $vb;U32 $data 28 $ib;U32 $data 40 $vs;U32 $data 52 $is;$data[64]=1
 $decl=@(@(0,0,2,0,0),@(0,12,2,3,0),@(0,24,8,6,0),@(0,28,3,4,0),@(0,44,17,1,0),@(0,52,17,2,0));for($i=0;$i -lt $decl.Count;$i++){[byte[]]$entry=$decl[$i];$entry.CopyTo($data,68+8*$i)};$data[68+8*$decl.Count]=255
 U16 $data ($str-8) 4;U32 $data ($str-4) $strBytes.Length;$strBytes.CopyTo($data,$str)
 U16 $data ($mh+4) 1;U16 $data ($mh+6) 1;U16 $data ($mh+8) 1;U16 $data ($mh+10) 1;U16 $data ($mh+12) 2;U16 $data ($mh+14) 1;U16 $data ($mh+44) 2
 U16 $data ($lod+2) 1;U32 $data ($lod+32) $ib;U32 $data ($lod+44) $vs;U32 $data ($lod+48) $is;U32 $data ($lod+52) $vb;U32 $data ($lod+56) $ib
 U16 $data $mesh $vertexCount;U32 $data ($mesh+4) $indexCount;U16 $data ($mesh+12) 1;$data[$mesh+32]=[byte]$stride;$data[$mesh+35]=1
 U32 $data $at 0;U32 $data ($sub+4) $indexCount;U32 $data ($sub+8) 1
 U32 $data $mat ($attr.Length+1);U32 $data $bone ($attr.Length+1+$matName.Length+1);U32 $data ($bone+4) ($attr.Length+1+$matName.Length+1+9)
 U16 $data $bt 1;U16 $data ($bt+2) 2;U16 $data ($bt+4) 0;U16 $data ($bt+6) 1;$data[$pad]=[byte]$padding
 for($r=0;$r -lt $rings;$r++){for($i=0;$i -lt 10;$i++){
  $a=$i*2*[Math]::PI/10;$x=.04*[Math]::Cos($a);$z=.04*[Math]::Sin($a);$y=if($connector){1.4006-.025*$r}else{1.4+.02*$r};$o=$vb+($r*10+$i)*$stride
  F $data $o $x;F $data ($o+4) $y;F $data ($o+8) $z;F $data ($o+12) ([Math]::Cos($a));F $data ($o+16) 0;F $data ($o+20) ([Math]::Sin($a));$data[$o+24]=128;$data[$o+25]=255;$data[$o+26]=128;$data[$o+27]=255
  F $data ($o+28) (.5+.15*[Math]::Cos($a));F $data ($o+32) (.4+.08*[Math]::Sin($a)+.15*$r)
  F $data ($o+36) (.5+.12*[Math]::Cos($a));F $data ($o+40) (.3+.02*[Math]::Sin($a)+.004*$r)
  $data[$o+44]=102;$data[$o+45]=153;$data[$o+52]=0;$data[$o+53]=1
 }}
 for($r=0;$r -lt $rings-1;$r++){for($i=0;$i -lt 10;$i++){$a=$r*10+$i;$b=$r*10+(($i+1)%10);$q=@($a,$b,($a+10),$b,($b+10),($a+10));for($n=0;$n -lt 6;$n++){U16 $data ($ib+$r*120+12*$i+2*$n) $q[$n]}}}
 return [pscustomobject]@{Bytes=$data;Vertex=$vb;Index=$ib;Stride=$stride;Attr=$at}
}
$f=Fixture $false;$c=Fixture $true;$fm=[JTweaks.Seam.SeamModels]::Read($f.Bytes)[0];$cm=[JTweaks.Seam.SeamModels]::Read($c.Bytes)[0];$ring=[JTweaks.Seam.SeamModels]::FindRing($fm.Boundary,$cm.Boundary)
Check ($null -ne $ring -and $ring.Points.Length -eq 10) 'Direct face and connector ring detected'
Check ([JTweaks.Seam.SeamGeometry]::IsConnector('chara/human/c0801/obj/body/b0002/model/c0801b0002_top.mdl')) 'Recognizes exact connector path'
Check (![JTweaks.Seam.SeamGeometry]::IsConnector('chara/equipment/e0000/model/c0201e0000_top.mdl')) 'Does not identify ordinary gear as connector'
$old=[byte[]]$c.Bytes.Clone();$r=[JTweaks.Seam.SeamGeometry]::RepairConnector($f.Bytes,$c.Bytes,$ring)
Check ($r.Vertices -eq 10 -and $r.GapBefore -gt .0005 -and $r.GapAfter -eq 0) 'Align all verified connector rim vertices exactly'
Check ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($old)) -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($c.Bytes))) 'Original connector untouched'
$allowed=[Collections.Generic.HashSet[int]]::new();for($j=0;$j -lt 10;$j++){for($i=0;$i -lt 24;$i++){[void]$allowed.Add($c.Vertex+$j*$c.Stride+$i)}}
$badWrite=$false;for($i=0;$i -lt $old.Length;$i++){if($old[$i] -ne $r.Bytes[$i] -and !$allowed.Contains($i)){$badWrite=$true;break}}
Check (!$badWrite) 'Only upper connector positions and normals may change'
$bad=[byte[]]$old.Clone();$bad[$c.Vertex+44]=110;$bad[$c.Vertex+45]=145
Reject {[JTweaks.Seam.SeamGeometry]::RepairConnector($f.Bytes,$bad,$ring)} 'Reject differing named neck weights'
$bad=[byte[]]$old.Clone();U32 $bad ($c.Attr+4+8) 0
Reject {[JTweaks.Seam.SeamGeometry]::RepairConnector($f.Bytes,$bad,$ring)} 'Reject mesh without neck attribute'
Reject {[JTweaks.Seam.SeamGeometry]::RepairConnector($f.Bytes,[byte[]]::new(100),$ring)} 'Reject malformed model'
# The relaxation is deliberately conservative; it must either improve the
# measured chart or refuse it, without mutating any source attributes.
$fo=[byte[]]$f.Bytes.Clone();try{$rel=[JTweaks.Seam.SeamGeometry]::RelaxPores($f.Bytes,$ring,[Numerics.Vector2]::new(50,50),[Numerics.Vector2]::new(50,50));Check ($rel.StretchAfter -lt $rel.StretchBefore) 'Relaxation improves triangle stretching';$badWrite=$false;for($i=0;$i -lt $fo.Length;$i++){if($fo[$i] -ne $rel.Bytes[$i] -and ($i -lt $f.Vertex -or $i -ge $f.Index -or (($i-$f.Vertex)%$f.Stride) -notin 36..43)){$badWrite=$true;break}};Check (!$badWrite) 'Relaxation changes only secondary UV coordinates'} catch [System.Management.Automation.MethodInvocationException] {Check ($_.Exception.InnerException -is [IO.InvalidDataException]) 'Conservative relaxation safely refuses unsupported chart'}
Check ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($fo)) -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($f.Bytes))) 'Original face untouched'
$dir=Join-Path $env:TEMP ('AutoSeamTest-'+[Guid]::NewGuid().ToString('N'));[IO.Directory]::CreateDirectory($dir)|Out-Null
try{
 $mdl=Join-Path $dir 'connector.mdl';$tex=Join-Path $dir 'sample.tex';$pmp=Join-Path $dir 'sample.pmp';[IO.File]::WriteAllBytes($mdl,$r.Bytes);[IO.File]::WriteAllBytes($tex,[byte[]]::new(100));
 $files=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal);$key='chara/human/c0801/obj/body/b0002/model/c0801b0002_top.mdl';$files.Add($key,$mdl);$files.Add('chara/test/alias.tex',$tex);$files.Add('chara/test/--alias.tex',$tex)
 [JTweaks.Seam.SeamBlend]::Export($files,$pmp)
 $zip=[IO.Compression.ZipFile]::OpenRead($pmp);try{
  Check ($zip.Entries.Count -eq 4) 'Export deduplicates two aliases for the same texture'
  $reader=[IO.StreamReader]::new($zip.GetEntry('default_mod.json').Open());try{$redirects=($reader.ReadToEnd()|ConvertFrom-Json).Files}finally{$reader.Dispose()}
  Check ($redirects.$key -like 'models/*.mdl') 'Export allows only a verified native connector model'
  Check ($redirects.'chara/test/alias.tex' -eq $redirects.'chara/test/--alias.tex') 'Both aliases refer to the same packed asset'
 }finally{$zip.Dispose()}
 $badfile=Join-Path $dir 'bad.mdl';[IO.File]::WriteAllBytes($badfile,$f.Bytes);$files[$key]=$badfile;Reject {[JTweaks.Seam.SeamBlend]::Export($files,(Join-Path $dir 'bad.pmp'))} 'Reject a non-connector mesh exported as a connector'
}finally{foreach($name in @('connector.mdl','sample.tex','sample.pmp','bad.mdl','bad.pmp')){$file=Join-Path $dir $name;if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}};[IO.Directory]::Delete($dir,$false)}
"Automatic seam geometry: $checks checks passed."