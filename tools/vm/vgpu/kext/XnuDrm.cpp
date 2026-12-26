// SPDX-License-Identifier: APSL-2.0
// XnuDrm: macOS 27.3 guest bridge to host xm2v-server.exe over QEMU virtio-serial MMIO (/arm-io/m2v).
//
// Negotiates VIRTIO_F_VERSION_1 only (no VIRTIO_CONSOLE_F_MULTIPORT) so port 0 streams raw bytes on
// virtqueue 0 (RX) and virtqueue 1 (TX) with [uint32_t frame_len][struct xnudrm_hdr][payload] framing.
//
// Methods (IOConnectCallScalarMethod on AGXDeviceUserClient, opened with type XNUDRM_CONNECT_TYPE):
//   0 call(in_ptr, in_len, out_ptr, out_max) -> reply_len
//   3 setCaps(structureInput)
//   5 surfaceMap(surface_id) -> (user_addr, size, first_plane_offset)
//   6 surfaceUnmap(user_addr)
//   (1, 2, 4 return kIOReturnUnsupported; xnu-m2v-remote does not use DRM mmap/guest blobs.)

#include <IOKit/IOBufferMemoryDescriptor.h>
#include <IOKit/IODeviceTreeSupport.h>
#include <IOKit/IOLib.h>
#include <IOKit/IOLocks.h>
#include <IOKit/IOMemoryDescriptor.h>
#include <IOKit/IOService.h>
#include <IOKit/IOUserClient.h>
#include <libkern/copyio.h>
#include <mach/kmod.h>
#include <machine/machine_routines.h>
#include <pexpert/device_tree.h>
#include <sys/errno.h>
#include <sys/kauth.h>
#include "xnudrm_proto.h"

extern "C" vm_offset_t ml_io_map(vm_offset_t phys_addr, vm_size_t size);

