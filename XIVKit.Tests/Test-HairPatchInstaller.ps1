$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll'))
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach($f in Get-ChildItem (Join-Path $PSHOME 'ref') -Filter '*.dll'){$refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($f.FullName))}
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
foreach($f in @('HairPatchInstallerTests.cs.txt','../XIVKit/Hair/HairPatchFile.cs','../XIVKit/Hair/HairPatchInstaller.cs')){$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText((Join-Path $PSScriptRoot $f))))}
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText('global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic;'))
$c=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('HairPatchInstallerTests',$trees,$refs,[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::ConsoleApplication).WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable))
$out=Join-Path $PSScriptRoot '../artifacts/HairPatchInstallerTests-compiled';[IO.Directory]::CreateDirectory($out)|Out-Null
$dll=Join-Path $out 'HairPatchInstallerTests.dll';$stream=[IO.File]::Open($dll,[IO.FileMode]::Create)
try{$r=$c.Emit($stream);$r.Diagnostics|Where-Object Severity -in 'Warning','Error'|ForEach-Object ToString;if(!$r.Success){throw 'Tests failed to compile.'}}finally{$stream.Dispose()}
[IO.File]::WriteAllText((Join-Path $out 'HairPatchInstallerTests.runtimeconfig.json'),'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}')
$original=Join-Path $env:APPDATA 'XIVLauncher\installedPlugins\SimpleHeels\0.11.1.14\LivePose.dll'
$backup=Join-Path $env:LOCALAPPDATA 'XIVKit LivePose Test\Original 0.11.1.14\LivePose.dll'
if(!(Test-Path $backup)){$backup=Join-Path $HOME 'AppData\Local\XIVKit LivePose Test\Original 0.11.1.14\LivePose.dll'}
$originalHash='437DC0D8D3F2F524A12345B616F87DBB8D87E8F7858D3CD131C93C6C7AE32293'
if(!(Test-Path $original) -or (Get-FileHash $original).Hash -ne $originalHash){$original=$backup}
if(!(Test-Path $original) -or (Get-FileHash $original).Hash -ne $originalHash){throw 'Exact upstream original fixture unavailable; no installed files modified.'}
$fixtures=Join-Path $out 'fixtures';[IO.Directory]::CreateDirectory($fixtures)|Out-Null
$payload=Join-Path $PSScriptRoot '../XIVKit/ThirdParty/LivePosePatch/LivePose-0.11.1.14-filter.dll.gz'
& dotnet $dll $fixtures $original $payload
if($LASTEXITCODE -ne 0){throw 'Hair bone broadcast tests failed.'}
