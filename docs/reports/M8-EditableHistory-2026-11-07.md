# M8：可编辑历史（RC24）

2026-11-07，基于RC23 `2d2b5af`，本轮开始工作树干净。Windows11 Pro25H2 build26200.9457、2560×1440@100%、SDK10.0.403/runtime10.0.14。本轮补齐实际功能缺口：此前的图片历史不能恢复原始对象，不将既有合成图片能力算作可编辑历史。

## 完成与需求映射

| 需求 | 代码 | 测试与实际路径 |
|---|---|---|
| EDT-005、HIS-001 | WorkbenchWindow按次选择与输出版本/策略检查；EditorView加载既有Document；HistoryWindow恢复原图和标注 | EditableHistoryIntegrationTests：精确原图/对象/旋转/合成像素、恢复后删除/撤销、实际恢复按钮与坏JSON拒绝 |
| HIS-002、NFR-005/006 | HistoryRepository、EditableHistoryData：版本3清单、独立受控文件、SHA/长度/容器校验、pending恢复、配额和删除 | EditableHistoryRepositoryTests新增13例：重开、回收、三阶段中断、默认提交后原图回收、收藏配额、移除/删除、缺失/损坏、伪造长度、取消和孤立文件 |
| EDT-005、HIS-002 | HistoryService：后台原图编码，源图+合成图共同占有界队列；策略与删除屏障复用 | M3SecurityTests新增3个参数化用例：原图任务的策略屏障、已存/未存状态删除竞态；AsyncOutputTests新增6例：按次选择、策略撤销/重新启用、过时编辑、取消与尺寸不符 |
| EDT-005、HIS-001/002 | EditableHistoryProbe，App `--editable-history`；Validate-Package从RC24新增10项 | 真实应用进程保存、自有历史窗口选择、恢复、修改、再次合成输出、原图回收与重开存储 |

设计与隐私边界见[ADR-0039](../ADR/0039-opt-in-editable-history.md)。默认只存合成图；用户选择明确指出被遮挡内容可恢复。导出/贴图不附带原图和标注。敏感模式、暂停历史、换图、取消或失败都不能自动沿用选择。无新增第三方依赖，无REA/反编译/逆向，无内容上传或日志收集。

