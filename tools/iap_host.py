#!/usr/bin/env python3
"""STM32H743 BL 串口 IAP 上位机工具

帧格式: AA 55 | SEQ(2,LE) | CMD(1) | LEN(2,LE) | PAYLOAD | CRC16(2,LE)
  - CRC16-CCITT-FALSE, 覆盖 SEQ..PAYLOAD
  - 应答帧 CMD 最高位置 1
用法:
  python iap_host.py --port COM3 ping
  python iap_host.py --port COM3 info
  python iap_host.py --port COM3 download <image.hex|image.bin>
  python iap_host.py --port COM3 read <addr_hex> <len>
"""
import argparse
import os
import struct
import sys
import time

import serial

HEAD0 = 0xAA
HEAD1 = 0x55
RSP_FLAG = 0x80

CMD_PING = 0x01
CMD_INFO = 0x02
CMD_BEGIN = 0x10
CMD_DATA = 0x11
CMD_END = 0x12
CMD_ABORT = 0x13
CMD_READ = 0x20
CMD_REBOOT = 0x30
CMD_ENTER_BOOT = 0x40

APP_BASE = 0x08020000
APP_MAX_SIZE = 15 * 0x20000
HDR_OFFSET = 0x400
HDR_SIZE = 32
CHUNK = 2048          # 与固件 IAP_PAYLOAD_MAX 对应：4 B offset + 2048 B 数据
READ_CHUNK = 32       # 设备 READ 单帧上限（BL handle_read 校验 1..32）
BLOCK = 0x20000

ACK_TIMEOUT = 1.5          # 覆盖 128 KB 块编程 410-820 ms
BEGIN_TIMEOUT_PER_SECTOR = 3.0
RETRY = 3


def crc16_ccitt(data: bytes, crc: int = 0xFFFF) -> int:
    for b in data:
        crc ^= b << 8
        for _ in range(8):
            crc = ((crc << 1) ^ 0x1021) & 0xFFFF if crc & 0x8000 else (crc << 1) & 0xFFFF
    return crc


def crc32_ieee(data: bytes, crc: int = 0xFFFFFFFF) -> int:
    for b in data:
        crc ^= b
        for _ in range(8):
            crc = (crc >> 1) ^ 0xEDB88320 if crc & 1 else crc >> 1
    return crc ^ 0xFFFFFFFF


