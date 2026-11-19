# G03 原 Codex 验收记录（2026-11-08）

**后续调度更新（2026-11-08，用户授权）：现改为G04至G11连续开发，最后统一验收，见[连续开发任务卡](../../tasks/Handoff-G04-G11.md)。下文“仅放行G04/G05锁定”保留为当时验收决定，调度已被本次授权替代；测试证据、限定范围及所有开放问题保持不变。**

**G03限定范围验收通过，仅放行G04；G04完成必须停等原Codex验收，G05及后续仍锁定。完整FR、完整回归全绿与发布门禁均未通过。**

送验 HEAD：`57dc5ff7845977338d4d708383035a677f40b50f`；测试提交`ad73693`，接手基线`f8bd587`。开始时工作树仅`?? deliverables/`，未覆盖用户修改。验收测试修复提交`49be068`；产品源代码与送验相同，不打包、不改版本、不覆盖RC60 ZIP、不push/merge。

在本机真实 Windows 11 build26200 / 单屏2560×1440、100% / .NET SDK10.0.403实际执行。使用自有合成图、窗口消息、WPF路由事件和命令；不是物理鼠标/真实IME测试。没有REA/商业逆向、新依赖、真实剪贴板内容读写或上传。

## 1. 原送验核验

已独立解析`artifacts/handoff/G03/dev-20261108-01/`原TRX/JSON，确认新增29 PASS，专项436 PASS/1 SKIP，单测202 PASS，完整集成817 PASS/1 FAIL/5 SKIP（823总计）；保存框52个检查全true，正常探针归档且默认配置目录运行后不存在。输出性能13项全true，但复制写入器被拦截；不将其1.11s复制准备时间当实际系统剪贴板耗时或P95。隔离剪贴板报告明确failed、nativeError=183，不能用空checks的all=true解释为通过。

## 2. 发现与必要修复

| 项目 | 原证据不足 | 验收处理 |
|---|---|---|
| 隐私等待超时 | PumpUntil接收timeout却从未检查，条件不成立可永久停在DispatcherFrame | 到时停止泵循环；新增永不成立条件的失败路径验证，finally停止计时器 |
| 旧帧时序 | Thread.Sleep(100)猜测旧绘制已完成，未确认旧UI提交被处理 | 通过RasterSlot释放确认旧绘制已发布；不泵UI直到新遮挡提交。等待旧PreviewReady完成且第二帧仍被门闩阻挡，才检查占位；最后释放第二帧并比对当前导出 |
| 隐私覆盖区域与清理 | 原来只看1个占位点和小片区域，失败分支缺释放保障 | 核对画布内部288×208区域占位及最终像素、无预览错误；finally释放门闩、取消预览并等待渲染槽释放。不声称验证了画布边缘/选择装饰 |
| 标注样式与撤销入口 | 样式直接Document.Replace，删除/撤销/重做直接模型调用，手工Select(null)排除控件同步影响 | 写入真实颜色/线宽/字号控件，经Enter路由事件提交；删除/撤销/重做走ApplicationCommands及CanExecute，保留选中状态；每步几何和像素比较继续保留 |
| STA清理 | 新增标注测试在完成Task后未等线程退出 | finally Join，确保窗口关闭和Dispatcher退出后再进行其他桌面测试 |

18个变换用例的**初始对象仍由模型构造**，移动/缩放走自有HWND原生消息，样式走控件事件，删除/撤销/重做走命令路由；不冒充九类工具物理创建闭环。创建及文字对话框另由既有Annotation/EditorNativeGesture/NativeText测试提供有限范围证据。快速释放/Esc/WM_CANCELMODE九例保留既有捕获中断语义：可能取消或提交有效最后位置，不把两种结果都称为“已取消”。

没有发现必须修改产品实现的新缺陷。本轮修改为测试质量与验收证据补强；真实IME/物理输入仍未完成，不能由此宣称完整编辑流程已验收。

## 3. 隐私测试的反向验证

临时只移除`EditorSurface.PreparePreviewAsync`成功提交分支的`requested/key + generation`校验，模拟旧绘制错误提交；定向测试实际1 FAIL/0 PASS/0 SKIP，错误明确为占位BGRA `[79,79,47,255]` 与旧图 `[20,85,98,255]` 不同。原始记录在`artifacts/handoff/G03/reviewer-20261108/mutation/`。

故障注入后立即还原源码，确认`git diff -- src`为空，再完整重建；故障注入不提交、不进入交付。正常产品下测试通过。这是目标回归的负面对照，不是实际发生的产品隐私泄露。设计与证据已追加 ADR-0033。

## 4. 需求→代码→测试与边界

