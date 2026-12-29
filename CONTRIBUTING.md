# 参与开发

先说最要紧的一条：**这个项目的注释解释「为什么」，不解释「做了什么」。** 代码写了什么，读代码就知道；写注释是为了让下一个人（多半是半年后的你）知道当初为什么这么选、试过什么、哪条路走不通。仓库里现有的注释就是标准，随便打开 `Pipeline.cs` 或 `FrameParams.cs` 看几眼就明白了。

English speakers: contributions are welcome in English. Code comments in this repo are mostly Chinese because that's where its users are, but English comments are fine and won't be rewritten. The rules below apply either way.

---

## 快速上手

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

第一次编译时，按 [README 的源码构建步骤](README.zh-CN.md#从源码构建)装好工具链，再构建 Little CMS、LibRaw、compute 和 HEIC。在 Windows 或 macOS 上，还要构建对应平台的原生 presenter。跑完整测试或打包发布都需要这些依赖。

- [LibRaw 构建说明](packaging/libraw/README.md)
- [Little CMS 构建说明](packaging/lcms/README.md)
- [HEIC 构建说明](packaging/heif/README.md)
- [GPU compute 构建说明](packaging/compute/README.md)

以下命令假定原生依赖已构建：

```bash
git clone https://github.com/Toshihiko-Lin/Open-Revelare.git
cd Open-Revelare
dotnet build OpenRevelare.sln -c Release
dotnet test OpenRevelare.sln -c Release          # 约 10 秒，提 PR 前必须是绿的
dotnet run --project src/OpenRevelare.Gui -c Release
```

## 仓库结构

| 目录 | 是什么 |
|---|---|
| `src/OpenRevelare.ColorManagement` | 色彩空间、ICC 配置文件与变换 |
| `src/OpenRevelare.Core` | 图像读写、物理标定、反转、渲染与导出算法 |
| `src/OpenRevelare.Application` | CLI 和 GUI 共用的导入、渲染和导出流程 |
| `src/OpenRevelare.Presentation` | 各平台共用的屏幕呈现接口约定和合成逻辑 |
| `src/OpenRevelare.Presentation.Win32`、`src/OpenRevelare.Presentation.Win32.Native` | Windows 呈现适配层与原生实现 |
| `src/OpenRevelare.Presentation.MacOS`、`src/OpenRevelare.Presentation.MacOS.Native` | macOS 呈现适配层与原生实现 |
| `src/OpenRevelare.Gui` | Avalonia 桌面界面 |
| `src/OpenRevelare.Cli` | 批处理、科学交接与输入审计命令 |
| `src/OpenRevelare.DeepWb.Onnx` | 可选 Deep-WB 模型的安装与 ONNX 推理 |
| `src/OpenRevelare.PureNeg.ModelHost` | 可选 PURE Neg 组件使用的模型宿主 |
| `src/OpenRevelare.Core.Tests` | Core、ColorManagement 和 Presentation 的无界面 xUnit 测试，含金标准回归基线 |
| `src/OpenRevelare.Application.Tests` | Application 和 CLI 的无界面 xUnit 测试 |
| `src/OpenRevelare.Tests` | GUI 和架构依赖检查的 xUnit 集成测试 |
| `src/OpenRevelare.Presentation.Win32.Tests`、`src/OpenRevelare.Presentation.MacOS.Tests` | 各平台呈现契约与回退测试 |
| `OpenRevelare.Tools.sln` | `benchmarks/` 下的基准与验证工具，以及 `devtools/` 下的 GUI 预览工具 |
| `tools/print-stocks/` | 成对 SDR/HDR 印片 LUT 的生成与验证 |
| `docs/calibration/` | 支撑各项物理结论的标定实验脚本 |

依赖方向是 `ColorManagement ← Core ← Application ← Cli / Gui`。**Core 和 Application 都不能引用 Avalonia 或 GUI。** 这样 CLI 和 GUI 才能共用计算和导出逻辑，也能在不启动界面的情况下单独跑测试。

## 提 PR 之前

1. **`dotnet build OpenRevelare.sln -c Release -warnaserror` 必须零警告。** 这个仓库长期保持 0 警告，CI 也是这么卡的。
2. **`dotnet test OpenRevelare.sln -c Release` 必须全绿。**
3. 改了行为就补测试。测试的价值不在覆盖率数字，在于**把一个已经踩过的坑钉死**——所以测试的注释要写清楚「这条在防什么」，仓库里的现有测试都是这么写的。
4. 一个 PR 只做一件事。混着改的 PR 没法单独回滚，而这个项目的很多 bug 是在发版之后才被用户发现的。

## 本地真实原片测试集（外置路径）

将 `OPENREVELARE_TEST_MEDIA_DIR` 指向仓库外的测试素材根目录。大型相机 RAW 和参考 `.ncproj` 卷请保存在该外置目录中，避免放入仓库内的 `scratch/` 或 `artifacts/`。

| 子目录 | 内容 |
|---|---|
| `lens-samples/` | 镜头校正测试用的 Sony ARW 原片，可分子目录存放 |
| `scanner-dng/` | 扫描仪测试样本，优先使用 `gt-x980.dng`，否则按文件名排序取第一个 DNG |
| `rolls/` | 参考 `.ncproj` 工程及其关联原片，供本地回归使用 |

`OPENREVELARE_LENS_SAMPLES` 和 `OPENREVELARE_SCANNER_DNG_SAMPLE` 仍优先于外置目录中的默认路径，分别指向 ARW 目录和单个 DNG 文件。未设置任何相关变量时，真实原片测试保持默认的跳过行为。

## 金标准基线（重要）

`src/OpenRevelare.Core.Tests/Golden/*.txt` 记录了整条管线的**逐像素**基线。用同样的参考输入和渲染参数跑一遍，就能看出像素有没有变。

如果你的改动让它红了，**先停下来回答一个问题：这次改动本就应该改变每一张照片的像素吗？**

- **不应该** —— 那就是引入了回归，去修代码，别动基线。
- **应该**（比如有意修正一个数学错误、调整渲染变换）—— 用下面的方式更新，并在 PR 里说明**为什么该变**、变的方向对不对：

```bash
REVELARE_UPDATE_GOLDEN=1 dotnet test OpenRevelare.sln -c Release --filter GoldenFrameTests
```

基线是文本格式（十六进制位模式 + 几行人类可读的通道统计），所以 `git diff` 本身就是一份变更报告：能看出是整体偏移还是某个通道歪了。**review 的时候请真的看那几行统计。**

## 提交信息

用中文，格式是 `类型: 这次改动让用户少踩什么坑`。因果都要在一行里说清：

```
fix: 齿孔阈值改在全分辨率上估，片基透的卷不再漏检
feat: 印样可选版面比例与横竖，差额落在页边距上
```

类型：`feat` / `fix` / `perf` / `ui` / `docs` / `test` / `chore`。破坏性变更用 `feat!:`。

**不要加 `Co-Authored-By` 之类的署名行。**

## 什么改动会被谨慎对待

不是拒绝，是需要更多讨论——这些地方过去都出过事：

- **动 Stage 1 的数学**（`Inversion` / `FilmBase` / `DensityEndpoints`）。这是产品承诺所在，金标准基线首当其冲。
- **给同一个自由度加第二个控件。** 比如再加一组「亮度」「对比度」滑块——`FrameParams` 顶部那段注释详细讲了为什么参数数量必须等于自由度数量，历史上这里有过十几个参数描述同样的六个数，结局是同一个校正被应用两遍。
- **加联网功能。** 现在的联网用途是检查更新，以及按用户要求下载更新或安装可选组件。图像处理要能离线跑，也不能要求账号。要加联网功能，请说清楚为什么要联网、失败了怎么办、会不会影响隐私。
- **扩大 GPU 加速范围。** Windows D3D11 和 macOS Metal 会自适应加速缩放、输出锐化、导出时合并缩放与锐化，以及 3D 印片 LUT 插值。DiV3 标准模式和符合条件的彩色相纸放印也能用 GPU 完成成片处理，复用留在 GPU 上的底片数据。反转和 ICC 转换仍由 CPU 负责。要扩大范围，请测量传输和分配的开销，验证与 CPU 结果的一致性，并保留 CPU 回退路径。见 [compute 说明](packaging/compute/README.md)。

拿不准就先开个 issue 或 Discussion 聊，比写完一大堆代码再被劝退省事。

## 报告问题

遇到颜色问题，请附上能复现问题的最少一组文件，包括源文件、`.ncproj`，以及用到的外部 LUT 或校准配置。也请说一下问题是出在预览还是导出。见 [issue 模板](https://github.com/Toshihiko-Lin/Open-Revelare/issues/new/choose)。

## 许可

提交即表示同意你的贡献以 [GPL-3.0-only](LICENSE) 授权。
