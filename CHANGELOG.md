# OpenRevelare — 更新日志

## 未发布 / Unreleased（v2.0.0）

**新增**

- **三模式工作台。** 标准、电影 DI 和相纸放印共用一套可锁定的整卷底片校准。遇到异常帧，可以单独覆盖校准参数。切换模式时，各模式的成片设置会各自保留。旧版工程可按需迁移到 DiV3。
- **DiV3 v7 双分支电影 DI。** 数字电影可用 ACES 2、经典 DRT 和创意 LUT。胶片印片内置八种采用 MIT 许可的印片，每种都有 SDR 和 HDR 版本，可在图库里实时预览。自定义 LUT 可按文件夹分类，也可搜索。01–04 串行节点可无损查看中间结果或旁路节点。变换前配光时，可使用二维印片调光轮和 Cineon Log 视图。
- **物理相纸放印。** 七种相纸选项包括实测特性曲线和派生的中性参考。YMC 和 RGB 放大机头都按真实硬件建模。在放大尺框上做光学裁切，也可用背光观片台看底片。可用灰卡和暗部测光，用试条和校样比较效果。彩纸 GPU ABI v2 支持纸黑外观和纸前反差。
- **设备与色彩校准中心。** 在这里管理相机和扫描仪的参考配置。可用 ColorChecker Classic 24 求解 6 或 10 参数的 `FilmSystemProfile`，也可选择独立验证。
- **科学交接与 HDR。** 可导出 32 位浮点场景线性正像 DNG 1.4，也可导出 Cineon 印片密度 TIFF，保留基础密度或带上 LUT 前的配光。新版数字电影和原生 HDR 印片的自适应交付使用 Matched Base v2。

**改进**

- **工作台和归档。** 除尘和裁切合用一个工具箱，可以浮在工作区上方，也能拆成独立窗口。工作台使用通用的可调宽度面板，三栏拆帧工作台仍可使用。做归档印样时，可以分别修改版式和卷信息。
- **预览和内存。** `MemoryProfile` 可选自动、低内存或高性能，还可以实时查看内存用量和释放缓存。符合条件的标准模式和相纸放印（彩纸）在成片处理时会复用留在 GPU 上的底片数据，也可回退到 CPU。SIMD 加快了部分 RAW 预览的重采样。

---

**Added**

- **Three-mode workbench.** Standard, Cinema DI and Darkroom share the same roll-wide Film Calibration. You can lock it for the roll and override it to rescue an individual frame. Each mode keeps its own finishing settings when you switch. You can choose to migrate an older project to DiV3.
- **DiV3 v7 dual-branch Cinema DI.** In Digital Cinema, you can use ACES 2, Classic DRT and Creative LUTs. In Film Print, preview eight MIT-licensed SDR/HDR stock pairs live in the LUT gallery, and organise custom LUTs in category folders or find them by searching. The 01–04 serial node graph has non-destructive taps and bypass. Use the 2D Printer Light Wheel and Cineon Log view to grade before the transform.
- **Physical Darkroom printing.** Choose from seven paper options, including measured characteristic curves and a derived neutral reference. The YMC and RGB enlarger heads are modelled on real hardware. Crop optically on the easel and view film on the backlit lightbox. You can meter greys and shadows and compare results with test strips and proofs. The colour-paper GPU ABI v2 supports paper black appearance and pre-paper contrast.
- **Device & Color Calibration Center.** Manage camera and scanner references in one place. Use ColorChecker Classic 24 to solve for a six- or ten-parameter `FilmSystemProfile` and validate it independently if needed.
- **Scientific handoffs and HDR.** Export a 32-bit float Scene-Linear Positive DNG 1.4 or a Cineon printing-density TIFF with either base density or the pre-LUT grade. Adaptive delivery uses Matched Base v2 for new Digital Cinema and native HDR print rendering.

**Improved**

- **Workspace and archival output.** Dust & Crop share a toolbox that can float or detach into a separate window. The workspace has resizable panes and still includes the three-column Strip Splitting workbench. When making an archival contact sheet, you can edit the layout and roll information separately.
- **Preview and memory.** Set `MemoryProfile` to Auto, Low memory or High performance. You can check live memory use and free up the cache. Eligible Standard and colour Darkroom finishing reuse film data already on the GPU and can fall back to the CPU. SIMD speeds up resampling for eligible RAW previews.

## v1.12.3（2026-12-26）

**新增**

- **全新三栏拆帧工作台，长条扫描更好切。** 拆帧弹窗提供更大画布与右侧参数栏，支持按 135/120 画幅重检、自动纠偏与微调倾角、为单格或整条预设 90° 朝向，并可一键套用到同卷其余长条，或直接导出无损 16 位 TIFF 单张；自动识别也更准确，能避开片边文字、齿孔与空白片尾。
- **支持随时重切或恢复整条，并放开相机 RAW 拆帧。** 无论导入时还是修图过程中，都可在底片条右键重新分割或恢复原条片（扫描件与相机 RAW 均适用）；重切会保留已有调色与除尘并支持一键撤销，同条切帧更流畅。
- **手动除尘升级，支持划痕、手动取样与污点检视。** 新增 `Alt+单击` 手动取样、拖动去划痕、羽化与不透明度调节，以及按 `A` 键开启的高反差「污点检视」视图（便于快速查灰，不影响导出）；修补痕迹默认隐藏（按 `H` 切换显示），红外除尘现也兼容多页灰度红外 TIFF 扫描件。

**改进**

- **拆帧与大裁切缩略图更清晰，三平台预览更跟手。** 长条子帧与大幅裁切在底片条中不再发糊；拖动滑条、缩放平移与裁切时的响应更快、内存更稳。
- **放大查看、自定义 LUT 与提示反馈更顺手。** 放大时会在倍率旁显示「加载原图… / 原图细节」；增删自定义 `.cube` 后无需重启即可刷新生效；网络异常或拖入空文件夹时提示更明确。

**修复**

- **修复 v1.12.2 引入的交互卡顿与裁切错位（重点改善 macOS 高分屏体验）。** 消除拖动滑条、缩放窗口和在外接盘/网盘拖框裁切时的卡顿闪断，以及拖框中途旋转或切换比例导致的错位。
- **改善无灯板与边缘微漏光底片的单张自动片基识别。** 宽片基留边（如 120 负片）与相机 RAW 翻拍更不易反相发灰偏青，也不再误把无边照片的暗角当成片基。
- **提升更新检查、自动保存与 HDR 导出稳定性。** 避免状态栏提示残留、切卷后自动保存状态错乱，以及导出前漏检原片改动。

---

**Added**

- **Redesigned 3-column strip-splitting workbench.** Enjoy a larger strip canvas with a dedicated right-hand panel for 135/120 format re-detection, tilt estimation and fine adjustment, per-frame or per-strip 90° orientation, one-click layout copy across the roll, and direct lossless 16-bit TIFF subframe export. Auto-detection now better avoids film-edge lettering, sprockets, and blank ends.
- **Re-split or restore strips anytime, including camera RAW.** Right-click any frame in the filmstrip to split, re-split, or restore a whole strip on both scans and camera RAW files—preserving existing edits and dust repairs with single-step undo and faster switching across subframes.
- **Upgraded manual dust & scratch tools plus multi-page IR TIFF support.** Adds `Alt+Click` manual sampling, drag-to-remove scratches, feather and opacity controls, and a high-contrast **Visualize Spots** preview (`A`) to spot faint dust easily. Spot markers stay hidden by default (`H` to toggle), and infrared dust detection now also supports multi-page grayscale infrared TIFF scans.

**Improved**

- **Sharper cropped thumbnails and smoother previews across all platforms.** Split subframes and tight crops stay crisp in the filmstrip, and sliders, panning, zooming, and cropping respond faster with steadier memory usage on Windows, macOS, and Linux.
- **Clearer zoom detail, instant LUT refresh, and better feedback.** Zooming shows a subtle full-resolution detail status, custom `.cube` changes load without restarting, and network or empty-folder errors are reported clearly.

**Fixed**

- **Fixed v1.12.2 stuttering and crop misalignment (especially on high-DPI macOS displays).** Eliminated lag and flickers while dragging sliders, resizing windows, or cropping on external/cloud drives, and fixed crop drift when rotating or changing aspect ratios mid-drag.
- **Fixed single-frame auto film-base casts on boardless or edge-leaked negatives.** Wide-rebate scans (such as 120 film) and camera RAW captures lock onto the true film base more reliably without mistaking full-bleed vignettes for film base.
- **Improved update check, auto-save, and HDR export reliability.** Prevented stuck update notices, stale auto-save warnings after switching rolls, and missed source-file change checks before HDR export.

## v1.12.2（2026-12-23）

**修复**

- **修复裁切 FFF / TIFF 扫描底片时可能闪退的问题。** 锁定比例拖框、从画面边缘外起手裁切、调整自动分割条片，或对长条底片做细窄裁切后切帧与创建虚拟副本时，现均可顺畅操作不再报错退出。
- **提升 macOS 裁切与窗口缩放时的预览稳定性。** 避免快速拖框或裁切提示栏弹出时出现画面错乱或意外闪退。
- **改进软件内自动更新的国内镜像回退体验。** GitHub 访问受限时更可靠地自动切到国内镜像完成检查与校验。

---

**Fixed**

- **Fixed crashes when cropping FFF and TIFF film scans.** Dragging with locked aspect ratios, starting a crop outside the image edge, adjusting auto-split strips, or switching frames and creating virtual copies after narrow strip crops now work reliably without crashing.
- **Improved macOS preview stability while cropping and resizing the window.** Prevented frame glitches or unexpected exits during rapid crop dragging and crop banner transitions.
- **Improved in-app update mirror fallback.** Updates now fall back more reliably to the mirror source when GitHub access is rate-limited.

## v1.12.1（2026-12-17）

**改进**

- **更完善的存储、缓存与 AI 组件管理。** 智能除尘不再默认在系统盘保留样本副本，可在「偏好设置 → 存储」或「除尘设置」中按需开启并设置目录与上限；存储页顶部新增整盘容量与分类占用示意条，直观展示磁盘剩余空间及各项占用，并支持 DNG 缓存、印样缓存与已下载 AI 组件（PURE Neg / Deep-WB）的一键清理，同时限制临时目录空间占用、在启动时自动清理异常退出遗留的临时文件与旧版组件。
- **直方图与示波器区域更大且支持缩放调高。** 增大了直方图、波形、RGB 分量图与矢量示波器的默认显示高度，标题栏新增一键放大/还原按键，并支持拖动底部手柄自由调节高度（双击恢复默认并自动记住偏好）。
- **优化自动分割条片的裁切与除尘交互。** 裁切工具新增「恢复分割格」按钮，可一键还原自动分割画格；135 辅助识别针对自动分割条片提供明确提示与跳过计数；VueScan RGBI 红外除尘支持按当前分割画格检测并展示不可用原因；扩裁后超出上次自动除尘检测范围时会在状态栏明确提醒。

**修复**

- **修复自定义图库印样目录超上限时可能误删目录内普通 JPEG 照片的问题。** 自定义印样缓存现隔离存放于专属子目录（`.revelare-sheets`），自动淘汰与清理不会触及原有照片。
- **修复编辑后快速切换照片时旧画格参数可能覆盖下一张照片的问题。**
- **修复自动分割条片的裁切恢复、除尘对齐与 RAW 导出偏差问题。** 裁掉齿孔后再拉回最大范围不再残留裁切；蒙版补画与手动除尘在长条扫描上位置与笔刷尺寸准确一致；RAW 分割帧的预览、单张/批量导出与智能除尘保持一致的拉直构图。
- **修复旋转、翻转与虚拟副本相关问题。** 旋转或翻转并裁切后的照片现可准确进行自动校准、自动色阶与智能防偏色；拖框裁切时旋转 90° 会保留当前裁切框；普通照片创建虚拟副本并裁切后，重开工程不再被误判为自动分割条片。

---

**Improved**

- **Better storage, cache, and AI component controls.** Dust training sample retention is now opt-in with configurable folder, size limit, and one-click cleanup under **Preferences → Storage** (and **Dust Settings**). The Storage page now opens with a whole-drive space bar showing remaining free space and color-coded category usage, adds cleanup controls for DNG cache, contact-sheet cache, and downloaded AI components (PURE Neg / Deep-WB), caps temporary workspace growth, and automatically sweeps leftover temp files and outdated component versions on startup.
- **Larger, resizable histogram and scopes area.** Increased the default height of the Histogram, Waveform, RGB Parade, and Vectorscope panel, added a one-click expand/restore toggle in its header, and added a bottom drag handle for custom height adjustment (double-click to reset, persisted across restarts).
- **Refined cropping and dust workflows for auto-split strips.** Added a **Reset split crop** button to restore a split frame's original cell, clear eligibility hints and skip counts for 135 auto-crop on split strips, per-cell VueScan RGBI infrared dust detection with clear unavailability tooltips, and explicit warnings when expanding a crop beyond the previous dust detection area.

