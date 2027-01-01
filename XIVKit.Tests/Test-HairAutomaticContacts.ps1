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
"Automatic contact math: $n checks passed."
