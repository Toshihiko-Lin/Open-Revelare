#pragma once
#include <cstdint>
#include <cmath>
#include <cstring>
#include <stdexcept>
#include <string>
#include <array>
#include <algorithm>
#include <limits>

// Resource pressure is recoverable: only this operation should use the CPU.
struct resource_unavailable : std::runtime_error {
    using std::runtime_error::runtime_error;
};
using BufferPlan = std::array<size_t, 13>; // scratch[0..7], readback, film[0..1], paper, sRGB

inline size_t plan_bytes(const BufferPlan& plan, size_t max_buffer, size_t budget) {
    // Kernels address float elements with signed 32-bit indices on both APIs.
    max_buffer = std::min(max_buffer, size_t(std::numeric_limits<int32_t>::max()) * sizeof(float));
    size_t total = 0;
    for (size_t bytes : plan) {
        if (bytes > max_buffer || bytes > budget - total)
            throw resource_unavailable("GPU working set exceeds device memory budget");
        total += bytes;
    }
    return total;
}

inline BufferPlan resize_plan(int sw, int sh, int dw, int dh, int xc, int yc, bool readback) {
    return {size_t(sw)*sh*12, size_t(dw)*sh*12, size_t(dw)*dh*12,
        size_t(xc)*4, size_t(dw)*12, size_t(yc)*4, size_t(dh)*12, 0,
        readback ? size_t(dw)*dh*12 : 0};
}

inline BufferPlan sharpen_plan(int w, int h, int count, bool readback) {
    return {size_t(w)*h*12, size_t(w)*h*4, size_t(w)*h*12,
        size_t(count)*4, 4, 0, 0, 0, readback ? size_t(w)*h*12 : 0};
}

inline BufferPlan delivery_plan(int sw, int sh, int dw, int dh, int xc, int yc, int count, bool readback) {
    auto plan = resize_plan(sw,sh,dw,dh,xc,yc,readback);
    plan[0] = std::max(plan[0],size_t(dw)*dh*12); // reuse uploaded source for final output
    plan[4] = std::max(plan[4],size_t(dw)*dh*4);  // metadata then blur intermediate
    plan[7] = size_t(count)*4;
    return plan;
}

#ifdef _WIN32
#define OR_GPU extern "C" __declspec(dllexport)
#else
#define OR_GPU extern "C" __attribute__((visibility("default")))
#endif

// Flat, blittable weights buffer. Gamma < 0 means sampled sRGB, zero means linear.
struct FilmParams {
    float matrix[9], luma[3];                    // 0..11
    float gamma, extended, convert, headroom;     // 12..15
    float gain[3], density_scale, black, span;    // 16..21
    float toe, toe_gamma, knee;                   // 22..24
    float offset[3], scale[3], offset_lo[3], scale_lo[3]; // 25..36
};
static_assert(sizeof(FilmParams) == 37 * sizeof(float));

struct FilmParamsV2 {
    FilmParams base;
    float appearance_mode, black_floor, pivot, delta, pre_paper_contrast; // 37..41
};
static_assert(sizeof(FilmParamsV2) == 42 * sizeof(float));

OR_GPU int or_gpu_render_darkroom_color_v2(void* session, uint64_t id, float* output, int pixels,
    const float* r, const float* g, const float* b, int length, const FilmParamsV2* params, char* error, int cap);

// Optional host precision for the next v2 dispatch. The shader ABI stays 42 floats.
struct PaperPrecision { double black, contrast; };
OR_GPU void or_gpu_set_paper_precision(void* session, double black, double contrast);

struct FilmCache {
    struct Slot { uint64_t id = 0; int pixels = 0; };
    Slot slots[2]{};
    int oldest = 0;
    uint64_t uploads = 0;
    PaperPrecision paper_precision{};
    static constexpr int samples = 4096;
    std::array<float, 3 * samples> paper{};
    bool paper_valid = false, srgb_valid = false;

    int find(uint64_t id, int pixels) {
        if (!id || pixels <= 0) throw std::invalid_argument("Invalid film identity or size");
        if (pixels > 100000000) throw resource_unavailable("Resident film exceeds pixel limit");
        for (int i = 0; i < 2; ++i) {
            if (slots[i].id != id) continue;
            if (slots[i].pixels != pixels) throw std::invalid_argument("Resident film size mismatch");
            oldest = 1 - i;
            return i;
        }
        return -1;
    }
};

struct Params {
    int sw, sh, dw, dh;
    int vertical, radius;
    float amount, threshold;
    float limit;
    int reserved[3]{};
};
static_assert(sizeof(Params) == 48);

inline void set_error(char* error, int size, const char* message) {
    if (error && size > 0) {
        std::strncpy(error, message, size_t(size - 1));
        error[size - 1] = 0;
    }
}

