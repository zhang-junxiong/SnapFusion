# Original design illustrations. No product screenshots or user content are used.
# SVG and PNG share all geometry, colors, labels and icon drawing commands.
param([string]$OutputDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Remove-Item Alias:r -ErrorAction SilentlyContinue
$script:Commands = [System.Collections.Generic.List[object]]::new()
$script:Ink = '#1F2937'; $script:Muted = '#64748B'; $script:Accent = '#0F766E'; $script:Border = '#D9DFE4'
function R($x,$y,$w,$h,$fill='#FFFFFF',$stroke='none',$radius=0,$sw=1,$opacity=1) {
    $script:Commands.Add(@{kind='rect';x=$x;y=$y;w=$w;h=$h;fill=$fill;stroke=$stroke;r=$radius;sw=$sw;opacity=$opacity})
}
function E($x,$y,$w,$h,$fill='none',$stroke=$script:Ink,$sw=2) {
    $script:Commands.Add(@{kind='ellipse';x=$x;y=$y;w=$w;h=$h;fill=$fill;stroke=$stroke;sw=$sw})
}
function L($x1,$y1,$x2,$y2,$color=$script:Border,$sw=1) {
    $script:Commands.Add(@{kind='line';x=$x1;y=$y1;x2=$x2;y2=$y2;stroke=$color;sw=$sw})
}
function T($x,$y,$text,$size=18,$color=$script:Ink,$bold=$false) {
    $script:Commands.Add(@{kind='text';x=$x;y=$y;text=$text;size=$size;fill=$color;bold=$bold})
}
function Icon($name,$x,$y,$c=$script:Ink) {
    switch($name) {
      'rect' { R ($x+7) ($y+9) 22 17 'none' $c 2 2 }
      'ellipse' { E ($x+7) ($y+8) 22 19 'none' $c 2 }
      'arrow' { L ($x+8) ($y+27) ($x+28) ($y+7) $c 2; L ($x+17) ($y+7) ($x+28) ($y+7) $c 2; L ($x+28) ($y+7) ($x+28) ($y+18) $c 2 }
      'pen' { L ($x+9) ($y+27) ($x+12) ($y+18) $c 2; L ($x+12) ($y+18) ($x+25) ($y+6) $c 2; L ($x+25) ($y+6) ($x+30) ($y+11) $c 2; L ($x+30) ($y+11) ($x+17) ($y+24) $c 2; L ($x+17) ($y+24) ($x+9) ($y+27) $c 2 }
      'text' { L ($x+8) ($y+8) ($x+28) ($y+8) $c 2; L ($x+18) ($y+8) ($x+18) ($y+28) $c 2; L ($x+12) ($y+28) ($x+24) ($y+28) $c 2 }
      'mosaic' { for($a=0;$a -lt 3;$a++){for($b=0;$b -lt 3;$b++){ $f=if(($a+$b)%2 -eq 0){$c}else{'#A9B3BD'};R ($x+8+$a*7) ($y+8+$b*7) 5 5 $f }} }
      'undo' { L ($x+10) ($y+11) ($x+25) ($y+11) $c 2; L ($x+25) ($y+11) ($x+29) ($y+17) $c 2; L ($x+29) ($y+17) ($x+27) ($y+24) $c 2; L ($x+27) ($y+24) ($x+17) ($y+27) $c 2; L ($x+10) ($y+11) ($x+16) ($y+5) $c 2; L ($x+10) ($y+11) ($x+16) ($y+17) $c 2 }
      'redo' { L ($x+26) ($y+11) ($x+11) ($y+11) $c 2; L ($x+11) ($y+11) ($x+7) ($y+17) $c 2; L ($x+7) ($y+17) ($x+9) ($y+24) $c 2; L ($x+9) ($y+24) ($x+19) ($y+27) $c 2; L ($x+26) ($y+11) ($x+20) ($y+5) $c 2; L ($x+26) ($y+11) ($x+20) ($y+17) $c 2 }
      'pin' { L ($x+12) ($y+6) ($x+25) ($y+6) $c 2; L ($x+14) ($y+6) ($x+14) ($y+16) $c 2; L ($x+23) ($y+6) ($x+23) ($y+16) $c 2; L ($x+10) ($y+21) ($x+27) ($y+21) $c 2; L ($x+10) ($y+21) ($x+14) ($y+16) $c 2; L ($x+27) ($y+21) ($x+23) ($y+16) $c 2; L ($x+18) ($y+21) ($x+18) ($y+30) $c 2 }
      'copy' { R ($x+7) ($y+7) 16 18 'none' $c 2 2; R ($x+13) ($y+13) 16 18 'none' $c 2 2 }
      'save' { R ($x+7) ($y+7) 23 23 'none' $c 2 2; R ($x+12) ($y+7) 12 8 'none' $c 0 2; R ($x+12) ($y+21) 13 9 'none' $c 0 2 }
      'more' { E ($x+7) ($y+17) 3 3 $c 'none'; E ($x+17) ($y+17) 3 3 $c 'none'; E ($x+27) ($y+17) 3 3 $c 'none' }
      'close' { L ($x+10) ($y+10) ($x+26) ($y+26) $c 2; L ($x+26) ($y+10) ($x+10) ($y+26) $c 2 }
      'pointer' { L ($x+10) ($y+7) ($x+10) ($y+28) $c 2; L ($x+10) ($y+7) ($x+28) ($y+20) $c 2; L ($x+28) ($y+20) ($x+19) ($y+20) $c 2; L ($x+19) ($y+20) ($x+14) ($y+27) $c 2 }
      'crop' { L ($x+11) ($y+5) ($x+11) ($y+25) $c 2; L ($x+5) ($y+11) ($x+25) ($y+11) $c 2; L ($x+11) ($y+25) ($x+31) ($y+25) $c 2; L ($x+25) ($y+11) ($x+25) ($y+31) $c 2 }
    }
}
function Handles($x,$y,$w,$h) {
    foreach($p in @(@($x,$y),@(($x+$w/2),$y),@(($x+$w),$y),@($x,($y+$h/2)),@(($x+$w),($y+$h/2)),@($x,($y+$h)),@(($x+$w/2),($y+$h)),@(($x+$w),($y+$h)))) {
        R ($p[0]-4) ($p[1]-4) 8 8 '#FFFFFF' $script:Accent 1 1.5
    }
}
function BoardHeader($number,$title,$subtitle) {
    R 0 0 1440 960 '#F3F5F6'
    T 40 27 '建议设计 · 非产品截图' 16 $script:Accent $true
    T 40 56 $title 29 $script:Ink $true
    T 40 98 $subtitle 17 $script:Muted
    T 1300 42 $number 17 $script:Muted
}
function ReportContent($x,$y,$w,$scale=1) {
    T $x $y '项目周报 · 第 46 周' (25*$scale) $script:Ink $true
    T $x ($y+43*$scale) '示例项目 / 协作记录 / 2026-11-10' (15*$scale) $script:Muted
    L $x ($y+82*$scale) ($x+$w) ($y+82*$scale)
    T $x ($y+106*$scale) '本周进展' (19*$scale) $script:Ink $true
    $rows=@('完成截图标注交互梳理','统一常用操作与键盘提示','验证马赛克导出和撤销重做')
    for($i=0;$i -lt $rows.Count;$i++) {
      $yy=$y+(153+$i*48)*$scale
      R $x ($yy+5*$scale) (6*$scale) (6*$scale) $script:Accent 'none' 1
      T ($x+22*$scale) $yy $rows[$i] (17*$scale)
      T ($x+$w-74*$scale) $yy '已完成' (15*$scale) $script:Muted
      L $x ($yy+34*$scale) ($x+$w) ($yy+34*$scale) '#E7EBEF'
    }
}
function Callout($n,$y,$title,$line1,$line2) {
    E 1094 $y 32 32 '#E3EFED' 'none'
    T 1104 ($y+4) $n 16 $script:Accent $true
    T 1140 ($y+1) $title 20 $script:Ink $true
    T 1140 ($y+41) $line1 16 $script:Muted
    T 1140 ($y+67) $line2 16 $script:Muted
}
function InlineDesign {
    $script:Commands.Clear()
    BoardHeader '01 / 02' '区域选好，原地开始标注' '主路径建议：选区 → 标注 → 贴图 / 复制 / 保存；不插入“完成后再打开编辑器”。'
    R 40 144 1016 688 '#E8ECEF' $script:Border 10
    R 64 164 968 646 '#FFFFFF' 'none' 6
    T 88 183 '团队文档' 18 $script:Ink $true
    T 816 187 '最近更新  10:30' 14 $script:Muted
    L 88 220 1008 220
    ReportContent 194 283 704
    T 194 635 '下周计划' 19 $script:Ink $true
    T 194 673 '继续完善常用工具的快捷键与错误恢复。' 17 $script:Muted
    # Dim only the area outside the fixed selection, preserving its content.
    R 40 144 1016 114 '#17242E' 'none' 0 1 0.62
    R 40 258 128 380 '#17242E' 'none' 0 1 0.62
    R 928 258 128 380 '#17242E' 'none' 0 1 0.62
    R 40 638 1016 194 '#17242E' 'none' 0 1 0.62
    R 168 222 137 27 '#253941' 'none' 5
    T 178 226 '760 × 380 px' 15 '#FFFFFF'
    R 168 258 760 380 'none' $script:Accent 0 2
    Handles 168 258 760 380
    # A compact floating toolbar; copy is the only filled primary action.
    R 168 656 760 56 '#FFFFFF' '#CBD5DF' 8
    $names=@('rect','ellipse','arrow','pen','text','mosaic')
    for($i=0;$i -lt $names.Count;$i++) {
      $xx=176+$i*44
      if($i -eq 0){R $xx 664 40 40 '#E3EFED' 'none' 5}
      Icon $names[$i] ($xx+2) 666 $(if($i -eq 0){$script:Accent}else{$script:Ink})
    }
    L 446 669 446 699
    Icon 'undo' 454 666; Icon 'redo' 498 666 '#8A96A3'
    L 544 669 544 699
    Icon 'pin' 552 665; T 588 674 '贴图' 16
    R 632 664 84 40 $script:Accent 'none' 5
    Icon 'copy' 633 665 '#FFFFFF'; T 671 674 '复制' 16 '#FFFFFF' $true
    Icon 'save' 724 665; T 761 674 '保存' 16
    Icon 'more' 810 665; Icon 'close' 868 665
    R 168 724 448 46 '#FFFFFF' '#CBD5DF' 8
    T 182 735 '矩形' 15 $script:Ink $true
    L 231 734 231 759
    T 245 735 '边框' 15 $script:Muted
    foreach($s in @(@(291,'#0F766E'),@(322,'#26313A'),@(353,'#94A3B8'),@(384,'#FFFFFF'))) {
        R $s[0] 735 21 21 $s[1] '#CAD3DA' 4
    }
    R 287 731 29 29 'none' $script:Accent 6 1.5
    L 421 734 421 759
    T 435 735 '粗细' 15 $script:Muted
    L 481 746 505 746 $script:Accent 3
    T 520 735 '3 px' 15
    L 588 742 593 747 $script:Muted 1.5; L 593 747 598 742 $script:Muted 1.5
    Callout '1' 260 '松手即可编辑' '无需先点“完成”。' '选区边缘仍可调整。'
    Callout '2' 426 '常用输出一步' '贴图、复制、保存常驻。' '复制是唯一主强调。'
    Callout '3' 592 '无须打开工作台' '简单标注留在当前画面。' '高级编辑按需进入。'
    T 40 864 '工具图标顺序：矩形 · 椭圆 · 箭头 · 画笔 · 文字 · 马赛克；悬停显示名称与快捷键。' 17 $script:Muted
    T 40 902 '建议稿：浮动工具栏贴近选区并避开屏幕边缘；此图不是产品已实现或实测通过的证据。' 16 $script:Muted
    Export-Board 'proposed-inline'
}
function EditorDesign {
    $script:Commands.Clear()
    BoardHeader '02 / 02' '高级编辑按需进入，让画布成为主体' '建议保留独立编辑器处理复杂图片；简单截图无需经过此窗口。'
    # Window: native title area, then a single command bar.
    R 40 144 1360 688 '#FFFFFF' '#C8D0D7' 8
    R 41 145 1358 37 '#F8FAFB' 'none' 6
    T 59 153 'SnapFusion — 项目周报.png' 15 $script:Ink
    L 1270 165 1282 165 $script:Muted 1.3
    R 1312 157 11 9 'none' $script:Muted 0 1.3
    L 1355 157 1366 168 $script:Muted 1.3; L 1366 157 1355 168 $script:Muted 1.3
    L 41 182 1399 182
    T 62 199 '高级编辑' 18 $script:Ink $true
    T 170 201 '项目周报.png' 15 $script:Muted
    L 334 193 334 222
    Icon 'undo' 345 190; Icon 'redo' 387 190 '#8A96A3'
    T 774 202 '100%' 15 $script:Muted
    T 846 202 '适应画布' 15 $script:Muted
    Icon 'pin' 981 190; T 1018 201 '贴图' 16
    R 1072 190 98 37 $script:Accent 'none' 5
    Icon 'copy' 1076 190 '#FFFFFF'; T 1114 200 '复制' 16 '#FFFFFF' $true
    Icon 'save' 1190 190; T 1228 201 '保存' 16
    Icon 'more' 1334 190
    L 40 238 1400 238
    # Fixed 60px rail; large canvas and a 220px context inspector.
    R 41 239 59 559 '#F8FAFB'
    R 100 239 1080 559 '#E9EDF0'
    R 1180 239 219 559 '#FFFFFF'
    L 100 239 100 798
    L 1180 239 1180 798
    $tools=@('pointer','rect','ellipse','arrow','pen','text','mosaic')
    for($i=0;$i -lt $tools.Count;$i++) {
      $yy=254+$i*49
      if($i -eq 1){R 49 $yy 42 42 '#E3EFED' 'none' 5}
      Icon $tools[$i] 52 ($yy+3) $(if($i -eq 1){$script:Accent}else{$script:Ink})
    }
    L 54 608 86 608
    Icon 'crop' 52 624
    Icon 'more' 52 680
    # Current image remains readable and centered, with no global form toolbar.
    R 238 268 804 498 '#D4DADE' 'none' 2
    R 232 262 804 498 '#FFFFFF' '#D9DFE4' 1
    ReportContent 270 291 726 1.12
    T 270 659 '下周计划' 20 $script:Ink $true
    T 270 700 '完成常用标注与输出流程的真实操作验证。' 18 $script:Muted
    R 257 450 757 174 'none' $script:Accent 0 3
    Handles 257 450 757 174
    # Only properties for the selected rectangle are displayed.
    T 1200 263 '矩形' 20 $script:Ink $true
    T 1200 297 '已选中 1 个对象' 14 $script:Muted
    L 1200 329 1378 329
    T 1200 353 '边框颜色' 16 $script:Ink $true
    R 1200 388 34 34 $script:Accent 'none' 5
    R 1244 388 134 34 '#FFFFFF' $script:Border 5
    T 1255 394 '#0F766E' 15
    T 1200 451 '粗细' 16 $script:Ink $true
    R 1200 487 178 38 '#FFFFFF' $script:Border 5
    L 1212 506 1250 506 $script:Accent 3
    T 1264 495 '3 px' 15
    L 1355 502 1360 507 $script:Muted 1.5; L 1360 507 1365 502 $script:Muted 1.5
    T 1200 557 '填充' 16 $script:Ink $true
    R 1200 593 178 38 '#FFFFFF' $script:Border 5
    R 1212 604 18 18 '#FFFFFF' '#B8C4CC' 2
    L 1213 621 1229 605 '#8B98A4' 1.5
    T 1240 600 '无填充' 15
    L 1355 608 1360 613 $script:Muted 1.5; L 1360 613 1365 608 $script:Muted 1.5
    T 1200 672 '切换工具后，' 14 $script:Muted
    T 1200 698 '只显示相关属性。' 14 $script:Muted
    L 40 798 1400 798
    T 59 808 '804 × 498 px   ·   1 个标注   ·   尚未保存' 14 $script:Muted
    T 1080 808 'Esc 退出工具    Ctrl+Z 撤销' 14 $script:Muted
    T 40 864 '按需进入：浮动工具栏“更多 → 高级编辑”或打开本地图片；不作为选区完成后的必经页面。' 17 $script:Muted
    T 40 902 '建议稿：左侧工具轨道 60 px，右侧上下文面板 220 px；不常驻与当前对象无关的字体等设置。' 16 $script:Muted
    Export-Board 'proposed-editor'
}
function Color($hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function ShapePath($x,$y,$w,$h,$r) {
    $p=[System.Drawing.Drawing2D.GraphicsPath]::new()
    if($r -gt 0) {
      $d=2*$r
      $p.AddArc([single]$x,[single]$y,[single]$d,[single]$d,180,90)
      $p.AddArc([single]($x+$w-$d),[single]$y,[single]$d,[single]$d,270,90)
      $p.AddArc([single]($x+$w-$d),[single]($y+$h-$d),[single]$d,[single]$d,0,90)
      $p.AddArc([single]$x,[single]($y+$h-$d),[single]$d,[single]$d,90,90); $p.CloseFigure()
    } else {$p.AddRectangle([System.Drawing.RectangleF]::new($x,$y,$w,$h))}
    return $p
}
function Export-Board($name) {
    $svg=[System.Text.StringBuilder]::new()
    [void]$svg.AppendLine('<svg xmlns="http://www.w3.org/2000/svg" width="1440" height="960" viewBox="0 0 1440 960" role="img">')
    [void]$svg.AppendLine('<title>SnapFusion original proposed UX illustration — not a product screenshot</title>')
    [void]$svg.AppendLine('<desc>Proposed design only. Generated from original vector primitives and fictional report content. Not implementation or test evidence.</desc>')
    $bmp=[System.Drawing.Bitmap]::new(1440,960)
    $g=[System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode=[System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint=[System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $format=[System.Drawing.StringFormat]::GenericTypographic.Clone()
    $format.FormatFlags=$format.FormatFlags -bor [System.Drawing.StringFormatFlags]::NoWrap
    foreach($v in $script:Commands) {
      $x=[single]$v.x; $y=[single]$v.y
      $pen=$null; $brush=$null; $shape=$null
      if($v.stroke -and $v.stroke -ne 'none'){$pen=[System.Drawing.Pen]::new((Color $v.stroke),[single]$v.sw);$pen.StartCap='Round';$pen.EndCap='Round'}
      if($v.fill -and $v.fill -ne 'none'){
        $paint=Color $v.fill
        if($v.ContainsKey('opacity')){$paint=[System.Drawing.Color]::FromArgb([int](255*$v.opacity),$paint)}
        $brush=[System.Drawing.SolidBrush]::new($paint)
      }
      switch($v.kind) {
        'rect' {
          [void]$svg.AppendLine(('<rect x="{0}" y="{1}" width="{2}" height="{3}" rx="{4}" fill="{5}" stroke="{6}" stroke-width="{7}" fill-opacity="{8}"/>' -f $x,$y,$v.w,$v.h,$v.r,$v.fill,$v.stroke,$v.sw,$v.opacity))
          $shape=ShapePath $x $y $v.w $v.h $v.r
          if($brush){$g.FillPath($brush,$shape)};if($pen){$g.DrawPath($pen,$shape)}
        }
        'ellipse' {
          [void]$svg.AppendLine(('<ellipse cx="{0}" cy="{1}" rx="{2}" ry="{3}" fill="{4}" stroke="{5}" stroke-width="{6}"/>' -f ($x+$v.w/2),($y+$v.h/2),($v.w/2),($v.h/2),$v.fill,$v.stroke,$v.sw))
          if($brush){$g.FillEllipse($brush,$x,$y,[single]$v.w,[single]$v.h)};if($pen){$g.DrawEllipse($pen,$x,$y,[single]$v.w,[single]$v.h)}
        }
        'line' {
          [void]$svg.AppendLine(('<line x1="{0}" y1="{1}" x2="{2}" y2="{3}" stroke="{4}" stroke-width="{5}" stroke-linecap="round"/>' -f $x,$y,$v.x2,$v.y2,$v.stroke,$v.sw))
          $g.DrawLine($pen,$x,$y,[single]$v.x2,[single]$v.y2)
        }
        'text' {
          $weight=if($v.bold){700}else{400};$style=if($v.bold){[System.Drawing.FontStyle]::Bold}else{[System.Drawing.FontStyle]::Regular}
          $text=[System.Security.SecurityElement]::Escape($v.text)
          [void]$svg.AppendLine(('<text x="{0}" y="{1}" fill="{2}" font-family="Microsoft YaHei, Segoe UI, sans-serif" font-size="{3}" font-weight="{4}" dominant-baseline="text-before-edge">{5}</text>' -f $x,$y,$v.fill,$v.size,$weight,$text))
          $font=[System.Drawing.Font]::new('Microsoft YaHei',[single]$v.size,$style,[System.Drawing.GraphicsUnit]::Pixel)
          $g.DrawString($v.text,$font,$brush,[System.Drawing.PointF]::new($x,$y),$format);$font.Dispose()
        }
      }
      if($pen){$pen.Dispose()};if($brush){$brush.Dispose()};if($shape){$shape.Dispose()}
    }
    [void]$svg.AppendLine('</svg>')
    [System.IO.File]::WriteAllText((Join-Path $OutputDirectory ($name+'.svg')),$svg.ToString(),[System.Text.UTF8Encoding]::new($false))
    $bmp.Save((Join-Path $OutputDirectory ($name+'.png')),[System.Drawing.Imaging.ImageFormat]::Png)
    $format.Dispose();$g.Dispose();$bmp.Dispose()
    Write-Output ($name+': 1440 x 960; SVG + PNG')
}
if(-not(Test-Path -LiteralPath $OutputDirectory)){[void](New-Item -ItemType Directory -Path $OutputDirectory)}
InlineDesign
EditorDesign
