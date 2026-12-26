param()
$ErrorActionPreference='Stop'
$heroDir=Split-Path -LiteralPath $PSScriptRoot
$project=Split-Path -LiteralPath $heroDir
$files=@((Join-Path $project 'src\Rules.cs'),(Join-Path $PSScriptRoot 'HeroMocks.cs'),(Join-Path $PSScriptRoot 'HeroCases.cs'))
$files+=@((Join-Path $project 'src\Context.cs'),(Join-Path $PSScriptRoot 'SkillMocks.cs'),(Join-Path $PSScriptRoot 'SkillCases.cs'))
$files+=@(Get-ChildItem -LiteralPath $heroDir -Filter '*.cs' -File|ForEach-Object FullName)
Add-Type -LiteralPath ([string[]]$files) -CompilerOptions '/nullable:enable'
[Ultramar.HeroCases]::Run([IO.File]::ReadAllText("$project\src\Ultramar.json"),
    [IO.File]::ReadAllText("$project\pack\ultramarines.modkit.json"),[IO.File]::ReadAllText("$project\pack\zh-CN.json"))
