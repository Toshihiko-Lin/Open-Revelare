# 安全策略

## 支持的版本

只在最新发布版上修复漏洞。报告前，请先在[最新发布版](https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest)上确认问题还能复现。

## 报告漏洞

**请通过 GitHub 私下报告漏洞。** [Security → Report a vulnerability](https://github.com/Toshihiko-Lin/Open-Revelare/security/advisories/new)

请写明受影响的版本和平台、复现步骤，并附上复现所需的文件。如果是专门构造的图像文件，请打包成 zip。

项目由我个人维护。我会尽快回复，通常是几天内，具体时间没有 SLA 保证。

## 这个程序的攻击面

应用尽量缩小攻击面。

- **核心图像处理完全离线。** 应用无需账号，不收集遥测数据，也不上传图像。它会向 GitHub / Gitee 查询发布版本，只读不写。应用更新和可选组件（Deep-WB 模型权重、PURE Neg 除尘组件）由用户主动下载，应用会用 SHA-256 校验下载内容。
- **源文件保持原样。** 应用把参数写进 `.ncproj` 工程文件，默认放在源文件旁。源目录只读时，工程存到用户配置目录下的 `rolls/`。
- **本地文件处理是主要的攻击面。** RAW 用 [LibRaw](https://www.libraw.org/) 解码，TIFF 用 LibTiff，8 位图像用 ImageSharp。LittleCMS 转换嵌入的 RGB ICC，本仓库的代码解析 `.cube` LUT，`OpenRevelare.Heif.Native`（libheif / x265）负责编码 HEIC。如果恶意构造的本地文件导致崩溃、越界读写或任意代码执行，可以报告。
- macOS 版使用 ad-hoc 签名，未经 Apple 公证。Windows 安装包没有代码签名。个人项目没有开发者证书，这两项都已知，不用单独报告。

## ImageSharp 依赖审查（2026-11-04）

**8 位导入**只允许 JPEG、BMP 和 PNG 这三种 ImageSharp 解码器。`RasterInput` 用 ImageSharp 识别和解码这些文件，分配像素缓冲区前会先检查位深、尺寸和内存预算。TIFF 和 BigTIFF 走 `TiffIO` / LibTiff。

项目目前固定使用 ImageSharp 3.1.12。下列公告中的漏洞已在 4.1.2 修复。该版本的 Release 构建需要单独申请许可证，项目还没有配置这张许可证。
例外只适用于下文列出并已审查的调用路径。依赖库本身的漏洞仍需留意，NuGet 审计和其他公告检查照常开启。

- [GHSA-j3p4-wp97-rph4](https://github.com/advisories/GHSA-j3p4-wp97-rph4) 涉及的 ImageSharp `HistogramEqualization` 和 `HalfVector4` 都没有在本项目中使用。
- TIFF 输出统一走 `TiffIO` / LibTiff，因此 ImageSharp TIFF 编码器的两个公告不适用于这条路径。[GHSA-j9gm-c75j-xc9q](https://github.com/advisories/GHSA-j9gm-c75j-xc9q)、[GHSA-jjfr-hcj7-qf5w](https://github.com/advisories/GHSA-jjfr-hcj7-qf5w)
- `RasterInput` 的解码器白名单排除了 ImageSharp 的 BigTIFF 解码路径。即使文件用了 JPEG、BMP 或 PNG 的扩展名，也不会走这条路径。[GHSA-wmxv-xphr-5c9g](https://github.com/advisories/GHSA-wmxv-xphr-5c9g)
- `RasterInput` 读取嵌入的 ICC 原始字节，由 LittleCMS 验证和转换。`JpegIO` 把 ICC 字节附到导出的 JPEG。两处都不会访问 ImageSharp 的 `IccProfile.Entries` 或 CLUT 解析路径。[GHSA-gwg2-r3hj-4w44](https://github.com/advisories/GHSA-gwg2-r3hj-4w44)
- CVE-2026-106118 影响 `3.0.0 ≤ x < 3.2.0`，涉及 ImageSharp 解码使用传真压缩的分块 TIFF。`RasterInput` 的解码器白名单排除了 TIFF，所以走不到这条路径。官方在 3.2.0 修复了此问题，升级 ImageSharp 时应删除这条例外。[GHSA-v76p-62qx-wwq2](https://github.com/advisories/GHSA-v76p-62qx-wwq2)

生产代码里，`JpegIO` 还用 ImageSharp 编码 JPEG，`OnnxDeepWbCorrector.ResizeForInference` 用它对内存中的 `Rgb24` 数据做 Lanczos3 缩放。`RasterInput` 也用它读取 8 位输入的 EXIF 方向。导出时，MetadataExtractor 2.9.3 从源文件提取 EXIF，应用只重建可移植的字段，再交给 JPEG 编码器。
如果新增解码、ICC 解析、TIFF 编码或直方图均衡化调用，必须重新审查并移除相应例外。拿到许可证或换掉依赖后，应移除这些例外。

## 不算漏洞的情况

- 攻击者必须已经能在本机以同一用户身份执行代码。
- 中间人劫持更新检查，诱导用户自行打开站外链接下载文件。应用内下载更新必须由用户主动发起，安装前还会校验 SHA-256。