namespace {

inline uint32_t mmioRead32(uintptr_t addr) {
    uint32_t v;
    __asm__ volatile("ldr %w0, [%1]" : "=r"(v) : "r"(addr) : "memory");
    __asm__ volatile("dmb oshld" ::: "memory");
    return v;
}

inline void mmioWrite32(uintptr_t addr, uint32_t v) {
    __asm__ volatile("dmb oshst" ::: "memory");
    __asm__ volatile("str %w0, [%1]" :: "r"(v), "r"(addr) : "memory");
}

inline void mmioWrite64(uintptr_t base, unsigned off, uint64_t v) {
    mmioWrite32(base + off, static_cast<uint32_t>(v));
    mmioWrite32(base + off + 4, static_cast<uint32_t>(v >> 32));
}

inline void dmaBarrier() {
    __asm__ volatile("dmb osh" ::: "memory");
}

// VirtIO 1.2 MMIO register offsets (section 4.2.2)
enum : unsigned {
    kRegMagic = 0x00,
    kRegVersion = 0x04,
    kRegDeviceId = 0x08,
    kRegDeviceFeatures = 0x10,
    kRegDeviceFeaturesSel = 0x14,
    kRegDriverFeatures = 0x20,
    kRegDriverFeaturesSel = 0x24,
    kRegQueueSel = 0x30,
    kRegQueueNumMax = 0x34,
    kRegQueueNum = 0x38,
    kRegQueueReady = 0x44,
    kRegQueueNotify = 0x50,
    kRegInterruptStatus = 0x60,
    kRegInterruptAck = 0x64,
    kRegStatus = 0x70,
    kRegQueueDesc = 0x80,
    kRegQueueDriver = 0x90,
    kRegQueueDevice = 0xa0,
};

enum : uint32_t {
    kVirtioMagic = 0x74726976u,
    kVirtioDeviceConsole = 3u,
    kStatusAcknowledge = 1u,
    kStatusDriver = 2u,
    kStatusDriverOk = 4u,
    kStatusFeaturesOk = 8u,
    kStatusFailed = 0x80u,
    kQueueRx = 0u,
    kQueueTx = 1u,
    kDescWrite = 2u,
    kAvailNoInterrupt = 1u,
};

constexpr unsigned kMaxQueue = 32u;
constexpr unsigned kRingBytes = 3u * 4096u;   // desc@0, avail@4096, used@8192
constexpr unsigned kRxSlotBytes = 65536u;
constexpr unsigned kTxStageBytes = 262144u;
constexpr unsigned kRpcTimeoutMs = 30000u;

struct VirtqDesc {
    uint64_t addr;
    uint32_t len;
    uint16_t flags;
    uint16_t next;
};
struct VirtqUsedElem {
    uint32_t id;
    uint32_t len;
};
static_assert(sizeof(VirtqDesc) == 16 && sizeof(VirtqUsedElem) == 8, "VirtIO wire layout");

static IOLock *gCallLock = nullptr;
static bool gInitAttempted = false;
static bool gReady = false;
static uint8_t *gIn = nullptr;
static uint8_t *gOut = nullptr;

static uintptr_t gRegs = 0;
static IOBufferMemoryDescriptor *gDma = nullptr;
static uint8_t *gDmaBase = nullptr;
static uint64_t gDmaPhys = 0;
static unsigned gQSize = 0;
static uint16_t gRxAvailIdx = 0;
static uint16_t gRxUsedIdx = 0;
static uint16_t gTxAvailIdx = 0;
static uint16_t gTxUsedIdx = 0;
static uint32_t gRxCurSlot = 0;
static uint32_t gRxCurPos = 0;
static uint32_t gRxCurLen = 0;
static bool gRxHaveSlot = false;

static inline uint8_t *ringBase(unsigned q) { return gDmaBase + q * kRingBytes; }
static inline uint64_t ringPhys(unsigned q) { return gDmaPhys + q * kRingBytes; }
static inline uint8_t *rxBuf(unsigned slot) { return gDmaBase + 2u * kRingBytes + slot * kRxSlotBytes; }
static inline uint64_t rxBufPhys(unsigned slot) { return gDmaPhys + 2u * kRingBytes + slot * kRxSlotBytes; }
static inline uint8_t *txBuf() { return gDmaBase + 2u * kRingBytes + gQSize * kRxSlotBytes; }
static inline uint64_t txBufPhys() { return gDmaPhys + 2u * kRingBytes + gQSize * kRxSlotBytes; }

static inline VirtqDesc *descTable(unsigned q) { return reinterpret_cast<VirtqDesc *>(ringBase(q)); }
static inline uint16_t *availFlags(unsigned q) { return reinterpret_cast<uint16_t *>(ringBase(q) + 4096u); }
static inline uint16_t *availIdx(unsigned q) { return reinterpret_cast<uint16_t *>(ringBase(q) + 4098u); }
static inline uint16_t *availRing(unsigned q) { return reinterpret_cast<uint16_t *>(ringBase(q) + 4100u); }
static inline uint16_t *usedIdx(unsigned q) { return reinterpret_cast<uint16_t *>(ringBase(q) + 8194u); }
static inline VirtqUsedElem *usedRing(unsigned q) { return reinterpret_cast<VirtqUsedElem *>(ringBase(q) + 8196u); }

static void rxPostSlot(unsigned slot) {
    VirtqDesc *d = &descTable(kQueueRx)[slot];
    d->addr = rxBufPhys(slot);
    d->len = kRxSlotBytes;
    d->flags = kDescWrite;
    d->next = 0;
    availRing(kQueueRx)[gRxAvailIdx % gQSize] = static_cast<uint16_t>(slot);
    dmaBarrier();
    gRxAvailIdx++;
    *availIdx(kQueueRx) = gRxAvailIdx;
    dmaBarrier();
    mmioWrite32(gRegs + kRegQueueNotify, kQueueRx);
}

static void ackPendingIrq() {
    uint32_t st = mmioRead32(gRegs + kRegInterruptStatus);
    if (st) mmioWrite32(gRegs + kRegInterruptAck, st);
}

static bool setupVirtioSerial() {
    DTEntry armio, node;
    const void *value = nullptr;
    unsigned int size = 0;
    uint64_t ranges[3] = {0, 0, 0};
    uint64_t reg[2] = {0, 0};

    if (SecureDTLookupEntry(nullptr, "/arm-io", &armio) != kSuccess ||
        SecureDTGetProperty(armio, "ranges", &value, &size) != kSuccess || size < sizeof(ranges) ||
        SecureDTLookupEntry(nullptr, "/arm-io/m2v", &node) != kSuccess) {
        IOLog("XnuDrm: /arm-io/m2v not found in ADT\n");
        return false;
    }
    memcpy(ranges, value, sizeof(ranges));
    if (SecureDTGetProperty(node, "reg", &value, &size) != kSuccess || size != sizeof(reg)) {
        IOLog("XnuDrm: /arm-io/m2v bad reg property\n");
        return false;
    }
    memcpy(reg, value, sizeof(reg));
    if (reg[0] < ranges[0] || reg[1] < 0x100u || reg[1] > ranges[2] || reg[0] - ranges[0] > ranges[2] - reg[1]) {
        IOLog("XnuDrm: /arm-io/m2v reg out of range\n");
        return false;
    }
    vm_offset_t phys = static_cast<vm_offset_t>(reg[0] - ranges[0] + ranges[1]);
    gRegs = ml_io_map(phys, 0x1000u);
    if (!gRegs) return false;

    uint32_t magic = mmioRead32(gRegs + kRegMagic);
    uint32_t ver = mmioRead32(gRegs + kRegVersion);
    uint32_t devId = mmioRead32(gRegs + kRegDeviceId);
    if (magic != kVirtioMagic || ver != 2u || devId != kVirtioDeviceConsole) {
        IOLog("XnuDrm: unexpected virtio device at %#lx (magic=%#x ver=%u id=%u)\n",
              static_cast<unsigned long>(phys), magic, ver, devId);
        return false;
    }

    // Reset and negotiate VIRTIO_F_VERSION_1 only (no MULTIPORT).
    mmioWrite32(gRegs + kRegStatus, 0);
    dmaBarrier();
    mmioWrite32(gRegs + kRegStatus, kStatusAcknowledge);
    mmioWrite32(gRegs + kRegStatus, kStatusAcknowledge | kStatusDriver);

    mmioWrite32(gRegs + kRegDeviceFeaturesSel, 1u);
    uint32_t featHi = mmioRead32(gRegs + kRegDeviceFeatures);
    if (!(featHi & 1u)) {
        IOLog("XnuDrm: virtio-serial lacks VIRTIO_F_VERSION_1\n");
        mmioWrite32(gRegs + kRegStatus, kStatusFailed);
        return false;
    }
    mmioWrite32(gRegs + kRegDriverFeaturesSel, 0u);
    mmioWrite32(gRegs + kRegDriverFeatures, 0u);
    mmioWrite32(gRegs + kRegDriverFeaturesSel, 1u);
    mmioWrite32(gRegs + kRegDriverFeatures, 1u);
    mmioWrite32(gRegs + kRegStatus, kStatusAcknowledge | kStatusDriver | kStatusFeaturesOk);
    if (!(mmioRead32(gRegs + kRegStatus) & kStatusFeaturesOk)) {
        IOLog("XnuDrm: virtio-serial FEATURES_OK rejected\n");
        mmioWrite32(gRegs + kRegStatus, kStatusFailed);
        return false;
    }

    mmioWrite32(gRegs + kRegQueueSel, kQueueRx);
    uint32_t q0Max = mmioRead32(gRegs + kRegQueueNumMax);
    mmioWrite32(gRegs + kRegQueueSel, kQueueTx);
    uint32_t q1Max = mmioRead32(gRegs + kRegQueueNumMax);
    unsigned qMax = q0Max < q1Max ? q0Max : q1Max;
    if (qMax < 2u) {
        IOLog("XnuDrm: virtio-serial queues too small (%u/%u)\n", q0Max, q1Max);
        mmioWrite32(gRegs + kRegStatus, kStatusFailed);
        return false;
    }
    unsigned qSize = kMaxQueue;
    while (qSize > qMax) qSize >>= 1;
    gQSize = qSize;

    unsigned totalBytes = 2u * kRingBytes + gQSize * kRxSlotBytes + kTxStageBytes;
    gDma = IOBufferMemoryDescriptor::inTaskWithOptions(
        kernel_task,
        static_cast<IOOptionBits>(kIODirectionInOut) | static_cast<IOOptionBits>(kIOMemoryPhysicallyContiguous),
        totalBytes, 4096u);
    IOByteCount segLen = 0;
    gDmaPhys = gDma ? gDma->getPhysicalSegment(0, &segLen) : 0;
    if (!gDma || !gDmaPhys || segLen < totalBytes) {
        IOLog("XnuDrm: failed contiguous DMA alloc (%u bytes)\n", totalBytes);
        OSSafeReleaseNULL(gDma);
        mmioWrite32(gRegs + kRegStatus, kStatusFailed);
        return false;
    }
    gDmaBase = static_cast<uint8_t *>(gDma->getBytesNoCopy());
    bzero(gDmaBase, totalBytes);

    for (unsigned q = 0; q < 2u; q++) {
        mmioWrite32(gRegs + kRegQueueSel, q);
        mmioWrite32(gRegs + kRegQueueNum, gQSize);
        *availFlags(q) = kAvailNoInterrupt;
        uint64_t rphys = ringPhys(q);
        mmioWrite64(gRegs, kRegQueueDesc, rphys);
        mmioWrite64(gRegs, kRegQueueDriver, rphys + 4096u);
        mmioWrite64(gRegs, kRegQueueDevice, rphys + 8192u);
        mmioWrite32(gRegs + kRegQueueReady, 1u);
    }

    dmaBarrier();
    mmioWrite32(gRegs + kRegStatus, kStatusAcknowledge | kStatusDriver | kStatusFeaturesOk | kStatusDriverOk);
    if ((mmioRead32(gRegs + kRegStatus) & 0x4fu) != 0x0fu) {
        IOLog("XnuDrm: virtio-serial DRIVER_OK failed\n");
        return false;
    }

    // Pre-post all RX buffers on queue 0.
    for (unsigned slot = 0; slot < gQSize; slot++) {
        rxPostSlot(slot);
    }
    IOLog("XnuDrm: virtio-serial MMIO ready at %#lx (q=%u, rx=%u KiB, tx=%u KiB)\n",
          static_cast<unsigned long>(phys), gQSize, (gQSize * kRxSlotBytes) / 1024u, kTxStageBytes / 1024u);
    return true;
}

static bool txChunk(const void *src, uint32_t len) {
    if (!len) return true;
    memcpy(txBuf(), src, len);
    VirtqDesc *d = &descTable(kQueueTx)[0];
    d->addr = txBufPhys();
    d->len = len;
    d->flags = 0;
    d->next = 0;
    availRing(kQueueTx)[gTxAvailIdx % gQSize] = 0u;
    dmaBarrier();
    gTxAvailIdx++;
    *availIdx(kQueueTx) = gTxAvailIdx;
    dmaBarrier();
    mmioWrite32(gRegs + kRegQueueNotify, kQueueTx);

    unsigned waitedMs = 0;
    for (;;) {
        dmaBarrier();
        if (*usedIdx(kQueueTx) != gTxUsedIdx) {
            gTxUsedIdx++;
            ackPendingIrq();
            return true;
        }
        if (waitedMs == 0) {
            for (int s = 0; s < 100; s++) {
                IODelay(2);
                dmaBarrier();
                if (*usedIdx(kQueueTx) != gTxUsedIdx) {
                    gTxUsedIdx++;
                    ackPendingIrq();
                    return true;
                }
            }
        }
        if (waitedMs >= kRpcTimeoutMs) return false;
        IOSleep(1);
        waitedMs++;
    }
}

static bool txAll(const void *src, size_t len) {
    const uint8_t *p = static_cast<const uint8_t *>(src);
    while (len > 0) {
        uint32_t n = len > kTxStageBytes ? kTxStageBytes : static_cast<uint32_t>(len);
        if (!txChunk(p, n)) return false;
        p += n;
        len -= n;
    }
    return true;
}

static bool rxReadExact(void *dst, size_t len) {
    uint8_t *p = static_cast<uint8_t *>(dst);
    while (len > 0) {
        if (!gRxHaveSlot) {
            unsigned waitedMs = 0;
            for (;;) {
                dmaBarrier();
                if (*usedIdx(kQueueRx) != gRxUsedIdx) {
                    VirtqUsedElem elem = usedRing(kQueueRx)[gRxUsedIdx % gQSize];
                    gRxUsedIdx++;
                    ackPendingIrq();
                    if (elem.id >= gQSize) return false;
                    if (elem.len == 0) {
                        rxPostSlot(elem.id);
                        continue;
                    }
                    gRxCurSlot = elem.id;
                    gRxCurPos = 0;
                    gRxCurLen = elem.len <= kRxSlotBytes ? elem.len : kRxSlotBytes;
                    gRxHaveSlot = true;
                    break;
                }
                if (waitedMs == 0) {
                    for (int s = 0; s < 100; s++) {
                        IODelay(2);
                        dmaBarrier();
                        if (*usedIdx(kQueueRx) != gRxUsedIdx) break;
                    }
                    dmaBarrier();
                    if (*usedIdx(kQueueRx) != gRxUsedIdx) continue;
                }
                if (waitedMs >= kRpcTimeoutMs) return false;
                IOSleep(1);
                waitedMs++;
            }
        }
        size_t avail = static_cast<size_t>(gRxCurLen - gRxCurPos);
        size_t take = len < avail ? len : avail;
        memcpy(p, rxBuf(gRxCurSlot) + gRxCurPos, take);
        p += take;
        len -= take;
        gRxCurPos += static_cast<uint32_t>(take);
        if (gRxCurPos >= gRxCurLen) {
            unsigned doneSlot = gRxCurSlot;
            gRxHaveSlot = false;
            rxPostSlot(doneSlot);
        }
    }
    return true;
}

static bool bridgeInit() {
    if (!gCallLock) {
        gCallLock = IOLockAlloc();
        if (!gCallLock) return false;
    }
    IOLockLock(gCallLock);
    if (!gInitAttempted) {
        gInitAttempted = true;
        gIn = static_cast<uint8_t *>(IOMallocData(sizeof(xnudrm_hdr) + XNUDRM_MAX_MSG));
        gOut = static_cast<uint8_t *>(IOMallocData(sizeof(xnudrm_hdr) + XNUDRM_MAX_MSG));
        if (gIn && gOut && setupVirtioSerial()) {
            gReady = true;
        }
    }
    bool ok = gReady;
    IOLockUnlock(gCallLock);
    return ok;
}

// Called under gCallLock. Sends [u32 len][gIn[0..len]] and receives [u32 rlen][gOut[0..rlen]].
static long hostcall(uint32_t len) {
    if (!gReady) return -ENODEV;
    if (!txAll(&len, 4) || !txAll(gIn, len)) return -ETIMEDOUT;
    uint32_t rlen = 0;
    if (!rxReadExact(&rlen, 4)) return -ETIMEDOUT;
    if (rlen < sizeof(xnudrm_hdr) || rlen > sizeof(xnudrm_hdr) + XNUDRM_MAX_MSG) return -EPROTO;
    if (!rxReadExact(gOut, rlen)) return -ETIMEDOUT;
    if (reinterpret_cast<const xnudrm_hdr *>(gOut)->magic != XNUDRM_MAGIC) return -EPROTO;
    return static_cast<long>(rlen);
}

} // namespace

