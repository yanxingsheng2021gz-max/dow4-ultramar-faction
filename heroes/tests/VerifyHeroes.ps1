# Verify compiler bindings and ModKit metadata. Never load the game or a mod DLL.
param([string]$Game=$env:DOW4_GAME_DIR)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($Game) -or -not (Test-Path -LiteralPath $Game)) {
  throw "Set `$env:DOW4_GAME_DIR or pass -Game '<path-to-DawnOfWar4\DawnOfWar4>' (the inner folder containing DawnOfWar4.exe and BepInEx)."
}
$heroes=Split-Path -LiteralPath $PSScriptRoot
$root=Split-Path -LiteralPath $heroes
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
$seen=@{}
foreach($dir in "$Game\dotnet","$Game\BepInEx\core","$Game\BepInEx\interop"){
 foreach($file in Get-ChildItem -LiteralPath $dir -Filter '*.dll' -File|Sort-Object Name){
    try{$name=[Reflection.AssemblyName]::GetAssemblyName($file.FullName).Name}catch [BadImageFormatException]{continue}
    if($seen[$name]){continue}
    $seen[$name]=$true
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file.FullName))
 }
}
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
$parse=[Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::CSharp10)
$files=@(Get-ChildItem -LiteralPath $heroes -File -Filter '*.cs')+@(Get-Item "$root\src\Rules.cs","$root\src\Context.cs")
foreach($f in $files){
 $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($f.FullName),$parse,$f.Name,[Text.Encoding]::UTF8))
}
$stubs='using System.Collections.Generic; namespace Ultramar { internal static class V2Kit {internal static bool Loading=>true;internal static bool Ready=>true;} internal static class V2Status {internal static bool Chinese=>false;internal static Rules? Profile=>null;internal static IReadOnlyDictionary<string,string> EnglishTitles=>new Dictionary<string,string>(); internal static IReadOnlyDictionary<string,string> ChineseTitles=>EnglishTitles;} }'
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($stubs,$parse,'HostStub.cs',[Text.Encoding]::UTF8))
$opts=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$opts=$opts.WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithNullableContextOptions([Microsoft.CodeAnalysis.NullableContextOptions]::Enable)
$compiled=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('Ultramar.HeroCheck',$trees,$refs,$opts)
$stream=[IO.MemoryStream]::new()
try{
 $result=$compiled.Emit($stream)
 $issues=@($result.Diagnostics|Where-Object Severity -in 'Warning','Error')
 $issues|ForEach-Object ToString
 if(!$result.Success -or $issues.Count){throw 'Hero compiler preflight failed'}
 "Hero verification: $($files.Count) source files, $($refs.Count) local metadata references, no warnings or errors."
}finally{$stream.Dispose()}
Add-Type -LiteralPath "$Game\BepInEx\core\Mono.Cecil.dll"
$mod=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$Game\BepInEx\plugins\DoW4.ModKit\DoW4.ModKit.dll")
try{
 $contracts=@{
   'Data.Factions'=@{MakeSelectable=3;EnsureHeroes=2}
   'Data.StartingStructures'=@{Preflight=2}
   'Data.EffectTree'=@{AsRealType=1;CloneAs=1}
   'Data.UnitClones'=@{DropStarterTags=2}
   'Visuals.Texts'=@{BindCloneUi=3}
   'Data.ComponentEntry'=@{'.ctor'=5;SnapshotOwners=3;Verify=0;Add=0;Remove=0}
 }
 $count=0
 foreach($pair in $contracts.GetEnumerator()){
    $type=$mod.MainModule.GetType("DoW4.ModKit.$($pair.Key)")
    foreach($name in $pair.Value.Keys){
        $arity=$pair.Value[$name]
        $methods=@($type.Methods|Where-Object {$_.Name -ceq $name -and $_.Parameters.Count -eq $arity -and !$_.HasGenericParameters})
        if($methods.Count -ne 1){throw "Missing/ambiguous ModKit method: $($pair.Key).$name/$arity"}
        $count++
    }
 }
 "Verified $count managed-only ModKit target and helper signatures; no third-party plugin executed."
}finally{$mod.Dispose()}
