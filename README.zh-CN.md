<p align="center">
  <img src="docs/assets/logo.png" width="104" alt="OpenRevelare">
</p>

<h1 align="center">OpenRevelare</h1>

<p align="center">
  <img src="src/OpenRevelare.Gui/Assets/branding/contact-sheet-wordmark.png" width="520" alt="OpenRevelare">
</p>

<p align="center"><b>负片与反转片的开源数字暗房</b><br>无论是相机翻拍还是扫描，都可以按卷校准、修图和导出。</p>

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

<p align="center"><a href="README.md">English</a> · <a href="#项目概览">中文</a></p>

<p align="center">
  <a href="#安装">下载</a> · <a href="#处理流程">第一卷</a> · <a href="#项目概览">概览</a> ·
  <a href="#界面与示例">界面</a> · <a href="#功能">功能</a> ·
  <a href="#文档导航">文档</a> · <a href="#从源码构建">构建</a> · <a href="#许可证与第三方组件">许可</a>
</p>

---

## 项目概览

OpenRevelare 2.0 是一款处理负片和反转片的独立数字暗房。它用 C# / .NET 8 和 Avalonia 开发，可在 Windows、Linux 和 macOS 上运行。相机翻拍的 RAW、扫描仪输出的 TIFF 或兼容 DNG，以及 8 位 JPEG、BMP 和 PNG 都能导入。无需注册账号或订阅，也不用另装修图软件。

用**底片物理校准**为整卷设定片基和密度端点，确认后就可以锁定。碰到个别曝光异常的照片，可以单独覆盖这张的校准参数。DiV3 负片的三种成片模式都从这套校准出发。

1. **标准**重建场景线性光。在 SDR 和 HDR 下都用解析肩部曲线让高光平滑过渡。修片时可调白平衡、影调、三区色彩平衡、曲线和 OKLCh 自然饱和度。想在其他软件里接着调色，可以在成片调整前把重建的正像导出为 32 位浮点场景线性正像 DNG 1.4。
2. **电影 DI** 按 01–04 串行节点处理图像。可在适用的节点查看中间结果或旁路节点，原有调整不受影响。用二维印片调光轮配光，也可以围绕 Cineon 码值 470 调整 LUT 前的曝光和反差。按 `L` 查看 Cineon Log。DiV3 v7 有两条输出分支。
   - **现代数字电影**的 ACES 2 观看变换可选「现代显示」或「忠于电影」，也可以使用经典 DRT 和显示域创意 LUT。
   - **模拟拷贝片**内置八种采用 MIT 许可的印片，每种都有 SDR 和 HDR 版本，可在 LUT 图库里实时预览。自定义 Cineon `.cube` LUT 可按文件夹分类，在面板里搜索。八种印片为 Kodak VISION 2383、Kodak VISION Premier 2393、Fujifilm Eterna-CP 3513DI、Fujifilm Eterna-CP 3523XD、Kodak 2302 B&W、Kodak 5383、Kodak 5384 和 Kodak EXR 5386。同一款印片的两个版本都把码值 470 映射到 D65 中灰、码值 1023 映射到 D65 白。SDR 采用 Rec.709 Gamma 2.4，HDR 采用 BT.2020 PQ。

   电影 DI 可导出 32 位浮点 Cineon 印片密度 TIFF，可选基础密度，也可以把 LUT 前的配光一并导出。
3. **相纸放印**模拟光学放大机和银盐相纸，以 SDR 呈现相纸的反射效果。七种相纸选项中，Kodak Endura Premier、Portra Endura、Supra Endura、Ultra Endura、Ektacolor Edge 和 Ilford MGFB（00、0–5 号）采用实测曲线，Neutral RA-4 则是派生的中性参考。YMC 二向色滤色头和 RGB LED 放大机头都按真实硬件建模。可用放大尺框做光学裁切，导出时也可保留纸基白边。背光观片台铺满工作区，可以叠放片夹。用灰卡和暗部测光拟合相纸响应，再用试条、号数试片和校色环比较效果。纸黑可选「物理纸面打样」或「屏幕黑点适配」，也可以调纸前反差（`K`）、预闪、哑光和黑白调色。

