# Offline tests use generated PNGs and a synthetic export payload. Never opens FFXIV.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.44'))
$ErrorActionPreference='Stop'
$root=$BuildPath
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'System.Drawing.Common.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'JTweaks.dll'))
$dir=Join-Path $env:TEMP ('JamsOverlayTest-'+[Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($dir) | Out-Null
$script:tests=0
function Check([bool]$ok,[string]$name) {
 if(!$ok){throw "Failed: $name"}
 $script:tests++; "PASS $name"
}
function Png([string]$name,[int]$width,[int]$height,[byte[]]$color,[bool]$transparent){
 $p=Join-Path $dir $name
 $im=[JamsOverlayTool.PngPixels]::new($width,$height,[JamsOverlayTool.Rgba32]::new($color[0],$color[1],$color[2],$color[3]))
 $s=[IO.File]::Create($p)
 try {
   if($transparent){$im[1,1]=[JamsOverlayTool.Rgba32]::new(0,0,0,0)}
   $im.Save($s)
 }finally{$s.Dispose();$im.Dispose()}
 $p
}
function Composite($name,[JamsOverlayTool.Layer[]]$layers){
 $out=Join-Path $dir $name
 [JamsOverlayTool.OverlayEngine]::Composite($base,$layers,$out)
 $out
}
function Pixel($path,[int]$x=0,[int]$y=0){
 $im=[JamsOverlayTool.OverlayEngine]::LoadPng($path)
 try{$im[$x,$y]}finally{$im.Dispose()}
}
function Reject([scriptblock]$action,[string]$needle,[string]$name){
 try{& $action | Out-Null; $result=$false}catch{$result=$_.ToString() -like "*$needle*"}
 Check $result $name
}
try{
 $base=Png 'base.png' 2 2 @(30,60,90,120) $false
 $rose=Png 'rose.png' 2 2 @(240,0,0,255) $true
 $blue=Png 'blue.png' 2 2 @(0,0,240,255) $true
 $opaque=Png "flat.png" 2 2 @(30,60,90,255) $false
 $tiny=Png 'tiny.png' 3 3 @(0,0,240,255) $true
 $a=[JamsOverlayTool.Layer]::new($rose,$true,100)
 $b=[JamsOverlayTool.Layer]::new($blue,$true,100)
 $half=[JamsOverlayTool.Layer]::new($rose,$true,50)
 $off=[JamsOverlayTool.Layer]::new($rose,$false,100)
 $p=Composite 'forward.png' @($a,$b)
 $f=Pixel $p
 Check ($f.B -eq 240 -and $f.R -eq 0) 'Later layer is on top'
 $q=Pixel (Composite 'reverse.png' @($b,$a))
 Check ($q.R -eq 240 -and $q.B -eq 0) 'Reordering changes output'
 $under=Pixel $p 1 1
 Check ($under.R -eq 30 -and $under.G -eq 60 -and $under.B -eq 90) 'Transparent pixels leave base alone'
 Check ($f.A -eq 120) 'Original skin alpha is preserved'
 $h=Pixel (Composite 'half.png' @($half))
 Check ($h.R -eq 135 -and $h.G -eq 30 -and $h.B -eq 45) '50% opacity blends RGB'
 $o=Pixel (Composite 'off.png' @($off))
 Check ($o.R -eq 30 -and $o.G -eq 60 -and $o.A -eq 120) 'Disabled layer is skipped'
 $resized=Composite 'scaled.png' @([JamsOverlayTool.Layer]::new($tiny,$true,100))
 $resizedImg=[JamsOverlayTool.OverlayEngine]::LoadPng($resized)
 try{
   Check ($resizedImg.Width -eq 2 -and $resizedImg.Height -eq 2) 'Same proportions resize automatically to base dimensions'
   Check ($resizedImg[0,0].B -gt 90 -and $resizedImg[0,0].R -lt 30 -and $resizedImg[0,0].A -eq 120) 'Resizing preserves color and base alpha'
 }finally{$resizedImg.Dispose()}
 $wide=Png 'wide.png' 4 2 @(0,0,240,255) $true
 $unticked=[JamsOverlayTool.Layer]::new($wide,$true,100)
 $unticked.FitDifferentAspectRatio=$false
 Reject {Composite 'bad.png' @($unticked)} 'Stretch to fit' 'Different proportions require per-layer opt-in'
 $fit=[JamsOverlayTool.Layer]::new($wide,$true,100)
 Check ($fit.FitDifferentAspectRatio) 'New layers stretch to fit by default'
 $stretched=Composite 'stretched.png' @($fit)
 $stretchImg=[JamsOverlayTool.OverlayEngine]::LoadPng($stretched)
 try{
   Check ($stretchImg.Width -eq 2 -and $stretchImg.Height -eq 2) 'Opt-in fits different proportions to base dimensions'
   Check ($stretchImg[0,0].B -eq 240 -and $stretchImg[0,0].A -eq 120) 'Opt-in applies tattoo without altering base alpha'
   Check ($stretchImg[0,1].B -lt 240 -and $stretchImg[0,1].A -eq 120) 'Resampling retains transparent coverage'
 }finally{$stretchImg.Dispose()}
 $atlas=Png 'portrait.png' 1024 2048 @(30,60,90,120) $false
 $square=Png 'square.png' 4096 4096 @(0,0,240,255) $true
 $squareFit=[JamsOverlayTool.Layer]::new($square,$true,100)
 $squareFit.FitDifferentAspectRatio=$true
 $portraitResult=Join-Path $dir 'portrait-result.png'
 [JamsOverlayTool.OverlayEngine]::Composite($atlas,[JamsOverlayTool.Layer[]]@($squareFit),$portraitResult)
 $portraitImage=[JamsOverlayTool.OverlayEngine]::LoadPng($portraitResult)
 try{
   Check ($portraitImage.Width -eq 1024 -and $portraitImage.Height -eq 2048 -and $portraitImage[100,100].B -eq 240) '4096-square overlay can render onto a 1024-by-2048 base'
 }finally{$portraitImage.Dispose()}
 Reject {Composite 'opaque.png' @([JamsOverlayTool.Layer]::new($opaque,$true,100))} 'no transparency' 'Rejects fully opaque tattoo inputs'
 Reject {Composite 'forward.png' @($a,$b)} 'already exists' 'Never overwrites an image'
 $fake=Join-Path $dir 'fake.png'
 [IO.File]::WriteAllBytes($fake,[byte[]]::new(40))
 Reject {[JamsOverlayTool.OverlayEngine]::LoadPng($fake)} "isn't a PNG" 'Rejects mislabeled file'
 $defaultId=[Guid]::NewGuid(); $effectiveId=[Guid]::NewGuid(); $selfId=[Guid]::NewGuid()
 Check ([JamsOverlayTool.OverlayEngine]::DefaultAllowSharedPreview) 'Shared collection preview is enabled by default'
 Reject {[JamsOverlayTool.OverlayEngine]::ValidatePreviewCollection($true,$defaultId,$defaultId,$selfId,$false,$false)} 'inherited collection' 'Default collection needs explicit opt-in'
 Check (([JamsOverlayTool.OverlayEngine]::ValidatePreviewCollection($true,$defaultId,$defaultId,$selfId,$false,$true)) -eq $defaultId) 'Opt-in uses existing Default collection'
 Reject {[JamsOverlayTool.OverlayEngine]::ValidatePreviewCollection($true,$effectiveId,$defaultId,$selfId,$false,$false)} 'inherited collection' 'Unassigned inherited collection needs explicit opt-in'
 Check (([JamsOverlayTool.OverlayEngine]::ValidatePreviewCollection($true,$effectiveId,$defaultId,$selfId,$false,$true)) -eq $effectiveId) 'Opt-in uses actual inherited collection'
 Check (([JamsOverlayTool.OverlayEngine]::ValidatePreviewCollection($true,$selfId,$defaultId,$selfId,$false,$false)) -eq $selfId) 'Assigned Yourself collection remains usable'
 Check (([JamsOverlayTool.OverlayEngine]::ValidatePreviewCollection($true,$effectiveId,$defaultId,$selfId,$true,$false)) -eq $effectiveId) 'Personal assignment keeps using its active collection'
 Reject {[JamsOverlayTool.OverlayEngine]::ValidatePreviewCollection($true,[Guid]::Empty,$defaultId,$selfId,$false,$true)} 'No active Penumbra' 'Opt-in never applies to a missing collection'
 $target='chara/human/c0201/obj/body/b0001/texture/--c0201b0001_base.tex'
 Check ([JamsOverlayTool.OverlayEngine]::IsBodyColor($target)) 'Accepts body color texture path'
 $bibo='chara/bibo_mid_base.tex'
 $biboOther='chara/bibo_raen_base.tex'
 Check ([JamsOverlayTool.OverlayEngine]::IsBodyColor($bibo)) 'Accepts an actual Bibo+ diffuse path'
 Check (!([JamsOverlayTool.OverlayEngine]::IsBodyColor('chara/bibo_mid_norm.tex'))) 'Rejects Bibo+ normal maps'
 Check (!([JamsOverlayTool.OverlayEngine]::IsBodyColor('chara/bibo_unrecognized_base.tex'))) 'Rejects unknown custom body paths'
 Check (([JamsOverlayTool.OverlayEngine]::PickScannedTarget([string[]]@($target,$bibo))) -eq $bibo) 'Prefers a sole Bibo+ target over standard body paths'
 Check (([JamsOverlayTool.OverlayEngine]::PickScannedTarget([string[]]@($target,$bibo,$biboOther))) -eq '') 'Requires a choice when multiple Bibo+ targets are scanned'
 Check (!([JamsOverlayTool.OverlayEngine]::IsBodyColor($target.Replace('_base','_norm')))) 'Rejects a normal map target'
 Check (!([JamsOverlayTool.OverlayEngine]::IsBodyColor('../opaque_d.tex'))) 'Rejects unrelated game path'
 $tex=Join-Path $dir 'overlay.tex';[IO.File]::WriteAllBytes($tex,[byte[]]@(1,2,3,4))
 $pack=Join-Path $dir 'Preview.pmp'
 [JamsOverlayTool.OverlayEngine]::ExportPack($tex,$target,$pack,'Test', 'Synthetic only')
 $z=[IO.Compression.ZipFile]::OpenRead($pack)
 try{
   Check ($z.Entries.Count -eq 3) 'Pack contains only metadata, mappings and generated texture'
   $reader=[IO.StreamReader]::new($z.GetEntry('default_mod.json').Open())
   try{$j=$reader.ReadToEnd()|ConvertFrom-Json -AsHashtable}finally{$reader.Dispose()}
   Check ($j.Files[$target] -eq 'textures/overlay.tex') 'Pack maps chosen game path to packaged texture'
   Check ($z.GetEntry('textures/overlay.tex').Length -eq 4) 'Pack preserves texture bytes'
 }finally{$z.Dispose()}
 Reject {[JamsOverlayTool.OverlayEngine]::ExportPack($tex,$target,$pack,'Test','Synthetic only')} 'already exists' 'Never overwrites an existing mod pack'
 $normalTarget='chara/bibo_mid_norm.tex'
 Check ([JamsOverlayTool.OverlayEngine]::IsMatchingNormal($bibo,$normalTarget)) 'Pairs actual Bibo+ color and normal targets'
 Check (!([JamsOverlayTool.OverlayEngine]::IsMatchingNormal($bibo,'chara/bibo_raen_norm.tex'))) 'Does not apply the normal to a different body'
 Check (!([JamsOverlayTool.OverlayEngine]::IsMatchingNormal($bibo,'chara/bibo_mid_mask.tex'))) 'Rejects non-normal textures'
 $normalBase=Png 'normal-base.png' 2 2 @(128,128,55,99) $false
 $normalArt=Png 'layer-normal.png' 2 2 @(176,100,232,255) $true
 $normalLayer=[JamsOverlayTool.Layer]::new($rose,$true,50)
 $normalLayer.NormalPath=$normalArt
 $normalLayer.BlendNormalBlue=$false
 $normalComposite=Join-Path $dir 'normal-composite.png'
 [JamsOverlayTool.OverlayEngine]::CompositeNormals($normalBase,[JamsOverlayTool.Layer[]]@($a,$normalLayer),$normalComposite)
 $np=Pixel $normalComposite
 Check ($np.R -eq 152 -and $np.G -eq 114 -and $np.B -eq 55 -and $np.A -eq 99) 'Normal blends R/G only and respects layer opacity'
 $transparentNormal=Pixel $normalComposite 1 1
 Check ($transparentNormal.R -eq 128 -and $transparentNormal.G -eq 128 -and $transparentNormal.B -eq 55 -and $transparentNormal.A -eq 99) 'Transparent pixels leave all base normal channels intact'
 $blueLayer=[JamsOverlayTool.Layer]::new($rose,$true,50)
 $blueLayer.NormalPath=$normalArt
 Check ($blueLayer.BlendNormalBlue) 'New normal layers blend extra detail by default'
 $withBlue=Join-Path $dir 'normal-with-blue.png'
 [JamsOverlayTool.OverlayEngine]::CompositeNormals($normalBase,[JamsOverlayTool.Layer[]]@($blueLayer),$withBlue)
 $bp=Pixel $withBlue
 Check ($bp.R -eq 152 -and $bp.G -eq 114 -and $bp.B -eq 144 -and $bp.A -eq 99) 'Opt-in also blends normal blue at layer opacity and preserves alpha'
 $outside=Pixel $withBlue 1 1
 Check ($outside.R -eq 128 -and $outside.G -eq 128 -and $outside.B -eq 55 -and $outside.A -eq 99) 'Opt-in leaves uncovered skin unchanged'
 $colorWithBlue=Pixel (Composite 'color-independent.png' @($blueLayer))
 Check ($colorWithBlue.R -eq 135 -and $colorWithBlue.G -eq 30 -and $colorWithBlue.B -eq 45 -and $colorWithBlue.A -eq 120) 'Normal option does not change diffuse color blending'
 $withNormal=Join-Path $dir 'Both.pmp'
 [JamsOverlayTool.OverlayEngine]::ExportPack($tex,$bibo,$withNormal,'Both','Synthetic only',$tex,$normalTarget)
 $both=[IO.Compression.ZipFile]::OpenRead($withNormal)
 try{
   $reader=[IO.StreamReader]::new($both.GetEntry('default_mod.json').Open())
   try{$mapping=$reader.ReadToEnd()|ConvertFrom-Json -AsHashtable}finally{$reader.Dispose()}
   Check ($both.Entries.Count -eq 4 -and $mapping.Files[$bibo] -eq 'textures/overlay.tex' -and $mapping.Files[$normalTarget] -eq 'textures/normal.tex') 'One PMP includes separate color and normal redirects'
   Check ($both.GetEntry('textures/normal.tex').Length -eq 4) 'Pack includes normal texture payload'
 }finally{$both.Dispose()}
 Reject {[JamsOverlayTool.OverlayEngine]::ExportPack($tex,$bibo,(Join-Path $dir 'InvalidPair.pmp'),'Bad','Synthetic only',$tex,'chara/bibo_raen_norm.tex')} 'must match' 'Export rejects mismatched normal targets'
  # UV editor: source regions and matching normal texture, tested through the actual compositor.
 function Atlas([string]$name,[int]$w,[int]$h,[scriptblock]$paint){
   $p=Join-Path $dir $name
   $im=[JamsOverlayTool.PngPixels]::new($w,$h,[JamsOverlayTool.Rgba32]::new(0,0,0,0))
   $s=[IO.File]::Create($p)
   try{& $paint $im; $im.Save($s)}finally{$s.Dispose();$im.Dispose()}
   $p
 }
 $art=Atlas 'edit-art.png' 32 32 {param($im)
    foreach($y in 4..5){foreach($x in 4..5){$im[$x,$y]=[JamsOverlayTool.Rgba32]::new(240,10,20,255)}}
    foreach($y in 20..21){foreach($x in 20..21){$im[$x,$y]=[JamsOverlayTool.Rgba32]::new(0,200,30,255)}}
 }
 $normal=Atlas 'edit-normal.png' 32 32 {param($im)
    foreach($y in 4..5){foreach($x in 3..6){$im[$x,$y]=[JamsOverlayTool.Rgba32]::new(176,100,232,255)}}
    foreach($y in 20..21){foreach($x in 20..21){$im[$x,$y]=[JamsOverlayTool.Rgba32]::new(130,190,20,255)}}
 }
 $skin=Png 'edit-skin.png' 32 32 @(30,60,90,120) $false
 $normSkin=Png 'edit-normal-skin.png' 32 32 @(128,128,55,99) $false
 $layout=[JamsOverlayTool.EditLayout]::Detect($art,$normal)
 Check ($layout.Pieces.Count -eq 2) 'Detects separate islands without splitting adjacent pixels'
 Check (!$layout.Changed) 'Detection alone does not move artwork'
 $first=$layout.Pieces[0].Source
 Check ($first.X -lt 3 -and $first.Right -gt 6) 'Includes paired normal detail surrounding color'
 $baseLayer=[JamsOverlayTool.Layer]::new($art,$true,100)
 $baseLayer.NormalPath=$normal
 $plain=Join-Path $dir 'edit-plain.png'
 [JamsOverlayTool.OverlayEngine]::Composite($skin,[JamsOverlayTool.Layer[]]@($baseLayer),$plain)
 $editedLayer=$baseLayer; $editedLayer.Edit=$layout
 $identity=Join-Path $dir 'edit-identity.png'
 [JamsOverlayTool.OverlayEngine]::Composite($skin,[JamsOverlayTool.Layer[]]@($editedLayer),$identity)
 Check ((Get-FileHash $plain).Hash -eq (Get-FileHash $identity).Hash) 'Identity layout is byte-identical to old compositor'
 $moved=$layout.Set(0,10,3,$first.W,$first.H,$true)
 $editedLayer.Edit=$moved
 Check ($layout.Pieces[0].Destination -eq $first) 'Original layout remains immutable'
 $out=Join-Path $dir 'edit-moved.png'
 [JamsOverlayTool.OverlayEngine]::Composite($skin,[JamsOverlayTool.Layer[]]@($editedLayer),$out)
 $newX=10+4-$first.X; $newY=3+4-$first.Y
 $oldPx=Pixel $out 4 4; $newPx=Pixel $out $newX $newY; $otherPx=Pixel $out 20 20
 Check ($oldPx.R -eq 30 -and $oldPx.A -eq 120) 'Moving leaves original bare skin, preserving alpha'
 Check ($newPx.R -eq 240 -and $newPx.G -eq 10 -and $newPx.A -eq 120) 'Moving draws at exact new atlas location'
 Check ($otherPx.G -eq 200) 'Unselected piece stays unchanged'
 $outN=Join-Path $dir 'edit-moved-normal.png'
 [JamsOverlayTool.OverlayEngine]::CompositeNormals($normSkin,[JamsOverlayTool.Layer[]]@($editedLayer),$outN)
 $pOld=Pixel $outN 4 4; $pNew=Pixel $outN $newX $newY
 Check ($pOld.R -eq 128 -and $pOld.B -eq 55 -and $pOld.A -eq 99) 'Normal is removed from old location'
 Check ($pNew.R -eq 176 -and $pNew.G -eq 100 -and $pNew.B -eq 232 -and $pNew.A -eq 99) 'Normal follows color position and preserves skin alpha'
 $editedLayer.BlendNormalBlue=$false
 $outN2=Join-Path $dir 'edit-moved-normal-rg.png'
 [JamsOverlayTool.OverlayEngine]::CompositeNormals($normSkin,[JamsOverlayTool.Layer[]]@($editedLayer),$outN2)
 Check ((Pixel $outN2 $newX $newY).B -eq 55) 'Normal-blue toggle still works on edited pieces'
 $scaled=$layout.Set(0,10,3,2*$first.W,2*$first.H,$true)
 $editedLayer.Edit=$scaled
 $outS=Join-Path $dir 'edit-scaled.png'
 [JamsOverlayTool.OverlayEngine]::Composite($skin,[JamsOverlayTool.Layer[]]@($editedLayer),$outS)
 $scaleX=10+2*(4-$first.X)+1; $scaleY=3+2*(4-$first.Y)+1
 Check ((Pixel $outS $scaleX $scaleY).R -gt 200) 'Upscale samples the original piece non-destructively'
 $editedLayer.Edit=$layout.Set(0,$first.X,$first.Y,$first.W,$first.H,$false)
 $outH=Join-Path $dir 'edit-hidden.png'
 [JamsOverlayTool.OverlayEngine]::Composite($skin,[JamsOverlayTool.Layer[]]@($editedLayer),$outH)
 Check ((Pixel $outH 4 4).R -eq 30 -and (Pixel $outH 20 20).G -eq 200) 'Hidden piece disappears without affecting other pieces'
 Check (!$moved.Reset(0).Changed -and !$scaled.ResetAll().Changed) 'Reset piece and reset all restore original placement'
 $clamped=$layout.Set(0,-100,999,999,0,$true).Pieces[0].Destination
 Check ($clamped.X -eq 0 -and $clamped.Y -eq 31 -and $clamped.W -eq 32 -and $clamped.H -eq 1) 'Transforms remain fully inside atlas boundaries'
 $editedLayer.Edit=$layout.Set(0,20-(4-$first.X),20-(4-$first.Y),$first.W,$first.H,$true)
 $outOverlap=Join-Path $dir 'edit-overlap.png'
 [JamsOverlayTool.OverlayEngine]::Composite($skin,[JamsOverlayTool.Layer[]]@($editedLayer),$outOverlap)
 Check ((Pixel $outOverlap 20 20).R -eq 240) 'Moved piece overlays stationary pieces deterministically'
 $halfMap=Atlas 'edit-half-normal.png' 16 16 {param($im) $im[2,2]=[JamsOverlayTool.Rgba32]::new(176,100,232,255)}
 $halfLayout=[JamsOverlayTool.EditLayout]::Detect($art,$halfMap)
 $r=$halfLayout.Pieces[0].Source
 $halfMove=$halfLayout.Set(0,$r.X+8,$r.Y+8,$r.W,$r.H,$true)
 $srcMap=[JamsOverlayTool.OverlayEngine]::LoadPng($halfMap)
 try{
   $transformed=$halfMove.Apply($srcMap,$true)
   try{Check ($transformed[2,2].A -eq 0 -and $transformed[6,6].A -eq 255) 'Different resolution normal follows normalized atlas displacement'}finally{$transformed.Dispose()}
 }finally{$srcMap.Dispose()}
 Reject {[JamsOverlayTool.EditLayout]::Detect($opaque,$null)} 'transparent' 'Editor rejects opaque inputs'
 $blank=Atlas 'edit-empty.png' 32 32 {param($im)}
 Reject {[JamsOverlayTool.EditLayout]::Detect($blank,$null)} 'no visible' 'Editor rejects empty inputs'
 $bad=[JamsOverlayTool.PngPixels]::new(4,4,[JamsOverlayTool.Rgba32]::new(0,0,0,0))
 try{Reject {$layout.Apply($bad,$false)} 'dimensions changed' 'Rejects changed color atlas dimensions'}finally{$bad.Dispose()}

  $large=Atlas 'edit-large.png' 2048 2048 {param($im)
    # A sparse UV atlas with isolated decals and detached details inside their bounds.
    for($i=0;$i -lt 18;$i++){
      $lx=60+($i%6)*300; $ly=1000+[math]::Floor($i/6)*300
      for($y=$ly;$y -lt $ly+28;$y++){
        for($x=$lx;$x -lt $lx+62;$x++){
          if($x -eq $lx -or $x -eq $lx+61 -or $y -eq $ly -or $y -eq $ly+27){
            $im[[int]$x,[int]$y]=[JamsOverlayTool.Rgba32]::new(0,0,0,255)
          }
        }
      }
      $im[[int]($lx+30),[int]($ly+14)]=[JamsOverlayTool.Rgba32]::new(255,255,255,255)
    }
 }
 $timer=[Diagnostics.Stopwatch]::StartNew()
 $largeLayout=[JamsOverlayTool.EditLayout]::Detect($large,$null)
 $timer.Stop()
 Check ($largeLayout.Pieces.Count -eq 18) '2048 atlas detects isolated decals and groups detached inner details'
 "Synthetic 2048 atlas detection: $($timer.ElapsedMilliseconds) ms."
 $largeOriginal=[JamsOverlayTool.OverlayEngine]::LoadPng($large)
 try{
   $r=$largeLayout.Pieces[0].Source
   $largeEdited=$largeLayout.Set(0,100,100,$r.W,$r.H,$true).Apply($largeOriginal,$false)
   try{
      Check ($largeEdited[60,1000].A -eq 0 -and $largeEdited[(100+60-$r.X),(100+1000-$r.Y)].A -eq 255) 'Large atlas moves black opaque pixels using alpha, not brightness'
      Check ($largeEdited[360,1000].A -eq 255) 'Large atlas leaves independent decals intact'
   }finally{$largeEdited.Dispose()}
 }finally{$largeOriginal.Dispose()}

 "Offline checks passed: $script:tests."
}finally{
 # Remove only this run's dedicated directory after checking the absolute location.
 $full=[IO.Path]::GetFullPath($dir); $expected=[IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\JamsOverlayTest-'
 if($full.StartsWith($expected,[StringComparison]::OrdinalIgnoreCase)){Remove-Item -LiteralPath $full -Recurse -Force}
}
