$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$out = $PSScriptRoot
foreach ($name in @('proposed-toolbar.svg','proposed-toolbar.png','proposed-workbench.svg','proposed-workbench.png')) {
    if (Test-Path -LiteralPath (Join-Path $out $name)) { throw "Refusing to overwrite existing file: $name" }
}
function Color($hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function Begin-Art($height) {
    $script:bmp = New-Object System.Drawing.Bitmap(1440, $height)
    $script:g = [System.Drawing.Graphics]::FromImage($script:bmp)
    $script:g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $script:g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $script:svg = New-Object 'System.Collections.Generic.List[string]'
    $script:svg.Add("<svg xmlns='http://www.w3.org/2000/svg' width='1440' height='$height' viewBox='0 0 1440 $height'><title>SnapFusion original remediation proposal</title>")
}
function Box($x,$y,$w,$h,$fill,$stroke='none',$radius=0,$sw=1) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    if ($radius -gt 0) {
        $d=$radius*2
        $path.AddArc($x,$y,$d,$d,180,90); $path.AddArc(($x+$w-$d),$y,$d,$d,270,90)
        $path.AddArc(($x+$w-$d),($y+$h-$d),$d,$d,0,90); $path.AddArc($x,($y+$h-$d),$d,$d,90,90); $path.CloseFigure()
    } else { $path.AddRectangle([System.Drawing.RectangleF]::new($x,$y,$w,$h)) }
    if ($fill -ne 'none') { $brush=[System.Drawing.SolidBrush]::new((Color $fill));$script:g.FillPath($brush,$path);$brush.Dispose() }
    if ($stroke -ne 'none') { $pen=[System.Drawing.Pen]::new((Color $stroke),$sw);$script:g.DrawPath($pen,$path);$pen.Dispose() }
    $path.Dispose()
    $script:svg.Add("<rect x='$x' y='$y' width='$w' height='$h' rx='$radius' fill='$fill' stroke='$stroke' stroke-width='$sw'/>")
}
function Stroke($x1,$y1,$x2,$y2,$color,$sw=2) {
    $pen=[System.Drawing.Pen]::new((Color $color),$sw);$pen.StartCap='Round';$pen.EndCap='Round'
    $script:g.DrawLine($pen,[single]$x1,[single]$y1,[single]$x2,[single]$y2);$pen.Dispose()
    $script:svg.Add("<line x1='$x1' y1='$y1' x2='$x2' y2='$y2' stroke='$color' stroke-width='$sw' stroke-linecap='round'/>")
}
function Oval($x,$y,$w,$h,$fill,$stroke='none',$sw=1) {
    if($fill-ne'none'){$br=[System.Drawing.SolidBrush]::new((Color $fill));$script:g.FillEllipse($br,[single]$x,[single]$y,[single]$w,[single]$h);$br.Dispose()}
    if($stroke-ne'none'){$p=[System.Drawing.Pen]::new((Color $stroke),$sw);$script:g.DrawEllipse($p,[single]$x,[single]$y,[single]$w,[single]$h);$p.Dispose()}
    $script:svg.Add("<ellipse cx='$($x+$w/2)' cy='$($y+$h/2)' rx='$($w/2)' ry='$($h/2)' fill='$fill' stroke='$stroke' stroke-width='$sw'/>")
}
function Polygon($points,$fill,$stroke='none',$sw=1) {
    $pts=[System.Drawing.PointF[]]@($points | ForEach-Object { [System.Drawing.PointF]::new($_[0],$_[1]) })
    if($fill-ne'none'){$b=[System.Drawing.SolidBrush]::new((Color $fill));$script:g.FillPolygon($b,$pts);$b.Dispose()}
    if($stroke-ne'none'){$p=[System.Drawing.Pen]::new((Color $stroke),$sw);$script:g.DrawPolygon($p,$pts);$p.Dispose()}
    $s=($points | ForEach-Object { "$($_[0]),$($_[1])" }) -join ' '
    $script:svg.Add("<polygon points='$s' fill='$fill' stroke='$stroke' stroke-width='$sw'/>")
}
function Label($text,$x,$y,$size,$color,$bold=$false,$width=1300) {
    $style=if($bold){[System.Drawing.FontStyle]::Bold}else{[System.Drawing.FontStyle]::Regular}
    $font=[System.Drawing.Font]::new('Microsoft YaHei',$size,$style,[System.Drawing.GraphicsUnit]::Pixel)
    $brush=[System.Drawing.SolidBrush]::new((Color $color));$fmt=[System.Drawing.StringFormat]::GenericTypographic.Clone();$fmt.FormatFlags='NoWrap'
    $script:g.DrawString($text,$font,$brush,[System.Drawing.RectangleF]::new($x,$y,$width,($size*1.8)),$fmt)
    $font.Dispose();$brush.Dispose();$fmt.Dispose()
    $t=[System.Security.SecurityElement]::Escape($text);$weight=if($bold){'600'}else{'400'}
    $script:svg.Add("<text x='$x' y='$y' font-family='Microsoft YaHei, sans-serif' font-size='$size' font-weight='$weight' dominant-baseline='text-before-edge' fill='$color'>$t</text>")
}
function Icon($kind,$cx,$cy,$c='#E8EDF5',$s=1) {
    $a=10*$s;$b=7*$s;$z=3*$s;$sw=1.8*$s
    switch($kind){
      'select' { Polygon @(@(($cx-$b),($cy-$a)),@(($cx+$a),($cy+2)),@(($cx+2),($cy+4)),@(($cx-2),($cy+$a))) $c }
      'rectangle' { Box ($cx-$a) ($cy-$b) (20*$s) (14*$s) 'none' $c 1 $sw }
      'ellipse' { Oval ($cx-$a) ($cy-$b) (20*$s) (14*$s) 'none' $c $sw }
      'arrow' { Stroke ($cx-$a) ($cy+$a) ($cx+$a) ($cy-$a) $c $sw;Stroke ($cx+1) ($cy-$a) ($cx+$a) ($cy-$a) $c $sw;Stroke ($cx+$a) ($cy-$a) ($cx+$a) ($cy-1) $c $sw }
      'pen' { Polygon @(@(($cx-9*$s),($cy+9*$s)),@(($cx-7*$s),($cy+2*$s)),@(($cx+6*$s),($cy-11*$s)),@(($cx+11*$s),($cy-6*$s)),@(($cx-2*$s),($cy+7*$s))) 'none' $c $sw;Stroke ($cx+3*$s) ($cy-8*$s) ($cx+8*$s) ($cy-3*$s) $c $sw }
      'text' { Stroke ($cx-$a) ($cy-$a) ($cx+$a) ($cy-$a) $c $sw;Stroke $cx ($cy-$a) $cx ($cy+$a) $c $sw;Stroke ($cx-$b) ($cy+$a) ($cx+$b) ($cy+$a) $c $sw }
      'mosaic' { for($row=0;$row-lt3;$row++){for($col=0;$col-lt3;$col++){Box ($cx-10*$s+$col*8*$s) ($cy-10*$s+$row*8*$s) (5*$s) (5*$s) $c}} }
      'undo' { Stroke ($cx-8*$s) ($cy-3*$s) ($cx+3*$s) ($cy-3*$s) $c $sw;Stroke ($cx+3*$s) ($cy-3*$s) ($cx+9*$s) ($cy+3*$s) $c $sw;Stroke ($cx+9*$s) ($cy+3*$s) ($cx+5*$s) ($cy+10*$s) $c $sw;Stroke ($cx-8*$s) ($cy-3*$s) ($cx-2*$s) ($cy-9*$s) $c $sw;Stroke ($cx-8*$s) ($cy-3*$s) ($cx-2*$s) ($cy+3*$s) $c $sw }
      'redo' { Stroke ($cx+8*$s) ($cy-3*$s) ($cx-3*$s) ($cy-3*$s) $c $sw;Stroke ($cx-3*$s) ($cy-3*$s) ($cx-9*$s) ($cy+3*$s) $c $sw;Stroke ($cx-9*$s) ($cy+3*$s) ($cx-5*$s) ($cy+10*$s) $c $sw;Stroke ($cx+8*$s) ($cy-3*$s) ($cx+2*$s) ($cy-9*$s) $c $sw;Stroke ($cx+8*$s) ($cy-3*$s) ($cx+2*$s) ($cy+3*$s) $c $sw }
      'pin' { Polygon @(@(($cx-4*$s),($cy-10*$s)),@(($cx+7*$s),($cy-10*$s)),@(($cx+6*$s),($cy-1*$s)),@(($cx+10*$s),($cy+4*$s)),@(($cx-8*$s),($cy+4*$s)),@(($cx-4*$s),($cy-1*$s))) 'none' $c $sw;Stroke $cx ($cy+4*$s) $cx ($cy+12*$s) $c $sw }
      'copy' { Box ($cx-10*$s) ($cy-10*$s) (14*$s) (16*$s) 'none' $c 1 $sw;Box ($cx-4*$s) ($cy-4*$s) (14*$s) (16*$s) 'none' $c 1 $sw }
      'save' { Box ($cx-10*$s) ($cy-10*$s) (20*$s) (20*$s) 'none' $c 1 $sw;Box ($cx-5*$s) ($cy-9*$s) (10*$s) (7*$s) 'none' $c 0 $sw;Box ($cx-5*$s) ($cy+3*$s) (10*$s) (7*$s) 'none' $c 0 $sw }
      'more' {foreach($dx in @(-7,0,7)){Oval ($cx+$dx*$s-1.8*$s) ($cy-1.8*$s) (3.6*$s) (3.6*$s) $c} }
      'close' { Stroke ($cx-8*$s) ($cy-8*$s) ($cx+8*$s) ($cy+8*$s) $c $sw;Stroke ($cx+8*$s) ($cy-8*$s) ($cx-8*$s) ($cy+8*$s) $c $sw }
      'drag' {foreach($dx in @(-3,3)){foreach($dy in @(-6,0,6)){Oval ($cx+$dx*$s-1.2*$s) ($cy+$dy*$s-1.2*$s) (2.4*$s) (2.4*$s) $c}} }
      'capture' {foreach($sx in @(-1,1)){foreach($sy in @(-1,1)){Stroke ($cx+$sx*10*$s) ($cy+$sy*4*$s) ($cx+$sx*10*$s) ($cy+$sy*10*$s) $c $sw;Stroke ($cx+$sx*4*$s) ($cy+$sy*10*$s) ($cx+$sx*10*$s) ($cy+$sy*10*$s) $c $sw}} }
      'history' {Oval ($cx-10*$s) ($cy-10*$s) (20*$s) (20*$s) 'none' $c $sw;Stroke $cx ($cy-6*$s) $cx $cy $c $sw;Stroke $cx $cy ($cx+5*$s) ($cy+3*$s) $c $sw }
      'settings' {foreach($dy in @(-7,0,7)){Stroke ($cx-10*$s) ($cy+$dy*$s) ($cx+10*$s) ($cy+$dy*$s) $c $sw};Oval ($cx-6*$s) ($cy-10*$s) (6*$s) (6*$s) '#FFFFFF' $c $sw;Oval ($cx+2*$s) ($cy-3*$s) (6*$s) (6*$s) '#FFFFFF' $c $sw }
    }
}
function Finish-Art($name) {
    $script:svg.Add('</svg>')
    $script:bmp.Save((Join-Path $out "$name.png"),[System.Drawing.Imaging.ImageFormat]::Png)
    [System.IO.File]::WriteAllLines((Join-Path $out "$name.svg"),$script:svg,[System.Text.UTF8Encoding]::new($false))
    $script:g.Dispose();$script:bmp.Dispose()
}
function Heading($title,$subtitle) {
    Box 0 0 1440 960 '#F3F5F8'
    Label $title 48 35 31 '#152132' $true
    Label $subtitle 48 82 18 '#566377'
    Label '整改建议示意 · 尚未实现 · 非实测截图' 950 43 17 '#566377'
}

