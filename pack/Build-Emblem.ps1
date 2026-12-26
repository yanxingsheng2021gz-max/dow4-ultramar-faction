# Draw the local fallback only. No texture is extracted from the game.
using namespace System.Drawing
using namespace System.Drawing.Drawing2D
param([string]$Dest=(Join-Path $PSScriptRoot 'ultramarines-icon.png'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
# A plain inverted-omega glyph on alpha, with the same visual padding as
# the faction picker. Keep the outline legible at 32 px without a background.
$canvas=[Bitmap]::new(1536,1536,[Imaging.PixelFormat]::Format32bppArgb)
$g=[Graphics]::FromImage($canvas)
try{
    $g.Clear([Color]::Transparent)
    $g.SmoothingMode=[SmoothingMode]::AntiAlias
    # Centre the same glyph in a slightly larger margin: about 37 px in the 53 px menu row.
    $g.TranslateTransform(138.24,138.24)
    $g.ScaleTransform(2.46,2.46)
    $glyph=[GraphicsPath]::new()
    $glyph.AddLine(39,54,226,54)
    $glyph.AddLine(226,54,226,120)
    $glyph.AddBezier(226,120,174,130,136,171,136,222)
    $glyph.AddBezier(136,222,136,284,189,329,256,329)
    $glyph.AddBezier(256,329,323,329,376,284,376,222)
    $glyph.AddBezier(376,222,376,171,338,130,286,120)
    $glyph.AddLine(286,120,286,54)
    $glyph.AddLine(286,54,473,54)
    $glyph.AddLine(473,54,473,145)
    $glyph.AddLine(473,145,436,115)
    $glyph.AddLine(436,115,378,115)
    $glyph.AddBezier(378,115,432,148,466,199,466,268)
    $glyph.AddBezier(466,268,466,381,371,458,256,458)
    $glyph.AddBezier(256,458,141,458,46,381,46,268)
    $glyph.AddBezier(46,268,46,199,80,148,134,115)
    $glyph.AddLine(134,115,76,115)
    $glyph.AddLine(76,115,39,145)
    $glyph.CloseFigure()
    $brush=[LinearGradientBrush]::new([Point]::new(0,54),[Point]::new(0,458),[Color]::FromArgb(242,242,239),[Color]::FromArgb(178,181,186))
    try{$g.FillPath($brush,$glyph)}finally{$brush.Dispose();$glyph.Dispose()}
    $small=[Bitmap]::new(512,512,[Imaging.PixelFormat]::Format32bppArgb)
    $r=[Graphics]::FromImage($small)
    try{
        $r.Clear([Color]::Transparent)
        $r.InterpolationMode=[InterpolationMode]::HighQualityBicubic
        $r.DrawImage($canvas,0,0,512,512)
        $small.Save($Dest,[Imaging.ImageFormat]::Png)
    }finally{$r.Dispose();$small.Dispose()}
}finally{$g.Dispose();$canvas.Dispose()}
