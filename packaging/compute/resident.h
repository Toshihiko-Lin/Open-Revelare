#pragma once
#ifdef _WIN32
#include <execution>
#else
#include <dispatch/dispatch.h>
#pragma clang fp contract(off)
#endif

// Included after the backend Session definition. The two APIs share all cache,
// budget, parameter, and error handling. The scheduler serializes session calls.
namespace {
template<class Action>
int film_call(void* session, char* error, int cap, Action action) {
#ifdef __APPLE__
    @autoreleasepool
#endif
    {
        if (!session) { set_error(error, cap, "Missing GPU session"); return 1; }
        auto& s = *static_cast<Session*>(session);
        try {
            action(s);
            return 0;
        } catch (const resource_unavailable& e) {
            s.clear_buffers();
            set_error(error, cap, e.what());
            return 2;
        } catch (const std::bad_alloc& e) {
            s.clear_buffers();
            set_error(error, cap, e.what());
            return 2;
        } catch (const std::exception& e) {
            set_error(error, cap, e.what());
            return 1;
        }
    }
}

// Only the device's transcendental corner cases need host libm. Run this
// before returning to any ABI caller, with no host copy of the resident film.
float modern_light(float d, float gain, const FilmParams& p) {
    if (!(d > 0) || !std::isfinite(d)) return 0;
    float raw;
    if (d > 1) {
        float code = (1 + std::log10(d) * float(1 / 2.046)) * 1023;
        raw = std::pow(10.f, (code - 685) * float(.002 / .6));
    } else {
        // Same seed and two Halley steps as FastColorMath.FastCbrt.
        uint32_t bits;
        std::memcpy(&bits, &d, sizeof(bits));
        bits = uint32_t(float(bits) * (1.f / 3)) + 0x2a517d47;
        float seed;
        std::memcpy(&seed, &bits, sizeof(bits));
        double y = seed;
        for (int i = 0; i < 2; ++i) {
            double cube = y * y * y;
            y *= (cube + 2.0*d) / (2*cube + d);
        }
        float root = float(y);
        raw = p.density_scale * (d * root * root);
    }
    float v = (raw - p.black) / p.span;
    if (!std::isfinite(v) || !(v > 0)) return 0;
    v *= gain;
    if (v < p.toe) return p.toe * std::pow(v / p.toe, p.toe_gamma);
    if (v <= p.knee) return v;
    if (!std::isfinite(v)) return p.headroom;
    float span = p.headroom - p.knee, delta = v - p.knee;
    return p.knee + span * delta / (delta + span);
}

// Same double construction and float narrowing as Srgb.BuildForwardLut.
// The shader reads these bits through the integer metadata binding.
const float* srgb_table() {
    static const auto table = [] {
        auto values = std::make_unique<float[]>(65536);
        for (int i = 0; i < 65536; ++i) {
            double x = i / 65535.0;
            values[i] = float(x <= .0031308 ? x * 12.92 : 1.055 * std::pow(x, 1 / 2.4) - .055);
        }
        return values;
    }();
    return table.get();
}

void encode_sdr(float* rgb, const float* light, const FilmParams& p) {
    for (int c = 0; c < 3; ++c) {
        auto m = p.matrix + 3*c;
        rgb[c] = p.convert ? m[0]*light[0] + m[1]*light[1] + m[2]*light[2] : light[c];
    }
    if (p.convert && (*std::min_element(rgb, rgb+3) < 0 || *std::max_element(rgb, rgb+3) > 1)) {
        float y = std::clamp(p.luma[0]*rgb[0] + p.luma[1]*rgb[1] + p.luma[2]*rgb[2], 0.f, 1.f);
        float t = 1;
        for (int c = 0; c < 3; ++c) {
            float delta = rgb[c] - y;
            if (delta > 1e-9f) t = std::min(t, (1-y) / delta);
            if (delta < -1e-9f) t = std::min(t, y / -delta);
        }
        for (int c = 0; c < 3; ++c) rgb[c] = y + t * (rgb[c] - y);
    }
    for (int c = 0; c < 3; ++c) {
        float v = std::clamp(rgb[c], 0.f, 1.f);
        if (p.gamma < 0) {
            rgb[c] = srgb_table()[int(v * 65535.f + .5f)];
        } else rgb[c] = p.gamma > 0 ? std::pow(v, p.gamma) : v;
    }
}

void refine_modern(float* rgb, const FilmParams& p) {
    float light[3];
    for (int c = 0; c < 3; ++c) light[c] = modern_light(c ? rgb[c] : -rgb[c], p.gain[c], p);
    encode_sdr(rgb, light, p);
}

// Match FastColorMath.FastLog10, including its float rounding before exposure.
float paper_exposure(float d) {
    if (!(d > .0001f)) return 4;
    if (std::isinf(d)) return -d;
    int32_t bits;
    std::memcpy(&bits, &d, sizeof(bits));
    int e = (bits - 0x3f3504f3) >> 23;
    bits -= e * 8388608;
    float m;
    std::memcpy(&m, &bits, sizeof(m));
    float t = (m - 1) / (m + 1), z = t*t;
    float poly = 1 + z*(1.f/3 + z*(1.f/5 + z*(1.f/7 + z*(1.f/9))));
    return -(e*.30078125f + (e*.000248745664f + .868588964f*t*poly));
}

void refine_paper(float* rgb, const FilmParamsV2& v, PaperPrecision precision, const float* const* tables) {
    const auto& p = v.base;
    float light[3];
    double k = precision.contrast;
    for (int c = 0; c < 3; ++c) {
        double h = paper_exposure(c ? rgb[c] : -rgb[c]);
        if (k != 1) h = 1.106 + k * (h - 1.106);
        double index = (h + (double(p.offset[c]) + p.offset_lo[c])) * (double(p.scale[c]) + p.scale_lo[c]);
        index = std::clamp(index, 0., double(FilmCache::samples - 1));
        int i = int(index);
        const float* table = tables[c];
        light[c] = i == FilmCache::samples - 1 ? table[i] : table[i] + float(index-i)*(table[i+1]-table[i]);
    }
    double black = precision.black;
    double pivot = v.pivot == .18f ? .18 : v.pivot, delta = v.delta == .001f ? .001 : v.delta;
    if (v.appearance_mode == 1 && black > 0 && black < pivot) {
        double y = .2126*light[0] + .7152*light[1] + .0722*light[2];
        if (y <= black) std::fill_n(light, 3, 0.f);
        else if (y < pivot) {
            double t = (y-black)/(pivot-black), q = std::max(0., y-black*(1-t)*(1-t));
            double a = std::min(1., q/delta), scale = q*a*(2-a)/y;
            for (auto& value : light) value = float(value * scale);
        }
    }
    encode_sdr(rgb, light, p);
}

template<class Refine>
void refine_flagged(float* output, int pixels, Refine correct) {
    // Disjoint contiguous blocks. All work completes before the ABI returns.
    int blocks = std::min(8, (pixels + 65535) / 65536);
    auto refine = [=](int block) {
        int end = pixels * (block + 1) / blocks;
        for (int i = pixels * block / blocks; i < end; ++i)
            if (std::signbit(output[3*i])) correct(output + 3*i);
    };
    if (blocks == 1) return refine(0);
#ifdef _WIN32
    const int indices[] = {0, 1, 2, 3, 4, 5, 6, 7};
    std::for_each(std::execution::par, indices, indices + blocks, refine);
#else
    dispatch_apply(blocks, DISPATCH_APPLY_AUTO, ^(size_t i) { refine(int(i)); });
#endif
}

void finish_film(Session& s, uint64_t id, float* output, int pixels, const FilmParams* params,
                 const float* const* tables, const FilmParamsV2* v2 = nullptr) {
    int slot = s.cache.find(id, pixels);
    if (slot < 0) throw resource_unavailable("Film is no longer resident");
    if (!params || !output) throw std::invalid_argument("Missing film parameters or output");
    size_t bytes = size_t(pixels) * 12;
    BufferPlan plan{};
    plan[2] = bytes;
    plan[3] = sizeof(FilmParamsV2);
    bool srgb = !params->extended && params->gamma < 0;
    if (srgb) plan[12] = 65536 * sizeof(float);
    plan[8] = s.staging_required ? bytes : 0;
    if (tables) plan[11] = sizeof(s.cache.paper);
    s.prepare(plan, true);
    if (tables) {
        constexpr size_t channel = FilmCache::samples * sizeof(float);
        bool changed = !s.cache.paper_valid;
        for (int c = 0; c < 3; ++c) {
            auto dest = s.cache.paper.data() + c * FilmCache::samples;
            if (changed || std::memcmp(dest, tables[c], channel) != 0) {
                std::memcpy(dest, tables[c], channel);
                changed = true;
            }
        }
        if (changed) {
            s.cache.paper_valid = false;
            s.buffer(10, s.cache.paper.size(), s.cache.paper.data());
            s.cache.paper_valid = true;
        }
    }
    s.buffer(2, size_t(pixels) * 3);
    if (srgb && !s.cache.srgb_valid) {
        s.buffer(11, 65536, srgb_table());
        s.cache.srgb_valid = true;
    }
    int width = std::min(pixels, 1024);
    Params p{width, (pixels + width - 1) / width, pixels, 1, v2 ? 2 : tables ? 1 : 0, FilmCache::samples, 0, 0, 0};
    // Never read past a v1 caller's 37 words. Both backends bind a complete buffer.
    const FilmParamsV2 weights = v2 ? *v2 : FilmParamsV2{*params, 0, 0, .18f, .001f, 1};
    s.render(p, 8 + slot, tables ? 10 : 8 + slot, srgb ? 11 : 3, weights, output);
}
}

