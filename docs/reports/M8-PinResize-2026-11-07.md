# M8：大图贴图减少重复尺寸调整（RC22）

2026-11-07，基于RC21 `2f2437e`，修改前工作树干净。本轮为剖析与实现进展。Windows11 Pro25H2 build26200.9457、2560×1440@100%、RTX5060Ti、64GB，SDK10.0.403/runtime10.0.14；未测试真实Win10、8K或混合DPI。

## 改动与追踪

PIN-002/004/006、NFR-001/002 → PinWindow.SetBounds改为一次SetWindowPos；预算前置与原图、高质量渲染、锚点不变。PinWindowTests新增两例尺寸消息和几何同步测试。PinCapacityProbe增加缩放/透明度分项计时、显示器枚举计时、三批消息检查；Validate-Package从RC22起要求20项大图检查。见[ADR-0037](../ADR/0037-single-native-pin-resize.md)。

依据为[微软WPF v10源码](https://raw.githubusercontent.com/dotnet/wpf/v10.0.0/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Window.cs)的WmSizeChanged及宽高回调和[SetWindowPos文档](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos)。公开源码标明MIT，仅查阅，无新增依赖；没有REA、商业软件反编译或逆向。

## 命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build src/SnapFusion.App/SnapFusion.App.csproj -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~PinManagementTests|FullyQualifiedName~PinSessionTests' --logger 'trx;LogFileName=targeted.trx' --results-directory artifacts/M8/pin-resize-targeted
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
Start-Process -FilePath src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--pin-capacity','artifacts/M8/pin-resize-final' -WindowStyle Hidden -PassThru
./scripts/Test.ps1 -NoBuild
```

所有证据位于artifacts/M8。相同程序命令依次使用独立目录pin-resize-baseline、pin-resize-native、pin-resize-profile、pin-resize-nocopy、pin-resize-final，实际等待各进程退出后继续，全部exit0。最终pin-resize-final-build.log：exit0、0警告/0错误、2.14秒。

定向 **38 PASS / 0 FAIL / 0 SKIP**，17秒，pin-resize-targeted.log及独立targeted.trx保留。最终真实App **20/20 true、passed=true**，三批满6400万来源像素的预算、窗口关闭、弱引用释放继续通过，每张图仅一次WM_SIZE且WPF尺寸同步。完整回归 **565 PASS / 0 FAIL / 1 SKIP**：Unit179 PASS（4秒），Integration386 PASS+1 SKIP（387总数，2分31秒）；命令exit0，pin-resize-full.log及pin-resize-full目录独立TRX保留。隔离剪贴板测试仍SKIP，未操作用户剪贴板。实包已验证，见下。

## 对照剖析

以下为SetZoom(当前×.9)的API样本P95，三批样本数2、2、20；不是连续鼠标或最终呈现P95。

| 独立证据目录/方案 | 两张超大图首批 ms | 两张超大图重复 ms | 20张大图 ms |
|---|---:|---:|---:|
| pin-resize-baseline：RC21路径，仅加分项计时 | 189.3090 | 197.6156 | 98.4758 |
| pin-resize-native：一次原生调整 | 150.4476 | 132.2662 | 77.6880 |
| pin-resize-profile：增加显示器查询诊断 | 141.2898 | 124.9632 | 70.8257 |
| pin-resize-nocopy：未保留的NOCOPYBITS实验 | 134.1816 | 122.2668 | 66.4127 |
| pin-resize-final：最终方案，无NOCOPYBITS，含消息检查 | 123.3457 | 121.9007 | 66.0826 |

透明度属性设置返回很快，不等于DWM最终效果延迟。五次显示器枚举0.0289/0.0446/0.0155/0.0051/0.0045ms，排除其为本次主要阻塞点。一次提交减少额外尺寸变更，但最终样本仍约66–123ms，不能声称真实滚轮无卡顿。不同轮次存在缓存/机器状态影响，NOCOPYBITS微小差别不足以证明额外收益，已撤回；报告保留，没有放宽门槛。

## 剩余工作

原生分层窗口仍同步调整，最大图绘制/尺寸变化仍占用UI线程，内存回落未解决。后续研究绘制和连续滚轮合并，保留最终画质。真实混合DPI、长图跨屏、隐藏/恢复、20张复杂图连续鼠标交互和当前候选长稳仍待验。

用户验证用自有图：固定鼠标位置连续缩放，核对锚点；旋转长图后缩放、跨屏、隐藏/恢复、原始大小及布局恢复；超过显示面积预算时保留旧窗口。不要使用敏感屏幕或剪贴板内容。M8与完整FR保持开放。

记录：一次批量文档写入命令被自动策略拒绝（仅返回blocked by policy，无具体原因），命令未执行；改用文件编辑工具成功完成，不影响构建或测试。

## RC22实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.22
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.22-win-x64.zip -OutputDirectory artifacts/M8/rc22-package-validation -IncludeM8 -IncludeLanguages
```

两命令exit0，日志rc22-publish.log / rc22-package-validation.log，validation.json及各组报告保留。ZIP **155,185,806 bytes**，SHA256 **26F7E491F2FF028F262A167208809B6FC3A2E760D55ED05419085062D32F3097**。ZIP内文档为构建时快照，本报告补齐包后验证；不修改已验证ZIP。

十四组 **220项通过**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理/后台预览/异步输出/后台导入/大图容量＝19/11/21/44/10/11/5/17/19/19/6/9/9/20。39许可证文件哈希一致，三个coreclr均从包内加载；验证时清空DOTNET_ROOT/X64并限制PATH。

实包大图20项均true，三批缩放API样本P95为 **137.6947 / 137.2564 / 69.5312ms**；透明度属性设置P95为0.2872/0.0343/0.0157ms。所有24张实际窗口缩放仅一次WM_SIZE且WPF尺寸回写一致；来源/显示预算、关闭和弱引用检查继续通过。不同轮次缓存与机器状态会影响数值，不把降低的指定输入样本泛化为端到端用户体验达标。

实包30热样本覆盖层P95 **150.0687ms**、采集P95 111.0835ms（含80ms准备，不含全局热键/工作台隐藏/真实剪贴板）；6.2514秒短时负载passed、eightHourEvidence=false。

10:24:41核对固定M7长测PID38900存活、Responding=true；报告负载19984.6733秒、1945轮、325次worker、20贴图，running/eightHourEvidence=false。它没有RC22代码，不能作为当前候选长稳，保持运行。大图同步耗时、内存回落、真实设备与输入门禁仍开放，M8不关闭。