class BL:
    def __init__(self, port: str = None, baud: int = 460800, ser=None):
        self.ser = ser if ser is not None else serial.Serial(port, baud, timeout=0.005)
        self.seq = 1
        self._rxbuf = bytearray()

    def close(self):
        self.ser.close()

    def _send(self, cmd: int, payload: bytes) -> int:
        seq = self.seq
        self.seq = (self.seq + 1) & 0xFFFF
        body = struct.pack("<HBH", seq, cmd, len(payload)) + payload
        frame = bytes([HEAD0, HEAD1]) + body + struct.pack("<H", crc16_ccitt(body))
        self.ser.reset_input_buffer()
        self._rxbuf.clear()
        self.ser.write(frame)
        return seq

    def _read_frame(self, timeout: float):
        # 使用跨调用保留的接收缓冲：同一批数据可能包含多帧（App 回显请求帧 + 真实应答）
        deadline = time.time() + timeout
        buf = self._rxbuf
        while True:
            while len(buf) >= 7:
                if buf[0] != HEAD0 or buf[1] != HEAD1:
                    del buf[0]
                    continue
                seq, cmd, ln = struct.unpack_from("<HBH", buf, 2)
                total = 2 + 5 + ln + 2
                if len(buf) < total:
                    break
                body = bytes(buf[2:7 + ln])
                crc_rx = struct.unpack_from("<H", buf, 7 + ln)[0]
                payload = bytes(buf[7:7 + ln])
                del buf[:total]
                if crc16_ccitt(body) != crc_rx:
                    continue
                return seq, cmd, payload
            if time.time() >= deadline:
                return None
            # 只读当前已到达的字节：read(N) 会等满 N 字节或超时，会白等一个 timeout
            pending = self.ser.in_waiting
            chunk = self.ser.read(pending) if pending else self.ser.read(1)
            if chunk:
                buf.extend(chunk)
            else:
                time.sleep(0.002)

    @staticmethod
    def _nak_error(cmd: int, rpl: bytes) -> RuntimeError:
        err = rpl[0]
        extra = struct.unpack_from("<I", rpl, 1)[0]
        names = {0x01: "参数错误", 0x02: "状态错误", 0x03: "CRC 校验失败",
                 0x04: "Flash 操作失败", 0x05: "偏移不连续"}
        hint = "；READ 单帧长度须为 1..32 字节" if cmd == CMD_READ else ""
        return RuntimeError(f"NAK err=0x{err:02X}（{names.get(err, '未知错误')}）"
                            f" extra=0x{extra:08X}{hint}")

    def request(self, cmd: int, payload: bytes = b"", timeout: float = ACK_TIMEOUT):
        """返回 (ok, payload)；失败抛异常"""
        last_err = "no response"
        for _ in range(RETRY):
            seq = self._send(cmd, payload)
            # App 会回显请求帧，但若 App 实现了协议应答（PING/REBOOT），
            # 真实应答紧跟回显到达：跳过回显继续读；只有宽限期后仍无应答才判定"仅回显"
            saw_echo = False
            got = None
            while True:
                frame = self._read_frame(0.25 if saw_echo else timeout)
                if frame is None:
                    break
                rseq, rcmd, rpl = frame
                if rseq == seq and rcmd == cmd and rpl == payload:
                    saw_echo = True
                    continue
                got = frame
                break
            if got is None:
                if saw_echo:
                    raise RuntimeError("设备未处于 Bootloader：收到请求帧回显（App 正在运行）。"
                                       "请先执行 enter-boot")
                last_err = "no response"
                continue
            rseq, rcmd, rpl = got
            if rseq != seq or rcmd != (cmd | RSP_FLAG):
                last_err = (f"帧不匹配：期望 seq={seq} cmd=0x{cmd | RSP_FLAG:02X}，"
                            f"收到 seq={rseq} cmd=0x{rcmd:02X}")
                continue
            # NAK：长度 5（err + extra(4)）。PING(4)/INFO(16) 长度固定；READ 成功应答是
            # 原始数据，可能恰好 5 B，由 read() 按长度判定；其余命令正常应答不会是 5 B
            if len(rpl) == 5 and cmd not in (CMD_PING, CMD_INFO, CMD_READ):
                raise self._nak_error(cmd, rpl)
            return True, rpl
        if last_err == "no response":
            raise RuntimeError(f"cmd 0x{cmd:02X} failed: 无响应（设备可能未在 Bootloader，"
                               "或串口/波特率不正确；请先执行 enter-boot）")
        raise RuntimeError(f"cmd 0x{cmd:02X} failed: {last_err}")

    def ping(self):
        _, pl = self.request(CMD_PING)
        ver = (pl[0] << 8) | pl[1]
        tag = pl[2:4].decode(errors='replace')
        kind = {"BL": "BL", "AP": "App"}.get(tag, "Device")
        return f"{kind} version {ver >> 8}.{ver & 0xFF} tag={tag}"

    def info(self):
        _, pl = self.request(CMD_INFO)
        base, max_size, cur_len, valid = struct.unpack_from("<IIII", pl, 0)
        return {"base": base, "max": max_size, "len": cur_len, "valid": valid}

    def begin(self, total: int, crc: int, sectors: int):
        _, pl = self.request(CMD_BEGIN, struct.pack("<II", total, crc),
                             timeout=5.0 + sectors * BEGIN_TIMEOUT_PER_SECTOR)
        return struct.unpack_from("<I", pl, 0)[0]

    def data(self, offset: int, chunk: bytes):
        _, pl = self.request(CMD_DATA, struct.pack("<I", offset) + chunk)
        return struct.unpack_from("<I", pl, 0)[0]

    def end(self, crc: int):
        self.request(CMD_END, struct.pack("<I", crc), timeout=10.0)

    def reboot(self):
        """重启：等待约 1 s 越过 BL 启动窗口（800 ms），使设备回到 App。"""
        self._send(CMD_REBOOT, b"")
        time.sleep(1.0)

    def read(self, addr: int, length: int) -> bytes:
        """读内存/Flash。设备单帧上限 32 B，这里自动分片拼接。
        设备只校验长度、不校验地址：未编程区读回 0xFF，未映射地址可能令设备无响应。"""
        if length <= 0:
            raise ValueError("读长度须为正整数")
        out = bytearray()
        done = 0
        while done < length:
            n = min(READ_CHUNK, length - done)
            _, pl = self.request(CMD_READ, struct.pack("<IH", addr + done, n))
            if len(pl) != n:
                if len(pl) == 5 and pl[0] == 0x01:
                    raise self._nak_error(CMD_READ, pl)
                raise RuntimeError(f"读应答长度不符：请求 {n} B，收到 {len(pl)} B")
            out.extend(pl)
            done += n
        return bytes(out)