| 需求 | 实现 | 证据 | 边界 |
|---|---|---|---|
| EDT-001 | EditorSurface、AnnotationDocument、AnnotationRenderer、AnnotationLayout | 九类标注矩阵、AnnotationTests、NativeGesture/NativeText | 矩阵初始构造为模型；文字/编号属于EDT-001，不误记成EDT-004 |
| EDT-002 | EditorView、EditorSurface、AnnotationDocument | 18组变换下真实移动/缩放、控件样式、命令删除/撤销/重做、9组中断；既有十次撤销/重做 | 窗口消息与命令事件不等于物理键鼠 |
| EDT-003 | ImageTransfer、WorkbenchWindow、HistoryWindow | 透明PNG真实落盘回读、保存框/覆盖/占用重试、源保护 | T09/实际粘贴/P95未验；WebP沿编码器支持条件，不把未提供入口称实现 |
| EDT-004 | EditorView、ImagePresentation、EditorTransforms | 裁剪/四旋转/缩放/边距、涂抹/放大相关测试 | 组合自动化范围，不是全硬件矩阵 |
| EDT-005 | AnnotationRenderer、AnnotationPreviewRenderer、EditorSurface | 隐私合成、旧帧负对照、最终像素、历史可编辑选择 | 预览比较仅明确内部区域；没有真实敏感内容 |
| T07/T08/T10/T23 | 上述及持久化/设置 | 既有撤销、遮挡、保存失败、敏感模式/关闭历史磁盘测试 | 专项不等于完整FR/发布门禁 |
| T09、CAP-008、剪贴板P95 | ClipboardProbe、ImageTransfer、CopyText | 探针隔离失败如实SKIP | PNG/位图粘贴、外部图→贴图、HEX/RGB系统复制、实际写入性能均未测 |

## 5. 必须保留的待验步骤

1. 专用测试账户或虚拟机里验证真实剪贴板PNG/位图往返、画图/文档/聊天输入框粘贴（不发送）、外部图到贴图、HEX/RGB到记事本；记录应用版本、尺寸、alpha和字符串。隔离窗口站失败不证明所有专用会话都不可测，也不能据此覆盖当前用户剪贴板。
2. 以实际截图入口至系统剪贴板写入完成测P50/P95/P99，包含必要合成；记录冷/热样本数、尺寸、失败/取消与平台。目标P95≤300ms仍开放，输出性能探针的拦截写入不能替代。
3. 真实中文IME候选/组合输入、换行/确认/取消/Esc，物理鼠标拖动/双击/快速释放/Alt+Tab中断；多DPI/多屏/Win10归G09。未安装/更改用户输入法。
4. 真实权限、磁盘满、网络盘故障在自有专用环境验证，不对用户系统盘/目录制造破坏。现有锁定目标与目录目标不能声称所有不可写情形已覆盖。
5. G07B租约冲突、G07A首帧光标与区域背景偏差/指针前提，CAP-004阴影/透明子窗/非矩形，G09平台、G10固定版本长稳、G11发布保持开放；某次录制光标通过不关闭既有失败。

## 6. 保存与输出证据口径

审查了 StartupProbe/FileOutput.cs：打开实际系统保存对话框，UI Automation设置文件名、调用自有按钮/确认框；取消检查不存在输出，覆盖拒绝比对哨兵字节，锁定目标禁止替换并检查旧文件/错误提示/临时文件，再释放锁重试。探针不是直接调用保存服务，但也不是物理鼠标点击。

PNG按完整BGRA逐字节校验；**JPEG使用RGB平均绝对误差<15及编码器/尺寸检查，不是无损逐字节一致**。原送验“PNG/JPEG内容逐像素”的笼统表述以此修正。透明PNG测试保留各alpha及alpha=0下RGB的原字节，原始图与遮挡后导出语义保持区分。

正常入口探针自身会拒绝已有默认配置/已有实例，创建带所有权标记的测试配置并归档；验收执行前也已检查默认配置不存在。若执行前提改变，必须记录未运行，不能移动或覆盖用户配置来制造通过。

## 7. 验收人独立复跑结果

最终测试代码 HEAD：`49be0685aa4c2879a1a0605280c927e336331a66`。随后提交仅更新验收文档。证据根 `artifacts/handoff/G03/reviewer-20261108/`；原送验证据保留。

| 检查 | 真实结果 | 退出码 |
|---|---|---|
| 完整Release构建 | 0警告 / 0错误，4.17秒 | 0 |
| 单测 | 202 PASS / 0 FAIL / 0 SKIP | 0 |
| G03专项 | 437 PASS / 0 FAIL / 1 SKIP，共438，1分5秒 | 0 |
| 完整集成 | 818 PASS / 1 FAIL / 5 SKIP，共824，6分24秒 | 1 |
| 本轮新增/补强测试子集 | 30 PASS / 0 FAIL / 0 SKIP，专项与完整集成中均通过 | 0 |
| 正常入口真实保存框探针 | 52/52检查为true，failure=null，归档成功，运行后默认配置不存在 | 0 |
| 临时移除旧帧提交校验的负面对照 | 0 PASS / 1 FAIL，符合预期；源码已还原并重建 | 1（预期） |

