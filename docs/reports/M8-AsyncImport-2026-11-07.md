# M8：大图文件后台导入（RC20）

2026-11-07，基于RC19 `0ebb55f`，修改前工作树干净。上一轮已完成实现/验证/提交，本轮属于功能进展。Windows11 Pro25H2 build26200.9457，本机2560×1440@100%，.NET SDK10.0.403/runtime10.0.14；未验证Windows10、多屏混合DPI或干净机器。M8进行中，不声明完整FR验收。

## 实现与需求映射

PIN-001/EDT-003/NFR-001/002：ImageTransfer.LoadFileAsync在后台串行解码，返回冻结BGRA32，释放源文件；Workbench.OpenImageAsync统一打开/文件贴图、重复入口保护、取消和关闭处理。等待中保留编辑/截图/当前图输出；成功后确认当前最新编辑，取消或坏文件不先询问丢弃。已有文件和像素上限保持。参见[ADR-0035](../ADR/0035-asynchronous-file-import.md)。未增加依赖或许可证，未联网/采集上传内容。

ReplacementFlowTests新增12例，原有11例改为等待异步完成；ImageImportTests原3例和AsyncOutputTests13例继续通过。M4Probe的导入检查改为await。ImportPerformanceProbe与`--import-perf`提供真实程序大图入口；Validate-Package从RC20起增加九项检查。后台限制与检查点取消不会立即终止系统解码，等待操作真正结束才重新允许导入。

## 真实命令与结果

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
.tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release --no-restore
.tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --no-restore --filter 'FullyQualifiedName~ReplacementFlowTests|FullyQualifiedName~ImageImportTests|FullyQualifiedName~AsyncOutputTests' --logger 'trx;LogFileName=targeted.trx' --results-directory artifacts/M8/async-import-targeted
Start-Process -FilePath src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--import-perf','artifacts/M8/async-import-apphost' -WindowStyle Hidden -PassThru
./scripts/Test.ps1 -NoBuild
```

- 初次构建exit0、0警告/0错误、2.37秒；最终构建exit0、0警告/0错误、2.00秒。日志为async-import-initial-build.log / async-import-final-build.log。
- 定向 **39 PASS / 0 FAIL / 0 SKIP**，13秒，日志async-import-targeted.log和独立targeted.trx保留。
- 实际程序exit0、**9/9 true、passed=true**，报告async-import-apphost/report.json。自有8000×4000PNG导入187.8480ms，等待期间4次16ms请求心跳、最大间隔49.8340ms。计时包含解码、工作台换图与同步诊断截图，不包含造图、参考哈希、校验导出；单次指定输入不能作端到端P95。
- 已查看自有窗口import-pending.png：旧图可见，文件两个入口禁用，取消导入/截图/旧图输出/编辑保持可用，状态文字可见。没有物理键鼠、真实文件选择框或剪贴板操作。
- 完整回归 **548 PASS / 0 FAIL / 1 SKIP**：Unit165 PASS（4秒），Integration383 PASS+1 SKIP（384总数，2分35秒）。命令exit0，async-import-full.log及async-import-full目录独立两份TRX保留。隔离剪贴板window station测试仍SKIP；没有覆盖或操作用户剪贴板。实际解压包已验证，见下。

所有本轮证据位于artifacts/M8，初次测试和诊断均通过，未发现需要掩盖或绕过的失败。原有隔离剪贴板测试仍待专用会话验收。

## 待验与后续

专用测试账户用大PNG/JPEG/TIFF实际选择文件、取消、加载期间继续截图/编辑，确认新编辑受到替换确认保护；无效/被占用/超过上限文件必须保留当前图，文件贴图不得替换编辑器；关闭后不得出现迟到贴图。实际选择框、异常磁盘/解码器、极限资源压力、当前RC长稳和Win10/多屏DPI仍待验证。

独立固定M7长测PID38900在本轮开始核对存活且Responding=true；09:55:23报告负载18226.6951秒，1774轮/296次worker/20贴图，running、eightHourEvidence=false；它没有RC20代码，继续运行且不能作本候选长稳证据。

## RC20实际解压包验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.20
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.20-win-x64.zip -OutputDirectory artifacts/M8/rc20-package-validation -IncludeM8 -IncludeLanguages
```

构建/验证均exit0，日志rc20-publish.log / rc20-package-validation.log，详细validation.json及各组报告保留。ZIP为 **155,163,023 bytes**，SHA256 **40666A06F668995B81B6C4797F0CEB74EF07F797262D70E54F65C58CCC8D8883**。包内文档为打包时快照，本报告追加包后验证；不重写已验证的ZIP。

十三组功能 **200项通过**：M7/M6/M5/M4/M3/基础/唤回/语言/贴图交互/贴图管理/后台预览/异步输出/后台导入＝19/11/21/44/10/11/5/17/19/19/6/9/9。39许可证文件哈希一致，三个coreclr均从包内加载；验证时清空DOTNET_ROOT/X64并限制PATH，没有依赖全局SDK运行。

实包3200万像素PNG导入 **206.2407ms**，等待中4次UI心跳、最大间隔55.2801ms，9项均true。30热样本覆盖层P95 **150.1080ms**，采集P95 111.0060ms，含80ms准备；冷样本覆盖层228.1511ms。不含全局热键/工作台隐藏/真实剪贴板，不能泛化为完整用户链路达标。短时负载6.1596秒passed，eightHourEvidence=false。

10:01:43再次核对旧长测PID38900存活、Responding=true；报告负载18606.9241秒、1811轮、302次worker、20贴图，running/eightHourEvidence=false。仍是固定M7 `20d9594`，不是RC20长稳，保持运行。下一步继续大图贴图与资源压力、当前候选长稳及设备/用户操作验收，M8不关闭。
