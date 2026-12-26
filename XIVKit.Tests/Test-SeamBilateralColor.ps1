# Synthetic bilateral diffuse matching; no game, local mods, or user assets.
param([string]$BuildPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.51'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'System.Drawing.Common.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $BuildPath 'JTweaks.dll'))
$script:checks=0
function Check([bool]$ok,[string]$what){if(!$ok){throw "FAILED $what"};$script:checks++;"PASS $what"}
function Reject([scriptblock]$action,[string]$what){try{&$action|Out-Null;$ok=$false}catch{$ok=$true};Check $ok $what}
$token=[Threading.CancellationToken]::None
$points=[JTweaks.Seam.SeamModels+Match[]]::new(12)
for($i=0;$i -lt $points.Length;$i++){
  $ang=$i*2*[Math]::PI/$points.Length;$cos=[Math]::Cos($ang);$sin=[Math]::Sin($ang)
  $pos=[Numerics.Vector3]::new(.05*$cos,1.4,.04*$sin)
  $f=[Numerics.Vector2]::new(.30+.10*$cos,.35+.10*$sin)
  $b=[Numerics.Vector2]::new(.65+.10*$cos,.65+.10*$sin)
  $points[$i]=[JTweaks.Seam.SeamModels+Match]::new($pos,$f,$b,$f,$b)
}
$ring=[JTweaks.Seam.SeamModels+Ring]::new($points,0,$false)
$fp=[JamsOverlayTool.Rgba32]::new(90,100,110,37)
$bp=[JamsOverlayTool.Rgba32]::new(160,160,150,219)
$fo=[JamsOverlayTool.PngPixels]::new(128,128,$fp)
$bo=[JamsOverlayTool.PngPixels]::new(128,128,$bp)
$f=[JamsOverlayTool.PngPixels]::new(128,128,$fp)
$b=[JamsOverlayTool.PngPixels]::new(128,128,$bp)
try {
  # Body red varies across the neck circumference. The two sides should
  # converge on different local midpoints, not a single median offset.
  for($y=0;$y -lt 128;$y++){for($x=0;$x -lt 128;$x++){
    $p=[JamsOverlayTool.Rgba32]::new([byte](100+$x),160,150,219)
    $bo[$x,$y]=$p;$b[$x,$y]=$p
  }}
  $rf=[JTweaks.Seam.SeamBilateralColor]::Apply($f,$bo,$ring,$true,1,.03,$token)
  $rb=[JTweaks.Seam.SeamBilateralColor]::Apply($b,$fo,$ring,$false,1,.03,$token)
  Check ($rf.ChangedPixels -gt 100 -and $rb.ChangedPixels -gt 100 -and $rf.ChangedPixels -lt 128*128/3 -and $rb.ChangedPixels -lt 128*128/3) 'Both sides receive only local RGB edits'
  Check ($rf.EstimatedAfter -lt $rf.DifferenceBefore*.15 -and $rb.EstimatedAfter -lt $rb.DifferenceBefore*.15) 'Both sides converge on their common per-point midpoints'
  function Pixel($texture,[Numerics.Vector2]$uv){return $texture[[int][Math]::Floor($uv.X*$texture.Width),[int][Math]::Floor($uv.Y*$texture.Height)]}
  $rightF=Pixel $f $points[0].Face;$rightB=Pixel $b $points[0].Body
  $leftF=Pixel $f $points[6].Face;$leftB=Pixel $b $points[6].Body
  Check ([Math]::Abs([int]$rightF.R-[int]$rightB.R) -le 6 -and [Math]::Abs([int]$leftF.R-[int]$leftB.R) -le 6) 'Separate left/right seam points meet in colour'
  Check ([int]$rightF.R-[int]$leftF.R -gt 8 -and [int]$rightB.R-[int]$leftB.R -gt 8) 'Individual point colour differences survive instead of one flat median'
  Check ($rightF.A -eq 37 -and $leftF.A -eq 37 -and $rightB.A -eq 219 -and $leftB.A -eq 219) 'Both diffuse alpha payloads preserved'
  Check ($f[2,2] -eq $fo[2,2] -and $b[2,2] -eq $bo[2,2]) 'Far-away pixels untouched'
  Check ($fo[51,44] -eq $fp -and $bo[96,83].R -eq 196) 'Original inputs untouched'
  $noop=[JTweaks.Seam.SeamBilateralColor]::Apply($f,$bo,$ring,$true,0,.03,$token)
  Check ($noop.ChangedPixels -eq 0 -and $noop.DifferenceBefore -eq $noop.EstimatedAfter) 'Zero strength is a no-op'
  Reject {[JTweaks.Seam.SeamBilateralColor]::Apply($f,$bo,$ring,$true,1,.1,$token)} 'Unsupported width rejected'
  # Same target pixel with opposed reference colours: reject conflicting mirrored points.
  $dups=[JTweaks.Seam.SeamModels+Match[]]$points.Clone()
  $dups[6]=[JTweaks.Seam.SeamModels+Match]::new($points[6].Position,$points[0].Face,[Numerics.Vector2]::new(.1,.65),$points[0].FaceSample,[Numerics.Vector2]::new(.1,.65))
  $badRing=[JTweaks.Seam.SeamModels+Ring]::new($dups,0,$false)
  Reject {[JTweaks.Seam.SeamBilateralColor]::Apply($f,$bo,$badRing,$true,1,.03,$token)} 'Conflicting mirrored UVs rejected before edits'
}finally{$fo.Dispose();$bo.Dispose();$f.Dispose();$b.Dispose()}
"Bilateral colour blend: $checks checks passed."