// SPDX-License-Identifier: GPL-2.0-or-later
// Windows ARM64 vGPU server & virtio-serial multiplexer for macOS 27.3 VM.
// Bridges QEMU virtio-serial frames (length-prefixed xnudrm_hdr + payload) to
// per-client isolated worker processes driving xnu_m2v.dll (metal2vulkan) on
// the host's native Vulkan driver (Qualcomm Adreno X1-85).
//
// Modes:
//   xm2v-server.exe --mux [ADDR:]PORT [LOADER_DLL] [ICD_JSON|auto] [CACHE_DIR]
//   xm2v-server.exe --listen [ADDR:]PORT [LOADER_DLL] [ICD_JSON|auto] [CACHE_DIR]
//   xm2v-server.exe --connect ADDR:PORT LOADER_DLL ICD_JSON|auto CACHE_DIR

#define _CRT_SECURE_NO_WARNINGS
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <malloc.h>
#include <pthread.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "xnu_m2v.h"
#include "proto.h"
#include "xnudrm_proto.h"

#define MAX_CLIENTS 1024
#define DEFAULT_LOADER "C:\\Windows\\System32\\vulkan-1.dll"

struct sbuf {
    Xm2vBuffer *buf;
    uint8_t *mem;
    uint64_t len, opts, *hash;
    int refs;
    bool released;
};
struct sarg {
    uint64_t buf_id, base;
};

static SOCKET g_fd = INVALID_SOCKET;
static const char *g_loader = DEFAULT_LOADER;
static const char *g_icd = NULL;
static char g_icd_buf[MAX_PATH];
static char g_cache_buf[MAX_PATH];
static const char *g_cache = NULL;
static FILE *g_log = NULL;

static void **obj = NULL;
static struct sbuf **sbufs = NULL;
static struct sarg *sargs = NULL;
static size_t nobj = 0;

static pthread_mutex_t wr_mu = PTHREAD_MUTEX_INITIALIZER;
static pthread_mutex_t buf_mu = PTHREAD_MUTEX_INITIALIZER;
static unsigned long st_msgs, st_bytes, st_answers, st_op[OP_COUNT], st_fail, st_changed, st_whole;
static bool stats = false;
static bool g_trace = false;
static uint64_t g_last_enc_id = 0;
static bool g_last_enc_logged = false;
static unsigned g_trace_rep = 0, g_trace_ren = 0, g_trace_get = 0, g_trace_chg = 0;
static unsigned g_trace_tex = 0, g_trace_sc = 0, g_trace_cb = 0;
static unsigned long g_enc_draws = 0;

static uint64_t count_nz64(const void *ptr, uint64_t bytes) {
    uint64_t n = bytes / 8, nz = 0;
    const uint64_t *p = (const uint64_t *)ptr;
    for (uint64_t i = 0; i < n; i++) if (p[i]) nz++;
    return nz;
}

static void logf_line(const char *fmt, ...) {
    va_list ap;
    va_start(ap, fmt);
    vfprintf(stderr, fmt, ap);
    va_end(ap);
    fflush(stderr);
    if (g_log) {
        va_start(ap, fmt);
        vfprintf(g_log, fmt, ap);
        va_end(ap);
        fflush(g_log);
    }
}

static bool send_all(SOCKET s, const void *buf, size_t n) {
    const char *p = (const char *)buf;
    while (n > 0) {
        int chunk = n > (16u << 20) ? (int)(16u << 20) : (int)n;
        int w = send(s, p, chunk, 0);
        if (w <= 0) return false;
        p += w;
        n -= (size_t)w;
    }
    return true;
}

static bool recv_all(SOCKET s, void *buf, size_t n) {
    char *p = (char *)buf;
    while (n > 0) {
        int chunk = n > (16u << 20) ? (int)(16u << 20) : (int)n;
        int r = recv(s, p, chunk, 0);
        if (r <= 0) return false;
        p += r;
        n -= (size_t)r;
    }
    return true;
}

static void set_sock_opts(SOCKET s, int bufsz) {
    int one = 1;
    setsockopt(s, IPPROTO_TCP, TCP_NODELAY, (const char *)&one, sizeof(one));
    setsockopt(s, SOL_SOCKET, SO_SNDBUF, (const char *)&bufsz, sizeof(bufsz));
    setsockopt(s, SOL_SOCKET, SO_RCVBUF, (const char *)&bufsz, sizeof(bufsz));
}

static void ensure_dir_recursive(const char *path) {
    char tmp[MAX_PATH];
    size_t len = strlen(path);
    if (!len || len >= MAX_PATH) return;
    memcpy(tmp, path, len + 1);
    for (char *p = tmp + 3; *p; p++) {
        if (*p == '\\' || *p == '/') {
            char c = *p;
            *p = '\0';
            CreateDirectoryA(tmp, NULL);
            *p = c;
        }
    }
    CreateDirectoryA(tmp, NULL);
}

static bool find_newest_file(const char *dir_pattern, const char *rel_file, char *out, size_t out_sz) {
    WIN32_FIND_DATAA fd;
    HANDLE h = FindFirstFileA(dir_pattern, &fd);
    if (h == INVALID_HANDLE_VALUE) return false;
    char dir_base[MAX_PATH];
    strncpy(dir_base, dir_pattern, sizeof(dir_base) - 1);
    dir_base[sizeof(dir_base) - 1] = '\0';
    char *sl = strrchr(dir_base, '\\');
    if (!sl) { FindClose(h); return false; }
    *sl = '\0';
    FILETIME best_ft = {0, 0};
    bool found = false;
    do {
        if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) continue;
        char cand[MAX_PATH];
        snprintf(cand, sizeof(cand), "%s\\%s\\%s", dir_base, fd.cFileName, rel_file);
        DWORD attr = GetFileAttributesA(cand);
        if (attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY)) {
            if (!found || CompareFileTime(&fd.ftLastWriteTime, &best_ft) > 0) {
                best_ft = fd.ftLastWriteTime;
                strncpy(out, cand, out_sz - 1);
                out[out_sz - 1] = '\0';
                found = true;
            }
        }
    } while (FindNextFileA(h, &fd));
    FindClose(h);
    return found;
}

static bool find_dzn_icd(char *out, size_t out_sz) {
    // Query Windows AppModel package path for Microsoft.D3DMappingLayers (WindowsApps is ACL-restricted for wildcards).
    typedef LONG (WINAPI *PFN_FindPackagesByPackageFamily)(PCWSTR, UINT32, UINT32*, PWSTR*, UINT32*, WCHAR*, UINT32*);
    typedef LONG (WINAPI *PFN_GetPackagePathByFullName)(PCWSTR, UINT32*, PWSTR);
    HMODULE k32 = GetModuleHandleA("kernel32.dll");
    if (!k32) return false;
    PFN_FindPackagesByPackageFamily fnFind = (PFN_FindPackagesByPackageFamily)(void *)GetProcAddress(k32, "FindPackagesByPackageFamily");
    PFN_GetPackagePathByFullName fnPath = (PFN_GetPackagePathByFullName)(void *)GetProcAddress(k32, "GetPackagePathByFullName");
    if (!fnFind || !fnPath) return false;
    const WCHAR *fam = L"Microsoft.D3DMappingLayers_8wekyb3d8bbwe";
    UINT32 count = 0, bufLen = 0;
    LONG rc = fnFind(fam, 0x00000010u /* PACKAGE_FILTER_HEAD */, &count, NULL, &bufLen, NULL, NULL);
    if (rc != ERROR_INSUFFICIENT_BUFFER || count == 0 || count > 16 || bufLen > 4096) return false;
    PWSTR *names = (PWSTR *)calloc(count, sizeof(PWSTR));
    WCHAR *buf = (WCHAR *)calloc(bufLen + 1, sizeof(WCHAR));
    if (!names || !buf) { free(names); free(buf); return false; }
    rc = fnFind(fam, 0x00000010u, &count, names, &bufLen, buf, NULL);
    bool found = false;
    if (rc == ERROR_SUCCESS && count > 0) {
        WCHAR pkgPath[MAX_PATH];
        UINT32 plen = MAX_PATH;
        if (fnPath(names[0], &plen, pkgPath) == ERROR_SUCCESS) {
            char pkgA[MAX_PATH];
            if (WideCharToMultiByte(CP_ACP, 0, pkgPath, -1, pkgA, sizeof(pkgA), NULL, NULL) > 0) {
                snprintf(out, out_sz, "%s\\dzn_icd.arm64.json", pkgA);
                DWORD attr = GetFileAttributesA(out);
                if (attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY)) found = true;
            }
        }
    }
    free(names);
    free(buf);
    return found;
}

