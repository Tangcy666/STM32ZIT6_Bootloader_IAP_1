#!/usr/bin/env python3
"""分阶段测速：对不同镜像大小分别记录擦除 / 传输 / 校验+写头耗时。

用法: python tools/iap_bench.py [--port COM3]
要求: 设备已在 Bootloader 升级模式（可先执行 iap_host.py enter-boot）。
测试完成后建议重新下载真实 App。
"""
import argparse
import sys
import time

import iap_host as iap

SIZES = [
    (16 * 1024, "16 KB"),
    (32 * 1024, "32 KB"),
    (64 * 1024, "64 KB"),
    (128 * 1024, "128 KB"),
    (132 * 1024, "132 KB"),
    (256 * 1024, "256 KB"),
    (512 * 1024, "512 KB"),
    (1024 * 1024, "1 MB"),
    (1920 * 1024, "1920 KB(上限)"),
]


def make_image(size: int) -> bytes:
    img = bytearray(((i * 7 + 0x5A) & 0xFF) for i in range(size))
    img[iap.HDR_OFFSET:iap.HDR_OFFSET + iap.HDR_SIZE] = b"\xFF" * iap.HDR_SIZE
    return bytes(img)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", default="COM3")
    ap.add_argument("--sizes", default="", help="逗号分隔的 KB 尺寸，留空则测全部")
    args = ap.parse_args()

    sizes = SIZES
    if args.sizes:
        want = {int(x) * 1024 for x in args.sizes.split(",") if x.strip()}
        sizes = [(s, l) for s, l in SIZES if s in want]
        if not sizes:
            raise SystemExit("指定的尺寸不在预设列表中")

    dev = iap.BL(args.port)
    rows = []
    try:
        print(dev.ping())
        print(f"{'size':<14}{'sec':>4}{'erase':>9}{'transfer':>10}{'verify':>8}{'total':>9}{'KB/s':>9}")
        for size, label in sizes:
            img = make_image(size)
            crc = iap.crc32_ieee(img)
            sectors = max(1, (size + 0x1FFFF) // 0x20000)

            t0 = time.time()
            dev.begin(size, crc, sectors)
            t1 = time.time()

            off = 0
            while off < size:
                n = min(iap.CHUNK, size - off, iap.BLOCK - (off % iap.BLOCK))
                acked = dev.data(off, img[off:off + n])
                off = acked if acked else off + n
            t2 = time.time()

            dev.end(crc)
            t3 = time.time()

            rows.append((label, sectors, t1 - t0, t2 - t1, t3 - t2, t3 - t0))
            print(f"{label:<14}{sectors:>4}{t1 - t0:>8.2f}s{t2 - t1:>9.2f}s{t3 - t2:>7.2f}s{t3 - t0:>8.2f}s"
                  f"{size / 1024 / (t2 - t1):>8.1f}")
    finally:
        dev.close()

    print("\n汇总（典型值）：")
    for label, sec, te, tt, tv, tot in rows:
        print(f"  {label:<14} 擦除 {te:5.2f}s  传输 {tt:6.2f}s  校验 {tv:4.2f}s  合计 {tot:6.2f}s")


if __name__ == "__main__":
    sys.exit(main())
