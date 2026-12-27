#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>

namespace kmental::crypto::detail {

using gf = int64_t[16];

inline void set25519(gf r, const gf a) {
    for (int i = 0; i < 16; ++i) r[i] = a[i];
}

inline void car25519(gf o) {
    for (int i = 0; i < 16; ++i) {
        o[i] += (1LL << 16);
        int64_t c = o[i] >> 16;
        o[(i + 1) * (i < 15)] += c - 1 + 37 * (c - 1) * (i == 15);
        o[i] -= c << 16;
    }
}

inline void sel25519(gf p, gf q, int b) {
    int64_t c = ~(static_cast<int64_t>(b) - 1);
    for (int i = 0; i < 16; ++i) {
        int64_t t = c & (p[i] ^ q[i]);
        p[i] ^= t;
        q[i] ^= t;
    }
}

inline void pack25519(uint8_t o[32], const gf n) {
    gf m, t;
    for (int i = 0; i < 16; ++i) t[i] = n[i];
    car25519(t);
    car25519(t);
    car25519(t);
    for (int j = 0; j < 2; ++j) {
        m[0] = t[0] - 0xffed;
        for (int i = 1; i < 15; ++i) {
            m[i] = t[i] - 0xffff - ((m[i - 1] >> 16) & 1);
            m[i - 1] &= 0xffff;
        }
        m[15] = t[15] - 0x7fff - ((m[14] >> 16) & 1);
        int b = static_cast<int>((m[15] >> 16) & 1);
        m[14] &= 0xffff;
        sel25519(t, m, 1 - b);
    }
    for (int i = 0; i < 16; ++i) {
        o[2 * i] = static_cast<uint8_t>(t[i] & 0xff);
        o[2 * i + 1] = static_cast<uint8_t>((t[i] >> 8) & 0xff);
    }
}

inline void unpack25519(gf o, const uint8_t n[32]) {
    for (int i = 0; i < 16; ++i) {
        o[i] = static_cast<int64_t>(n[2 * i]) + (static_cast<int64_t>(n[2 * i + 1]) << 8);
    }
    // RFC 7748: mask the most significant bit of u-coordinate.
    o[15] &= 0x7fff;
}

inline void A(gf o, const gf a, const gf b) {
    for (int i = 0; i < 16; ++i) o[i] = a[i] + b[i];
}

inline void Z(gf o, const gf a, const gf b) {
    for (int i = 0; i < 16; ++i) o[i] = a[i] - b[i];
}

inline void M(gf o, const gf a, const gf b) {
    int64_t t[31] = {};
    for (int i = 0; i < 16; ++i) {
        for (int j = 0; j < 16; ++j) {
            t[i + j] += a[i] * b[j];
        }
    }
    for (int i = 0; i < 15; ++i) {
        t[i] += 38 * t[i + 16];
    }
    for (int i = 0; i < 16; ++i) {
        o[i] = t[i];
    }
    car25519(o);
    car25519(o);
}

inline void S(gf o, const gf a) {
    M(o, a, a);
}

inline void inv25519(gf o, const gf i_in) {
    gf c;
    for (int a = 0; a < 16; ++a) c[a] = i_in[a];
    for (int a = 253; a >= 0; --a) {
        S(c, c);
        if (a != 2 && a != 4) M(c, c, i_in);
    }
    for (int a = 0; a < 16; ++a) o[a] = c[a];
}

} // namespace kmental::crypto::detail

namespace kmental::crypto {

inline bool x25519_is_all_zero(const uint8_t buf[32]) {
    uint8_t acc = 0;
    for (int i = 0; i < 32; ++i) acc |= buf[i];
    return acc == 0;
}

inline void x25519_scalarmult(uint8_t out[32], const uint8_t scalar[32], const uint8_t point[32]) {
    using namespace detail;
    uint8_t z[32];
    std::memcpy(z, scalar, 32);
    // RFC 7748 clamping.
    z[0] &= 248;
    z[31] = static_cast<uint8_t>((z[31] & 127) | 64);

    gf x = {};
    unpack25519(x, point);

    gf a = {1}, b = {}, c = {}, d = {1};
    gf e = {}, f = {};
    set25519(b, x);

    for (int i = 254; i >= 0; --i) {
        int r = (z[i >> 3] >> (i & 7)) & 1;
        sel25519(a, b, r);
        sel25519(c, d, r);

        A(e, a, c);
        Z(a, a, c);
        A(c, b, d);
        Z(b, b, d);
        S(d, e);
        S(f, a);
        M(a, c, a);
        M(c, b, e);
        A(e, a, c);
        Z(a, a, c);
        S(b, a);
        Z(c, d, f);
        static const gf kA24 = {0xdb41, 1};
        M(a, c, kA24);
        A(a, a, d);
        M(c, c, a);
        M(a, d, f);
        M(d, b, x);
        S(b, e);

        sel25519(a, b, r);
        sel25519(c, d, r);
    }

    inv25519(c, c);
    M(a, a, c);
    pack25519(out, a);

    // Wipe clamped scalar copy.
    volatile uint8_t* vz = z;
    for (int i = 0; i < 32; ++i) vz[i] = 0;
}

inline void x25519_scalarmult_base(uint8_t out[32], const uint8_t scalar[32]) {
    static const uint8_t kBasePoint[32] = {9};
    x25519_scalarmult(out, scalar, kBasePoint);
}

} // namespace kmental::crypto