class XnuDrm : public IOService {
    OSDeclareDefaultStructors(XnuDrm)
public:
    bool start(IOService *provider) override;
};

class AGXDeviceUserClient : public IOUserClient {
    OSDeclareDefaultStructors(AGXDeviceUserClient)
    task_t fTask = nullptr;
    uint32_t fClient = 0;
    IOLock *fLock = nullptr;
    IOMemoryMap **fSurfaces = nullptr;
    unsigned fNSurfaces = 0;

    long simple(uint32_t op, uint64_t a0, uint64_t a1, xnudrm_hdr *reply);
    IOReturn doCall(IOExternalMethodArguments *a);
    IOReturn doSetCaps(IOExternalMethodArguments *a);
    IOReturn doSurfaceMap(IOExternalMethodArguments *a);
    IOReturn doSurfaceUnmap(IOExternalMethodArguments *a);
public:
    bool initWithTask(task_t owningTask, void *securityID, UInt32 type) override;
    IOReturn clientClose() override;
    void free() override;
    IOReturn externalMethod(uint32_t selector, IOExternalMethodArguments *arguments,
                            IOExternalMethodDispatch *dispatch, OSObject *target, void *reference) override;
};

OSDefineMetaClassAndStructors(XnuDrm, IOService)
OSDefineMetaClassAndStructors(AGXDeviceUserClient, IOUserClient)

