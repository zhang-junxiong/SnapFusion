# 独立 OCR 语言切换 PoC

不属于产品解决方案或发布包。仅使用程序生成的英文、德文；不读取屏幕或剪贴板。首次构建前需准备经过许可证审查的固定资产；本次文件指纹、来源与许可边界见[试验报告](../../../docs/reports/M8-LanguageProviders-2026-11-07.md)。

资产位于项目根`tools/poc/TesseractLanguages/assets`：

- `package/lib/netstandard2.0/Tesseract.dll`和`package/x64/{leptonica-1.82.0.dll,tesseract50.dll}`，仅提取固定Tesseract5.2.0 nupkg中的这三个路径。
- `tessdata/eng.traineddata`、`tessdata/deu.traineddata`，来自报告所列固定官方revision。
- 此机器已经具有原生库所需运行库；PoC不安装运行库，不证明干净系统兼容。

从项目根执行：

```powershell
$env:DOTNET_ROOT=(Resolve-Path .tools/dotnet).Path
& .tools/dotnet/dotnet.exe build tools/poc/TesseractLanguages/TesseractLanguages.csproj -c Release -v quiet
& tools/poc/TesseractLanguages/bin/Release/net10.0-windows/TesseractLanguages.exe tools/poc/TesseractLanguages/assets artifacts/tesseract-languages/new-run
```

第二参数必须是新的或空的输出目录。成功时exit0且report.json四项为true；失败时检查该目录报告。原生缺包错误会写stderr并包含自有模型路径，此行为尚未接入产品日志。自动运行应给独立进程设置超时；具体已执行的受监督命令见报告。

另有公开原生版本API查询模式：`TesseractLanguages.exe --native-versions <上述资产目录> <新报告.json>`。它先验证两份DLL的固定SHA256，限制加载搜索目录，调用版本API并按契约释放返回内存；已有报告或坏DLL拒绝执行，exit2且仅输出固定错误码。不是二进制解析或反编译工具。

