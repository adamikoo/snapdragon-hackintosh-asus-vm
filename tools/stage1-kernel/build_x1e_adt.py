#!/usr/bin/env python3
"""Generate a minimal Apple Device Tree (ADT) for Lenovo Yoga Slim 7x (X1E80100).

ADT binary encoding and CHRP NVRAM proxy structure follow UniXNU
(`refs/UniXNU_UniXNU/scripts/unixnu/devicetree.py`, BSD-2-Clause-Patent).
Hardware values come from on-device Stage 0 measurements on Yoga Slim 7x:
  - 12x Oryon CPUs across 3 clusters (MPIDR Aff2 = 0..2), 19.2 MHz CNTVCT
  - GICv3: GICD 0x17000000 (64 KiB), GICR 0x17080000 (3 MiB), stride 0x40000
  - PSCI method: smc
  - Contiguous ConventionalMemory window: 0x880000000 .. 0x1000000000 (30 GiB)
"""
import argparse
import os
import re
import struct
import sys
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from board_profiles import load_board, parse_hex  # noqa: E402


def adt_node(name: str, properties=(), children=()) -> bytes:
    props = [("name", name.encode("ascii") + b"\0"), *properties]
    out = struct.pack("<II", len(props), len(children))
    for key, data in props:
        kbytes = key.encode("ascii")
        if len(kbytes) > 31:
            raise ValueError(f"ADT property name exceeds 31 bytes: {key}")
        out += struct.pack("<32sI", kbytes, len(data))
        out += data + bytes((-len(data)) % 4)
    return out + b"".join(children)


def u32(val: int) -> bytes:
    return struct.pack("<I", val)


def u64(val: int) -> bytes:
    return struct.pack("<Q", val)


def cstr(text: str) -> bytes:
    return text.encode("ascii") + b"\0"


_UUID_RE = re.compile(r"^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$")


def _load_machine_env() -> dict:
    """Read KEY=VALUE pairs from $X1E_MACHINE_ENV or <repo>/config/machine.env; the environment wins."""
    path = Path(os.environ.get("X1E_MACHINE_ENV", Path(__file__).resolve().parents[2] / "config" / "machine.env"))
    values = {}
    if path.is_file():
        for line in path.read_text().splitlines():
            line = line.strip()
            if line and not line.startswith("#") and "=" in line:
                key, val = line.split("=", 1)
                values[key.strip()] = val.strip().strip('"').strip("'")
    for key in list(values) + [k for k in os.environ if k.startswith("X1E_")]:
        if key in os.environ:
            values[key] = os.environ[key]
    return values


def machine_identity() -> dict:
    env = _load_machine_env()
    missing = [k for k in ("X1E_SERIAL", "X1E_MLB", "X1E_ECID", "X1E_MAC_PREFIX", "X1E_ROOT_UUID", "X1E_BOOT_UUID")
               if not env.get(k)]
    if missing:
        raise SystemExit("config/machine.env is missing " + ", ".join(missing) +
                         " (run tools/gen-identity.py and tools/detect-disk-layout.py, see docs/*/install.md)")
    mac = bytes(int(b, 16) for b in env["X1E_MAC_PREFIX"].split(":"))
    if len(mac) != 4 or not (mac[0] & 0x02) or (mac[0] & 0x01):
        raise SystemExit("X1E_MAC_PREFIX must be 4 locally administered unicast bytes, e.g. 02:ab:cd:ef")
    out = {
        "serial": env["X1E_SERIAL"],
        "mlb": env["X1E_MLB"],
        "ecid": int(env["X1E_ECID"], 16),
        "mac_prefix": mac,
        "root_uuid": env["X1E_ROOT_UUID"].upper(),
        "boot_uuid": env["X1E_BOOT_UUID"].upper(),
    }
    for key in ("root_uuid", "boot_uuid"):
        if not _UUID_RE.match(out[key]):
            raise SystemExit(f"X1E_{key.upper()} is not a UUID: {out[key]}")
    return out


