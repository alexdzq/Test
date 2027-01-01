# iPhone 照片清理

在 Windows 电脑上备份 iPhone 照片，找出多余和没意义的照片，由你确认后从手机删除。

识别全部在你的电脑上完成，照片不会上传，程序运行时不联网。

## 开始使用

1. 解压整个文件夹，双击 `iPhonePhotoCleaner.exe`。`models` 文件夹必须和它放在一起。
   程序没有购买数字签名，Windows 可能提示“已保护你的电脑”，点“更多信息 → 仍要运行”。
2. 用数据线连接 iPhone，解锁，在手机上点“信任”。找不到手机时，从微软商店安装“Apple 设备”后重新插线。
3. 在 iPhone 的“设置 → App → 照片”（旧系统是“设置 → 照片”）最下方，把“传输到 Mac 或 PC”设为“保留原片”。
4. 选好备份位置，点“开始备份并识别”。中途断开没关系，下次会接着来。
5. 逐类查看并勾选，点“从 iPhone 删除”。**第一次请只选一两张试试，并在手机上确认结果。**

需要 64 位 Windows 10 或 11。

## 照片怎么分类

| 类别 | 包括 | 说明 |
|---|---|---|
| 基本没意义 | 完全重复、全黑全白、误拍、严重模糊 | 只有完全重复的会自动勾选，每组留一张 |
| 多半已过期 | 取件码、验证码、付款码、外卖和打车截图、停车位置、拍的屏幕 | 满 30 天才列入 |
| 可以精简 | 相似照片、表情包、网图、200 MB 以上的视频 | 相似照片每组推荐保留最好的一张 |
| 不确定 | 其他截图、把握不大的照片 | 不建议删除 |
| 建议保留 | 人物、宠物、风景、文件证件、其他照片 | 含身份证、合同、病历、发票等字样的一律归到这里 |

识别会出错，删除前请看一遍。程序不判断是否闭眼，也读不到手机里的“个人收藏”标记。

## 怎样防止误删

- 每个文件备份后都会核对大小并重新读盘比对内容；没通过的不能删除。
- 删除前再次核对：手机上的文件没有改动，电脑上的备份还在且内容一致。
- 先删一张并确认它确实消失，不成功就立即停止。
- 实况照片、编辑过的版本作为一张照片整体备份和删除。
- 删除记录保存在备份文件夹的 `.photocleaner/library.db` 里。**请不要删除或移动备份文件夹里的内容。**

从电脑删除的照片可能不会进入手机的“最近删除”。需要找回时，从备份文件夹里取。

## 开启了“iCloud 照片”怎么办

这种情况下 iPhone 通常不允许从电脑删除；开启“优化 iPhone 储存空间”后，只存在云端的原图也备份不到。
你仍然可以备份和识别，然后点“导出待删清单”，照着清单在手机上删除。注意在手机上删除会同步到所有设备。

## 开发

需要 .NET 10 SDK 和 Python 3.11 以上。除了连接 iPhone，其余部分在 Linux 和 macOS 上也能开发和测试。

```
pip install -r tools/requirements.txt
python tools/build_models.py                 # 下载并生成模型，约 700 MB 下载量
dotnet test tests/PhotoCleaner.Tests
dotnet test tests/PhotoCleaner.UiTests       # 设置 UI_SHOTS=目录 可保存界面截图
dotnet run --project src/PhotoCleaner.App -f net10.0 -- --demo 照片文件夹的副本
```

`--demo` 把普通文件夹当作手机，删除时会真的删掉里面的文件，请使用副本。
推送到 GitHub 后会自动在 Windows 上测试并打包，在 Actions 页面下载 `iPhonePhotoCleaner-win-x64`。

## 使用的开源组件

CLIP ViT-B/32（MIT）、PP-OCRv3 / RapidOCR（Apache-2.0）、Ultra-Light-Fast-Generic-Face-Detector（MIT）、
ONNX Runtime（MIT）、Magick.NET（Apache-2.0）、MediaDevices（MIT）、Avalonia（MIT）。
测试图片来自 scikit-image 自带的公有领域和 CC0 样图，截图样例为程序生成。