Begin-Art 960
Heading '选区就绪，常用操作就在手边' '保留已经实现的原位编辑；这一轮只改善工具条的层级、密度与可移动性。'
Box 48 140 1344 648 '#E5EBF2' '#D7DFEA' 16
Box 156 180 1128 370 '#FFFFFF' '#CED8E4' 10
Label '迭代计划' 204 214 25 '#25344A' $true
Label '脱敏示例便笺' 1060 220 16 '#718096'
Stroke 204 266 1228 266 '#E5EAF0' 1
Label '01  选中区域后，直接画框和圈选。' 204 295 21 '#46556A'
Label '02  敏感内容先遮挡，再复制或贴图。' 204 349 21 '#46556A'
Label '03  高级编辑按需打开，不打断快速截图。' 204 403 21 '#46556A'
Box 186 283 624 58 'none' '#E14C54' 3 3
Icon 'arrow' 899 339 '#E14C54' 2.4
Label '先处理重要内容' 950 309 18 '#B23942'
Box 174 194 1062 328 'none' '#2AA799' 0 1.5
foreach($p in @(@(174,194),@(1236,194),@(174,522),@(1236,522))){Box ($p[0]-4) ($p[1]-4) 8 8 '#FFFFFF' '#2AA799' 0 1.5}

Box 196 580 1048 72 '#000000' 'none' 12
Box 192 574 1048 66 '#252D39' '#414C5D' 10
Icon 'drag' 214 607 '#A5B1C2' 1.2
$tools=@('select','rectangle','ellipse','arrow','pen','text','mosaic')
for($i=0;$i-lt$tools.Count;$i++){
    $x=256+$i*46
    if($i-eq1){Box ($x-19) 586 38 42 '#3C495D' 'none' 6}
    Icon $tools[$i] $x 607 '#EEF2F8' 1.05
}
Stroke 566 589 566 625 '#4A5668' 1
Icon 'undo' 594 607 '#E8EDF5' 1.05;Icon 'redo' 638 607 '#7D8A9D' 1.05
Stroke 669 589 669 625 '#4A5668' 1
Icon 'pin' 704 607 '#E8EDF5' 1;Label '贴图' 725 593 20 '#E8EDF5'
Box 782 584 114 46 '#2368E8' 'none' 7
Icon 'copy' 806 607 '#FFFFFF' 0.95;Label '复制' 828 593 20 '#FFFFFF' $true
Icon 'save' 930 607 '#E8EDF5' 1;Label '保存' 952 593 20 '#E8EDF5'
Icon 'more' 1065 607 '#E8EDF5' 1.1
Stroke 1102 590 1102 624 '#4A5668' 1
Icon 'close' 1160 607 '#E8EDF5' 1.05
Label '单行工具条 44 DIP · 常用输出不折叠' 832 539 17 '#566377'

