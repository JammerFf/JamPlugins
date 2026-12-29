# Builds XIVKit using the .NET 10 Roslyn and reference assemblies included with PowerShell 7.6.
# Alternatively: dotnet build -c Release -p:DalamudLibPath="path-to-Dalamud-API-15"
param([string]$DalamudPath=(Join-Path $env:APPDATA 'XIVLauncher\addon\Hooks\15.0.5.0'),[string]$OutPath=(Join-Path $PSScriptRoot '..\artifacts\XIVKit-release-0.1.78'))
$ErrorActionPreference='Stop'
if([Environment]::Version.Major -ne 10){throw 'Use PowerShell with .NET 10 or the dotnet SDK.'}
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll'))
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
$names=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($folder in @((Join-Path $PSHOME 'ref'),$DalamudPath)){
 foreach($f in Get-ChildItem -LiteralPath $folder -Filter '*.dll'){
   try{$name=[Reflection.AssemblyName]::GetAssemblyName($f.FullName).Name}catch{continue}
   if($names.Add($name)){$refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($f.FullName))}
 }
}
foreach($name in @('System.Drawing.Common.dll','System.Private.Windows.GdiPlus.dll','System.Private.Windows.Core.dll')){
 $file=Join-Path $PSHOME $name
 if(!(Test-Path -LiteralPath $file)){throw "Missing Windows drawing reference: $name"}
 $assembly=[Reflection.AssemblyName]::GetAssemblyName($file).Name
 if($names.Add($assembly)){$refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file))}
}
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
$parse=[Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default
foreach($file in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -Recurse | Where-Object FullName -notmatch '[\\/](bin|obj)[\\/]'){
  $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file.FullName),$parse,$file.Name,[Text.Encoding]::UTF8))
}
$manifest=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'JTweaks.json')|ConvertFrom-Json
$v=[Version]$manifest.AssemblyVersion
$ver=$v.ToString(3)
$globalSource='global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic; global using System.Threading; global using System.Threading.Tasks; [assembly:System.Reflection.AssemblyVersion("'+$v.ToString()+'")]'
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($globalSource,$parse,'AssemblyVersion.cs',[Text.Encoding]::UTF8))
$options=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary).WithAllowUnsafe($true).WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithPlatform([Microsoft.CodeAnalysis.Platform]::X64).WithDeterministic($true)
$comp=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('JTweaks',$trees,$refs,$options)
$buffer=[IO.MemoryStream]::new()
try{
 $patchPath=Join-Path $PSScriptRoot 'ThirdParty\LivePosePatch\LivePose-0.11.1.14-filter.dll.gz'
 $provider=[Func[IO.Stream]]({[IO.File]::OpenRead($patchPath)}.GetNewClosure())
 $resources=[Collections.Generic.List[Microsoft.CodeAnalysis.ResourceDescription]]::new()
 $resources.Add([Microsoft.CodeAnalysis.ResourceDescription]::new('XIVKit.Hair.LivePoseFilter.0.11.1.14.gz',$provider,$true))
 $result=$comp.Emit($buffer,$null,$null,$null,$resources,$null,[Threading.CancellationToken]::None)
 $result.Diagnostics | Where-Object {$_.Severity -in 'Warning','Error'} | ForEach-Object ToString
 if(!$result.Success){throw 'Build did not pass.'}
 [IO.Directory]::CreateDirectory($OutPath)|Out-Null
 [IO.File]::WriteAllBytes((Join-Path $OutPath 'JTweaks.dll'),$buffer.ToArray())
 foreach($file in @('JTweaks.json','LICENSE','THIRD-PARTY-NOTICES.md')){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $OutPath}
 $target='.NETCoreApp,Version=v10.0'; $key="JTweaks/$ver"
 $deps=[ordered]@{runtimeTarget=[ordered]@{name=$target;signature=''};compilationOptions=@{};targets=@{$target=@{$key=@{runtime=@{'JTweaks.dll'=@{}}}}};libraries=@{$key=[ordered]@{type='project';serviceable=$false;sha512=''}}}
 [IO.File]::WriteAllText((Join-Path $OutPath 'JTweaks.deps.json'),($deps|ConvertTo-Json -Depth 10))
 Get-ChildItem -LiteralPath $OutPath | Select-Object Name,Length
}finally{$buffer.Dispose()}
