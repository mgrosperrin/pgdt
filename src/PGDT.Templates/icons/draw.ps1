<#
.SYNOPSIS
Draws the icons of the templates of Visual Studio, one for each kind. Run it on Windows after a change, and commit the pictures.
Each icon is on a grid of 32 by 32. The two colors can be read on a light and on a dark background.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase

$cylinder = 'M4,7 A12,4 0 1 1 28,7 A12,4 0 1 1 4,7 M4,7 V25 A12,4 0 0 0 28,25 V7'
$document = 'M19,3 H6 V29 H26 V10 Z M19,3 V10 H26'
$grid = 'M3,5 H29 V27 H3 Z M3,12 H29 M12,12 V27 M3,19.5 H29'
$eye = 'M3,16 Q16,3 29,16 Q16,29 3,16 Z'

# Grey lines, blue lines, blue surfaces.
$icons = [ordered]@{
    'project'           = @('M8,12 V4 H29 V25 H19 M8,9 H29', '', 'M3,17 A6,2.5 0 1 1 15,17 A6,2.5 0 1 1 3,17 Z M3,20.5 Q9,24.5 15,20.5 V27 A6,2.5 0 0 1 3,27 Z')
    'schema'            = @('M16,11 V16 M7,21 V16 H25 V21', 'M12,3 H20 V11 H12 Z', 'M3,21 H11 V29 H3 Z M21,21 H29 V29 H21 Z')
    'extension'         = @('', 'M4,11 H11 A4,4 0 1 1 19,11 H25 V17 A4,4 0 1 1 25,25 V29 H4 Z', '')
    'refactorlog'       = @('M12,9 H3 V23 H12 M20,9 H29 V23 H20', 'M12,4 Q16,4 16,8 Q16,4 20,4 M16,8 V24 M12,28 Q16,28 16,24 Q16,28 20,28', '')
    'table'             = @($grid, '', 'M3,5 H29 V12 H3 Z')
    'index'             = @('', 'M4,11 A6,6 0 1 1 16,11 A6,6 0 1 1 4,11 M14.5,15.5 L27,28 M22,23 L26,19', '')
    'sequence'          = @('M15,7 H29 M15,16 H29 M15,25 H29', 'M5,5 L8,3.5 V10 M5,14 Q8,11.5 9,14 Q9,16 5,19.5 H9.5 M5,23 H9 L7,25 Q9.5,25.5 9,28 Q7,29.5 5,28', '')
    'statistics'        = @('M3,29 H29', '', 'M5,17 H10 V26 H5 Z M13.5,10 H18.5 V26 H13.5 Z M22,4 H27 V26 H22 Z')
    'trigger'           = @('', '', 'M18,2 L6,18 H14 L12,30 L26,12 H17 Z')
    'policy'            = @('M10,14 V9 A6,6 0 0 1 22,9 V14', '', 'M6,14 H26 V29 H6 Z')
    'view'              = @($eye, '', 'M11,16 A5,5 0 1 1 21,16 A5,5 0 1 1 11,16 Z')
    'materialized-view' = @('M3,11 Q16,0 29,11 Q16,22 3,11 Z', 'M4,23 A12,3 0 0 0 28,23 M4,23 V26 A12,3 0 0 0 28,26 V23', 'M12.5,11 A3.5,3.5 0 1 1 19.5,11 A3.5,3.5 0 1 1 12.5,11 Z')
    'function'          = @('M7,4 Q2,16 7,28 M25,4 Q30,16 25,28', 'M19,8 Q14,6.5 14,12 V24 M10.5,14 H18', '')
    'procedure'         = @($document, '', 'M12,14 L21,19.5 L12,25 Z')
    'aggregate'         = @('', 'M25,8 V4 H7 L17,16 L7,28 H25 V24', '')
    'event-trigger'     = @($cylinder, '', 'M18,11 L9,20 H15 L13,28 L23,18 H17 Z')
    'composite-type'    = @('M3,4 H29 V28 H3 Z M16,4 V28', '', 'M7,9 H12 V13 H7 Z M7,19 H12 V23 H7 Z M20,9 H25 V13 H20 Z M20,19 H25 V23 H20 Z')
    'domain'            = @('M3,4 H29 L19,16 V27 L13,29 V16 Z', '', 'M9,7 H23 L19,12 H13 Z')
    'enum'              = @('M13,7 H29 M13,16 H29 M13,25 H29', '', 'M3,7 A3,3 0 1 1 9,7 A3,3 0 1 1 3,7 Z M3,16 A3,3 0 1 1 9,16 A3,3 0 1 1 3,16 Z M3,25 A3,3 0 1 1 9,25 A3,3 0 1 1 3,25 Z')
    'range-type'        = @('M8,6 H4 V26 H8 M24,6 H28 V26 H24', 'M10,16 H22', 'M7.5,16 A2.5,2.5 0 1 1 12.5,16 A2.5,2.5 0 1 1 7.5,16 Z M19.5,16 A2.5,2.5 0 1 1 24.5,16 A2.5,2.5 0 1 1 19.5,16 Z')
    'collation'         = @('M25,4 V28 M20,23 L25,28 L30,23', 'M3,14 L8.5,3 L14,14 M5,10.5 H12 M4,18 H13 L4,28.5 H13', '')
}

$grey = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(0x85, 0x85, 0x85))
$blue = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(0x33, 0x87, 0xD6))
function New-Line($brush) { $pen = [Windows.Media.Pen]::new($brush, 2.4); $pen.LineJoin = 'Round'; $pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'; $pen }

foreach ($kind in $icons.Keys) {
    $greyLines, $blueLines, $surfaces = $icons[$kind]
    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.PushTransform([Windows.Media.ScaleTransform]::new(2, 2))
    if ($surfaces) { $context.DrawGeometry($blue, $null, [Windows.Media.Geometry]::Parse($surfaces)) }
    if ($greyLines) { $context.DrawGeometry($null, (New-Line $grey), [Windows.Media.Geometry]::Parse($greyLines)) }
    if ($blueLines) { $context.DrawGeometry($null, (New-Line $blue), [Windows.Media.Geometry]::Parse($blueLines)) }
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(64, 64, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $file = [IO.File]::Create((Join-Path $PSScriptRoot "$kind.png"))
    try { $encoder.Save($file) } finally { $file.Dispose() }
}