bool XnuDrm::start(IOService *provider) {
    if (!IOService::start(provider)) return false;
    if (bridgeInit()) {
        setProperty("IOUserClientClass", "AGXDeviceUserClient");
        registerService();
        IOLog("XnuDrm: GPU bridge ready\n");
    } else {
        IOLog("XnuDrm: GPU bridge unavailable (remote vGPU disabled)\n");
    }
    return true;
}

bool AGXDeviceUserClient::initWithTask(task_t owningTask, void *securityID, UInt32 type) {
    if (type != XNUDRM_CONNECT_TYPE) return false;
    if (!IOUserClient::initWithTask(owningTask, securityID, type)) return false;
    if (!bridgeInit()) return false;
    if (!(fLock = IOLockAlloc())) return false;
    fTask = owningTask;
    xnudrm_hdr r = {};
    long n = simple(XNUDRM_OPEN, XNUDRM_VERSION, 0, &r);
    if (n < 0 || r.status) {
        IOLog("XnuDrm: host did not open a client (%ld, %d)\n", n, n < 0 ? 0 : r.status);
        return false;
    }
    fClient = r.client;
    return fClient != 0;
}

long AGXDeviceUserClient::simple(uint32_t op, uint64_t a0, uint64_t a1, xnudrm_hdr *reply) {
    IOLockLock(gCallLock);
    xnudrm_hdr *h = reinterpret_cast<xnudrm_hdr *>(gIn);
    *h = (xnudrm_hdr){ .magic = XNUDRM_MAGIC, .op = op, .client = fClient, .arg0 = a0, .arg1 = a1 };
    long n = hostcall(static_cast<uint32_t>(sizeof(*h)));
    if (n >= 0) *reply = *reinterpret_cast<const xnudrm_hdr *>(gOut);
    IOLockUnlock(gCallLock);
    return n;
}

