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
- **本地文件解析是主要的攻击面。** RAW 解码走 [LibRaw](https://www.libraw.org/)，TIFF 走 LibTiff，JPEG、BMP 和 PNG 走 ImageSharp；嵌入的 RGB ICC 由 LittleCMS 转换。恶意构造的图像文件导致崩溃、越界读写或任意代码执行——这些都算漏洞，请报告。
- macOS 版为 ad-hoc 签名，未经 Apple 公证；Windows 安装包未做代码签名。这是已知情况（个人项目无开发者证书），不必单独报告。

## ImageSharp 输入边界

`RasterInput` 使用专用解码配置，仅注册 JPEG、BMP 和 PNG，仅导入第一帧。即使文件改了扩展名，也不能在这条路径调用 ImageSharp 的 TIFF 解码器。ICC 原始字节交给 LittleCMS，ImageSharp 不负责色彩转换。

当前固定使用 ImageSharp 3.1.12；3.2.1 的 Release 构建需要项目尚未配置的许可证。`Directory.Build.props` 的例外仅针对以下调用路径，NuGet 审计保持开启：

- [GHSA-wmxv-xphr-5c9g](https://github.com/advisories/GHSA-wmxv-xphr-5c9g)、[GHSA-v76p-62qx-wwq2](https://github.com/advisories/GHSA-v76p-62qx-wwq2)：输入配置未注册 TIFF / BigTIFF 解码器，TIFF 仍走 LibTiff。
- [GHSA-gwg2-r3hj-4w44](https://github.com/advisories/GHSA-gwg2-r3hj-4w44)：只复制嵌入 ICC 的原始字节，不调用 ImageSharp 的 `IccProfile.Entries` 或 CLUT 转换。
- [GHSA-j9gm-c75j-xc9q](https://github.com/advisories/GHSA-j9gm-c75j-xc9q)、[GHSA-jjfr-hcj7-qf5w](https://github.com/advisories/GHSA-jjfr-hcj7-qf5w)：未使用 ImageSharp 的 TIFF 编码器。
- [GHSA-j3p4-wp97-rph4](https://github.com/advisories/GHSA-j3p4-wp97-rph4)：未使用 `HistogramEqualization` 或 `HalfVector4`。

修改解码配置或升级依赖时，须重新审查并移除不再适用的例外。

## 不算漏洞的情况

- 需要攻击者已经能在本机以同一用户身份执行代码的前提
- 更新检查被中间人劫持后诱导用户手动去下载——安装包本身不会被自动下载或执行