唯一完整集成失败为 `RecordingWorkerTests.CoreCapturePauseTimeoutPublishesFailureBeforeTheBlockedQueueIsReleased`，IOException租约共享冲突；TRX原始异常路径 `C:/Users/14852/AppData/Local/Temp/SnapFusion-recording-test-9c85b6dac8f94d89aa8a849c2bf3def3/jobs/18b7a29e082740e299012dad8ac393fd/.lease`。这不是通过，不删除/重试掩盖失败，G07B保持开放。

5个SKIP分别为T09隔离剪贴板1例、原生WGC光标诊断2例、Win32光标栅格诊断2例。此前G02的6个贴图滚轮和区域录制光标相关未通过用例本次通过，但不能据单次回归关闭G07或物理输入门禁。

保存探针实际使用的exe SHA256：`08917D97DC510E2144B040694F03F5132EC7C32ECCE082D4E1027B4F5F9BAF36`；`physicalInputUsed=false`。执行结束没有运行中的SnapFusion或testhost进程。没有实际剪贴板/中文IME/物理输入验证；性能探针13项仅审查原报告，不冒充本轮重测或实际剪贴板P95。

## 8. 真实命令与证据索引

以下在项目根执行，终端输出分别保存为 `final/build.log`、`targeted.log`、`unit.log`、`integration.log`、`save-probe.log`，退出码见 `final/exit-codes.txt`：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
$r='artifacts/handoff/G03/reviewer-20261108/final'
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~AnnotationTests|FullyQualifiedName~EditorTransformsTests|FullyQualifiedName~EditorNativeGestureTests|FullyQualifiedName~EditorKeyboardGeometryTests|FullyQualifiedName~AsyncOutputTests|FullyQualifiedName~PrivacyCompositionTests|FullyQualifiedName~PrivacyPerformanceTests|FullyQualifiedName~ImageExportTests|FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~PersistenceIntegrationTests|FullyQualifiedName~ClipboardProbeTests|FullyQualifiedName~EditorAnnotationTransformTests' --logger 'trx;LogFileName=targeted.trx' --results-directory $r
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=unit.trx' --results-directory $r
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --no-restore --logger 'trx;LogFileName=integration.trx' --results-directory $r
& tests/SnapFusion.StartupProbe/bin/Release/net10.0-windows/SnapFusion.StartupProbe.exe src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe artifacts/handoff/G03/reviewer-20261108/save-probe --file-output
```

初次补强测试使用同一集成项目 `dotnet test -c Release --no-restore`（含构建），filter为 `FullyQualifiedName~EditorAnnotationTransformTests|FullyQualifiedName~StaleAsyncPreviewFrame|FullyQualifiedName~PreviewWaitStops|FullyQualifiedName~SavePngPreservesEveryAlphaByte`，结果 `targeted/new-tests.trx`。故障注入阶段同样含构建，filter为 `FullyQualifiedName~StaleAsyncPreviewFrame`，结果 `mutation/stale-guard-disabled.trx`；仅该阶段故意预期失败。

`review-summary.json`保存独立解析的计数、失败/SKIP、30例子集和保存框明细。`evidence-manifest.json`列出38个原始产物的路径、字节数和SHA256；清单自身SHA256：`c88656cc99b27f8d0d3596fa5e2108f7cf52a3c58a0003b6fe2ebd354d1d6355`。产物为本机文件，不保证随Git克隆携带。验收后检查 `git diff 57dc5ff --name-only -- src` 为空，`git -c core.safecrlf=false diff --check`通过。

## 9. 书面裁定与下一阶段

**G03限定范围验收通过，现明确授权后续Agent仅开发G04。** 理由：编辑/隐私/保存的本阶段证据经补强并独立复跑成立，未发现必须修改产品的新缺陷；完整集成的租约问题已明确归入G07B，没有以它通过为前提放行G04。此裁定不是完整EDT-003、全部FR、真实IME/T09/CAP-008/实际剪贴板P95或发布验收通过。

接手必须从包含`49be068`和本次最终验收文档的最新HEAD继续，不能用送验`57dc5ff`覆盖。先读[开发接手计划](../DEVELOPMENT_HANDOFF.md)和[G04任务卡](../../tasks/Handoff-G04.md)，保留所有失败、跳过与待验项；G04完成写“G04待原Codex验收，已停止，未进入G05”，提交真实证据后停等。G05及后续未获授权。
