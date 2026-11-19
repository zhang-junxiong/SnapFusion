# M8：OCR-002 语言包产品接入

2026-11-07，基线`a6ee530`。在此前独立PoC之后接入真实产品路径。当前源码已支持内置中英、独立英语和德语切换，**不据此宣布整个M8、完整隐私审计或干净系统门禁通过**。RC2封存不改写，准备新的0.8.0-rc.3候选包。

## 实现与隔离

- `TesseractOcrProvider.cs`直接绑定公开Tesseract C API，固定en/de对应官方模型；加载前校验模型与两份原生DLL大小、SHA256，并在初始化期间保持只读文件租约。动态DLL搜索限制为指定目录与System32。没有把NuGet托管包装器、InteropDotNet或System.Reflection.Emit加入产品。
- 输入采用受限BGRA→白底RGB转换，清除临时像素；只向引擎传内存像素，不调用其文件解码API。结果上限128行/65,536字符、行框必须在图内，分数不是正确概率，因此Confidence仍为null。文本仅返回现有窗口，切换语言/关闭时清除。
- `Worker/Program.cs`根据固定语言标识选提供者，继续沿用30秒超时、768MiB Job和单高级任务入口。原生库只在worker加载。`WorkerClient`原有stderr排空至Stream.Null，原生错误不进入产品日志；安全错误码区分损坏/缺包和运行库不可用。
- `AdvancedToolsWindow`新增带可访问性名称和Label目标的三选项下拉框，处理期间禁用，切换清空旧结果；现有编辑/主动复制行为保留。
- worker使用`PackageDownload Tesseract [5.2.0]`仅获取固定x64资产，官方语言文件随源码保存并复制进worker。App的worker项目引用设置Private=false，阻止MSBuild把原生资产再次传播到主程序根目录；仍通过原有明确复制目标提供worker。

## 许可证与原生版本

先调用公开TessVersion/getLeptonicaVersion/getImagelibVersions查询自有进程：实际为Tesseract5.0.0、Leptonica1.82.0、giflib5.2.1、libjpeg6b/libjpeg-turbo2.1.4、libpng1.6.37、libtiff4.4.0、zlib1.2.13。不能把NuGet包版本5.2.0当成底层引擎版本。API返回的Leptonica字符串按其公开契约释放，没有二进制解析/反编译。

原文许可、固定来源与SHA256位于[新增许可目录](../../third_party/licenses/tesseract/README.md)。giflib网页接口403、下载返回非tar内容后，改从官方SourceForge Git tag5.2.1读取COPYING，commit `52b62de83d5facbbbde042b85bf3f61182e3bebd`；失败下载未被当作有效源。公共构建说明提到liblzma，保留相关许可参考，但不捏造其实际版本或完整native构建清单。

Microsoft VC++运行库没有被复制或打包，也未安装/替换系统运行库；新增语言需要现有兼容v14 x64运行库，缺少时回报RuntimeUnavailable并允许切回既有托管中英模型。微软分发说明、清洁系统待验边界与静态依赖元数据局限均已记录，不声称完全自包含了这部分系统前提。

## 真实命令与结果

下列命令均在根目录，先设置`$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path`。

```powershell
& .tools/dotnet/dotnet.exe build tools/poc/TesseractLanguages/TesseractLanguages.csproj -c Release -v quiet
& tools/poc/TesseractLanguages/bin/Release/net10.0-windows/TesseractLanguages.exe --native-versions artifacts/M8/tesseract-poc artifacts/M8/tesseract-poc/native-versions-final.json
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~TesseractProviderTests' --logger 'trx;LogFileName=TesseractProvider.trx' --results-directory artifacts/M8/tesseract-provider-unicode
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~TesseractProviderTests|FullyQualifiedName~AdvancedToolsWindowTests|FullyQualifiedName~OcrProviderTests' --logger 'trx;LogFileName=LanguageUi.trx' --results-directory artifacts/M8/language-ui
& .tools/dotnet/dotnet.exe test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~TesseractWorkerIsolationTests' --logger 'trx;LogFileName=NativeIsolation.trx' --results-directory artifacts/M8/native-isolation
& .tools/dotnet/dotnet.exe build SnapFusion.slnx -c Release -v quiet
./scripts/Test.ps1 -NoBuild
Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--ocr-languages-poc artifacts/M8/language-apphost' -WindowStyle Hidden -Wait -PassThru
```

| 验证 | 实际结果与证据 |
|---|---|
| 原生版本探针 | 最终构建0警告0错误；查询成功、旧报告不覆盖、坏DLL在加载前拒绝3项PASS，`tesseract-poc/native-versions-checks.json` |
| 提供者定向 | 4 PASS，`tesseract-provider-unicode/TesseractProvider.trx`；真实英→德→英、行框、源像素不变、padding、透明隐藏文字、缺失/损坏模型/DLL、未知语言、取消和Dispose |
| 提供者与工具UI回归 | 24 PASS，`language-ui/LanguageUi.trx`；含真正进程调用的英/德选择、清空旧文本、UI进程目录不变且没有加载原生引擎 |
| 原生worker故障 | 2 PASS，`native-isolation/NativeIsolation.trx`；先观察自有worker已加载tesseract50.dll，再取消/强杀，确认任务终止和共享入口复用 |
| 全量 | 构建0警告0错误；**Unit165 PASS，Integration219 PASS/1 SKIP/0 FAIL**，合计384 PASS；`artifacts/M8/languages-full`含build.log、test.log和两份TRX。剪贴板隔离SKIP保留；此前PinInteraction新1项也包含在此全量内 |
| 新应用进程探针 | 构建0警告0错误；exit0、**17项PASS**，`language-apphost/report.json`；三个真实模型选择/识别/忙时控件禁用/结果可编辑/关闭清除，主进程前后未加载Tesseract/Leptonica |
| 视觉检查 | 查看仅渲染自建窗口的`language-apphost/owned-language-ui.png`，下拉框、文本、按钮和状态均可见；不代表真实鼠标或混合DPI验收 |

