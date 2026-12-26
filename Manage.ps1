# Verifies, deploys or disables just this build. No game launch, deletion or Steam updates.
param(
 [ValidateSet('Check','Install','Rollback')][string]$Action='Check',
 [string]$Game='',
 [switch]$NoColors
)
$ErrorActionPreference='Stop'
function Find-DoW4Install {
 $candidates = New-Object System.Collections.Generic.List[string]
 $steamRoots = @()
 foreach($reg in @('HKCU:\Software\Valve\Steam','HKLM:\SOFTWARE\WOW6432Node\Valve\Steam','HKLM:\SOFTWARE\Valve\Steam')){
  try {
   $p = (Get-ItemProperty -LiteralPath $reg -ErrorAction SilentlyContinue)
   if($p.SteamPath){ $steamRoots += ($p.SteamPath -replace '/','\') }
   if($p.InstallPath){ $steamRoots += ($p.InstallPath -replace '/','\') }
  } catch {}
 }
 foreach($sr in ($steamRoots | Select-Object -Unique)){
  $candidates.Add((Join-Path $sr 'steamapps\common\DawnOfWar4\DawnOfWar4'))
  $vdf = Join-Path $sr 'steamapps\libraryfolders.vdf'
  if(Test-Path -LiteralPath $vdf -PathType Leaf){
   foreach($m in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')){
    $lib = $m.Groups[1].Value -replace '\\\\','\'
    $candidates.Add((Join-Path $lib 'steamapps\common\DawnOfWar4\DawnOfWar4'))
   }
  }
 }
 foreach($drv in @('C','D','E','F','G')){
  $candidates.Add("${drv}:\Program Files (x86)\Steam\steamapps\common\DawnOfWar4\DawnOfWar4")
  $candidates.Add("${drv}:\SteamLibrary\steamapps\common\DawnOfWar4\DawnOfWar4")
  $candidates.Add("${drv}:\Steam\steamapps\common\DawnOfWar4\DawnOfWar4")
 }
 foreach($c in ($candidates | Select-Object -Unique)){
  if(Test-Path -LiteralPath (Join-Path $c 'DawnOfWar4.exe') -PathType Leaf){ return $c }
 }
 return ''
}
if([string]::IsNullOrWhiteSpace($Game)){
 $Game = Find-DoW4Install
 if([string]::IsNullOrWhiteSpace($Game)){
  throw 'Could not auto-detect DawnOfWar4. Re-run with -Game "C:\path\to\DawnOfWar4\DawnOfWar4".'
 }
}
$root=(Resolve-Path -LiteralPath $Game).ProviderPath.TrimEnd('\')
$pkg=(Resolve-Path -LiteralPath $PSScriptRoot).ProviderPath
if(!(Test-Path -LiteralPath (Join-Path $root 'DawnOfWar4.exe') -PathType Leaf)){ throw 'Select the inner DawnOfWar4 folder containing DawnOfWar4.exe.' }
if($Action -ne 'Check' -and (Get-Process -Name 'DawnOfWar4' -ErrorAction SilentlyContinue)){throw 'Close DawnOfWar4 first.'}
function VerifiedPath([string]$Base,[string]$Rel){
 $path=[IO.Path]::GetFullPath((Join-Path $Base $Rel))
 if(!$path.StartsWith($Base+'\',[StringComparison]::OrdinalIgnoreCase)){throw "Out of scope: $Rel"}
 $test=$path
 while($test){
  if(Test-Path -LiteralPath $test){
   $file=Get-Item -LiteralPath $test -Force
   if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Linked path: $test"}
  }
  $parent=[IO.Directory]::GetParent($test)
  if(!$parent){break}
  $test=$parent.FullName
 }
 return $path
}
$pref='BepInEx\plugins\'
$palette=$pref+'DoW4_SM2DecalsMod\CustomDecals\Chapters\'
$targets=@(
 $palette+'umguardprime\chapter.json'
 $palette+'umvictrix\chapter.json'
 $palette+'umhonoured\chapter.json'
 $palette+'umveterans\chapter.json'
 $palette+'umterminators\chapter.json'
 $palette+'umscoutelite\chapter.json'
 $palette+'umcompanyvet\chapter.json'
 $palette+'ummacragge\chapter.json'
 $palette+'umexec_t1\chapter.json'
 $palette+'umoutrider\chapter.json'
 $palette+'umeliminator\chapter.json'
 $palette+'umfusilier\chapter.json'
 $palette+'uminvictor\chapter.json'
 $palette+'umgladiator\chapter.json'
 $pref+'DoW4.ModKit.Packs\Ultramarines\ultramarines.modkit.json'
 $pref+'Ultramar.Overhaul\README.md'
 $pref+'Ultramar.Overhaul\ui.zh.json'
 $pref+'DoW4.ModKit.Packs\Ultramarines\ultramarines-icon.png'
 $pref+'Ultramar.Overhaul\Ultramar.json'
 $pref+'Ultramar.Overhaul\Ultramar.Overhaul.dll'
)
if($NoColors){$targets=$targets[-6..-1]}
$manifest=Get-Content -LiteralPath (Join-Path $pkg 'SHA256.json') -Raw -Encoding UTF8 | ConvertFrom-Json
function HashOf([string]$path){return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash}
$rows=foreach($rel in $targets){
 $pair=@($manifest | Where-Object Relative -eq $rel)
 if($pair.Count -ne 1 -or $pair[0].Hash -notmatch '^[0-9A-F]{64}$'){throw "Missing manifest entry: $rel"}
 $src=VerifiedPath $pkg $rel
 $dest=VerifiedPath $root $rel
 if($src -eq $dest){throw 'Run from a separate extracted package.'}
 $state='Absent'
 if(Test-Path -LiteralPath $dest){
   if(!(Test-Path -LiteralPath $dest -PathType Leaf)){throw "Unexpected folder: $rel"}
   if((HashOf $dest) -eq $pair[0].Hash){$state='Match'}else{$state='Different'}
 }
 [pscustomobject]@{Relative=$rel;Source=$src;Target=$dest;State=$state;Hash=$pair[0].Hash}
}
if($Action -eq 'Check'){
 foreach($row in $rows){
   if((HashOf $row.Source) -ne $row.Hash){throw "Package verification failed for $($row.Relative)"}
 }
 $rows|Select-Object State,Relative
 $log=Join-Path $root 'BepInEx\LogOutput.log'
 if(Test-Path -LiteralPath $log){
  $history=@(Select-String -LiteralPath $log -SimpleMatch 'Ultramarines - Five Hundred Worlds')
  $last=$history|Where-Object {$_.Line -match 'Loading \[Ultramarines - Five Hundred Worlds [0-9.]+\]'}|Select-Object -Last 1
  if(!$last -or $last.Line -notmatch 'Loading \[Ultramarines - Five Hundred Worlds 2\.0\.5\]' -or
     !($history|Where-Object {$_.LineNumber -gt $last.LineNumber -and $_.Line.Contains('Ultramar 2.0.5 ready | HF1 |')})){
    'No launch evidence for 2.0.5 HF1 yet. Nothing was started.'
    return
  }
  $lines=$history | Where-Object {$_.LineNumber -ge $last.LineNumber -and $_.Line -match 'Begin local|\[Chapter|\[V2\]|verified records|registered \d|ready \||Skipped setup|inactive:|applied units|Session end|Local skirmish|skipped:|loaded|Loading \[|\[Gate\]|\[Production readback\].*intercessor|effective HP unit_spm_intercessor|Economy ground .*intercessor|replacement HP coverage|\[(GuardArtwork|Macragge|GearHF1|RankPanel|RankNames|LiveSlots|SquadReadback|Grant|PromotionWeapons|PromotionAP|PromotionPlasma|PlasmaSummary|ArmourHonours|CodexGuard|Reinforce|OrderGuard|Paint)\]|\[Promotions\] (started|finished|gate|receipt)'}
  if($lines){ $lines|Select-Object -Last 26 -ExpandProperty Line }
  else{'No launch evidence for 2.0.5 HF1 yet. Nothing was started.'}
 }
 return
}
if($Action -eq 'Install'){
 if(Test-Path -LiteralPath (VerifiedPath $root ($pref+'Ultramar.Overhaul\DoW4.Ultramar.Conquest.dll'))){throw 'Archive the old Ultramar campaign companion before installing this skirmish release.'}
 $kit=VerifiedPath $root ($pref+'DoW4.ModKit\DoW4.ModKit.dll')
 if(!(Test-Path -LiteralPath $kit) -or (HashOf $kit) -ne '77F7D7B90C1A842F05EF7135263FD644FD6E7DDAED740B61EE0B114F2FFDA4DC'){
   throw 'Install the reviewed DoW4 ModKit 0.5.0 separately first.'
 }
 if((HashOf (VerifiedPath $root 'GameAssembly.dll')) -ne '0D9BB04EAFC04D13FD4D30C9CCD1EA6B1A33DAD3E3CDCAE10D43EB1BAA45E900'){throw 'Only Steam 27447005 supported.'}
 foreach($req in @('winhttp.dll','BepInEx\core\BepInEx.Unity.IL2CPP.dll','BepInEx\interop\KingArt.BattleLib.Public.dll','BepInEx\interop\Assembly-CSharp.dll','dotnet\System.Text.Json.dll')){
  if(!(Test-Path -LiteralPath (VerifiedPath $root $req) -PathType Leaf)){throw "Missing prerequisite: $req"}
 }
 if(!$NoColors -and !(Test-Path -LiteralPath (VerifiedPath $root ($pref+'DoW4_SM2DecalsMod\DoW4_SM2DecalsMod.BepInEx.dll')) -PathType Leaf)){
   throw 'Astartes Overhaul not present. Re-run with -NoColors.'
 }
 if(($rows | Where-Object State -eq 'Different')){throw 'Different files detected. Nothing overwritten.'}
 foreach($row in $rows){
    if((HashOf $row.Source) -ne $row.Hash){throw "Package verification failed for $($row.Relative)"}
 }
 $dstPlugin=VerifiedPath $root ($pref+'Ultramar.Overhaul\Ultramar.Overhaul.dll')
 if(Test-Path -LiteralPath (Join-Path $root $pref)){
   $duplicate=Get-ChildItem -LiteralPath (Join-Path $root $pref) -Filter 'Ultramar.Overhaul.dll' -Recurse -File -Force | Where-Object FullName -ne $dstPlugin
   if($duplicate){throw 'Another copy of Ultramar.Overhaul.dll already exists.'}
 }
 if(Get-Process -Name DawnOfWar4 -ErrorAction SilentlyContinue){throw 'Game started during verification. Install stopped.'}
 $added=@()
 try{
   # Register the loader entry last, after palettes and JSON have been verified.
   foreach($row in $rows){
     if($row.State -eq 'Match'){continue}
     [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($row.Target))
     [IO.File]::Copy($row.Source,$row.Target,$false)
     $added+=$row
     if((HashOf $row.Target) -ne $row.Hash){throw "Post-copy check failed: $($row.Relative)"}
   }
 }catch{
    $staging=Join-Path $pkg ('Interrupted-'+[Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($staging)
    [array]::Reverse($added)
    foreach($row in $added){
       if((HashOf $row.Target) -ne $row.Hash){continue}
       $dest=VerifiedPath $staging $row.Relative
       [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
       Move-Item -LiteralPath $row.Target -Destination $dest
    }
    throw
 }
 "Added $($added.Count) files. No original file was overwritten. Game not launched."
 return
}
# Rollback: first detach the executable, then archive the unmodified data.
# Leave any user-edited file in place, even if it shares our filename.
if($rows[-1].State -eq 'Different'){throw 'DLL hash differs. Refusing to move an unknown DLL.'}
$hold=Join-Path $pkg ('Disabled-'+[Guid]::NewGuid().ToString('N'))
if($hold.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Keep the package outside the game folder.'}
$moved=0
[array]::Reverse($rows)
foreach($row in $rows){
 if($row.State -eq 'Different'){Write-Warning "Keeping edited file: $($row.Relative)";continue}
 if($row.State -eq 'Absent'){continue}
 if((HashOf $row.Target) -ne $row.Hash){throw "File changed: $($row.Relative)"}
 $dest=VerifiedPath $hold $row.Relative
 [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
 Move-Item -LiteralPath $row.Target -Destination $dest
 if((HashOf $dest) -ne $row.Hash -or (Test-Path -LiteralPath $row.Target)){throw 'Rollback verification failed'}
 $moved++
}
"Disabled. Archived $moved unchanged package files."
if($moved){"Backup: $hold"}
