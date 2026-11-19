# M8：遮挡合成顺序 / RC16

2026-11-07，基于RC15 `096f9e4`。M8继续进行，保持完整目标。

## 改动与追踪

马赛克/模糊直接取样原图，会把先前已遮住的底图颜色重新带回。现取样已合成图层的覆盖区域，缓存包含有序前置内容，支持变更/删除/撤销/重做。保持不透明遮挡、分块降采样和原有预算；透明像素里的不可见RGB不再变成可见颜色。无新增依赖。

| 需求 | 实现 | 测试/证据 |
|---|---|---|
| EDT-001/005、T07/T10 | AnnotationRenderer.Draw/GetPrivacyPatch/缓存 | PrivacyCompositionTests的涂抹后遮挡、重叠顺序、透明RGB及PNG回读 |
| EDT-002、T08 | 前置对象快照参与缓存匹配 | 修改/删除/撤销/重做逐像素结果 |
| EDT-004 | 沿用SourceToOutput外层变换 | 两种遮挡各四个旋转角度与裁剪 |
| NFR内存/性能 | 仅区域临时取样，原32MiB缓存和64Mi像素预算 | 既有预算回归，M4记录自有图首次/缓存耗时；极限区域峰值仍待验 |
| 实际程序/发行 | M4Probe.VerifyPrivacyComposition、Validate-Package.ps1 | RC16要求M4至少44项，新增四项真实Editor.Export检查 |

见[ADR-0031](../ADR/0031-composited-privacy-masks.md)。全部图片自行生成，没有读取真实剪贴板、用户图片或外部桌面内容。

## 命令与结果

Win11 Pro25H2 build26200.9457、2560×1440@100%、SDK10.0.403/runtime10.0.14。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~PrivacyCompositionTests --logger 'trx;LogFileName=PrivacyComposition.trx' --results-directory artifacts/M8/privacy-composition-red
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~PrivacyCompositionTests|FullyQualifiedName~AnnotationTests|FullyQualifiedName~EditorTransformsTests' --logger 'trx;LogFileName=PrivacyComposition.trx' --results-directory artifacts/M8/privacy-composition-fixed
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~PrivacyCompositionTests|FullyQualifiedName~AnnotationTests|FullyQualifiedName~EditorTransformsTests' --logger 'trx;LogFileName=PrivacyComposition.trx' --results-directory artifacts/M8/privacy-composition-final
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/privacy-composition-apphost' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); Write-Output "Owned probe exit=$($probe.ExitCode)"
./scripts/Test.ps1 -NoBuild
```

- 原实现 **8 FAIL/0 PASS**，1秒，privacy-composition-red.log及TRX保留。
- 初步修复联合 **64 PASS**，3秒；补充两项透明RGB用例后 **66 PASS/0 FAIL**，3秒，fixed/final同名日志与TRX。
- 构建 **0警告/0错误**，1.60秒，privacy-composition-build.log。
- 首次实际程序 **exit1**：新增四项遮挡检查均true，后续旧输出检查在新Editor未完成布局时抛InvalidOperationException，报告privacy-composition-apphost/m4-probe.json保留。已补充Dispatcher布局等待，等待后续验证。
- 首次程序中的1000×360自有图、两层800×250遮挡测得首次45.4172ms、缓存15.6052ms；只是单次指定输入的合成成本，不是完整热路径、P95或极限内存证据。
- 首次完整回归Unit165 PASS、Integration344 PASS/1 FAIL/1 SKIP（2分16秒）：同一应用探针布局准备失败；日志和TRX保留在privacy-composition-full，不计作通过。
- 在新增诊断后等待Dispatcher完成布局，最终构建 **0警告/0错误**，1.93秒，privacy-composition-final-build.log；实际App **exit0、44项true、passed=true**，privacy-composition-final-apphost/m4-probe.json。指定输入首次/缓存耗时46.1194/15.7881ms。
- 最终完整 **510 PASS+1 SKIP**：Unit165 PASS、Integration345 PASS/0 FAIL/1 SKIP（2分28秒），日志与两份TRX独立保存在artifacts/M8/privacy-composition-final-full。唯一跳过仍为隔离剪贴板窗口站不可用，不计通过；RC16实包已验证，见下。

```powershell
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/privacy-composition-final-apphost' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); Write-Output "Owned probe exit=$($probe.ExitCode)"
./scripts/Test.ps1 -NoBuild
```

## 待人工验证

用自有文字/颜色图先涂抹完全盖住，再叠加马赛克/模糊，保存、复制、贴图均应保留已遮挡状态；改变下层遮挡颜色、删除、撤销、重做时结果应一致。测试两层重叠、裁剪和旋转后再导出，检查未选区域和原图不变。真正敏感内容应使用不透明涂抹；马赛克/模糊不保证信息不可推断。仍需真实输入、Win10、多DPI、常用粘贴应用、大图峰值和长时编辑验证。

## RC16实际解压包

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.16
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.16-win-x64.zip -OutputDirectory artifacts/M8/rc16-package-validation -IncludeM8 -IncludeLanguages
```

两条命令exit0。ZIP **155,103,287 bytes**，SHA256 `7604D0D979081457457960F3241EEF71F031314BC387E0620442DFD4F27E1725`。日志artifacts/M8/rc16-publish.log、rc16-package-validation.log，汇总rc16-package-validation/validation.json。清除SDK查找环境并限制PATH后，实际包十组功能 **176 PASS**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/管理分别19/11/21/44/10/11/5/17/19/19，各组exit0。39份许可哈希一致，三个包内coreclr运行时已观察。没有新增依赖。

30热样本采集至覆盖层呈现P95 **150.0574ms**，含80ms准备等待，不是完整全局热键至剪贴板口径。包内指定遮挡合成首次48.6074ms、缓存22.3257ms，只是1000×360图上两层800×250区域的单次结果。6秒短负载通过并释放所有窗口，eightHourEvidence=false，不计入176功能项或8小时证据。包内文档是打包时快照，最终验证数据以本仓库报告为准，不为回填结果改写已验证ZIP。

08:49:37 +08:00原固定8小时进程仍running，负载14280.40秒、1390周期、232次worker、20贴图；PID38900与04:50:35启动时间匹配且仍响应。运行树不含RC16改动，不能作RC16长稳。M8继续，下一步继续核心失败路径与稳定性；Win10、多屏DPI、真实输入/剪贴板、清洁系统及极限区域峰值仍待验。