def empty_nvram_proxy():
    def header(name: bytes, size: int) -> bytearray:
        raw = bytearray(struct.pack("<BBH12s", 0x70, 0, size // 16, name))
        checksum = sum(raw)
        while checksum > 255:
            checksum = (checksum & 255) + (checksum >> 8)
        raw[1] = checksum
        return raw

    image = bytearray(8192)
    image[:16] = header(b"nvram", 32)
    image[32:48] = header(b"common", 16 + 2048)
    free_at = 32 + 16 + 2048
    image[free_at : free_at + 16] = header(b"free", len(image) - free_at)
    struct.pack_into("<I", image, 16, zlib.adler32(image[20:]))
    return [
        ("nvram-bank-size", u32(len(image))),
        ("nvram-bank-count", u32(1)),
        ("nvram-current-bank", u32(0)),
        ("nvram-proxy-data", bytes(image)),
    ]


# Model identity presets. Mac17,9 = MacBook Pro 14-inch M5 Pro: inferred (2026-12-08) from macOS 27.2.1 (26B131)'s
# AppleTopCaseDriverV2 actuator revisions, which follow the M4 Pro/Max order (Mac16,5..8 = 16" Max, 14" Max, 16" Pro, 14" Pro,
# revisions 11/10/11/10) for Mac17,6..9 (11/10/11/10). The model / regulatory numbers of the M5 Pro are not known: kept from Mac16,1.
IDENTITIES = {
    "Mac16,1": dict(desc="MacBook Pro (14-inch, Nov 2024)", soc="Apple M4 Pro", gpu="Apple M4 Pro GPU (Adreno X1-85)"),
    "Mac17,9": dict(desc="MacBook Pro (14-inch, M5 Pro)", soc="Apple M5 Pro", gpu="Apple M5 Pro GPU (Adreno X1-85)"),
    # 4.86/4.94 (2026-12-09): 完整 Mac17,11 / K114cAP (14-inch PROLED XDR Display) 外形与 MobileGestalt 属性，
    # 来自 UniXNU profiles/os/macos-27.3-26C5035r/profile.toml (BSD-2-Clause-Patent) 与 26B8132/26C60 官方 DeviceTree.k114cap.im4p；
    # 随着 26C60 CoreTypes.bundle 已补齐 Mac17,11 静态 UTType 与灵动岛笔记本图标，root_model 直接设为原生 "Mac17,11"。
    "Mac17,11": dict(
        root_model="Mac17,11",
        product_name="MacBook Pro (14-inch PROLED XDR Display)",
        desc="MacBook Pro (14-inch PROLED XDR Display)",
        soc="Apple M5 Pro",
        gpu="Apple M5 Pro GPU (Adreno X1-85)",
        target_type="K114c",
        target_sub_type="K114cAP",
        unique_model="K114cAP",
        fallback="Mac17,7",
        regulatory="A3375",
        product_id=bytes.fromhex("d7d8c529da92e037b5c4ef4d7b51765b657f1de5"),
        front_cam_offset=bytes.fromhex("00000000e12a0000e20000006400000000000000"),
        gamut="Rec2020",
        proled_k114=True,
    ),
}


DEFAULT_SOC = "x1e80100-83ed"
SOC_PROFILES = {
    # Yoga Slim 7x 83ED 32 GiB (Snapdragon X Elite X1E-78-100): 12 cores in 4+4+4, 8P+4E, 30 GiB high DRAM.
    "x1e80100-83ed": {
        "mpidrs": (
            0x00000, 0x00100, 0x00200, 0x00300,
            0x10000, 0x10100, 0x10200, 0x10300,
            0x20000, 0x20100, 0x20200, 0x20300,
        ),
        "dram_base": 0x880000000,
        "dram_size": 0x780000000,
        "ecore_count": 4,
    },
    # Yoga Slim 7 14Q8X9 83ED 16 GiB (Snapdragon X Plus X1P-64-100): 10 online cores in 4+3+3
    # (cpu7 / 0x10300 and cpu11 / 0x20300 fused off), 14 GiB high DRAM, 7P+3E.
    "x1p-64-100-16g": {
        "mpidrs": (
            0x00000, 0x00100, 0x00200, 0x00300,
            0x10000, 0x10100, 0x10200,
            0x20000, 0x20100, 0x20200,
        ),
        "dram_base": 0x880000000,
        "dram_size": 0x380000000,
        "ecore_count": 3,
    },
    # ASUS Vivobook S 15 S5507QA (Snapdragon X Elite X1E-78-100, 16 GB LPDDR5X).
    # 12 online cores in the same 4+4+4 Oryon clusters as the 32 GB X1E-78-100, 8P+4E.
    # High DRAM is 14 GiB because 16 GiB total minus the un-adopted low 2 GiB window;
    # this assumes the same memory map as the upstream 16 GB x1p-64-100 profile.
    # UNVERIFIED on ASUS firmware: capture with tools/asus/collect-diagnostics.sh.
    "x1e-78-100-16g": {
        "mpidrs": (
            0x00000, 0x00100, 0x00200, 0x00300,
            0x10000, 0x10100, 0x10200, 0x10300,
            0x20000, 0x20100, 0x20200, 0x20300,
        ),
        "dram_base": 0x880000000,
        "dram_size": 0x380000000,
        "ecore_count": 4,
    },
    # QEMU aarch64 "virt" guest with 8 GiB RAM at 0x40000000 (no Snapdragon DRAM map).
    # MPIDRs are the values QEMU virt exposes for -smp 8; verify and override with --mpidrs
    # if the guest sees a different MPIDR layout.
    "vm-aarch64-virt": {
        "mpidrs": (
            0x00000, 0x00001, 0x00002, 0x00003,
            0x00004, 0x00005, 0x00006, 0x00007,
        ),
        "dram_base": 0x40000000,
        "dram_size": 0x200000000,
        "ecore_count": 2,
    },
}
VM_SOC = "vm-aarch64-virt"
_DEFAULT_PROFILE = SOC_PROFILES[DEFAULT_SOC]
# Guardrail: X1EWifi.cpp allocates its 32-bit coherent DMA pool from un-adopted < 4 GiB free runs.
MIN_HIGH_DRAM_BASE = 0x100000000


def parse_mpidrs(text: str) -> list[int]:
    vals = [int(tok.strip(), 0) for tok in text.split(",") if tok.strip()]
    if not vals:
        raise ValueError("MPIDR list must not be empty")
    if len(set(vals)) != len(vals):
        raise ValueError(f"Duplicate MPIDR in list: {text}")
    return vals


def build_adt(window_gib: int = 4, for_kc: bool = False, lp_sip0: int = 0, include_ramdisk: bool = True, include_addon: bool = False,
              display_gamut: str = "", ecore_count: int = _DEFAULT_PROFILE["ecore_count"], identity: str = "Mac17,9", root_model: str = "",
              dram_base: int = _DEFAULT_PROFILE["dram_base"], dram_size: int = _DEFAULT_PROFILE["dram_size"],
              mpidrs=_DEFAULT_PROFILE["mpidrs"], board: dict | None = None,
              soc_mpidrs=_DEFAULT_PROFILE["mpidrs"]) -> bytes:
    ident = IDENTITIES[identity]
    board = board if board is not None else load_board()
    is_vm = board["kind"] == "vm"
    if not (1 <= window_gib <= 30) or (window_gib * 1024) % 2 != 0:
        raise ValueError("DarwinBoot window must be 1..30 GiB")
    if not is_vm and dram_base < MIN_HIGH_DRAM_BASE:
        raise ValueError(
            f"dram-base ({dram_base:#x}) must be >= 4 GiB ({MIN_HIGH_DRAM_BASE:#x}) "
            "to keep < 4 GiB RAM un-adopted for X1EWifi 32-bit DMA"
        )
    if dram_size <= 0 or (dram_size & 0x1fffff) != 0:
        raise ValueError(f"dram-size ({dram_size:#x}) must be a positive multiple of 2 MiB")
    window_bytes = window_gib << 30
    if window_bytes > dram_size or dram_base + dram_size >= 1 << 64:
        raise ValueError("DarwinBoot window must fit inside the high DRAM range")
    mpidr_list = list(mpidrs)
    # The first CPU is marked running. The governor maps only the 3 x 4 physical slots.
    if not mpidr_list or mpidr_list[0] != 0:
        raise ValueError("MPIDR list must start with the boot CPU (0)")
    if any(mpidr not in soc_mpidrs for mpidr in mpidr_list):
        raise ValueError(f"MPIDR outside the selected SoC profile: {mpidr_list}")
    if len(set(mpidr_list)) != len(mpidr_list):
        raise ValueError("MPIDR list must not contain duplicates")
    if not 0 <= ecore_count < len(mpidr_list):
        raise ValueError("E-core count must leave at least one P-core")
    if len(mpidr_list) >= 4 and ecore_count < 2:
        raise ValueError(
            f"ecore_count={ecore_count} is unsafe for {len(mpidr_list)} CPUs: "
            "sched_amp requires >= 2 E-cores to prevent UTILITY/BG queue stalls"
        )

    # Per-machine identity (serial / MLB / ECID / MACs) comes from config/machine.env, generated by
    # tools/gen-identity.py. Every install must use its own values; nothing is hard-coded here.
    mid = machine_identity()
    serial_number = mid["serial"]
    mlb_serial = mid["mlb"]
    ecid = mid["ecid"]
    prov_udid = f"00008132-{ecid:016X}"
    en0_mac = mid["mac_prefix"] + bytes([0x00, 0x01])
    wifi_mac = mid["mac_prefix"] + bytes([0x00, 0x02])
    bt_mac = mid["mac_prefix"] + bytes([0x00, 0x03])

    chosen_props = [
        ("random-seed", os.urandom(256)),
        ("dram-base", u64(dram_base)),
        ("dram-size", u64(dram_size)),
        ("dram-type", cstr(board.get("dram_type", "LPDDR5X"))),
        ("dram-vendor", cstr(board.get("dram_vendor", "Samsung"))),
        ("darwinboot-memory-size", u64(window_bytes)),
        ("darwinboot-memory-outside", bytes(16 * 16)),
        *empty_nvram_proxy(),
        ("debug-enabled", u32(1)),
        ("chip-id", u32(0xfe00)),
        ("board-id", u32(0x20)),
        ("unique-chip-id", u64(ecid)),
        ("die-id", u64(ecid)),
        ("mlb-serial-number", cstr(mlb_serial)),
        ("provisioning-udid", cstr(prov_udid)),
        ("mac-address-en0", en0_mac),
        # Like iBoot on a Mac: MobileGestalt's Wi-Fi address (UDID inputs) reads /chosen mac-address-wifi0 first; without it every
        # process computing the UDID waited 5 s for an IONetworkController match ("giving up waiting for match", then "Could not
        # get wifi address"), e.g. system_profiler SPHardwareDataType / System Information. Locally administered, stable.
        ("mac-address-wifi0", wifi_mac),
        ("mac-address-bluetooth0", bt_mac),
        ("osenvironment", cstr("main")),
        ("crypto-hash-method", cstr("sha2-384")),
        ("security-domain", u32(1)),
        ("certificate-production-status", u32(0)),
        ("effective-production-status-ap", u32(0)),
        ("certificate-security-mode", u32(0)),
        ("effective-security-mode-ap", u32(0)),
        ("gpu-model", cstr(ident["gpu"])),
        ("gpu-core-count", u32(12)),
    ]
    memmap_props = []
    if for_kc:
        # macOS 27 AppleImage4 requires /chosen/boot-manifest-hash (48-byte SHA-384)
        # to initialize its nonce magazine; DarwinBoot fills 16-byte {pa, len} in memory-map.
        chosen_props.append(("boot-manifest-hash", bytes(48)))
        # Stage 2.2b: APFS root volume matching + preboot UUID + minimal SysCfg v2 ('SCfg')
        # Note: explicit rd=md0 boot-arg still overrides root-matching for Stage 1.3/2.2a RAMDisk entries.
        root_uuid = mid["root_uuid"]   # APFS System volume ("Macintosh HD") UUID
        boot_uuid = mid["boot_uuid"]   # APFS Volume Group / Data volume UUID (Preboot/<uuid>)
        root_matching = (
            "<dict><key>IOProviderClass</key><string>IOMedia</string>"
            "<key>IOPropertyMatch</key><dict><key>UUID</key>"
            f"<string>{root_uuid}</string></dict></dict>"
        )
        chosen_props.extend([
            ("root-matching", cstr(root_matching)),
            ("boot-uuid", cstr(boot_uuid)),
            ("apfs-preboot-uuid", cstr(boot_uuid)),
            ("syscfg-v2-data", b"\xff" * 24),
            ("firmware-version", cstr("iBoot-13822.61.12")),
            ("system-firmware-version", cstr("iBoot-13822.61.12")),
            ("booter-version", cstr("iBoot-13822.61.12")),
            ("chip-epoch", u32(0)),
            ("mix-n-match-prevention-status", u32(0)),
        ])
        memmap_props = [
            ("TrustCache", bytes(16)),
        ]
        if include_ramdisk:
            memmap_props.append(("RAMDisk", bytes(16)))
        if include_addon:
            # Stage 5 W4: DarwinBoot fills {pa, len} of <kernel>.gpuaddon here (WCN7850 firmware for X1EWifi).
            # Must be present exactly when the .gpuaddon file is next to the kernel, or DarwinBoot refuses to boot.
            memmap_props.append(("GpuAddon", bytes(16)))

    asmb_node = adt_node("asmb", properties=[("lp-sip0", u64(lp_sip0)), ("lp-sip1", u32(1))])
    chosen_node = adt_node(
        "chosen",
        properties=chosen_props,
        children=[adt_node("memory-map", properties=memmap_props), adt_node("manifest-properties"), asmb_node],
    )

    if is_vm:
        psci_method = board.get("psci", {}).get("method", "hvc")
        cpu_compatible = board.get("cpu_compatible", "arm,armv8")
        timebase_hz = int(board.get("timebase_hz", 62500000))
        vmm_present = 1
    else:
        psci_method = "smc"
        cpu_compatible = "qcom,oryon"
        timebase_hz = 19200000
        vmm_present = 0

    cpu_children = []
    # XNU's AMP scheduler (sched_amp) routes QOS_CLASS_UTILITY and QOS_CLASS_BACKGROUND
    # exclusively to E-cores via sched_amp_qos_max_parallelism() -> ecore_set->cpu_set_count.
    # If all Oryon cores are marked 'P', ecore_set is NULL (ecount == 0), so workqueue
    # sets wq_max_parallelism[UTILITY/BG] = 0 and no UTILITY/BACKGROUND dispatch blocks ever run
    # (breaking System Information.app and other macOS services). Mark the trailing cores
    # as 'E' (12-core 83ED default: cpu8..cpu11, 8P+4E; 10-core X1P-64-100 profile: 7P+3E).
    pcore_count = len(mpidr_list) - ecore_count
    for idx, mpidr in enumerate(mpidr_list):
        ctype = ord("P") if idx < pcore_count else ord("E")
        cpu_children.append(
            adt_node(
                f"cpu{idx}",
                properties=[
                    ("reg", u32(mpidr)),
                    ("state", cstr("running" if idx == 0 else "waiting")),
                    ("device_type", cstr("cpu")),
                    ("compatible", cstr(cpu_compatible)),
                    ("timebase-frequency", u32(timebase_hz)),
                    ("cluster-type", u32(ctype)),
                ],
            )
        )
    cpus_node = adt_node("cpus", children=cpu_children)

    psci_node = adt_node(
        "psci",
        properties=[
            ("compatible", cstr("arm,psci-1.0")),
            ("method", cstr(psci_method)),
        ],
    )

    # Native boards describe the X1E80100 GIC at 0x17000000 inside arm-io (base 0x17000000, size 16 MiB).
    # The VM board describes the QEMU aarch64 "virt" GICv3 instead and omits all Snapdragon MMIO devices.
    arm_io_base, arm_io_size = 0x17000000, 0x01000000
    if is_vm:
        gic = board["gic"]
        gic_dist = parse_hex(gic["dist_base"])
        gic_dist_size = parse_hex(gic["dist_size"])
        gic_redist = parse_hex(gic["redist_base"])
        gic_redist_size = parse_hex(gic["redist_size"])
        gic_stride = parse_hex(gic["stride"])
        arm_io_base = gic_dist
        arm_io_size = max(gic_dist_size, (gic_redist - gic_dist) + gic_redist_size)
        intc_node = adt_node(
            "intc",
            properties=[
                ("compatible", cstr("arm,gic-v3")),
                ("reg", struct.pack("<QQQQ", 0x0, gic_dist_size, gic_redist - gic_dist, gic_redist_size)),
                ("redistributor-stride", u64(gic_stride)),
                ("#interrupt-cells", u32(4)),
                ("#address-cells", u32(0)),
                ("interrupt-controller", b""),
            ],
        )
        devices = [intc_node]
    else:
        # arm-io base = 0x17000000, size = 0x01000000 (16 MiB)
        # GICD: offset 0x0, size 0x10000 -> 0x17000000
        # GICR: offset 0x80000, size 0x300000 -> 0x17080000
        intc_node = adt_node(
            "intc",
            properties=[
                ("compatible", cstr("arm,gic-v3")),
                ("reg", struct.pack("<QQQQ", 0x0, 0x10000, 0x80000, 0x300000)),
                ("redistributor-stride", u64(0x40000)),
                ("#interrupt-cells", u32(4)),
                ("#address-cells", u32(0)),
                ("interrupt-controller", b""),
            ],
        )
        gpu_node = adt_node(
            "gpu",
            properties=[
                ("compatible", cstr("paravirtualizedgraphics,gpu")),
            ],
        )

        def hid_node(node_name: str, product: str, cfg: dict, key: str) -> bytes:
            props = [
                ("compatible", cstr("snapintosh,geni-i2c-hid")),
                ("snapintosh,geni-phys", u64(parse_hex(cfg["geni_phys"]))),
                ("snapintosh,gpio-phys", u64(parse_hex(cfg["gpio_phys"]))),
                ("snapintosh,hid-address", u32(cfg["hid_address"])),
                ("snapintosh,hid-descriptor-reg", u32(cfg["hid_descriptor_reg"])),
            ]
            if cfg.get("vendor_product"):
                vid, pid = cfg["vendor_product"]
                props.append(("snapintosh,hid-vendor-product", struct.pack("<II", vid, pid)))
            props += [
                ("snapintosh,bus-hz", u32(cfg["bus_hz"])),
                ("snapintosh,poll-us", u32(cfg["poll_us"])),
                ("snapintosh,irq-policy", u32(cfg["irq_policy"])),
                ("snapintosh,attention", struct.pack("<II", *cfg["attention"])),
                ("snapintosh,hid-product", cstr(product)),
            ]
            return adt_node(node_name, properties=props)

        i2c_hid = board.get("i2c_hid") or {}
        products = board.get("hid_products") or {}
        devices = [intc_node, gpu_node]
        for node_name, cfg_key, product_key in (
            ("i2c-hid-kbd", "keyboard", "keyboard"),
            ("i2c-hid-tpd", "touchpad", "touchpad"),
            ("i2c-hid-ts", "touchscreen", "touchscreen"),
        ):
            cfg = i2c_hid.get(cfg_key)
            product = products.get(product_key)
            if cfg and product:
                devices.append(hid_node(node_name, product, cfg, cfg_key))
        bt_cfg = board.get("bluetooth")
        if bt_cfg:
            devices.append(adt_node(
                "bluetooth",
                properties=[
                    ("device_type", cstr("bluetooth")),
                    ("compatible", cstr(bt_cfg.get("compatible", "qcom,wcn7850-bt"))),
                    ("transport-encoding", u32(bt_cfg.get("transport_encoding", 1))),
                    ("transport-speed", u32(bt_cfg.get("transport_speed", 3200000))),
                    ("local-mac-address", bt_mac),
                ],
            ))
        if os.environ.get("X1E_KC_PROFILE") in ("26C60", "26C60-control"):
            devices.append(adt_node(
                "ane",
                properties=[
                    ("device_type", cstr("ane")),
                    ("compatible", cstr("ane,t8132")),
                    ("ane-type", u32(0xd0)),
                ],
            ))
    arm_io_node = adt_node(
        "arm-io",
        properties=[
            ("device_type", cstr("arm-io")),
            ("soc-generation", cstr("H16G")),
            ("#address-cells", u32(2)),
            ("#size-cells", u32(2)),
            ("ranges", struct.pack("<QQQ", 0, arm_io_base, arm_io_size)),
        ],
        children=devices,
    )

    product_props = [
        ("product-name", cstr(ident.get("product_name", "MacBook Pro"))),
        ("product-description", cstr(ident["desc"])),
        ("product-soc-name", cstr(ident["soc"])),
        ("sub-product-type", cstr(identity)),
        ("unique-model", cstr(ident.get("unique_model", identity))),
        *([("fdr-product-type", cstr(identity)), ("compatible-device-fallback", cstr(ident["fallback"]))]
          if "fallback" in ident else []),
        ("partition-style", cstr("macOS")),
    ]
    if ident.get("proled_k114"):
        gamut_val = display_gamut if display_gamut else ident["gamut"]
        product_props.extend([
            ("product-id", ident["product_id"]),
            ("front-cam-offset-from-center", ident["front_cam_offset"]),
            ("compatible-app-variant", cstr("MacFamily20,1")),
            ("app-macho-architecture", cstr("arm64")),
            ("artwork-device-idiom", cstr("mac")),
            ("artwork-display-gamut", cstr(gamut_val)),
            ("ideal-screen-colorspace", cstr("P3A")),
            ("artwork-dynamic-displaymode", cstr("0")),
            ("framebuffer-identifier", cstr("0")),
            ("chrome-identifier", cstr("0")),
            ("graphics-featureset-class", cstr("APPLE10")),
            ("graphics-featureset-fallbacks", cstr("APPLE9:APPLE8:APPLE7:APPLE6:APPLE5:APPLE4:APPLE3:APPLE3v1:APPLE2:APPLE1:GLES2,0")),
            ("mobiledevice-min-ver", cstr("1857")),
            ("udid-version", u32(2)),
            ("artwork-scale-factor", u32(2)),
            ("artwork-device-subtype", u32(1986)),
            ("device-perf-memory-class", u32(16)),
            ("allow-32bit-apps", u32(1)),
            ("oled-display", u32(1)),
            ("has-round-cornered-mac-display", u32(1)),
            ("partially-occluded-display", u32(1)),
            ("supports-burnin-mitigation", u32(1)),
            ("display-mirroring", u32(1)),
            ("sandman-support", u32(1)),
            ("lockdown-certtype", u32(1)),
            ("has-virtualization", u32(1)),
            ("upgradeable-memory", u32(0)),
            ("single-stage-boot", u32(1)),
            ("dual-iboot-support", u32(1)),
            ("atomic-firmware-update-support", u32(1)),
            ("ptp-large-files", u32(1)),
        ])
    elif display_gamut:
        # CoreAnimation picks a 10-bit 2-plane 'b3a8' framebuffer for a wide-gamut display (MobileGestalt's ArtworkDisplayGamut,
        # Mac16,1's table entry is wide); "sRGB" asks for plain 8-bit 'BGRA' (4 B/px, one plane, cheaper to compose and copy).
        product_props.append(("artwork-display-gamut", cstr(display_gamut)))
    product_node = adt_node("product", properties=product_props)

    effective_root_model = root_model if root_model else ident.get("root_model", identity)
    template = [t.replace("{identity}", identity) for t in board["root_compatible"]]
    if "target_sub_type" in ident:
        # 将 target_sub_type (如 K114cAP) 放到 compatible[0] 使 hw.target 与 HWModelStr 匹配真机分支；切勿放入 AppleARM。
        root_compat_list = [ident["target_sub_type"]] + template
        if identity in root_compat_list[1:]:
            root_compat_list.remove(identity)
        root_compat_list.insert(1, identity)
        if effective_root_model != identity and effective_root_model not in root_compat_list:
            root_compat_list.append(effective_root_model)
    else:
        root_compat_list = template
    root_compat = b"".join(x.encode() + b"\0" for x in root_compat_list)
    target_props = ([("target-type", cstr(ident["target_type"])), ("target-sub-type", cstr(ident["target_sub_type"]))]
                    if "target_type" in ident else [])
    return adt_node(
        "device-tree",
        properties=[
            ("compatible", root_compat),
            ("#address-cells", u32(2)),
            ("#size-cells", u32(2)),
            ("model", cstr(effective_root_model)),
            *target_props,
            ("manufacturer", cstr("Apple Inc.")),
            ("serial-number", cstr(serial_number)),
            ("model-number", cstr("MX2H3")),
            ("region-info", cstr("CH/A")),
            ("mlb-serial-number", cstr(mlb_serial)),
            ("regulatory-model-number", cstr(ident.get("regulatory", "A3112"))),
            ("secure-root-prefix", cstr("md")),
        ],
        children=[
            chosen_node,
            cpus_node,
            psci_node,
            arm_io_node,
            adt_node("defaults", properties=[("sleep-disabled", u32(1)), ("vmm-present", u32(vmm_present))]),
            adt_node("options"),
            product_node,
        ],
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--window-gib", type=int, default=4)
    parser.add_argument("--for-kc", action="store_true", help="Include boot-manifest-hash, TrustCache and RAMDisk placeholders")
    parser.add_argument("--no-ramdisk", action="store_true", help="Omit /chosen/memory-map/RAMDisk (required for real APFS libignition boot)")
    parser.add_argument("--addon", action="store_true", help="Add /chosen/memory-map/GpuAddon (needs <kernel>.gpuaddon on the ESP)")
    parser.add_argument("--lp-sip0", type=lambda s: int(s, 0), default=None)
    parser.add_argument("--display-gamut", default="", help='/product artwork-display-gamut, e.g. "sRGB" (empty: use the identity profile)')
    parser.add_argument("--identity", default="Mac17,9", choices=sorted(IDENTITIES), help="Model identity (default Mac17,9 = 14-inch M5 Pro)")
    parser.add_argument("--root-model", default="", help="Override root device-tree 'model' property (default: identity preset)")
    parser.add_argument("--soc", choices=sorted(SOC_PROFILES), default=None,
                        help="SoC profile: x1e80100-83ed (default for native: 12-core 32 GiB), "
                             "x1e-78-100-16g (12-core 16 GiB), x1p-64-100-16g (10-core 16 GiB), vm-aarch64-virt (8 GiB VM)")
    parser.add_argument("--board", default=None,
                        help="Board profile id or JSON (default: $X1E_BOARD or lenovo-yoga-slim-7x-83ed)")
    parser.add_argument("--ecore-count", type=int, default=None,
                        help="Number of trailing CPUs marked cluster-type 'E' for sched_amp (default: profile value)")
    parser.add_argument("--dram-base", type=lambda s: int(s, 0), default=None,
                        help="High DRAM physical base (>= 4 GiB, keeps <4 GiB un-adopted for X1EWifi 32-bit DMA)")
    parser.add_argument("--dram-size", type=lambda s: int(s, 0), default=None,
                        help="High DRAM physical span in bytes (2 MiB aligned)")
    parser.add_argument("--mpidrs", type=parse_mpidrs, default=None,
                        help="Comma-separated hex MPIDR reg values for online CPUs")
    parser.add_argument(
        "--output",
        type=Path,
        default=Path(__file__).resolve().parents[2] / "build/efi/kernel-x1e.macho.adt",
    )
    args = parser.parse_args()
    board = load_board(args.board)
    soc_name = args.soc or (VM_SOC if board["kind"] == "vm" else DEFAULT_SOC)
    if board["kind"] == "vm" and not soc_name.startswith("vm-"):
        raise SystemExit("ERROR: board kind 'vm' needs the vm-aarch64-virt SoC profile")
    if board["kind"] == "native" and soc_name.startswith("vm-"):
        raise SystemExit("ERROR: SoC profile vm-aarch64-virt needs a board with kind 'vm'")
    prof = SOC_PROFILES[soc_name]
    ecore_count = prof["ecore_count"] if args.ecore_count is None else args.ecore_count
    dram_base = prof["dram_base"] if args.dram_base is None else args.dram_base
    dram_size = prof["dram_size"] if args.dram_size is None else args.dram_size
    mpidrs = prof["mpidrs"] if args.mpidrs is None else args.mpidrs
    lp_sip0 = args.lp_sip0 if args.lp_sip0 is not None else (0x2 if args.for_kc else 0x0)
    adt_bytes = build_adt(args.window_gib, for_kc=args.for_kc, lp_sip0=lp_sip0, include_ramdisk=not args.no_ramdisk, include_addon=args.addon,
                          display_gamut=args.display_gamut, ecore_count=ecore_count, identity=args.identity, root_model=args.root_model,
                          dram_base=dram_base, dram_size=dram_size, mpidrs=mpidrs, board=board, soc_mpidrs=prof["mpidrs"])
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes(adt_bytes)
    print(f"Built ADT: {args.output} ({len(adt_bytes)} bytes, board={board['id']}, soc={soc_name}, cpus={len(mpidrs)}, dram={dram_base:#x}+{dram_size:#x}, window={args.window_gib} GiB, for_kc={args.for_kc}, lp_sip0={lp_sip0:#x}, ecores={ecore_count}, identity={args.identity})")


if __name__ == "__main__":
    main()
