<p align="center">
  <img src="docs/assets/logo.png" width="96" alt="OpenRevelare">
</p>

<h1 align="center">OpenRevelare</h1>

<p align="center">
  <img src="src/OpenRevelare.Gui/Assets/branding/contact-sheet-wordmark.png" width="480" alt="OpenRevelare">
</p>

<p align="center">
  <b>负片与反转片的开源数字暗房</b><br>
  <sub>按卷校准、修图与导出相机翻拍 RAW 和扫描仪文件。</sub>
</p>

<p align="center">
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64%20installer-1677ff?style=for-the-badge&logo=windows11&logoColor=white"></a>
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="Linux x86_64" src="https://img.shields.io/badge/Linux-x86__64%20AppImage-e95420?style=for-the-badge&logo=linux&logoColor=white"></a>
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="macOS" src="https://img.shields.io/badge/macOS-Apple%20Silicon%20%7C%20Intel-111111?style=for-the-badge&logo=apple&logoColor=white"></a>
</p>

<p align="center">
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/Toshihiko-Lin/Open-Revelare?display_name=tag&sort=semver"></a>
  <a href="https://github.com/Toshihiko-Lin/Open-Revelare/actions/workflows/ci.yml"><img alt="CI build status" src="https://github.com/Toshihiko-Lin/Open-Revelare/actions/workflows/ci.yml/badge.svg"></a>
  <a href="LICENSE"><img alt="GNU GPL v3" src="https://img.shields.io/badge/license-GPL--3.0--only-2ea44f.svg"></a>
</p>

<p align="center"><a href="README.md">English</a> &nbsp;·&nbsp; <a href="#项目概览">简体中文</a></p>

<p align="center">
  <a href="#下载安装与快速上手">下载安装</a> &nbsp;·&nbsp;
  <a href="#工作流与界面">工作流与界面</a> &nbsp;·&nbsp;
  <a href="#功能与性能">功能与性能</a> &nbsp;·&nbsp;
  <a href="#文档与技术参考">文档参考</a> &nbsp;·&nbsp;
  <a href="#常见问题与已知限制">常见问题</a> &nbsp;·&nbsp;
  <a href="#从源码构建与命令行">构建与 CLI</a> &nbsp;·&nbsp;
  <a href="#许可证与第三方组件">许可证</a>
</p>

---

## 项目概览

OpenRevelare 2.0 是一款处理负片与反转片的独立数字暗房。它使用 C# / .NET 8 与 Avalonia 编写，运行在 Windows、Linux 和 macOS 上，可直接导入相机翻拍的 RAW、扫描仪输出的 TIFF 或兼容 DNG，以及 8 位 JPEG、BMP 和 PNG。所有计算均在本地完成，不改动原片，也不需要账号、订阅或其他配套修图软件。

软件把「底片物理反演」与「成片创意调整」拆成两个独立阶段：

| 阶段 | 作用域 | 负责内容 |
|---|---|---|
| **底片物理校准** | 整卷基线与单帧覆盖 | 片基透射率、密度端点、通道平衡，以及镜头校正、LCC 平场等输入校正 |
| **三模式成片调整** | 整卷工作流与独立单帧编辑 | **标准**、**电影 DI** 与**相纸放印**各自保留成片参数，切换模式不会互相覆盖 |

<sub>新建负片卷默认采用 DiV3 管线。打开或保存 v1/v2 旧工程时会保留原有渲染结果，需要时可自行迁移至 DiV3。</sub>

---

## 工作流与界面

<sub>以下 2.0 界面截图均使用程序生成的虚拟样片，用于说明各工作区的布局与设计思路。</sub>

<br>

### 底片物理校准

在密度域一次性测好并锁定整卷片基、通道平衡与密度端点，让 DiV3 负片的三种成片模式都从同一物理基线出发。碰到个别曝光严重偏离的照片，只在该帧启用单帧覆盖即可挽救，不会打乱整卷的色彩基准。

