param(
 [string]$Game=$env:DOW4_GAME_DIR,
 [string]$File=(Join-Path $PSScriptRoot 'bin\All\Ultramar.Overhaul.dll')
)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($Game) -or -not (Test-Path -LiteralPath $Game)) {
  throw "Set `$env:DOW4_GAME_DIR or pass -Game '<path-to-DawnOfWar4\DawnOfWar4>' (the inner folder containing DawnOfWar4.exe and BepInEx)."
}
$interop=Join-Path $Game 'BepInEx\interop'
function Read-PE([string]$Path,[scriptblock]$Inspect) {
 $stream=[IO.File]::OpenRead($Path)
 $pe=[Reflection.PortableExecutable.PEReader]::new($stream)
 try{
   $rd=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
   & $Inspect $rd
 }finally{$pe.Dispose();$stream.Dispose()}
}
if((Get-FileHash -LiteralPath (Join-Path $Game 'GameAssembly.dll')).Hash -ne '0D9BB04EAFC04D13FD4D30C9CCD1EA6B1A33DAD3E3CDCAE10D43EB1BAA45E900'){throw 'Wrong build'}
$files=@("$Game\dotnet","$Game\BepInEx\core",$interop)
Read-PE $File {
 param($r)
 $name=$r.GetString($r.GetAssemblyDefinition().Name)
 if($name -ne 'Ultramar.Overhaul' -or $r.GetAssemblyDefinition().Version.ToString() -ne '2.0.5.1'){throw "Unexpected plugin $name"}
 $seen=@{}
 $types=foreach($h in $r.TypeDefinitions){
   $t=$r.GetTypeDefinition($h)
   $type=$r.GetString($t.Name)
   if($type -eq 'Plugin'){
     foreach($attr in $t.GetCustomAttributes()){
       $item=$r.GetCustomAttribute($attr)
       $payload=[Text.Encoding]::UTF8.GetString($r.GetBlobBytes($item.Value))
       if($payload.Contains('com.ultramar.fivehundredworlds') -and $payload.Contains('2.0.5')){$seen['id']=$true}
       if($payload.Contains('DawnOfWar4.exe')){$seen['exe']=$true}
     }
   }
   $type
 }
 foreach($type in @('Plugin','Host','UltramarViews','Rules','V2Status','V2Kit','V2Pack','V2Heroes','V2Titles','V2AiSlots','V2HeroSkills','SkirmishChapter','ChapterProduction','ChapterPortraits','GuardArtwork','MacraggeGuard','TerminatorKit','PrivateReserve','Promotions','Reinforcements','HonoursPaint','Scope','RankPanel','RankNames','Hud','Binding','SquadReadback','PromotionWeapons','PromotionPlasma','ArmourHonours','Pierce','PromotionHealth','Ledger')){
   if($types -notcontains $type){throw "Missing class: $type"}
 }
 if(!$seen['id'] -or !$seen['exe']){throw 'Missing BepInPlugin or BepInProcess'}
 foreach($forbidden in 'MeshTrim','NativeHelmetExtractor','CommanderHelmetMesh','Economy','Combat','ProductionProbe','V2Conversions'){
   if($forbidden -in $types){throw "Unexpected experimental visual pipeline: $forbidden"}
 }
 $rulesFile=Join-Path (Split-Path -Parent $File) 'Ultramar.json'
 $profile=Get-Content -LiteralPath $rulesFile -Raw -Encoding UTF8|ConvertFrom-Json
 if($profile.Version -ne '2.0.5' -or $profile.Build -ne '27447005' -or
    $profile.Promotions.Count -ne 17 -or $profile.Gear.Count -ne 13 -or $profile.Skills.Count -ne 13 -or $profile.Units.Count -ne 15 -or
    $profile.ApplyToVanillaSpaceMarines -ne $false -or $profile.UltramarinesFactionId -ne 7){throw 'Plugin and rules do not form a 2.0.5 pair.'}
 foreach($ref in $r.TypeReferences){
   $t=$r.GetTypeReference($ref)
   $full=$r.GetString($t.Namespace)+'.'+$r.GetString($t.Name)
   if($full -in 'UnityEngine.InputSystem.Keyboard','UnityEngine.Input','UnityEngine.KeyCode'){
     throw "Unexpected keyboard binding in mouse-only release: $full"
   }
 }
 "Mouse-only release: no legacy input, KeyCode or Keyboard references."
 foreach($h in $r.AssemblyReferences){
   $a=$r.GetAssemblyReference($h)
   $n=$r.GetString($a.Name)
   $versions=foreach($f in $files){
     $p=Join-Path $f "$n.dll"
     if(Test-Path -LiteralPath $p){[Reflection.AssemblyName]::GetAssemblyName($p).Version.ToString()}
   }
   if($versions -notcontains $a.Version.ToString()){throw "Missing assembly or version mismatch: $n $($a.Version)"}
 }
 "Release metadata: plugin attributes, domain types and $($r.AssemblyReferences.Count) dependency versions verified; binary not executed."
}
# Parameter names come from generated interop wrappers. An overload changing only its
# meaning must be caught even if the number of arguments happens to remain the same.
$signatures=@{
 'KingArt.GameLib.Public.dll'=@{
   'Game.StartLocal/8'='3:battleSetup,5:isSavegame'
   'Game.SetupBattle/9'='1:scenarioConfig,4:battleSetup,5:isMultiplayerGame,6:isSavegame'
   'Game.StartReplay/7'='3:battleSetup'
   'Game.StartClient/5'=''
   'Game.StartClient/8'=''
   'Game.UnloadBattle/0'=''
   'Game.DisposeBattle/0'=''
 }
 'KingArt.BattleLib.Public.dll'=@{
   'StratagemSystem.Plan/0'=''
   'StratagemSystem.RegisterStratagem/3'='0:identifier,1:battleSlotId,2:status'
   'SpawnUnitActionConfigSimulationData.SpawnUnit/5'='0:newEntityId,1:battleSlotId,2:position,3:direction,4:sourceEntityId'
   'UnitSystem.HandleUnitSpawned/1'='0:msg'
   'Battle.LinkPuppetSystem/1'=''
   'Battle.LinkBattlePlanSystem/5'=''
   'Battle.FinalizeGameStart/1'='0:isLoadedGame'
   'Battle.Dispose/0'=''
   'CombatSystem.CreateAreaOfEffect/18'='0:ownerEntityId,1:identifier,2:position,3:direction,4:battleSlotId,5:directHitEntityId,6:radius,7:coneAngle,8:impactDamage,9:blastDamage,10:armorPenetration,11:invulnerabilitySavePenetration,12:damageTargets,13:useFallbackVfx,14:sourceAbilityIdentifier,15:sourceWeaponIdentifier,16:shieldable,17:directShieldHit'
   'UpgradeSystem.StartUpgrade/6'='0:battleSlotId,1:entityId,2:upgradeOptionId,3:upgradeSlotId,4:startUpgradeType,5:paidResources'
   'EntityUpgradeSlot.InstallUpgrade/5'='0:battleSlotId,1:entityId,2:option,3:skipUpgradeActions,4:wasPreInstalled'
   'CombatAreaOfEffect.SetInfo/20'='0:id,1:ownerEntityId,2:identifier,5:battleSlotId,6:directHitEntityId,9:impactDamage,10:blastDamage,11:armorPenetration,16:sourceAbilityIdentifier,17:sourceWeaponIdentifier,19:directShieldHit'
   'CombatAreaOfEffect.Release/0'=''
   'CombatSystem.NotifyAreaEffectDamageDealt/5'='0:areaEffect,1:damageModel,2:incomingDamage,3:appliedDamage,4:invulnerabilitySaveActivated'
   'CombatSystem.ApplyAreaEffectDamage/6'='0:damageModel,1:areaEffect,2:armorPenetration,4:membersInAreaByDamageModel,5:position'
   'CombatSystem.DoesMemberHaveActiveWeapon/2'='0:memberId,1:weaponModelId'
   'Battle.RequestStartUpgrade/4'='0:entityId,1:battleSlotId,2:upgradeOptionId,3:upgradeSlotId'
   'HasVeterancyLevelConditionSimulationData.Validate/2'='0:battleSlotId,1:entityId'
   'HasVeterancyLevelConditionSimulationData.set_Level/1'=''
   'HasVeterancyLevelConditionSimulationData.set_CheckExactLevel/1'=''
   'HasVeterancyLevelConditionState.Validate/2'='0:battleSlotId,1:entityId'
   'UpgradeSystem.InitializeUpgradeSlots/4'='0:entityId,1:unitIdentifier,2:battleSlotId,3:upgradeSlotsSimData'
   'UpgradeSystem.HandleEntitySpawned/1'='0:msg'
   'UpgradeSystem.PrepareTickSync/0'=''
   'UpgradeSystem.Prepare/0'=''
   'IncreaseStatActionConfigSimulationData.Execute/2'='0:battleSlotId,1:entityId'
   'EntityUpgrades.FinishUpgrade/3'='0:upgradeSlotId,1:upgradeOption,2:startUpgradeType'
   'UpgradeSystem.CancelUpgrade/2'='0:upgradeProgressModelId,1:refundPercentage'
   'UpgradeSystem.GetUpgradeProgressModel/1'='0:progressModelId'
   'EntityUpgradeSlot.StartUpgrade/2'='0:option,1:startUpgradeType'
   'UpgradeSystem.SetUpgradeOptionStatus/4'='0:battleSlotId,1:upgradeIdentifier,2:newStatus,3:upgradeOptionLockedReason'
   'UpgradeSystem.RegisterUpgradeOptionModel/4'='0:battleSlotId,1:upgradeIdentifier,2:status,3:upgradeOption'
   'UpgradeProgressModel.Setup/9'='2:upgradingEntityId,3:upgradeIdentifier,4:upgradeSlotId,8:paidResources'
   'EntityUpgrades.RegisterUpgradeOptionOnSlot/4'='0:upgradeSlot,1:upgradeOptionSimData,2:upgradeOptionId,3:ignoreConditions'
   'UpgradeSystemActor.HandleUpgradeStartedMessage/1'='0:msg'
   'UpgradeSystemActor.HandleUpgradeFinishedMessage/1'='0:msg'
   'HasStructureConditionState.Validate/2'='0:battleSlotId,1:entityId'
   'HasStructureConditionSimulationData.Validate/2'='0:battleSlotId,1:entityId'
   'ProductionSystem.RegisterProducer/4'='0:entityId,1:identifier,2:battleSlotId,3:unitBuildOptionData'
   'ProductionOptionModel.Setup/12'='0:productionProviderId,1:conditionsModelId,2:identifier,3:buildTime,4:buildCost,5:populationCost,9:spawnsBuildingInsteadOfUnit,10:status,11:lockedReason'
   'DeployableReservistActor.get_BattleSlotId/0'=''
   'DeployableReservistActor.get_UnitIdentifier/0'=''
 }
 'Dow4.Entities.dll'=@{
   'VisionService.IsPositionKnown/1'='0:position'
 }
 'KingArt.Ui.Public.dll'=@{
   'ImageBinding.AssignSprite/1'='0:sprite'
   'ImageBinding.DeInitialize/0'=''
 }
 'Assembly-CSharp.dll'=@{
   'UnitCardViewModel.Update/1'='0:updateInfo'
   'UnitCardViewModel.Cleanup/0'=''
   'ConstructionItemViewModel.OnHovered/1'='0:value'
   'ConstructionItemViewModel.UpdateToolTip/1'='0:forceRebuild'
   'StratagemSkillViewModel.Update/1'='0:updateInfo'
   'StratagemSkillViewModel.UpdateTooltip/0'=''
   'StratagemSkillViewModel.OnHovered/1'='0:value'
   'StratagemSkillViewModel.Cleanup/0'=''
   'SelectedEntityContextMenuViewModel.UpdateInfo/1'='0:updateInfo'
   'PlayerSlotViewModel.RefreshFactionHeroes/1'='0:ignoreFactionChanged'
   'PlayerSlotViewModel.AssignGameSetupSlot/1'='0:slot'
   'PlayerSlotViewModel.OtherSlotPropertiesChanged/0'=''
   'PlayerSlotViewModel.RefreshSlotProperties/0'=''
   'DeployReserveInputMode.UpdateIsPositionValid/0'=''
   'DeployReserveInputMode.get_DeployableReservistActor/0'=''
   'LoadingManager.StartSinglePlayerScenarioInternal/2'=''
   'StartBattleTask.StartBattle/0'=''
   'AidAbilitySubSystem.UpdateAidCost/1'='0:abilityState'
   'AidAbilitySubSystem.TryPayForReinforceStack/4'='0:abilityState,3:paidCostsResult'
   'ModelInstance.RefreshID/3'='0:entityId,2:identifier'
   'ModelInstance.OnReturnInstance/0'=''
   'UpgradeSlotSection.SetUpgrades/4'='0:upgradeList,1:setInputAction,2:upgradeOptionOpen,3:orderSlotStartValue'
   'UpgradeSlotSection.SetSlot/9'='0:entityId,1:entityUpgradesActor,4:upgradeSlotActor,8:slotsLeft'
   'UpgradeItemViewModel.UpdateToolTip/1'='0:unavailableReasonChanged'
   'UpgradeModuleViewModel.Update/1'='0:updateInfo'
   'InfoCardViewModel.RefreshSelection/0'=''
   'InfoCardViewModel.Update/1'='0:updateInfo'
   'InfoCardViewModel.Reset/0'=''
   'InfoCardViewModel.Cleanup/0'=''
   'InfoCardViewModel.set_EntityName/1'=''
   'InfoCardViewModel.get_EntityName/0'=''
   'ProjectileSystem.CreateProjectile/13'='0:entityId,1:type,2:identifier,3:battleSlotId,4:parentEntityId,5:weaponId,6:weaponBarrel,7:startPosition,8:targetPosition,9:targetId,10:isMiss,11:sourceAbilityIdentifier,12:sourceWeaponIdentifier'
   'Projectile.ProcessNormalImpact/0'=''
   'Projectile.Destroy/0'=''
 }
 'KingArt.localization.Internal.dll'=@{
   'LocalizationTextManager.LocalizeString/3'='0:key'
   'LocalizationTextManager.HasKey/2'='0:key'
 }
}
foreach($dll in $signatures.Keys){
 $want=$signatures[$dll]
 Read-PE (Join-Path $interop $dll) {
   param($r)
   $hits=@{}
   foreach($th in $r.TypeDefinitions){
     $t=$r.GetTypeDefinition($th)
     $n=$r.GetString($t.Name)
     if(!($want.Keys -like "$n.*")){continue}
     foreach($mh in $t.GetMethods()){
       $m=$r.GetMethodDefinition($mh)
       # Generated IL2CPP setters can omit the optional Param table entirely.
       # Count arguments from the method signature, never from parameter names.
       $reader=$r.GetBlobReader($m.Signature)
       $header=$reader.ReadSignatureHeader()
       if($header.IsGeneric){$null=$reader.ReadCompressedInteger()}
       $argc=$reader.ReadCompressedInteger()
       $key="$n.$($r.GetString($m.Name))/$argc"
       if(!$want.ContainsKey($key)){continue}
       if($t.GetGenericParameters().Count -or $m.GetGenericParameters().Count){throw "Open generic is not a patch target: $key"}
       if($hits.ContainsKey($key)){throw "Duplicate hook target $key"}
       $hits[$key]=$true
       $params=@($m.GetParameters()|ForEach-Object {$r.GetString($r.GetParameter($_).Name)})
       if($want[$key]){
        foreach($entry in $want[$key].Split(',')){
          $i,$expected=$entry.Split(':')
          if($params[[int]$i] -cne $expected){throw "Unexpected $key parameter $entry"}
        }
       }
     }
   }
   foreach($key in $want.Keys){if(!$hits[$key]){throw "No match for $key"}}
   "$dll : $($hits.Count) hook targets verified"
 }
}
& "$PSScriptRoot\notes\check-unity-interop.ps1" -Game $Game -File $File