static const char *resolve_icd(const char *arg) {
    // Default "auto" prefers dzn (Vulkan-on-D3D12 over Adreno X1-85): verified 0 crashes & 100% non-zero frames,
    // unlike raw qcvkarm64xum.dll v31.0.178.0 which AV-crashes (0xc0000005) and returns zeroed RGBA16Float frames.
    if (!arg || arg[0] == '\0' || _stricmp(arg, "auto") == 0) arg = "dzn";
    if (_stricmp(arg, "null") == 0) return NULL;
    if (_stricmp(arg, "dzn") == 0) {
        if (find_dzn_icd(g_icd_buf, sizeof(g_icd_buf))) return g_icd_buf;
        if (find_newest_file("C:\\Program Files\\WindowsApps\\Microsoft.D3DMappingLayers_*_arm64_*", "dzn_icd.arm64.json", g_icd_buf, sizeof(g_icd_buf)))
            return g_icd_buf;
        // Fallback to native qcvk only if D3DMappingLayers isn't installed.
        if (find_newest_file("C:\\Windows\\System32\\DriverStore\\FileRepository\\qcdx8380.inf_arm64_*", "qcvk_icd_arm64x.json", g_icd_buf, sizeof(g_icd_buf)))
            return g_icd_buf;
        return NULL;
    }
    if (_stricmp(arg, "qcvk") == 0) {
        if (find_newest_file("C:\\Windows\\System32\\DriverStore\\FileRepository\\qcdx8380.inf_arm64_*", "qcvk_icd_arm64x.json", g_icd_buf, sizeof(g_icd_buf)))
            return g_icd_buf;
        return NULL;
    }
    return arg;
}

static const char *resolve_cache(const char *arg) {
    if (arg && arg[0]) {
        strncpy(g_cache_buf, arg, sizeof(g_cache_buf) - 1);
        g_cache_buf[sizeof(g_cache_buf) - 1] = '\0';
    } else {
        const char *sub = (g_icd && (strstr(g_icd, "dzn") || strstr(g_icd, "DZN"))) ? "dzn"
                        : (g_icd && (strstr(g_icd, "qcvk") || strstr(g_icd, "QCVK"))) ? "qcvk"
                        : "default";
        const char *la = getenv("LOCALAPPDATA");
        if (la && la[0]) {
            snprintf(g_cache_buf, sizeof(g_cache_buf), "%s\\SnapdragonMacOSVM\\m2v-cache\\%s", la, sub);
        } else {
            snprintf(g_cache_buf, sizeof(g_cache_buf), "C:\\Temp\\m2v-cache\\%s", sub);
        }
    }
    ensure_dir_recursive(g_cache_buf);
    return g_cache_buf;
}

static uint8_t rbuf[1 << 20];
static size_t rpos = 0, rlen = 0;

static void rd(void *p, size_t n) {
    while (n) {
        if (rpos < rlen) {
            size_t k = rlen - rpos < n ? rlen - rpos : n;
            memcpy(p, rbuf + rpos, k);
            rpos += k;
            p = (char *)p + k;
            n -= k;
            continue;
        }
        int want = (int)(n >= sizeof(rbuf) ? (n > (16u << 20) ? (16u << 20) : n) : sizeof(rbuf));
        int r = recv(g_fd, n >= sizeof(rbuf) ? (char *)p : (char *)rbuf, want, 0);
        if (r <= 0) ExitProcess(0);
        st_bytes += (unsigned long)r;
        if (n >= sizeof(rbuf)) {
            p = (char *)p + r;
            n -= (size_t)r;
        } else {
            rpos = 0;
            rlen = (size_t)r;
        }
    }
}

static void answer2(uint64_t req, const void *a, uint64_t an, const void *b, uint64_t bn) {
    struct xr_ans h = { req, an + bn };
    pthread_mutex_lock(&wr_mu);
    if (an + bn <= 65536) {
        uint8_t stack[sizeof(h) + 65536];
        memcpy(stack, &h, sizeof(h));
        if (an) memcpy(stack + sizeof(h), a, (size_t)an);
        if (bn) memcpy(stack + sizeof(h) + (size_t)an, b, (size_t)bn);
        if (!send_all(g_fd, stack, sizeof(h) + (size_t)(an + bn))) {
            pthread_mutex_unlock(&wr_mu);
            ExitProcess(0);
        }
    } else if (!send_all(g_fd, &h, sizeof(h)) ||
               (an && !send_all(g_fd, a, (size_t)an)) ||
               (bn && !send_all(g_fd, b, (size_t)bn))) {
        pthread_mutex_unlock(&wr_mu);
        ExitProcess(0);
    }
    st_answers++;
    pthread_mutex_unlock(&wr_mu);
}

static void sv_answer(uint64_t req, const void *p, uint64_t n) { answer2(req, p, n, NULL, 0); }
static void sv_answer_u64(uint64_t req, uint64_t v) { sv_answer(req, &v, 8); }

static uint8_t *sv_end = NULL;
static bool sv_bad = false;
static uint8_t sv_zero[4096];

static uint64_t sv_left(uint8_t *m) { return (uint64_t)(sv_end - m); }
static void *sv_blob(uint8_t **m, uint64_t n) {
    uint64_t padded = (n + 7) & ~7ull;
    if (n > sv_left(*m)) { sv_bad = true; return n <= sizeof(sv_zero) ? sv_zero : NULL; }
    void *p = *m;
    *m += padded <= sv_left(*m) ? padded : n;
    return p;
}
static uint64_t sv_u64(uint8_t **m) {
    uint64_t v = 0;
    if (sv_left(*m) < 8) { sv_bad = true; return 0; }
    memcpy(&v, *m, 8);
    *m += 8;
    return v;
}
static double sv_f64(uint8_t **m) {
    double v = 0;
    if (sv_left(*m) < 8) { sv_bad = true; return 0; }
    memcpy(&v, *m, 8);
    *m += 8;
    return v;
}
static const char *sv_str(uint8_t **m) {
    uint64_t n = sv_u64(m);
    if (n == ~0ull || sv_bad) return NULL;
    if (!n || n > sv_left(*m) || (*m)[n - 1]) { sv_bad = true; return ""; }
    return (const char *)sv_blob(m, n);
}
static uint64_t sv_count(uint8_t **m, uint64_t each) {
    uint64_t n = sv_u64(m);
    if (n > sv_left(*m) / each) { sv_bad = true; return 0; }
    return n;
}
static void *sv_obj(uint64_t id) { return id < nobj ? obj[id] : NULL; }

enum { SV_MAX_ID = 1 << 24 };
static void sv_set(uint64_t id, void *p) {
    if (id >= SV_MAX_ID) {
        if (p) logf_line("[%lu] object id %llu\n", (unsigned long)GetCurrentProcessId(), (unsigned long long)id);
        return;
    }
    if (id >= nobj) {
        size_t n = nobj ? nobj : 4096;
        while (n <= id) n *= 2;
        obj = (void **)realloc(obj, n * sizeof(*obj));
        sbufs = (struct sbuf **)realloc(sbufs, n * sizeof(*sbufs));
        sargs = (struct sarg *)realloc(sargs, n * sizeof(*sargs));
        memset(obj + nobj, 0, (n - nobj) * sizeof(*obj));
        memset(sbufs + nobj, 0, (n - nobj) * sizeof(*sbufs));
        memset(sargs + nobj, 0, (n - nobj) * sizeof(*sargs));
        nobj = n;
    }
    obj[id] = p;
}

static void sv_fail(uint32_t op) {
    if (st_fail++ < 200) logf_line("[%lu] %s failed: %s\n", (unsigned long)GetCurrentProcessId(), op_names[op], xm2v_last_error());
}
static void sv_short(uint32_t op) {
    if (st_fail++ < 200) logf_line("[%lu] %s: short message\n", (unsigned long)GetCurrentProcessId(), op_names[op]);
}
static void sv_null(uint32_t op, int arg) {
    if (st_fail++ < 200) logf_line("[%lu] %s: arg %d is null\n", (unsigned long)GetCurrentProcessId(), op_names[op], arg);
}

static uint64_t pages(uint64_t len) { return (len + XR_PAGE - 1) / XR_PAGE; }
static uint64_t page_len(const struct sbuf *b, uint64_t p) {
    uint64_t o = p * XR_PAGE;
    return b->len - o < XR_PAGE ? b->len - o : XR_PAGE;
}
static void sbuf_unref(struct sbuf *b) {
    if (--b->refs > 0) return;
    if (b->released) {
        xm2v_buffer_release(b->buf);
        free(b->hash);
        free(b);
    }
}

static void changed_pages(uint64_t id, struct sbuf *b, uint8_t **out, size_t *n, size_t *cap) {
    if (!b->mem) return;
    for (uint64_t i = 0, np = pages(b->len); i < np; i++) {
        uint64_t l = page_len(b, i), hsh = xr_hash(b->mem + i * XR_PAGE, l);
        if (hsh == b->hash[i]) continue;
        b->hash[i] = hsh;
        size_t need = 24 + (size_t)((l + 7) & ~7ull);
        if (*n + need > *cap) {
            *cap = (*cap + need) * 2;
            *out = (uint8_t *)realloc(*out, *cap);
        }
        uint64_t rec[3] = { id, i * XR_PAGE, l };
        memcpy(*out + *n, rec, 24);
        memcpy(*out + *n + 24, b->mem + i * XR_PAGE, (size_t)l);
        if (l & 7) memset(*out + *n + 24 + l, 0, (size_t)(-l & 7));
        *n += need;
    }
}

