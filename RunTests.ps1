param([string]$Game=$env:DOW4_GAME_DIR)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($Game) -or -not (Test-Path -LiteralPath $Game)) {
  throw "Set `$env:DOW4_GAME_DIR or pass -Game '<path-to-DawnOfWar4\DawnOfWar4>' (the inner folder containing DawnOfWar4.exe and BepInEx)."
}
# One process per suite: the stand-ins intentionally use the actual type names.
$pwsh=Join-Path $PSHOME 'pwsh.exe'
if(!(Test-Path -LiteralPath $pwsh)){throw 'Run in PowerShell 7 on Windows.'}
$main="$PSScriptRoot\bin\All\Ultramar.Overhaul.dll"
$pack="$PSScriptRoot\pack\ultramarines.modkit.json"
$tests=[ordered]@{}
foreach($suite in 'host-tests','promotion-tests','promotion-mock','extra-check','rank-tests','name-tests','weapon-grant-test','plasma-test','armour-honours-test','v112-paint-log','bar-checks','production-local-tests','portraits-checks'){
    $tests["notes\$suite.ps1"]=@()
}
$tests['bootstrap\tests\KitChecks.ps1']=@('-Pack',$pack)
$tests['bootstrap\tests\ConversionChecks.ps1']=@('-Pack',$pack)
$tests['heroes\tests\Run.ps1']=@()
$tests['notes\building-title-checks.ps1']=@()
$tests['notes\macragge-tests.ps1']=@()
$tests['notes\guard-art-checks.ps1']=@()

$tests['integration\Test-Status.ps1']=@()
$tests['integration\Check-Pack.ps1']=@()
$tests['integration\ReplayHost.ps1']=@()
$tests['integration\AiMatrix.ps1']=@()
$tests['notes\plasma-interop.ps1']=@('-Game',$Game)
$tests['VerifyBinary.ps1']=@('-Game',$Game,'-File',$main)
$tests['bootstrap\tests\KitMetadata.ps1']=@('-Game',$Game,'-Binary',$main,'-Pack',$pack)
$tests['heroes\tests\VerifyHeroes.ps1']=@('-Game',$Game)

$bad=@()
$ran=0
foreach($suite in $tests.Keys){
    $params=$tests[$suite]
    $file=Join-Path $PSScriptRoot $suite
    if(!(Test-Path -LiteralPath $file)){continue}
    $ran++
    Write-Output "Checking: $suite"
    & $pwsh -NoLogo -NonInteractive -NoProfile -File $file @params
    if($LASTEXITCODE -ne 0){$bad+=$suite}
}
if($bad.Count){throw "Test failures: $($bad -join ', ')"}
"PASS $ran/$ran offline suites. No engine, downloaded mod or game process executed."
