# iPhone 照片清理 Implementation Plan

**Goal:** 可双击运行的 Windows 程序，备份 iPhone 照片、识别没意义的照片、确认后安全删除。

**Architecture:** `Core`（跨平台逻辑，全部可在 Linux 测试）+ `App`（Avalonia 界面，Windows 目标额外包含 WPD 设备访问）。昂贵的特征按 SHA-256 缓存在 SQLite，分类规则是纯函数，每次重新计算。

**Tech Stack:** .NET 10、Avalonia 12、MediaDevices 2、Magick.NET（HEIC 解码）、ONNX Runtime、Microsoft.Data.Sqlite、xUnit。

**Spec:** docs/superpowers/specs/2027-01-01-ios-photo-cleaner-design.md
**执行方式:** 当前会话内直接实现（用户已说“开工”）。

## Global Constraints
- 所有代码在 `ios-photo-cleaner/`，不动辅导系统；仓库公开，不提交照片和模型文件。
- 模型由 `tools/build_models.py` 下载（固定 SHA-256）并生成。
- 过期阈值 30 天；超大视频 200 MB；仅完全重复默认勾选。
- 运行时不发任何网络请求。

## Review Focus
1. 手机设为“自动”传输时文件被转码，大小不符 → 该照片不可删除，并提示改为“保留原片”。
2. 备份中途拔线 → 已完成的保留，再次运行从未完成处继续，不留下假“已校验”。
3. 备份后用户在电脑上删了/改了备份 → 禁止从手机删除。
4. 同名不同照片（不同文件夹的 IMG_0001）→ 不互相覆盖，不被当作同一张。
5. 损坏或无法解码的图片 → 不中断整体流程，不建议删除。

## Tasks
- [ ] **1 模型**：`tools/build_models.py` → `models/`（clip_visual_int8、labels.json、det、rec、face）。验收：量化前后同图余弦 > 0.95。
- [ ] **2 数据与分组**：`DeviceFile`、`PhotoAsset`、`AssetGrouper.Group(files)`、`IPhotoSource`、`FolderPhotoSource`。测试：实况配对、IMG_E 编辑版、AAE、跨文件夹同号不合并、同号不同图不合并。
- [ ] **3 备份**：`Library`(SQLite)、`BackupService.RunAsync`。测试：增量、断线续传、大小不符、损坏图片、同名冲突。
- [ ] **4 特征**：`ImageLoader`、`QualityMetrics`、`ClipModel`、`FaceDetector`、`TextReader`、`FeatureExtractor`。测试：真实样图与渲染的中文截图。
- [ ] **5 分类**：`Classifier.Classify(features, today)`、`SimilarGrouper`。测试：上表每一行规则、保护优先、30 天边界。
- [ ] **6 清理**：`CleanupService.RunAsync`、`DeletionListExporter`。测试：首张失败即停、备份被改则拒绝、同编号文件未校验则拒绝、日志。
- [ ] **7 界面与设备**：`WpdPhotoSource`（仅 Windows）、五步界面。验收：无头运行整个流程并截图。
- [ ] **8 打包**：win-x64 自包含发布、Windows CI、中文使用说明。