static void answer_status(uint64_t req, Xm2vCommandBuffer *cb, uint64_t *ids, struct sbuf **bufs, uint64_t nb, bool waited) {
    uint64_t head[2 + 32] = { xm2v_command_buffer_status(cb), 0 };
    if (head[0] == 5) {
        char *e = (char *)(head + 2);
        size_t l = xm2v_command_buffer_error(cb, e, 250);
        head[1] = l < 249 ? l : 249;
        logf_line("[%lu] CB ERROR (waited=%d): %.*s\n",
                  (unsigned long)GetCurrentProcessId(), waited ? 1 : 0, (int)head[1], e);
    } else if (g_trace && (waited || head[0] >= 4) && g_trace_cb < 60) {
        g_trace_cb++;
        logf_line("[%lu] TRACE cb_status waited=%d status=%llu nb=%llu\n",
                  (unsigned long)GetCurrentProcessId(), waited ? 1 : 0,
                  (unsigned long long)head[0], (unsigned long long)nb);
    }
    uint8_t *out = NULL;
    size_t n = 0, cap = 0;
    pthread_mutex_lock(&buf_mu);
    for (uint64_t i = 0; i < nb; i++) {
        if (!bufs[i]->released && (waited || head[0] >= 4)) changed_pages(ids[i], bufs[i], &out, &n, &cap);
        sbuf_unref(bufs[i]);
    }
    pthread_mutex_unlock(&buf_mu);
    answer2(req, head, 16 + ((head[1] + 7) & ~7ull), out, n);
    free(out);
}

struct wait_job {
    uint64_t req, timeout, nb, *ids;
    struct sbuf **bufs;
    Xm2vCommandBuffer *cb;
    const Xm2vSharedEvent *ev;
    uint64_t value;
};

static void *wait_thread(void *p) {
    struct wait_job *j = (struct wait_job *)p;
    if (j->cb) {
        xm2v_command_buffer_wait_until_completed(j->cb, j->timeout);
        answer_status(j->req, j->cb, j->ids, j->bufs, j->nb, true);
    } else {
        sv_answer_u64(j->req, xm2v_shared_event_wait_until(j->ev, j->value, j->timeout));
    }
    free(j->ids);
    free(j->bufs);
    free(j);
    return NULL;
}

static void start_wait(struct wait_job *j) {
    pthread_t t;
    pthread_attr_t a;
    pthread_attr_init(&a);
    pthread_attr_setstacksize(&a, 256 << 10);
    pthread_attr_setdetachstate(&a, PTHREAD_CREATE_DETACHED);
    if (pthread_create(&t, &a, wait_thread, j)) wait_thread(j);
    pthread_attr_destroy(&a);
}

static void notified(void *ctx, uint64_t value) {
    uint64_t d[2] = { (uint64_t)(uintptr_t)ctx, value };
    sv_answer(XR_CALLBACK, d, sizeof(d));
}

static Xm2vFunction **fn_list(uint8_t **m, uint32_t *n) {
    *n = (uint32_t)sv_count(m, 8);
    Xm2vFunction **f = (Xm2vFunction **)calloc((size_t)*n + 1, sizeof(*f));
    for (uint32_t i = 0; i < *n; i++) f[i] = (Xm2vFunction *)sv_obj(sv_u64(m));
    return f;
}

static void *stats_thread(void *unused) {
    (void)unused;
    for (;;) {
        Sleep(10000);
        logf_line("[%lu] %lu msgs, %lu bytes in, %lu answers\n", (unsigned long)GetCurrentProcessId(), st_msgs, st_bytes, st_answers);
        st_msgs = st_bytes = st_answers = st_changed = st_whole = 0;
    }
    return NULL;
}