Box 282 657 490 56 '#252D39' '#414C5D' 9
Label '矩形' 300 674 16 '#B7C3D5'
$colors=@('#EF4444','#F59E0B','#22C55E','#3B82F6','#FFFFFF')
for($i=0;$i-lt$colors.Count;$i++){Oval (355+$i*33) 674 22 22 $colors[$i];if($i-eq0){Oval (352+$i*33) 671 28 28 'none' '#F5F7FA' 1}}
Stroke 534 671 534 699 '#4A5668' 1
Label '线宽' 552 673 17 '#DEE6F2'
Box 604 667 76 35 '#303B4C' '#526074' 5
Label '3' 624 673 17 '#FFFFFF';Stroke 658 681 663 686 '#BEC9D8' 1.5;Stroke 663 686 668 681 '#BEC9D8' 1.5
Label 'px' 691 673 16 '#A9B6C8'

Stroke 213 567 213 538 '#738196' 1.5
Label '拖柄移开，露出被挡内容' 106 505 17 '#45566E'
Label '只展示当前工具的属性' 310 732 17 '#45566E'
Stroke 529 720 529 711 '#738196' 1.5
Box 810 669 430 44 '#FFFFFF' '#CBD5E1' 7
Label '悬停提示：复制  Ctrl+C / Enter' 829 680 17 '#34445C'

