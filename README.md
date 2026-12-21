# Divoom USB Log

View live logs from compatible Divoom devices over USB. Connect a data cable to start capture. No COM port, baud rate or Android SDK setup is required.

## Downloads · 下载安装包

| Platform / 平台 | Installer / 安装包 |
| --- | --- |
| Windows 64-bit | [Download Windows x64 installer (.exe)](https://github.com/DivoomDevelop/divoom_debug_usb_log/releases/download/v0.1.1/Divoom-USB-Log-0.1.1-win-x64-setup.exe) |
| Mac — Apple silicon | [Download Mac Apple silicon installer (.dmg)](https://github.com/DivoomDevelop/divoom_debug_usb_log/releases/download/v0.1.1/Divoom-USB-Log-0.1.1-mac-arm64.dmg) |
| Mac — Intel | [Download Mac Intel installer (.dmg)](https://github.com/DivoomDevelop/divoom_debug_usb_log/releases/download/v0.1.1/Divoom-USB-Log-0.1.1-mac-x64.dmg) |

[Release notes · 发布说明](https://github.com/DivoomDevelop/divoom_debug_usb_log/releases/tag/v0.1.1) · [SHA-256 checksums · 文件校验](https://github.com/DivoomDevelop/divoom_debug_usb_log/releases/download/v0.1.1/SHA256SUMS.txt)

Version 0.1.1 is a test release. Windows x64 requires .NET Framework 4.8 and Microsoft WinUSB. The Windows installer is unsigned. On macOS 12 or later, open the DMG and drag the app to Applications. Mac apps are ad-hoc signed and not notarized by Apple.

## 使用方法

运行 Divoom USB Log，用 USB 数据线连接正常启动的设备。支持带 USB 日志固件的 Pixoo64、TimesGate、TimesCube 和 AstroToo（调试固件）。请先退出 U 盘或烧录模式。旧固件如未提供日志协议，需升级设备端固件。

### 保存日志 · Saving logs

- 每次启动都会询问保存目录，并记住上次选择的位置。选好目录后，每次成功连接都新建一个 UTF-8 日志文件。文件名按型号和本地时间生成，例如 `pixoo16_2026-12-21_9_29_59.log`。同名文件依次追加 `_1`、`_2`。
- 取消选择后仍可查看日志。点击 **手动保存** 导出点击时最近 10 MiB 的设备日志。超出容量后最早的内容会被替换。切换到其他设备或连接编号以及退出应用前，请先保存需要的内容。
- 点击 **自动保存** 并选好目录，会先写入当前连接已有的缓冲内容，再持续追加新日志。**停止自动保存** 后仍在内存中接收。暂停显示、搜索或清屏不会清除保存缓冲。断开连接后仍可手动保存。写入失败时请查看底部提示，重新选择可写目录。
- 自动保存的文件可以超过 10 MiB，请留意可用磁盘空间。文件中可能包含敏感信息，分享前请检查。

Choose a folder at startup to create a new log per connection. Cancel to keep only the latest 10 MiB in memory. Save a snapshot manually or enable automatic saving later to include the buffered data and continue recording.

### 连接与显示

- 单台设备连续出现两次后自动连接。多台设备会列出型号、USB 连接编号和序列号，点击一行即可查看。连接编号随 USB 连接分配，重插可能变化。切换连接会清空上一台的画面。
- **暂停显示**期间继续接收。Windows 用 Ctrl+F，Mac 用 ⌘F 搜索，回车查找下一处，点击**继续显示**回到最新日志。
- 窗口保留约 100 万字符，暂停时另有约 50 万字符的待显示缓冲。缓冲溢出会提示。每台设备同时支持一个接收窗口。
- 接收订阅建立后经默认控制台输出的运行日志。UART 保持原有输出。Boot ROM、引导程序、订阅前日志、直接写 UART 的内容和其他 ADB 会话的命令回显不在接收范围内。

## 更新工具 · Updates

启动时自动检查此 GitHub 仓库已发布的正式版和测试版，也可点击 **检查更新**。发现更高版本时，按钮会显示版本号。确认后下载对应系统和处理器的安装包，校验文件长度和 SHA-256。下载期间继续接收日志。Windows 确认后打开安装向导，Mac 打开校验后的 DMG。若未开启自动保存，请先手动保存再退出旧版。离线启动不影响 USB 采集。

The app checks GitHub Releases at startup and on demand, including prereleases. It verifies the matching installer before opening it. This updates the desktop app only.

## USB 和 ADB

三个安装包均包含 `divoom-adb`，集成 ADB 日志客户端和 [nusb](https://github.com/kevinmehall/nusb) 用户态 USB 传输组件。Windows 使用系统签名的 WinUSB，macOS 使用 IOKit。安装程序不会替换系统内核驱动。Windows 设备管理器出现黄色警告时，请先通过 Windows Update 更新驱动。详见 [USB 驱动说明](scripts/USB-Driver.txt)。

如已有本机 ADB 服务运行，程序通过 127.0.0.1 的 5037 端口复用它。否则直接通过 USB 连接。日志仅在本机显示或写入所选目录。

在安装目录运行 `divoom-adb devices -l` 可检查枚举结果。示例中的序列号只用于显示。

```text
ANY_SERIAL  device product:Divoom model:Pixoo64 device:divoom_log_v1 transport_id:7
```

## 新产品接入

1. 设备通过 USB ADB 公开 `product:Divoom` 和 `device:divoom_log_v1`。型号来自 `model`，使用字母、数字和下划线。直连模式要求 USB 厂商字符串为 `Divoom`，产品字符串与型号相同，ADB 接口为 `FF/42/01`。客户端不维护型号、VID/PID 或序列号白名单。相同序列号的设备只要 ADB 能分别枚举，就能按 `transport_id` 单独选择。
2. 接收端执行 `adb -t 7 shell -n divoom_log`。设备先返回一行 `DIVOOM_LOG/1 Pixoo64`，型号须与枚举结果一致，随后连续输出 UTF-8 文本。占用时返回 `DIVOOM_LOG/1 BUSY` 并关闭。主机断开后释放订阅。
3. 量产前应检查日志内容和调试访问权限，协议标识仅用于发现设备。

## 编译

安装 Rust stable 和 Python 3，按本机系统运行下列命令。构建结果位于 `release/`，使用 `cargo test --manifest-path bridge/Cargo.toml --locked` 运行通信组件测试。

| 平台 | 依赖 | 构建命令 |
| --- | --- | --- |
| Windows x64 | MSVC x64、.NET Framework 4.8、NSIS 3 | `.\scripts\build-windows.ps1` |
| Mac Apple silicon / Intel | Xcode 命令行工具 | `bash scripts/build-mac.sh` |

[构建工作流](.github/workflows/installers.yml) 分别使用 Windows x64、Apple silicon 和 Intel Mac 验证安装包。