def load_image(path: str) -> bytes:
    """读取 .hex（含 .ihx/.ihex）或 .bin，返回从 APP_BASE 开始的镜像（空洞填 0xFF）。
    其他扩展名一律拒绝，不再默认按 raw bin 处理。"""
    ext = os.path.splitext(path)[1].lower()
    if ext == ".bin":
        with open(path, "rb") as f:
            return f.read()
    if ext not in (".hex", ".ihx", ".ihex"):
        raise SystemExit(
            f"不支持的文件类型 {ext or '（无扩展名）'}（仅支持 .hex / .bin；"
            "若确为原始二进制，请把扩展名改为 .bin）")

    mem = {}
    base = 0
    with open(path, "r", encoding="ascii") as f:
        for line in f:
            line = line.strip()
            if not line.startswith(":"):
                continue
            rec = bytes.fromhex(line[1:])
            n, addr, typ = rec[0], (rec[1] << 8) | rec[2], rec[3]
            payload = rec[4:4 + n]
            if typ == 0x00:
                for i, b in enumerate(payload):
                    mem[base + addr + i] = b
            elif typ == 0x02:
                base = ((payload[0] << 8) | payload[1]) << 4
            elif typ == 0x04:
                base = ((payload[0] << 8) | payload[1]) << 16
    if not mem:
        raise SystemExit("hex 中没有数据记录")
    lo = min(mem)
    hi = max(mem)
    if lo != APP_BASE:
        raise SystemExit(f"镜像起始 0x{lo:08X} 不是 APP_BASE 0x{APP_BASE:08X}，请检查链接地址")
    img = bytearray([0xFF]) * (hi - lo + 1)
    for a, b in mem.items():
        img[a - lo] = b
    return bytes(img)


def crc_with_blank_header(img: bytes) -> int:
    """整包 CRC32：镜像头 32 B 按 0xFF 参与（与 MCU 端一致）"""
    if len(img) <= HDR_OFFSET + HDR_SIZE:
        return crc32_ieee(img)
    buf = bytearray(img)
    buf[HDR_OFFSET:HDR_OFFSET + HDR_SIZE] = b"\xFF" * HDR_SIZE
    return crc32_ieee(bytes(buf))


