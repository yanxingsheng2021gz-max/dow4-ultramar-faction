param([string]$To = (Join-Path $PSScriptRoot 'packages'))
$ErrorActionPreference='Stop'
$version='Ultramar-2.0.5-HF1'
$dll=Join-Path $PSScriptRoot 'bin\All\Ultramar.Overhaul.dll'
$profile=(Get-Content -LiteralPath "$PSScriptRoot\src\Ultramar.json" -Raw -Encoding UTF8|ConvertFrom-Json)
if("Ultramar-$($profile.Version)-HF1" -ne $version -or
    [Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString() -ne "$($profile.Version).1"){
    throw 'Mismatched source, binary and package version.'
}
if((Get-FileHash "$PSScriptRoot\pack\zh-CN.json").Hash -ne (Get-FileHash "$PSScriptRoot\bin\All\ui.zh.json").Hash){throw 'Stale language file.'}
& "$PSScriptRoot\bootstrap\tests\KitMetadata.ps1" -Binary $dll -Pack "$PSScriptRoot\pack\ultramarines.modkit.json" | Out-Host
& "$PSScriptRoot\integration\Check-Pack.ps1" | Out-Host
$stage=Join-Path $To ('stage-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
$package=(New-Item -ItemType Directory -Path (Join-Path $stage $version)).FullName
$source=(New-Item -ItemType Directory -Path (Join-Path $stage ($version+'-source'))).FullName
$plugin='BepInEx\plugins\Ultramar.Overhaul'
$palette='BepInEx\plugins\DoW4_SM2DecalsMod\CustomDecals\Chapters'
$files=[ordered]@{}
$files["$plugin\Ultramar.Overhaul.dll"]='bin\All\Ultramar.Overhaul.dll'
$files["$plugin\Ultramar.json"]='bin\All\Ultramar.json'
$files["$plugin\ui.zh.json"]='bin\All\ui.zh.json'
$files['BepInEx\plugins\DoW4.ModKit.Packs\Ultramarines\ultramarines-icon.png']='pack\ultramarines-icon.png'
$files["$plugin\README.md"]='README.md'
$files['BepInEx\plugins\DoW4.ModKit.Packs\Ultramarines\ultramarines.modkit.json']='pack\ultramarines.modkit.json'
foreach($color in 'umguardprime','umvictrix','umhonoured','umveterans','umterminators','umscoutelite','ummacragge','umcompanyvet','umexec_t1','umoutrider','umeliminator','umfusilier','uminvictor','umgladiator'){
  $files["$palette\$color\chapter.json"]="palettes\$color\chapter.json"
}
if((Get-FileHash -LiteralPath "$PSScriptRoot\src\Ultramar.json").Hash -ne (Get-FileHash -LiteralPath "$PSScriptRoot\bin\All\Ultramar.json").Hash){throw 'Rebuild first.'}
$records=foreach($relative in $files.Keys){
  $target=Join-Path $package $relative
  [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
  [IO.File]::Copy((Join-Path $PSScriptRoot $files[$relative]),$target,$false)
  [pscustomobject]@{Relative=$relative; Hash=(Get-FileHash -LiteralPath $target).Hash}
}
$records | ConvertTo-Json | Set-Content -LiteralPath "$package\SHA256.json" -Encoding utf8
Copy-Item -LiteralPath "$PSScriptRoot\Manage.ps1","$PSScriptRoot\README.md" -Destination $package
$subdirs=@('src','palettes','notes','integration','bootstrap','heroes','pack')
foreach($name in $subdirs){
  $base=Join-Path $PSScriptRoot $name
  foreach($f in Get-ChildItem -LiteralPath $base -Recurse -File){
    if(($f.Extension -notin '.md','.json','.cs','.ps1' -and $f.Name -cne 'ultramarines-icon.png') -or $f.FullName -match '\\(bin|obj|references-private)\\' -or
       $f.Name -like '*.local.json' -or $f.Name -eq 'localization_v20_en_zh.json'){continue}
    $dest=Join-Path $source ($f.FullName.Substring($PSScriptRoot.Length+1))
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    [IO.File]::Copy($f.FullName,$dest,$false)
  }
}
foreach($name in 'build.ps1','assemble.ps1','Manage.ps1','README.md','RunTests.ps1','VerifyBinary.ps1'){
 Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $source
}
foreach($p in @($package,$source)){
  [IO.Compression.ZipFile]::CreateFromDirectory($p,($p+'.zip'),[IO.Compression.CompressionLevel]::Optimal,$true)
}
$nexusStage = (New-Item -ItemType Directory -Path (Join-Path $stage ($version+'-Nexus-Stage'))).FullName
foreach($relative in $files.Keys){
  $target=Join-Path $nexusStage $relative
  [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
  [IO.File]::Copy((Join-Path $PSScriptRoot $files[$relative]),$target,$false)
}
$nexusZip = Join-Path $stage ($version+'-Nexus.zip')
[IO.Compression.ZipFile]::CreateFromDirectory($nexusStage,$nexusZip,[IO.Compression.CompressionLevel]::Optimal,$false)
$archive=[IO.Compression.ZipFile]::OpenRead($nexusZip)
try{
  $allowed=@{}
  foreach($row in $records){$allowed[$row.Relative]=$row.Hash}
  foreach($entry in $archive.Entries){
    $key=$entry.FullName.Replace('/','\')
    if(!$allowed.ContainsKey($key)){throw "Unlisted or duplicate Nexus file: $key"}
    $stream=$entry.Open()
    try{$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}
    finally{$stream.Dispose()}
    if($hash -ne $allowed[$key]){throw "ZIP digest mismatch: $key"}
    $allowed.Remove($key)
  }
  if($allowed.Count -or $archive.Entries.Count -ne 20){throw 'Incomplete Nexus ZIP.'}
}finally{$archive.Dispose()}
$package
