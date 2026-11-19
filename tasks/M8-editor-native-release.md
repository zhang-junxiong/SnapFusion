# M8：编辑工具原生释放位置

- 状态：自动化子范围已验证；产品不变，完整FR与物理输入待验。
- 需求：EDT-001/002/004。
- 映射：EditorView/EditorSurface/AnnotationDocument → EditorNativeGestureTests.NativeReleasePositionCompletesEveryDragTool。
- 新增九种工具36例：无最终移动消息的释放、最终边界/笔迹、实际捕获、重复释放与撤销重做像素。
- 测试夹具显式原生显示并移到现有指针下方，核对实际命中；未移动系统指针，原失败日志保留。
- 验证：构建0警告/0错误，202单测、72原生手势、30键盘/Esc相关用例通过。不是新全量；产品RC59固定包不变。
- [报告与真实命令](../docs/reports/M8-EditorRelease-2026-11-08.md)。后续补文字/编号交互和专用环境物理输入，既有光标首帧缺陷继续开放。
