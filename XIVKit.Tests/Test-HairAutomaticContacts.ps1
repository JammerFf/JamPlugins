param([Parameter(Mandatory=$true)][string]$AssemblyPath)
$ErrorActionPreference='Stop'
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$t=$a.GetType('JTweaks.Hair.NativeHairLiftFitter',$true)
$project=$t.GetMethod('ACProject',$flags)
function Check($yes,$name){if(!$yes){throw "FAILED $name"};$script:n++}
$n=0
$origin=[Numerics.Vector3]::Zero;$u=[Numerics.Vector3]::UnitX;$v=[Numerics.Vector3]::UnitY
[object[]]$args=@($origin,[single]1,$v,$u,[single]0.5,$true)
$p=$project.Invoke($null,$args)
Check ($args[5] -eq $true) 'feasible halfspace'
Check ([Math]::Abs($p.Length()-1) -lt .00001) 'fixed-length sphere'
Check ([Math]::Abs([Numerics.Vector3]::Dot($p,$u)-.5) -lt .00001) 'plane boundary'
[object[]]$args=@($origin,[single]1,$u,$u,[single]0.5,$true)
$p=$project.Invoke($null,$args)
Check ($p -eq $u) 'nonintersecting point unchanged'
[object[]]$args=@($origin,[single]1,$v,$u,[single]1.2,$true)
$p=$project.Invoke($null,$args)
Check ($args[5] -eq $false) 'unreachable plane rejects'
[object[]]$args=@($origin,[single]1,(-$u),$u,[single]0.1,$true)
$p=$project.Invoke($null,$args)
Check ([Math]::Abs($p.Length()-1) -lt .00001 -and [Math]::Abs([Numerics.Vector3]::Dot($p,$u)-.1) -lt .00001) 'antiparallel projection finite'
$dirs=$t.GetMethod('ACDirections',$flags)
$x=$dirs.Invoke($null,[object[]]@(72));$y=$dirs.Invoke($null,[object[]]@(72))
Check ($x.Length -eq 72 -and @($x|Where-Object {[Math]::Abs($_.Length()-1) -gt .00001}).Count -eq 0) 'bounded unit direction sweep'
Check (($x|ConvertTo-Json -Compress) -eq ($y|ConvertTo-Json -Compress)) 'deterministic direction sweep'
$weight=$t.GetMethod('ACPosteriorWeight',$flags)
$bias=$t.GetMethod('ACClearanceBias',$flags)
Check ($weight.Invoke($null,[object[]]@('Sitting / head movement')) -gt $weight.Invoke($null,[object[]]@('Standing neutral'))) 'posterior clearance prioritizes seated lookup'
Check ($weight.Invoke($null,[object[]]@('Standing look up')) -eq $weight.Invoke($null,[object[]]@('Sitting / head movement'))) 'upright and seated lookup receive higher priority'
Check ($bias.Invoke($null,[object[]]@([single]0.074,[single]0)) -eq 0) 'no extra clearance target at zero lift'
Check ([Math]::Abs($bias.Invoke($null,[object[]]@([single]0.074,[single]0.1))-.01628) -lt .00001) 'extra clearance target derives from source settings'
Check ([Math]::Abs($bias.Invoke($null,[object[]]@([single]0.074,[single]0.01))-.002) -lt .00001) 'small live lift bounds extra clearance'
Check ($bias.Invoke($null,[object[]]@([single]-0.074,[single]0.1)) -eq 0) 'negative clearance cannot reverse bias'
$bands=$t.GetMethod('AdaptiveSmallSeatBands',$flags)
$range=$bands.Invoke($null,[object[]]@([single]0.01,[single]0.02))
Check ($range.Item1 -gt .01 -and $range.Item1 -lt $range.Item2 -and $range.Item2 -lt .02 -and $range.Item3) 'low lift uses relative seated bands'
$range=$bands.Invoke($null,[object[]]@([single]0.02,[single]0.02))
Check ($range.Item1 -lt 0 -and $range.Item2 -lt .02 -and $range.Item3) 'saturated seated lift has no invented resting evidence'
$range=$bands.Invoke($null,[object[]]@([single]0,[single]0))
Check ($range.Item1 -gt 0 -and $range.Item2 -gt $range.Item1) 'zero seated lift has no invented active evidence'
Check ($null -eq $bands.Invoke($null,[object[]]@([single]0,[single]0.2))) 'ordinary range retains legacy bands'
$scale=$t.GetMethod('AdaptiveTemplateScale',$flags)
Check ([Math]::Abs($scale.Invoke($null,[object[]]@([single]0.02,[single]1))-.042) -lt .00001) 'short target uses bounded guide reach instead of increasing target'
Check ([Math]::Abs($scale.Invoke($null,[object[]]@([single]0.04,[single]1))-.042) -lt .00001) 'template guide respects lower geometric reach boundary'
Check ([Math]::Abs($scale.Invoke($null,[object[]]@([single]0.2,[single]1.025))-.205) -lt .00001) 'ordinary guide scale unchanged'
Check ([Math]::Abs($scale.Invoke($null,[object[]]@([single]0.45,[single]1))-.295) -lt .00001) 'high requested target seed stays within geometry bounds'
"Automatic contact math: $n checks passed."