static void serve(void) {
    size_t cap = 1 << 20;
    uint8_t *msg = (uint8_t *)_aligned_malloc(cap, 64);
    if (!msg) ExitProcess(1);
    if (stats) {
        pthread_t t;
        pthread_create(&t, NULL, stats_thread, NULL);
    }
    for (;;) {
        struct xr_hdr h;
        rd(&h, sizeof(h));
        if (h.len > XR_MAX_MSG) {
            logf_line("[%lu] bad msg len %llu\n", (unsigned long)GetCurrentProcessId(), (unsigned long long)h.len);
            ExitProcess(1);
        }
        if (h.len + 16 > cap) {
            _aligned_free(msg);
            cap = (size_t)((h.len + 4096 + 63) & ~63ull);
            msg = (uint8_t *)_aligned_malloc(cap, 64);
            if (!msg) ExitProcess(1);
        }
        rd(msg, (size_t)h.len);
        memset(msg + h.len, 0, 8);
        uint8_t *m = msg, *end = msg + h.len;
        sv_end = end;
        sv_bad = false;
        st_msgs++;
        if (h.op < OP_COUNT) st_op[h.op]++;
        if (g_trace) {
            if (h.op == OP_xm2v_texture_new && h.len >= 16 + sizeof(Xm2vTextureDesc) && g_trace_tex < 60) {
                uint64_t tid = 0, did = 0;
                Xm2vTextureDesc td;
                memcpy(&tid, msg, 8);
                memcpy(&did, msg + 8, 8);
                memcpy(&td, msg + 16, sizeof(td));
                if (td.width >= 640 && td.height >= 480) {
                    g_trace_tex++;
                    logf_line("[%lu] TRACE tex_new id=%llu dev=%llu fmt=%llu (%llux%llu) opts=0x%llx usage=0x%llx swz=0x%x\n",
                              (unsigned long)GetCurrentProcessId(),
                              (unsigned long long)tid, (unsigned long long)did,
                              (unsigned long long)td.pixel_format,
                              (unsigned long long)td.width, (unsigned long long)td.height,
                              (unsigned long long)td.resource_options,
                              (unsigned long long)td.usage, td.swizzle);
                }
            } else if (h.op == OP_xm2v_render_encoder_set_scissor && h.len >= 40 && g_last_enc_logged && g_trace_sc < 60) {
                uint64_t a[5];
                memcpy(a, msg, 40);
                if (a[0] == g_last_enc_id) {
                    g_trace_sc++;
                    logf_line("[%lu] TRACE set_scissor enc=%llu (%llu,%llu,%llu,%llu)\n",
                              (unsigned long)GetCurrentProcessId(),
                              (unsigned long long)a[0], (unsigned long long)a[1],
                              (unsigned long long)a[2], (unsigned long long)a[3],
                              (unsigned long long)a[4]);
                }
            } else if (h.op == OP_xm2v_render_encoder_draw_primitives ||
                       h.op == OP_xm2v_render_encoder_draw_indexed_primitives ||
                       h.op == OP_xm2v_render_encoder_draw_primitives_indirect ||
                       h.op == OP_xm2v_render_encoder_draw_indexed_primitives_indirect) {
                g_enc_draws++;
            } else if (h.op == OP_xm2v_render_encoder_end && h.len >= 8) {
                uint64_t eid = 0;
                memcpy(&eid, msg, 8);
                if (g_last_enc_logged && eid == g_last_enc_id) {
                    logf_line("[%lu] TRACE render_end enc=%llu draws=%lu\n",
                              (unsigned long)GetCurrentProcessId(),
                              (unsigned long long)eid, g_enc_draws);
                    g_last_enc_logged = false;
                }
                g_enc_draws = 0;
            }
        }
        switch (h.op) {
        case OP_xm2v_device_open: {
            uint64_t nid = sv_u64(&m), ver = sv_u64(&m);
            void *d = (ver == XR_VERSION && !sv_bad) ? xm2v_device_open(g_loader, g_icd, g_cache) : NULL;
            if (!d) {
                logf_line("[%lu] device_open FAILED (ver %lu, icd=%s): %s\n",
                          (unsigned long)GetCurrentProcessId(), (unsigned long)ver,
                          g_icd ? g_icd : "<auto>", ver == XR_VERSION ? xm2v_last_error() : "version");
            } else {
                char dname[256] = {0};
                xm2v_device_name((Xm2vDevice *)d, dname, sizeof(dname));
                logf_line("[%lu] GPU READY: %s (icd=%s)\n",
                          (unsigned long)GetCurrentProcessId(), dname, g_icd ? g_icd : "<auto>");
            }
            sv_set(nid, d);
            sv_answer_u64(h.req, d != NULL);
            break;
        }
        case OP_xm2v_last_error: {
            const char *e = xm2v_last_error();
            sv_answer(h.req, e, e ? strlen(e) : 0);
            break;
        }
        case OP_xm2v_device_name:
        case OP_xm2v_library_function_name_at:
        case OP_xm2v_library_extern_function_name_at: {
            void *o = sv_obj(sv_u64(&m));
            uint64_t i = sv_u64(&m);
            char s[1024];
            size_t l = 0;
            if (o) {
                l = (h.op == OP_xm2v_device_name) ? xm2v_device_name((Xm2vDevice *)o, s, sizeof(s))
                  : (h.op == OP_xm2v_library_function_name_at) ? xm2v_library_function_name_at((Xm2vLibrary *)o, (size_t)i, s, sizeof(s))
                  : xm2v_library_extern_function_name_at((Xm2vLibrary *)o, (size_t)i, s, sizeof(s));
            }
            sv_answer(h.req, s, l < sizeof(s) ? l : sizeof(s) - 1);
            break;
        }
        case OP_xm2v_device_max_threads_per_threadgroup: {
            uint64_t r[4] = {0};
            void *o = sv_obj(sv_u64(&m));
            r[0] = o && xm2v_device_max_threads_per_threadgroup((Xm2vDevice *)o, r + 1);
            sv_answer(h.req, r, sizeof(r));
            break;
        }
        case OP_xm2v_pixel_format_is_ycbcr:
            sv_answer_u64(h.req, xm2v_pixel_format_is_ycbcr(sv_u64(&m)));
            break;
        case OP_xm2v_buffer_gpu_address: {
            void *o = sv_obj(sv_u64(&m));
            sv_answer_u64(h.req, o ? xm2v_buffer_gpu_address((Xm2vBuffer *)o) : 0);
            break;
        }
        case OP_xm2v_texture_gpu_resource_id: {
            void *o = sv_obj(sv_u64(&m));
            sv_answer_u64(h.req, o ? xm2v_texture_gpu_resource_id((Xm2vTexture *)o) : 0);
            break;
        }
        case OP_xm2v_sampler_gpu_resource_id: {
            void *o = sv_obj(sv_u64(&m));
            sv_answer_u64(h.req, o ? xm2v_sampler_gpu_resource_id((Xm2vSampler *)o) : 0);
            break;
        }
        case OP_xm2v_buffer_new: {
            uint64_t nid = sv_u64(&m), dev = sv_u64(&m), len = sv_u64(&m), opts = sv_u64(&m), aligned = sv_u64(&m), has = sv_u64(&m);
            void *d = sv_obj(dev);
            if (has && sv_left(m) < len) sv_bad = true;
            Xm2vBuffer *b = (!d || sv_bad || nid >= SV_MAX_ID) ? NULL
                : aligned ? xm2v_buffer_new_page_aligned((Xm2vDevice *)d, (size_t)len, opts, has ? m : NULL)
                          : xm2v_buffer_new((Xm2vDevice *)d, (size_t)len, opts, has ? m : NULL);
            sv_set(nid, b);
            if (!b) { sv_fail(h.op); break; }
            struct sbuf *s = (struct sbuf *)calloc(1, sizeof(*s));
            s->buf = b;
            s->len = len;
            s->opts = opts;
            s->refs = 1;
            s->mem = ((opts >> 4) & 15) == 2 ? NULL : (uint8_t *)xm2v_buffer_contents(b);
            if (s->mem) {
                if (!has) memset(s->mem, 0, (size_t)len);
                s->hash = (uint64_t *)malloc((size_t)(pages(len) * 8));
                for (uint64_t i = 0, np = pages(len); i < np; i++) s->hash[i] = xr_hash(s->mem + i * XR_PAGE, page_len(s, i));
            }
            sbufs[nid] = s;
            break;
        }
        case OP_xm2v_buffer_release: {
            uint64_t id = sv_u64(&m);
            struct sbuf *s = id < nobj ? sbufs[id] : NULL;
            if (!s) break;
            pthread_mutex_lock(&buf_mu);
            s->released = true;
            sbuf_unref(s);
            pthread_mutex_unlock(&buf_mu);
            sbufs[id] = NULL;
            sv_set(id, NULL);
            break;
        }
        case OP_BUFFER_WRITE: {
            uint64_t id = sv_u64(&m), off = sv_u64(&m), len = sv_u64(&m);
            struct sbuf *s = id < nobj ? sbufs[id] : NULL;
            if (sv_bad || !s || !s->mem || off > s->len || len > s->len - off || sv_left(m) < len) {
                sv_null(h.op, 0);
                break;
            }
            pthread_mutex_lock(&buf_mu);
            memcpy(s->mem + off, m, (size_t)len);
            for (uint64_t p = off / XR_PAGE; p * XR_PAGE < off + len; p++) s->hash[p] = xr_hash(s->mem + p * XR_PAGE, page_len(s, p));
            pthread_mutex_unlock(&buf_mu);
            if (((s->opts >> 4) & 15) == 1) xm2v_buffer_did_modify_range(s->buf, (size_t)off, (size_t)len);
            break;
        }
        case OP_xm2v_texture_replace_region: {
            uint64_t *a = (uint64_t *)sv_blob(&m, 104);
            void *t = sv_bad ? NULL : sv_obj(a[0]);
            struct xr_lay L;
            if (!t || !xr_layout(&L, a[9], a[10], a[5], a[6], a[11], a[12]) || sv_left(m) < L.packed) {
                sv_null(h.op, 0);
                break;
            }
            uint8_t *mem = (L.mem == L.packed && xr_lay_dense(&L)) ? m : (uint8_t *)calloc(1, (size_t)L.mem + 8);
            if (!mem) { sv_null(h.op, 0); break; }
            if (mem != m) xr_lay_unpack(&L, mem, m);
            if (g_trace && a[4] >= 640 && a[5] >= 480 && g_trace_rep < 40) {
                g_trace_rep++;
                uint64_t nz = count_nz64(mem, L.mem);
                logf_line("[%lu] TRACE replace_region tex=%llu (%llux%llu) bpr=%llu packed=%llu nz64=%llu/%llu\n",
                          (unsigned long)GetCurrentProcessId(),
                          (unsigned long long)a[0], (unsigned long long)a[4], (unsigned long long)a[5],
                          (unsigned long long)a[9], (unsigned long long)L.packed,
                          (unsigned long long)nz, (unsigned long long)(L.mem / 8));
            }
            if (!xm2v_texture_replace_region((Xm2vTexture *)t, a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], mem, (size_t)a[9], (size_t)a[10]))
                sv_fail(h.op);
            if (mem != m) free(mem);
            break;
        }
        case OP_xm2v_texture_get_bytes: {
            uint64_t *a = (uint64_t *)sv_blob(&m, 104);
            void *t = sv_bad ? NULL : sv_obj(a[0]);
            uint64_t ok = 0;
            struct xr_lay L;
            uint8_t *px = (t && xr_layout(&L, a[1], a[2], a[7], a[8], a[11], a[12])) ? (uint8_t *)malloc((size_t)L.mem + 8) : NULL;
            if (px) ok = xm2v_texture_get_bytes((Xm2vTexture *)t, px, (size_t)a[1], (size_t)a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10]);
            if (g_trace && a[6] >= 640 && a[7] >= 480 && g_trace_get < 40) {
                g_trace_get++;
                uint64_t nz = (px && ok) ? count_nz64(px, L.mem) : 0;
                logf_line("[%lu] TRACE get_bytes tex=%llu (%llux%llu) bpr=%llu ok=%llu nz64=%llu/%llu sent=%llu\n",
                          (unsigned long)GetCurrentProcessId(),
                          (unsigned long long)a[0], (unsigned long long)a[6], (unsigned long long)a[7],
                          (unsigned long long)a[1], (unsigned long long)ok,
                          (unsigned long long)nz, (unsigned long long)(L.mem / 8),
                          (unsigned long long)(ok ? L.packed : 0));
            }
            if (!ok) sv_fail(h.op);
            else if (L.rowlen) xr_lay_pack(&L, px, px);
            answer2(h.req, &ok, 8, px, ok ? L.packed : 0);
            free(px);
            break;
        }
        case OP_GET_BYTES_CHANGED: {
            uint64_t *a = (uint64_t *)sv_blob(&m, 104);
            void *t = sv_bad ? NULL : sv_obj(a[0]);
            uint64_t ok = 0;
            struct xr_lay L;
            static uint8_t *px = NULL, *out = NULL;
            static uint64_t bcap = 0;
            if (!t || !xr_layout(&L, a[1], a[2], a[7], a[8], a[11], a[12]) || !L.packed || sv_left(m) < (L.packed + XR_PAGE - 1) / XR_PAGE * 8) {
                sv_null(h.op, 0);
                sv_answer(h.req, &ok, 8);
                break;
            }
            uint64_t n = L.packed, np = (n + XR_PAGE - 1) / XR_PAGE;
            if (L.mem > bcap) {
                free(px);
                free(out);
                bcap = L.mem;
                px = (uint8_t *)malloc((size_t)bcap + 8);
                out = (uint8_t *)malloc((size_t)(bcap + (bcap / XR_PAGE + 1) * 24 + 64));
            }
            if (px && out) ok = xm2v_texture_get_bytes((Xm2vTexture *)t, px, (size_t)a[1], (size_t)a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10]);
            uint64_t tr_nz = 0;
            bool tr_do = g_trace && a[6] >= 640 && a[7] >= 480 && g_trace_chg < 40;
            if (tr_do) {
                g_trace_chg++;
                if (px && ok) tr_nz = count_nz64(px, L.mem);
            }
            if (!ok) {
                if (tr_do) {
                    logf_line("[%lu] TRACE get_changed tex=%llu (%llux%llu) bpr=%llu ok=0 nz64=0/%llu sent=0\n",
                              (unsigned long)GetCurrentProcessId(),
                              (unsigned long long)a[0], (unsigned long long)a[6], (unsigned long long)a[7],
                              (unsigned long long)a[1], (unsigned long long)(L.mem / 8));
                }
                sv_fail(h.op); sv_answer(h.req, &ok, 8); break;
            }
            if (L.rowlen) xr_lay_pack(&L, px, px);
            uint64_t on = 0, run = ~0ull;
            const uint64_t *have = (const uint64_t *)m;
            for (uint64_t i = 0; i <= np; i++) {
                uint64_t l = i < np ? (n - i * XR_PAGE < XR_PAGE ? n - i * XR_PAGE : XR_PAGE) : 0;
                if (i < np && xr_hash(px + i * XR_PAGE, l) != have[i]) {
                    if (run == ~0ull) run = i;
                    continue;
                }
                if (run == ~0ull) continue;
                uint64_t rec[2] = { run * XR_PAGE, (i < np ? i * XR_PAGE : n) - run * XR_PAGE };
                memcpy(out + on, rec, 16);
                memcpy(out + on + 16, px + rec[0], (size_t)rec[1]);
                if (rec[1] & 7) memset(out + on + 16 + rec[1], 0, (size_t)(-rec[1] & 7));
                on += 16 + ((rec[1] + 7) & ~7ull);
                run = ~0ull;
            }
            if (tr_do) {
                logf_line("[%lu] TRACE get_changed tex=%llu (%llux%llu) bpr=%llu ok=1 nz64=%llu/%llu sent=%llu\n",
                          (unsigned long)GetCurrentProcessId(),
                          (unsigned long long)a[0], (unsigned long long)a[6], (unsigned long long)a[7],
                          (unsigned long long)a[1], (unsigned long long)tr_nz,
                          (unsigned long long)(L.mem / 8), (unsigned long long)on);
            }
            st_changed += (unsigned long)on;
            st_whole += (unsigned long)n;
            answer2(h.req, &ok, 8, out, on);
            break;
        }
        case OP_xm2v_library_new_with_data: {
            uint64_t nid = sv_u64(&m);
            void *d = sv_obj(sv_u64(&m));
            void *l = (d && !sv_bad) ? xm2v_library_new_with_data((Xm2vDevice *)d, m, (size_t)sv_left(m)) : NULL;
            sv_set(nid, l);
            if (!l) sv_fail(h.op);
            sv_answer_u64(h.req, l != NULL);
            break;
        }
        case OP_xm2v_library_new_function_with_descriptor: {
            uint64_t nid = sv_u64(&m);
            void *lib = sv_obj(sv_u64(&m));
            uint64_t variant = sv_u64(&m), options = sv_u64(&m), count = sv_count(&m, 32);
            const char *name = sv_str(&m), *special = sv_str(&m);
            Xm2vConstant *c = (Xm2vConstant *)calloc((size_t)count + 1, sizeof(*c));
            for (uint64_t i = 0; i < count; i++) {
                c[i].data_type = (uint32_t)sv_u64(&m);
                c[i].index = (uint32_t)sv_u64(&m);
                c[i].name = sv_str(&m);
                c[i].length = (size_t)sv_u64(&m);
                c[i].bytes = sv_blob(&m, c[i].length);
                if (!c[i].bytes) sv_bad = true;
            }
            void *f = (!lib || sv_bad) ? NULL
                : variant == 0 ? xm2v_library_new_function_specialized((Xm2vLibrary *)lib, name, c, (size_t)count)
                : variant == 1 ? xm2v_library_new_function_specialized_zero_rest((Xm2vLibrary *)lib, name, c, (size_t)count)
                : xm2v_library_new_function_with_descriptor((Xm2vLibrary *)lib, name, special, c, (size_t)count, options);
            free(c);
            sv_set(nid, f);
            if (!f) sv_fail(h.op);
            sv_answer_u64(h.req, f != NULL);
            break;
        }
        case OP_xm2v_compute_pipeline_new_with_linked: {
            uint64_t nid = sv_u64(&m);
            void *d = sv_obj(sv_u64(&m)), *fn = sv_obj(sv_u64(&m));
            uint32_t nl, np;
            Xm2vFunction **l = fn_list(&m, &nl), **p = fn_list(&m, &np);
            void *o = (d && fn && !sv_bad) ? xm2v_compute_pipeline_new_with_linked((Xm2vDevice *)d, (Xm2vFunction *)fn, l, nl, p, np) : NULL;
            free(l);
            free(p);
            sv_set(nid, o);
            if (!o) sv_fail(h.op);
            sv_answer_u64(h.req, o != NULL);
            break;
        }
        case OP_xm2v_render_pipeline_new: {
            uint64_t nid = sv_u64(&m);
            void *d = sv_obj(sv_u64(&m));
            Xm2vRenderPipelineDesc *pd = (Xm2vRenderPipelineDesc *)sv_blob(&m, sizeof(*pd));
            if (sv_bad) { sv_short(h.op); sv_set(nid, NULL); sv_answer_u64(h.req, 0); break; }
            pd->vertex_function = (Xm2vFunction *)sv_obj(sv_u64(&m));
            pd->fragment_function = (Xm2vFunction *)sv_obj(sv_u64(&m));
            Xm2vFunction **l0 = fn_list(&m, &pd->vertex_linked_function_count);
            Xm2vFunction **l1 = fn_list(&m, &pd->vertex_private_linked_function_count);
            Xm2vFunction **l2 = fn_list(&m, &pd->fragment_linked_function_count);
            Xm2vFunction **l3 = fn_list(&m, &pd->fragment_private_linked_function_count);
            pd->vertex_linked_functions = l0;
            pd->vertex_private_linked_functions = l1;
            pd->fragment_linked_functions = l2;
            pd->fragment_private_linked_functions = l3;
            pd->vertex_attribute_count = (uint32_t)sv_count(&m, sizeof(Xm2vVertexAttribute));
            pd->vertex_attributes = pd->vertex_attribute_count ? (Xm2vVertexAttribute *)sv_blob(&m, pd->vertex_attribute_count * sizeof(Xm2vVertexAttribute)) : NULL;
            pd->vertex_layout_count = (uint32_t)sv_count(&m, sizeof(Xm2vVertexLayout));
            pd->vertex_layouts = pd->vertex_layout_count ? (Xm2vVertexLayout *)sv_blob(&m, pd->vertex_layout_count * sizeof(Xm2vVertexLayout)) : NULL;
            if (pd->color_attachment_count > 8) sv_bad = true;
            void *o = (d && !sv_bad) ? xm2v_render_pipeline_new((Xm2vDevice *)d, pd) : NULL;
            free(l0); free(l1); free(l2); free(l3);
            sv_set(nid, o);
            if (!o) sv_fail(h.op);
            sv_answer_u64(h.req, o != NULL);
            break;
        }
        case OP_xm2v_argument_encoder_set_argument_buffer:
        case OP_xm2v_argument_encoder_set_argument_buffer_array_element:
        case OP_xm2v_argument_encoder_set_buffer:
        case OP_xm2v_argument_encoder_set_texture:
        case OP_xm2v_argument_encoder_set_sampler:
        case OP_xm2v_argument_encoder_set_compute_pipeline:
        case OP_xm2v_argument_encoder_set_render_pipeline: {
            uint64_t eid = sv_u64(&m), a = sv_u64(&m), b = sv_u64(&m), c = sv_u64(&m), ok = 0;
            void *e = sv_obj(eid), *o = sv_obj(a);
            uint8_t *out = NULL;
            size_t n = 0;
            if (e && (o || !a) && !sv_bad) {
                uint64_t el = xm2v_argument_encoder_encoded_length((Xm2vArgumentEncoder *)e);
                if (h.op == OP_xm2v_argument_encoder_set_argument_buffer && o) { sargs[eid].buf_id = a; sargs[eid].base = b; }
                if (h.op == OP_xm2v_argument_encoder_set_argument_buffer_array_element && o) { sargs[eid].buf_id = a; sargs[eid].base = b + c * el; }
                struct sbuf *s = sargs[eid].buf_id < nobj ? sbufs[sargs[eid].buf_id] : NULL;
                uint64_t base = sargs[eid].base;
                bool span = s && s->mem && base + el <= s->len;
                uint8_t *before = span ? (uint8_t *)malloc((size_t)el + 1) : NULL;
                if (before) memcpy(before, s->mem + base, (size_t)el);
                switch (h.op) {
                case OP_xm2v_argument_encoder_set_argument_buffer: ok = xm2v_argument_encoder_set_argument_buffer((Xm2vArgumentEncoder *)e, (Xm2vBuffer *)o, (size_t)b); break;
                case OP_xm2v_argument_encoder_set_argument_buffer_array_element: ok = xm2v_argument_encoder_set_argument_buffer_array_element((Xm2vArgumentEncoder *)e, (Xm2vBuffer *)o, (size_t)b, (size_t)c); break;
                case OP_xm2v_argument_encoder_set_buffer: ok = xm2v_argument_encoder_set_buffer((Xm2vArgumentEncoder *)e, (Xm2vBuffer *)o, (size_t)b, (uint32_t)c); break;
                case OP_xm2v_argument_encoder_set_texture: ok = xm2v_argument_encoder_set_texture((Xm2vArgumentEncoder *)e, (Xm2vTexture *)o, (uint32_t)b); break;
                case OP_xm2v_argument_encoder_set_sampler: ok = xm2v_argument_encoder_set_sampler((Xm2vArgumentEncoder *)e, (Xm2vSampler *)o, (uint32_t)b); break;
                case OP_xm2v_argument_encoder_set_compute_pipeline: ok = xm2v_argument_encoder_set_compute_pipeline((Xm2vArgumentEncoder *)e, (Xm2vComputePipeline *)o, (uint32_t)b); break;
                default: ok = xm2v_argument_encoder_set_render_pipeline((Xm2vArgumentEncoder *)e, (Xm2vRenderPipeline *)o, (uint32_t)b); break;
                }
                if (before) {
                    out = (uint8_t *)malloc((size_t)el * 4 + 64);
                    for (uint64_t i = 0; i < el; ) {
                        if (before[i] == s->mem[base + i]) { i++; continue; }
                        uint64_t j = i;
                        while (j < el && (before[j] != s->mem[base + j] || (j + 8 < el && memcmp(before + j, s->mem + base + j, 8)))) j++;
                        uint64_t rec[3] = { sargs[eid].buf_id, base + i, j - i };
                        memcpy(out + n, rec, 24);
                        memcpy(out + n + 24, s->mem + base + i, (size_t)(j - i));
                        if ((j - i) & 7) memset(out + n + 24 + (j - i), 0, (size_t)(-(j - i) & 7));
                        n += 24 + (size_t)(((j - i) + 7) & ~7ull);
                        i = j;
                    }
                    free(before);
                }
            }
            if (!ok) sv_fail(h.op);
            answer2(h.req, &ok, 8, out, n);
            free(out);
            break;
        }
        case OP_xm2v_argument_encoder_constant_data: {
            uint64_t eid = sv_u64(&m), index = sv_u64(&m), r = 0;
            void *e = sv_obj(eid);
            struct sbuf *s = (e && sargs[eid].buf_id < nobj) ? sbufs[sargs[eid].buf_id] : NULL;
            uint8_t *p = (s && s->mem && !sv_bad) ? (uint8_t *)xm2v_argument_encoder_constant_data((Xm2vArgumentEncoder *)e, (uint32_t)index) : NULL;
            if (p && p >= s->mem && p < s->mem + s->len) r = (uint64_t)(p - s->mem) + 1;
            sv_answer_u64(h.req, r);
            break;
        }
        case OP_xm2v_command_buffer_new: {
            uint64_t nid = sv_u64(&m);
            void *q = sv_obj(sv_u64(&m));
            void *o = (q && !sv_bad) ? xm2v_command_buffer_new((Xm2vQueue *)q) : NULL;
            sv_set(nid, o);
            if (!o) sv_fail(h.op);
            break;
        }
        case OP_xm2v_command_buffer_release: {
            uint64_t id = sv_u64(&m);
            void *o = sv_obj(id);
            if (o) xm2v_command_buffer_release((Xm2vCommandBuffer *)o);
            sv_set(id, NULL);
            break;
        }
        case OP_xm2v_command_buffer_commit: {
            void *o = sv_obj(sv_u64(&m));
            if (!o) sv_null(h.op, 0);
            else if (!xm2v_command_buffer_commit((Xm2vCommandBuffer *)o)) sv_fail(h.op);
            break;
        }
        case OP_xm2v_command_buffer_status: {
            void *o = sv_obj(sv_u64(&m));
            uint64_t n = sv_count(&m, 8), nb = 0;
            if (!o || sv_bad) { uint64_t r[2] = { 5, 0 }; sv_answer(h.req, r, 16); break; }
            uint64_t *ids = (uint64_t *)malloc((size_t)(n + 1) * 8);
            struct sbuf **bufs = (struct sbuf **)malloc((size_t)(n + 1) * sizeof(*bufs));
            pthread_mutex_lock(&buf_mu);
            for (uint64_t i = 0; i < n; i++) {
                uint64_t id = sv_u64(&m);
                struct sbuf *b = id < nobj ? sbufs[id] : NULL;
                if (b && b->mem) { b->refs++; ids[nb] = id; bufs[nb++] = b; }
            }
            pthread_mutex_unlock(&buf_mu);
            answer_status(h.req, (Xm2vCommandBuffer *)o, ids, bufs, nb, false);
            free(ids); free(bufs);
            break;
        }
        case OP_xm2v_command_buffer_wait_until_completed: {
            struct wait_job *j = (struct wait_job *)calloc(1, sizeof(*j));
            j->req = h.req;
            j->cb = (Xm2vCommandBuffer *)sv_obj(sv_u64(&m));
            j->timeout = sv_u64(&m);
            uint64_t n = sv_count(&m, 8);
            if (!j->cb || sv_bad) { uint64_t r[2] = { 5, 0 }; sv_answer(h.req, r, 16); free(j); break; }
            j->ids = (uint64_t *)malloc((size_t)(n + 1) * 8);
            j->bufs = (struct sbuf **)malloc((size_t)(n + 1) * sizeof(*j->bufs));
            pthread_mutex_lock(&buf_mu);
            for (uint64_t i = 0; i < n; i++) {
                uint64_t id = sv_u64(&m);
                struct sbuf *s = id < nobj ? sbufs[id] : NULL;
                if (s && s->mem) { s->refs++; j->ids[j->nb] = id; j->bufs[j->nb++] = s; }
            }
            pthread_mutex_unlock(&buf_mu);
            start_wait(j);
            break;
        }
        case OP_xm2v_shared_event_wait_until: {
            struct wait_job *j = (struct wait_job *)calloc(1, sizeof(*j));
            j->req = h.req;
            j->ev = (const Xm2vSharedEvent *)sv_obj(sv_u64(&m));
            j->value = sv_u64(&m);
            j->timeout = sv_u64(&m);
            if (!j->ev || sv_bad) { sv_answer_u64(h.req, 0); free(j); break; }
            start_wait(j);
            break;
        }
        case OP_xm2v_shared_event_notify: {
            void *ev = sv_obj(sv_u64(&m));
            uint64_t value = sv_u64(&m), token = sv_u64(&m);
            if (!ev || sv_bad || !xm2v_shared_event_notify((Xm2vSharedEvent *)ev, value, notified, (void *)(uintptr_t)token))
                sv_fail(h.op);
            break;
        }
        case OP_xm2v_render_encoder_new: {
            uint64_t nid = sv_u64(&m);
            uint64_t cb_id = sv_u64(&m);
            void *cb = sv_obj(cb_id);
            Xm2vRenderPassDesc *d = (Xm2vRenderPassDesc *)sv_blob(&m, sizeof(*d));
            if (sv_bad) { sv_short(h.op); sv_set(nid, NULL); break; }
            uint64_t c0_id = 0, c0_res_id = 0;
            for (int i = 0; i < 10; i++) {
                Xm2vRenderPassAttachment *a = i < 8 ? &d->color_attachments[i].at : i == 8 ? &d->depth : &d->stencil;
                uint64_t tid = sv_u64(&m), rid = sv_u64(&m);
                if (i == 0) { c0_id = tid; c0_res_id = rid; }
                a->texture = (Xm2vTexture *)sv_obj(tid);
                a->resolve_texture = (Xm2vTexture *)sv_obj(rid);
            }
            d->visibility_result_buffer = (Xm2vBuffer *)sv_obj(sv_u64(&m));
            g_last_enc_id = nid;
            g_last_enc_logged = false;
            g_enc_draws = 0;
            if (g_trace && c0_id != 0 && g_trace_ren < 60) {
                g_trace_ren++;
                g_last_enc_logged = true;
                logf_line("[%lu] TRACE render_new enc=%llu cb=%llu c0_tex=%llu load=%llu store=%llu clr=(%.2f,%.2f,%.2f,%.2f) res=%llu natt=%u\n",
                          (unsigned long)GetCurrentProcessId(),
                          (unsigned long long)nid, (unsigned long long)cb_id, (unsigned long long)c0_id,
                          (unsigned long long)d->color_attachments[0].at.load_action,
                          (unsigned long long)d->color_attachments[0].at.store_action,
                          d->color_attachments[0].clear_r, d->color_attachments[0].clear_g,
                          d->color_attachments[0].clear_b, d->color_attachments[0].clear_a,
                          (unsigned long long)c0_res_id, d->color_attachment_count);
            }
            void *o = (cb && !sv_bad && d->color_attachment_count <= 8) ? xm2v_render_encoder_new((Xm2vCommandBuffer *)cb, d) : NULL;
            sv_set(nid, o);
            if (!o) sv_fail(h.op);
            break;
        }
        case OP_xm2v_render_encoder_set_viewports:
        case OP_xm2v_render_encoder_set_scissor_rects: {
            uint64_t enc_id = sv_u64(&m);
            void *e = sv_obj(enc_id);
            uint64_t n = sv_count(&m, h.op == OP_xm2v_render_encoder_set_viewports ? sizeof(Xm2vViewport) : sizeof(Xm2vScissorRect));
            if (sv_bad || !e) { sv_null(h.op, 0); break; }
            if (g_trace && h.op == OP_xm2v_render_encoder_set_scissor_rects && g_last_enc_logged && enc_id == g_last_enc_id && n > 0) {
                const Xm2vScissorRect *r0 = (const Xm2vScissorRect *)m;
                logf_line("[%lu] TRACE scissor enc=%llu n=%llu r0=(%llu,%llu,%llu,%llu)\n",
                          (unsigned long)GetCurrentProcessId(),
                          (unsigned long long)enc_id, (unsigned long long)n,
                          (unsigned long long)r0->x, (unsigned long long)r0->y,
                          (unsigned long long)r0->w, (unsigned long long)r0->h);
            }
            bool ok = (h.op == OP_xm2v_render_encoder_set_viewports)
                ? xm2v_render_encoder_set_viewports((Xm2vRenderEncoder *)e, (const Xm2vViewport *)m, (size_t)n)
                : xm2v_render_encoder_set_scissor_rects((Xm2vRenderEncoder *)e, (const Xm2vScissorRect *)m, (size_t)n);
            if (!ok) sv_fail(h.op);
            break;
        }
        case OP_xm2v_compute_encoder_set_bytes:
        case OP_xm2v_render_encoder_set_vertex_bytes:
        case OP_xm2v_render_encoder_set_fragment_bytes: {
            void *e = sv_obj(sv_u64(&m));
            uint64_t index = sv_u64(&m), len = sv_u64(&m);
            if (sv_bad || !e || sv_left(m) < len) { sv_null(h.op, 0); break; }
            bool ok = (h.op == OP_xm2v_compute_encoder_set_bytes) ? xm2v_compute_encoder_set_bytes((Xm2vComputeEncoder *)e, m, (size_t)len, (uint32_t)index)
                    : (h.op == OP_xm2v_render_encoder_set_vertex_bytes) ? xm2v_render_encoder_set_vertex_bytes((Xm2vRenderEncoder *)e, m, (size_t)len, (uint32_t)index)
                    : xm2v_render_encoder_set_fragment_bytes((Xm2vRenderEncoder *)e, m, (size_t)len, (uint32_t)index);
            if (!ok) sv_fail(h.op);
            break;
        }
