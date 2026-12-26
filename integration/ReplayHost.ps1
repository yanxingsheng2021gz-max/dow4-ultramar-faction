$Project=Split-Path -LiteralPath $PSScriptRoot
$ErrorActionPreference='Stop'
$files=@('Plugin.cs','McmSettings.cs','Scope.cs','SharedReinforcePlan.cs','Rules.cs','FactionScope.cs','Context.cs')|ForEach-Object {Join-Path $Project "src\$_"}
$files+=@(Join-Path $Project 'bootstrap\SkirmishChapter.cs')
Add-Type -LiteralPath ($files+@("$Project\notes\host-mocks.cs","$Project\notes\host-checks.cs","$PSScriptRoot\ReplayHost.cs")) -CompilerOptions '/nullable:enable'
[Ultramar.ReplayHost]::Run([IO.File]::ReadAllText((Resolve-Path -LiteralPath "$Project\src\Ultramar.json").Path))
