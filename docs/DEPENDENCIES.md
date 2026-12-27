# 依赖与许可证审查

审查日期：2026-11-06；本地还原与核对更新：2026-11-07（Asia/Shanghai）。仅从官方 Microsoft / NuGet / xUnit / SQLite及对应开源仓库来源查询及获取依赖，不安装、调用或分析 REA 与商业截图软件。M0–M2应用没有第三方 NuGet 运行时包；测试包只用于开发验证，以 `PrivateAssets="all"` 隔离。M3 SQLite实际还原6包及Beta1运行/许可分发核对已完成；M4 OCR/二维码的引入前审计与代码引用已记录，统一产品测试/发布尚待验证。

## 界面图标

ux.18 使用 [Lucide 固定版本的 SVG 图形](https://github.com/lucide-icons/lucide/tree/d12716834ef2abe45c351e72f023ab69b6738fe2/icons)，转为 `UiTheme` 内的 WPF 路径并共用应用的描边、着色和缓存。使用的图形为 folder-open、copy、save、pin、trash、rotate-ccw、bookmark、scan-text、pipette、columns-2、paperclip、scroll-text、clipboard、image、eye、search、refresh-cw、panel-top、file-down、star、circle-play。原项目 ISC 及 Feather 衍生图形 MIT 声明见 [Lucide-LICENSE.txt](../third_party/licenses/Lucide-LICENSE.txt)，随应用分发。无需联网加载图标或安装额外的界面框架。

## 构建工具链

| 组件 | 固定版本 | 用途 | 许可证与来源 | 审查状态 |
|---|---|---|---|---|
| .NET SDK Windows x64 | 10.0.403 | C# 14、WPF、构建及测试 | 下载二进制：Microsoft Software License Terms — Microsoft .NET Library；[SDK 源码 MIT](https://github.com/dotnet/sdk/blob/main/LICENSE.TXT) | 官方发布元数据与 SHA512 已核验；已读取解压后的 9,519 字节 `LICENSE.txt` |
| .NET / WindowsDesktop runtime | 10.0.14 | 应用运行 | 下载二进制遵从随包许可与第三方声明；[runtime 源码 MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT)、[WPF 源码 MIT](https://github.com/dotnet/wpf/blob/main/LICENSE.TXT) | 随 .NET SDK 提供；不可把源码 MIT 等同于 Microsoft 二进制许可 |
| Win32 API | 操作系统提供 | 屏幕抓取、窗口、热键 | Windows 操作系统 API，无第三方二进制复制 | 自行声明互操作签名；不引入商业库 |

官方发布元数据：[10.0/releases.json](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)。SDK ZIP SHA512：

```text
7a114c318fa7f1d9822991b534b2814d0e78386ceda816b371f5141acefe741d87ccb606ede06cadac8f9ac5070e32b708a67bbd1619ff5e5a7858a27874ef48
```

SDK 放在被 Git 忽略的 `.tools/dotnet` 中，只使用进程级环境变量，不修改机器安装或全局 PATH。官方 [Windows 支持表](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions) 当前仅将 Windows 10 LTSC/Enterprise 列入支持范围；项目 Windows 10 兼容目标须通过实际测试，不能把兼容目标等同于微软维护承诺。

本地 SDK 许可允许用于设计、开发及测试程序；分发条款另有要求，不能以开发使用审查代替产品发布审查。已检查随包 `ThirdPartyNotices.txt`（78,887 字节）：包含 Apache-2.0、BSD、Unicode、MIT 等组件声明。完整保留 SDK 原始声明；M8 自包含发布时对实际分发文件与对应声明重新核对。开发工具链不进入应用安装包。

## 测试直接依赖

以下精确版本的官方 NuGet `.nuspec` 均已通过 HTTPS 成功读取并审查 `license` 与 `dependencies`。版本固定，不使用浮动版本。

| 包 | 版本 | 许可证 | 原始证据 |
|---|---|---|---|
| Microsoft.NET.Test.Sdk | 18.11.0 | MIT | [nuspec](https://api.nuget.org/v3-flatcontainer/microsoft.net.test.sdk/18.11.0/microsoft.net.test.sdk.nuspec) |
| xunit.v3.mtp-off | 4.0.2 | Apache-2.0 | [nuspec](https://api.nuget.org/v3-flatcontainer/xunit.v3.mtp-off/4.0.2/xunit.v3.mtp-off.nuspec) |
| xunit.runner.visualstudio | 4.0.1 | Apache-2.0 | [nuspec](https://api.nuget.org/v3-flatcontainer/xunit.runner.visualstudio/4.0.1/xunit.runner.visualstudio.nuspec) |

使用维护中的 xUnit v3；未采用 NuGet 已标记不维护的 xUnit v2。选择官方 `mtp-off` 变体以通过 VSTest 执行真实 `dotnet test`，避免默认 `xunit.v3` 元包引入 Microsoft Testing Platform 及其遥测扩展。测试项目为可执行程序集，保留标准 `Xunit`、`Fact`、`Theory` API。程序集禁用测试并行，脚本顺序运行单元与 Windows 集成测试，防止争用桌面。

## 传递依赖审查

下表为直接包 `.nuspec` 依赖图在 `net10.0` / `net10.0-windows` 下适用的依赖；2026-11-07 首次 restore 成功后已以两个测试项目的 `project.assets.json` 核对实际解析结果（各 16 个包，含 3 个直接依赖）。旧框架专用分支不纳入此列表。

| 包 | 版本 | 许可证 | 来源 / 用途 |
|---|---|---|---|
| Microsoft.CodeCoverage | 18.11.0 | MIT | Test SDK 传递依赖；不默认启用采集 |
| Microsoft.TestPlatform.TestHost | 18.11.0 | MIT | 测试宿主 |
| Microsoft.TestPlatform.ObjectModel | 18.11.0 | MIT | VSTest 对象模型 |
| xunit.v3.core.mtp-off | 4.0.2 | Apache-2.0 | xUnit 无 MTP 入口 |
| xunit.v3.assert | 4.0.2 | Apache-2.0 | 断言库 |
| xunit.analyzers | 2.2.0 | Apache-2.0 | 构建时测试规则检查 |
| xunit.v3.extensibility.core | 4.0.2 | Apache-2.0 | 测试框架 |
| xunit.v3.runner.inproc.console | 4.0.2 | Apache-2.0 | 测试进程入口 |
| xunit.v3.common | 4.0.2 | Apache-2.0 | 公共测试类型 |
| xunit.v3.runner.common | 4.0.2 | Apache-2.0 | 公共执行器类型 |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | MIT | xUnit 公共接口 |
| Microsoft.Win32.Registry | 5.0.0 | MIT | xUnit 执行器平台适配 |
| System.Security.AccessControl | 6.0.1 | MIT | xUnit 执行器平台适配 |

每项原始许可证可按 `https://api.nuget.org/v3-flatcontainer/<小写包名>/<版本>/<小写包名>.nuspec` 复核。MIT 要求保留版权与许可文本；Apache-2.0 分发时保留许可证及适用 NOTICE，修改文件须注明。以上是工程许可审查记录；任何新包、升级、模型或原生二进制必须先补充来源、许可证和传递依赖审查。

## M3 SQLite：引入前许可证与归档审查

2026-11-07引入前审查：依赖代理实际通过HTTPS读取7个精确版本的nuspec，并下载7个nupkg到内存检查归档内容、字节数及SHA256；该审查当时未添加引用或还原。原证据在`artifacts/dependency-audit/M3/`。M3接入后已核对`src/SnapFusion.History/obj/project.assets.json`：真实net10.0依赖为下表前6包，System.Memory由框架提供并裁剪。正式许可/声明及JSON证据现已保存到版本控制目录[third_party/licenses/sqlite](../third_party/licenses/sqlite/README.md)，不再仅依赖ignored artifacts。

| 包 | 固定版本 | 许可证 / 精确包证据 | 作用 |
|---|---|---|---|
| Microsoft.Data.Sqlite | 10.0.14 | MIT；[nuspec](https://api.nuget.org/v3-flatcontainer/microsoft.data.sqlite/10.0.14/microsoft.data.sqlite.nuspec) | 直接引用元包 |
| Microsoft.Data.Sqlite.Core | 10.0.14 | MIT；[nuspec](https://api.nuget.org/v3-flatcontainer/microsoft.data.sqlite.core/10.0.14/microsoft.data.sqlite.core.nuspec) | 数据库API |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.13 | Apache-2.0；[nuspec](https://api.nuget.org/v3-flatcontainer/sqlitepclraw.bundle_e_sqlite3/2.1.13/sqlitepclraw.bundle_e_sqlite3.nuspec) | 选择普通SQLite原生实现 |
| SQLitePCLRaw.core | 2.1.13 | Apache-2.0；[nuspec](https://api.nuget.org/v3-flatcontainer/sqlitepclraw.core/2.1.13/sqlitepclraw.core.nuspec) | 托管互操作抽象 |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.13 | Apache-2.0；[nuspec](https://api.nuget.org/v3-flatcontainer/sqlitepclraw.provider.e_sqlite3/2.1.13/sqlitepclraw.provider.e_sqlite3.nuspec) | 原生互操作实现 |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.13 | Apache-2.0包声明；[nuspec](https://api.nuget.org/v3-flatcontainer/sqlitepclraw.lib.e_sqlite3/2.1.13/sqlitepclraw.lib.e_sqlite3.nuspec)；底层SQLite为Public Domain | 包内Win x64原生路径为`runtimes/win-x64/native/e_sqlite3.dll` |
| System.Memory | 4.5.3 | 包内MIT `LICENSE.TXT`与`THIRD-PARTY-NOTICES.TXT`已原文提取；[nuspec](https://api.nuget.org/v3-flatcontainer/system.memory/4.5.3/system.memory.nuspec) | nuspec审查项；实际net10.0还原被框架包裁剪，不发货该旧包二进制 |

实际assets中`packagesToPrune.System.Memory`为`(,5.0.32767]`，libraries只有Microsoft.Data.Sqlite两包与SQLitePCLRaw四包。该行为符合[.NET10默认包裁剪规则](https://devblogs.microsoft.com/dotnet/nuget-package-pruning-in-dotnet-10/)；`third_party/licenses/sqlite/restored-graph.json`保留还原图。System.Memory两份许可仍作前期审查参考，不应被误写成额外System.Memory4.5.3二进制随包分发。

两个主要下载的完整指纹如下；其余5个包的官方URL、大小、SHA256、归档项见`package-evidence.json`。每包存在`.signature.p7s`，但**未执行签名验证**；SHA256在此仅为下载证据指纹。

| 包 | 下载字节数 | SHA256 |
|---|---:|---|
| Microsoft.Data.Sqlite 10.0.14 | 30,469 | `34EE7848923872DCBF341E89B6C192170F222815CB9CB2604AC707B25B7FB0B4` |
| SQLitePCLRaw.lib.e_sqlite3 2.1.13 | 18,762,900 | `D07D13B4779123CFA56B3348B504D57A2AB6FC10C764FB6E2C9D787987E39201` |

Microsoft.Data.Sqlite与SQLitePCLRaw所查包均不附带LICENSE/NOTICE文件，发布时须显式复制已审查文本：

- Microsoft.Data.Sqlite的[MIT及版权原文](https://raw.githubusercontent.com/dotnet/efcore/v10.0.14/LICENSE.txt)。
- SQLitePCLRaw的[Apache-2.0原文](https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/ed046114d5a30534e13294d94d78eb73de896ad4/LICENSE.TXT)与[上游NOTICE](https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/ed046114d5a30534e13294d94d78eb73de896ad4/NOTICE.TXT)，固定上游commit `ed046114d5a30534e13294d94d78eb73de896ad4`。
- 保留[SQLite Public Domain官方说明](https://sqlite.org/copyright.html)；不把SQLite底层许可与包装包Apache-2.0声明混为一谈。
- 若最终分发System.Memory资产，保留本次从精确包提取的`LICENSE.TXT`及`THIRD-PARTY-NOTICES.TXT`。

SQLitePCLRaw的`v2.1.13`源码tag查询返回404，nuspec没有commit字段；因此**没有宣称已验证2.1.13源码tag**。精确包的许可证据来自其nuspec；NOTICE以固定当前上游与最近`v2.1.12`对照。当前NOTICE含SourceGear/SQLite/MS Open Tech段；[旧版完整NOTICE](https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/ca835d21508bff43121c65081035840ac5006c4c/NOTICE.TXT)另含SQLCipher/OpenSSL通用段，已原文留档用于发布复核。本选择的依赖图不含这两个加密库；如附带旧NOTICE作保守附录，应明确这不表示引入了它们。

接入门禁：精确包许可/归档审查与真实net10.0还原6包核对已完成。M3 Beta1实际发布包含1,978,880 bytes的`e_sqlite3.dll`以及`third_party/licenses/sqlite/`全部11项许可证据；源/包每个文件SHA256一致，核对记录在`artifacts/M3/package-validation.json`。移除继承的DOTNET_ROOT后包内真实SQLite/M3探针10项PASS，基础探针11项PASS。Beta1 ZIP为66,806,815 bytes，SHA256 `411E1B40E91ADAD91C59AB8A3B129AC07BA2D0209C5DC56E5EE9584FE8EE8BB7`，独立复核相同；见[M3报告](reports/M3-2026-11-07.md)。这些证据不等于完整安全、性能、干净系统或正式发布验收。

## M4离线OCR：引入前审查与内置模型

2026-11-07先完成独立PoC、精确包和公开源码/模型许可核对，再写产品引用。当前代码使用以下4包；独立.NET10 PoC还原图保存在`third_party/licenses/ocr/poc-restored-graph.json`。产品统一构建0警告/0错误、Unit98 PASS与Integration126 PASS+1 SKIP已经执行；最终包资产及声明核对仍待登记，不能把PoC图当产品包通过。

| 精确包 | 许可证 / 直接证据 | 下载字节数 / SHA256 |
|---|---|---|
| Sdcb.SimdPaddleOCR 2.0.0 | Apache-2.0；[官方NuGet](https://www.nuget.org/packages/Sdcb.SimdPaddleOCR/2.0.0) | 917,021；`BBF41ADF8756F753CB7942B8EE6C32BCAAF84CF415D700E77113C1D369D067B6` |
| Sdcb.SimdPaddleOCR.ModelProvider 1.0.0 | Apache-2.0；[官方NuGet](https://www.nuget.org/packages/Sdcb.SimdPaddleOCR.ModelProvider/1.0.0) | 33,681；`3582BD3CE46AF17A1DDE5242E7BBA7D79A77EAC243B873770D25BD347A414C80` |
| Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny 1.0.0 | Apache-2.0；[官方NuGet](https://www.nuget.org/packages/Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny/1.0.0) | 5,752,019；`20675581DAB17B527F4E1CC76424B5910A34FDB8F3C79D84C87627A009F90852` |
| Sdcb.SimdPaddleOCR.Models.TextLineOrientation 1.0.0 | Apache-2.0；[官方NuGet](https://www.nuget.org/packages/Sdcb.SimdPaddleOCR.Models.TextLineOrientation/1.0.0) | 961,574；`D925F70D542C4A2E829E423BE24B3BA17508BDE3215C7BDC0799D98E741303D8` |

core固定源码commit `697208399240f21ec8ff28218fc8cd2c4dbbe0ee`，其余模型/资源包为`315e4fff4466260fd8f09cd4d53a70ec3b63f65c`。精确nuspec声明许可与commit；包没有单独完整LICENSE/NOTICE，已把[Apache原文](https://raw.githubusercontent.com/sdcb/SimdPaddleOCR/697208399240f21ec8ff28218fc8cd2c4dbbe0ee/LICENSE)、[core第三方声明](https://raw.githubusercontent.com/sdcb/SimdPaddleOCR/697208399240f21ec8ff28218fc8cd2c4dbbe0ee/THIRD-PARTY-NOTICES.md)、[模型第三方声明](https://raw.githubusercontent.com/sdcb/SimdPaddleOCR/315e4fff4466260fd8f09cd4d53a70ec3b63f65c/THIRD-PARTY-NOTICES.md)及官方模型卡原文保存至[third_party/licenses/ocr](../third_party/licenses/ocr/README.md)，发布必须保留。NuGet签名未独立验证，SHA256只作为所审下载指纹。

.NET10分支core仅依赖ModelProvider；ChineseV6Tiny依赖ModelProvider和TextLineOrientation，后者依赖ModelProvider。没有选中netstandard2.0兼容依赖；无ONNX Runtime、原生Paddle、OpenCV、SkiaSharp、ImageSharp或VC++ redistributable。上游声明中示例依赖不等于产品引入；三个推理阶段均显式选择CPU，模型由内置公开资源API读取。

| 内置资源 | 实际资源SHA256 | 来源边界 |
|---|---|---|
| 检测模型 | `193BAB7A04FCA699A6C82E6ABB5B81BDB28177F0ABD4062552B04908DAFB19F8` | 与固定Sdcb及官方Paddle tiny检测资源一致 |
| 识别模型 | `9EF676D6ED3C88256A2D92C640C44F25B0C40947E111B14B8BE8F594091563E6` | 与固定Sdcb及官方Paddle tiny识别资源一致 |
| 行方向模型 | `DD8B2B61983D76AB230A58DA9E0E0E84956B71C3877F2CE6E438FE22D74D2CF2` | 1,018,940 bytes；与固定Sdcb一致，官方当前二进制大小/哈希不同，依赖其Apache派生模型声明，不声称与官方当前模型逐字节相同 |
| 字典 | `5911341B8D8BDEF3924E1AB7C85094F09CF05107D9983476A10C0EE57DAC1D82` | CRLF→LF后与固定Sdcb来源一致；含空白条目适配的审计说明保留 |

官方[检测模型卡](https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx)、[识别模型卡](https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_rec_onnx)、[方向模型卡](https://huggingface.co/PaddlePaddle/PP-LCNet_x0_25_textline_ori_onnx)的Apache声明、固定revision及PaddlePaddle Authors归属已留档。不能从“.onnx”扩展名推断引入ONNX Runtime，也不能把方向模型差异隐藏为完全相同官方二进制。

## M4二维码：ZXing.Net

产品引用`ZXing.Net 0.16.11`，Apache-2.0，[官方NuGet](https://www.nuget.org/packages/ZXing.Net/0.16.11)。精确包10,442,206 bytes，SHA256 `7D39234D668E558B3D374D18116ED57021D7C0DF482801F1E1DB4F1DB9314EC3`。选用通用托管API的`lib/net9.0/zxing.dll`，独立审计无传递包，不引入可选图片绑定。

精确nuspec与未修改的[Apache许可](https://github.com/micjahn/ZXing.Net/blob/fd58f3c4a5d80ccf45ef1237899a65b0ba5b83a0/COPYING)保存在[third_party/licenses/qr](../third_party/licenses/qr/README.md)。发行树无单独core NOTICE；DLL源码戳与release tag不同，未宣称二进制可重建一致。仅QR识别/生成，不执行URL；产品全量回归和worker故障隔离已通过，Beta2包资产仍待统一核对，见[ADR-0010](ADR/0010-offline-workers.md)。

## M6 录制：系统组件，无新增第三方分发

录制使用操作系统现有 WGC/D3D11、WIC 和 Media Foundation/H.264。产品通过最小手写公开 ABI 调用，不分发这些系统 DLL，不引入 FFmpeg、SharpDX、Windows SDK .NET projection 或 C#/WinRT 包。已先核对 SDK 开发许可、公开 Microsoft 示例 MIT 许可和原生 API 文档；未复制 SDK 头文件或商业软件代码。系统 H.264 的使用不构成任意独立编码器再分发许可结论，发布条件仍留 M8 审核。参见[ADR-0013](ADR/0013-recording-workers-and-recovery.md)及[M6实测记录](reports/M6-2026-11-07.md)。

## M8 英语/德语：固定原生资产与本地语言包

M8新增英语/德语提供者：下载固定`Tesseract [5.2.0]`包仅作为两份x64原生资产载体，不引用其托管包装器或传递反射包；实际引擎API报告Tesseract5.0.0和Leptonica1.82.0。官方tessdata_fast固定revision的eng/deu模型、原生SHA256、观察到的五个图像库版本、Apache/BSD/MIT/IJG/zlib/PNG许可原文及构建元数据局限见[第三方许可与来源](../third_party/licenses/tesseract/README.md)。This software is based in part on the work of the Independent JPEG Group.

原生OCR仅在受限worker运行，接收已验证的内存RGB，不通过其图像编解码器打开用户文件。新增语言依赖已有兼容Microsoft VC++ v14 x64运行库；本项目未复制系统DLL、未分发VC安装器、未改变系统安装。缺失时明确报错并允许切回原有托管中英模型。清洁系统、完整原生构建清单与更广样本验证仍保留，详见[语言接入报告](reports/M8-LanguageIntegration-2026-11-07.md)。

## 隐私与离线边界（各阶段通用）

- 应用功能不依赖网络；首次 SDK / NuGet 获取是开发准备，不上传截图、OCR、剪贴板内容。
- 测试脚本设置 `DOTNET_CLI_TELEMETRY_OPTOUT=1`、`VSTEST_TELEMETRY_OPTEDIN=0`、`TESTINGPLATFORM_TELEMETRY_OPTOUT=1`。
- Windows 集成测试只能使用项目生成的合成图案；不得把用户屏幕或剪贴板内容记录到日志、报告或测试快照。
- 发布包的最终运行时、原生依赖及第三方声明仍需在 M8 重新审查；此文不声称已完成发布合规验收。