Label '01' 58 833 19 '#2368E8' $true
Label '选完即编辑' 101 831 22 '#1F2D43' $true
Label '不新增“完成选区”前置步骤。' 101 871 18 '#5C6B80'
Label '02' 513 833 19 '#2368E8' $true
Label '主操作一眼可见' 556 831 22 '#1F2D43' $true
Label '复制唯一强调；贴图、保存常显。' 556 871 18 '#5C6B80'
Label '03' 968 833 19 '#2368E8' $true
Label '边界可用' 1011 831 22 '#1F2D43' $true
Label '小选区、贴边时翻转并限制在屏内。' 1011 871 18 '#5C6B80'
Finish-Art 'proposed-toolbar'

Begin-Art 960
Heading '完整编辑器，让图片成为主体' '原位操作继续留在选区；需要复杂编辑时，再进入这一界面。'
Box 48 146 1344 694 '#FFFFFF' '#CDD6E2' 12
Box 49 147 55 692 '#EDF1F6' 'none' 10
Box 57 164 38 38 '#DDE7F5' 'none' 7;Icon 'capture' 76 183 '#2463B9' 0.9
Icon 'history' 76 246 '#63738B' 0.9;Icon 'pin' 76 299 '#63738B' 0.9
Icon 'mosaic' 76 352 '#63738B' 0.9;Icon 'settings' 76 803 '#63738B' 0.9
Stroke 104 147 104 840 '#D9E0E9' 1
Label '编辑图片' 125 165 20 '#26364C' $true
Box 240 157 112 36 '#2468E8' 'none' 6;Icon 'capture' 259 175 '#FFFFFF' 0.7;Label '新建截图' 276 164 15 '#FFFFFF' $true
Icon 'copy' 387 175 '#40516B' 0.75;Label '复制' 407 165 16 '#34445D'
Icon 'save' 476 175 '#40516B' 0.75;Label '保存' 496 165 16 '#34445D'
Icon 'pin' 567 175 '#40516B' 0.75;Label '贴图' 587 165 16 '#34445D'
Label '示例便笺.png' 1127 166 15 '#6D7D93'
Icon 'more' 1358 175 '#60718A' 0.9
Stroke 104 204 1391 204 '#DEE5EE' 1
Box 105 205 1286 36 '#F8FAFC'
Label '截图与录制选项' 126 214 14 '#4A5D76';Stroke 250 219 255 224 '#65758D' 1.5;Stroke 255 224 260 219 '#65758D' 1.5
Label '保留可编辑原图：关闭' 300 214 14 '#4A5D76'
Label '遮挡内容不保存为可恢复原图' 480 214 14 '#76859B'
Stroke 104 241 1391 241 '#DEE5EE' 1
Box 105 242 52 566 '#FAFBFD'
Stroke 157 242 157 808 '#E0E6EE' 1
$toolKinds=@('select','rectangle','ellipse','arrow','pen','text','mosaic')
for($i=0;$i-lt$toolKinds.Count;$i++){
    $cy=269+$i*48
    if($i-eq1){Box 112 ($cy-18) 38 36 '#E6EEFA' 'none' 6}
    Icon $toolKinds[$i] 131 $cy $(if($i-eq1){'#2468E8'}else{'#64748B'}) 0.8
}
Icon 'more' 131 622 '#64748B' 0.9
Box 158 242 1013 566 '#E9EDF3'
Box 258 302 812 438 '#CAD2DE' 'none' 2
Box 252 296 812 438 '#FFFFFF' '#D6DEE8' 2
Label '本周任务' 306 339 28 '#26374E' $true
Label '用于讨论的脱敏示例' 793 346 16 '#8B98AA'
Stroke 306 394 1006 394 '#E8EDF4' 1
Label '整理会议笔记，标记需要跟进的部分。' 306 426 21 '#53647A'
Label '遮挡联系人信息，再发给协作同事。' 306 488 21 '#53647A'
Label '保留清晰的图片，减少界面对任务的打扰。' 306 550 21 '#53647A'
Box 291 413 594 53 'none' '#E14C54' 2 2.5
foreach($p in @(@(291,413),@(885,413),@(291,466),@(885,466))){Box ($p[0]-3) ($p[1]-3) 6 6 '#FFFFFF' '#5B81B8' 0 1}
Stroke 896 528 961 487 '#E14C54' 3;Stroke 948 487 961 487 '#E14C54' 3;Stroke 961 487 958 500 '#E14C54' 3
Box 304 625 250 34 '#EEF1F6' 'none' 4
Label '联系人：已脱敏示例' 318 632 16 '#7B899E'
Box 1172 242 219 566 '#FBFCFE'
Stroke 1172 242 1172 808 '#DBE3EE' 1
Label '矩形' 1192 267 19 '#2B3C54' $true
Label '仅在工具 / 对象需要时显示' 1192 301 12 '#7A899E'
Stroke 1192 332 1372 332 '#E1E7EF' 1
Label '描边颜色' 1192 350 14 '#61728A'
for($i=0;$i-lt4;$i++){Oval (1192+$i*35) 380 22 22 $colors[$i]}
Box 1192 423 178 34 '#FFFFFF' '#D1DAE6' 5;Box 1204 432 16 16 '#EF4444' 'none' 3;Label '#EF4444' 1230 431 14 '#3C4E68'
Label '线宽' 1192 479 14 '#61728A'
Box 1192 508 178 34 '#FFFFFF' '#D1DAE6' 5;Label '3 px' 1205 516 14 '#3C4E68';Stroke 1346 521 1351 526 '#718199' 1.5;Stroke 1351 526 1356 521 '#718199' 1.5
Label '填充' 1192 566 14 '#61728A';Box 1192 593 178 34 '#FFFFFF' '#D1DAE6' 5;Label '无填充' 1205 600 14 '#3C4E68'
Box 1192 699 178 36 '#FFFFFF' '#D1DAE6' 5;Label '删除所选对象' 1224 708 14 '#52657F'
Stroke 104 808 1391 808 '#DCE3ED' 1
Icon 'undo' 131 823 '#60728C' 0.65;Icon 'redo' 168 823 '#A5AFBE' 0.65
Label '1280 × 720 px' 207 814 13 '#6D7D93'
Label '适应窗口  82%' 745 814 13 '#6D7D93'
Label '3 个标注 · 未保存' 1223 814 13 '#6D7D93'

Label '52 DIP 工具轨' 64 869 20 '#20314B' $true
Label '单列图标；名称放在悬停提示中。' 64 905 17 '#5A6D86'
Label '图片区域优先' 521 869 20 '#20314B' $true
Label '常规尺寸画布高度 ≥60%，大窗目标 ≥70%。' 521 905 17 '#5A6D86'
Label '按需 220 DIP 属性栏' 1002 869 20 '#20314B' $true
Label '无编辑对象时收起，避免空面板。' 1002 905 17 '#5A6D86'
Finish-Art 'proposed-workbench'