def download(dev: BL, img: bytes, progress=None):
    """下载镜像。progress(dict) 可选，用于 GUI 显示进度。

    progress 回调收到的字段：
      phase : "erase" | "transfer" | "verify" | "done"
      done / total : 字节数（transfer 阶段）
      elapsed      : 当前阶段耗时
      message      : 可读描述
    """
    def emit(**kw):
        if progress:
            progress(kw)

    total = len(img)
    if total > APP_MAX_SIZE:
        raise SystemExit(f"镜像 {total} 字节超过上限 {APP_MAX_SIZE}")
    crc = crc_with_blank_header(img)
    sectors = max(1, (total + 0x1FFFF) // 0x20000)

    print(f"image {total} B, crc32=0x{crc:08X}, erase {sectors} sector(s)")
    emit(phase="erase", done=0, total=total, elapsed=0.0,
         message=f"擦除 {sectors} 个扇区…")
    t0 = time.time()
    done = dev.begin(total, crc, sectors)
    erase_s = time.time() - t0
    print(f"erase done: {done} sector(s), {erase_s:.1f}s")
    emit(phase="erase", done=0, total=total, elapsed=erase_s,
         message=f"擦除完成（{erase_s:.1f}s）")

    off = 0
    t1 = time.time()
    while off < total:
        n = min(CHUNK, total - off, BLOCK - (off % BLOCK))
        acked = dev.data(off, img[off:off + n])
        off = acked if acked else off + n
        if off % (BLOCK // 4) == 0 or off == total:
            pct = off * 100 // total
            print(f"  {off}/{total} B ({pct}%)", end="\r")
            emit(phase="transfer", done=off, total=total,
                 elapsed=time.time() - t1, message=f"传输 {pct}%")
    print()
    t2 = time.time()
    transfer_s = t2 - t1
    emit(phase="verify", done=total, total=total, elapsed=transfer_s,
         message="校验整包 CRC32 并写入镜像头…")
    dev.end(crc)
    t3 = time.time()
    print(f"transfer {transfer_s:.1f}s, verify+header {t3 - t2:.1f}s, total {t3 - t0:.1f}s")
    emit(phase="done", done=total, total=total, elapsed=t3 - t0,
         message=f"完成：传输 {transfer_s:.1f}s，校验 {t3 - t2:.1f}s，合计 {t3 - t0:.1f}s")
    return {"total": total, "crc": crc, "erase": erase_s,
            "transfer": transfer_s, "verify": t3 - t2, "elapsed": t3 - t0}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", default="COM3")
    ap.add_argument("--baud", type=int, default=460800)
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("ping")
    sub.add_parser("info")
    sub.add_parser("enter-boot")
    sub.add_parser("reboot")
    p_dl = sub.add_parser("download")
    p_dl.add_argument("file")
    p_dl.add_argument("--reboot", action="store_true")
    p_rd = sub.add_parser("read")
    p_rd.add_argument("addr")
    p_rd.add_argument("len", type=int)

    args = ap.parse_args()
    dev = BL(args.port, args.baud)
    try:
        if args.cmd == "ping":
            print(dev.ping())
        elif args.cmd == "info":
            for k, v in dev.info().items():
                print(f"{k:5s} = 0x{v:08X}" if k != "valid" else f"{k:5s} = {v}")
        elif args.cmd == "enter-boot":
            dev._send(CMD_ENTER_BOOT, b"")
            time.sleep(0.8)                      # App 收到后软复位，BL 驻留
            for _ in range(6):
                try:
                    p = dev.ping()
                    if p.startswith("BL "):      # App 也可能应答 tag=AP，需确认已切到 BL
                        print("entered bootloader:", p)
                        break
                except RuntimeError:
                    pass
                time.sleep(0.2)
            else:
                print("no response after enter-boot")

        elif args.cmd == "download":
            img = load_image(args.file)
            download(dev, img)
            if args.reboot:
                dev.reboot()
                print("reboot sent")
        elif args.cmd == "reboot":
            dev.reboot()
            print("reboot sent")

        elif args.cmd == "read":
            addr = int(args.addr, 0)
            if args.len <= 0 or args.len > 4096:
                raise SystemExit("长度须为 1..4096 的整数（设备单帧上限 32 B，主机自动分片）")
            print(dev.read(addr, args.len).hex(" "))
    finally:
        dev.close()


if __name__ == "__main__":
    sys.exit(main())
