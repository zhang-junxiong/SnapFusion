# OCR-002 英文模型独立兼容性 PoC

日期2026-11-07。结论：**未通过，未进入产品和RC2包**。此试验只使用自建文字图；不读取屏幕、剪贴板或用户文档，不新增产品推理依赖。

## 引入前来源与许可核对

当前Sdcb.SimdPaddleOCR 2.0.0的现成NuGet模型为中文V6系列；不能用同一个模型改语言标签冒充切换。进一步找到官方[PaddlePaddle/en_PP-OCRv5_mobile_rec_onnx](https://huggingface.co/PaddlePaddle/en_PP-OCRv5_mobile_rec_onnx)，仓库README明确Apache-2.0，先保存模型元数据/README，再下载模型。没有接触商业软件、REA或非公开实现。

固定revision **3fafbc3b5dcf93dd72add9f48368be8a3a2cd33b**。官方inference.onnx为**7,848,423 bytes**，SHA256 **B5F833DFC5D0EB71DA397B4EFA06EBEEE9B431B690A47D6AF40D77D8EABC557F**，与该revision文件树LFS oid一致。此为来源哈希比对，不是代码签名验证。模型及审计文件仅留`artifacts/M8/english-model-poc`，不分发；产品的27份许可资产和依赖锁不变。

使用官方inference.yml的436条字符字典，限定解析该固定YAML列表的简单语法并保留原顺序；空白类由当前引擎原有CTC解码添加。检测和方向模型沿用已经审计的V6Tiny/方向资源。读取公开源码确认了字典索引约定，未修改模型权重或推理库。

## 实际执行

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build artifacts/M8/english-model-poc/EnglishPoc.csproj -c Release -v quiet
# 独立进程，实际外层监测60秒/1GiB Private Bytes上限，只终止本次自有进程
Start-Process ./artifacts/M8/english-model-poc/bin/Release/net10.0-windows/EnglishPoc.exe -ArgumentList 'artifacts/M8/english-model-poc' -WindowStyle Hidden -Wait -PassThru
```

构建0警告0错误。加载约122.08ms成功；第一次对三行自建1000×300英文图推理时exit1，`passed=false`。失败为AggregateException内含IndexOutOfRangeException，公开堆栈位于`CompiledModel.TransposeShape → ResolveShapesFor → InferenceSession.Reshape → PaddleOcrRecognizer.Recognize`。没有成功识别结果，不计算准确率，不把“可加载”视作兼容。

实际程序/命令、固定官方文件、字典、生成图、build.log和report.json均保留在PoC目录；报告仅含试验路径与自有测试信息。原始失败未删除。

## 后续与边界

该结果只表明此固定英文模型与当前固定引擎组合未通过，不证明所有英文模型都不可用。后续可针对公开源代码分析动态形状支持，或在独立分支评估另一经许可审查的引擎；需要模型准确性、worker内存/超时和完整回归证据后才能集成。当前继续保留中英混合模型与不支持语言/缺包提示，不让OCR研究阻塞截图、贴图和正在进行的8小时稳定性验证。