<p align="center">
  <img src="docs/assets/v2/calibration-zh.png" width="100%" alt="底片物理校准"><br>
  <sub>整卷片基与密度端点校准，支持按单帧独立覆盖。</sub>
</p>

<br>

### 标准模式

面向日常修片的场景线性工作流。**标准模式**将校准后的底片密度重建为场景线性光，在 SDR 与 HDR 下通过解析肩部曲线平缓承接高光，并提供白平衡、影调、三区色彩平衡、曲线与 OKLCh 自然饱和度等熟悉工具。如果想在别的软件里继续调色，可以在成片调整之前把重建出的正像导出为 32 位浮点**场景线性正像 DNG 1.4**。

<p align="center">
  <img src="docs/assets/v2/mode-standard-zh.png" width="100%" alt="标准模式"><br>
  <sub>场景线性光重建，兼顾 SDR/HDR 高光过渡与日常修片控制。</sub>
</p>

<br>

### 电影 DI

借鉴电影数字中间片管线，**电影 DI** 将底片校准、Cineon 印片配光、成像变换与输出微调拆成 `01`–`04` 串行节点。在支持的节点上，可以随时单独检视中间输出或旁路该节点，原有参数会完整保留。用二维印片调光轮围绕 **Cineon 码值 470** 调整配光、LUT 前曝光与反差，按 <kbd>L</kbd> 可切至 Cineon Log 视图，也可导出 32 位浮点 **Cineon 印片密度 TIFF**（可选基础密度或包含 LUT 前配光）。

DiV3 v7 在电影 DI 下提供两条输出分支：

- **现代数字电影**：ACES 2 观看变换可选「现代显示」或「忠于电影」，同时也提供经典 DRT 与显示域创意 LUT。
- **模拟拷贝片**：内置 8 款采用 MIT 许可的 SDR/HDR 成对印片，可在 LUT 图库中实时预览；自定义 Cineon `.cube` LUT 可按文件夹分类并在面板里搜索。
  - *内置印片*：Kodak VISION 2383、Kodak VISION Premier 2393、Fujifilm Eterna-CP 3513DI、Fujifilm Eterna-CP 3523XD、Kodak 2302 B&W、Kodak 5383、Kodak 5384 与 Kodak EXR 5386。
  - *映射标准*：每款印片的两个版本都将码值 `470` 映射到 D65 中灰、码值 `1023` 映射到 D65 白（SDR 采用 Rec.709 Gamma 2.4；HDR 采用 BT.2020 PQ）。

<p align="center">
  <img src="docs/assets/v2/mode-cinema-di-zh.png" width="100%" alt="电影 DI 模式"><br>
  <sub>围绕 Cineon 470 的 01–04 串行节点调色台，提供数字电影与模拟拷贝片双分支。</sub>
</p>

<br>

### 相纸放印

**相纸放印**按真实暗房放大的逻辑组织，在 SDR 下模拟光学放大机与银盐相纸的反射观感，而不是套用静态滤镜预设。铺满工作区的背光观片台支持叠放片夹与换片，用灰卡和暗部测光拟合相纸响应后，可通过曝光试条、号数试片与校色环反复对比 F-stop 定时曝光和滤色包配比。

- **相纸选项**：6 款实测相纸曲线（Kodak Endura Premier、Portra Endura、Supra Endura、Ultra Endura、Ektacolor Edge 与 Ilford MGFB 00、0–5 号），加上派生的 **Neutral RA-4** 中性参考。
- **放大机与尺框**：按真实硬件建模的 YMC 二向色滤色头与 RGB LED 加色放大机头；在尺框上做光学裁切，导出时可选保留纸基白边。
- **放印细调**：纸黑可在「物理纸面打样」与「屏幕黑点适配」间切换，并支持纸前反差（`K`）、预闪、哑光质感与黑白调色。

<p align="center">
  <img src="docs/assets/v2/mode-darkroom-zh.png" width="100%" alt="相纸放印模式"><br>
  <sub>基于实测相纸曲线与光学放大机建模的 SDR 银盐放印模拟。</sub>