首轮原生元数据工具因枚举名称错误构建失败；提供者测试初版因ReadOnlyMemory集合表达式及xUnit取消检查构建失败，均已修正并保留日志。提供者首次运行2 PASS/2 FAIL：传UTF-8绝对路径给Windows ANSI文件API导致中文路径模型初始化失败。现仅在隔离worker初始化期间，经静态锁切换到Unicode目录，向原生API传ASCII相对路径`.`，finally恢复目录；真实中文工作区复测4 PASS。这个过程不在UI进程执行。原始失败位于`native-versions-build.log`、`tesseract-provider.log`、`tesseract-provider-fixed`。

全量测试后只增加应用诊断入口/截图渲染及版本元数据；真实产品路径已在上述全量中验证。随后新增探针单独构建并实际运行，不能把它混算为原来的384项自动测试。

## 尚未覆盖

干净系统缺VC运行库、Windows10、复杂小字/旋转/多字体大样本、原生依赖完整可重建清单、完整磁盘/网络行为审计、用户物理输入与外部粘贴仍待验证。RC3包验证见下文；实际缺失VC运行库的清洁系统仍未验证。独立8小时贴图长测继续运行，其固定运行树早于本次语言实现，不能用它证明新原生引擎8小时稳定。

## RC3 实际解压验证

```powershell
./scripts/Publish.ps1 -Version 0.8.0-rc.3
./scripts/Validate-Package.ps1 -ZipPath artifacts/packages/SnapFusion-0.8.0-rc.3-win-x64.zip -OutputDirectory artifacts/M8/rc3-package-validation -IncludeM8 -IncludeLanguages
```

发布与验证均exit0。ZIP **154,986,417 bytes**，SHA256 **`28CDA41FB691996E5874D41CEA27E777F44C3BFA502983642BA3642F912DE7D6`**；日志为`artifacts/M8/rc3-publish.log`、`rc3-package-validation.log`，结构化结果为`rc3-package-validation/validation.json`。

清空DOTNET_ROOT/DOTNET_ROOT_X64并将PATH限制为Windows目录，从新目录实际解压运行，观察到App、worker、recorder三份coreclr.dll均来自该包。九组功能探针共**119 PASS**：M7/M6/M5/M4/M3/基础/单实例/语言/贴图分别17/11/21/14/10/11/5/17/13；基础另有1项SEPARATE_PROBE，不计通过。39份许可证文件逐一与源码哈希一致。worker独占两份原生DLL和两份模型，根目录不存在`ocr/tesseract`。

性能探针30个热样本，采集至覆盖层呈现P95=**153.1752 ms**（含80ms准备等待），该片段低于200ms；冷样本225.0273ms另列，不计热P95。不包含全局热键、工作台隐藏或截图到剪贴板。6秒短负载passed、窗口全部释放，`eightHourEvidence=false`，不能代替8小时。

包内语言探针17项全过，但其自有窗口PNG因直接渲染带Margin的Content发生裁切；该图片不计完整视觉验收。随后修正诊断截图为窗口根渲染；另修正UnsupportedLanguage错误提示中遗留的“仅中英”文案，使用选择现有语言包的提示，**没有改动识别算法，也没有改写封存ZIP**。真实命令为：

```powershell
& .tools/dotnet/dotnet.exe build src/SnapFusion.App/SnapFusion.App.csproj -c Release -v quiet
Start-Process src/SnapFusion.App/bin/Release/net10.0-windows/SnapFusion.exe -ArgumentList '--ocr-languages-poc artifacts/M8/language-render-fixed' -WindowStyle Hidden -Wait -PassThru
```

构建0警告0错误，探针exit0、17 PASS；`language-render-build.log`及`language-render-fixed/report.json`保留证据。已查看修正后的`owned-language-ui.png`，完整标题、语言选择、德语实际结果、状态和按钮均可见。修正后的诊断工具在源码中，RC3仍保留上述诊断PNG缺陷；不影响119项功能结果。包内文档是打包时快照，本节包后结论以仓库版本为准。

最后文案修改后执行`dotnet test tests/SnapFusion.Tests.Integration/SnapFusion.Tests.Integration.csproj -c Release --filter 'FullyQualifiedName~AdvancedToolsWindowTests' --logger 'trx;LogFileName=LanguageFinalUi.trx' --results-directory artifacts/M8/language-final-ui`（dotnet仍为本地`.tools/dotnet/dotnet.exe`），8 PASS/0 FAIL/0 SKIP，日志`language-final-ui.log`。未重复计算为额外的全量测试用例。

06:07:00 +08:00，独立长测仍为running，负载4524.43秒、441周期、74次worker，20张贴图；PID38900与原启动时间及Responding均已核对。未重启测试，未把约75分钟写成8小时通过。
