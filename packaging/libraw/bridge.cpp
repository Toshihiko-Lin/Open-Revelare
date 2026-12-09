// Stable, application-owned C ABI. LibRaw structures never cross into managed code.
#define LIBRAW_LIBRARY_BUILD
#include <libraw/libraw.h>
#include <cstdint>
#include <cstring>
#include "parallel_raw.h"
#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif

API const char* or_raw_version() { return LibRaw::version(); }
API const char* or_raw_build_info() {
    return "LibRaw=0.22.3;"
#ifdef _MSC_VER
        "compiler=MSVC;"
#elif defined(__clang__)
        "compiler=Clang;"
#else
        "compiler=GCC;"
#endif
#ifdef _OPENMP
        "openmp=1;"
#else
        "openmp=0;"
#endif
#ifdef OR_RAW_IPO
        "ipo=1;"
#else
        "ipo=0;"
#endif
        "math=precise;cpu=portable;fuji-threads=bounded;ahd-threads=bounded";
}
API LibRaw* or_raw_create() { try { return new open_revelare::ParallelRaw; } catch (...) { return nullptr; } }
API void or_raw_close(LibRaw* r) { delete r; }
API int or_raw_open(LibRaw* r, void* data, size_t size) {
    return static_cast<open_revelare::ParallelRaw*>(r)->open_locked_buffer(data, size);
}
API int or_raw_open_file(LibRaw* r, const char* path) { return r->open_file(path); }
#ifdef _WIN32
API int or_raw_open_file_wide(LibRaw* r, const wchar_t* path) { return r->open_file(path); }
#endif
API int or_raw_unpack(LibRaw* r) { return r->unpack(); }
API int or_raw_set_max_memory_mb_v1(LibRaw* r, unsigned max_mb) {
    if (!r || max_mb < 256) return LIBRAW_UNSPECIFIED_ERROR;
    r->imgdata.rawparams.max_raw_memory_mb = max_mb;
    return LIBRAW_SUCCESS;
}
// Unprocessed, active-area Bayer samples after unpack only. No dcraw_process,
// black subtraction, WB, normalization, demosaic or orientation is performed.
// Pointer is borrowed until context disposal; managed code copies it immediately.
API const unsigned short* or_raw_mosaic_v1(LibRaw* r, int* info, double* exposure) {
    const auto& s = r->imgdata.sizes;
    if (!r->imgdata.rawdata.raw_image || r->imgdata.idata.filters < 1000
        || r->imgdata.idata.colors != 3 || r->is_fuji_rotated()
        || s.raw_pitch < unsigned(s.raw_width) * 2 || s.raw_pitch % 2
        || !s.width || !s.height || unsigned(s.left_margin) + s.width > s.raw_width
        || unsigned(s.top_margin) + s.height > s.raw_height) return nullptr;
    int counts[4] = {};
    for (int row = 0; row < 2; ++row)
        for (int col = 0; col < 2; ++col) {
            const int channel = r->COLOR(row, col);
            if (channel < 0 || channel > 3) return nullptr;
            info[8 + row * 2 + col] = channel;
            ++counts[channel];
        }
    if (counts[0] != 1 || counts[2] != 1 || counts[1] + counts[3] != 2) return nullptr;
    int red = -1, blue = -1;
    for (int i = 0; i < 4; ++i) {
        if (info[8+i] == 0) red = i;
        if (info[8+i] == 2) blue = i;
    }
    if ((red ^ blue) != 3) return nullptr;
    for (int row = 0; row < 8; ++row)
        for (int col = 0; col < 2; ++col)
            if (r->COLOR(row, col) != info[8 + (row % 2) * 2 + col]) return nullptr;
    info[0] = s.width; info[1] = s.height;
    info[2] = s.raw_width; info[3] = s.raw_height;
    info[4] = s.left_margin; info[5] = s.top_margin;
    info[6] = s.raw_pitch / 2; info[7] = s.flip;
    exposure[0] = r->imgdata.other.iso_speed;
    exposure[1] = r->imgdata.other.shutter;
    exposure[2] = r->imgdata.color.maximum;
    exposure[3] = r->imgdata.other.aperture;
    exposure[4] = r->imgdata.other.focal_len;
    return r->imgdata.rawdata.raw_image;
}
API const char* or_raw_body_serial_v1(LibRaw* r) { return r->imgdata.shootinginfo.BodySerial; }
API const char* or_raw_error(int code) { return libraw_strerror(code); }
API int or_raw_value(LibRaw* r, int key) {
    const auto& s = r->imgdata.sizes;
    switch (key) {
    case 0: return s.width;
    case 1: return s.height;
    case 2: return s.raw_width;
    case 3: return s.raw_height;
    case 4: return r->imgdata.color.maximum;
    default: return 0;
    }
}
API const char* or_raw_model(LibRaw* r, int model) {
    return model ? r->imgdata.idata.model : r->imgdata.idata.make;
}
API void or_raw_matrix(LibRaw* r, float* values) {
    std::memcpy(values, r->imgdata.color.rgb_cam, sizeof(float) * 12);
}
API void or_raw_wb(LibRaw* r, float* values) {
    std::memcpy(values, r->imgdata.color.cam_mul, sizeof(float) * 4);
}
// Versioned flat payload; no native structure layout crosses the ABI.
API int or_raw_levels_v1(LibRaw* r, double* values) {
    const auto& c = r->imgdata.color;
    values[0] = c.black;
    for (int i = 0; i < 4; ++i) values[1+i] = c.cblack[i];
    values[5] = c.maximum;
    values[6] = c.data_maximum;
    for (int i = 0; i < 4; ++i) values[7+i] = c.linear_max[i];
    if (c.cblack[4] > 4096 || c.cblack[5] > 4096) return 0;
    unsigned count = c.cblack[4] * c.cblack[5];
    if (count > 4096) return 0;
    unsigned low = 0, high = 0;
    if (count) {
        low = high = c.cblack[6];
        for (unsigned i = 1; i < count; ++i) {
            if (c.cblack[6+i] < low) low = c.cblack[6+i];
            if (c.cblack[6+i] > high) high = c.cblack[6+i];
        }
    }
    values[11] = low; values[12] = high;
    values[13] = r->imgdata.params.adjust_maximum_thr;
    values[14] = r->imgdata.params.highlight;
    values[15] = r->imgdata.process_warnings;
    return 1;
}
API void or_raw_crop(LibRaw* r, int* values) {
    const auto& c = r->imgdata.sizes.raw_inset_crops[0];
    values[0] = c.cleft; values[1] = c.ctop;
    values[2] = c.cwidth; values[3] = c.cheight;
}
API void or_raw_geometry_v1(LibRaw* r, int* info) {
    const auto& s = r->imgdata.sizes;
    info[0] = s.width; info[1] = s.height;
    info[2] = s.iwidth; info[3] = s.iheight;
    info[4] = s.flip; info[5] = static_cast<int>(r->imgdata.idata.filters);
    // raw2image_ex leaves cropbox unchanged. It adds the applied origin to these
    // margins, which can be compared with the unpacked margins after processing.
    info[6] = s.left_margin; info[7] = s.top_margin;
    info[8] = !r->is_fuji_rotated() && s.pixel_aspect >= 0.995 && s.pixel_aspect <= 1.005;
    info[9] = r->imgdata.idata.filters == LIBRAW_XTRANS ? LIBRAW_AHD_TILE : 1;
}
API int or_raw_process_v2(LibRaw* r, int fbdd, int half, const unsigned* crop, int white) {
    auto& p = r->imgdata.params;
    p.use_camera_wb = p.use_auto_wb = 0;
    for (int i = 0; i < 4; ++i) p.user_mul[i] = 1.f;
    p.output_color = 0;
    p.output_bps = 16;
    p.no_auto_bright = 1;
    p.highlight = 0; // retain the established clipping policy explicitly
    p.adjust_maximum_thr = 0.75f; // preserve LibRaw's established maximum adjustment
    p.bright = 1.f;
    p.user_qual = 3; // AHD
    p.gamm[0] = p.gamm[1] = 1.;
    for (int i = 2; i < 6; ++i) p.gamm[i] = 0.;
    p.fbdd_noiserd = fbdd;
    p.half_size = half;
    if (crop) for (int i = 0; i < 4; ++i) p.cropbox[i] = crop[i];
    auto* raw = static_cast<open_revelare::ParallelRaw*>(r);
    raw->use_preview_white_level(white);
    raw->configure_parallel_ahd(half != 0);
    open_revelare::ProcessingScope processing;
    return r->dcraw_process();
}
API int or_raw_process(LibRaw* r, int fbdd, int half, const unsigned* crop) {
    return or_raw_process_v2(r, fbdd, half, crop, 0);
}
API libraw_processed_image_t* or_raw_image(LibRaw* r, int* error) {
    // Match the dimensions dcraw_make_mem_image actually uses, including orientation
    // and any Fuji rotation or aspect correction that changes the output geometry.
    int width, height, colors, bits;
    r->get_mem_image_format(&width, &height, &colors, &bits);
    const uint64_t expected = uint64_t(width) * height * colors * (bits / 8);
    if (expected > UINT32_MAX || expected > SIZE_MAX - sizeof(libraw_processed_image_t)) {
        if (error) *error = LIBRAW_TOO_BIG;
        return nullptr;
    }
    if (error) *error = LIBRAW_SUCCESS;
    return r->dcraw_make_mem_image(error);
}
API void or_raw_image_free(libraw_processed_image_t* image) { LibRaw::dcraw_clear_mem(image); }
API const void* or_raw_image_data(libraw_processed_image_t* image, int* info) {
    info[0] = image->width; info[1] = image->height;
    info[2] = image->colors; info[3] = image->bits;
    info[4] = image->data_size; info[5] = image->type;
    return image->data;
}
API const void* or_raw_image_data_v2(libraw_processed_image_t* image, unsigned long long* info) {
    info[0] = image->width; info[1] = image->height;
    info[2] = image->colors; info[3] = image->bits;
    info[4] = image->data_size; info[5] = image->type;
    return image->data;
}