// One shader source is compiled by both D3DCompile and Metal. The host computes
// resampling taps in double precision, shared with the CPU implementation.
inline constexpr char kernels[] = R"SHADER(
#ifdef __METAL_VERSION__
#include <metal_stdlib>
using namespace metal;
#pragma clang fp contract(off)
#define PRECISE
struct Params {
    int sw, sh, dw, dh;
    int vertical, radius;
    float amount, threshold;
    float limit;
    int reserved[3];
};
#define KERNEL(name) kernel void name( \
    const device float* input [[buffer(0)]], \
    const device float* auxiliary [[buffer(1)]], \
    const device float* weights [[buffer(2)]], \
    const device int* metadata [[buffer(3)]], \
    device float* output [[buffer(4)]], \
    constant Params& p [[buffer(5)]], uint2 tid [[thread_position_in_grid]])
#else
struct Params {
    int sw, sh, dw, dh;
    int vertical, radius;
    float amount, threshold;
    float limit;
    int3 reserved;
};
#define PRECISE precise
cbuffer Constants : register(b0) { Params p; }
StructuredBuffer<float> input : register(t0);
StructuredBuffer<float> auxiliary : register(t1);
StructuredBuffer<float> weights : register(t2);
StructuredBuffer<int> metadata : register(t3);
RWStructuredBuffer<float> output : register(u0);
#define KERNEL(name) [numthreads(16,16,1)] void name(uint3 tid : SV_DispatchThreadID)
#endif

#define LUMA(i) (0.2126f * input[(i)*3] + 0.7152f * input[(i)*3+1] + 0.0722f * input[(i)*3+2])
float clamp_float(float v, float lo, float hi) { return isnan(v) ? v : clamp(v, lo, hi); }

KERNEL(resize_axis) {
    int x = int(tid.x), y = int(tid.y);
    if (x >= p.dw || y >= p.dh) return;
    int axis = p.vertical != 0 ? y : x;
    int start = metadata[axis*3], offset = metadata[axis*3+1], count = metadata[axis*3+2];
    float r = 0.0f, g = 0.0f, b = 0.0f;
    for (int t = 0; t < count; ++t) {
        float w = weights[offset+t];
        if (w == 0.0f) continue;
        int i = (p.vertical != 0 ? (start+t)*p.sw+x : y*p.sw+start+t)*3;
        r += input[i]*w; g += input[i+1]*w; b += input[i+2]*w;
    }
    int d = (y*p.dw+x)*3;
    output[d] = r; output[d+1] = g; output[d+2] = b;
}

KERNEL(sharpen_horizontal) {
    int x = int(tid.x), y = int(tid.y);
    if (x >= p.sw || y >= p.sh) return;
    float sum = 0.0f;
    for (int k = -p.radius; k <= p.radius; ++k) {
        int i = y*p.sw + clamp(x+k, 0, p.sw-1);
        sum += LUMA(i) * weights[k+p.radius];
    }
    output[y*p.sw+x] = sum;
}

KERNEL(sharpen_vertical) {
    int x = int(tid.x), y = int(tid.y);
    if (x >= p.sw || y >= p.sh) return;
    int i = y*p.sw+x;
    float blurred = 0.0f;
    for (int k = -p.radius; k <= p.radius; ++k)
        blurred += auxiliary[clamp(y+k, 0, p.sh-1)*p.sw+x] * weights[k+p.radius];
    float delta = LUMA(i) - blurred;
    bool unchanged = delta > -p.threshold && delta < p.threshold;
    float add = 0.0f;
    if (!unchanged) {
        delta -= delta > 0.0f ? p.threshold : -p.threshold;
        add = clamp_float(delta*p.amount, -p.limit, p.limit);
    }
    // Below threshold the CPU leaves the original samples untouched, including
    // any nonfinite/out-of-range value. Preserve that branch explicitly.
    for (int c = 0; c < 3; ++c)
        output[i*3+c] = unchanged ? input[i*3+c] : clamp_float(input[i*3+c]+add, 0.0f, 1.0f);
}

