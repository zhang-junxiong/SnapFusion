# M8：Win32 光标合成 PoC 与动画反例

2026-11-08，源码基线 `282bab6`，产品仍为RC60。仅新增测试内PoC，未修改产品或重发安装包；M8-REC-CURSOR-003未修复。

## 实测结论

本机Windows 11 Pro 25H2/build26200.9457、RTX5060Ti、2560×1440@100%。REC-001/002 → 产品WgcCapture（未变）→ 测试内CursorRasterPoc/RecordingCursorRasterPocTests。公开Win32调用，无新增第三方依赖、无商业软件分析。

- 窗口和区域各8个WGC关闭光标会话，直接使用各自第一个原生帧；合成当前静态箭头后均402个光标像素，与开启原生光标的参考帧RGB完全一致，背景像素未变。最终参考窗口仅1帧，区域12帧，不能假定静止窗口总有第二帧。
- 自制32×32光标、热点(2,3)，常规/负坐标/右下裁边共6例。逐像素验证透明、黑、白、AND/XOR反色及半透明红/黑；输入未改，不透明输出alpha为255。单色GDI路径确会清掉部分alpha，PoC显式恢复。静态借用句柄直接绘制与CopyIcon副本结果相同。
- 500次交替创建/绘制/释放自制光标、DIB和DC：112.674ms，GDI 4→4，USER 2→2。只是小图资源循环，不能外推录制性能。
- **动画反例**：LoadCursorW(IDC_WAIT)借用系统共享等待光标，不设置系统光标。DrawIconEx逐步索引0..20，直接绘制得到21个不同像素哈希；每次CopyIcon后绘制只有1个不同哈希。直接索引21返回错误87。归档21对PNG，目视第7帧直接绘制与副本确实不同。这个结果仅描述本机当前光标，不是所有主题的固定帧数。
- GetCursorInfo前后位置/句柄/可见状态一致，没有移动真实指针或注入全局输入。WGC仅归档自有320×200夹具，整屏临时缓冲及DIB使用后清零；动画PNG是合成背景。

因此拒绝把CopyIcon+DrawIconEx(step=0)作为产品修复：会冻结本机动画；直接借用句柄并不能解决当前动画步骤/时间同步问题。移动窗口、遮挡、混合DPI和缩放也尚未验证。详见ADR-0078。

## 实际命令与结果

以下均在项目根执行；PoC证据目录须不存在。日志和TRX保留在artifacts/M8。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=cursor-raster-unit.trx' --results-directory artifacts/M8/cursor-raster-trx
$env:SNAPFUSION_CURSOR_RASTER_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/cursor-raster-final'
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --filter FullyQualifiedName~Win32CursorRasterPoc --logger 'trx;LogFileName=cursor-raster-final.trx' --results-directory artifacts/M8/cursor-raster-trx
```

最终构建0警告/0错误，4.40秒；单测202 PASS/7秒；PoC 10 PASS/2秒，均exit0。动画用例PASS表示完成特性观测及资源/全局状态检查，**不表示支持动画**。原生WGC PoC仅显式设置证据变量时运行，无变量2 SKIP；纯合成与只读动画用例默认执行。

```powershell
Remove-Item Env:SNAPFUSION_CURSOR_RASTER_EVIDENCE -ErrorAction SilentlyContinue
Remove-Item Env:SNAPFUSION_CURSOR_STARTUP_EVIDENCE -ErrorAction SilentlyContinue
$env:SNAPFUSION_CURSOR_EVIDENCE=Join-Path (Get-Location) 'artifacts/M8/cursor-raster-product'
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~CursorOptionChangesOnlyCursorPixelsInActualRecording|FullyQualifiedName~RawWgcCursorFramesSurviveWindowRegionAndSessionSwitches|FullyQualifiedName~Win32CursorRasterPoc' --logger 'trx;LogFileName=cursor-raster-product.trx' --results-directory artifacts/M8/cursor-raster-trx
```

10 PASS/4 SKIP，12秒，exit0：成品窗口/区域录制两例含实际GIF/MP4导出，另8例纯合成/资源/动画观测通过；四个显式原生诊断跳过。不撤销RC60完整回归的缺光标失败，不是新完整回归。

## 保留失败与纠正

| 日志/TRX名（cursor-raster前缀） | 实际结果 | 原因/后续 |
|---|---|---|
| poc | 0 PASS/2 FAIL | 夹具出现前的文本光标变为箭头；比较时机错误，改为参考帧采样时的句柄 |
| reference-state | 2 PASS | 窗口/区域16首帧静态合成精确匹配 |
| shapes | 6 PASS/2 FAIL | 自制半透明红用了R128/A128，却期望半透明满红；实际亮度少64 |
| direct | 4 PASS/2 FAIL | 借用与复制结果相同，排除CopyIcon造成该静态亮度差异 |
| alpha-corrected | 7 PASS | 自制输入改为R255/A128，仍使用原半透明满红预期；直接/复制静态相同，发现动画差异 |
| build | 编译失败 | 新增PNG编码调用缺少测试取消令牌，xUnit1051两处；补充令牌后final构建成功 |
| final | 10 PASS | 最终PoC与动画成对PNG归档，见上 |
| product | 10 PASS/4 SKIP | 默认产品相关专项，无诊断环境变量 |

`cursor-raster-evidence-hashes.json`保存本轮日志、TRX、PNG及导出文件的SHA256。未改变像素阈值、未修改产品断言、未将失败换成成功记录。

## 公开依据与后续

[DrawIconEx](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-drawiconex)要求调用者指定动画帧索引，并规定alpha与AND/XOR绘制行为。[CopyIcon](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-copyicon)提供副本所有权及DestroyIcon释放规则；没有据此推断它保留动画，动画退化由上述实测证据支持。[GetIconInfo](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-geticoninfo)返回的mask/color位图由调用者删除。[CreateIconIndirect](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-createiconindirect)复制输入位图；本报告中的输入alpha结论来自自制夹具像素验证，不扩展成未查证的平台格式保证。

继续保留当前原生WGC光标路径和缺陷；后续若探索公开DXGI指针元数据，先验证动画/时间、窗口遮挡与移动、DPI、资源预算，再决定是否引入。不得任意丢首帧或叠加双光标。Windows10、其他GPU/主题、混合DPI、真实移动指针和动画时序仍待验证。当前转回截图核心验证，录制PoC不占用核心进程。