OR_GPU int or_gpu_upload_film(void* session, uint64_t id, const float* rgb, int pixels, char* error, int cap) {
    return film_call(session, error, cap, [&](Session& s) {
        if (s.cache.find(id, pixels) >= 0) return;
        if (!rgb) throw std::invalid_argument("Missing film density");
        int slot = !s.cache.slots[0].id ? 0 : !s.cache.slots[1].id ? 1 : s.cache.oldest;
        s.cache.slots[slot] = {};
        s.cache.oldest = 1 - slot;
        s.buffers[8 + slot] = {};
        BufferPlan plan{};
        plan[9 + slot] = size_t(pixels) * 12;
        s.prepare(plan, true);
        s.buffer(8 + slot, size_t(pixels) * 3, rgb);
        s.cache.slots[slot] = {id, pixels};
        ++s.cache.uploads;
    });
}

OR_GPU void or_gpu_release_film(void* session, uint64_t id) {
    if (!session) return;
    auto& s = *static_cast<Session*>(session);
    for (int i = 0; i < 2; ++i) {
        if (!id || s.cache.slots[i].id == id) {
            s.cache.slots[i] = {};
            s.buffers[8 + i] = {};
        }
    }
    if (!id) s.clear_buffers();
}

OR_GPU uint64_t or_gpu_film_uploads(void* session) {
    return static_cast<Session*>(session)->cache.uploads;
}

