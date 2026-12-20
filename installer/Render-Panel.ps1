# Render the wizard's side panel at 3x using the existing Classic asset.
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$markup = @'
<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="492" Height="942" ClipToBounds="True">
  <Canvas.Background>
    <LinearGradientBrush StartPoint="0,0" EndPoint="0.8,1">
      <GradientStop Color="#26214F" Offset="0"/>
      <GradientStop Color="#332570" Offset=".45"/>
      <GradientStop Color="#191632" Offset="1"/>
    </LinearGradientBrush>
  </Canvas.Background>
  <Ellipse Width="900" Height="900" Canvas.Left="-260" Canvas.Top="100">
    <Ellipse.Fill>
      <RadialGradientBrush>
        <GradientStop Color="#925BFA" Offset="0"/>
        <GradientStop Color="#76504EE5" Offset=".55"/>
        <GradientStop Color="#005C32CF" Offset="1"/>
      </RadialGradientBrush>
    </Ellipse.Fill>
  </Ellipse>
  <Ellipse Width="840" Height="840" Canvas.Left="-620" Canvas.Top="-525">
    <Ellipse.Fill>
      <RadialGradientBrush>
        <GradientStop Color="#BF5FDDDA" Offset="0"/>
        <GradientStop Color="#004764A4" Offset="1"/>
      </RadialGradientBrush>
    </Ellipse.Fill>
  </Ellipse>
  <Ellipse Width="600" Height="600" Canvas.Left="138" Canvas.Top="600">
    <Ellipse.Fill>
      <RadialGradientBrush>
        <GradientStop Color="#81662CD8" Offset="0"/>
        <GradientStop Color="#00232469" Offset="1"/>
      </RadialGradientBrush>
    </Ellipse.Fill>
  </Ellipse>
  <Ellipse Width="750" Height="750" Canvas.Left="-129" Canvas.Top="96" Stroke="#24C8BEFF" StrokeThickness="2"/>
  <Ellipse Width="560" Height="560" Canvas.Left="-34" Canvas.Top="191" Stroke="#39D3C5FF" StrokeThickness="2"/>
  <Ellipse Width="400" Height="400" Canvas.Left="46" Canvas.Top="271" Stroke="#52E2DCFF" StrokeThickness="2" Fill="#0BF2EFFF"/>
  <Path Fill="#DEFAE6B3" Canvas.Left="368" Canvas.Top="212" Data="M0,-18 Q2,-2 17,0 Q2,2 0,18 Q-2,2 -17,0 Q-2,-2 0,-18Z"/>
  <Path Fill="#DFBFEAFF" Canvas.Left="99" Canvas.Top="708" Data="M0,-14 Q2,-2 14,0 Q2,2 0,14 Q-2,2 -14,0 Q-2,-2 0,-14Z"/>
  <Ellipse Width="11" Height="11" Canvas.Left="86" Canvas.Top="124" Fill="#A2D8ECFF"/>
  <Ellipse Width="9" Height="9" Canvas.Left="387" Canvas.Top="811" Fill="#D3CEBAFF"/>
  <Ellipse Width="300" Height="96" Canvas.Left="96" Canvas.Top="576">
    <Ellipse.Fill>
      <RadialGradientBrush>
        <GradientStop Color="#940F0729" Offset="0"/>
        <GradientStop Color="#00160A3A" Offset="1"/>
      </RadialGradientBrush>
    </Ellipse.Fill>
  </Ellipse>
  <Image Name="Classic" Width="332" Height="332" Canvas.Left="80" Canvas.Top="295" RenderOptions.BitmapScalingMode="HighQuality"/>
</Canvas>
'@
$panel = [Windows.Markup.XamlReader]::Parse($markup)
$asset = (Resolve-Path "$PSScriptRoot/../prototypes/reffold-pocket/png/3A-classic.png").Path
$panel.FindName('Classic').Source = [Windows.Media.Imaging.BitmapImage]::new([Uri]::new($asset))
$panel.Measure([Windows.Size]::new(492,942))
$panel.Arrange([Windows.Rect]::new(0,0,492,942))
$bmp = [Windows.Media.Imaging.RenderTargetBitmap]::new(492,942,96,96,[Windows.Media.PixelFormats]::Pbgra32)
$bmp.Render($panel)
$encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
$stream = [IO.File]::Create($Destination)
try { $encoder.Save($stream) } finally { $stream.Dispose() }
