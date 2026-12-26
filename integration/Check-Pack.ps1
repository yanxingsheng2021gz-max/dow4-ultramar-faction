$ErrorActionPreference='Stop'
$base=Split-Path -LiteralPath $PSScriptRoot
$defaults=Get-Content "$base\src\Ultramar.json" -Raw -Encoding utf8|ConvertFrom-Json
$pack=Get-Content "$base\pack\ultramarines.modkit.json" -Raw -Encoding utf8|ConvertFrom-Json
$checks=[Collections.Generic.List[string]]::new()
function Confirm([bool]$ok,[string]$label){if(!$ok){throw "Invalid V2 content: $label"};$checks.Add($label)}
function GroupOf([string]$name){$pack.ops|Where-Object op -ceq $name}
$factions=@(GroupOf addFaction)
Confirm ($pack.schema -eq 2 -and $pack.version -ceq '2.0.5' -and $pack.gameBuilds.Count -eq 1 -and $pack.gameBuilds[0] -ceq '7153.120364') 'schema'
Confirm ($factions.Count -eq 1 -and $factions[0].value -eq 7 -and $factions[0].id -ceq 'ultramarines' -and
    $factions[0].baseFaction -ceq 'SpaceMarine' -and $factions[0].armyPainter -ceq 'ultramarines' -and
    $factions[0].heroes.Count -eq 2 -and ($factions[0].heroes -join ',') -ceq 'unit_um_calgar,unit_um_tigurius') 'faction and heroes'
Confirm (!$defaults.ApplyToVanillaSpaceMarines -and !$defaults.EnableIncome -and $defaults.UltramarinesFactionId -eq 7 -and
    $defaults.Units.Count -eq 15 -and $defaults.Promotions.Count -eq 17 -and $defaults.UiLanguage -eq 'en') 'independent menu / native match'
$required=@('addFaction','structureUpgradeSlots')
Confirm (($pack.requires -join '|') -ceq ($required -join '|')) 'lobby capabilities only'
Confirm (($pack.ops.op -join '|') -ceq 'addFaction|cloneStructure|startingStructureOverride|setText') 'no tactical declarations'
$hq=$pack.ops[1]
$opening=$pack.ops[2]
foreach($o in @($hq,$opening)){
    Confirm ($o.faction -ceq 'ultramarines' -and $o.structure -ceq 'bdg_um_hq_s1' -and $o.template -ceq 'bdg_spm_hq_s1') 'menu HQ identity'
}
Confirm ($hq.inheritUpgradeSlots -eq $false) 'no lobby upgrades'
Confirm ($factions[0].icon -ceq 'ultramarines-icon.png') 'private emblem'
$img=[IO.File]::ReadAllBytes("$base\pack\ultramarines-icon.png")
Confirm ([BitConverter]::ToString($img,0,8) -eq '89-50-4E-47-0D-0A-1A-0A' -and
    [BitConverter]::ToString($img,16,10) -eq '00-00-02-00-00-00-02-00-08-06') '512px RGBA PNG'
$zh=Get-Content "$base\pack\zh-CN.json" -Raw|ConvertFrom-Json -AsHashtable
$en=$pack.ops[3].texts
foreach($id in @('bdg_um_hq_s1','unit_um_calgar','unit_um_tigurius')){
    foreach($field in 'name','role','description'){
        $k=$id+'_'+$field
        Confirm ($zh.ContainsKey($k) -and $zh[$k].Length -gt 1 -and $en.$k.Length -gt 1) "both languages $k"
    }
}
Confirm ($zh.Count -eq 9 -and @($en.PSObject.Properties).Count -eq 9) 'lobby text only'
$ids=@{}
foreach($u in $defaults.Units){
    Confirm ($u.Id -cmatch '^unit_spm_' -and !$ids.ContainsKey($u.Id)) "stock $($u.Id)"
    $ids.Add($u.Id,$u)
    foreach($alias in $u.Aliases){
        Confirm ($alias -cmatch '^unit_spm_' -and !$ids.ContainsKey($alias)) "stock variant $alias"
        $ids.Add($alias,$u)
    }
}
foreach($id in 'unit_spm_termcptuniq_default','unit_spm_chflibruniq_default','unit_spm_outrider_standard_default',
   'unit_spm_repulsorexec_plasmainci_default','unit_spm_repulsorexec_lasdestroyer','unit_spm_asintjumppack_jump'){
    Confirm ($ids.ContainsKey($id)) "native participant $id"
}
foreach($id in 'unit_spm_phoboscptuniq_default','unit_spm_chaplainuniq_default'){
    Confirm (!$ids.ContainsKey($id)) "stock-only hero $id"
}
$offers=@{}
foreach($p in $defaults.Promotions){
    Confirm ($ids.ContainsKey($p.Unit) -and $p.Id -cmatch '^upg_um_' -and !$offers.ContainsKey($p.Id)) "owned offer $($p.Id)"
    Confirm ($p.Gate -in 'BarracksII','SanctumII','ArmouryII') "native building gate $($p.Gate)"
    Confirm ($p.Req -gt 0 -and $p.Power -gt 0 -and $p.Hp -gt $ids[$p.Unit].Hp) "paid $($p.Id)"
    if($p.Requires){Confirm ($offers[$p.Requires].Unit -eq $p.Unit -and $offers[$p.Requires].Hp -lt $p.Hp) "second tier $($p.Id)"}
    $offers.Add($p.Id,$p)
}
Confirm ($offers['upg_um_outrider'].Unit -ceq 'unit_spm_outrider_standard_default') 'stock Outrider promoted without clone'
Confirm (@($defaults.Promotions|Where-Object Requires).Count -eq 4) 'second stages'
$palette=Get-ChildItem "$base\palettes" -Recurse -Filter 'chapter.json' -File
Confirm (@($palette).Count -eq 14) '14 local honour schemes'
"PASS $($checks.Count) skirmish contracts: 2 menu cards, 15 native profiles, 17 paid promotions, 4 second tiers, 0 research/production clone ops."
