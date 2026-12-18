$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Path 'outputs','work' -Force | Out-Null
Add-Type -AssemblyName System.Drawing
$stream = [IO.File]::Create("$PSScriptRoot\work\Bridge.ico")
$w = [IO.BinaryWriter]::new($stream)
$w.Write([uint16]0)
$w.Write([uint16]1)
$sizes = @(16,24,32,48,64,128,256)
$w.Write([uint16]$sizes.Count)
$offset=6+16*$sizes.Count
$images = [Collections.Generic.List[byte[]]]::new()
foreach($n in $sizes){
    $b=[Drawing.Bitmap]::new($n,$n)
    $g=[Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode='AntiAlias'
    $g.ScaleTransform($n/64.0,$n/64.0)
    $path=[Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc(1,1,28,28,180,90)
    $path.AddArc(35,1,28,28,270,90)
    $path.AddArc(35,35,28,28,0,90)
    $path.AddArc(1,35,28,28,90,90)
    $path.CloseFigure()
    $brush=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,64,64),[Drawing.Color]::FromArgb(35,222,194),[Drawing.Color]::FromArgb(31,160,217),45.0)
    $g.FillPath($brush,$path)
    $pen=[Drawing.Pen]::new([Drawing.Color]::FromArgb(7,27,39),5.0)
    $pen.StartCap='Round'
    $pen.EndCap='Round'
    $g.DrawBezier($pen,11,39,18,39,18,21,26,21)
    $g.DrawLine($pen,26,21,51,21)
    $g.DrawLine($pen,44,14,51,21)
    $g.DrawBezier($pen,53,25,46,25,46,43,38,43)
    $g.DrawLine($pen,38,43,13,43)
    $g.DrawLine($pen,20,50,13,43)
    $mem=[IO.MemoryStream]::new()
    $b.Save($mem,[Drawing.Imaging.ImageFormat]::Png)
    $data=$mem.ToArray()
    $images.Add($data)
    $w.Write([byte]($n%256))
    $w.Write([byte]($n%256))
    $w.Write([uint16]0)
    $w.Write([uint16]1)
    $w.Write([uint16]32)
    $w.Write([int]$data.Length)
    $w.Write([int]$offset)
    $offset+=$data.Length
    foreach($o in @($mem,$pen,$brush,$path,$g,$b)){$o.Dispose()}
}
foreach($data in $images){$w.Write($data)}
$w.Dispose()
$refs=@('PresentationCore','PresentationFramework','WindowsBase') | ForEach-Object {"/r:$framework\WPF\$_.dll"}
& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32icon:work\Bridge.ico /out:outputs\ProxyBridge.exe /resource:Main.xaml,Main.xaml /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll @refs *.cs
if($LASTEXITCODE -ne 0){throw 'Build failed'}
