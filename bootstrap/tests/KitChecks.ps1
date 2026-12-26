# Managed bootstrap fixture. Run in a dedicated PowerShell 7 process.
param([string]$Pack)
$ErrorActionPreference='Stop'
$base=Split-Path -LiteralPath $PSScriptRoot
$project=Split-Path -LiteralPath $base
if(!$Pack){
    $Pack=Join-Path $project 'pack\ultramarines.modkit.json'
    if(!(Test-Path -LiteralPath $Pack)){throw 'Pass -Pack with the exact roster JSON.'}
}
$source=Join-Path $base 'V2Kit.cs'
$policy=Join-Path $base 'V2Pack.cs'
$mock=Join-Path $PSScriptRoot 'KitChecks.cs'
Add-Type -LiteralPath @($source,$policy,$mock) -CompilerOptions '/nullable:enable','/langversion:10'
$dir=Join-Path $PSScriptRoot ('trial-'+[Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $dir)
try{
    [Ultramar.BootstrapChecks]::Run((Resolve-Path -LiteralPath $Pack).Path,$dir)
}finally{
    if([IO.Directory]::GetParent($dir).FullName -eq $PSScriptRoot -and !(Get-ChildItem -LiteralPath $dir -Force)){
        [IO.Directory]::Delete($dir)
    }
}
