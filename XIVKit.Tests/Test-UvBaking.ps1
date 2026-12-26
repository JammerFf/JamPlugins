# Tests on synthetic PNGs and material tables. Optional MapDirectory tests only public pinned maps.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.52'),[string]$MapDirectory='')
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'System.Drawing.Common.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $BuildPath 'JTweaks.dll'))
$dir=Join-Path $env:TEMP ('XIVKitUvTest-'+[Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($dir)|Out-Null
$script:uvChecks=0
function Check([bool]$ok,[string]$what){if(!$ok){throw "FAILED $what"};$script:uvChecks++;"PASS $what"}
function Reject([scriptblock]$action,[string]$what){try{&$action|Out-Null;$ok=$false}catch{$ok=$true};Check $ok $what}
function Save($im,[string]$path){$s=[IO.File]::Create($path);try{$im.Save($s)}finally{$s.Dispose()}}
function Material([string[]]$paths)
{
 $str=[Text.Encoding]::ASCII.GetBytes(($paths -join [char]0)+[char]0);$table=16+4*$paths.Count
 $b=[byte[]]::new($table+$str.Length)
 [BitConverter]::GetBytes([uint32]0x01030000).CopyTo($b,0)
 [BitConverter]::GetBytes([uint16]$b.Length).CopyTo($b,4)
 [BitConverter]::GetBytes([uint16]$str.Length).CopyTo($b,8)
 $b[12]=[byte]$paths.Count
 $o=0;for($i=0;$i -lt $paths.Count;$i++){[BitConverter]::GetBytes([uint16]$o).CopyTo($b,16+4*$i);$o+=$paths[$i].Length+1}
 $str.CopyTo($b,$table);return ,$b
}
try{
 $bibo=[JamsOverlayTool.BodyUv]::Bibo;$gen3=[JamsOverlayTool.BodyUv]::Gen3;$gen2=[JamsOverlayTool.BodyUv]::Gen2
 Check ([JamsOverlayTool.BodyUvMaterials]::SourceFromIndex(0) -eq $bibo) 'Manual Bibo+ source is default index 0'
 Check ([JamsOverlayTool.BodyUvMaterials]::SourceFromIndex(1) -eq $gen3) 'Manual Gen3 source is index 1'
 Check ([JamsOverlayTool.BodyUvMaterials]::SourceFromIndex(2) -eq $gen2) 'Manual Gen2 source is index 2'
 Reject { [JamsOverlayTool.BodyUvMaterials]::SourceFromIndex(3) } 'No removed automatic or fourth UV source'
 $red=[JamsOverlayTool.Rgba32]::new(220,20,10,255);$green=[JamsOverlayTool.Rgba32]::new(10,210,25,255)
 $source=[JamsOverlayTool.PngPixels]::new(256,256,[JamsOverlayTool.Rgba32]::new(0,0,0,0))
 for($x=16;$x -lt 48;$x++){for($y=50;$y -lt 90;$y++){$source[$x,$y]=$red}}
 for($x=208;$x -lt 240;$x++){for($y=50;$y -lt 90;$y++){$source[$x,$y]=$green}}
 $crop=[JamsOverlayTool.UvBaker]::new($bibo,$gen2,$null,$false)
 $left=[JamsOverlayTool.UvBaker]::new($bibo,$gen2,$null,$true)
 $rightImage=$crop.Apply($source,128,256,$false);$leftImage=$left.Apply($source,128,256,$false)
 Check ($rightImage[90,65].G -eq 210 -and $rightImage[25,65].A -eq 0) 'Gen2 right crop retains only right artwork'
 Check ($leftImage[90,65].R -eq 220) 'Gen2 left side option mirrors left artwork'
 $expanded=[JamsOverlayTool.UvBaker]::new($gen2,$bibo,$null,$false).Apply($rightImage,256,256,$false)
 Check ($expanded[37,65].G -eq 210 -and $expanded[218,65].G -eq 210) 'Gen2 expands into both Bibo halves'
 Check ($expanded[100,65].A -eq 0) 'Transparent coverage stays transparent'
 # Synthetic transfer field: flip vertically, except one invalid source cell.
 $n=256;$coords=[uint32[]]::new($n*$n);$valid=[byte[]]::new($n*$n)
 for($y=0;$y -lt $n;$y++){for($x=0;$x -lt $n;$x++){
   $u=[uint32][math]::Round(($x+.5)/$n*65535);$v=[uint32][math]::Round((1-($y+.5)/$n)*65535)
   $idx=$y*$n+$x;$coords[$idx]=($u -shl 16) -bor $v;$valid[$idx]=1
 }}
 $valid[190*$n+220]=0
 $map=[JamsOverlayTool.UvMapData]::new($n,$n,$coords,$valid)
 $convert=[JamsOverlayTool.UvBaker]::new($bibo,$gen3,$map,$false)
 $flipped=$convert.Apply($source,256,256,$false)
 Check ($flipped[220,185].G -eq 210 -and $flipped[220,65].A -eq 0) 'Transfer map actually changes tattoo coordinates'
 Check ($flipped[220,190].A -eq 0) 'Invalid map texel remains transparent'
 $back=[JamsOverlayTool.UvBaker]::new($gen3,$bibo,$map,$false).Apply($flipped,256,256,$false)
 Check ($back[220,70].G -eq 210) 'Reverse map direction transfers back'
 $chain=[JamsOverlayTool.UvBaker]::new($gen3,$gen2,$map,$false).Apply($flipped,128,256,$false)
 Check ($chain[92,70].G -eq 210) 'Gen3 to Gen2 uses map and crop'
 $chainBack=[JamsOverlayTool.UvBaker]::new($gen2,$gen3,$map,$false).Apply($rightImage,256,256,$false)
 Check ($chainBack[220,185].G -eq 210 -and $chainBack[35,185].G -eq 210) 'Gen2 to Gen3 mirrors then transfers'
 Reject { [JamsOverlayTool.UvBaker]::new($bibo,$gen3,$null,$false).Apply($source,256,256,$false) } 'Missing map fails closed'
 # Direction-aware normals and base channels.
 $normal=[JamsOverlayTool.PngPixels]::new(256,256,[JamsOverlayTool.Rgba32]::new(0,0,0,0))
 for($x=16;$x -lt 48;$x++){for($y=50;$y -lt 90;$y++){$normal[$x,$y]=[JamsOverlayTool.Rgba32]::new(170,155,221,255)}}
 $normalFlip=$convert.Apply($normal,256,256,$true)
 Check ($normalFlip[30,185].R -eq 170 -and $normalFlip[30,185].G -eq 101 -and $normalFlip[30,185].B -eq 221) 'Vertical UV reflection flips normal G but preserves blue'
 Check ($normalFlip[120,185].A -eq 0) 'Normal only applies to covered pixels'
 $normalCrop=$left.Apply($normal,128,256,$true)
 Check ($normalCrop[100,65].R -eq 86 -and $normalCrop[100,65].G -eq 155) 'Mirrored Gen2 crop flips horizontal normal'
 # Materials, actual layout mapping and conservative failure on ambiguity.
 $stem='chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001'
 $texroot='chara/human/c0201/obj/body/b0001/texture/'
 $b='chara/bibo_mid_base.tex';$bn='chara/bibo_mid_norm.tex'
 $g=$texroot+'tfgen3midf_base.tex';$gn=$texroot+'tfgen3midf_norm.tex'
 $v=$texroot+'c0201b0001_base.tex';$vn=$texroot+'c0201b0001_norm.tex'
 $fixtures=@{}
 $fixtures["$($stem)_bibo.mtrl"]=Material @($b,$bn,'chara/bibo_mid_mask.tex')
 $fixtures["$($stem)_b.mtrl"]=Material @($g,$gn)
 $fixtures["$($stem)_a.mtrl"]=Material @($v,$vn)
 $read=[Func[string,byte[]]]{param($path)if($fixtures.ContainsKey($path)){return ,$fixtures[$path]};return $null}
 $exists=[Func[string,bool]]{param($path)return $path -in @($b,$bn,$g,$gn,$v,$vn)}
 $worn=[string[]]@("$($stem)_bibo.mtrl")
 Check ([JamsOverlayTool.BodyUvMaterials]::IsSupported($worn[0])) 'Recognizes female body material'
 Check (![JamsOverlayTool.BodyUvMaterials]::IsSupported($worn[0].Replace('c0201','c0101'))) 'Rejects male body layout in first release'
 Check (![JamsOverlayTool.BodyUvMaterials]::IsSupported('chara/equipment/e0000/material/mt_a.mtrl')) 'Rejects gear material aliases'
 $plan=[JamsOverlayTool.BodyUvMaterials]::Discover($b,$worn,$read,$exists,$true)
 Check ($plan.Count -eq 3 -and $plan[0].Layout -eq $bibo) 'Discovers exact Bibo, Gen3 and Gen2 siblings'
 Check ((($plan|Where-Object Layout -eq $gen3).Normal) -eq $gn) 'Discovers Gen3-specific normal from material'
 Check ((($plan|Where-Object Layout -eq $gen2).Color) -eq $v) 'Discovers vanilla-specific base from material'
 Reject { [JamsOverlayTool.BodyUvMaterials]::Discover($g,$worn,$read,$exists,$true) } 'Requires selected color on a worn material'
 $saved=$fixtures["$($stem)_b.mtrl"];$fixtures.Remove("$($stem)_b.mtrl")
 $partial=[JamsOverlayTool.BodyUvMaterials]::Discover($b,$worn,$read,$exists,$true)
 Check ($partial.Count -eq 2) 'Missing material is skipped rather than inventing a redirect'
 $fixtures["$($stem)_b.mtrl"]=Material @($b,$bn)
 Reject { [JamsOverlayTool.BodyUvMaterials]::Discover($b,$worn,$read,$exists,$true) } 'Incompatible shared texture fails closed'
 $fixtures["$($stem)_b.mtrl"]=$saved
 $corrupt=Material @($b);$corrupt[16]=255
 Reject { [JamsOverlayTool.BodyUvMaterials]::TexturePaths($corrupt) } 'Rejects invalid texture table offset'
 # Editor transformations happen before remap, and exact original compositing is available.
 $art=Join-Path $dir 'input.png';Save $source $art
 $base=Join-Path $dir 'base.png';$skin=[JamsOverlayTool.PngPixels]::new(256,256,[JamsOverlayTool.Rgba32]::new(30,60,90,120));Save $skin $base;$skin.Dispose()
 $layout=[JamsOverlayTool.EditLayout]::Detect($art,$null);$first=$layout.Pieces[0].Source
 $move=$layout.Set(0,$first.X,$first.Y+24,$first.W,$first.H,$true)
 $layer=[JamsOverlayTool.Layer]::new($art,$true,100);$layer.Edit=$move
 $out=Join-Path $dir 'baked.png'
 [JamsOverlayTool.OverlayEngine]::CompositeBaked($base,[JamsOverlayTool.Layer[]]@($layer),$out,$false,$convert,[Threading.CancellationToken]::None)
 $img=[JamsOverlayTool.OverlayEngine]::LoadPng($out)
 Check ($img[30,161].R -eq 220 -and $img[30,190].R -eq 30 -and $img[30,161].A -eq 120) 'Piece edit happens before remap and preserves target base alpha'
 $img.Dispose()
 $outOrig=Join-Path $dir 'original.png';$outIdentity=Join-Path $dir 'identity.png'
 [JamsOverlayTool.OverlayEngine]::Composite($base,[JamsOverlayTool.Layer[]]@($layer),$outOrig)
 [JamsOverlayTool.OverlayEngine]::CompositeBaked($base,[JamsOverlayTool.Layer[]]@($layer),$outIdentity,$false,$null,[Threading.CancellationToken]::None)
 Check ((Get-FileHash $outOrig).Hash -eq (Get-FileHash $outIdentity).Hash) 'Identity layout is byte-identical to original compositor'
 $fake=Join-Path $dir 'synthetic.tex';[IO.File]::WriteAllBytes($fake,[byte[]]@(10,20,30,40))
 $textures=[JamsOverlayTool.OverlayEngine+BakedTexture[]]@($plan|ForEach-Object {[JamsOverlayTool.OverlayEngine+BakedTexture]::new($_,$fake,$fake)})
 $pmp=Join-Path $dir 'uv.pmp'
 [JamsOverlayTool.OverlayEngine]::ExportBakedPack($textures,$pmp,'Synthetic UV bake')
 $zip=[IO.Compression.ZipFile]::OpenRead($pmp)
 try{$reader=[IO.StreamReader]::new($zip.GetEntry('default_mod.json').Open());try{$redirects=($reader.ReadToEnd()|ConvertFrom-Json -AsHashtable).Files}finally{$reader.Dispose()}
 Check ($redirects.Count -eq 6 -and $zip.Entries.Count -eq 8) 'PMP contains separate redirects and payloads for all layouts'
 Check ($redirects.Contains($b) -and $redirects.Contains($g) -and $redirects.Contains($v) -and $redirects.Contains($gn)) 'PMP uses correct detected game paths'
 }finally{$zip.Dispose()}
 Reject {[JamsOverlayTool.OverlayEngine]::ExportBakedPack($textures,$pmp,'No overwrite')} 'Existing PMP cannot be overwritten'
 Reject {[JamsOverlayTool.OverlayEngine]::ExportBakedPack([JamsOverlayTool.OverlayEngine+BakedTexture[]]@($textures[0],$textures[0]),(Join-Path $dir 'duplicate.pmp'),'Duplicate')} 'Duplicate redirects rejected'
 if($MapDirectory){
    foreach($pair in @(@($bibo,$gen3,'bibo_to_gen3_transfer.tif'),@($gen3,$bibo,'gen3_to_bibo_transfer.tif'))){
       $path=Join-Path $MapDirectory $pair[2]
       $real=[JamsOverlayTool.UvMapData]::ReadVerified($path,$pair[0],$pair[1],[Threading.CancellationToken]::None)
       $stream=[IO.File]::OpenRead($path);$pixel=[byte[]]::new(8);$different=0;$validCount=0
       try{foreach($y in 250,750,1250,1750,2250,2750,3250,3750){foreach($x in 250,750,1250,1750,2250,2750,3250,3750){
         $stream.Position=8+($y*4096L+$x)*8;$stream.ReadExactly($pixel)
         $u=([int]$pixel[0]*256+[int]$pixel[1])/65535.0;$vCoord=([int]$pixel[2]*256+[int]$pixel[3])/65535.0
         $present=$pixel[6] -ne 0 -or $pixel[7] -ne 0
         $uv=[Numerics.Vector2]::Zero;$result=$real.TrySample([single](($x+.5)/4096),[single](($y+.5)/4096),[ref]$uv)
         if($result -ne $present -or ($present -and ([math]::Abs($uv.X-$u) -gt 0.00001 -or [math]::Abs($uv.Y-$vCoord) -gt 0.00001))){throw 'Real TIFF decoding differs from original pixel bytes'}
         if($present){$validCount++;if([math]::Abs($uv.X-(($x+.5)/4096)) -gt .01 -or [math]::Abs($uv.Y-(($y+.5)/4096)) -gt .01){$different++}}
       }}}finally{$stream.Dispose()}
       Check ($validCount -gt 3 -and $different -gt 3) "Pinned real map decoded correctly with nonidentity layout: $($pair[2])"
       $gradient=[JamsOverlayTool.PngPixels]::new(256,256,[JamsOverlayTool.Rgba32]::new(0,0,0,0))
       for($gy=0;$gy -lt 256;$gy++){for($gx=0;$gx -lt 256;$gx++){$gradient[$gx,$gy]=[JamsOverlayTool.Rgba32]::new($gx,$gy,33,255)}}
       $actual=[JamsOverlayTool.UvBaker]::new($pair[0],$pair[1],$real,$false).Apply($gradient,512,512,$false)
       $seen=0;$unmapped=0
       foreach($dy in 40,120,200,280,360,440){foreach($dx in 40,120,200,280,360,440){
          $uv=[Numerics.Vector2]::Zero;$present=$real.TrySample([single](($dx+.5)/512),[single](($dy+.5)/512),[ref]$uv)
          $p=$actual[$dx,$dy]
          if($present){
             if($p.A -ne 255 -or [math]::Abs($p.R-$uv.X*255) -gt 2 -or [math]::Abs($p.G-$uv.Y*255) -gt 2){throw 'Actual rendered coordinate gradient disagrees with transfer map'}
             $seen++
          }else{if($p.A -ne 0){throw 'Unmapped texel was filled'};$unmapped++}
       }}
       Check ($seen -gt 3 -and $unmapped -gt 3) 'Real map pixel output follows recorded source coordinates and coverage'
       $actual.Dispose();$gradient.Dispose();$real=$null
    }
    Reject {[JamsOverlayTool.UvMapData]::ReadVerified((Join-Path $MapDirectory 'bibo_to_gen3_transfer.tif'),$gen3,$bibo,[Threading.CancellationToken]::None)} 'Pin rejects wrong directional map'
 }
 foreach($x in @($source,$rightImage,$leftImage,$expanded,$flipped,$back,$chain,$chainBack,$normal,$normalFlip,$normalCrop)){$x.Dispose()}
 "UV bake checks passed: $script:uvChecks"
}finally{
 $full=[IO.Path]::GetFullPath($dir);$expected=[IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\XIVKitUvTest-'
 if($full.StartsWith($expected,[StringComparison]::OrdinalIgnoreCase)){Remove-Item -LiteralPath $full -Recurse -Force}
}
