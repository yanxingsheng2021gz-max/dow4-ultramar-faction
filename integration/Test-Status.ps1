$ErrorActionPreference='Stop'
$base=Split-Path -LiteralPath $PSScriptRoot
$files=@('src\Rules.cs','src\Context.cs','src\PromotionsMath.cs','src\FactionScope.cs','src\V2Status.cs',
    'bootstrap\V2Pack.cs','heroes\V2HeroIdentity.cs','integration\StatusMocks.cs','integration\StatusChecks.cs')|ForEach-Object{Join-Path $base $_}
Add-Type -LiteralPath $files -CompilerOptions '/nullable:enable','/langversion:10'
[Ultramar.StatusChecks]::Run("$base\pack\ultramarines.modkit.json",[IO.File]::ReadAllText("$base\src\Ultramar.json"),[IO.File]::ReadAllText("$base\pack\zh-CN.json"))