IOReturn AGXDeviceUserClient::doCall(IOExternalMethodArguments *a) {
    user_addr_t in = a->scalarInput[0], out = a->scalarInput[2];
    uint64_t inlen = a->scalarInput[1], outmax = a->scalarInput[3];
    if (inlen < sizeof(xnudrm_hdr) || inlen > sizeof(xnudrm_hdr) + XNUDRM_MAX_MSG) return kIOReturnBadArgument;
    IOLockLock(gCallLock);
    IOReturn ret = kIOReturnSuccess;
    xnudrm_hdr *h = reinterpret_cast<xnudrm_hdr *>(gIn);
    long n = -1;
    if (copyin(in, gIn, static_cast<size_t>(inlen))) { ret = kIOReturnVMError; goto done; }
    h->magic = XNUDRM_MAGIC;
    h->client = fClient;
    h->payload_len = static_cast<uint32_t>(inlen - sizeof(*h));
    if (h->op != XNUDRM_IOCTL && h->op != XNUDRM_FENCE_WAIT && h->op != XNUDRM_FENCE_CLOSE) {
        ret = kIOReturnUnsupported;
        goto done;
    }
    n = hostcall(static_cast<uint32_t>(inlen));
    if (n < 0) {
        IOLog("XnuDrm: hostcall failed (%ld)\n", n);
        ret = kIOReturnNotResponding;
        goto done;
    }
    if (static_cast<uint64_t>(n) > outmax) { ret = kIOReturnNoSpace; goto done; }
    if (copyout(gOut, out, static_cast<size_t>(n))) { ret = kIOReturnVMError; goto done; }
    a->scalarOutput[0] = static_cast<uint64_t>(n);
done:
    IOLockUnlock(gCallLock);
    return ret;
}