在「设置 → 设备校准…」打开**设备与色彩校准中心**。相机翻拍时，可以用暗场、无片场和 LCC 平场作参考，也可以做 RGB 窄带校准。用拍有 ColorChecker Classic 24 色卡的负片求解 6 或 10 参数的 `FilmSystemProfile`，还可以另用一张色卡负片独立验证。校准扫描仪时，可用 SilverFast 或 VueScan 的 IT8 流程，也可用 ArgyllCMS。校准中心会防止输入 ICC 变换重复应用。DiVERE 仍适合专业文物翻拍、商业归档和科研，也是 MIT 许可相纸曲线数据的来源。[DiVERE](https://github.com/flipswitchingmonkey/DiVERE)

图像都在本地处理，源文件保持原样。CLI 和图形界面共用的 CPU Core 负责反转和色彩管理。在受支持的 Windows（D3D11）和 macOS（Metal）设备上，软件会自适应地用 GPU 加速缩放、锐化、导出时合并缩放与锐化，以及 3D 印片 LUT 插值。DiV3 标准模式和符合条件的彩色相纸放印可以复用留在 GPU 上的底片数据来完成成片处理。校准时会把 GPU 的结果与 CPU 核对，也可以回退到 CPU。在偏好设置里，`MemoryProfile` 可选「自动」「低内存」或「高性能」，还可以实时查看内存用量、释放缓存。[GPU 计算](packaging/compute/README.md)

## 安装

到 [Releases](https://github.com/Toshihiko-Lin/Open-Revelare/releases/latest) 下载对应平台的发行包，包里已包含 .NET 运行时。

| 平台 | 包 | 状态与要求 |
|---|---|---|
| Windows 10/11 x64 | `setup.exe` | 正式版；无需额外依赖 |
| Linux x86_64 | `.AppImage` | 公测；glibc ≥ 2.35 |
| macOS Apple Silicon | `-arm64.dmg` | 公测；macOS 12+，尚无真机验证 |
| macOS Intel | `-x86_64.dmg` | 公测；macOS 12+，尚无真机验证 |

<details>
<summary>平台提示</summary>

- **Windows**：若出现 SmartScreen 提示，选择「更多信息 → 仍要运行」。
- **macOS**：首次启动若提示无法验证开发者，可在「系统设置 → 隐私与安全性 → 仍要打开」确认，或执行：

  ```bash
  xattr -dr com.apple.quarantine /Applications/OpenRevelare.app
  ```

- **Linux**：

  ```bash
  chmod +x OpenRevelare-*.AppImage && ./OpenRevelare-*.AppImage
  ```

  如果启动不了，可以加上 `--appimage-extract-and-run`。Linux 目前用 SDR 预览，仍可编辑和导出 HDR。

</details>

## 核心模型

| 阶段 | 作用域 | 内容 |
|---|---|---|
| **底片物理校准** | 整卷基线与单帧覆盖 | 片基透射率、密度端点与通道平衡，以及镜头校正、LCC 平场等输入校正 |
| **三模式成片调整** | 整卷工作流与独立的单帧调整 | 标准、电影 DI 和相纸放印分别保留自己的成片设置，切换模式后可继续使用 |

新建负片卷使用 DiV3。打开或保存 v1/v2 旧工程时，原来的渲染效果会保留。需要时可以自行迁移到 DiV3。

## 处理流程

首次使用可先阅读[第一卷](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.md)，也可在应用的「帮助」菜单中查阅。

1. **导入**源文件，填好卷信息。手头有保存过的设备配置就可以直接选用。碰到长条片，也可以拆成单帧。
2. **校准底片**，测定整卷的片基、通道平衡和密度端点。确认后锁定基线，有特殊曝光的照片可以单独调整校准参数。
3. **选择成片工作流**。负片可在标准模式修片、在电影 DI 调色，或在相纸放印中模拟放大。反转片采用独立的白端与黑端校准。
4. **使用除尘与裁切**检查修补效果、拉直照片、选好裁切范围。工具箱可以浮在工作区上方，也能拆成单独的窗口。
5. **导出或归档**成片、科学交接文件或带卷信息的整卷印样。把原文件、工程和工程引用的素材一起留好，以后还可以重新处理。

软件会自动保存修改。源目录可写时，`.ncproj` 就存在源文件旁边。源目录只读时，软件会把工程存到下方列出的个人 `rolls` 目录。

## 界面与示例

以下 2.0 界面截图均使用程序生成的虚拟样片，按功能主次简要说明各工作流与弹窗的能力定位与设计思路。

### 底片校准与三种成片模式

#### 底片物理校准 · 反演与成片拆层

将「底片物理反演」与「成片创意调整」彻底拆层：先在密度域统一测定整卷片基、通道平衡与密度端点并锁定为基线，让三种成片模式共享同一物理起点；仅在个别曝光异常帧启用单帧覆盖，避免反复重调或整卷偏色漂移。

<p align="center"><img src="docs/assets/v2/calibration-zh.png" width="100%" alt="底片物理校准"></p>

#### 标准模式 · 场景线性重建与通用修片

面向日常修片的场景线性工作流，把底片密度重建为场景线性光，并在 SDR 与 HDR 下通过解析肩部平滑承接高光。保留白平衡、光影、OKLCh 自然饱和度、三区色彩平衡与曲线等熟悉工具，同时支持在成片调整前交出 32 位场景线性正像 DNG。

<p align="center"><img src="docs/assets/v2/mode-standard-zh.png" width="100%" alt="标准模式"></p>

#### 电影 DI · 串行节点与拷贝片调色台

借鉴电影数字中间片的串行管线思路，把底片校准、Cineon 印片配光、成像变换与输出微调拆分为独立可控的 01–04 节点（支持单节点检视与旁路）。围绕 Cineon 码值 470 配光，并提供现代数字电影（ACES 2 / 经典 DRT）与 8 款 MIT 许可 SDR/HDR 模拟拷贝片双分支，兼顾科学一致性与胶片印片观感。

<p align="center"><img src="docs/assets/v2/mode-cinema-di-zh.png" width="100%" alt="电影 DI 模式"></p>

#### 相纸放印 · 光学放大机与银盐相纸模拟

基于 Kodak Endura 系列与 Ilford MGFB 等实测相纸特性曲线及 YMC 二向色 / RGB 加色放大机头建模，在 SDR 下模拟反射式银盐印样。整体按真实暗房从换片、F-stop 定时曝光、滤色包调色到曝光试条、号数试片与校色环的定片逻辑组织，而不是把暗房简化成滤镜预设。

<p align="center"><img src="docs/assets/v2/mode-darkroom-zh.png" width="100%" alt="相纸放印模式"></p>

### 图库与浮动修补工具

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/library-zh.png" width="100%" alt="图库"></p>
      <b>图库与工程恢复</b><br>
      <sub>以「整卷」而非零散文件作为最小管理单位，通过缓存印样封面快速浏览多卷的成片模式与校准状态，无需重新解码 RAW；针对源文件或 <code>.ncproj</code> 移动场景内置无损重定位恢复机制。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/tool-dust-crop-zh.png" width="100%" alt="浮动除尘与裁切工具箱"></p>
      <b>浮动除尘与裁切工具箱</b><br>
      <sub>除尘与裁切设计为可浮动、可分离至副屏的跨模式工具，避免为了局部修补打断当前成片流程或改变视图状态；统一整合 PURE Neg AI、红外通道与手动修补，兼顾效率与精细控制。</sub>
    </td>
  </tr>
</table>

### 核心功能弹窗

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-device-calibration-zh.png" width="100%" alt="设备与色彩校准中心"></p>
      <b>设备与色彩校准中心</b><br>
      <sub>把翻拍与扫描两套输入标定收束进统一向导：支持暗场/无片场、RGB 窄带光源解耦、LCC 平场、ColorChecker 24 系统建模及扫描仪 IT8/ICC 接入，并在架构层防呆避免输入 ICC 重复应用。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-export-zh.png" width="100%" alt="导出与科学交接"></p>
      <b>导出与科学交接</b><br>
      <sub>以「交付意图」而非零散格式参数为入口，清晰区分成品图像（JPEG / 10 位 HDR HEIC / 16 位 TIFF）、外部调色 DNG 与 32 位浮点科学交接（场景线性 DNG 1.4 / Cineon 对数 TIFF），确保色彩空间与精确 ICC 契约不出错。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-split-zh.png" width="100%" alt="底片分割工作台"></p>
      <b>底片分割工作台</b><br>
      <sub>专为扫描条片与翻拍长条设计的非破坏性拆帧环节：自动识别画格并支持倾角拉直、朝向与裁切余量微调，同时支持把已校准布局复用到同卷其余同向条片，减少整卷重复操作。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-contact-sheet-zh.png" width="100%" alt="整卷印样预览"></p>
      <b>整卷印样预览</b><br>
      <sub>将整卷作品沉淀为带胶卷、相机、ISO 与工艺信息的可归档印样，支持浅色/深色纸面与 HDR 导出，既方便选片复盘，也适合随原片长期归档。</sub>
    </td>
  </tr>
</table>

<details>
<summary>更多实用弹窗：导入、LUT 库、整卷同步与偏好设置</summary>

<br>

<table>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-import-zh.png" width="100%" alt="导入向导"></p>
      <b>导入向导</b><br>
      <sub>把导入前的关键决策前置到同一入口：在建卷或追加文件时一次性声明底片类型、是否拆帧、校准策略与设备/光源配置，让后续管线从一开始就落在正确的色彩域上。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-lut-library-zh.png" width="100%" alt="LUT 库"></p>
      <b>LUT 库</b><br>
      <sub>为自定义 <code>.cube</code> 3D LUT 提供集中管理与色彩契约核验机制，明确标识输入/输出域是否已确认，避免把显示域 LUT 误套到 Cineon 对数信号上。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-sync-zh.png" width="100%" alt="整卷同步"></p>
      <b>整卷同步</b><br>
      <sub>按校准层、工作流专属层与通用影调层拆分同步粒度，让批量统一整卷风格时能精确保留单帧的独立微调。</sub>
    </td>
    <td width="50%" valign="top">
      <p align="center"><img src="docs/assets/v2/dialog-preferences-zh.png" width="100%" alt="偏好设置"></p>
      <b>偏好设置</b><br>
      <sub>集中管理外观主题、语言、GPU 加速、<code>MemoryProfile</code> 内存策略与本地缓存/可选模型路径，并保持数据目录透明可控、卸载不丢失用户工程。</sub>
    </td>
  </tr>
</table>

</details>

## 功能

| 类别 | 能力 |
|---|---|
| 反转与底片校准 | 彩色与黑白负片的 Cineon 密度域反转、自动校准、整卷锁定和单帧覆盖，以及反转片端点校准 |
| 三种工作流 | 标准模式重建场景光、电影 DI 双分支调色、相纸放印模拟反射式 SDR 印样 |
| 设备校准与镜头校正 | 相机和扫描仪配置、ColorChecker Classic 24、LCC 平场、窄带光源解耦（Path A）、内嵌镜头元数据或 Lensfun 离线匹配、畸变与暗角校正 |
| 拆帧与 135 自动裁切 | 三栏拆帧工作台可处理扫描条片和相机 RAW。可以重检、拉直、设定方向，把拆帧布局用到同卷其他条片，或把拆出的单帧导出为无损 16 位 TIFF。[135 自动裁切](docs/auto-crop-135.md)可裁成画面 3:2 或带边框 37:35。 |
| 除尘与裁切 | 浮动或可分离工具箱、可选 PURE Neg AI、VueScan RGBI DNG 和多页红外 TIFF、支持 `Alt+单击` 取样的手动修补与去划痕工具、羽化、不透明度及污点检视（`A`） |
| 工作流与示波器 | 可调整大小的面板、直方图、波形图、RGB 分量图、矢量示波器、整卷同步、虚拟副本、撤销与重做、归档印样和 `MemoryProfile` |
| 成片输出 | 16 位 TIFF、JPEG（含 HDR 增益图 JPEG，支持的分支使用 Matched Base v2）、10 位直接 PQ 或 Adaptive HDR HEIC、16 位成片线性 DNG、sRGB、Display P3 和 Adobe RGB 等色彩管理 SDR 输出的精确 ICC、导出模板、缩放和锐化 |
| 科学交接 | 32 位浮点场景线性正像 DNG 1.4、32 位浮点 Cineon 印片密度对数 TIFF，以及适用旧版和反转片工作流的 32 位浮点场景线性 ACEScg TIFF |
| 诊断与归档 | 单帧报告记录输入域、片基来源和反转参数。还有 CLI 输入审计、胶片拍摄 EXIF 和器材库。整卷印样可保存浅色或深色版式、印上卷信息，也可导出 HDR。 |

可以导入 DNG、NEF、CR2/CR3、ARW、RAF、RW2、ORF、PEF、IIQ、哈苏/Flextight `.fff`、TIFF，以及 8 位 JPEG（`.jpg`、`.jpeg`、`.jpe`、`.jfif`）、BMP 和 PNG。HEIC 只用于导出。

## 工作原理

处理时，先把透射率 `T` 换算成对数密度。

$$D = -\log_{10}(T)$$

下面三个公式依次对应片基归一化、密度域白平衡和反转。

$$T_{norm} = T / T_{base}$$

$$D_{corr}[c] = D[c] \times w_{high}[c] + w_{offset}[c]$$

$$T_{pos} = 10^{\left(\frac{R_{out}}{D_{max}[c]}D[c]-R_{out}\right)}$$

DiV3 先把输入线性化，再按需做光学校正、LCC 和 Path A。扣除片基后，在密度域平衡各通道，再反转成 `PreparedFilm`（带填充遮罩、经指数运算得到的印片密度）。标准模式重建场景线性光，电影 DI 在 Cineon 印片密度域调色，相纸放印则计算相纸反射率。显示或导出前，启用色彩管理的 SDR 图像会经过精确的 ICC 转换，HDR 图像则走扩展线性输出路径。信号和文件如何在各环节交接，见[色彩管理架构](docs/color-management-architecture.md)。

## 数据位置

| 内容 | Windows | Linux / macOS |
|---|---|---|
| 设置与卷索引（`settings.json`、`catalog.json`） | `%APPDATA%\OpenRevelare\` | `$XDG_CONFIG_HOME/OpenRevelare/` |
| 印样缓存 | `%LOCALAPPDATA%\OpenRevelare\sheets\` | `$XDG_CACHE_HOME/OpenRevelare/sheets/` |
| DNG 解码缓存（Adobe 转换的 DNG） | 默认在源文件旁的 `.revelare-cache/` | 同左 |
| 自定义 LUT | `%LOCALAPPDATA%\OpenRevelare\luts\` | `$XDG_DATA_HOME/OpenRevelare/luts/` |
| 设备校准配置 | `%LOCALAPPDATA%\OpenRevelare\device-calibrations\` | `$XDG_DATA_HOME/OpenRevelare/device-calibrations/` |
| 胶片系统配置 | `%LOCALAPPDATA%\OpenRevelare\film-system-profiles\` | `$XDG_DATA_HOME/OpenRevelare/film-system-profiles/` |
| 可选 Deep-WB 模型 | `%LOCALAPPDATA%\OpenRevelare\models\net_awb.onnx` | `$XDG_DATA_HOME/OpenRevelare/models/net_awb.onnx` |
| 工程文件 | 源目录可写时为其中的 `.ncproj`；否则 `%APPDATA%\OpenRevelare\rolls` | 源目录可写时为其中的 `.ncproj`；否则 `$XDG_CONFIG_HOME/OpenRevelare/rolls/` |

表里列的是默认路径。XDG 的配置、缓存和数据根目录默认分别为 `~/.config`、`~/.cache` 和 `~/.local/share`。设置 `OPENREVELARE_CONFIG_DIR` 和 `OPENREVELARE_DATA_DIR` 可以更改配置和数据根目录。缓存放在哪里、最多占多少空间也能调整。自定义印样缓存使用 `.revelare-sheets/` 子目录。卸载软件后，这些数据还会保留。

## 文档导航

- [第一卷](src/OpenRevelare.Gui/Assets/docs/FIRST-ROLL.md) · [操作指南](src/OpenRevelare.Gui/Assets/docs/GUIDE.md) · [技术原理](src/OpenRevelare.Gui/Assets/docs/THEORY.md)
- [文档索引](docs/README.md) · [色彩管理架构](docs/color-management-architecture.md) · [扫描仪 DNG](docs/scanner-dng.md) · [印片包](tools/print-stocks/README.md)
- [更新日志](CHANGELOG.md) · [参与贡献](CONTRIBUTING.md) · [安全政策](SECURITY.md) · [第三方声明](THIRD_PARTY_NOTICES.txt)

## 常见问题

**可以导入 8 位扫描件吗？** 可以。JPEG、BMP 和 PNG 扫描件有嵌入的 RGB ICC 配置就用它，没有就按 sRGB 处理。软件只读 RGB 通道，忽略透明度。下次扫负片时，建议存成每通道 16 位的 TIFF，反转后更不容易出现色带。

**修片会改动原片吗？** 不会。调整都存在 `.ncproj` 工程里。即使已经导出了 TIFF，也请把原片、工程、LUT 和校准参考文件一起备份，方便以后重新处理这卷。

**为什么 HDR 在其他软件中看起来不同？** HDR 的显示效果取决于操作系统、屏幕和看图软件。Linux 上的预览会退回 SDR。整卷导出前，可以先导出一张，在准备使用的看图软件里确认效果。

**必须安装智能色偏修正模型吗？** 不需要。想用 Deep-WB，可以接受许可后单独下载。模型采用 CC BY-NC-SA 4.0 非商业许可，和软件的 GPL 许可分开。使用前请阅读[模型许可说明](models/README.md)。

## 从源码构建

构建前请装好 .NET 8 SDK、Python 3.12+、CMake 3.21+ 和 C/C++ 工具链。Windows 用 Visual Studio 2022 C++，macOS 用 Xcode 命令行工具，Linux 用 GCC/Clang。在 x64 平台上构建 HEIC 时，还要确保 PATH 里有 NASM 2.13+。首次构建会联网下载原生依赖的源码，并按固定的校验值检查下载内容。

先获取源码：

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

在 **Linux / macOS**：

```bash
bash packaging/lcms/build-unix.sh
bash packaging/libraw/build-unix.sh
python3 packaging/compute/build.py
python3 packaging/heif/build.py
```

如需 macOS 原生呈现，请在 macOS 上另行运行 `bash packaging/macos/build-macos-presenter.sh`。

然后编译、测试并启动：

```bash
dotnet build OpenRevelare.sln -c Release -warnaserror
dotnet test OpenRevelare.sln -c Release --no-build
dotnet run --project src/OpenRevelare.Gui -c Release
```

[LibRaw](packaging/libraw/README.md) · [Little CMS](packaging/lcms/README.md) · [HEIC](packaging/heif/README.md) · [GPU compute](packaging/compute/README.md). 平台打包与发布检查见 [RELEASE.md](RELEASE.md)。

CLI 和 GUI 共用渲染与导出代码。下面的命令演示如何处理负片 TIFF、导出供后续调色的文件，以及检查输入文件。

```bash
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o standard.tiff --workflow modern
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o digital.tiff --workflow di --cinema-branch digital --drt aces2
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o print.tiff --workflow di --cinema-branch film-print --print-stock or.vision2383.d65@1
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o darkroom.tiff --workflow darkroom --paper kodak-endura-premier
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o scene-linear.dng --dng-scene-linear
dotnet run --project src/OpenRevelare.Cli -- -i neg.tiff -o cineon-base.tiff --raw-handoff
dotnet run --project src/OpenRevelare.Cli -- audit-input --input neg.tiff --output input-audit.json
```

如果 TIFF 没有可用的 ICC，可以用 `--input-linear` 或 `--input-srgb` 指定输入，两者只能选一个。反转使用校准后的两个密度端点和输出范围。旧参数 `--d-max`、`--grade`、`--pivot` 和 `--scan-exposure-ev` 仍可传入，但不会影响结果。

`--dng-scene-linear` 导出 32 位浮点 DNG 1.4 正像，取的是创意白平衡、曝光调整和显示高光压缩之前的结果。`--raw-handoff` 把基础 Cineon 印片密度写成无 ICC 的 32 位浮点 TIFF。电影 DI 可用 `--intent none` 导出带 LUT 前配光的版本。在旧版或反转片工作流里，`--intent none` 导出带 ICC 的 32 位浮点场景线性 ACEScg TIFF。

开发前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。标定实验见 [`docs/calibration/`](docs/calibration/)，色彩管理记录见 [`docs/color-management-architecture.md`](docs/color-management-architecture.md)。

## 许可证与第三方组件

代码采用 **GPL-3.0-only**，见 [LICENSE](LICENSE)。

可选的自动灰尘检测功能使用 MIT 许可代码，来自 [easonzhangbin 维护的 PURE Neg](https://github.com/easonzhangbin/PURENeg) 和 [Magnus Holmes 开发的 film-dust](https://github.com/magholmes/film-dust) 引擎。OpenRevelare 使用[集成 fork](https://github.com/Toshihiko-Lin/PURENeg) 的固定版本。组件范围、版本和许可声明见 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)。

如果想分享 PURE Neg 训练数据，可以从已审核或已应用的样本中手动挑选要导出的内容。默认不会选中任何样本。[训练数据包格式与隐私说明](docs/pureneg-training-pack.md)

想安装可选的 Deep-WB 模型，可以在首次使用「智能色偏修正」时接受许可，也可以运行 `OpenRevelare.Cli --install-deep-wb`。默认安装包已包含 ONNX 运行库，模型权重需要另行下载。GitHub 下载失败时会自动改用 [Gitee 国内镜像](https://gitee.com/Toshihiko-Lin/openrevelare-models/releases/download/deep-wb-v1/net_awb.onnx)。也可以手动下载后离线安装。

`models/net_awb.onnx` 为 Deep White-Balance Editing 模型，按 **CC BY-NC-SA 4.0** 单独授权，不属于本项目 GPL 范围。详情见 [models/README.md](models/README.md) 与 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)。

八种成对 SDR/HDR 印片基于 Jan Lohse 的 MIT 许可光谱胶片模型生成。暗房的实测相纸特性曲线来自 DiVERE（Copyright © 2025 V7，MIT）。[spectral_film_lut](https://github.com/JanLohse/spectral_film_lut) · [印片包](tools/print-stocks/README.md) · [第三方声明](THIRD_PARTY_NOTICES.txt)

其他参考包括 darktable 的 `negadoctor` 和 [LightSourceDecouple](https://github.com/karasuyasabou/LightSourceDecouple)。

## 项目来源与致谢

感谢 **[easonzhangbin 与 PURE Neg 贡献者](https://github.com/easonzhangbin/PURENeg)** 分享胶片除尘代码，OpenRevelare 的自动灰尘检测就用到了这部分工作。也感谢 **[Magnus Holmes](https://github.com/magholmes/film-dust)** 开发底层的 film-dust 引擎。欢迎去 PURE Neg 原项目看看完整的除尘流程，也欢迎支持作者。

这个项目最初是作者给自己写的胶片翻拍工具。收到用户反馈、重写核心代码之后，项目于 2026 年 8 月跨平台开源发布。感谢下面几位朋友在开发早期给予的支持。

- 豆腐
- Caramello_焦糖玛奇朵
- REPEATER000
- jamais
- hhd

## 项目支持

OpenRevelare 由个人维护，代码以 GPL-3.0-only 开源。如果它帮你省了些修片的功夫，欢迎通过下方的方式支持项目。

<p align="center">
  <img src="docs/assets/donate-wechat.png" width="220" alt="微信支付">
  <img src="docs/assets/donate-alipay.png" width="220" alt="支付宝">
</p>

## 限制与反馈

- 8 位扫描件反转后可能出现色带，暗部尤为明显。新扫描建议使用 16 位输入。
- Linux 上的预览会退回 SDR，界面上会注明。HDR 仍可编辑和导出。
- macOS 原生呈现仍待真机验证。CPU 渲染和 TIFF 导出仍可用。
- 内置印片是模拟效果，相纸曲线是实测参考数据。实验室未对两者所涉及的乳剂逐一认证。

报告问题时，请写明系统版本、所用工作流、相机或扫描仪型号、输入格式和错误信息。需要附上复现文件时，请只发有权公开的文件。[GitHub Issues](https://github.com/Toshihiko-Lin/Open-Revelare/issues)
