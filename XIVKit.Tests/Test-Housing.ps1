# Run the managed housing/command regression suite without a local SDK.
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $PSHOME 'Microsoft.CodeAnalysis.CSharp.dll'))
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach($f in Get-ChildItem (Join-Path $PSHOME 'ref') -Filter '*.dll'){$refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($f.FullName))}
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
[xml]$project=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'JTweaks.Tests.csproj')
$files=@('Program.cs')+@($project.Project.ItemGroup.Compile | ForEach-Object {$_.Include})
foreach($f in $files){$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText((Join-Path $PSScriptRoot $f))))}
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText('global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic; global using System.Threading; global using System.Threading.Tasks;'))
$c=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('XIVKitHousingTests',$trees,$refs,[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::ConsoleApplication).WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable))
$out=Join-Path $PSScriptRoot '../artifacts/XIVKitHousingTests';[IO.Directory]::CreateDirectory($out)|Out-Null
$dll=Join-Path $out 'XIVKitHousingTests.dll';$stream=[IO.File]::Open($dll,[IO.FileMode]::Create)
try{$r=$c.Emit($stream);$r.Diagnostics|Where-Object Severity -in 'Warning','Error'|ForEach-Object ToString;if(!$r.Success){throw 'Tests failed to compile.'}}finally{$stream.Dispose()}
[IO.File]::WriteAllText((Join-Path $out 'XIVKitHousingTests.runtimeconfig.json'),' {"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}')
& dotnet $dll
if($LASTEXITCODE -ne 0){throw 'Housing regression checks failed.'}
