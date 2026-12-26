// SPDX-License-Identifier: GPL-2.0-or-later
// Standalone Adreno X1-85 Vulkan + xm2v-server --mux gate test.
// Tests:
//   (a) Direct xnu_m2v.dll GPU blit round-trip (texture + buffer) with readback verification.
//   (b) End-to-end xm2v-server.exe --mux wire protocol (XNUDRM_OPEN -> device_open/name -> XNUDRM_CLOSE).
#define _CRT_SECURE_NO_WARNINGS
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "xnu_m2v.h"
#include "proto.h"
#include "xnudrm_proto.h"

static bool send_all(SOCKET s, const void *buf, size_t n) {
    const char *p = (const char *)buf;
    while (n > 0) {
        int w = send(s, p, (int)n, 0);
        if (w <= 0) return false;
        p += w;
        n -= (size_t)w;
    }
    return true;
}

static bool recv_all(SOCKET s, void *buf, size_t n) {
    char *p = (char *)buf;
    while (n > 0) {
        int r = recv(s, p, (int)n, 0);
        if (r <= 0) return false;
        p += r;
        n -= (size_t)r;
    }
    return true;
}

static bool mux_rpc(SOCKET s, uint32_t op, uint32_t client, uint64_t arg0, uint64_t arg1,
                    const void *payload, uint32_t plen, struct xnudrm_hdr *rh, uint8_t *rpayload, uint32_t rmax) {
    uint32_t flen = (uint32_t)sizeof(struct xnudrm_hdr) + plen;
    uint8_t *pkt = (uint8_t *)malloc(flen);
    if (!pkt) return false;
    struct xnudrm_hdr h;
    memset(&h, 0, sizeof(h));
    h.magic = XNUDRM_MAGIC;
    h.op = op;
    h.client = client;
    h.arg0 = arg0;
    h.arg1 = arg1;
    h.payload_len = plen;
    memcpy(pkt, &h, sizeof(h));
    if (plen) memcpy(pkt + sizeof(h), payload, plen);
    bool ok = send_all(s, &flen, 4) && send_all(s, pkt, flen);
    free(pkt);
    if (!ok) return false;

    uint32_t rflen = 0;
    if (!recv_all(s, &rflen, 4) || rflen < sizeof(*rh)) return false;
    uint8_t *rpkt = (uint8_t *)malloc(rflen);
    if (!rpkt) return false;
    ok = recv_all(s, rpkt, rflen);
    if (ok) {
        memcpy(rh, rpkt, sizeof(*rh));
        if (rh->payload_len > rflen - sizeof(*rh) || rh->payload_len > rmax) ok = false;
        else if (rh->payload_len && rpayload) memcpy(rpayload, rpkt + sizeof(*rh), rh->payload_len);
    }
    free(rpkt);
    return ok;
}

