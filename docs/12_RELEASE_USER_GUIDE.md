# 发布、安装与使用手册草案
## 构建与发布（以实际项目结构为准）
`dotnet restore` → `dotnet build -c Release` → `dotnet test -c Release` → `dotnet publish src/SnapFusion.App/SnapFusion.App.csproj -c Release -r win-x64 --self-contained true`。具体安装器/单文件选项由 PoC 确认，避免与原生依赖冲突。

## 用户首次运行
运行程序→托盘出现图标→设置快捷键→截图→拖选→标注→复制/保存/贴图。OCR 语言包首次配置需本地可用；历史与录制存储位置可修改。

## 故障排查
热键不响应：检查冲突/管理员与普通进程焦点差异；截图错位：记录各屏分辨率/缩放/排列；贴图不可点击：托盘关闭穿透；OCR 不工作：检查离线引擎/语言包；录制失败：检查编码器/磁盘空间/受保护窗口。

## 发布检查表
版本号、变更记录、构建与测试结果、依赖许可证、文件签名（如采用）、干净系统安装/卸载、配置迁移、异常恢复、已知限制。
