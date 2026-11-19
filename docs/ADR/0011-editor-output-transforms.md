# ADR-0011：可撤销画幅变换与安全局部放大

- 日期：2026-11-07
- 状态：M4统一构建通过，新增20例变换及既有21例标注回归PASS；真实手工/硬件验收仍待
- 关联：EDT-004、EDT-002/005、T07/T08、ADR-0006/0008
- 基线：M3 `82c6ae4`；02只要求“裁剪、旋转、涂抹、放大、可选背景/边框”，以下给出最小明确语义

## 决策

采用轻量、非破坏的输出设置，而不为每次全图操作保留一个位图副本。`AnnotationDocument`的同一100步撤销栈保存对象列表引用与`ImagePresentation`值；裁剪、90°顺时针旋转、背景留白/边框和对象操作可交错撤销/重做。原图尺寸与对象坐标始终使用原图像素；输出尺寸另由裁剪、旋转、留白和边框计算。

`ImagePresentation`统一提供原图→输出矩阵及逆变换。Renderer、Surface预览、鼠标映射使用同一几何契约；旋转后的方向键移动按逆矩阵映射。选择边框等编辑装饰只在Surface绘制，不进入导出。裁剪支持拖选和可键盘操作的精确整数像素对话框；保留至少1×1像素，可撤销或恢复完整画幅。背景颜色留空保留透明，留白0–512像素，边框0–128像素。

涂抹定义为可选颜色/宽度的不透明实色画笔，不提供能取回原图的橡皮工具；它仍是可撤销对象，编辑会话内原图保留。局部放大定义为选中矩形中心的2倍放大，输出仍占该矩形；采样所有已合成的下层标注，不能直接取原图而重新揭示马赛克、模糊或涂抹下的内容。最多16个放大对象；放大与隐私处理累计面积共用64×1024×1024像素上限。

放大缓存以完整前序对象序列和值比对失效，不用可能碰撞的短哈希作为隐私正确性判断。放大缓存最多32MiB；单次超出缓存额度的合法放大不长期缓存。已有遮挡缓存继续独立受32MiB约束。输出不得超过128MiB BGRA像素预算；校验在写入撤销栈前完成，拒绝时保持当前文档和撤销状态。该预算不是整个进程峰值或最大图像流畅性承诺。

导出先提交合法属性与待完成手势；隐私标注提交失败时裁剪/旋转/背景也不能静默清掉待提交状态。最终RenderTargetBitmap结果重新复制到独立像素BitmapSource，不带原图元数据、Drawing树或可编辑图层；历史继续只收到这一合成结果。原导入BitmapSource不改变。

## 数据版本与集成

原9种工具且默认画幅的文档继续写schema1；出现新工具或画幅设置时写schema2。读取兼容1/2，schema1夹带新工具或非默认画幅被拒绝；旧客户端不应解释schema2。原`EditorView.Export()`、`HasEdits`、`ContainsPrivacyMask`、`Document.Changed`契约继续供App使用；新增`CropImage`、`RotateClockwise`、`SetBackground`供真实UI和测试调用，无额外包依赖。

使用WPF公开的[DrawingGroup组合](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.drawinggroup?view=windowsdesktop-10.0)与[Matrix行向量变换](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.matrix?view=windowsdesktop-10.0)。UI技能匹配WPF键盘导航/焦点规则，保持本机按钮、可见标签、错误在对话框内和Esc取消；没有引入新视觉系统或改写全局Ctrl+C/Ctrl+S。

## 验证范围与限制

新增`EditorTransformsTests.cs`覆盖逐像素裁剪/四种旋转、背景/边框/透明、十次混合撤销重做、预算拒绝、JSON版本、实色涂抹、放大采样已遮挡内容/缓存失效、正逆坐标、实际WPF按钮/撤销命令，以及失败遮挡不能被画幅操作绕过。既有AnnotationTests只按新增工具和schema2修正枚举样本，不删旧断言。

新增20例与旧21例已在主代理全量回归PASS，证据为`artifacts/M4/full-run/Integration.trx`，见[M4报告](../reports/M4-2026-11-07.md)。真实鼠标拖选/旋转后编辑、对话框键盘/缩放布局、大片图多放大对象耗时和最大预算内存仍需后续验收。若出现资源或隐私失败，停止该操作并保留编辑状态，不能回退导出原图。
