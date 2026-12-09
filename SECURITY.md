# 安全策略

## 支持的版本

只有最新发布版会收到修复。请先确认问题在 [latest release](https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest) 上仍然存在。

## 报告漏洞

**请不要开公开 issue。** 用 GitHub 的私密报告通道：
[Security → Report a vulnerability](https://github.com/Toshihiko-Lin/Open-Revelare/security/advisories/new)

请附上：影响的版本与平台、复现步骤、以及触发所需的文件（如果是构造的图像文件，请压成 zip）。

这是一个个人维护的项目，没有 SLA，但我会尽快回复——通常几天之内。

## 这个程序的攻击面

有意保持得很小，知道边界在哪有助于判断什么算漏洞：

- **不联网**，唯一的例外是启动时向 GitHub / Gitee 的 release API 各发一次更新检查（只读，失败静默）。没有账号、没有遥测、不上传任何图像。
- **不改源文件。** 参数写在源文件旁边的 `.ncproj` 里。
- **本地文件解析是主要的攻击面。** RAW 解码走 [LibRaw](https://www.libraw.org/)，TIFF 走 LibTiff，8 位图像走 ImageSharp，嵌入的 RGB ICC 由 LittleCMS 转换，`.cube` LUT 由本仓库代码解析。恶意构造的图像文件导致崩溃、越界读写或任意代码执行——这些都算漏洞，请报告。
- macOS 版为 ad-hoc 签名，未经 Apple 公证；Windows 安装包未做代码签名。这是已知情况（个人项目无开发者证书），不必单独报告。

## ImageSharp 依赖审查（2026-11-04）

**8 位导入：** `RasterInput` 通过 ImageSharp 识别和解码 JPEG、BMP 和 PNG，并在分配像素缓冲区前检查位深、尺寸和内存预算。允许的解码器仅限这三种格式。TIFF / BigTIFF 由 `TiffIO` / LibTiff 处理。

当前固定使用 ImageSharp 3.1.12。4.1.2 修复了下列公告，但其 Release 构建需要另行申请的许可证；项目尚未配置该许可证。
以下例外仅针对已审查的调用路径，不代表依赖库本身没有漏洞。NuGet 审计和其他公告检查保持开启。

- [GHSA-j3p4-wp97-rph4](https://github.com/advisories/GHSA-j3p4-wp97-rph4)：本项目不调用 ImageSharp 的 `HistogramEqualization` 或使用 `HalfVector4`。
- [GHSA-j9gm-c75j-xc9q](https://github.com/advisories/GHSA-j9gm-c75j-xc9q)、[GHSA-jjfr-hcj7-qf5w](https://github.com/advisories/GHSA-jjfr-hcj7-qf5w)：本项目不使用 ImageSharp TIFF 编码器，TIFF 输出由 `TiffIO` / LibTiff 实现。
- [GHSA-wmxv-xphr-5c9g](https://github.com/advisories/GHSA-wmxv-xphr-5c9g)：涉及 ImageSharp 的 BigTIFF 解码路径。`RasterInput` 的解码器白名单排除了 BigTIFF，即使文件使用 JPEG、BMP 或 PNG 扩展名也是如此。
- [GHSA-gwg2-r3hj-4w44](https://github.com/advisories/GHSA-gwg2-r3hj-4w44)：`RasterInput` 读取嵌入的 ICC 原始字节并交由 LittleCMS 验证及转换，`JpegIO` 将 ICC 字节附加到输出 JPEG。这些路径均不访问 ImageSharp 的 `IccProfile.Entries` 或 CLUT 解析路径。
- [GHSA-v76p-62qx-wwq2](https://github.com/advisories/GHSA-v76p-62qx-wwq2)（CVE-2026-106118，影响 `3.0.0 ≤ x < 3.2.0`）：涉及 ImageSharp 分块传真压缩 TIFF 的解码。`RasterInput` 的解码器白名单排除了 TIFF，相关路径不可达。官方修复版本为 3.2.0，升级 ImageSharp 时应删除本例外。

生产代码还使用 ImageSharp 实现 `JpegIO` 的 JPEG 编码和 `OnnxDeepWbCorrector.ResizeForInference` 对内存中 `Rgb24` 数据的 Lanczos3 缩放。`RasterInput` 使用 ImageSharp 读取 8 位输入的 EXIF 方向。导出时，MetadataExtractor 2.9.3 提取源文件的 EXIF，程序仅重建可移植字段并交给 JPEG 编码器。
新增解码、ICC 解析、TIFF 编码或直方图均衡化调用时，必须重新审查并移除相应例外；获得许可证或替换依赖后应移除这些例外。

## 不算漏洞的情况

- 需要攻击者已经能在本机以同一用户身份执行代码的前提
- 更新检查被中间人劫持后诱导用户手动去下载——安装包本身不会被自动下载或执行
