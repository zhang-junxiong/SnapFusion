# M8 贴图镜像方向修复

日期：2026-11-07；前序源码提交`0fb68c4`。前一目标轮次为实质进展：RC3语言切换与包验证已交付。本轮继续实现完整日用目标，M8未完成。

## 缺陷与修改

PIN-004的“水平镜像”原来作用于原图坐标，旋转90°/270°后变成当前画面的上下翻转。以六个独立颜色的3×2图案、四种旋转角度和手工期望像素复现：修复前2 PASS/2 FAIL。代码现在在切换镜像位时反转标准化旋转角，使操作始终左右翻转当前画面。方案见ADR-0020；未新增依赖、未改快照格式或核心预算。

测试通过真实菜单事件验证显示变换、复制回调、PNG编码后独立解码、原图不变；再检查镜像后的顺时针旋转、双镜像和四次旋转。复制回调只接收内存图像，不接触系统剪贴板。布局恢复仍保存最终PNG，既有恢复用例核对回读像素、透明度、显隐与安全穿透状态。

## 命令与证据

项目根设置`$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path`；下列`dotnet`实际均调用`.tools/dotnet/dotnet.exe`。

```powershell
dotnet test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~HorizontalMirrorMenuFlipsTheCurrentlyDisplayedImageAndBothExports' --logger 'trx;LogFileName=MirrorBefore.trx' --results-directory artifacts/M8/pin-mirror-before
dotnet test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~PinWindowTests|FullyQualifiedName~PersistenceIntegrationTests|FullyQualifiedName~PinInteractionProbeTests|FullyQualifiedName~PinResourceIsolationTests' --logger 'trx;LogFileName=PinMirrorAfter.trx' --results-directory artifacts/M8/pin-mirror-after
dotnet build SnapFusion.slnx -c Release -v quiet
./scripts/Test.ps1 -NoBuild
```

首条修复前exit1，2 PASS/2 FAIL，原TRX和`pin-mirror-before.log`保留；第二条修复后exit0，**33 PASS/0 FAIL/0 SKIP**，45秒，证据`pin-mirror-after/PinMirrorAfter.trx`及同名日志。随后补充镜像后旋转断言与包探针，最终构建0警告0错误，Unit165 PASS、Integration223 PASS/1 SKIP/0 FAIL，共388 PASS+1 SKIP，集成耗时1分50秒；日志及两份TRX位于`artifacts/M8/pin-mirror-full`。唯一SKIP仍是隔离窗口站剪贴板测试，未改为通过。

## 尚未验收

Win10、多屏DPI、物理鼠标全流程、外部剪贴板、干净系统仍待执行。原固定8小时进程PID38900仍存活并响应，起点未改变；该测试不包含本次修复，也不表示8小时录制稳定性。RC3含旧镜像缺陷；RC4包验证结果见下文，范围内通过不等于完整FR或M8验收。

## RC4 独立解压验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.4
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.4-win-x64.zip -OutputDirectory artifacts/M8/rc4-package-validation -IncludeM8 -IncludeLanguages
```

两个命令exit0；日志`artifacts/M8/rc4-publish.log`、`rc4-package-validation.log`，机器可读清单`rc4-package-validation/validation.json`。ZIP **154,993,157 bytes**，SHA256 **`DE72B79D3B572BA0BD4352AF2D8237E0D7AB92CB9DAD24D4D26374771CC07BF9`**。旧RC1–RC3均未覆盖。

清除开发SDK环境变量并限定PATH后，实际解压包九组功能探针共**121 PASS**：M7/M6/M5/M4/M3/基础/单实例/语言/贴图分别17/11/21/14/10/11/5/17/15，基础另有1项SEPARATE_PROBE不计通过。39份许可证文件与源码哈希一致，App、worker、recorder实际加载的3份coreclr.dll全部位于该解压包内。没有新增第三方依赖。RC4验证脚本将贴图探针最低检查数提高到15，仍允许验证旧RC3的13项。

包内`pin-interaction/report.json`明确包含旋转后水平镜像完整像素正确、关闭后HWND及显示面积额度释放两项新增检查；原跨进程命中/穿透/恢复13项也通过。夹具未获得系统前台，前台保持检查观察的是已有前台HWND，不声称键盘焦点或物理点击已验收。

性能探针30热样本，采集至覆盖层呈现P95 **150.0938 ms**，含80ms准备等待；不是全局热键或截图到剪贴板的端到端耗时。6秒短负载passed、窗口释放，`eightHourEvidence=false`。查看包内`languages/owned-language-ui.png`确认标题、控件、真实德语结果和底部状态完整可见；RC3的诊断裁切问题在RC4已修正。

06:14:54 +08:00原长测仍running，负载4997.71秒、487周期、82次worker、20张贴图，尚非8小时；未重启或替换运行树。文档是打包时快照，包后结论以仓库本报告为准。
