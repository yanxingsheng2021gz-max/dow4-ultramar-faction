param(
  [string]$Game=$env:DOW4_GAME_DIR,
  [ValidateSet('All','Common','Promotions','Economy','Combat')] [string]$Only='All'
)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($Game) -or -not (Test-Path -LiteralPath $Game)) {
  throw "Set `$env:DOW4_GAME_DIR or pass -Game '<path-to-DawnOfWar4\DawnOfWar4>' (the inner folder containing DawnOfWar4.exe and BepInEx)."
}
if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'Build with PowerShell 7.4+ (Roslyn) or use the supplied binaries.' }
$src=Join-Path $PSScriptRoot src
$outdir=Join-Path $PSScriptRoot "bin\$Only"
[void][IO.Directory]::CreateDirectory($outdir)
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
$seen=@{}
$paths=@("$Game\dotnet","$Game\BepInEx\core","$Game\BepInEx\interop")
foreach($path in $paths){
 foreach($file in Get-ChildItem -LiteralPath $path -Filter '*.dll' -File | Sort-Object Name){
   try { $id=[Reflection.AssemblyName]::GetAssemblyName($file.FullName).Name } catch [BadImageFormatException] { continue }
   if($seen[$id]){continue}
   $seen[$id]=$true
   $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file.FullName))
 }
}
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
$parse=[Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::CSharp10)
$inputs=@($src,(Join-Path $PSScriptRoot 'bootstrap'),(Join-Path $PSScriptRoot 'heroes'))
$files=Get-ChildItem -LiteralPath $inputs -Filter '*.cs' -File | Sort-Object Name
$packHash=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'pack\ultramarines.modkit.json') -Algorithm SHA256).Hash
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(('[assembly: System.Reflection.AssemblyMetadata("Ultramar.PackSHA256", "{0}")]' -f $packHash),$parse,'PackHash.g.cs',[Text.Encoding]::UTF8))
foreach($f in $files) {
  if($Only -ne 'All' -and $f.BaseName -notmatch '^(Rules|Context|Common.*|Scope|Shared.*)$' -and !$f.BaseName.StartsWith($Only)){continue}
  $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($f.FullName),$parse,$f.Name,[Text.Encoding]::UTF8))
}
$opts=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$opts=$opts.WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true).WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable)
$asm=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('Ultramar.Overhaul',$trees,$refs,$opts)
$buf=[IO.MemoryStream]::new()
try{
 $result=$asm.Emit($buf)
 $diagnostics=@($result.Diagnostics | Where-Object { $_.Severity -in 'Error','Warning' })
 $diagnostics|ForEach-Object ToString
 if(!$result.Success -or $diagnostics.Count){throw "Build $Only failed or produced warnings"}
 $target=Join-Path $outdir 'Ultramar.Overhaul.dll'
 [IO.File]::WriteAllBytes($target,$buf.ToArray())
 foreach($cfg in 'Ultramar.json'){ if(Test-Path -LiteralPath "$src\$cfg"){Copy-Item -LiteralPath "$src\$cfg" -Destination $outdir -Force} }
 Copy-Item -LiteralPath "$PSScriptRoot\pack\zh-CN.json" -Destination "$outdir\ui.zh.json" -Force
 "Compiled $Only ($($trees.Count) source files, $($refs.Count) metadata references) $($buf.Length) bytes"
}finally{$buf.Dispose()}