**Fixed**

- **Prevented custom contact-sheet cache trimming from deleting unrelated JPEG photos.** Custom sheet caches are now isolated inside a dedicated `.revelare-sheets` subfolder so trimming and clearing never touch user photos.
- **Fixed rapid frame switching overwriting the next frame's edits with the previous frame's parameters.**
- **Fixed crop restoration, dust brush alignment/sizing, and RAW export consistency on auto-split strips.** Expanding a tightened split crop back to maximum now recovers the full frame cleanly; mask review and manual dust brushes stay accurately aligned and sized across preview, zoom, and export; split RAW previews, single/batch exports, and dust detection share the same straightening grid.
- **Fixed rotation, flip, and virtual-copy edge cases.** Auto-calibration, Auto Levels, and Smart Color Cast now sample the right area on rotated or flipped cropped frames; rotating 90° during crop editing preserves uncommitted crop drafts; cropping a virtual copy of an ordinary photo no longer misclassifies it as a split strip on reopen.

## v1.12.0（2026-12-10）

**新增**

- **支持直接导入常见 8 位图像。** 现可直接导入 8 位 JPEG、BMP 和 PNG 格式的扫描图，并自动识别图片内嵌的色彩配置。[#15](https://github.com/Toshihiko-Lin/Open-Revelare/pull/15)
- **新增更多色彩分析视图。** 在直方图和波形之外新增 RGB 分量图与矢量示波器（支持 2× 放大与肤色参考线），波形图补充了亮度刻度与参考线，便于判断偏色与曝光分布。[#16](https://github.com/Toshihiko-Lin/Open-Revelare/pull/16)
- **新增「逐帧独立自动校准」。** 可按每张照片各自的裁切与遮罩逐张完成自动校准，适合同卷光比或曝光差异较大的情况，支持随时取消与一键撤销。[#16](https://github.com/Toshihiko-Lin/Open-Revelare/pull/16)
- **支持悬停滑条用方向键微调。** 鼠标停在参数滑条上即可用左右方向键精细调节数值，输入文字或框选时会自动让出按键。[#17](https://github.com/Toshihiko-Lin/Open-Revelare/pull/17)
- **支持软件内自动更新。** 检测到新版本后可在弹窗内直接下载安装并校验完整性，支持 GitHub / Gitee 镜像切换与失败回退，并保留浏览器手动下载。

**界面优化**

- 优化界面布局与操作体验。
- **改进除尘审核体验（同步 PURE Neg 0.4.10）。** 除尘画笔与橡皮擦自动记住最近使用的半径（滑块与 `[`、`]` 快捷键调整均会保存并跨重启沿用）；切换照片、往返图库或暂时收起除尘栏时，保留尚未应用的审核草稿与蒙版，切回后直接复用已有修复预览与撤销记录。

**修复**

- **修复超大体积与超高像素 RAW 打开及导出失败的问题。** 现可正常打开富士 GFX 4 亿像素合成 DNG 等超大 RAW 文件，并顺利导出超大尺寸 32 位 TIFF（自动兼容大图格式并保留 EXIF 信息）。
- **修复预览缩放跳位与放大查看时的亮度、位置偏差。** macOS 触控板双指捏合与滚轮缩放更平滑跟手；放大查看高清细节时，亮度与画面位置更准确一致，减少闪烁或错位。[#18](https://github.com/Toshihiko-Lin/Open-Revelare/pull/18)

---

**Added**

- **Direct import for 8-bit images.** Open 8-bit JPEG, BMP, and PNG scans directly while automatically honoring their embedded color profiles. [#15](https://github.com/Toshihiko-Lin/Open-Revelare/pull/15)
- **More color analysis views.** Added RGB Parade and Vectorscope (with 2× zoom and a skin-tone reference line) alongside Histogram and Waveform, plus brightness ticks and reference guides on the waveform. [#16](https://github.com/Toshihiko-Lin/Open-Revelare/pull/16)
- **Per-frame roll auto-calibration.** Auto-calibrate every frame in a roll independently based on its own crop and mask—handy for rolls with mixed lighting—with cancel support and single-step undo. [#16](https://github.com/Toshihiko-Lin/Open-Revelare/pull/16)
- **Arrow-key slider fine-tuning.** Hover over any slider and press Left or Right arrow keys for fine adjustments without interfering with typing or selection tools. [#17](https://github.com/Toshihiko-Lin/Open-Revelare/pull/17)
- **In-app automatic updates.** Download, verify, and install new releases directly from the update dialog with GitHub/Gitee mirror fallback, while keeping manual browser download available.

**UI improvements**

- Improved interface layout and user experience.
- **Improved dust review workflow (aligned with PURE Neg 0.4.10).** The dust brush and eraser remember the last used radius across frames, sessions, and app restarts (via both the slider and `[` / `]` shortcuts); unapplied review drafts and masks are preserved when switching frames, visiting the library, or closing the dust bar, reusing the ready repaired preview and undo history on return.

**Fixed**

- **Opening and exporting very large high-resolution RAW files.** Ultra-high-resolution files such as 400 MP Fujifilm GFX Pixel Shift DNGs now open reliably and export cleanly to large 32-bit TIFFs with EXIF metadata preserved.
- **Preview zoom jumps and zoomed-in brightness or alignment shifts.** Trackpad pinch and scroll zooming on macOS are now smooth and centered on the pointer, and zoomed-in high-resolution detail views stay consistent in brightness and alignment. [#18](https://github.com/Toshihiko-Lin/Open-Revelare/pull/18)

## v1.11.4（2026-11-27）

**新增**

- 线性 DNG 导出新增「PhotoLab 兼容」选项。

**修复**

- 改善 macOS 上选择导出位置时的稳定性。
- 改善长文件名和重名处理，减少在较慢的目录导出时窗口无响应的情况。

---

**Added**

- Added a PhotoLab compatibility option for linear DNG exports.

**Fixed**

- Improved stability when choosing where to save exports on macOS.
- Improved handling of long and duplicate names, and kept the window responsive when checking slow export folders.

## v1.11.3（2026-11-26）

**修复**

- 导出的 DNG 在兼容软件中打开时，颜色和亮度更接近 OpenRevelare 里的预览。

---

**Fixed**

- Exported DNGs now look closer to the OpenRevelare preview in compatible apps, with more consistent colors and brightness.

## v1.11.2（2026-11-24）

**修复**

- 修复 macOS 导出 JPEG 或 HEIC 时可能误报内存不足的问题。可用内存估算现在会计入部分可回收的文件缓存。[#13](https://github.com/Toshihiko-Lin/Open-Revelare/issues/13)

---

**Fixed**

- Fixed an incorrect low-memory error that could block JPEG or HEIC exports on macOS. The available memory estimate now includes a portion of the reclaimable file cache. [#13](https://github.com/Toshihiko-Lin/Open-Revelare/issues/13)

## v1.11.1（2026-11-22）

**性能优化**

- **整卷导入更快。** 缩短 RAW 分析和缩略图生成的等待时间，内存紧张时自动降低并发。
- **预览响应更快。** 调整 LUT、输出色域或 HDR 上限后，更快看到效果。
- **大图导出更省内存。** 可在「偏好设置 → 图像与性能 → 照片导出」选择「串行（低内存）」。若导出提示内存不足，可释放内存后重试。

---

**Performance improvements**

- **Faster roll imports.** RAW analysis and thumbnail generation take less time. Fewer files are processed at once when memory is low.
- **More responsive previews.** See changes to LUTs, output color space, and HDR peak brightness sooner.
- **Lower memory use when exporting large photos.** Choose Sequential (low memory) under Preferences → Imaging & Performance → Photo export. If an export runs out of available memory, free up memory and retry.


## v1.11.0（2026-11-22）

**新增**

- **正片（反转片）支持。** 导入彩色或黑白正片后，可手动采样光源和片基、调整观片亮度，并将光源校准同步到整卷。
- **相机与扫描仪采集校准（试验）。** 可记录设备校准信息，或应用相机暗场／无片场校正、扫描仪输入 ICC。
- **扫描仪 DNG 导入。** 支持 VueScan、SilverFast 等软件输出的兼容未压缩 16 位 RGB／RGBI DNG，自动读取完整扫描图像。
- **红外除尘。** 对兼容的 VueScan RGBI DNG，可用红外通道检测灰尘和划痕，并在应用前检查、编辑蒙版。

**调整**

- 装好 PURENeg 后，自动检测、红外检测和手绘得到的除尘蒙版统一使用 PURENeg 填充。
- LibRaw 更新至 0.22.3。

**修复**

- 修复 Linux/X11 上整卷处理进度浮层的兼容性问题。
- 修复可用内存较低时，小型扫描仪校准 TIFF 被误判为内存不足的问题。

---

**Added**

- **Slide (reversal film) support.** Import color or black-and-white slides, sample the light source and film base manually, and adjust viewing brightness. Sync light-source calibration across the roll.
- **Camera and scanner capture calibration (experimental).** Record device calibration details or apply camera dark/open-gate correction or a scanner input ICC profile.
- **Scanner DNG import.** Import compatible uncompressed 16-bit RGB/RGBI DNGs from VueScan, SilverFast, and other software at full resolution.
- **Infrared dust removal.** Detect dust and scratches in compatible VueScan RGBI DNGs, then review and edit the mask before applying it.

**Changed**

- When PURENeg is installed, it fills dust masks from automatic detection, infrared detection and manual painting.
- Updated LibRaw to 0.22.3.

**Fixed**

- Fixed a compatibility issue with the roll processing progress overlay on Linux/X11.
- Fixed an incorrect low-memory error when opening small scanner calibration TIFFs.

## v1.10.0（2026-11-13）

**新增**

- **PURENeg 自动除尘。** 检测点尘、纤维与划痕，支持补画／恢复、逐笔撤销重做和按住对比，确认后保存与导出。组件首次使用按需下载；含自动蒙版的工程需用新版打开。
- **135 全幅正负片自动裁切与拉直。** 支持单张和整卷处理，可选择保留齿孔；识别结果可撤销，不确定时保留原裁切。
- **PURE Neg 训练样本反馈。** 保留检测与人工修正样本，重启后可继续导出训练数据包，并查看原项目反馈渠道；由用户自愿分享。
- **批量导出结果面板。** 按状态筛选，查看逐帧错误与输出路径、定位原片，一键复制完整报告，并重试失败和未执行项。

**修复**

- 改善大图预览和调整曝光、反差、曲线时的响应，减少等待与内存占用。
- “重置本帧成片调整”保留底片校准、裁切、扫描分格和修复，支持一步撤销。
- 修复窄窗口中顶部操作和裁切确认按钮被截断、遮挡的问题；胶片栏与分析区可折叠，腾出预览空间。
- 镜头校正逐帧匹配，优先使用可用的内嵌参数，其次 Lensfun，改善部分 Sony／DNG 照片的校正。精简镜头与平场面板，批量操作和高级设置按需展开，手动微调更直接。

感谢 [PURE Neg](https://github.com/easonzhangbin/PURENeg)、[film-dust](https://github.com/magholmes/film-dust) 开放除尘引擎，以及 [i3nit（#10）](https://github.com/Toshihiko-Lin/Open-Revelare/pull/10) 提供 135 裁切基础实现。

---

**Added**

- **PURENeg Auto dust.** Detect dust, fibers and scratches; refine with Paint/Restore, undo or redo each stroke, and hold to compare before applying repairs for saving and export. The optional component downloads on first use. Projects containing automatic masks require the new version.
- **Automatic cropping and straightening for 135 full-frame positives and negatives.** Process individual photos or a whole roll, with optional perforation retention. Results can be undone; uncertain detections keep the previous crop.
- **PURE Neg training sample feedback.** Preserve detection and manual corrections across restarts, export training datasets, and access upstream feedback channels for voluntary sharing.
- **Batch export results panel.** Filter by status, inspect per-frame errors and output paths, locate originals, copy a complete report, and retry failed or pending items.

**Fixed**

- Improved responsiveness for large previews and exposure, contrast and curve adjustments, with less waiting and lower memory use.
- Resetting this frame's finishing keeps film calibration, crop, split-frame identity and repairs, and can be undone in one step.
- Fixed clipped navigation actions and obscured crop confirmation buttons in narrow windows. Collapse the film strip and analysis area to make more room for the preview.
- Match lens correction per photo, preferring usable embedded data and falling back to Lensfun, improving correction for some Sony/DNG photos. Simplified lens and flat-field controls keep batch actions and advanced settings available on demand, with direct access to manual fine-tuning.

Thanks to [PURE Neg](https://github.com/easonzhangbin/PURENeg) and [film-dust](https://github.com/magholmes/film-dust) for their open-source dust-removal engines, and [i3nit (#10)](https://github.com/Toshihiko-Lin/Open-Revelare/pull/10) for the initial 135 crop implementation.

## v1.9.0（2026-11-04）

**新增功能**

- **处理更快，修片更流畅。** 加快 RAW／TIFF 导入、浏览、印样和导出，降低内存占用；减少拖动滑杆、调整曲线时的卡顿，切换照片时避免旧画面覆盖。
- 新增 Lensfun 离线自动镜头匹配，按首张 RAW 校正整卷畸变与暗角，可查看详情并整卷启停；LCC 优先处理暗角。
- Deep-WB 改为按需安装，支持在线下载与离线安装，升级保留模型；使用前需确认 CC BY-NC-SA 4.0 非商业许可。
- 除尘修复更自然（参考 [Film Dust Cleaner](https://gitee.com/filmdust/film-dust-cleaner) 设计思路，独立实现）；新增相机色彩底片预览，仅影响查看。
- **界面焕新，提升使用体验。** 优化工作台、偏好设置与浅深主题，支持拖放导入和快捷切换主题、语言；批量操作更清楚，处理进度更直观，首次使用更易上手。

**修复**

- 修复低曝光 RAW 边缘齿孔识别、部分压缩 TIFF 局部读取及无效 FFF 误识别；修复编辑卷信息后印样拍摄与冲洗信息丢失。
- 修复缩略图不随侧栏放大、菜单翻译遗漏、打开 LUT 文件夹误触发导入、偏好设置取消未还原，以及裁切按钮随说明隐藏的问题。

---

**New features**

- **Faster processing, smoother editing.** Faster RAW/TIFF import, browsing, contact sheets and exports with lower memory use. More responsive sliders and curves, with stale previews prevented from replacing the current photo.
- Added offline Lensfun matching to correct roll-wide distortion and vignetting from the first RAW's capture settings, with details and a roll-wide toggle. LCC takes priority for vignetting.
- Deep-WB is installed on demand, supports online and offline installation, and survives upgrades. Requires acceptance of its CC BY-NC-SA 4.0 non-commercial license.
- More natural dust repair, independently implemented with inspiration from [Film Dust Cleaner](https://gitee.com/filmdust/film-dust-cleaner). Added camera-colour negative previews for viewing only.
- **A refreshed interface for easier everyday use.** Refined workbench, preferences and light/dark themes, with drag-and-drop import and quick theme and language switching. Clearer batch actions and progress, with easier first-use guidance.

**Fixed**

- Fixed edge sprocket detection on dim RAW captures, region reads in some compressed TIFFs, and false recognition of invalid FFF files. Preserved contact-sheet capture and processing details when editing roll information.
- Fixed thumbnail resizing, missing menu translations, Open LUT Folder triggering import, cancelled preferences not reverting previews, and crop buttons disappearing with help text.

## v1.8.6.4（2026-10-24）

**修复**

- 修复同一 RAW 原片的母本与虚拟副本使用不同裁切时，重开工程后成片预览显示错误范围、与导出不一致的问题。预览现在正确读取各自的裁切区域；已有工程无需重新裁切。
- 修复上一张照片的裁切预设被带入下一张、再次选择相同比例无响应的问题。载入后按该照片的实际裁切比例显示匹配预设，支持横竖方向；自定义比例显示“自由”，保留已有裁切范围。

---

**Fixed**

- Fixed incorrect photo preview framing after reopening projects where an original RAW frame and its virtual copies have different crops. Previews now read each frame's crop region correctly and match exports; existing projects do not need to be cropped again.
- Fixed crop presets carrying over from the previous photo and ignoring the same ratio when selected again. Loading a photo shows the preset matching its actual crop ratio in either orientation, or Free for a custom ratio, while preserving its saved crop.

## v1.8.6.3（2026-10-22）

**修复**

- 修复印样横竖照片混排时被拉伸、最后一行编号被底栏遮挡的问题。

**新增与改进**

- HDR HEIC 导出新增 **Adaptive HDR（标准增益图）** 选项，可选择 sRGB 或 Display P3 基底；支持 HEIC 的普通查看器显示 SDR，支持标准增益图的 HDR 查看器可恢复高光，实际效果取决于系统和应用支持。
- 默认保留直接 BT.2020 PQ 导出；导出界面提示直接 PQ 通常体积较小、Adaptive HDR 通常体积较大。大尺寸增益图采用较低分辨率并单独压缩，减少额外体积，同时支持完整文件大小限制。
- 印样排版更规整、饱满：完整行两端与底端对齐，末行不足时左对齐；保留照片原比例和顺序，沿用新版模板的留白节奏，减少多余空白。

---

**Fixed**

- Fixed stretched photos in contact sheets with mixed orientations and final-row frame numbers hidden by the footer.

**Added and improved**

- Added **Adaptive HDR (ISO gain map)** HEIC exports with an sRGB or Display P3 base. Standard HEIC viewers display SDR; HDR viewers supporting ISO gain maps can restore highlights. Actual HDR presentation depends on the OS and app.
- Direct BT.2020 PQ remains the default. Export hints explain that PQ files are usually smaller than Adaptive HDR files. Large gain maps use a reduced resolution and separate compression to reduce overhead, with file-size limits covering the complete container.
- More balanced, fuller contact sheets: full rows align at both sides and along the bottom, while an incomplete final row stays left-aligned. Preserves photo proportions and order, with spacing consistent with the new template and less excess whitespace.

## v1.8.6.1（2026-10-18）

**修复**

- 修复新导入、裁切和成片调整后误提示“标定来自旧版模型”的问题。
- 修复印样预览与导出排版不一致的问题。
- 优化印样自动排版，减少四周留白，末行无需填满。

**新增与改进**

- 高像素 RAW 导入与自动去色罩更快，减少等待和界面卡顿。
- HEIC 导出支持自动硬件加速，不支持时自动回退；降低高像素 HDR 照片导出的内存占用。
- 印样导出新增小、中、大三档，约 6、12、24 MP，默认中档并记住选择。

---

**Fixed**

- Fixed incorrect old-model calibration warnings after importing, cropping or adjusting photos.
- Fixed contact-sheet layout differences between previews and exports.
- Improved automatic contact-sheet layout with smaller margins, allowing an incomplete final row.

**Added and improved**

- Faster high-resolution RAW import and automatic roll calibration, with less waiting and freezing.
- Automatic hardware acceleration for HEIC exports, with software fallback and lower memory use for high-resolution HDR photos.
- Added small, medium and large contact-sheet exports at approximately 6, 12 and 24 MP. Defaults to medium and remembers your choice.

## v1.8.6（2026-10-18）

**修复**

- **工程保存与重开更可靠。** 关闭时会等待保存；失败可重试或另存恢复副本。其他窗口修改同一工程时会提示冲突。LCC 等校正选择会保留，缺失原片或参考时会提醒并阻止错误导出。
- **编辑与同步更安全。** 移除、添加和排序照片可撤销；整组同步失败不会留下半套修改。重定位原片会核对内容特征，避免误用同名文件。
- **整卷导出可恢复。** 单张失败不会中断其他照片；重开工程后仍可查看结果，只重试未完成项目。工程或参考改变时会阻止沿用旧任务。
- **修正颜色与缓存问题。** HDR JPEG 在普通 SDR 查看器中的颜色更准确，齿孔填白不再被调色染色；替换原片后不会继续显示旧预览。已有 HDR JPEG 需要重新导出。
- **改善 HDR JPEG 与 DNG 的兼容性。** 让更多查看软件正确读取导出的照片。导出时会提示 TIFF 的手机相册支持限制，以及 DNG 可能只显示缩略图的情况。已有文件需要重新导出。

**新增与改进**

- **整卷导出支持逐张填写 EXIF。** 在胶片拍摄信息侧栏通过左右按钮切换照片，并查看缩略图和帧序号；机身、镜头默认同步整卷，取消各自同步后可单张修改。ISO、光圈、快门、焦距、拍摄时间等参数独立保存，导出重试和任务恢复也会保留逐张信息。
- **新增 HEIC 导出。** 支持导出普通或 HDR 照片，可选择输出尺寸和文件大小限制；HDR 显示需要设备和查看器支持。导出窗口可直接选择 HEIC、JPEG、TIFF、DNG 等格式，胶片拍摄信息可在侧栏填写。
- **工程可以连同原片归档。** 可一起保存原片、校正参考和自定义 LUT，并查看所需文件清单；取消或复制失败不会留下不完整的归档。
- **智能色偏修正更易判断。** 最多分析 30 轮，结果稳定时提前结束；完成后直接提示结果，不确定时可检查画面、撤销或改用灰卡采样。
- **常用界面更简洁。** 导入以添加照片为主，同步详情按需查看；导出摘要和保存失败提醒保持可见。“第一卷”指南补充了操作与恢复步骤。
- **浏览更流畅。** 空闲时预热相邻照片，并补充预览及 RAW 读取、解压和处理的分阶段性能诊断，便于定位卡顿。
- **图像处理支持自适应 GPU 加速。** 支持 Windows 与 macOS，可加速缩放、输出锐化和胶片风格 LUT 插值；导出时可在 GPU 上连续完成缩放与锐化，减少数据传输。默认按实测选择较快的方式，持续变慢时自动退回 CPU，也可在偏好设置中关闭。实际导出提速取决于照片、设置和设备，RAW 解码、ICC 转换与文件编码仍使用 CPU。
- **低显存设备处理更稳。** 分配前检查显存预算，锐化支持分块处理；显存不足时仅回退当前任务，后续照片仍可使用 GPU 加速。
- **多种格式导出更快。** 优化 JPEG、TIFF 和 DNG 的导出速度，减少限制文件大小时的重复处理。实际提速取决于照片尺寸、导出设置和设备。

---

**Fixed**

- **More reliable project saves and reopening.** Closing waits for edits to save; failures allow retry or a recovery copy. Conflicting changes from another window are detected. Calibration choices are retained, while missing originals or references are reported before export.
- **Safer editing and syncing.** Photo removal, addition and reordering can be undone. Failed group syncs leave existing edits intact. Relinking checks more than a matching filename.
- **Recoverable roll exports.** One failed photo does not stop the rest. Reopen the project to review results and retry unfinished items; changed projects or references block stale retries.
- **Corrected colour and cache issues.** HDR JPEG colours are more accurate in ordinary SDR viewers, white sprocket fill stays white, and replaced originals no longer show stale previews. Existing HDR JPEGs need re-exporting.
- **Improved HDR JPEG and DNG compatibility.** More viewers can read exported photos correctly. Export hints explain limited TIFF support in phone galleries and cases where DNG files show only a thumbnail. Existing files need re-exporting.

**Added and improved**

- **Per-photo EXIF editing in roll exports.** Switch between photos with left and right buttons in the film capture side panel, with a thumbnail and frame number for reference. Camera and lens details sync across the roll by default; turn off either sync to override that photo. ISO, aperture, shutter speed, focal length and capture time stay independent for each photo, including export retries and task recovery.
- **New HEIC export.** Export SDR or HDR photos with output size and file-size controls. HDR display requires a compatible device and viewer. Choose HEIC, JPEG, TIFF or DNG directly in the export window, and enter film capture details in a side panel.
- **Portable project archives.** Save originals, calibration references and custom LUTs with the project, and review its required files. Cancelled or failed copies do not leave incomplete archives.
- **Clearer smart color-cast correction.** Analysis can run for up to 30 rounds and stops early when stable. Uncertain results offer clear advice to inspect, undo or use a grey card.
- **Less clutter in common tasks.** Import focuses on adding photos, sync details appear on demand, and export summaries and save failures remain visible. The First roll guide covers the workflow and recovery.
- **Smoother browsing.** Adjacent photos are prepared while idle, with added phase timings for previews and RAW reading, unpacking and processing to investigate delays.
- **Adaptive GPU acceleration.** Supports resizing, output sharpening and film-look LUT interpolation on Windows and macOS. Exports can resize and sharpen on the GPU in one sequence to reduce transfers. The app selects the faster method through measurement and falls back to CPU after sustained slowdowns; acceleration can also be disabled in Preferences. Overall export gains depend on the photo, settings and device; RAW decoding, ICC conversion and file encoding remain on CPU.
- **More reliable processing with limited GPU memory.** Checks the memory budget before allocation and supports tiled sharpening. Insufficient GPU memory sends only the current operation to CPU, allowing later photos to continue using acceleration.
- **Faster exports across formats.** Improved JPEG, TIFF and DNG export performance, with less repeated processing when limiting file size. Actual gains depend on photo dimensions, export settings and device.

## v1.8.5.1（2026-10-14）

**修复**

- **修复 HDR 增益图 JPEG 导出的高光颜色偏差。** 增益图改为分别保存 RGB 通道的增益，避免仅恢复亮度时沿用 SDR 基底的高光颜色，使支持逐通道增益图的查看软件能更准确地还原 HDR 预览中的高光颜色。适用于 sRGB 和 Display P3 基底，需要重新导出照片。
- **正确显示和识别四段修复版本号。** 保留 `1.8.5.1` 的第四段，避免升级后仍将自身识别为 `1.8.5`、反复提示同一更新。

**改进**

- **降低原尺寸 HDR JPEG 导出的计算和内存开销。** 复用增益图计算缓冲区，并行统计通道增益范围；2400 万像素合成图测试中，增益图计算耗时约减少 30%，临时内存分配减少约 288 MB。实际整张导出耗时取决于原图尺寸、解码和渲染设置。

---

**Fixed**

- **Corrected highlight colour differences in HDR gain-map JPEG exports.** Gain maps now store separate RGB gains instead of restoring luminance alone and retaining the SDR base's highlight colour. Viewers supporting per-channel gain maps can reconstruct HDR preview highlights more accurately. Applies to sRGB and Display P3 bases; photos must be exported again.
- **Preserved four-part hotfix version numbers.** The app now identifies itself as `1.8.5.1` rather than truncating it to `1.8.5`, preventing repeated notices for the same update after upgrading.

**Improved**

- **Reduced computation and memory overhead for full-resolution HDR JPEG exports.** Gain-map computation reuses its buffer and determines channel gain ranges in parallel. A 24-megapixel synthetic benchmark showed approximately 30% less gain-map computation time and 288 MB less temporary allocation. Total export time depends on source dimensions, decoding and render settings.

## v1.8.5（2026-10-14）

**改进**

- **齿孔同步更顺手，底栏更紧凑。** 齿孔遮罩开关旁新增小型同步按钮，无需展开设置即可同步；风格选择框不再横跨底栏，给其他操作留出更多空间。
- **耗时操作可以随时取消。** 导出照片、生成或导出印样、智能色偏修正时，可直接点击状态旁的“取消”。当前步骤结束后任务停止，已导出的文件会保留。
- **等待任务时可以继续切换照片。** 任务进度持续显示；整卷导出与印样按开始时的照片和调整完成，不受后续编辑影响。智能色偏修正完成后应用到原来的照片，不会误改刚切换到的照片。
- **扩展更多相机的 RAW 支持。** 更新 RAW 解码组件，扩展对佳能 EOS R1 / R5 Mark II、富士 X-T50 / GFX 100S II、索尼 A9 III / A7CR、尼康 Z6 III / Z8（标准压缩）及松下 GH7 / S9 等相机的支持，并加入新版松下 RAW 编码支持。Windows、Linux 与 macOS 使用相同版本，具体机型与拍摄模式仍需实拍验证。
- **Windows 安装更省事。** RAW 解码无需额外安装 VC++ 运行库；Linux 继续兼容 Ubuntu 22.04 及更新系统。

---

**Improved**

- **Easier sprocket sync and a more compact toolbar.** A compact sync button beside the sprocket-mask checkbox lets you sync without expanding its settings. The film-look picker leaves more room for other controls on the bottom toolbar.
- **Cancel time-consuming operations whenever you need to.** Photo exports, contact-sheet generation / export and AI white balance now offer a Cancel button beside their status. The task stops after its current step finishes, keeping files already exported.
- **Keep browsing photos while a task runs.** Progress stays visible. Roll exports and contact sheets use the photos and adjustments chosen at the start, unaffected by later edits. AI white balance applies to the original photo when it finishes, without changing the photo you have switched to.
- **Broader RAW camera support.** Updated RAW decoding expands support for cameras including the Canon EOS R1 / R5 Mark II, Fujifilm X-T50 / GFX 100S II, Sony A9 III / A7CR, Nikon Z6 III / Z8 (standard compression), and Panasonic GH7 / S9, and adds support for newer Panasonic RAW encoding. Windows, Linux and macOS use the same version; individual cameras and recording modes still need testing with original files.
- **Simpler Windows setup.** RAW decoding requires no extra VC++ redistributable installation. Linux continues to support Ubuntu 22.04 and newer systems.

## v1.8.4（2026-10-11）

**改进**

- **GUI 优化。** 统一紧凑控件、灰阶分区与文字对比度，居中图库 / 修片切换，压缩顶部和预览下方工具栏；图库卡片宽度自适应，卷数与介绍移入侧栏，释放浏览空间，并改善窗口缩放时的组件遮挡及对话框布局。
- **按数字中间片流程整理校准与成片调整。** 输入状态、校正来源、适用条件和镜头 / 平场控件集中在“输入与校正详情”，可直接查看本帧校准依据。LUT 明确为独立外观处理，不参与输入设备标定；省略两页顶部的灰色说明，减少常驻文字。
- **齿孔遮罩默认关闭，开关保持可见。** 新导入胶卷不再自动启用遮罩；可直接勾选“启用齿孔遮罩”，并在“齿孔设置”中预览遮罩、调整阈值。自动校准仍会独立排除检测到的灯板区域。
- **齿孔同步独立于 Cineon。** 新增“同步齿孔遮罩”按钮，仅同步启用状态与阈值；优先应用到勾选帧，未勾选时应用到整卷，不改动色彩与裁切。
- **方向处理集中到负片 / 对比按钮附近。** 左右旋转、水平 / 垂直翻转，以及“同步旋转 / 翻转 / 拉直”放在预览工具栏同一区域；原几何折叠区改为“裁切”，保留裁切相关控件与独立同步入口。

**修复**

- **避免校正来源串卷。** 普通导入会清理上一卷的 RGB 分光与平场参考路径，防止旧来源进入新卷的报告和工程文件。
- **降低无齿孔画面的片基被误判为灯板、导致大面积扣白的风险。** 齿孔识别结合色彩关系、边缘片基形态及齿孔排列规律，不再仅依赖亮度；对过曝和接近中性的浅色片基采用更保守的判断。

---

**Improved**

- **GUI refinements.** Unified compact controls, neutral surfaces and text contrast; centred the Library / Develop switch and streamlined the top and preview toolbars. Adaptive library cards and a sidebar for roll counts and introductory text free up browsing space, while responsive layouts reduce clipping and overlap when resizing windows and dialogs.
- **Calibration and photo adjustments follow the digital-intermediate workflow.** Input status, correction sources, applicability and lens / flat-field controls are grouped under Input and correction details, with direct access to the frame report. LUTs are clearly separate look processing, independent of input-device calibration. Grey introductory text is removed from both tabs to reduce persistent text.
- **Sprocket masking now defaults to off, with its switch always visible.** Newly imported rolls no longer enable the mask automatically. Enable it directly, then preview the mask and adjust its threshold under Sprocket settings. Automatic calibration still independently excludes detected light-board regions.
- **Sprocket sync is separate from Cineon sync.** The new Sync sprocket mask button copies only the enabled state and threshold to checked frames, or the whole roll when none are checked, without changing colour or crop settings.
- **Orientation controls sit beside Negative / Compare.** Counterclockwise / clockwise rotation, horizontal / vertical flips, and Sync rotation / flips / straighten are grouped in the preview toolbar. The former geometry section is now Crop, retaining crop controls and its separate sync action.

**Fixed**

- **Prevented correction provenance leaking between rolls.** Plain imports clear the previous roll's RGB separation and flat-field reference paths so old sources cannot enter the new roll's report or project file.
- **Reduced the risk of film base being mistaken for the light board and whitening large areas in images without sprocket holes.** Detection now combines colour relationships, peripheral film-base geometry and repeated-hole alignment rather than relying on brightness alone, with more conservative handling of clipped captures and thin, nearly neutral film bases.

## v1.8.3（2026-09-29）

**改进**

- 新增非破坏性手动除尘，支持修复 / 擦除笔连续涂抹、红色蒙版范围预览，以及 `[` / `]` 调整笔刷大小；修复结果同步用于预览和导出。

**修复**

- 裁切选框拖动卡顿及 Windows 预览切换黑屏。
- 降低整卷自动分析的内存峰值和闪退风险；诊断命令空输入也能安全退出。
- Windows 与 macOS 预览缓存会随内存压力回收远处图片，同时保留当前及相邻帧；后台优先预热两侧邻帧，切换图片更流畅。

---

**Improved**

- Added non-destructive manual dust removal with continuous Repair / Erase brush strokes, red mask previews, and `[` / `]` brush-size shortcuts; repairs apply consistently to preview and export.

**Fixed**

- Fixed crop-frame dragging lag and the black transition when switching Windows previews.
- Reduced roll-analysis memory peaks and crash risk; diagnostic commands now handle empty input safely.
- On Windows and macOS, the preview cache releases distant frames under memory pressure while retaining the current and adjacent frames; background warm-up prioritizes both neighbours for smoother switching.

## v1.8.2（2026-09-27）

**改进**

- **预览与诊断更流畅。** 拖动参数、切换波形图或直方图时减少重复处理，过期的预览任务会及时停止。
- **底片与观感调整更直观。** 标签与图标更易区分；高光、阴影和主 D_max 调整更好地保持色彩，旧工程可按提示迁移到新版色彩管理。
- **自动校准更可靠。** 整卷与单张校准更能适应不同画面和片基，失败或切换胶卷时不会留下不完整、过期的结果；同时修复部分画面校准后过暗的问题。主界面只保留“可靠 / 参考 / 需确认”，详细依据可在技术报告中查看。
- **RAW、TIFF 与大图处理更稳健。** 异常色彩信息会安全回退，不兼容的校正参考图会提前提示；大图校正占用更少内存。
- **印样信息区更像完整的实验室记录。** 仅显示已填写内容，支持同时记录 ISO / EI，并改进排版、字体与 Revelare 来源签章。

---

**Improved**

- **Preview and diagnostics feel smoother.** Parameter changes and waveform/histogram switching avoid repeated work, while obsolete preview tasks stop promptly.
- **Negative and look controls are clearer.** Labels and icons are easier to distinguish; highlight, shadow and master D_max adjustments preserve colour more naturally, and legacy projects can migrate to the new colour-managed rendering with clear guidance.
- **Automatic calibration is more reliable.** Roll-wide and single-frame calibration handle varied scenes and film bases better, and failed or cancelled analysis cannot leave partial or stale results. This also fixes some images becoming too dark after calibration. The main panel now shows simple confidence labels, with details kept in the technical report.
- **RAW, TIFF and large-image processing are more robust.** Invalid colour metadata falls back safely, incompatible correction references are caught early, and large-image correction uses less memory.
- **Contact-sheet details now read like a complete lab record.** Empty fields collapse automatically, ISO and EI can be recorded together, and the typography, spacing and Revelare provenance signature have been refined.

## v1.8.1（2026-09-25）

**品牌与发行资源**

- 更新应用图标至新版胶片标识，并同步 Windows、Avalonia 窗口、关于页与 macOS 图标资源。

**构图同步与交互改进**

- **底片、观感与构图同步明确分离。** Cineon / Display 同步不再携带旋转、翻转、拉直或裁切；几何面板提供独立的“同步旋转 / 翻转 / 拉直”和“同步裁切”，裁切会按目标帧自己的底片区域重新定位，适用于半格与不同分格的工程。
- **修复裁切编辑状态下复制 / 粘贴可能丢失裁切的问题。** 复制和粘贴现在使用可保存快照，不会把裁切工具的临时渲染状态写回工程。
- **降低信息密集区域的认知负荷。** 胶片条和预览区右键菜单按帧操作、底片、观感和构图分组；顶栏工具按钮补充明确的工作区 / 编辑提示。
- **胶片条新增“全选帧”和“清除选择”。** 可直接准备下一次批量复制、同步或结构操作。

**改进**

- **印样重新平衡画面与卷信息。** 自动排版改为按照片实际占页面积选择行列；原表格式标识栏改为更有分量的四行实验室记录页脚，只显示已填写内容，并使用独立放置的 `Revelare` 文字 Logo（深色版使用负片反相版本）。页脚高度为紧凑初版的两倍以上；独立页眉取消，让照片网格上移，避免放大页脚后重新撑出宽边。卷号 / 胶卷 / 帧数归入记录区首行，不再与 Logo 混排；其后三行依次为相机 / ISO / 日期、冲洗店 / 工艺 / 地点，以及独占末行的备注。外边距与帧号带保持紧凑，未满的末条仍像真实 contact sheet 一样左对齐；排版字体使用更接近胶片边码的 Bahnschrift（不可用时回退到 Noto Sans / Inter）。自动调整以及 1:1 / 4:3 / 3:2、横竖比例选择完整保留。

- **胶片条多选支持 Ctrl 点选与 Shift 连选**。批量创建虚拟副本、移除帧、粘贴参数或同步几何后，会自动取消全部勾选。

- **Linux HDR 预览明确延后至 Avalonia 提供安全接口**。Linux 继续使用有明确诊断的 SDR surface；HDR 调整、增益图 JPEG 与 float32 TIFF 导出不受影响，不再规划通过私有 Wayland handle 实现。

---

**Improved**

- **Updated the application icon to the new film mark**, including the Windows, Avalonia window, About dialog and macOS icon resources.

- **Negative, look and composition sync are now explicit layers.** Cineon / Display sync never carries rotation, flips, straighten or crop; the Geometry / crop panel provides separate sync commands, and crop rectangles are rebased onto each target negative for half-frame and mixed-split rolls.
- **Copying or pasting while the crop tool is open no longer loses the crop.** Parameter operations now use a storage snapshot instead of the crop tool's temporary render state.
- **Dense interaction areas are grouped by intent.** Film-strip and preview context menus separate frame operations, negative sync, look sync and composition sync; toolbar actions have clearer workspace and editing hints.
- **The film strip now offers Select all frames and Clear selection** for preparing the next batch operation.

- **Contact sheets now balance frames and roll information.** Automatic layout chooses rows and columns by actual photo coverage; the former form is now a substantial four-row lab-record footer containing only filled-in details and a separately placed `Revelare` wordmark (with a negative-inverted dark variant). The footer is more than twice the compact first revision's height. The separate header is gone, allowing the photo grid to rise and preventing the larger footer from recreating broad side borders. Roll number / film / frame count occupy the record's first row rather than sharing the logo lock-up; camera / ISO / date, lab / process / location, and Notes on its own final row follow. Print margins and frame-number bands stay tight, while a short final strip remains left-aligned like a physical contact print; typography uses film-edge-like Bahnschrift with Noto Sans / Inter fallbacks. Auto fitting and all 1:1 / 4:3 / 3:2 wide/tall choices remain available.

- **The film strip supports Ctrl-click selection and Shift-click ranges.** After creating virtual copies, removing frames, pasting parameters or syncing geometry in a batch, all ticks are cleared automatically.

- **Linux HDR display preview is explicitly deferred until Avalonia provides a safe API.** Linux keeps a clearly diagnosed SDR surface; HDR editing, gain-map JPEG and float32 TIFF export are unaffected, and private Wayland handles are no longer an implementation path.

## v1.8.0

**改进**

- **黑白负片模式**。整卷校准顶部勾选「黑白负片（整卷）」；与银影无关的白平衡、智能色偏修正与逐通道控件随之隐藏，灰卡采样保留（它定的是曝光位置），切回彩色时参数完整保留。选用印片风格时，印片自身的色偏仍会叠加在中性结果之上。

- **Display 白平衡新增吸管**。在正片上框选应为中性的区域即可解出色温与色调，不触及 Cineon 两端。

- **示波器新增波形图，溢出阈值开放调整**。过曝 / 欠曝由固定的 2% / 98% 改为可调，随程序保存。

- **导出新增文件名命名，长边尺寸精确落位**。从六种现成命名里选一个（原文件名、卷名 + 序号、冲洗日期 + 卷名 + 序号等），旁边即时显示这一帧的实际文件名，要别的可选「自定义…」按字段拼；单张导出据此预填保存对话框的名字。尺寸可选择允许放大。

- **导出新增输出锐化**。四档：无（保留颗粒）/ 低 / 标准 / 高；在缩放之后、写文件之前施加，只作用于亮度以避免彩色边缘出现彩边。线性 TIFF、线性 DNG 与 HDR 输出不做锐化。

- **新增线性 DNG 导出**。去除显示曲线的正片，在 Lightroom / Camera Raw 中可用 RAW 面板调整。反相与帧编辑已烘焙其中，并非相机 RAW 的原样封装。

- **导出弹窗重排**。分节成卡片、控件对齐同一列，不适用的选项直接隐藏而不是置灰，提示文字收短。窗口不再超出屏幕，Esc 关闭、Enter 确认。

- **新增【帮助 → 本帧技术报告】**。逐项列出本帧渲染所依赖的数值及其来源，支持一键复制。

- **放大至 100% 可见真实像素**。

- **缩放时补丁边缘的接缝显著减少**。

- **放大后的局部全分辨率出图更快**。

- **100% 缩放改按源像素 1:1 计**，读数计入显示器缩放。

- **图库支持排序**。可选依据：添加时间（默认）、最近修改、最近打开、卷名、卷号、冲洗日期，可切换正倒序；该项为空的卷排在末尾。

- **胶片条支持批量操作**。勾选多帧后，右键「创建虚拟副本」「从卷中移除」对每个勾选帧执行。

- **虚拟副本继承母帧的全部参数**，含 Display 参数与裁切。

- **几何 / 裁切面板新增同步按钮**。将本帧的旋转、翻转与拉直应用于勾选帧，未勾选时应用于整卷；不含裁切。

- **预览区右键菜单精简并标注快捷键**。

**修复**

- **满幅扫描不再被判为存在灯板、整卷大面积发白**。

- **尼康 High Efficiency / HE★ 的 NEF 不再显示为彩条**。LibRaw 不支持这两种压缩，请改用无损压缩或先转为 16-bit TIFF。

- **从图库重新进入当前卷，不再丢失尚未自动保存的修改**。

- **切卷时中止上一卷的整卷分析**，其结果不再落入随后打开的卷。

---

**Improved**

- **Black-and-white negatives have a mode of their own.** Tick "Black-and-white negative (whole roll)" at the top of Roll calibration; white balance, Deep-WB and the per-channel controls are hidden with it, while the grey-card sampler stays because it sets the exposure anchor. Switching back to colour restores every parameter. A print film emulation still adds its own cast on top of the neutral result.

- **The Display white balance has an eyedropper.** Drag over something on the positive that ought to be neutral to solve temperature and tint, leaving the Cineon ends alone.

- **A waveform, and adjustable clipping thresholds.** The over- and under-exposure ends are now adjustable instead of a fixed 2% / 98%, saved with the application.

- **Export takes a filename template, and the long edge lands exactly on the number asked for.** The template takes `{Original}` / `{Seq}` / `{Roll}` / `{RollNo}` / `{Camera}` / `{Film}` / `{Date}`, a field left empty is dropped along with its separator, and enlargement is available as a choice.

- **Output sharpening on export.** Four levels: none (keeps the grain), low, standard and high. It is applied after the resize and before the file is written, on luminance alone so that coloured edges do not gain a fringe. Linear TIFF, linear DNG and HDR exports are not sharpened.

- **Linear DNG export.** The finished positive with the display curve removed, which Lightroom and Camera Raw open with the raw panel live. It is not a repackaged camera RAW: the inversion and the frame edits are baked in.

- **Help → Frame technical report.** Every number this frame's rendering rests on, each with its source, with a copy button.

- **Zooming to 100% shows real pixels.**

- **Far less of a seam around the patch while zooming.**

- **The full-resolution patch arrives faster when zoomed in.**

- **100% zoom now means one source pixel per screen pixel**, with display scaling accounted for.

- **The library can be sorted.** By added time (the default), last modified, last opened, roll name, roll number or dev date, either direction; a roll whose field is empty goes last.

- **The film strip supports batch actions.** With several frames ticked, right-click "Create virtual copy" and "Remove from roll" act on each ticked frame.

- **A virtual copy now takes every parameter of its parent**, Display parameters and crop included.

- **A sync button in the Geometry / crop panel** applies this frame's rotation, flips and straighten to the ticked frames, or to the whole roll when none are ticked; the crop is not included.

- **The preview's right-click menu is shorter and shows its shortcuts.**

**Fixed**

- **A full-bleed scan is no longer read as having a light board and whitened across the roll.**

- **Nikon High Efficiency / HE★ NEFs no longer show as colour bars.** LibRaw supports neither codec; re-shoot losslessly or convert to 16-bit TIFF first.

- **Re-entering the open roll from the library no longer loses edits that autosave had not yet written.**

- **A roll-wide analysis is cancelled when the roll changes**, so its result no longer lands on the roll opened next.

## v1.7.3（2026-09-18）

**修复**

- **HDR 下调整 Display 反差不再偏红蓝**。反差与色阶锚定于 SDR 中灰与黑白点，暗部与中间调同 SDR；高光阴影与曲线仍跨至 HDR 上限。

- **HDR 下调整曝光，高光不再偏色**。超出上限的高光按整体亮度收顶，色相不变；预览软校样同样保持色相。

- **色调滑条方向修正：向右为洋红**。旧工程白平衡不变，滑条读数符号相反。

- **拖动 D_max / D_min 时预览不再红蓝闪动**。三个通道写完后只渲染一次。

- **D_min / D_max 逐通道滑条轨道色改为颜色 → 补色**。密度加大即该通道变暗，与画面变化方向一致。

- **曝光偏暗的翻拍卷，片夹黑边不再混入自动标定**。首轮识别不到时按胶片自身范围重新分格再找一遍；原本能识别的卷结果不变。

---

**Fixed**

- **Under HDR, Display contrast no longer casts red and blue.** Contrast and levels are anchored to SDR mid-grey and the black/white points, so shadows and mid-tones match SDR; highlights/shadows and curves still span the HDR limit.

- **Under HDR, exposure no longer shifts highlight colour.** Highlights past the limit are bounded by overall brightness with hue preserved; the preview soft proof preserves hue likewise.

- **Tint slider direction corrected: right is magenta.** Saved white balances are unchanged; the slider reading changes sign.

- **Dragging D_max / D_min no longer flickers the preview red and blue.** One render per step, after all three channels are written.

- **Per-channel D_min / D_max tracks now run colour → complement.** More density darkens that channel, matching the direction the picture moves.

- **On a dim copy-stand roll, the carrier's black frame no longer leaks into automatic calibration.** When the first search finds nothing, the histogram is re-binned over the film's own range and searched again; rolls already recognised are unchanged.

## v1.7.2（2026-09-16）

**改进**

- **拍了灰卡的卷可以框灰卡直接定色偏**。Cineon 标定在 D_min 与 D_max 之间新增「色偏修正」组，「灰卡采样 · Cineon 470」与智能色偏修正并列——解的是同一个量，一个是测量、一个是推测，有灰卡时用灰卡。框灰卡，它即标准灰，三通道落在码值 470，色偏和曝光位置一起定下，状态栏报亮度较标定动了几档。

- **Display 标签找回白平衡（色温 / 色调）**。标定阶段解的是胶片和扫描的色偏，白平衡是场景光源的冷暖，两层各答各的问题；旧工程存下的值照常回显。

- **「智能白平衡」改名「智能色偏修正」，收敛更快、更稳**。标定阶段没有白平衡的概念，它解的是色偏；步长按实际显示渲染重新推导，几轮即收敛，取残差最小的一轮并报出残差，亮度始终保持标定值。

- **齿孔遮罩和几何 / 裁切固定在右侧面板底部，切换 Cineon / Display 标签时一直在**。这两组和色彩无关，不再藏在 Cineon 标签里；面板有内容被挡在下方时会提示「还有内容，向下滚动」。

- **界面更新：右侧面板参数组卡片化、滑条带方向色，Cineon 三步标了 ①②③；导出窗口只显示所选格式的选项，提示文字改成人话**。

- **JPEG 导出可以限定文件不超过多少 MB**。导出窗口「JPEG 品质」下勾选「限制文件大小」并填一个数；超限时先从所选品质往下降（最低 40），仍超限再按整数倍缩小尺寸，实际用到的品质、尺寸和大小在状态栏报告。整卷导出逐帧各自守限。TIFF 无品质可降，选 TIFF 时不显示。

**修复**

- **Windows 上拖裁切框、拉平线、滑块时预览不再等鼠标停下才更新**。拖动中合成好的帧此前被当作过期丢弃；现在算完即上屏，全屏裁切拖动每步从 ~150 ms 到 ~20 ms。macOS 同路径一并修复，实机待验。

- **RGB 分光（Path A）导入的卷自动结果不再偏黄偏红**。色度补偿矩阵改在端点归一后作用，标定的黑白两端严格中性；白光/扫描卷不受影响，旧工程重新打开即生效。

---

**Improved**

- **A roll shot with a grey card can have its cast set straight off the card.** Cineon calibration gains a Cast correction group between D_min and D_max, with “Grey card · Cineon 470” beside Smart cast correction — the same quantity, one measured and one guessed; with a card in the roll, use the card. Box the card, it is the standard grey, all three channels land on code 470, setting cast and placement together, and the status bar reports how far brightness moved from calibration.

- **The Display tab gets White balance (temperature / tint) back.** Calibration solves the film's and the scan's cast; white balance is the warmth of the scene's light — two layers answering two questions. Values saved by older projects show up as before.

- **“Deep white balance” is renamed “Smart cast correction”, and converges faster and more steadily.** Calibration has no notion of white balance; the button solves a cast. The step is now derived for the actual display rendering, so a frame settles in a few rounds; the best round is kept and its residual reported, and brightness stays at the calibrated value throughout.

- **Sprocket mask and Geometry / crop now stay pinned at the bottom of the right-hand panel, whichever of Cineon / Display is open.** Neither is a colour parameter, so they no longer live inside the Cineon tab; the panel also says "more below, scroll down" when controls are hidden past the fold.

- **UI refresh: the right-hand panel groups become cards with direction-coloured sliders and the Cineon steps are numbered ①②③; the export dialog shows only the chosen format's options, with its hints rewritten in plain language.**

- **A JPEG export can be held under a size in MB.** Tick “Limit file size” under JPEG quality in the export dialog and enter a number; when the file is over, quality is lowered first (down to 40), and only if that is still too big is the picture shrunk by whole integer factors. The quality, size and bytes actually used are reported in the status bar, and a roll export holds every frame to the limit individually. TIFF has no quality to give up, so the option is not shown for it.

**Fixed**

- **The preview no longer waits for the pointer to stop while dragging the crop frame, straighten line or sliders on Windows.** Frames composed mid-drag were being discarded as stale; they are now presented as soon as they finish, and a full-screen crop drag went from ~150 ms a step to ~20 ms. macOS shares the fix; not yet verified on hardware.

- **RGB narrow-band (Path A) imports no longer come out yellow-red.** The chroma-compensation matrix now acts after endpoint normalisation, so both calibrated ends stay neutral; white-light/scanner rolls are unaffected, and saved projects pick it up on reopen.

## v1.7.1（2026-09-14）

**改进**

- **TIFF 导入快得多**。扫描 TIFF 改为多线程解码，预览、分格、导出一起受益；嵌了 ICC 的 TIFF 预览另走色彩引擎的快速路径，只用于预览与测量，导出仍是精确变换。一条 127 MP 的 Flextight 扫描预览从 2.5 s 到 0.6 s，121 MP 的 Adobe RGB 导出件从 49 s 到 0.9 s（12 核）。

**修复**

- **修复了灯板亮度不均时整卷检不到齿孔的问题**。

- **修复了小内存机器分条导入大幅扫描时爆白或整卷偏色的问题**。此前每一格的预览都要整张解码再裁，现在预览、分格、导出和局部放大都只解码自己那一格，结果与整张解码逐位相同；解码失败的帧会写进状态栏。

---

**Improved**

- **Much faster TIFF import.** Scanner TIFFs are decoded on all cores, which speeds up previews, split cells and exports alike; previews of ICC-tagged TIFFs also take the colour engine's fast path, used for previews and measurements only — exports still use the exact transform. A 127 MP Flextight strip previews in 0.6 s instead of 2.5 s, and a 121 MP Adobe RGB export in 0.9 s instead of 49 s (12 cores).

**Fixed**

- **Fixed sprocket detection failing on a whole roll when the light board is unevenly bright.** 

- **Fixed blown-white or off-colour results when splitting large scans on a small-memory machine.** Every split cell's preview used to decode the whole file before cropping. Previews, split cells, exports and the sharp zoom now decode only their own cell, bit-identical to the whole-frame decode, and frames that fail to decode are reported in the status line.

## v1.7.0（2026-09-13）

> 本版属于测试性质：HDR 和色彩管理都是大改，macOS 的 HDR / EDR 预览更是第一次上真机，可能不稳定或有显示错误；遇到问题可以先关掉 HDR 开关继续用，欢迎回报。
>
> 感谢 **@Ranalp**贡献 PR #4：本版的色彩管理重做基础。

**新增**

- **支持 HDR**。底栏新增 SDR/HDR 开关与「HDR 上限」滑块（按档数，与 Lightroom 同刻度）。开启后负片被印相曲线压掉的高光得以保留，预览在 HDR 显示器上按实际余量软校样，直方图扩展出 HDR 区；JPEG 导出为 gain-map JPEG（不支持的设备照常看到 SDR），TIFF 导出为 float32；印样可单独选择是否 HDR；HDR 下也能用印片 LUT。目前 Windows 与 macOS 可以 HDR 预览，Linux 暂按 SDR 显示。

- **macOS 预览支持广色域与 EDR**（测试阶段，见上），并补上 Intel Mac 安装包。

- **随程序附带六张 DaVinci Resolve Film Looks LUT**。外部 .cube 文件也能直接使用，可在界面里声明它的输出色彩空间。

**改进**

- **重做了色彩管理**。整条色彩链统一由自带的 LittleCMS 驱动；修复了 Windows 宽色域显示器上预览偏色的问题；TIFF 输入色彩空间改为从文件自动检测，导入时不再强制选择；帮助菜单新增色彩诊断。旧工程打开时会提示迁移到新色彩管线（可关闭，也可以一直留在旧管线）；**用新管线保存的工程，v1.6.3 及更早版本无法打开**。

- **RAW 导入快得多**。预览解码提速，自动后端改为优先使用 LibRaw，装了 DNG Converter 的机器也不再每帧都转一遍。

- **优化了薄片基胶卷的齿孔判定**，以及**整卷自动标定的亮端选帧**：橙罩胶卷不再整卷偏红，微调裁切也不再让选帧翻到另一张。

**修复**

- **修复了命令行或双击打开文件时强弹导入对话框的问题**。

- **修复了若干界面问题**：裁切拖拽中途报错、短文案对话框撑出空白、提示卡挤占预览高度、缺少色彩引擎时无声崩溃。

---

> Treat this release as a beta: HDR and colour management are both large changes, and the macOS HDR / EDR preview is running on real hardware for the first time, so it may be unstable or render incorrectly. If it misbehaves, switch HDR off and carry on — and please report what you saw.
>
> Thanks to **@Ranalp**  for PR #4, the foundation of this release's colour management rebuild.

**Added**

- **HDR support.** The bottom bar gains an SDR/HDR switch and an "HDR limit" slider (in stops, same scale as Lightroom). Turned on, the highlights the print curve used to crush are kept; the preview soft-proofs to whatever headroom your display actually has, and the histogram grows an HDR zone. JPEG exports become gain-map JPEGs (devices without HDR simply see the SDR picture), TIFF exports become float32, contact sheets get their own HDR checkbox, and print LUTs still work under HDR. HDR preview is available on Windows and macOS for now; Linux shows SDR.

- **Wide-gamut and EDR preview on macOS** (beta, see above), plus an Intel Mac build.

- **Six DaVinci Resolve Film Looks LUTs ship with the app.** External .cube files load directly, and you can declare their output colour space in the UI.

**Improved**

- **Colour management rebuilt.** The whole colour chain now runs on a bundled LittleCMS; the colour cast in previews on wide-gamut Windows displays is fixed; a TIFF's input colour space is detected from the file, so the import dialog no longer forces a choice; a colour diagnostics entry is added to the Help menu. Existing projects are offered a migration to the new pipeline (dismissable, and staying on the old pipeline is fine); **projects saved on the new pipeline cannot be opened by v1.6.3 or earlier**.

- **Much faster RAW import.** Preview decoding is quicker and the automatic backend now prefers LibRaw, so machines with DNG Converter installed no longer convert every frame.

- **Better sprocket detection on thin-base film**, and **better bright-end frame selection in roll-wide calibration**: orange-mask films no longer come out red across the roll, and a small crop change no longer flips the choice to another frame.

**Fixed**

- **Fixed the import dialog being forced open when a file is opened from the command line or by double-click.**

- **Fixed several UI issues**: an error mid crop-drag, short dialogs padded with blank space, notice cards squeezing the preview, and a silent crash when the colour engine is missing.

---

## v1.6.3（2026-08-30）

**新增**

- **印样可以选版面比例了**。印样窗口新增「版面比例」：自动（1:1 ~ 4:3）、1:1、4:3、3:2，各自还能选**横或竖**。

**改进**

- **优化了整卷自动标定的色彩**。整卷不再被单张偏色画面带偏。

- **优化了整卷自动标定的亮度**。整卷不再被单张最厚的画面压暗、发闷。

- **优化了齿孔判定**。片基较透的胶卷（黑白片等）不再漏检齿孔。

- **优化了白端判定**。灯板边缘、大片同色区域（未剪净的片框、纯黑天空）不再抢占白端，同时不再多切画面。

**修复**

- **修复了裁切工具开着时裁切会被清掉的问题**。

- **修复了竖构图印样超出尺寸上限的问题**。

- **修复了参数数字框被删空后就一直空着的问题**。已存盘的参数未受影响，旧工程无需处理。

---

**Added**

- **The contact sheet's page proportion is now a choice.** Contact sheet window → Page proportion: auto (1:1 – 4:3), 1:1, 4:3, 3:2, each of them wide or tall.

**Improved**

- **Better colour from the roll-wide auto calibration.** One off-colour frame no longer pulls the whole roll with it.

- **Better brightness from the roll-wide auto calibration.** The single densest frame no longer leaves the whole roll flat and dark.

- **Better sprocket detection.** Films with a clear base (black-and-white among them) no longer go undetected.

- **Better white-point detection.** The edge of the light board and large flat areas — an uncropped film edge, a solid black sky — no longer capture the white end, and it no longer cuts away more of the picture than it needs to.

**Fixed**

- **Fixed the crop being erased while the crop tool is open.**

- **Fixed portrait contact sheets overrunning the size cap.**

- **Fixed a parameter spin box staying empty once its number is deleted.** Saved parameters were never affected, so existing projects need nothing.

---

## v1.6.2（2026-08-23）

**改进**

- **出图更快了，占用内存也更少**。整条渲染管线的并行方式重写
- **优化了智能白平衡的行为**。调整色彩平衡，画面亮度保持在标定值上不动。

**修复**

- **修复了查看负片时画面跳动的问题**。

- **修复了 raw 文件点开负片视图严重偏亮的问题**。

- **修复了负片视图白平衡带偏亮度的问题**。

- **修复了工程文件带输入色彩空间时、反复渲染同一帧画面会逐渐偏移的问题**。

**内部**

- **清理了不再被调用的代码**。

---

**Improved**

- **Faster renders, and less memory to make them.** The whole pipeline's parallelism was rewritten

- **Smart white balance behaves better.** It now does one thing only: adjust the colour balance, leaving the brightness where calibration put it.

**Fixed**

- **Fixed the picture jumping when you view the negative.**

- **Fixed raw files rendering far too bright in the negative view.** 

- **Fixed the negative view's white balance shifting the brightness.** 
- **Fixed the picture drifting over repeated renders of one frame** when the project declares an input colour space.

**Internal**

- **Removed code that nothing called.**

---

## v1.6.1（2026-08-23）

**改进**

- **优化了【标准显示渲染】的暗部**。现在黑更沉、阴影层次更分明。中间调与高光不变，画面更加通透。

**修复**

- **修复了 8 位扫描件颜色不对的问题**。不带 ICC 的 8 位 TIFF 此前被当成线性光读入，橙色片基被压平，自动标定据此反相就会溢出偏色，预览负片也和看图软件对不上。现在按通行约定当作 sRGB 解码。16 位文件不受影响。

- **修复了暗部被压死的扫描件亮端标定过高的问题**。某个通道被扫描器压到接近纯黑时，最低几档的数值几乎全是量化噪声，却总是算出最高的密度，把亮端整体抬高、画面偏色。现在这些数值不再参与亮端测量。

  这只能防止噪声被当成测量值，找不回文件里已经没有的信息——暗部严重压死的片子仍建议以 16 位重扫。

- **修复了智能白平衡改变画面亮度的问题**。它现在只调整色彩平衡，亮端沿用标定值。若某个通道因此会被截断，程序会优先保证不截断，并在状态栏说明亮度偏离了多少档。

---

**Improved**

- **Better shadows in the standard display rendering.** Blacks are deeper and shadow detail separates more clearly. Mid-tones and highlights are unchanged, and the picture reads cleaner for it.

**Fixed**

- **8-bit scans no longer come out with the wrong colour.** An 8-bit TIFF without an ICC profile was read as linear light, which flattened the orange film base — auto calibration then inverted against it and spilled colour, and the negative preview disagreed with what image viewers showed. Such files are now decoded as sRGB, per the usual convention. 16-bit files are unaffected.

- **Fixed the highlight end reading too high on scans with crushed shadows.** Where a scanner has pushed a channel to near-black, its lowest few levels are mostly quantisation noise, yet they always report the highest density — lifting the highlight end and casting the picture. Those values no longer take part in the measurement.

  This only stops noise being read as a measurement; it cannot recover what the file no longer holds, so a badly crushed scan is still worth re-scanning at 16-bit.

- **Smart white balance no longer changes brightness.** It now adjusts colour balance only and keeps the calibrated highlight end. Where that would clip a channel, not clipping wins, and the status line says how far the brightness had to move.

---

## v1.6.0（2026-08-22）

优化了色彩管线，在此之上新增了印片模拟与扫描件分格，并修复了一批相关问题。

**新增**

- **新增【胶片风格】**。可以在【输出空间】旁边选一张印片，或导入自定义 film print LUT。内置 Rec709 Kodak 2383 D65 与 Rec709 Fujifilm 3513DI D65，装好即用。

- **新增 LUT 文件夹**。把 `.cube` 复制进去，重启后自动出现在【胶片风格】里，不用一个个「选择文件…」。菜单【帮助 → 打开 LUT 文件夹】会创建并打开它。

- **扫描件分格现在可以识别双列**。平板扫描仪的片夹一次能放好几条片——6×12 的一版就是两列各六格——现在每一条都会被识别并各自独立分格。

- **新增哈苏 Flextight 扫描仪 `.fff` 支持**。Flextight 导出的 `.fff` 现在可以直接导入。这类文件虽然用的是相机 RAW 的扩展名，实际是扫描仪出的 RGB 图像，程序会按文件内容自动判断该走哪条路——同名的哈苏数码后背 RAW 不受影响，照旧交给 RAW 解码器。扫描仪出的 `.fff` 也和扫描 TIFF 一样会进入分格流程，一次扫一整条片可以直接拆成单格。

  程序会读取扫描时写在文件里的 gamma 设置来还原线性光。FlexColor 声称给 `.fff` 嵌了 ICC 但实际并没有，此前这类文件会被当成已经是线性的，导致密度整体偏低约一半。


**修复**

- **修复了宽色域输出空间预览颜色不对的问题**。

  注意：预览窗口本身仍受限于 sRGB（Avalonia 框架限制，见 AvaloniaUI/Avalonia#8450），超出 sRGB 的颜色在宽色域屏幕上仍然看不到，需要以导出文件为准。

- **修复了某些源文件通道值为 0 时颜色不对的问题**。齿孔黑边、扫描件黑边、部分相机 RAW 的填充边此前会出现本不该有的偏色，现在正确地渲染为白。

- **修复了【自动白点】与【自动（整卷）】在同一张片子上给出不同亮端的问题**。

- **修复了智能白平衡把画面拉过曝的问题**。

- **修复了同步裁切让预裁切出来的各副本变成同一张照片的问题**。

- **修复了重开工程后分格卷第一帧预裁切失效的问题**。

- **理论上修复了 macOS 上使用裁切工具会闪退的问题**。

- **修复了打开哈苏 `.fff` 时刷屏的无害警告**。这类文件带有哈苏的私有标记，此前每打开一次都会往控制台打一串看着像出错的提示，实际文件读取完全正常。真正的读取错误仍会照常报出。

**改进**

- **优化了整卷标定的稳定性**。

- **自动色阶不再由任何自动流程调用**。

- **查看负片时使用相机的机内白平衡以获得更好的观感**


---

The colour pipeline has been reworked; on top of that, print-film emulation and scan splitting are
new, along with a batch of related fixes.

**Added**

- **New: film look.** Pick a print stock beside "output space", or import your own film print LUT. Rec709 Kodak 2383 D65 and Rec709 Fujifilm 3513DI D65 are built in and ready to use.

- **New: a LUT folder.** Copy `.cube` files into it and they appear under film look on the next start, instead of being picked one at a time. Help → "Open LUT folder" creates and opens it.

- **Scan splitting now recognises two-column scans.** A flatbed holder takes several strips at once — a 6×12 sheet is two columns of six — and every strip is now detected and split on its own.

- **New: Hasselblad Flextight `.fff` scanner support.** A `.fff` exported by a Flextight can now be imported directly. These files borrow a camera-RAW extension but hold a scanner's RGB image, so the format is decided by the file's content — Hasselblad digital-back RAW of the same name is unaffected and still goes to the RAW decoder. A scanner `.fff` also goes through frame splitting like a scan TIFF, so a whole strip in one file can be cut into single frames.

  The gamma the scanner recorded in the file is read back to recover linear light. FlexColor claims to embed an ICC profile in a `.fff` and does not actually write one, so these files were previously taken to be linear already, which put the whole density scale low by about half.

**Fixed**

- **Fixed wrong colour where a source file has a channel at zero.** Sprocket edges, scan borders and the padding some camera RAWs carry showed a colour cast they should not have; these now render as white.

- **Fixed "Auto white point" and "Auto (whole roll)" giving different highlight ends on the same frame.**

- **Fixed smart white balance pushing the picture into overexposure.**

- **Fixed sync crop turning every pre-split copy into the same photograph.**

- **Fixed the first frame of a split roll losing its pre-crop after reopening the project.**

- **Should fix the crop tool crashing on macOS.**

- **Fixed a wall of harmless warnings when opening a Hasselblad `.fff`.** These files carry Hasselblad's private tags, and every open used to print a run of error-looking messages to the console even though the file read correctly. Real read errors are still reported.

**Improved**

- **More stable roll calibration.**

- **Auto levels is no longer invoked by any automatic flow.**

- **The negative is now viewed with the camera's own white balance, which reads more naturally.**

---

## v1.5.2（2026-08-19）

**修复**

- **macOS 上导出的印样颜色反相**，蓝色变成橙色。软件内的预览一直是正确的，只有导出的
  文件受影响。
- **分割帧裁切后翻转，裁切框会漂移**，胶条首尾帧上甚至会跑出画面。普通帧不受影响。

**改进**

- **切换裁切比例时保留当前构图**。以现有裁切框为基准生长，保持中心，横竖方向跟随现有框
  ——竖构图切到 3:2 会得到 2:3。此前每次切换预设都会丢弃已摆好的框。
- **曲线端点可以拖动**，用来在曲线上设黑白场。端点显示为方形，可沿所在边滑动，也可离开
  边形成褪色黑，右键复位。端点与【黑场】【白场】滑块相互独立，各调各的。同时调整黑白
  两端仍是严格直线。

  旧工程读入后渲染结果不变。

---

**Fixed**

- **On macOS the exported contact sheet had red and blue swapped** — blue skies came out
  orange. The in-app preview was always correct; only the saved file was affected.
- **Flipping a split frame after cropping made the crop rect drift**, badly enough on the
  first and last frame of a strip that it left the picture. Ordinary frames are unaffected.

**Improved**

- **Switching crop ratios keeps your composition.** The new rect grows from the existing one
  around the same centre and follows its orientation — a portrait crop switched to 3:2 gives
  you 2:3. Previously each preset threw away the rect you had placed.
- **Curve endpoints can be dragged**, so black and white points can be set on the curve
  itself. They show as squares, slide along their edge, can leave it for a faded black, and
  right-click resets them. They are independent of the Black point / White point sliders.
  Adjusting both ends still gives a strictly straight line.

  Existing projects render exactly as before.

---

## v1.5.1（2026-08-15）

**新增**

- **过曝/欠曝指示器**。直方图下方的按钮或快捷键 J 开启，过曝区域标红、欠曝区域标蓝。
  纯预览诊断，不影响导出。

**修复**

- **整卷自动后再点「自动（单张）」或「自动黑点」，结果会覆盖到其他帧**。现在只改当前帧。

---

**Added**

- **Over/under-exposure indicator.** Toggle with the button below the histogram or the J key
  — over-exposed areas are overlaid in red, under-exposed in blue. View-only; exports are
  unaffected.

**Fixed**

- **After "Auto (whole roll)", clicking "Auto (this frame)" or "Auto black point" overwrote
  other frames.** Only the current frame is changed now.

---

## v1.5.0（2026-08-15）

整卷校准面板重构：反相只由密度端点驱动，冗余控件全部移除。导入流程简化，自动标定更可靠，
macOS 平台适配补齐。

**变更**

- **反相参数精简为六个自由度**，色偏改为直接展开三个通道的绝对密度。
- **两端统一显示为绝对密度**，各带手动 + 自动按钮。
- **采样按钮合并**：「框选亮部」「框选 D_max」合为【高光采样】，「框选片基」「框选暗部」
  合为【片基采样】。两端标定不再有先后顺序要求。
- **导入后不再弹「齿孔遮罩确认」窗**，阈值自动测出并应用。

**新增**

- **「自动（整卷）」「自动（单张）」两个按钮**：前者汇总全卷参数，后者只算当前帧。
- **macOS 顶端原生菜单栏**。File / Edit / View / Help 及应用菜单，⌘Q、⌘W 由系统提供。
  其余平台不变。

**改进**

- **自动识别并排除非胶片区域**。
- **自动识别并采样片基**，测不到时提示手动标定。

**修复**

- D-max 被挡光板和片边带偏。
- 多条同时分割时，第一张的预裁切被抹掉。
- 部分相机 RAW 无法顺利导入。
- macOS 上 ⌘ 快捷键全部失效。
- macOS 文件选择框选不进大写扩展名的 RAW（.CR2、.NEF、.3FR 等）。
- macOS 上导入大 RAW 容易卡死。

---

The roll-calibration panel is rebuilt: the inversion is driven by density endpoints alone and
redundant controls are gone. Import is simpler, automatic calibration is more reliable, and
macOS platform support is filled in.

**Changed**

- **Inversion parameters reduced to six degrees of freedom** — colour cast is now adjusted by
  expanding three channels of absolute density directly.
- **Both ends display absolute densities**, each with manual and automatic buttons.
- **Sampling buttons merged**: "Select highlight" and "Select D_max" become **Sample the
  highlight**; "Select film base" and "Select shadow" become **Sample the film base**.
  Calibration order no longer matters.
- **No more sprocket-mask dialog after import** — the threshold is measured and applied
  automatically.

**Added**

- **"Auto (whole roll)" and "Auto (this frame)" buttons** — the first pools roll-wide
  parameters, the second solves the current frame alone.
- **macOS native menu bar.** File / Edit / View / Help plus the application menu; ⌘Q and ⌘W
  come from the system. Other platforms are unchanged.

**Improved**

- **Non-film areas are detected and excluded automatically.**
- **The film base is detected and sampled automatically**, with a prompt to calibrate by hand
  when it cannot be found.

**Fixed**

- D-max was biased by the light blocker or film edge.
- Splitting multiple strips at once erased the first frame's pre-crop.
- Some camera RAW formats could not be imported.
- macOS: ⌘ shortcuts did not work.
- macOS: the file picker rejected uppercase RAW extensions (.CR2, .NEF, .3FR, etc.).
- macOS: importing large RAWs could freeze the app.

---

## v1.3.0（2026-08-13）

反相改用逐通道密度端点：黑白两端量出来，中间是算出来的。胶片条的帧顺序现在可以自己排。
程序内的文档按 Markdown 渲染，公式真正排版。

**变更**

- **反相由密度端点决定**。片基是黑端，D-max 是白端，三个通道各自归一化。面板上「反差
  （相纸号数）」换成只读的「密度端点」；整卷自动标定会一并量出端点，正常流程下无需额外
  操作。标定没有先暗后亮的顺序要求。

  已有工程渲染结果不变；重跑整卷自动标定或采样一次 D-max 即可切换到新模型。

- **「快捷键与上手…」改为「快捷键…」**，只留快捷键表和三条操作提示，流程说明统一在
  「操作指引」里。

**新增**

- **拖动缩略图调整帧顺序**。高亮横线指示落点，拖到顶端或底端会自动滚动，虚拟副本跟着母帧
  一起移动。顺序随工程保存，也决定印样的排列，右键「按文件名排序」可恢复。
- **文档查看器渲染 Markdown，公式按 LaTeX 排版**。左侧目录由文档标题自动生成。

**改进**

- **「操作指引」按现行界面重写**，顺序照实际操作走：输入路径 → 翻拍要求 → 导入 → 整卷
  校准 → 几何 → 帧编辑 → 整卷操作 → 导出 → Path A → 快捷键。
- **「技术原理」按现行实现重写**，并新增「已知限制：输入原色未声明」一节。

**修复**

- **导入后缩略图不按文件名排序**。现在统一按文件名排，数字段按数值比较；向已有的卷追加
  图像时只排新增的这批，不动已有顺序。
- **片基采样误报「采样区偏暗」**。橙色片基的蓝通道天然偏低，正常框选也会触发提示。现在按
  总透光量判断，误采到画面或深阴影仍会提示。
- **自动 D-max 检测被片边干扰**导致偏色。齿孔与片边不再计入。

---

The inversion model changed: one gamma shared across three channels gives way to per-channel
density endpoints, and the "contrast" knob goes with it — the two ends are measured and the
middle follows. Frame order in the film strip is now yours to set, and the in-app documents
are rendered rather than shown as source.

**Changed**

- **The inversion is decided by density endpoints.** The film base is the black end, D-max the
  white end, each channel normalised on its own. On screen, "Contrast (paper grade)" gives way
  to a read-only "Density endpoints"; the roll-wide auto calibration measures them along the
  way, so the ordinary route needs no extra step, and calibration no longer has to go dark
  before light.

  Existing projects render as they did. Re-run the roll-wide auto calibration, or sample D-max
  once, to move them onto the new model.

- **"Keys and getting started…" is now "Keyboard shortcuts…"** — the key table plus three
  notes, with the workflow documented in the user guide alone.

**Added**

- **Drag a thumbnail to reorder frames.** A highlighted line shows where it would land,
  dragging to an edge scrolls the strip, and a virtual copy travels with its parent frame. The
  order is saved with the project and sets the contact sheet's layout; right-click → "Sort by
  file name" puts it back.
- **The document viewer renders Markdown, and formulas are typeset as LaTeX.** The table of
  contents on the left is built from the document's own headings.

**Improved**

- **The user guide was rewritten around the current interface**, following the order you work
  in: input paths → copy-stand requirements → import → roll calibration → geometry → frame
  edit → roll-wide operations → export → Path A → keys.
- **"How it works" was rewritten against the current implementation**, with a new "Known
  limitation: input primaries are not declared" section.

**Fixed**

- **Thumbnails were not sorted by file name after an import.** Everything is now sorted by file
  name with digit runs compared as numbers; adding to an existing roll sorts only the new batch
  and appends it.
- **Film-base sampling wrongly reported "the sampled region looks dark".** The orange base has
  a naturally low blue channel, so a perfectly good selection could set the warning off. It now
  judges by total transmission, and still warns if you land on the picture or a deep shadow.
- **Automatic D-max detection was thrown off by the film edge** and left a cast. Sprockets and
  film edge are now excluded.

---

## v1.2.2（2026-08-11）

裁切与片基采样修好了，转过向的照片也不再出错。另有一处 TIFF 色彩管理的修正。

**修复**

- **带 ICC 配置文件的 TIFF，饱和度被放大**，中性灰还会偏色。RAW 与不带配置文件的 TIFF
  不受影响。

  **注意**：已按旧行为调过的 TIFF 卷，画面会变，片基（t_base）需要重新取样。
- **裁切后比例和位置都不对**。macOS 上尤其明显，转过向的照片上必然出错。

  **注意**：在转过向的帧上存过裁切的工程需要重裁；未转向时存的不受影响。
- **转过向的照片，片基采样取错位置**。现在负片视图跟随转向与翻转，框选、D-max 和偏移采样
  都取到框住的地方。
- **负片视图下放大，看到的是去色罩后的正片**。按住对比看原片时同理。
- 裁切或清除裁切后回到「适应窗口」，画面不再放大着偏在一边。

**改进**

- **拖角改变裁切框大小时，预设比例可在横竖之间切换**（参考 Lightroom）。选了 3:2 想要
  2:3，往竖长方向拖过一定幅度即可翻转，往回拖再翻回来。只有拖角才触发。

---

**Fixed**

- **Profiled TIFFs came out oversaturated**, with a cast on neutrals. RAW and TIFFs without a
  profile are unaffected.

  **Note**: rolls of TIFFs already adjusted against the old behaviour will shift, and their
  film base (t_base) needs re-sampling.
- **A crop applied with the wrong ratio and position.** Most visible on macOS, and always wrong
  on a rotated photo.

  **Note**: projects with a crop saved on a rotated frame need re-cropping. Crops saved with no
  rotation are unaffected.
- **Film-base sampling picked the wrong region on a rotated photo.** The negative view now
  follows the turns and flips, and the selection, D-max and offset samplers all sample where
  you drew.
- **Zooming in on the negative view showed the de-masked positive.** Same for hold-to-compare.
- Applying or clearing a crop now returns to fit, instead of leaving the picture magnified and
  off to one side.

**Improved**

- **Dragging a corner handle can flip a preset ratio between landscape and portrait** (as
  Lightroom does). To get 2:3 out of a 3:2 preset, drag far enough toward portrait; drag back
  and it returns. Only a corner triggers it.

---

## v1.2.1（2026-08-11）

**新增**

- **导入后自动整卷分析去色罩**：勾选后自动完成片基、白平衡、密度与色阶的标定，无需框选任何
  区域。整卷汇总成一组参数应用到所有帧，因此同一卷观感一致，不会把夕阳或钨丝灯的氛围当成
  偏色修掉。

  当前帧先出结果，整卷分析在后台继续，视帧数和机器约每帧数秒；完成前缩略图与参数仍会变动。

  开关在导入弹窗里（偏好设置 → 导入 设的是它的默认值）。不勾选则完全不做自动测量，整卷标定
  交给手动。

**修复**

- macOS：裁切后画面显示不正确。

---

**Added**

- **Roll-wide mask removal on import** — tick it and the film base, white balance, density and
  levels are calibrated for you, with no region selection anywhere. One parameter set is pooled
  from the whole roll and applied to every frame, so a roll stays visually consistent and a
  sunset or tungsten interior is not corrected away as if it were a cast.

  The current frame is solved first and the roll-wide pass continues in the background —
  roughly a few seconds per frame — with thumbnails and parameters changing until it finishes.

  The switch is in the import dialog (Preferences → Import sets its default). Left unticked,
  nothing is measured and the whole calibration is yours to do by hand.

**Fixed**

- macOS: the crop was not displayed correctly after applying it.

---

## v1.2.0（2026-08-11）

色彩管理重做，`chroma_grade = 3.05` 标量随之取消。

> **既有工程的画面会与本版不同，建议重新处理。** 滑块数值本身保留，但含义变了——现在是
> 「在当前输出空间里调这么多」。1.1.2 及更早版本调好的卷，反差与饱和度都会有可见变化。

**修复**

- **取消 `chroma_grade`（默认 3.05）**：管线补上色彩空间声明后，颜色由真实的色域变换给出，
  这个参数整体移除（不是改默认值）。
- **工作空间加宽到 ACEScg**：反相与三通道对齐颜色能完整穿过对数域。

**变更**

- **输出空间移到主窗口**（sRGB / Display P3 / Adobe RGB），不再在导出弹窗里选。它改变渲染
  结果，因此是胶卷参数，会保存进工程。
- **输出意图移到导出弹窗**，改为「导出为场景线性 ACEScg」勾选框。它只影响某一次导出，不改
  变预览。

---

Colour management rebuilt, and the `chroma_grade = 3.05` scalar retired with it.

> **Existing projects will render differently and are worth reprocessing.** Slider values are
> preserved, but their meaning has changed — they now mean "this much adjustment in the current
> output space". Rolls graded on 1.1.2 or earlier will show visible differences in contrast and
> saturation.

**Fixed**

- **`chroma_grade` (default 3.05) retired** — now that the pipeline declares colour spaces,
  colour comes from real gamut conversion and the parameter is removed outright, not merely
  defaulted away.
- **Working space widened to ACEScg** — the inversion and three-channel alignment can pass
  through the log domain with colour intact.

**Changed**

- **Output space moved to the main window** (sRGB / Display P3 / Adobe RGB), out of the export
  dialog. It changes the render, so it is a roll parameter saved with the project.
- **Output intent moved to the export dialog** as an "export scene-linear ACEScg" checkbox. It
  describes one export, not how a roll is worked on, so it does not alter the preview.

---

## v1.1.2（2026-08-10）

扫描件色彩修复。1.0 至 1.1.1 期间导入的扫描件颜色不正确，建议重新导入。

**修复**

- **扫描件 ICC 色彩管理**：载入扫描件时按其嵌入的 ICC Profile 处理色彩——先用 Profile 自带
  的三条 TRC 曲线逐通道线性化，再映射到 sRGB 线性光。无 ICC 或只有 LUT 的 Profile 相应跳过。
  这套处理在 1.0 重写时缺失。
- **扫描件色度补偿回到 1.0**：扫描件不再套用为相机 sensor 串扰标定的 `chroma_grade = 3.05`
  （RAW 仍为 3.05）。1.0 至 1.1.1 期间导入的扫描件色彩偏浓。
- **导出的 ICC Profile 曲线方向反了**：像素数据本身没错，但色彩管理软件读到的曲线是反的，会
  把画面判读得过亮。AdobeRGB 一档不受影响。

---

A scan-colour fix. Scans imported between 1.0 and 1.1.1 came out with the wrong colour and are
worth re-importing.

**Fixed**

- **ICC colour management for scans** — loading a scan again honours its embedded ICC profile:
  the profile's own three TRC curves linearise each channel, then the matrix maps the result
  into linear sRGB. Files without an ICC, and LUT-only profiles, skip the corresponding step.
  This handling was lost in the 1.0 rewrite.
- **Chroma compensation back to 1.0 for scans** — scans no longer take `chroma_grade = 3.05`,
  which is calibrated for camera sensor crosstalk (RAW still uses 3.05). Scans imported between
  1.0 and 1.1.1 came out oversaturated.
- **Exported ICC profiles had their curve the wrong way round.** The pixel data was always
  correct, but colour-managed software read the inverted curve and showed the image far too
  light. The AdobeRGB profile was unaffected.

---

## v1.1.1（2026-08-09）

**新增**

- **扫描件自动分割**：一张扫描件装着一整条底片时，导入即自动切成单帧。弹窗里可双击增删分隔
  线、拖动外框四条边，也可调裁切余量（0~50%，默认 15%）——留出的余量供之后在裁切工具里把画面
  往外拉回。检测失败时给等分猜测。扫描件与 RAW 不能混选导入。
- **工具提示框可关闭**：裁切/取样提示会挡住高幅裁切框的手柄，现在可以关掉（回车应用、Esc
  取消依然可用），重新进入工具时提示回来。

**修复**

- 齿孔遮罩在旋转或裁切过的帧上不再错位。

**性能**

- LCC 平场载入快约 275×（60 MP 实测 ~126 s → 456 ms）。

---

**Added**

- **Automatic scan splitting** — when one scan holds a whole strip of film, it is split into
  individual frames on import. In the dialog you can double-click to add or remove dividers,
  drag any of the four outer edges, and set the crop margin (0–50%, default 15%) — that margin
  is what lets you pull the picture back out later in the crop tool. Falls back to an even guess
  if detection fails. Scans and RAW files cannot be imported in the same selection.
- **Dismissible tool hint** — the crop/sampling hint covered the handles of tall crop boxes; it
  can now be closed (Enter to apply and Esc to cancel still work), and returns when you re-enter
  the tool.

**Fixed**

- Sprocket mask alignment on rotated or cropped frames.

**Performance**

- LCC flat-field loading ~275× faster (~126 s → 456 ms at 60 MP).

---

## v1.1.0（2026-08-06）

首个开源版本，基于 Revelare 1.0.0 重命名并开放全部功能。C# / .NET 8 + Avalonia，
Windows / Linux / macOS。

**新增**

- **界面中英双语**：默认跟随系统语言，偏好设置可锁定中文 / English，切换即时生效。
- **图库分类筛选**：侧栏按画幅 / 胶卷 / 相机 / 冲洗店 / 年份分面筛选，搜索覆盖所有字段；
  导入弹窗收集卷信息。
- **导出选项弹窗**：文件选取前先选格式 / 压缩 / 色彩空间 / 冲突策略；JPEG 支持嵌入 ICC
  profile。
- **DNG 缓存跨会话持久化**：重载历史卷不再重跑 Adobe DNG Converter 转换；偏好设置可开关，
  支持目录 / 上限自定义。
- **更新检测双镜像。**
- **授权 / 激活系统全部移除。**

**修复**

- 整卷片基估计改为同源采样并跳过削顶平台，避免把虚假色偏烧进密度反转的基准。
- 导出改为暂存后原子改名：写到一半崩溃或磁盘满不会损坏上一次成功的导出。
- 整卷导出不再静默覆盖磁盘上已存在的同名文件。
