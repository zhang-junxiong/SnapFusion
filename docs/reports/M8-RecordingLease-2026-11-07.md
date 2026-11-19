# M8：录制恢复文件占用与重试

基于`fc0c282`，开始工作树干净。实际Windows 11、单屏100%缩放；无REA、商业软件逆向或新增第三方依赖。上一轮为实质进展，本轮继续处理其开放缺陷。

## 需求→代码→测试

REC-002、APP-002、NFR-004 → `RecordingEngine.Code`、`RecordingWindow.ErrorText` → `RecordingRecoveryLockTests.cs`中RecoveryLeaseContentionExplainsRetryAndPreservesFrames两例（GIF/MP4）。决策见[ADR-0068](../ADR/0068-recording-storage-contention-feedback.md)。

## 原间歇性冲突调查

未修改代码，独立运行CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased共12次，每次exit0。日志rc52-recording-exit-repeat-1至12.log及recording-exit-repeat-trx保留。源码确认已等待实际worker退出，恢复租约为FileShare.None；尚未找到RC52首次共享冲突的持有者。12次通过不能关闭这个缺陷，也不覆盖rc52-integration.log的失败。查阅官方进程终止/错误码资料，未使用反编译或猜测性固定睡眠。

## 用户流程缺陷与修复

使用隔离目录生成三帧64×48真实PNG录制日志，启动实际RecordingWindow与录制worker；先加载恢复列表，再以FileShare.None占用该任务.lease，模拟列表展示后被占用的竞争。原实现两例均在可见提示断言失败：提示仅说空间/权限/容量，没有占用或重试指引（recording-lease-red.log/TRX，2 FAIL）。首次新增测试还因返回数组误用Count而编译失败CS1503，recording-lease-before.log保留；改为Length后才执行红测，不把编译失败计作产品失败。

修复按明确的Windows共享/锁冲突HRESULT返回STORAGE_BUSY，提示占用结束后刷新并重试，原始帧保留。两例绿测2 PASS、2秒：真实Failed状态、错误码及可见文案，不泄露路径；失败后离线任务门释放；刷新列表显示使用中并禁用导出；解除占用刷新后同一worker再次成功导出。GIF实际解码三帧，MP4实际读取三个样本时间；原始manifest/PNG/所有初始文件SHA256不变，无遗留编码临时文件。

## 命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
# 以下命令以iteration=1..12分别运行，保存每次独立日志/TRX。
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter FullyQualifiedName~CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased --logger "trx;LogFileName=rc52-recording-exit-repeat-$iteration.trx" --results-directory artifacts/M8/recording-exit-repeat-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~RecoveryLeaseContentionExplainsRetryAndPreservesFrames --logger 'trx;LogFileName=recording-lease-red.trx' --results-directory artifacts/M8/recording-lease-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter FullyQualifiedName~RecoveryLeaseContentionExplainsRetryAndPreservesFrames --logger 'trx;LogFileName=recording-lease-green.trx' --results-directory artifacts/M8/recording-lease-trx
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --logger 'trx;LogFileName=rc53-unit.trx' --results-directory artifacts/M8/rc53-trx
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --logger 'trx;LogFileName=rc53-integration.trx' --results-directory artifacts/M8/rc53-trx
```

构建0警告/0错误、2.16秒；单测192 PASS、6秒。完整集成677 PASS、1 SKIP、3分52秒；合计869 PASS、1 SKIP，无失败。隔离窗口站剪贴板仍跳过，不使用用户剪贴板替代。这证明本轮回归通过，不抹去RC52间歇性失败。实包检查结果见下文。

## 待验与下一步

受控共享锁不证明原间歇性冲突已解决，不等同ACL/磁盘满/断电。新测试通过真实控件事件驱动，不冒充物理输入或外部应用抢锁。Win10、多屏/混合DPI、物理输入与最新候选长稳仍待验。原RC47长测继续独立运行；M8不关闭。原冲突再次出现时优先捕获锁持有者证据，不放宽独占保护或吞掉错误。


## RC53固定包与正常入口

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.53
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.53-win-x64.zip -OutputDirectory artifacts/M8/rc53-package-validation -IncludeM8 -IncludeLanguages
./scripts/Test-NormalStartup.ps1 -Executable artifacts/M8/rc53-package-validation/package/SnapFusion.exe -OutputDirectory artifacts/M8/normal-startup-package-rc53 -NoBuild
```

固定ZIP155534623字节，SHA256 `2290A531B5B8DE49D6DE0BADA987E2EDA9BBD97E39ABE04292AFD710AE238ED5`。23个探针进程全部exit0，21组功能共484项通过；另两组为性能和短时负载，不作八小时证据。39份许可证哈希匹配，三个运行时均来自包内。截图按钮到覆盖层热P95=159.4561ms；旧采集片段热P95=102.4289ms，独立记录，不等同物理热键或剪贴板时延。

正常无参数入口14项通过，helper42024 exit0，UTC13:13:12.2878256；七个App均exit0，无超时/failure；自有配置已归档、默认配置目录恢复不存在。覆盖正常启动、关闭到托盘、第二实例激活/并发激活、正常退出重启。没有把此前RC52的透明恢复102项、原生输出52项冒充本轮重跑。

新增租约占用故障在源码真实窗口/worker集成测试中注入，固定包本轮执行既有录制探针及正常入口检查，未重复注入新增租约竞争。包内文档为打包前快照，最终结果只补充工作区，固定ZIP不改写。

本轮六份文档340个本地链接均存在。原RC47长测PID40448启动时间/路径一致，elapsedLoadSeconds=15147.3655852，outcome=running、failure=null；尚未完成，且不属于RC53长稳证据。