</p>

<br>

### 图库与浮动修补工具

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/library-zh.png" width="100%" alt="图库"></p>
      <b>图库与工程恢复</b><br>
      <sub>以「整卷」为最小归档单位，通过缓存印样封面直接查看多卷的成片模式与校准状态，无需重解 RAW；源目录或 <code>.ncproj</code> 移动后可无损重定位恢复。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/tool-dust-crop-zh.png" width="100%" alt="浮动除尘与裁切工具箱"></p>
      <b>浮动除尘与裁切工具箱</b><br>
      <sub>支持跨模式悬浮或拆到副屏，局部修补和裁切不会打断当前成片视图；在一个面板里整合可选 PURE Neg AI、红外通道与手动修补。</sub>
    </td>
  </tr>
</table>

<br>

### 设备校准中心与核心功能弹窗

从「设置 → 设备校准…」打开**设备与色彩校准中心**。相机翻拍时，支持暗场、无片场、LCC 平场和 RGB 窄带光源解耦校准，并可用拍有 ColorChecker Classic 24 色卡的负片求解 6 或 10 参数 `FilmSystemProfile`，再另用一张色卡负片独立验证。扫描仪方面，兼容 SilverFast、VueScan 的 IT8 流程以及 ArgyllCMS，并会阻止输入 ICC 变换被重复应用。对于专业文物翻拍、商业归档或科研工作，[DiVERE](https://github.com/flipswitchingmonkey/DiVERE) 依然很实用，也是这里 MIT 许可相纸曲线数据的来源。

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-device-calibration-zh.png" width="100%" alt="设备与色彩校准中心"></p>
      <b>设备与色彩校准中心</b><br>
      <sub>按任务引导完成暗场/无片场、RGB 窄带解耦、LCC 平场、ColorChecker 24 建模及扫描仪 IT8/ICC 接入，并防止输入 ICC 重复应用。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-export-zh.png" width="100%" alt="导出与科学交接"></p>
      <b>导出与科学交接</b><br>
      <sub>按输出用途分组：成片图像（JPEG、10 位 HDR HEIC、16 位 TIFF）、外部调色 DNG 以及 32 位浮点科学交接（场景线性 DNG 1.4 与 Cineon 对数 TIFF），保持精确 ICC 契约。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-split-zh.png" width="100%" alt="底片分割工作台"></p>
      <b>底片分割工作台</b><br>
      <sub>面向扫描条片与翻拍长条的非破坏性拆帧工具。自动检测画格并支持倾角拉直、单帧朝向与裁切余量调整，已校好的布局可直接复用到同卷其余同向条片。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-contact-sheet-zh.png" width="100%" alt="整卷印样预览"></p>
      <b>整卷印样预览</b><br>
      <sub>把整卷整理成带胶卷、相机、ISO 与工艺信息的归档印样，可选浅色或深色纸面，支持 SDR 与 HDR 导出。</sub>
    </td>
  </tr>
</table>

<details>
<summary><b>更多实用弹窗：导入向导、LUT 库、整卷同步与偏好设置</b></summary>

<br>

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-import-zh.png" width="100%" alt="导入向导"></p>
      <b>导入向导</b><br>
      <sub>在建卷或追加文件时先定好底片类型、是否拆帧、分析策略及设备/光源配置，让反转管线从第一帧起就落在正确的色彩域。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-lut-library-zh.png" width="100%" alt="LUT 库"></p>
      <b>LUT 库</b><br>
      <sub>集中管理自定义 <code>.cube</code> 3D LUT，并标明输入/输出色彩契约状态，避免把显示域 LUT 误用到 Cineon 对数信号上。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-sync-zh.png" width="100%" alt="整卷同步"></p>
      <b>整卷同步</b><br>
      <sub>把批量同步拆成校准层、当前工作流层与通用影调层，整卷同步观感时也能保留单帧的单独微调。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-preferences-zh.png" width="100%" alt="偏好设置"></p>
      <b>偏好设置</b><br>
      <sub>统一管理主题、语言、GPU 加速、<code>MemoryProfile</code> 内存策略以及缓存和可选模型目录；用户数据目录透明可见，升级或卸载均不丢失工程。</sub>
    </td>
  </tr>
</table>

</details>

---

## 功能与性能

| 类别 | 能力说明 |
|---|---|
| **反转与底片校准** | 彩色与黑白负片的 Cineon 密度域反转、自动校准、整卷锁定与单帧覆盖，以及反转片白/黑端点校准 |
| **三种成片工作流** | 标准模式场景光重建、电影 DI 双分支调色、相纸放印反射式 SDR 印样模拟 |
| **设备与镜头校正** | 相机和扫描仪配置、ColorChecker Classic 24、LCC 平场、窄带光源解耦（Path A）、内嵌镜头元数据或 Lensfun 离线匹配、畸变与暗角校正 |
| **拆帧与 135 裁切** | 三栏拆帧工作台处理扫描条片和相机 RAW：重检画格、拉直、设定方向、同卷复用布局，或将单帧导出为无损 16 位 TIFF。[135 自动裁切](docs/auto-crop-135.md)支持画面 3:2 或带边框 37:35 |
| **除尘与裁切** | 浮动或可分离工具箱、可选 PURE Neg AI、VueScan RGBI DNG 与多页红外 TIFF、支持 <kbd>Alt</kbd> + 单击取样的手动修补与去划痕工具、羽化、不透明度及污点检视（<kbd>A</kbd>） |
| **工作区与示波器** | 可调大小面板、直方图、波形图、RGB 分量图、矢量示波器、整卷同步、虚拟副本、撤销/重做、归档印样与 `MemoryProfile` |
| **成片输出** | 16 位 TIFF、JPEG（含 HDR 增益图 JPEG，受支持分支采用 Matched Base v2）、10 位直接 PQ 或 Adaptive HDR HEIC、16 位成片线性 DNG、sRGB / Display P3 / Adobe RGB 等色彩管理 SDR 输出的精确 ICC、导出模板、缩放与锐化 |
| **科学交接** | 32 位浮点场景线性正像 DNG 1.4、32 位浮点 Cineon 印片密度对数 TIFF，以及适用旧版和反转片工作流的 32 位浮点场景线性 ACEScg TIFF |
| **诊断与归档** | 单帧报告记录输入域、片基来源与反转参数；CLI 输入审计；胶片拍摄 EXIF 与器材库；浅色/深色版式、印有卷信息并支持 HDR 导出的整卷印样 |

**支持的文件格式：** 导入支持 `DNG`、`NEF`、`CR2`/`CR3`、`ARW`、`RAF`、`RW2`、`ORF`、`PEF`、`IIQ`、哈苏/Flextight `.fff`、`TIFF`，以及 8 位 `JPEG`（`.jpg`、`.jpeg`、`.jpe`、`.jfif`）、`BMP` 和 `PNG`。`HEIC` 仅用于导出（10 位直接 PQ 或 Adaptive HDR）。

**本地处理、GPU 加速与内存策略：** CLI 与图形界面共用一套 CPU Core，在本地完成反转与色彩管理，源文件始终保持原样。在受支持的 Windows（D3D11）和 macOS（Metal）设备上，软件会自适应启用 GPU 加速缩放、锐化、导出时合并缩放与锐化，以及 3D 印片 LUT 插值；DiV3 标准模式和符合条件的彩色相纸放印还可直接复用留在 GPU 上的底片数据完成成片计算。校准阶段会把 GPU 结果与 CPU 核对，必要时回退至 CPU（详见 [GPU 计算](packaging/compute/README.md)）。在偏好设置中可将 `MemoryProfile` 设为「自动」「低内存」或「高性能」，并可实时查看内存用量、手动释放缓存。

---

## 下载安装与快速上手

前往 [GitHub Releases](https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest) 下载对应平台的发行包，包内已包含 .NET 运行时。

| 平台 | 发行包 | 状态与要求 |
|---|---|---|
| **Windows 10/11 x64** | `setup.exe` | 正式版；无需额外依赖 |
| **Linux x86_64** | `.AppImage` | 公测版；glibc ≥ 2.35 |
| **macOS Apple Silicon** | `-arm64.dmg` | 公测版；macOS 12+，尚无真机验证 |
| **macOS Intel** | `-x86_64.dmg` | 公测版；macOS 12+，尚无真机验证 |

<details>
<summary><b>平台安装提示（Windows / macOS / Linux）</b></summary>

<br>

- **Windows：** 若弹出 SmartScreen 提示，选择「更多信息 → 仍要运行」。
- **macOS：** 首次启动若提示无法验证开发者，在「系统设置 → 隐私与安全性 → 仍要打开」中放行，或执行：

  ```bash
  xattr -dr com.apple.quarantine /Applications/OpenRevelare.app
  ```

- **Linux：**

  ```bash
  chmod +x OpenRevelare-*.AppImage && ./OpenRevelare-*.AppImage
  ```

  若无法直接启动，可追加 `--appimage-extract-and-run`。Linux 当前预览会退回 SDR，但仍可编辑与导出 HDR。

</details>

### 第一卷流程

初次上手可以先读 [第一卷指南](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.md)（在应用的「帮助」菜单中也能随时打开）。

1. **导入底片：** 选入源文件并填写卷信息。已有保存过的设备配置可直接选用，长条片也可以在这里拆成单帧。
2. **校准底片：** 测定整卷的片基、通道平衡与密度端点。确认满意后锁定基线，个别曝光异常的帧再单独覆盖校准参数。
3. **选择成片工作流：** 负片可在**标准**模式修片、在**电影 DI** 调色，或在**相纸放印**里模拟银盐放大；反转片使用独立的白端与黑端校准。
4. **除尘与裁切：** 打开**除尘与裁切**工具箱检查修补效果、拉直画面并选定裁切框；工具箱可悬浮在工作区上方，也能拆成独立窗口。
5. **导出与归档：** 导出成片、科学交接文件或带卷信息的整卷印样。请把原片、工程文件和工程引用的素材一起备份，方便以后随时重新处理。

> [!NOTE]
> 软件会自动保存所有改动。源目录可写时，`.ncproj` 工程直接存在源文件旁；源目录只读时，则存到个人 `rolls` 目录（见下方**默认数据、缓存与工程目录**）。

---

## 文档与技术参考

| 分类 | 文档 |
|---|---|
| **使用指南** | [第一卷](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.md) · [操作指南](src/OpenRevelare.Gui/Assets/docs/GUIDE.md) · [技术原理](src/OpenRevelare.Gui/Assets/docs/THEORY.md) |
| **技术参考** | [文档索引](docs/README.md) · [色彩管理架构](docs/color-management-architecture.md) · [扫描仪 DNG](docs/scanner-dng.md) · [印片包说明](tools/print-stocks/README.md) |
| **项目与规范** | [更新日志](CHANGELOG.md) · [参与贡献](CONTRIBUTING.md) · [安全政策](SECURITY.md) · [第三方声明](THIRD_PARTY_NOTICES.txt) |

<details>
<summary><b>工作原理：密度公式与 DiV3 处理管线</b></summary>

<br>

核心管线先将透射率 `T` 换算为对数密度：

$$D = -\log_{10}(T)$$

随后依次执行片基归一化、密度域白平衡与反转计算：

$$T_{norm} = T / T_{base}$$

$$D_{corr}[c] = D[c] \times w_{high}[c] + w_{offset}[c]$$

$$T_{pos} = 10^{\left(\frac{R_{out}}{D_{max}[c]}D[c]-R_{out}\right)}$$

DiV3 先将输入线性化，再按需执行光学校正、LCC 平场与窄带光源解耦（Path A）。扣除片基并在密度域平衡各通道后，反转生成 `PreparedFilm`（带填充遮罩、经指数运算得到的印片密度）。接下来，**标准**模式重建场景线性光，**电影 DI** 在 Cineon 印片密度域调色，**相纸放印**计算相纸反射率。进入显示或导出前，启用色彩管理的 SDR 图像经由精确 ICC 转换，HDR 图像则走扩展线性输出路径。完整信号与文件交接契约见[色彩管理架构](docs/color-management-architecture.md)。

</details>

<details>
<summary><b>默认数据、缓存与工程目录</b></summary>

<br>

| 内容 | Windows | Linux / macOS |
|---|---|---|
| 设置与卷索引（`settings.json`、`catalog.json`） | `%APPDATA%\OpenRevelare\` | `$XDG_CONFIG_HOME/OpenRevelare/` |
| 印样缓存 | `%LOCALAPPDATA%\OpenRevelare\sheets\` | `$XDG_CACHE_HOME/OpenRevelare/sheets/` |
| DNG 解码缓存（Adobe 转换的 DNG） | 默认位于源文件旁的 `.revelare-cache/` | 同左 |
| 自定义 LUT | `%LOCALAPPDATA%\OpenRevelare\luts\` | `$XDG_DATA_HOME/OpenRevelare/luts/` |
| 设备校准配置 | `%LOCALAPPDATA%\OpenRevelare\device-calibrations\` | `$XDG_DATA_HOME/OpenRevelare/device-calibrations/` |
| 胶片系统配置 | `%LOCALAPPDATA%\OpenRevelare\film-system-profiles\` | `$XDG_DATA_HOME/OpenRevelare/film-system-profiles/` |
| 可选 Deep-WB 模型 | `%LOCALAPPDATA%\OpenRevelare\models\net_awb.onnx` | `$XDG_DATA_HOME/OpenRevelare/models/net_awb.onnx` |
| 工程文件 | 源目录可写时存于源文件旁（`.ncproj`）；否则位于 `%APPDATA%\OpenRevelare\rolls` | 源目录可写时存于源文件旁；否则位于 `$XDG_CONFIG_HOME/OpenRevelare/rolls/` |

XDG 配置、缓存与数据根目录默认分别对应 `~/.config`、`~/.cache` 与 `~/.local/share`。可通过 `OPENREVELARE_CONFIG_DIR` 和 `OPENREVELARE_DATA_DIR` 更改配置与数据根目录；缓存路径与大小上限同样可在偏好设置中调整（自定义印样缓存会使用 `.revelare-sheets/` 子目录）。卸载软件不会删除这些数据。

</details>

## 常见问题与已知限制

<details>
<summary><b>可以导入 8 位扫描件吗？</b></summary>

<br>

可以。JPEG、BMP 和 PNG 若嵌入了 RGB ICC 配置则优先采用，未嵌入时按 sRGB 处理；仅读取 RGB 通道并忽略透明度。新扫负片建议使用每通道 16 位 TIFF，反转后暗部更不容易出现色带。

</details>

<details>
<summary><b>修片会改动原片吗？</b></summary>

<br>

不会。所有编辑都存在 `.ncproj` 工程文件里。即便已经导出 TIFF，也建议把原片、工程、自定义 LUT 和校准参考文件一起备份，方便日后重调。

</details>

<details>
<summary><b>为什么 HDR 在其他软件里看起来不同？</b></summary>

<br>

HDR 观感取决于操作系统、显示器与看图软件（Linux 预览也会退回 SDR）。整卷导出前，建议先导出一张在目标看图软件里核对效果。

</details>

<details>
<summary><b>必须安装智能色偏修正模型吗？</b></summary>

<br>

不需要。如需使用 Deep-WB，可在同意许可后单独下载。该模型按非商业的 **CC BY-NC-SA 4.0** 授权，独立于软件主体的 GPL 许可，安装前请先阅读[模型许可说明](models/README.md)。

</details>

<br>

### 已知限制

- 8 位扫描件反转后可能出现色带（暗部更明显），新扫描优先使用 16 位输入。
- Linux 上预览会退回 SDR 并在界面注明，HDR 编辑与导出仍正常可用。
- macOS 原生呈现仍待真机验证，CPU 渲染与 TIFF 导出均可用。
- 内置印片为模拟效果，相纸曲线为实测参考数据，两者均无针对单一乳剂的实验室认证。

> [!TIP]
> 反馈问题请前往 [GitHub Issues](https://github.com/Toshihiko-Lin/Open-Revelare/issues)，并附上系统版本、所用工作流、相机或扫描仪型号、输入格式及错误信息。附带复现文件时，请只上传您有权公开的素材。

## 从源码构建与命令行

构建环境需要 **.NET 8 SDK**、**Python 3.12+**、**CMake 3.21+** 和 **C/C++ 工具链**（Windows 用 Visual Studio 2022 C++，macOS 用 Xcode 命令行工具，Linux 用 GCC/Clang）；在 x64 上构建 HEIC 还需确保 `PATH` 里有 **NASM 2.13+**。首次构建原生依赖会自动下载并按固定校验值核对源码。

<details>
<summary><b>构建原生依赖、编译测试并运行</b></summary>

<br>

获取源码：

```bash
git clone https://github.com/Toshihiko-Lin/Open-Revelare.git
cd Open-Revelare
```

在 **Windows（PowerShell）** 构建原生依赖：

```powershell
./packaging/lcms/build-windows.ps1
./packaging/libraw/build-windows.ps1
python packaging/compute/build.py
python packaging/heif/build.py
./packaging/windows/build-win32-presenter.ps1
```

在 **Linux / macOS** 构建原生依赖：

```bash
bash packaging/lcms/build-unix.sh
bash packaging/libraw/build-unix.sh
python3 packaging/compute/build.py
python3 packaging/heif/build.py
```

如需构建 macOS 原生呈现模块，请在 macOS 上另行运行 `bash packaging/macos/build-macos-presenter.sh`。

编译、测试并启动界面：

```bash
dotnet build OpenRevelare.sln -c Release -warnaserror
dotnet test OpenRevelare.sln -c Release --no-build
dotnet run --project src/OpenRevelare.Gui -c Release
```

原生依赖构建说明：[LibRaw](packaging/libraw/README.md) · [Little CMS](packaging/lcms/README.md) · [HEIC](packaging/heif/README.md) · [GPU compute](packaging/compute/README.md)。平台打包与发布检查见 [RELEASE.md](RELEASE.md)。

</details>

<details>
<summary><b>命令行工具（CLI）示例与交接参数</b></summary>

<br>

CLI 与 GUI 共用同一套渲染和导出代码：

```bash
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o standard.tiff --workflow modern
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o digital.tiff --workflow di --cinema-branch digital --drt aces2
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o print.tiff --workflow di --cinema-branch film-print --print-stock or.vision2383.d65@1
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o darkroom.tiff --workflow darkroom --paper kodak-endura-premier
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o scene-linear.dng --dng-scene-linear
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o cineon-base.tiff --raw-handoff
dotnet run --project src/OpenRevelare.Cli -- audit-input --input neg.tiff --output input-audit.json
```

对于缺少可用 ICC 的 TIFF，可用 `--input-linear` 或 `--input-srgb` 二选一指定输入域。反转计算使用校准后的两个密度端点与输出范围；旧参数 `--d-max`、`--grade`、`--pivot` 和 `--scan-exposure-ev` 仍可传入但不再生效。

- `--dng-scene-linear`：在创意白平衡、曝光与显示高光压缩之前导出 32 位浮点 DNG 1.4 正像。
- `--raw-handoff`：将基础 Cineon 印片密度写入无 ICC 的 32 位浮点 TIFF。
- `--intent none`：在电影 DI 下导出带 LUT 前配光的版本；在旧版或反转片工作流下导出带 ICC 的 32 位浮点场景线性 ACEScg TIFF。

</details>

<br>

参与开发前请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。标定实验记录见 [`docs/calibration/`](docs/calibration/)，色彩管理设计记录见 [`docs/color-management-architecture.md`](docs/color-management-architecture.md)。

---

## 许可证与第三方组件

- **项目主体代码**采用 **GPL-3.0-only** 许可（[LICENSE](LICENSE)）。
- **自动灰尘检测（MIT）** 使用来自 [easonzhangbin 维护的 PURE Neg](https://github.com/easonzhangbin/PURENeg) 与 [Magnus Holmes 开发的 film-dust](https://github.com/magholmes/film-dust) 引擎的代码，并固定在[集成 fork](https://github.com/Toshihiko-Lin/PURENeg) 的指定版本。组件范围、版本与许可声明见 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)。可选的 PURE Neg 训练数据导出由用户从已审核或已应用的样本中手动挑选，默认不选中任何样本（详见[训练数据包格式与隐私说明](docs/pureneg-training-pack.md)）。
- **可选 Deep-WB 模型（CC BY-NC-SA 4.0）：** `models/net_awb.onnx`（Deep White-Balance Editing）按 **CC BY-NC-SA 4.0** 单独授权，不在本项目 GPL 范围内（详见 [models/README.md](models/README.md) 与 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)）。默认安装包已内置 ONNX 运行库，模型权重可在首次使用「智能色偏修正」时接受许可下载，或运行 `OpenRevelare.Cli --install-deep-wb`；若 GitHub 无法访问会自动切换至 [Gitee 国内镜像](https://gitee.com/Toshihiko-Lin/openrevelare-models/releases/download/deep-wb-v1/net_awb.onnx)，也支持手动下载离线安装。
- **印片与相纸曲线（MIT）：** 8 款成对 SDR/HDR 印片基于 Jan Lohse 的 MIT 许可光谱胶片模型 [spectral_film_lut](https://github.com/JanLohse/spectral_film_lut) 生成（[印片包说明](tools/print-stocks/README.md)）；暗房实测相纸特性曲线来自 DiVERE（Copyright © 2025 V7，MIT）。详见 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)。
- **色彩变换与镜头数据库：** ACES 2 前向输出变换改编自 [aces-core](https://github.com/aces-aswf/aces-core)（**Apache-2.0**）；离线镜头识别使用未修改的 [Lensfun](https://github.com/lensfun/lensfun) 标定数据库（**CC BY-SA 3.0 Unported**，未引入 Lensfun 库代码）。其余随程序分发的依赖与本地兼容夹具见 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)。
- **其他技术参考：** darktable 的 `negadoctor` 与 [LightSourceDecouple](https://github.com/karasuyasabou/LightSourceDecouple)。

## 致谢与支持

特别感谢 **[easonzhangbin 与 PURE Neg 贡献者](https://github.com/easonzhangbin/PURENeg)** 分享胶片除尘工作，也感谢 **[Magnus Holmes](https://github.com/magholmes/film-dust)** 开发底层 film-dust 引擎，OpenRevelare 的自动灰尘检测正建立在这些成果之上。欢迎访问 PURE Neg 原项目体验完整除尘流程并支持作者。

这个项目最初只是写给自己用的胶片翻拍工具。在听取早期用户反馈并重写核心后，于 2026 年 8 月跨平台开源发布。感谢开发早期给予支持的几位朋友：

- 豆腐
- Caramello_焦糖玛奇朵
- REPEATER000
- jamais
- hhd

### 支持项目

OpenRevelare 由个人独立维护，代码以 **GPL-3.0-only** 开源。如果它帮你省下了一些修片时间，欢迎通过下方方式支持项目：

<br>

<p align="center">
  <img src="docs/assets/donate-wechat.png" width="210" alt="微信支付">&nbsp;&nbsp;&nbsp;&nbsp;
  <img src="docs/assets/donate-alipay.png" width="210" alt="支付宝">
</p>