static int test_direct(const char *loader, const char *icd, const char *cache) {
    printf("=== Direct xnu_m2v.dll test (loader=%s, icd=%s) ===\n", loader, icd ? icd : "<default>");
    Xm2vDevice *dev = xm2v_device_open(loader, icd, cache);
    if (!dev) {
        printf("FAIL: xm2v_device_open: %s\n", xm2v_last_error());
        return 1;
    }
    char name[256] = {0};
    xm2v_device_name(dev, name, sizeof(name));
    uint64_t tg[3] = {0};
    xm2v_device_max_threads_per_threadgroup(dev, tg);
    printf("device: %s\n", name);
    printf("max_threads=%llu,%llu,%llu max_buffer=%llu\n",
           (unsigned long long)tg[0], (unsigned long long)tg[1], (unsigned long long)tg[2],
           (unsigned long long)xm2v_device_max_buffer_length(dev));

    Xm2vQueue *q = xm2v_queue_new(dev);
    if (!q) { printf("FAIL: xm2v_queue_new: %s\n", xm2v_last_error()); return 1; }

    // 1. Buffer GPU blit copy test (256 KiB)
    const uint64_t blen = 256 * 1024;
    Xm2vBuffer *ba = xm2v_buffer_new(dev, blen, 0, NULL);
    Xm2vBuffer *bb = xm2v_buffer_new(dev, blen, 0, NULL);
    if (!ba || !bb) { printf("FAIL: buffer_new: %s\n", xm2v_last_error()); return 1; }
    uint8_t *pa = (uint8_t *)xm2v_buffer_contents(ba);
    uint8_t *pb = (uint8_t *)xm2v_buffer_contents(bb);
    for (uint64_t i = 0; i < blen; i++) {
        pa[i] = (uint8_t)((i * 37u + 13u) & 0xffu);
        pb[i] = 0xaa;
    }
    xm2v_buffer_did_modify_range(ba, 0, blen);
    xm2v_buffer_did_modify_range(bb, 0, blen);

    // 2. Texture 256x256 BGRA8 GPU blit copy test
    enum { W = 256, H = 256, BPR = W * 4 };
    Xm2vTextureDesc td = { 2, 80, W, H, 1, 1, 1, 1, 0, 1 | 4, XM2V_SWIZZLE_DEFAULT };
    Xm2vTexture *ta = xm2v_texture_new(dev, &td);
    Xm2vTexture *tb = xm2v_texture_new(dev, &td);
    if (!ta || !tb) { printf("FAIL: texture_new: %s\n", xm2v_last_error()); return 1; }
    uint8_t *src_px = (uint8_t *)malloc(H * BPR);
    uint8_t *dst_px = (uint8_t *)malloc(H * BPR);
    for (int y = 0; y < H; y++) {
        for (int x = 0; x < W; x++) {
            size_t o = (size_t)(y * W + x) * 4;
            src_px[o + 0] = (uint8_t)(x & 0xff);
            src_px[o + 1] = (uint8_t)(y & 0xff);
            src_px[o + 2] = (uint8_t)((x ^ y) & 0xff);
            src_px[o + 3] = 255;
            dst_px[o + 0] = dst_px[o + 1] = dst_px[o + 2] = dst_px[o + 3] = 0x55;
        }
    }
    if (!xm2v_texture_replace_region(ta, 0, 0, 0, W, H, 1, 0, 0, src_px, BPR, 0)) {
        printf("FAIL: replace_region: %s\n", xm2v_last_error()); return 1;
    }

    LARGE_INTEGER freq, t0, t1;
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&t0);

    Xm2vCommandBuffer *cb = xm2v_command_buffer_new(q);
    Xm2vBlitEncoder *be = xm2v_blit_encoder_new(cb);
    if (!cb || !be) { printf("FAIL: cb/blit: %s\n", xm2v_last_error()); return 1; }
    if (!xm2v_blit_encoder_copy_buffer_to_buffer(be, ba, 0, bb, 0, blen)) {
        printf("FAIL: copy_buffer_to_buffer: %s\n", xm2v_last_error()); return 1;
    }
    if (!xm2v_blit_encoder_copy_texture_to_texture(be, ta, 0, 0, 0, 0, 0, W, H, 1, tb, 0, 0, 0, 0, 0)) {
        printf("FAIL: copy_texture_to_texture: %s\n", xm2v_last_error()); return 1;
    }
    if (!xm2v_blit_encoder_end(be) || !xm2v_command_buffer_commit(cb) || !xm2v_command_buffer_wait_until_completed(cb, 10000)) {
        char err[512] = {0};
        xm2v_command_buffer_error(cb, err, sizeof(err));
        printf("FAIL: commit/wait: %s | cb_err=%s\n", xm2v_last_error(), err);
        return 1;
    }

    QueryPerformanceCounter(&t1);
    double ms = (double)(t1.QuadPart - t0.QuadPart) * 1000.0 / (double)freq.QuadPart;

    int bad_buf = 0;
    for (uint64_t i = 0; i < blen; i++) {
        if (pa[i] != pb[i]) bad_buf++;
    }
    if (!xm2v_texture_get_bytes(tb, dst_px, BPR, 0, 0, 0, 0, W, H, 1, 0, 0)) {
        printf("FAIL: get_bytes: %s\n", xm2v_last_error()); return 1;
    }
    int bad_tex = 0;
    for (int i = 0; i < H * BPR; i++) {
        if (src_px[i] != dst_px[i]) bad_tex++;
    }

    printf("blit round-trip: %.2f ms | bad_buf=%d/%llu | bad_tex=%d/%d\n",
           ms, bad_buf, (unsigned long long)blen, bad_tex, H * BPR);

    free(src_px);
    free(dst_px);
    xm2v_command_buffer_release(cb);
    xm2v_texture_release(ta);
    xm2v_texture_release(tb);
    xm2v_buffer_release(ba);
    xm2v_buffer_release(bb);
    xm2v_queue_release(q);
    xm2v_device_release(dev);

    if (bad_buf || bad_tex) {
        printf("FAIL: data mismatch\n");
        return 1;
    }
    printf("PASS: direct xnu_m2v.dll gate\n");
    return 0;
}