// Red-fastest tetrahedral interpolation, using the CPU's expression order.
// weights: domain scales followed by biases. auxiliary: RGB cube.
KERNEL(film_lut) {
    int pixel = int(tid.y)*p.sw + int(tid.x);
    if (int(tid.x) >= p.sw || pixel >= p.dw) return;
    int last = p.radius - 1;
    PRECISE float fr = clamp(input[pixel*3]*weights[0]+weights[3], 0.0f, float(last));
    PRECISE float fg = clamp(input[pixel*3+1]*weights[1]+weights[4], 0.0f, float(last));
    PRECISE float fb = clamp(input[pixel*3+2]*weights[2]+weights[5], 0.0f, float(last));
    int r0 = min(int(fr), last-1), g0 = min(int(fg), last-1), b0 = min(int(fb), last-1);
    PRECISE float dr = fr-r0, dg = fg-g0, db = fb-b0;
    int sg = p.radius*3, sb = p.radius*p.radius*3;
    int base = r0*3 + g0*sg + b0*sb;
    int ca, cb;
    PRECISE float w0, wa, wb, w1;
    if (dr >= dg) {
        if (dg >= db) { ca=base+3; cb=base+3+sg; w0=1.0f-dr; wa=dr-dg; wb=dg-db; w1=db; }
        else if (dr >= db) { ca=base+3; cb=base+3+sb; w0=1.0f-dr; wa=dr-db; wb=db-dg; w1=dg; }
        else { ca=base+sb; cb=base+3+sb; w0=1.0f-db; wa=db-dr; wb=dr-dg; w1=dg; }
    } else {
        if (db >= dg) { ca=base+sb; cb=base+sg+sb; w0=1.0f-db; wa=db-dg; wb=dg-dr; w1=dr; }
        else if (db >= dr) { ca=base+sg; cb=base+sg+sb; w0=1.0f-dg; wa=dg-db; wb=db-dr; w1=dr; }
        else { ca=base+sg; cb=base+3+sg; w0=1.0f-dg; wa=dg-dr; wb=dr-db; w1=db; }
    }
    int end = base+3+sg+sb;
    for (int c=0; c<3; ++c) {
        PRECISE float value = w0*auxiliary[base+c] + wa*auxiliary[ca+c] + wb*auxiliary[cb+c] + w1*auxiliary[end+c];
        output[pixel*3+c] = value;
    }
}
// Compensate the device reciprocal approximation. A one-ulp error can
// otherwise cross an sRGB table boundary after the gamut conversion.
float product_error(float a, float b, float product) {
    PRECISE float ta = 4097.0f * a, tb = 4097.0f * b;
    PRECISE float ah = ta - (ta - a), bh = tb - (tb - b);
    PRECISE float al = a - ah, bl = b - bh;
    PRECISE float err = (((ah * bh - product) + ah * bl) + al * bh) + al * bl;
    return err;
}
float quotient(float a, float b) {
    PRECISE float q = a / b;
    PRECISE float product = q * b;
    PRECISE float result = q + ((a - product) - product_error(q, b, product)) / b;
    return result;
}
float film_root(float d) {
    PRECISE float x = pow(d, 1.0f/3.0f);
    PRECISE float square = x * x, cube = square * x;
    PRECISE float error = product_error(square, x, cube) + product_error(x, x, square) * x;
    PRECISE float result = x + ((d - cube) - error) / (3.0f * square);
    return result;
}

#ifdef __METAL_VERSION__
#define FLOAT_BITS(x) as_type<int>(x)
#define FROM_BITS(x) as_type<float>(x)
#else
#define FLOAT_BITS(x) asint(x)
#define FROM_BITS(x) asfloat(x)
#endif

// Same range reduction and polynomial as FastColorMath.FastLog10.
float negative_exposure(float d) {
    if (!(d > 0.0001f)) return 4.0f;
    if (isinf(d)) return -d;
    int bits = FLOAT_BITS(d);
    int e = (bits - int(0x3f3504f3)) >> 23;
    float m = FROM_BITS(bits - e * 8388608);
    PRECISE float t = quotient(m - 1.0f, m + 1.0f);
    PRECISE float z = t*t;
    PRECISE float poly = 1.0f + z*(1.0f/3.0f + z*(1.0f/5.0f + z*(1.0f/7.0f + z*(1.0f/9.0f))));
    PRECISE float h = float(e)*0.30078125f + (float(e)*0.000248745664f + 0.868588964f*t*poly);
    return -h;
}

float gamut_limit(float v, float y) {
    PRECISE float delta = v - y;
    if (delta > 1e-9f) return quotient(1.0f - y, delta);
    if (delta < -1e-9f) return quotient(y, -delta);
    return 1.0f;
}