#include "gen_server.inc"
        default:
            logf_line("[%lu] unknown op %u\n", (unsigned long)GetCurrentProcessId(), h.op);
            if (h.req) sv_answer_u64(h.req, 0);
        }
    }
}

static bool parse_addr_port(const char *arg, char *addr_out, size_t addr_sz, int *port_out) {
    const char *colon = strrchr(arg, ':');
    if (colon) {
        size_t l = (size_t)(colon - arg);
        if (l >= addr_sz) return false;
        memcpy(addr_out, arg, l);
        addr_out[l] = '\0';
        *port_out = atoi(colon + 1);
    } else {
        strncpy(addr_out, "127.0.0.1", addr_sz - 1);
        addr_out[addr_sz - 1] = '\0';
        *port_out = atoi(arg);
    }
    return *port_out > 0 && *port_out < 65536;
}

static SOCKET spawn_worker(void) {
    SOCKET ls = socket(AF_INET, SOCK_STREAM, 0);
    if (ls == INVALID_SOCKET) return INVALID_SOCKET;
    struct sockaddr_in sa;
    memset(&sa, 0, sizeof(sa));
    sa.sin_family = AF_INET;
    sa.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    sa.sin_port = 0;
    if (bind(ls, (struct sockaddr *)&sa, sizeof(sa)) != 0 || listen(ls, 1) != 0) {
        closesocket(ls);
        return INVALID_SOCKET;
    }
    int slen = sizeof(sa);
    getsockname(ls, (struct sockaddr *)&sa, &slen);
    int eph_port = ntohs(sa.sin_port);

    char exe[MAX_PATH];
    GetModuleFileNameA(NULL, exe, sizeof(exe));
    char cmd[2048];
    snprintf(cmd, sizeof(cmd), "\"%s\" --connect 127.0.0.1:%d \"%s\" \"%s\" \"%s\"",
             exe, eph_port, g_loader, g_icd ? g_icd : "null", g_cache);

    char wlog[MAX_PATH];
    strncpy(wlog, exe, sizeof(wlog) - 1);
    wlog[sizeof(wlog) - 1] = '\0';
    char *wsl = strrchr(wlog, '\\');
    if (wsl) strcpy(wsl + 1, "xm2v-workers.log");
    else strcpy(wlog, "xm2v-workers.log");

    SECURITY_ATTRIBUTES sa_inh;
    memset(&sa_inh, 0, sizeof(sa_inh));
    sa_inh.nLength = sizeof(sa_inh);
    sa_inh.bInheritHandle = TRUE;
    HANDLE hLog = CreateFileA(wlog, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              &sa_inh, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);

    STARTUPINFOA si;
    PROCESS_INFORMATION pi;
    memset(&si, 0, sizeof(si));
    si.cb = sizeof(si);
    BOOL inherit = FALSE;
    if (hLog != INVALID_HANDLE_VALUE) {
        si.dwFlags = STARTF_USESTDHANDLES;
        si.hStdInput = GetStdHandle(STD_INPUT_HANDLE);
        si.hStdOutput = hLog;
        si.hStdError = hLog;
        inherit = TRUE;
    }
    memset(&pi, 0, sizeof(pi));
    if (!CreateProcessA(exe, cmd, NULL, NULL, inherit, CREATE_NO_WINDOW, NULL, NULL, &si, &pi)) {
        logf_line("xm2v-server: CreateProcess failed (%lu)\n", (unsigned long)GetLastError());
        if (hLog != INVALID_HANDLE_VALUE) CloseHandle(hLog);
        closesocket(ls);
        return INVALID_SOCKET;
    }
    if (hLog != INVALID_HANDLE_VALUE) CloseHandle(hLog);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);

    fd_set rfds;
    FD_ZERO(&rfds);
    FD_SET(ls, &rfds);
    struct timeval tv = { 5, 0 };
    if (select(0, &rfds, NULL, NULL, &tv) <= 0) {
        closesocket(ls);
        return INVALID_SOCKET;
    }
    SOCKET ws = accept(ls, NULL, NULL);
    closesocket(ls);
    if (ws != INVALID_SOCKET) set_sock_opts(ws, 8 << 20);
    return ws;
}

