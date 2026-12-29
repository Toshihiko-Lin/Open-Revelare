# Scanner DNG import

无论用哪款扫描仪，只要文件结构符合要求，VueScan、SilverFast 或其他软件导出的扫描 DNG 都可以直接导入。OpenRevelare 会选取完整图像，跳过缩略预览。目前用真实扫描件验证过 Epson GT-X980。其他来源已有生成样本的结构测试，仍需用实际扫描件验证。

## 文件要求

- 文件须包含完整的 RGB 或 LinearRaw 图像，可有 3 或 4 个通道。数据须未压缩，每通道为 16 位无符号整数，且按通道交错存储。
- 程序在根 IFD、直接 SubIFD 和主 IFD 链内查找完整图像，每次遍历最多检查 64 个目录。
- VueScan 和 SilverFast 的文件不限设备品牌。其他来源的 DNG 须包含完整 RGB 图像，且没有相机 ColorMatrix。相机 CFA DNG 和带相机 ColorMatrix 的通用线性 DNG 仍由 RAW 解码器处理。
- RGB 图像有嵌入的 ICC 时，按 TIFF 的色彩管理规则处理。LinearRaw 保留扫描仪原始的线性 RGB 值。扫描仪原色未经表征，软件也不会套用相机矩阵。
- 分块存储、平面通道、其他位深、非默认方向，以及带 DNG 校正标签（线性化、黑白电平、裁剪或操作码）的文件都会报错。程序也不会用缩略图代替完整图像。
- 如果 DNG 导不进来，请从扫描软件导出 48 位 RGB 原始 TIFF。用 VueScan 时，建议关掉 **Raw save film**，把负片留给 OpenRevelare 反转。扫进来的是一整条底片时，可以用多格分割拆成单帧。

## 红外除尘

在除尘工具栏点「红外除尘」，先检查蒙版，需要时补画或擦除，确认后再应用。蒙版会随工程保存，预览和导出时都会用到。软件通过红外透射的局部衰减识别小灰尘和划痕，大面积缺陷可能漏检。传统银盐黑白胶片不适用。

无论扫描仪是什么品牌，VueScan RGBI DNG 和带独立灰度红外页的多页 TIFF 都可以用。多页 TIFF 的第一页必须是 RGB，接下来的七页中至少要有一页完整的 16 位无符号单通道灰度图（黑色为零）。灰度页要么和 RGB 页一样大，要么能按整数倍缩放匹配。第四通道也可能存的是透明度，所以只有识别出 VueScan RGBI 布局时，才会把它当成红外。没有可用的红外数据时，按钮会置灰。红外数据只用来生成除尘蒙版。

## English

OpenRevelare imports scanner DNGs from VueScan, SilverFast and other sources based on the file structure, regardless of scanner brand. It looks for the full image in the direct SubIFDs or the main IFD chain and skips thumbnails. The image must be uncompressed RGB or LinearRaw, with unsigned 16-bit samples, three or four interleaved channels and default orientation. The app reports an error if the file uses tiled storage or DNG correction tags.

Generic DNGs with a camera ColorMatrix and camera CFA DNGs go through the RAW decoder. For RGB images with an embedded ICC profile, the same colour management rules apply as for TIFF. LinearRaw keeps the scanner’s original, uncharacterised linear RGB values. Scanner RGBI skips camera colour matrices. So far, the Epson GT-X980 is the only scanner checked with a real DNG sample.

Infrared dust removal works with recognised VueScan RGBI DNG layouts and multi-page TIFFs with a separate greyscale infrared page, regardless of scanner brand. The TIFF must start with an RGB page. One of the next seven pages must contain a full greyscale image (unsigned 16-bit, single channel, zero is black). That image must match the RGB dimensions exactly or at a compatible integer scale. A fourth channel can carry transparency, so the app only treats it as infrared in recognised VueScan RGBI layouts. It uses the infrared data to build the dust mask.

## Evidence and reproduction

- The [VueScan official output manual](https://www.hamrick.com/vuescan/html/vuesc33.htm) describes raw DNG output and gamma 1.0 for 16-bit raw samples.
- The [public Epson GT-X980 sample and author report](https://community.adobe.com/questions-675/white-balance-eyedropper-maps-neutral-gray-to-magenta-on-4-channel-rgbi-dng-files-vuescan-film-scans-1650378) includes `raw0010.dng`, a scan shared by a user who ran VueScan 9.8.16.

The downloaded sample has SHA-256
`dc4ffb09b0fe7115e545109e3e99a492ac57933cc150f93fba9a01f4fd3151d5`.
IFD0 holds a 206×211 RGB8 preview. The SubIFD at offset 8718344 holds the
1032×1056 RGBI16 image with PhotometricInterpretation=34892 and Compression=1.
An independent check with Python and tifffile reads pixel (516,528) as
RGBI=(31121,11803,3387,56256). The integration test checks the dimensions of
the selected image and the normalised RGB at that pixel.

We don’t redistribute the photo in this repository. To run the optional integration
check, download the attachment and set `OPENREVELARE_SCANNER_DNG_SAMPLE` to its absolute path,
then run `dotnet test src/OpenRevelare.Tests --filter FullyQualifiedName~ScannerDngTests`.
The tests that use generated fixtures run offline. They cover preview selection, RGB and RGBI,
import of managed linear images, ROI reads, unsupported layouts and routing of camera DNGs.
