# M8：旧编辑文档事件隔离 / RC11

2026-11-07，基于RC10 `46e5970`。上一目标轮次已交付真实修复与验证包，属于有效进展；本轮继续核心输出与历史可靠性，M8不缩减范围。

## 实现和追踪

旧编辑器的延迟属性应用仍能触发工作台当前版本/历史失效逻辑，导致新图历史丢失或错误提示尚未保存。SetImage改用可解除的具名事件处理器，先解除旧订阅，并按当前Document实例过滤事件。新文档构造失败不提前解绑旧文档。修复没有改变历史存储策略或增加依赖。

| 需求 | 代码 | 验证 |
|---|---|---|
| EDT-002/003，T10 | WorkbenchWindow.SetImage/OnEditorDocumentChanged，原SaveCurrent/CopyCurrentAsync | 旧事件不能误标新图未保存，保存/复制完成不因旧事件被误拒绝；当前再编辑仍受保护 |
| EDT-005、HIS-001/002，T08/T21 | 上述事件边界及既有HistoryService队列 | 真实存储屏障下旧属性回调不取消新图历史；同/不同历史ID两例 |
| 实际应用与发行 | M4Probe.VerifyEditorIsolationAsync，Validate-Package.ps1 | 新增2项，RC11 M4至少34项 |

详见[ADR-0027](../ADR/0027-editor-document-event-isolation.md)。

## 命令与结果

Win11 Pro25H2 build26200.9457、单屏2560×1440@100%、SDK10.0.403/runtime10.0.14。所有图片/窗口/配置/历史目录均自有隔离，未读写用户剪贴板或注入全局输入。

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~OldQueuedStyle|FullyQualifiedName~OldDocumentCompletion' --logger 'trx;LogFileName=EditorIsolation.trx' --results-directory artifacts/M8/editor-isolation-before
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~WorkbenchPersistenceTests|FullyQualifiedName~ReplacementFlowTests|FullyQualifiedName~M3SecurityTests' --logger 'trx;LogFileName=EditorIsolation.trx' --results-directory artifacts/M8/editor-isolation-fixed
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--m4-poc','artifacts/M8/editor-isolation-apphost' -WindowStyle Hidden -Wait -PassThru
./scripts/Test.ps1 -NoBuild
```

- 修复前 **4 FAIL/0 PASS**，2秒，全部为应有历史记录不存在（Assert.NotNull）。旧属性回调已由线宽3→8断言证明确实执行。日志/TRX在`artifacts/M8/editor-isolation-before.log`和同名目录，不覆盖。
- 修复后联合 **38 PASS/0 FAIL/0 SKIP**，15秒；`editor-isolation-fixed.log`、`editor-isolation-fixed/EditorIsolation.trx`。包含M3安全/历史队列及RC9替换流程回归。
- 构建 **0警告/0错误**，2.16秒，`editor-isolation-build.log`。实际App报告`editor-isolation-apphost/m4-probe.json`为passed=true、failure=null、34项true；启动工具返回的ExitCode为null，未据此宣称exit0，实际包验证另行核对退出码。
- 新历史检查持有真实HistoryService存储门，以便确定性安排旧UI回调与新历史排队的先后；没有修改产品历史实现或添加伪数据路径。保存使用真实PNG文件，复制完成场景使用内部受控回调写自有PNG，不替代真实剪贴板验收。

## 仍需人工执行

在专用测试会话开启历史，标注图A、修改其线宽后立即切换到图B并保存或贴出；检查B在历史中、已保存后退出不重复提示。重新打开同一历史图并编辑/输出后重复，随后继续编辑B应重新提示未保存。还需常用应用粘贴、实际原生保存框、混合DPI和Win10矩阵；本轮自动检查不能替代这些完整流程。

完整回归Unit165 PASS、Integration319 PASS/0 FAIL/1 SKIP（集成2分7秒），共 **484 PASS+1 SKIP**。日志和两份TRX独立保留于`artifacts/M8/editor-isolation-full`。唯一跳过是隔离剪贴板窗口站不可用，不计通过。

## RC11实际解压验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.11
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.11-win-x64.zip -OutputDirectory artifacts/M8/rc11-package-validation -IncludeM8 -IncludeLanguages
```

两条命令exit0。ZIP **155,069,942 bytes**，SHA256 `C1EA1C73BA9FC3765C0BDAAEADB1B1BA98AFE1851A210D1CA833229647002F11`。日志`artifacts/M8/rc11-publish.log`、`rc11-package-validation.log`，汇总`rc11-package-validation/validation.json`。清除SDK环境并限制PATH后，实际解压包十组 **164功能项PASS**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/管理分别17/11/21/34/10/11/5/17/19/19。每组实际退出码均为0，含M4的明确exit0证据。39份许可证哈希一致，3个包内运行时被观察到。

额外30热样本的采集至覆盖层呈现P95 **150.0881ms**（包含80ms准备等待），非完整热键至剪贴板口径。6秒短负载通过且窗口释放，eightHourEvidence=false；不把性能/短负载混计为功能项或8小时证据。

07:53:46 +08:00，原固定长测仍running，负载10929.76秒、1064周期、178次worker、20贴图；PID38900和04:50:35启动时间匹配、仍响应。该固定运行树早于本轮，不代表RC11长稳。M8继续进行，下一步检查历史界面/当前选择与输出衔接；Win10、多屏DPI、真实输入、剪贴板与清洁系统门禁保持未验收。
