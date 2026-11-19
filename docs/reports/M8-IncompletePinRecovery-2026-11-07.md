# M8：容量和临时读取失败时保留旧贴图

基于`f62114c`，开始工作树干净。实际Windows 11、单屏2560×1440@100%，未使用REA、商业软件反编译或逆向；没有新增第三方依赖。

## 需求→代码→测试

PIN-005/APP-002 → WorkbenchWindow初始化恢复、unrestoredPins、退出失败处理，PinSessionService.Load/IncludeUnreadPins/ReadStoredImage/ConfigureAsync → `StartupPinRecoveryTests.cs`新增四例；PIN-001的计数预算参与同一测试。原有`OneCorruptedPinCannotPreventAnotherValidPinRestoring`用于确认真实损坏仍被隔离，其他有效图继续使用。

## 复现与修复

容量竞争：受控存储门暂停启动读取，期间创建50张小型真实贴图，再释放读取。旧实现的旧图恢复失败只记日志；退出直接关闭所有窗口，旧图从已提交清单消失。`startup-capacity-before.log`、`startup-capacity-loss-before.log`及TRX分别保留窗口关闭和旧ID丢失断言失败。修复后将旧图留在待恢复集合；无法同时保存51张时退出取消、原清单字节不变；主动关闭一张当前图后，保存49张当前图+原旧图，旧ID/PNG内容保留。

文件占用：两张已保存图中用FileShare.None锁住旋转后的第一张，第二张仍正常恢复。旧实现把锁文件按损坏跳过，退出提交单图清单后才在清理旧文件时失败；`startup-locked-before.log`及TRX记录清单字节已经改变。修复后暂时无法读取项保留原generation与元数据，checkpoint先在后台重试，失败发生在提交之前；当前窗口、编辑器和清单保持。

解锁后通过两次强制checkpoint再退出验证：尚未显示的旧图始终加入后续快照，原ID/旋转PNG不变。缓存不依赖已清理的旧generation。另两例验证清除恢复策略后不会复活旧图，以及49张新增图+一张已恢复图+一张待恢复图超过50时拒绝提交；关闭一张新增图后完整保存50张。所有读重试沿用祖先路径、大小、哈希、尺寸验证与取消；聚合数量/像素检查先于解码。

初次实现遇到CS8121：InvalidDataException不是IOException的子类，异常类型模式中多余的排除项不能编译。`startup-retained-after.log`保留此构建失败，未执行测试；移除多余类型模式后继续验证，没有将其计为通过。

方案和明确的恢复时机见[ADR-0066](../ADR/0066-retain-incomplete-pin-restoration.md)。暂时无法读取的图在解除占用后可随checkpoint保存，重启后显示；没有宣称运行中自动补开所有旧窗口。

## 命令和当前结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~StartupCapacityFailureRetainsOldPinUntilACompleteSnapshotFits --logger 'trx;LogFileName=startup-capacity-before.trx' --results-directory artifacts/M8/startup-capacity-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~StartupCapacityFailureRetainsOldPinUntilACompleteSnapshotFits --logger 'trx;LogFileName=startup-capacity-loss-before.trx' --results-directory artifacts/M8/startup-capacity-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~TemporarilyLockedSnapshotSurvivesExitAndSubsequentCheckpoints --logger 'trx;LogFileName=startup-locked-before.trx' --results-directory artifacts/M8/startup-capacity-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~StartupCapacityFailureRetainsOldPinUntilACompleteSnapshotFits|FullyQualifiedName~TemporarilyLockedSnapshotSurvivesExitAndSubsequentCheckpoints|FullyQualifiedName~OneCorruptedPinCannotPreventAnotherValidPinRestoring' --logger 'trx;LogFileName=startup-retained-final-targeted.trx' --results-directory artifacts/M8/startup-capacity-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc51-unit.trx' --results-directory artifacts/M8/rc51-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc51-integration.trx' --results-directory artifacts/M8/rc51-trx
```

专项5 PASS、4秒；随后补充读取错误分类、当前编辑器保留和策略清除计数断言，纳入完整回归。最终构建0警告/0错误、3.92秒（rc51-final-build.log）；单测192 PASS、6秒。完整集成回归673 PASS、1 SKIP，4分3秒；与单测合计865 PASS、1 SKIP，无失败。跳过项仍为隔离窗口站剪贴板，不触碰用户剪贴板、不计作通过。原始日志rc51-unit.log/rc51-integration.log及rc51-trx保留。

## 剩余门禁

真实共享锁已验证；真实ACL变化、磁盘满、系统断电、所有恢复文件同时被损坏、跨设备/物理输入仍未完成。容量测试通过内部存储门控制时序，不假称真实用户以物理操作抢先创建50张窗口。RC47原八小时进程继续独立运行，M8不关闭。

## RC51固定包与正常入口

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.51
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.51-win-x64.zip -OutputDirectory artifacts/M8/rc51-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc51-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-alpha-recovery-package-rc51 -PinOpacity -PinRecovery -SimulateCrash -NoBuild
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc51-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-file-output-package-rc51 -FileOutput -NoBuild
```

固定包`artifacts/packages/SnapFusion-0.8.0-rc.51-win-x64.zip`，155522802字节，SHA256 `2606862AA942F1A760C33A61906BC9DA047C8F0164A983C4987D35EA63290110`。23个包内探针进程全部exit0；21组功能共484项通过，另有性能和短时负载报告，不当作八小时证据。39份许可证哈希匹配，App/worker/recorder三个运行时均来自包内。实际截图按钮到覆盖层P95=156.3007ms，旧采集片段口径P95=143.7791ms；分开记录，均低于200ms，不等同物理热键或剪贴板时延。

正常入口透明变换/周期快照后受控异常恢复102项通过，helper23000 exit0，UTC12:38:24.6370714；指定App41548 exit−1且expectedCrash=true，其余八个App exit0。原生保存/覆盖/锁文件输出失败恢复/编辑撤销重做52项通过，helper16716 exit0，UTC12:38:36.6639933，七个App均exit0。两轮无超时/failure，自有配置归档，默认配置目录恢复不存在。检查存在共同启动基线，不相加充当独立需求数。

新发现的启动容量竞争与快照读取共享锁故障在源码集成测试的真实WorkbenchWindow中注入；上述实包102项是正常恢复链路回归，没有重复注入这两个新场景。52项中的锁文件是输出文件锁，不能冒充快照读取锁。包内文档为打包前快照，本节补充仅写工作区，固定ZIP不改写。

RC50及更早候选包含本轮已确认缺陷，旧结果保留原版本范围；最新本地候选为RC51，仍不代表M8或日用替代验收完成。

最终核验：本轮六个文档的332个本地链接均存在，diff --check通过，RC51 ZIP哈希再次一致。原RC47长测PID40448的启动时间与路径匹配，已运行13466.5174295秒、1320轮、220次worker，outcome=running、failure=null；尚未完成八小时，不作为RC51长测证据。
