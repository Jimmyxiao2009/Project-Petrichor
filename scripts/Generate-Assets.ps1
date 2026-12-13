param()
Add-Type -AssemblyName System.Drawing
$assetsPath=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\Petrichor.App\Assets'))
function New-Art($name,$warm){
 $bmp=[Drawing.Bitmap]::new(720,720); $g=[Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode='AntiAlias'
 $bg=if($warm){'#57352f'}else{'#20372f'}; $g.Clear([Drawing.ColorTranslator]::FromHtml($bg))
 if($warm){$b=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#b89073'));$g.FillEllipse($b,350,130,180,180);$b.Dispose()}
 $layers=@(@('#43594b',@(0,420,140,240,270,354,430,180,720,370,720,720,0,720)),@('#2a483c',@(0,460,180,330,360,490,570,284,720,360,720,720,0,720)),@('#153328',@(0,572,230,488,340,570,460,426,720,538,720,720,0,720)))
 foreach($layer in $layers){$pts=@();for($i=0;$i -lt $layer[1].Count;$i+=2){$pts+=[Drawing.Point]::new($layer[1][$i],$layer[1][$i+1])};$col=if($warm){@('#43352e','#332c2b','#1c2422')[[Array]::IndexOf($layers,$layer)]}else{$layer[0]};$brush=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($col));$g.FillPolygon($brush,[Drawing.Point[]]$pts);$brush.Dispose()}
 if(!$warm){$fog=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(24,190,210,195));$g.FillRectangle($fog,0,280,720,24);$g.FillRectangle($fog,0,316,720,18);$fog.Dispose();$tree=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#09271f'));foreach($x in @(30,95,605,695)){$pts=[Drawing.Point[]]@([Drawing.Point]::new($x,350),[Drawing.Point]::new($x-60,720),[Drawing.Point]::new($x+60,720));$g.FillPolygon($tree,$pts)};$tree.Dispose()}
 $bmp.Save((Join-Path $assetsPath $name),[Drawing.Imaging.ImageFormat]::Png);$g.Dispose();$bmp.Dispose()
}
New-Art 'Forest.png' $false; New-Art 'Sunset.png' $true
# Render each Windows resource directly from geometry, including small shell sizes.
Add-Type -AssemblyName System.Drawing
function New-Logo([string]$name,[int]$width,[int]$height) {
    $bmp = [Drawing.Bitmap]::new($width,$height)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'Half'
    $g.Clear([Drawing.ColorTranslator]::FromHtml('#EC183B'))
    $size = if ($name -like 'Splash*') { $height * 0.5 } else { $height }
    $g.TranslateTransform(($width-$size)/2, ($height-$size)/2)
    $g.ScaleTransform($size/100, $size/100)
    $pen = [Drawing.Pen]::new([Drawing.Color]::White, 10)
    $pen.StartCap = $pen.EndCap = 'Round'
    $g.DrawLine($pen, 35, 32, 23, 68)
    $g.DrawLine($pen, 59, 23, 41, 77)
    $g.DrawLine($pen, 77, 32, 65, 68)
    $pen.Dispose()
    $bmp.Save((Join-Path $assetsPath $name),[Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose()
    $bmp.Dispose()
}
foreach ($scale in 100,125,150,200,400) {
    $suffix = if ($scale -eq 100) { '' } else { ".scale-$scale" }
    foreach ($edge in 44,71,150,310) {
        $px = [int][Math]::Round($edge*$scale/100, [MidpointRounding]::AwayFromZero)
        New-Logo "Square$($edge)x$($edge)Logo$suffix.png" $px $px
    }
    New-Logo "StoreLogo$suffix.png" ([Math]::Ceiling($scale/2)) ([Math]::Ceiling($scale/2))
    New-Logo "Wide310x150Logo$suffix.png" ($scale*3.1) ($scale*1.5)
    New-Logo "SplashScreen$suffix.png" ($scale*6.2) ($scale*3)
}
foreach ($px in 16,20,24,32,40,48,64,96,256) {
    New-Logo "Square44x44Logo.targetsize-$px.png" $px $px
}
