# Verify local picker, AI protection and duplicate ownership checks.
param([string]$Pack)
$ErrorActionPreference='Stop'
$base=Split-Path -LiteralPath $PSScriptRoot
$project=Split-Path -LiteralPath $base
if(!$Pack){$Pack=Join-Path $project 'pack\ultramarines.modkit.json'}
$units=@("$base\SkirmishChapter.cs","$base\V2AiSlots.cs",
         "$PSScriptRoot\ConversionMocks.cs","$PSScriptRoot\ConversionChecks.cs")
Add-Type -LiteralPath $units -CompilerOptions '/nullable:enable','/langversion:10'
[Ultramar.ConversionChecks]::Run([IO.File]::ReadAllText((Resolve-Path -LiteralPath $Pack).Path))
