param([string]$ProjectRoot = 'F:\EasyBIM\Axisnetextr')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[AppDomain]::CurrentDomain.add_AssemblyResolve({
    param($sender,$event)
    $assemblyName = ([Reflection.AssemblyName]$event.Name).Name
    $assemblyFile = Join-Path 'D:\EasyBIM\CSWADI EasyBIM' ($assemblyName + '.dll')
    if (Test-Path -LiteralPath $assemblyFile) { return [Reflection.Assembly]::LoadFrom($assemblyFile) }
    return $null
})
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $ProjectRoot 'bin\x64\Debug\Axisnetextr.dll'))
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$type = $assembly.GetType('Axisnetextr.ConnectionLayoutWindow')
$data = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type.GetConstructors($flags)[0].GetParameters()[0].ParameterType)
$window = $type.GetConstructors($flags)[0].Invoke(@($data))
$navigation = $type.GetField('navigation',$flags).GetValue($window)
$panes = $type.GetField('panes',$flags).GetValue($window)
$outputDirectory = Join-Path $ProjectRoot 'tests\ui-artifacts'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
for ($page=0; $page -lt 4; $page++) {
    $navigation.SelectedIndex = $page
    $pane = $panes[$page]
    $preview = $pane.FindName('platePreview')
    if (-not $preview.HasGeometry) { throw "Page $page has no 3D mesh" }
    $expectedHoles = @(4,4,8,8)[$page]
    if ($preview.HoleCount -ne $expectedHoles) { throw "Page $page has incorrect hole count" }
    $widthField = $pane.FindName(@('txtBaseLeg','txtWidth','txtBaseWidth','txtLPlateW')[$page])
    $savedWidth = $widthField.Text
    $oldBounds = $preview.GeometryBounds
    $oldRevision = $preview.Revision
    $widthField.Text = ([double]$savedWidth * 1.5).ToString()
    if ($preview.Revision -le $oldRevision -or $preview.GeometryBounds.SizeX -le $oldBounds.SizeX) { throw "Page $page width did not update its mesh" }
    $widthField.Text = $savedWidth
    if ($page -eq 2) {
        $bolts = $pane.FindName('cmbBoltNum')
        $bolts.SelectedIndex = 0
        if ($preview.HoleCount -ne 4) { throw 'Two bolts per side did not produce four bores' }
        $bolts.SelectedIndex = 1
    }
    if ($page -eq 3) {
        $part = $preview.GetType().GetField('part',$flags).GetValue($preview)
        $part.SelectedIndex = 1
        if ($preview.HoleCount -ne 4 -or $preview.GeometryBounds.SizeZ -ne 200) { throw 'Outer straight plate specimen is incorrect' }
        $part.SelectedIndex = 0
    }
    $validation = $pane.FindName('txtValidation')
    if ($validation.Text -notmatch '共 [1-9]') { throw "Page $page did not discover its parameter fields: $($validation.Text)" }
    $diameter = $pane.FindName('txtBoltDia')
    $original = $diameter.Text
    $diameter.Text = '-1'
    if ($preview.HasGeometry) { throw 'Invalid input left a stale 3D mesh visible' }
    if ($validation.Text -notmatch '螺栓直径') { throw "Page $page did not validate invalid diameter" }
    $diameter.Text = $original
    $navigation.SelectedIndex = ($page+1)%4
    $navigation.SelectedIndex = $page
    if ($diameter.Text -ne $original) { throw 'Parameters were lost during navigation' }
    $overlay = $pane.FindName('LoadingOverlay')
    $overlay.Visibility = [Windows.Visibility]::Visible
    if ($navigation.IsEnabled -or -not $window.IsBusy) { throw 'Navigation was not locked during layout' }
    $overlay.Visibility = [Windows.Visibility]::Collapsed
    if (-not $navigation.IsEnabled -or $window.IsBusy) { throw 'Navigation was not restored after layout' }
    foreach ($size in @(@(1120,760),@(880,500))) {
        $content = $window.Content
        $content.Measure([Windows.Size]::new($size[0],$size[1]))
        $content.Arrange([Windows.Rect]::new(0,0,$size[0],$size[1]))
        $content.UpdateLayout()
        $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size[0],$size[1],96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($content)
        $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $path = Join-Path $outputDirectory ("ConnectionWorkspace-$page-$($size[0]).png")
        $stream = [IO.File]::Create($path)
        try { $encoder.Save($stream) } finally { $stream.Dispose() }
        Write-Output $path
    }
}
$window.Close()
Write-Output 'PASS: four pages, mesh dimension updates, hole count switching, composite parts, invalid mesh clearing, retained parameters, busy lock, and eight renders.'
