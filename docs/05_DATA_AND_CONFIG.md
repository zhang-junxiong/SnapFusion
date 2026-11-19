# 数据模型、存储与配置
## 文件布局（建议）
%LOCALAPPDATA%/SnapFusion/config.json、history.db、images/YYYY/MM、thumbs、logs、temp；支持便携模式时改为程序旁用户数据目录并提示写入权限。

## 核心实体
CaptureRecord(id UUID, captured_at UTC, image_path, width, height, source_kind, source_app_opt, favorite, tags, annotation_json_path, sha256, deleted_at)。
PinSession(id, image_ref, x_px, y_px, width_px, height_px, opacity, rotation, pass_through, topmost, monitor_id)。
RecordingJob(id, started_at, region, fps, output_format, state, temp_dir, output_path, error_code)。

## 配置规范
JSON 版本化，默认值明确，热键冲突验证，写入先临时文件再替换；升级迁移与回滚；敏感模式下不存历史和来源应用。

## 数据生命周期
历史容量默认建议 2GB（可配置）；清理时先清数据库关联再回收孤儿文件，启动时检测不一致；删除需明确“从历史移除”和“永久删除文件”的差别；录制临时文件崩溃后清理并允许恢复。

## 隐私
默认离线；禁止遥测、云上传；崩溃日志不得包含截图像素、OCR 文本、剪贴板文本；导出诊断包前展示清单与用户确认。