## 真实命令与证据

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Unit/SnapFusion.Tests.Unit.csproj -c Release --no-build --filter FullyQualifiedName~HistoryRepositoryTests --logger 'trx;LogFileName=history-unit.trx' --results-directory artifacts/M8/editable-history-retest
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-build --filter 'FullyQualifiedName~AsyncOutputTests|FullyQualifiedName~HistoryWindowTests|FullyQualifiedName~PersistenceIntegrationTests' --logger 'trx;LogFileName=history-integration.trx' --results-directory artifacts/M8/editable-history-targeted
$probe=Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--editable-history','artifacts/M8/editable-history-apphost' -WindowStyle Hidden -PassThru
$probe.WaitForExit(); $probe.Refresh(); $probe.ExitCode
./scripts/Test.ps1 -NoBuild
```

- 产品初次构建通过。新增测试构建首次因误写Thickness失败，改为StrokeWidth；探针首次构建因Span跨await失败，先await取得结果后比较。两次编译失败日志保存在`artifacts/M8/editable-history-tests-build.log`与`editable-history-probe-build.log`，对应fixed日志保留。
- 仓库定向首次45 PASS/1 FAIL：测试在收藏恰好占满容量时取消收藏，JSON的false比true多1字节，仓库正确拒绝。测试预留1字节后46 PASS，原失败TRX保留在`editable-history-targeted/history-unit.trx`，复测在`editable-history-retest/history-unit.trx`。
- WPF相关定向37 PASS、0 FAIL；TRX为`editable-history-targeted/history-integration.trx`。
- `editable-history-final-build.log`：exit0，0警告/0错误，1.96秒；随后仅补充移除项目恢复时的状态说明与候选版本元数据。
- 实际App exit0，10/10通过；`editable-history-apphost/report.json`，自建640×360图、两对象和旋转。`owned-restored-editor.png`已目视检查：保留选择默认关闭、标注与画幅恢复、无空UI。只渲染自有窗口，无屏幕采集或物理输入；输出写到探针专用目录，未使用真实剪贴板。
- 全套回归exit0：Unit192 PASS、Integration418 PASS+1 SKIP，共610 PASS、0 FAIL、1 SKIP（集成2分40秒）。`editable-history-full.log`与`editable-history-full-trx/`保留证据；唯一SKIP仍为专用隔离桌面剪贴板探针。最终候选构建exit0，0警告/0错误，2.30秒，见`editable-history-rc24-build.log`。实际解压包验证exit0，16组240项通过，含本功能10项，39许可哈希、3个包内运行时通过；详见下节。

## 缺陷、限制与后续

原图含遮挡/裁剪前内容，明确选择才保留。恢复对象和画幅，不保留历史撤销栈。再次默认输出回收同ID原图；从列表移除仍保留，恢复移除项目按新会话打开，旧原图需单独删除。写入失败时此前副本可能仍存在，提示用户检查；磁盘删除不等于安全擦除。

队列源图与合成图共计4000万像素，大图可能超限而只完成外部输出，不悄悄增加核心内存预算。内部源PNG128MiB、UTF-8标注8MiB上限；当前没有可编辑项目文件的对外导入/导出承诺。新版本3记录不能交给旧候选读取，降级需备份和独立目录。

真实剪贴板用例仍需专用会话；Win10、混合DPI、物理鼠标/键盘、实际断电/磁盘满及干净系统均未在本轮验收。下一步继续M8完整P0/P1交互与失败恢复审计，保留当前候选长稳与设备门禁。

固定M7长测PID38900没有重启；10:50:33仍响应，负载21536.5352秒、2096轮，eightHourEvidence=false。该旧二进制不含RC24改动，不能替代当前候选八小时验证。


## RC24实包结果与人工步骤

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.24
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.24-win-x64.zip -OutputDirectory artifacts/M8/rc24-package-validation -IncludeM8 -IncludeLanguages
```

两命令exit0，证据分别为`artifacts/M8/rc24-publish.log`与`rc24-package-validation.log`、`rc24-package-validation/validation.json`。实包位于`artifacts/packages/SnapFusion-0.8.0-rc.24-win-x64.zip`，155,217,987 bytes，SHA256 **AA0DF764437F1642ECC3EDC73649A62776C8D1B0E450356B8406CFD261F3B1D0**。包内文档为打包时快照，最终验证结论以本仓库报告为准，不重新覆盖既有ZIP。

实包16组240项功能检查通过，包含独立可编辑历史10项。限制PATH并清空DOTNET_ROOT后验证，39许可哈希一致、3个运行时均从包内载入。覆盖层30热样本P95=153.1499ms（采集113.6857ms，均含80ms准备等待）；仅覆盖既定采集/覆盖层片段，不含完整热键和剪贴板链路。6.0006631秒短负载通过，eightHourEvidence=false。

固定M7 PID38900在10:57:44仍响应、running，负载21968.2613秒、2138轮、357次worker，未满八小时，且不含本次修改。没有新依赖；锁文件未产生额外修改。最终文档相对链接检查413条，无缺失；`git diff --check`无错误。

待用户在专用测试环境操作（本轮未执行物理鼠标/键盘）：

1. 用不含隐私的测试图添加文字、箭头、遮挡和旋转；明确勾选保留原图后保存。打开历史，检查原图风险说明，再“恢复原图和标注”，实际选择/移动/删除对象并撤销。
2. 不重新勾选，保存同一会话；刷新历史，确认恢复原图入口禁用，导出和贴图仍显示合成结果。再以原图保留模式保存，验证永久删除和容量清理。
3. 原图保留选中后开启敏感模式，确认选择清除且不可勾选；关闭敏感模式不会恢复旧选择。用取消/失败/磁盘满场景确认原编辑与已有外部文件不被误报为已更新历史。
4. 从列表移除后恢复，确认明确提示“新副本”和“旧原图仍保留”，必要时永久删除旧副本。实际断电恢复、Win10、多屏DPI及当前候选八小时另按发布门禁执行。
