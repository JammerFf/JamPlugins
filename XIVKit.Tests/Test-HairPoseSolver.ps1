# Compile the pure managed live hair pose solver with synthetic fixtures to disk.
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll'))
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach($f in Get-ChildItem (Join-Path $PSHOME 'ref') -Filter '*.dll'){$refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($f.FullName))}
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
foreach($f in @('HairPoseTests.cs.txt','../XIVKit/Hair/HairPoseSolver.cs','../XIVKit/Hair/HairPreferences.cs','../XIVKit/Hair/HairMotionFilter.cs','../XIVKit/Hair/HairAutoGate.cs','../XIVKit/Hair/HairCalibrationCapture.cs')){$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText((Join-Path $PSScriptRoot $f))))}
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText('global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic;'))
$c=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('HairPoseTests',$trees,$refs,[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::ConsoleApplication).WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable))
$out=Join-Path $PSScriptRoot '../artifacts/HairPoseTests-compiled';[IO.Directory]::CreateDirectory($out)|Out-Null
$dll=Join-Path $out 'HairPoseTests.dll';$stream=[IO.File]::Open($dll,[IO.FileMode]::Create)
try{$r=$c.Emit($stream);$r.Diagnostics|Where-Object Severity -in 'Warning','Error'|ForEach-Object ToString;if(!$r.Success){throw 'Tests failed to compile.'}}finally{$stream.Dispose()}
[IO.File]::WriteAllText((Join-Path $out 'HairPoseTests.runtimeconfig.json'),' {"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}')
& dotnet $dll
if($LASTEXITCODE -ne 0){throw 'Hair tests failed.'}