static int run_mux(const char *addr, int port) {
    SOCKET ls = socket(AF_INET, SOCK_STREAM, 0);
    int one = 1;
    setsockopt(ls, SOL_SOCKET, SO_EXCLUSIVEADDRUSE, (const char *)&one, sizeof(one));
    struct sockaddr_in sa;
    memset(&sa, 0, sizeof(sa));
    sa.sin_family = AF_INET;
    sa.sin_port = htons((u_short)port);
    if (inet_pton(AF_INET, addr, &sa.sin_addr) != 1) return 2;
    if (bind(ls, (struct sockaddr *)&sa, sizeof(sa)) != 0 || listen(ls, 4) != 0) {
        logf_line("xm2v-server --mux: bind %s:%d failed (%d)\n", addr, port, WSAGetLastError());
        return 1;
    }
    logf_line("xm2v-server --mux: listening %s:%d (loader=%s, icd=%s, cache=%s)\n",
              addr, port, g_loader, g_icd ? g_icd : "<auto>", g_cache);

    size_t cap = sizeof(struct xnudrm_hdr) + XNUDRM_MAX_MSG;
    uint8_t *in_buf = (uint8_t *)malloc(cap);
    uint8_t *out_frame = (uint8_t *)malloc(4 + cap);
    if (!in_buf || !out_frame) return 1;
    uint8_t *out_buf = out_frame + 4;

    SOCKET clients[MAX_CLIENTS];
    for (int i = 0; i < MAX_CLIENTS; i++) clients[i] = INVALID_SOCKET;

    for (;;) {
        SOCKET qs = accept(ls, NULL, NULL);
        if (qs == INVALID_SOCKET) continue;
        set_sock_opts(qs, 8 << 20);
        logf_line("xm2v-server --mux: QEMU virtio-serial connected\n");
        bool synced = false;
        for (;;) {
            uint32_t frame_len = 0;
            if (!synced) {
                // Skip any pre-XNU EDK2/UEFI virtconsole text until a valid [frame_len][XNUDRM_MAGIC] boundary.
                uint8_t win[8] = {0};
                int filled = 0;
                uint64_t skipped = 0;
                bool eof = false;
                for (;;) {
                    uint8_t b = 0;
                    if (!recv_all(qs, &b, 1)) { eof = true; break; }
                    if (filled < 8) {
                        win[filled++] = b;
                    } else {
                        memmove(win, win + 1, 7);
                        win[7] = b;
                        skipped++;
                    }
                    if (filled == 8) {
                        uint32_t cand_len = 0, cand_magic = 0;
                        memcpy(&cand_len, win, 4);
                        memcpy(&cand_magic, win + 4, 4);
                        if (cand_magic == XNUDRM_MAGIC && cand_len >= sizeof(struct xnudrm_hdr) && cand_len <= cap) {
                            frame_len = cand_len;
                            memcpy(in_buf, win + 4, 4);
                            if (!recv_all(qs, in_buf + 4, frame_len - 4)) { eof = true; break; }
                            if (skipped) logf_line("xm2v-server --mux: skipped %llu pre-XNU console bytes, synced\n", (unsigned long long)skipped);
                            synced = true;
                            break;
                        }
                    }
                }
                if (eof) break;
            } else {
                if (!recv_all(qs, &frame_len, 4)) break;
                if (frame_len < sizeof(struct xnudrm_hdr) || frame_len > cap) {
                    logf_line("xm2v-server --mux: bad frame_len=%u (resyncing)\n", frame_len);
                    synced = false;
                    continue;
                }
                if (!recv_all(qs, in_buf, frame_len)) break;
            }
            struct xnudrm_hdr *h = (struct xnudrm_hdr *)in_buf;
            struct xnudrm_hdr *rh = (struct xnudrm_hdr *)out_buf;
            uint8_t *payload = in_buf + sizeof(*h);
            uint8_t *rpayload = out_buf + sizeof(*rh);
            uint32_t rlen = 0;
            int32_t st = 0;
            ULONGLONG hc_t0 = GetTickCount64();
            if (h->magic != XNUDRM_MAGIC || h->payload_len > frame_len - sizeof(*h)) {
                memset(rh, 0, sizeof(*rh));
                rh->magic = XNUDRM_MAGIC;
                rh->status = -22; // -EINVAL
            } else {
                *rh = *h;
                rh->payload_len = 0;
                SOCKET cfd = (h->client > 0 && h->client < MAX_CLIENTS) ? clients[h->client] : INVALID_SOCKET;
                switch (h->op) {
                case XNUDRM_OPEN: {
                    if (h->arg0 != XNUDRM_VERSION) { st = -71; break; } // -EPROTO
                    int c = 1;
                    while (c < MAX_CLIENTS && clients[c] != INVALID_SOCKET) c++;
                    if (c == MAX_CLIENTS) { st = -24; break; } // -EMFILE
                    SOCKET ws = spawn_worker();
                    if (ws == INVALID_SOCKET) { st = -111; break; } // -ECONNREFUSED
                    clients[c] = ws;
                    rh->client = (uint32_t)c;
                    logf_line("xm2v-server --mux: open client %d\n", c);
                    break;
                }
                case XNUDRM_CLOSE:
                    if (cfd == INVALID_SOCKET) { st = -9; break; }
                    closesocket(cfd);
                    clients[h->client] = INVALID_SOCKET;
                    logf_line("xm2v-server --mux: close client %u\n", h->client);
                    break;
                case XNUDRM_IOCTL:
                    if (cfd == INVALID_SOCKET) { st = -9; break; }
                    if (h->arg0 == 1) {
                        if (!send_all(cfd, payload, h->payload_len)) st = -32; // -EPIPE
                    } else if (h->arg0 == 2) {
                        size_t max = h->arg1 < (XNUDRM_MAX_MSG - 4096) ? (size_t)h->arg1 : (XNUDRM_MAX_MSG - 4096);
                        fd_set rfds;
                        FD_ZERO(&rfds);
                        FD_SET(cfd, &rfds);
                        struct timeval tv = { 0, 1000 };
                        int sel = select(0, &rfds, NULL, NULL, &tv);
                        if (sel > 0) {
                            int r = recv(cfd, (char *)rpayload, (int)max, 0);
                            if (r > 0) rlen = (uint32_t)r;
                            else st = -32;
                        } else if (sel < 0) {
                            st = -32;
                        }
                    } else {
                        st = -38; // -ENOSYS
                    }
                    break;
                default:
                    st = -38;
                    break;
                }
                rh->status = st;
                rh->payload_len = rlen;
            }
            ULONGLONG hc_dt = GetTickCount64() - hc_t0;
            if (hc_dt >= 5000) {
                logf_line("xm2v-server --mux: slow hostcall op=%u client=%u arg0=%llu len=%u dt=%llu ms\n",
                          h->op, h->client, (unsigned long long)h->arg0, h->payload_len, (unsigned long long)hc_dt);
            }
            uint32_t rep_len = (uint32_t)(sizeof(*rh) + rh->payload_len);
            memcpy(out_frame, &rep_len, 4);
            if (!send_all(qs, out_frame, 4 + rep_len)) break;
        }
        logf_line("xm2v-server --mux: QEMU virtio-serial disconnected\n");
        closesocket(qs);
        for (int i = 1; i < MAX_CLIENTS; i++) {
            if (clients[i] != INVALID_SOCKET) {
                closesocket(clients[i]);
                clients[i] = INVALID_SOCKET;
            }
        }
    }
}