static int test_mux(const char *addr, int port) {
    printf("=== --mux loopback gate test (%s:%d) ===\n", addr, port);
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return 1;
    SOCKET s = socket(AF_INET, SOCK_STREAM, 0);
    struct sockaddr_in sa;
    memset(&sa, 0, sizeof(sa));
    sa.sin_family = AF_INET;
    sa.sin_port = htons((u_short)port);
    inet_pton(AF_INET, addr, &sa.sin_addr);
    if (connect(s, (struct sockaddr *)&sa, sizeof(sa)) != 0) {
        printf("FAIL: connect %s:%d (%d)\n", addr, port, WSAGetLastError());
        return 1;
    }
    struct xnudrm_hdr rh;
    if (!mux_rpc(s, XNUDRM_OPEN, 0, XNUDRM_VERSION, 0, NULL, 0, &rh, NULL, 0) || rh.status != 0 || rh.client == 0) {
        printf("FAIL: XNUDRM_OPEN status=%d client=%u\n", rh.status, rh.client);
        closesocket(s);
        return 1;
    }
    uint32_t cid = rh.client;
    printf("mux opened client=%u\n", cid);

    // Pack OP_xm2v_device_open(id=1, XR_VERSION=7) + OP_xm2v_device_name(id=1, 0)
    uint8_t out[128];
    struct xr_hdr h1 = { OP_xm2v_device_open, 0, 16, 1 };
    uint64_t a1[2] = { 1, XR_VERSION };
    struct xr_hdr h2 = { OP_xm2v_device_name, 0, 16, 2 };
    uint64_t a2[2] = { 1, 0 };
    memcpy(out, &h1, sizeof(h1));
    memcpy(out + 24, a1, sizeof(a1));
    memcpy(out + 40, &h2, sizeof(h2));
    memcpy(out + 64, a2, sizeof(a2));

    if (!mux_rpc(s, XNUDRM_IOCTL, cid, 1, 0, out, 80, &rh, NULL, 0) || rh.status != 0) {
        printf("FAIL: send ioctl status=%d\n", rh.status);
        closesocket(s);
        return 1;
    }

    uint8_t rx[8192];
    size_t rxn = 0;
    for (int i = 0; i < 400 && rxn < 32; i++) {
        uint8_t chunk[4096];
        if (!mux_rpc(s, XNUDRM_IOCTL, cid, 2, sizeof(chunk), NULL, 0, &rh, chunk, sizeof(chunk)) || rh.status != 0) {
            printf("FAIL: recv ioctl status=%d\n", rh.status);
            closesocket(s);
            return 1;
        }
        if (rh.payload_len) {
            if (rxn + rh.payload_len <= sizeof(rx)) {
                memcpy(rx + rxn, chunk, rh.payload_len);
                rxn += rh.payload_len;
            }
        } else {
            Sleep(10);
        }
    }
    // Parse two xr_ans frames
    int got_open = 0, got_name = 0;
    char dev_name[256] = {0};
    size_t pos = 0;
    while (pos + sizeof(struct xr_ans) <= rxn) {
        struct xr_ans ans;
        memcpy(&ans, rx + pos, sizeof(ans));
        pos += sizeof(ans);
        if (pos + ans.len > rxn) break;
        if (ans.req == 1 && ans.len >= 8) {
            uint64_t okv = 0;
            memcpy(&okv, rx + pos, 8);
            got_open = (okv != 0);
        } else if (ans.req == 2) {
            size_t cn = ans.len < sizeof(dev_name) - 1 ? (size_t)ans.len : sizeof(dev_name) - 1;
            memcpy(dev_name, rx + pos, cn);
            dev_name[cn] = '\0';
            got_name = 1;
        }
        pos += (size_t)ans.len;
    }
    mux_rpc(s, XNUDRM_CLOSE, cid, 0, 0, NULL, 0, &rh, NULL, 0);
    closesocket(s);

    printf("mux replies: open_ok=%d name_ok=%d name='%s'\n", got_open, got_name, dev_name);
    if (!got_open || !got_name || !dev_name[0]) {
        printf("FAIL: --mux gate\n");
        return 1;
    }
    printf("PASS: --mux loopback gate\n");
    return 0;
}

int main(int argc, char **argv) {
    if (argc >= 4 && strcmp(argv[1], "--mux") == 0) {
        return test_mux(argv[2], atoi(argv[3]));
    }
    const char *loader = argc > 1 ? argv[1] : "C:\\Windows\\System32\\vulkan-1.dll";
    const char *icd = (argc > 2 && strcmp(argv[2], "null") != 0) ? argv[2] : NULL;
    const char *cache = argc > 3 ? argv[3] : "C:\\Temp\\m2v-gate-cache";
    CreateDirectoryA(cache, NULL);
    return test_direct(loader, icd, cache);
}