IOReturn AGXDeviceUserClient::doSurfaceMap(IOExternalMethodArguments *a) {
    IOService *sv = getProvider();
    if (!sv) return kIOReturnNotAttached;
    unsigned slot = 0;
    IOLockLock(fLock);
    for (; slot < fNSurfaces && fSurfaces[slot]; slot++) ;
    if (slot == fNSurfaces) {
        unsigned nn = fNSurfaces ? fNSurfaces * 2u : 16u;
        IOMemoryMap **m = static_cast<IOMemoryMap **>(IOMallocZeroData(nn * sizeof(*m)));
        if (m) {
            if (fSurfaces) {
                memcpy(m, fSurfaces, fNSurfaces * sizeof(*m));
                IOFreeData(fSurfaces, fNSurfaces * sizeof(*m));
            }
            fSurfaces = m;
            fNSurfaces = nn;
        }
    }
    IOMemoryMap *map = nullptr;
    uint64_t offset = 0;
    IOReturn ret = slot < fNSurfaces
        ? sv->callPlatformFunction("XnuSurfaceMap", false, fTask,
                                   reinterpret_cast<void *>(a->scalarInput[0]), &map, &offset)
        : kIOReturnNoMemory;
    if (ret == kIOReturnSuccess) {
        fSurfaces[slot] = map;
        a->scalarOutput[0] = map->getAddress();
        a->scalarOutput[1] = map->getLength();
        a->scalarOutput[2] = offset;
    }
    IOLockUnlock(fLock);
    return ret;
}