static int run_listen(const char *addr, int port) {
    SOCKET ls = socket(AF_INET, SOCK_STREAM, 0);
    int one = 1;
    setsockopt(ls, SOL_SOCKET, SO_EXCLUSIVEADDRUSE, (const char *)&one, sizeof(one));
    struct sockaddr_in sa;
    memset(&sa, 0, sizeof(sa));
    sa.sin_family = AF_INET;
    sa.sin_port = htons((u_short)port);
    if (inet_pton(AF_INET, addr, &sa.sin_addr) != 1) return 2;
    if (bind(ls, (struct sockaddr *)&sa, sizeof(sa)) != 0 || listen(ls, 64) != 0) {
        logf_line("xm2v-server --listen: bind %s:%d failed (%d)\n", addr, port, WSAGetLastError());
        return 1;
    }
    logf_line("xm2v-server --listen: %s:%d (loader=%s, icd=%s, cache=%s)\n",
              addr, port, g_loader, g_icd ? g_icd : "<auto>", g_cache);
    for (;;) {
        SOCKET cs = accept(ls, NULL, NULL);
        if (cs == INVALID_SOCKET) continue;
        set_sock_opts(cs, 4 << 20);
        closesocket(ls);
        g_fd = cs;
        serve();
        return 0;
    }
}