OR_GPU int or_gpu_render_modern(void* session, uint64_t id, float* output, int pixels,
    const FilmParams* params, char* error, int cap) {
    return film_call(session, error, cap, [&](Session& s) {
        finish_film(s, id, output, pixels, params, nullptr);
        if (params->extended) return;
        refine_flagged(output, pixels, [=](float* rgb) { refine_modern(rgb, *params); });
    });
}

OR_GPU int or_gpu_render_darkroom_color(void* session, uint64_t id, float* output, int pixels,
    const float* r, const float* g, const float* b, int length, const FilmParams* params, char* error, int cap) {
    return film_call(session, error, cap, [&](Session& s) {
        if (length != FilmCache::samples || !r || !g || !b)
            throw std::invalid_argument("Invalid paper reflectance tables");
        const float* tables[] = {r, g, b};
        finish_film(s, id, output, pixels, params, tables);
    });
}

OR_GPU void or_gpu_set_paper_precision(void* session, double black, double contrast) {
    if (session) static_cast<Session*>(session)->cache.paper_precision = {black, contrast};
}

OR_GPU int or_gpu_render_darkroom_color_v2(void* session, uint64_t id, float* output, int pixels,
    const float* r, const float* g, const float* b, int length, const FilmParamsV2* params, char* error, int cap) {
    return film_call(session, error, cap, [&](Session& s) {
        auto precision = s.cache.paper_precision;
        s.cache.paper_precision = {};
        if (!params || length != FilmCache::samples || !r || !g || !b)
            throw std::invalid_argument("Invalid paper parameters or reflectance tables");
        if (float(precision.black) != params->black_floor || float(precision.contrast) != params->pre_paper_contrast)
            precision = {params->black_floor, params->pre_paper_contrast};
        const float* tables[] = {r, g, b};
        finish_film(s, id, output, pixels, &params->base, tables, params);
        if (!params->base.extended)
            refine_flagged(output, pixels, [&](float* rgb) { refine_paper(rgb, *params, precision, tables); });
    });
}
