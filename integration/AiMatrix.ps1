$Project=Split-Path -LiteralPath $PSScriptRoot
$ErrorActionPreference='Stop'
$bs=Join-Path $Project 'bootstrap'
$files=@("$bs\SkirmishChapter.cs","$bs\V2AiSlots.cs",
    "$bs\tests\ConversionMocks.cs","$bs\tests\ConversionChecks.cs","$PSScriptRoot\AiMatrix.cs")
Add-Type -LiteralPath $files -CompilerOptions '/nullable:enable','/langversion:10'
[Ultramar.AiMatrix]::Run()