int main(int argc, char **argv) {
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return 1;
    const char *mode = "--mux";
    int idx = 1;
    if (argc > 1 && argv[1][0] == '-' && argv[1][1] == '-') {
        mode = argv[1];
        idx = 2;
    }
    if (argc <= idx) {
        fprintf(stderr, "usage: %s [--mux|--listen|--connect] [ADDR:]PORT [LOADER_DLL] [ICD_JSON|auto] [CACHE_DIR]\n", argv[0]);
        return 2;
    }
    char addr[64];
    int port = 0;
    if (!parse_addr_port(argv[idx], addr, sizeof(addr), &port)) return 2;
    if (argc > idx + 1) g_loader = argv[idx + 1];
    g_icd = resolve_icd(argc > idx + 2 ? argv[idx + 2] : "auto");
    g_cache = resolve_cache(argc > idx + 3 ? argv[idx + 3] : NULL);
    stats = getenv("XM2V_STATS") != NULL;
    g_trace = getenv("XM2V_TRACE") != NULL && getenv("XM2V_TRACE")[0] != '0';

    // Open sibling xm2v-server.log beside executable in mux/listen modes.
    if (strcmp(mode, "--connect") != 0) {
        char logpath[MAX_PATH];
        GetModuleFileNameA(NULL, logpath, sizeof(logpath));
        char *sl = strrchr(logpath, '\\');
        if (sl) {
            strcpy(sl + 1, "xm2v-server.log");
            g_log = fopen(logpath, "a");
        }
    } else {
        char logpath[MAX_PATH];
        GetModuleFileNameA(NULL, logpath, sizeof(logpath));
        char *sl = strrchr(logpath, '\\');
        if (sl) {
            strcpy(sl + 1, "xm2v-server.log");
            g_log = fopen(logpath, "a");
        }
    }

    if (strcmp(mode, "--mux") == 0) return run_mux(addr, port);
    if (strcmp(mode, "--listen") == 0) return run_listen(addr, port);
    if (strcmp(mode, "--connect") == 0) {
        SOCKET s = socket(AF_INET, SOCK_STREAM, 0);
        struct sockaddr_in sa;
        memset(&sa, 0, sizeof(sa));
        sa.sin_family = AF_INET;
        sa.sin_port = htons((u_short)port);
        inet_pton(AF_INET, addr, &sa.sin_addr);
        if (connect(s, (struct sockaddr *)&sa, sizeof(sa)) != 0) return 1;
        set_sock_opts(s, 8 << 20);
        g_fd = s;
        serve();
        return 0;
    }
    return 2;
}