IOReturn AGXDeviceUserClient::doSurfaceUnmap(IOExternalMethodArguments *a) {
    IOMemoryMap *map = nullptr;
    IOLockLock(fLock);
    for (unsigned i = 0; i < fNSurfaces && !map; i++) {
        if (fSurfaces[i] && fSurfaces[i]->getAddress() == a->scalarInput[0]) {
            map = fSurfaces[i];
            fSurfaces[i] = nullptr;
        }
    }
    IOLockUnlock(fLock);
    if (!map) return kIOReturnBadArgument;
    map->release();
    return kIOReturnSuccess;
}

IOReturn AGXDeviceUserClient::doSetCaps(IOExternalMethodArguments *a) {
    if (!a->structureInput || a->structureInputSize < 16 || a->structureInputSize > 4096) return kIOReturnBadArgument;
    uid_t uid = kauth_cred_getuid(kauth_cred_get());
    if (uid != 0 && uid != 88) return kIOReturnNotPermitted;
    IOService *sv = getProvider();
    if (!sv) return kIOReturnNotAttached;
    OSData *d = OSData::withBytes(a->structureInput, a->structureInputSize);
    if (!d) return kIOReturnNoMemory;
    IOLockLock(gCallLock);
    IOReturn ret = kIOReturnExclusiveAccess;
    if (!sv->getProperty("XnuMetalCaps")) {
        ret = sv->setProperty("XnuMetalCaps", d) ? kIOReturnSuccess : kIOReturnNoMemory;
    }
    IOLockUnlock(gCallLock);
    d->release();
    return ret;
}

IOReturn AGXDeviceUserClient::externalMethod(uint32_t selector, IOExternalMethodArguments *a,
                                             IOExternalMethodDispatch *, OSObject *, void *) {
    switch (selector) {
    case 0:
        if (a->scalarInputCount != 4 || a->scalarOutputCount != 1) return kIOReturnBadArgument;
        return doCall(a);
    case 3:
        return doSetCaps(a);
    case 5:
        if (a->scalarInputCount != 1 || a->scalarOutputCount != 3) return kIOReturnBadArgument;
        return doSurfaceMap(a);
    case 6:
        if (a->scalarInputCount != 1) return kIOReturnBadArgument;
        return doSurfaceUnmap(a);
    default:
        return kIOReturnUnsupported;
    }
}

IOReturn AGXDeviceUserClient::clientClose() {
    IOLockLock(fLock);
    for (unsigned i = 0; i < fNSurfaces; i++) OSSafeReleaseNULL(fSurfaces[i]);
    IOLockUnlock(fLock);
    if (fClient) {
        xnudrm_hdr r = {};
        simple(XNUDRM_CLOSE, 0, 0, &r);
        fClient = 0;
    }
    terminate();
    return kIOReturnSuccess;
}

void AGXDeviceUserClient::free() {
    if (fSurfaces) IOFreeData(fSurfaces, fNSurfaces * sizeof(*fSurfaces));
    if (fLock) IOLockFree(fLock);
    IOUserClient::free();
}

extern "C" {
kern_return_t native_kext_start(kmod_info_t *, void *) { return KERN_SUCCESS; }
kern_return_t native_kext_stop(kmod_info_t *, void *) { return KERN_SUCCESS; }
}
