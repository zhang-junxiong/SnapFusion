# OCR-002 语言提供者追加试验

日期2026-11-07，基线`dc1e20e`。结论：**Tesseract独立PoC四项通过；尚未集成产品或RC2**。现有中英混合OCR未替换。所有图像为程序生成的文字，不读取屏幕、剪贴板或用户文件。

## 固定英文ONNX模型的进一步失败证据

沿用[首次PoC](M8-EnglishModel-PoC-2026-11-07.md)的官方模型及SHA256。读取固定公开[Sdcb源代码](https://github.com/sdcb/SimdPaddleOCR/tree/697208399240f21ec8ff28218fc8cd2c4dbbe0ee)，没有反编译。官方[ONNX形状推断](https://onnx.ai/onnx/api/shape_inference.html)和版本转换工具在独立venv使用，未成为产品依赖。

尝试Python 3.14的ONNX 1.19.1轮子时没有兼容发行，下载失败日志保留。随后先检查轮子元数据、许可证文件再离线安装ONNX1.23.2/NumPy2.5.4/Protobuf7.36.2/typing_extensions4.16.0/ml_dtypes0.6.0：分别为Apache-2.0、BSD等宽松许可组合、BSD-3-Clause、PSF-2.0、Apache-2.0（所含Eigen为MPL-2.0）。仅作本地开发试验，不分发这些轮子；版本/轮子SHA256/许可证文件清单在`artifacts/M8/english-shape-poc/wheel-license-audit.json`。

| 试验 | 实际结果 |
|---|---|
| 官方图检查与形状推断 | 图通过ONNX checker，原opset7且缺少中间value_info；仅推断仍有不完整维度 |
| 等价常量折叠432节点，保留587节点 | checker通过，仍在TransposeShape越界；`folded-run/report.json` |
| 官方opset17转换 | 推断出转置所需秩；Sdcb首先拒绝未命名常量，再拒绝转换产生的Flatten；各失败报告保留 |
| 将转换后的形状元数据回填opset7 | 越过原错误，但Sdcb要求Slice的starts/ends输入，不支持该旧图的属性形式；`shapes-only-run/report.json` |
| 规范化opset17、常量名对应输出名、移除最后一维Softmax的等价Flatten/Reshape适配 | 默认NHWC执行时报Concat空间尺寸不一致；`canonical-names-run/report.json` |
| 仅在自有子进程设`PPOCR_NHWC=0` | 推理1975.65ms结束，却三行均为空，**失败**；`nchw-run/report.json`，峰值Working Set227,844,096 bytes |

最终试验模型SHA256 `D5E01CF1C93AAD8349C006AE9E38BFB13A5EDA7C57A0CE0E023E90CB1D2D338D`。这是未交付的衍生试验模型，不声称等价性已获得数值验证，不覆盖或替换官方原文件。`fold.py`、`canonicalize.py`、各模型/报告/上游源码仅保留于独立试验目录。不能以“加载成功”或“无异常”代替识别正确，因此停止此路径的产品集成。

实际构建命令：`.tools/dotnet/dotnet.exe build artifacts/M8/english-shape-poc/runner/ShapePoc.csproj -c Release -v quiet`，0警告0错误。子进程为`ShapePoc.exe <输出目录> artifacts/M8/english-model-poc <试验模型路径>`，各轮有20或60秒外部终止上限；首轮折叠测试另监测1GiB Private Bytes上限。没有终止长测或其他应用。

## Tesseract独立PoC

引入前检查了[包装器5.2.0固定源码](https://github.com/charlesw/tesseract/tree/2c993543f7fa66576a8890a6c4ab053c4598aaed)Apache-2.0、其README对InteropDotNet的MIT归属说明、[Tesseract5.0.0](https://github.com/tesseract-ocr/tesseract/blob/5.0.0/LICENSE)Apache-2.0、[Leptonica1.82.0](https://github.com/DanBloomberg/leptonica/blob/1.82.0/leptonica-license.txt)BSD类许可，以及[官方tessdata_fast固定版本](https://github.com/tesseract-ocr/tessdata_fast/tree/87416418657359cb625c412a48b6e1d6d41c29bd)Apache-2.0。原文保存在`artifacts/M8/tesseract-poc`。包装器README要求VC++2019运行库；本次没有安装/替换系统运行库。

| 实际文件 | SHA256 |
|---|---|
| NuGet Tesseract5.2.0 | `202D82FC7C7D8384DF7DA57206D5E1F456CCDABD648C46E67CDFAA3A911D4795` |
| 包内x64 leptonica-1.82.0.dll | `DFCB3E6ED0B16BC55BFDBCF53543CFE42A354B87C3E35BD3A95EEBF005D73E76` |
| 包内x64 tesseract50.dll | `DE4D04EC75095374D98F5DD7A60D14D7E2E0F76589DB693ECCF7AE658BE8CB2B` |
| 官方eng.traineddata | `7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2` |
| 官方deu.traineddata | `19D219BBB6672C869D20A9636C6816A81EB9A71796CB93EBE0CB1530E2CDB22D` |

这些是下载/读取文件指纹，不是签名验证。原生二进制的静态依赖与VC运行库**完整再分发审计尚未完成**，因此不把它们加入产品或ZIP。PoC直接引用包中netstandard2.0包装程序集，使用.NET10已有运行时；没有向产品添加System.Reflection.Emit包或其他依赖。

可审阅源码：`tools/poc/TesseractLanguages/Program.cs`和项目文件。程序生成1100×330白底、Segoe UI 36px图，在内存PNG中识别，使用真实不同语言数据；先英语三行，再德语三行（含Ü/ö/ß/ü），再切回英语两行，最后请求缺失模型。报告只包含自建文本。输出目录非空时拒绝覆盖。

实际命令：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build tools/poc/TesseractLanguages/TesseractLanguages.csproj -c Release -v quiet
Start-Process tools/poc/TesseractLanguages/bin/Release/net10.0-windows/TesseractLanguages.exe -ArgumentList 'artifacts/M8/tesseract-poc artifacts/M8/tesseract-poc/tracked-run' -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput artifacts/M8/tesseract-poc/tracked-stdout.log -RedirectStandardError artifacts/M8/tesseract-poc/tracked-stderr.log
```

试验首版因WPF/Tesseract的Rect命名冲突构建失败，修正为完全限定名后构建通过。纳入版本管理的项目实测**0警告0错误，exit0，4 PASS**。英语/德语/切回英语逐行完全匹配，缺包抛出明确错误；本次加载112.19/31.98/32.09ms，推理80.33/72.00/49.77ms，峰值Working Set **93,163,520 bytes**。原始首次PoC也4 PASS，峰值93,548,544 bytes。日志及完整结果在`artifacts/M8/tesseract-poc/tracked-build.log`和`tracked-run/report.json`。这些是小型固定样本，不是综合准确率、性能门禁或worker集成测试。

缺包时原生stderr含模型目录，已保存本次自有路径以记录风险。产品集成必须先验证包并截断/脱敏原生输出，不能直接加入现有日志。后续准入和隔离决策见[ADR-0019](../ADR/0019-offline-language-provider-evaluation.md)。现有产品27份许可资产、依赖锁、核心代码和RC2包均未改变，不重跑未修改产品的全量测试来冒充新增功能验收。

05:30:00 +08:00独立长测PID38900仍响应，报告running、负载2303.54秒、225周期/38次worker；eightHourEvidence=false。长测运行树未改动。