KERNEL(film_finish) {
    int pixel = int(tid.y) * p.sw + int(tid.x);
    if (int(tid.x) >= p.sw || pixel >= p.dw) return;
    PRECISE float3 rgb;
    bool paper_v2 = p.vertical == 2;
    bool over = false, toe_used = false, compressed = false;
    for (int c = 0; c < 3; ++c) {
        float d = input[pixel * 3 + c];
        if (p.vertical != 0) {
            PRECISE float h = negative_exposure(d);
            if (weights[41] != 1.0f)
                h = 1.106f + weights[41] * (h - 1.106f);
            // Split the double table coordinates into high/low float pairs.
            // Discarding the low bits changes the final sRGB code near ties.
            PRECISE float offset = weights[25+c], scale = weights[28+c];
            PRECISE float sum = h + offset, part = sum - h;
            PRECISE float residual = (h - (sum - part)) + (offset - part) + weights[31+c];
            PRECISE float index = sum * scale;
            PRECISE float tail = product_error(sum, scale, index) + residual * scale + sum * weights[34+c];
            int i = isinf(h) ? 0 : int(clamp(index, 0.0f, float(p.radius-2)));
            if (index == float(i) && tail < 0.0f && i > 0) --i;
            int base = c * p.radius + i;
            float first = auxiliary[base];
            PRECISE float f = clamp((index - float(i)) + tail, 0.0f, 1.0f);
            rgb[c] = isinf(h) ? auxiliary[c*p.radius] : first + f * (auxiliary[base+1] - first);
        } else {
            PRECISE float light = 0.0f;
            if (d > 0.0f && !isinf(d)) {
                PRECISE float raw;
                if (d > 1.0f) {
                    over = true;
                    PRECISE float code = (1.0f + log10(d) * (1.0f / 2.046f)) * 1023.0f;
                    raw = pow(10.0f, (code - 685.0f) * (0.002f / 0.6f));
                } else {
                    float root = film_root(d);
                    raw = weights[19] * (d * root * root);
                }
                if (!isinf(raw)) light = max(0.0f, quotient(raw - weights[20], weights[21])) * weights[16+c];
            }
            float toe = weights[22], knee = weights[24];
            if (!(light > 0.0f)) light = 0.0f;
            else if (light < toe) {
                toe_used = true;
                light = toe * pow(quotient(light, toe), weights[23]);
            }
            else if (isinf(light)) light = weights[15];
            else if (light > knee) {
                PRECISE float span = weights[15] - knee, delta = light - knee;
                light = knee + quotient(span * delta, delta + span);
            }
            rgb[c] = light;
        }
    }
    // Balance the paper in linear sRGB, before conversion to the destination.
    float black = weights[38], pivot = weights[39];
    if (weights[37] == 1.0f && black > 0.0f && black < pivot) {
        PRECISE float y = 0.2126f * rgb.x + 0.7152f * rgb.y + 0.0722f * rgb.z;
        if (y <= black) rgb = float3(0.0f, 0.0f, 0.0f);
        else if (y < pivot) {
            PRECISE float t = quotient(y - black, pivot - black);
            PRECISE float q = max(0.0f, y - black * (1.0f - t) * (1.0f - t));
            PRECISE float v = min(1.0f, quotient(q, weights[40]));
            PRECISE float scale = quotient(q * v * (2.0f - v), y);
            rgb *= scale;
        }
    }
    if (weights[14] != 0.0f) {
        PRECISE float3 mapped;
        for (int c = 0; c < 3; ++c)
            mapped[c] = weights[c*3]*rgb.x + weights[c*3+1]*rgb.y + weights[c*3+2]*rgb.z;
        rgb = mapped;
        if (weights[13] == 0.0f && (any(rgb < 0.0f) || any(rgb > 1.0f))) {
            compressed = true;
            PRECISE float y = clamp(weights[9]*rgb.x + weights[10]*rgb.y + weights[11]*rgb.z, 0.0f, 1.0f);
            PRECISE float t = min(1.0f, min(gamut_limit(rgb.x,y), min(gamut_limit(rgb.y,y), gamut_limit(rgb.z,y))));
            rgb = y + t * (rgb - y);
        }
    }
    // Hardware pow/log can change a rounded SDR code. Carry the density
    // of ambiguous pixels in the same readback for host refinement.
    bool refine = (over || (toe_used && compressed)) && weights[13] == 0.0f;
    for (int c = 0; c < 3; ++c) {
        PRECISE float v = rgb[c];
        if (weights[13] == 0.0f) {
            v = clamp(v, 0.0f, 1.0f);
            if (weights[12] < 0.0f) {
                PRECISE float code = v * 65535.0f + 0.5f;
                // Paper contrast can magnify exposure rounding on steep curves.
                // Refine bright ties too so settled previews match CPU renders.
                if (toe_used && abs(code - round(code)) <= 0.016f) refine = true;
                if (paper_v2 && abs(code - round(code)) <= 0.0625f) refine = true;
                v = FROM_BITS(metadata[int(code)]);
            } else if (weights[12] > 0.0f) {
                if ((toe_used || paper_v2) && v < 0.001f) refine = true;
                if (v > 0.0f) v = pow(v, weights[12]);
            }
        }
        output[pixel*3+c] = v == 0.0f ? 0.0f : v;
    }
    if (refine) {
        // Negative densities decode as zero. Use the red sign bit as a flag,
        // including -0.0, and restore it before returning through the C ABI.
        output[pixel*3] = FROM_BITS(FLOAT_BITS(max(input[pixel*3], 0.0f)) | int(0x80000000u));
        output[pixel*3+1] = input[pixel*3+1];
        output[pixel*3+2] = input[pixel*3+2];
    }
}
)SHADER";
