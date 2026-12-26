# Validate the adapter contracts without executing the game, a mod, or any download.
param(
    [string]$Game=$env:DOW4_GAME_DIR,
    [string]$Binary,
    [string]$Pack
)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($Game) -or -not (Test-Path -LiteralPath $Game)) {
  throw "Set `$env:DOW4_GAME_DIR or pass -Game '<path-to-DawnOfWar4\DawnOfWar4>' (the inner folder containing DawnOfWar4.exe and BepInEx)."
}
$base=Split-Path -LiteralPath $PSScriptRoot
$project=Split-Path -LiteralPath $base
$kit="$Game\BepInEx\plugins\DoW4.ModKit\DoW4.ModKit.dll"
if((Get-FileHash -LiteralPath $kit).Hash -ne '77F7D7B90C1A842F05EF7135263FD644FD6E7DDAED740B61EE0B114F2FFDA4DC'){throw 'Unknown ModKit file'}
if((Get-FileHash -LiteralPath "$Game\GameAssembly.dll").Hash -ne '0D9BB04EAFC04D13FD4D30C9CCD1EA6B1A33DAD3E3CDCAE10D43EB1BAA45E900'){throw 'Unknown build'}
$version=Get-Content -LiteralPath (Join-Path (Split-Path -LiteralPath $Game) 'version.txt') -TotalCount 2
if($version[0].Trim() -ne '7153.120364.2026-12-16T15-52-51' -or $version[1].Trim() -ne '2026_12_delivery_patch2'){throw 'Unknown game delivery'}
if(!('Mono.Cecil.AssemblyDefinition' -as [type])){Add-Type -LiteralPath "$Game\BepInEx\core\Mono.Cecil.dll"}
$asm=[Mono.Cecil.AssemblyDefinition]::ReadAssembly($kit)
$checks=0
try{
    if($asm.MainModule.Mvid.ToString() -ne 'f0edf2f0-e23d-4b5c-b683-352094d8873d'){throw 'Unreviewed MVID'}
    $types=@{}
    foreach($type in $asm.MainModule.GetTypes()){$types[$type.FullName]=$type}
    function Method([string]$name,[string]$fn,[int]$arity){
        $methods=@($types["DoW4.ModKit.$name"].Methods|Where-Object {$_.Name -ceq $fn -and $_.Parameters.Count -eq $arity})
        if($methods.Count -ne 1 -or !$methods[0].HasBody){throw "Invalid $name.$fn"}
        $script:checks++
        return $methods[0]
    }
    function Calls($method,[string]$decl,[string]$fn){
        return @($method.Body.Instructions|Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and
            $_.Operand.DeclaringType.FullName -ceq $decl -and $_.Operand.Name -ceq $fn }).Count
    }
    $plugin=Method 'Plugin' Load 0
    $all=Method 'Packs.PackLoader' LoadAll 0
    $read=Method 'Packs.PackLoader' Load 1
    if((Calls $plugin 'DoW4.ModKit.Packs.PackLoader' LoadAll) -ne 1 -or
       (Calls $all 'DoW4.ModKit.Packs.PackLoader' Load) -ne 1 -or
       (Calls $read 'System.IO.File' ReadAllText) -ne 1){throw 'Loader ordering changed'}
    $sites=@(
        (Method 'Packs.PackLoader' ResolveAddedFaction 3)
        (Method 'Packs.PackLoader' ValidateDeclarations 2)
        ($types['DoW4.ModKit.Packs.PackLoader'].NestedTypes.Methods|Where-Object {$_.Name.StartsWith('<ValidateTech>g__Require|')})
    )
    if($sites.Count -ne 3){throw 'Validation functions changed'}
    foreach($m in $sites){
        if((Calls $m 'DoW4.ModKit.Diagnostics.GameBuild' 'get_IsCurrentAudited') -ne 1){throw "Wrong managed callsite: $($m.FullName)"}
    }
    foreach($member in @(
        'Data.StructureClones:IsOwnedDeclaration:2','Core.FactionPainter:ResolveSprite:3',
        'Data.StartingStructures:TryGetHq:3','Core.IndependentFaction:TryGet:2','Core.FactionHooks:get_Enabled:0',
        'Core.FactionPainter:PickerIcon:1','Gate.SkirmishSetupGate:OnBattleSetup:2',
        'Gate.SkirmishSetupGate:IsLocalHumanConfig:3','Data.Factions:AugmentPicker:2',
        'Data.Factions:EnsureHeroes:2','Data.Factions:MakeSelectable:3',
        'Gate.SkirmishSetupGate:ContainsBattleFaction:1','Gate.SkirmishSetupGate:get_OwnsOfflineReplay:0',
        'Gate.SinglePlayerGate:IsLocalAtBattleCreation:1','Data.ComponentEntry:Verify:0','Data.ComponentEntry:Remove:0'
    )){
        $type,$fn,$arity=$member.Split(':')
        $null=Method $type $fn ([int]$arity)
    }
    foreach($info in 'Plugin:Logger','Diagnostics.GameBuild:Current','Gate.SkirmishSetupGate:_armedSetup','Gate.SkirmishSetupGate:_service','Core.FactionDefinition:Id','Core.FactionDefinition:Base'){
        $name,$field=$info.Split(':')
        if($field -cnotin $types["DoW4.ModKit.$name"].Fields.Name){throw "Missing: $info"}
        $checks++
    }
    "PASS $checks metadata targets, 3 scoped parser callsites, lobby PNG dispatch and loader ordering. No plugin execution."
}finally{$asm.Dispose()}
if($Binary){
    if(!$Pack){$Pack=Join-Path $project 'pack\ultramarines.modkit.json'}
    $hash=(Get-FileHash -LiteralPath $Pack).Hash
    $release=[Mono.Cecil.AssemblyDefinition]::ReadAssembly((Resolve-Path -LiteralPath $Binary).Path)
    try{
        $metadata=@($release.CustomAttributes|Where-Object {
            $_.AttributeType.FullName -eq 'System.Reflection.AssemblyMetadataAttribute' -and
            $_.ConstructorArguments[0].Value -ceq 'Ultramar.PackSHA256'
        })
        if($metadata.Count -ne 1 -or $metadata[0].ConstructorArguments[1].Value -cne $hash){throw 'Missing or mismatched pack digest'}
        if(!$release.MainModule.GetType('Ultramar.V2Kit')){throw 'Missing bootstrap'}
        if($release.MainModule.GetType('Ultramar.V2Kit').Methods.Name -contains 'AdaptAuthoring'){throw 'Must not patch the building component allowlist'}
        if($release.MainModule.GetType('Ultramar.V2Conversions')){throw 'Native conversion actions must not be patched'}
        # Inspect the compiled callback too. A suite that invokes the guard
        # directly cannot detect a second registration in the host.
        $installs=@{}
        foreach($type in $release.MainModule.GetTypes()){
            foreach($method in $type.Methods){
                if(!$method.HasBody){continue}
                foreach($op in $method.Body.Instructions){
                    if($op.OpCode.Name -cne 'call' -or $op.Operand.Name -cne 'Install'){continue}
                    $owner=$op.Operand.DeclaringType.FullName
                    if($owner -cin 'Ultramar.V2AiSlots','Ultramar.V2Heroes'){$installs[$owner]++}
                }
            }
        }
        foreach($owner in 'Ultramar.V2AiSlots','Ultramar.V2Heroes'){
            if($installs[$owner] -ne 1){throw "Expected one $owner registration, got $($installs[$owner])"}
        }
        'PASS single AI slot guard and single hero registration in compiled plugin.'
        if($release.MainModule.AssemblyReferences.Name -contains 'DoW4.ModKit'){throw 'Must not cause ModKit to initialize before the adapter'}
        'PASS release roster pin and absence of direct ModKit assembly reference.'
    }finally{$release.Dispose()}
}
