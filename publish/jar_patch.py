"""把官方原版 jar 變成我們要的版本：拿掉幾個檔、放進幾個檔。

更新器（src/JarPatch.cs）在玩家電腦上做同一件事，兩邊的輸出必須逐位元組相同，指紋才對得起來。
所以不重新壓縮：留下的檔照原樣搬，新放的檔一律不壓縮、時間固定。改這裡就要一起改 C# 那份。
"""
import struct
import zlib


class PatchError(Exception):
    pass


def _entries(jar):
    end = jar.rfind(b"PK\x05\x06")
    if end < 0 or len(jar) < end + 22:
        raise PatchError("不是完整的 zip")
    disk, cd_disk, here, count, size, offset, comment = struct.unpack("<HHHHIIH", jar[end + 4:end + 22])
    if disk or cd_disk or here != count or count == 0xFFFF or offset == 0xFFFFFFFF:
        raise PatchError("不支援 zip64 或分割的 zip")
    if offset + size != end or end + 22 + comment != len(jar):
        raise PatchError("zip 目錄的位置對不上")
    out, p = [], offset
    for _ in range(count):
        if jar[p:p + 4] != b"PK\x01\x02":
            raise PatchError("zip 目錄壞了")
        name_len, extra_len, comment_len = struct.unpack("<HHH", jar[p + 28:p + 34])
        stop = p + 46 + name_len + extra_len + comment_len
        out.append((jar[p + 46:p + 46 + name_len], struct.unpack("<I", jar[p + 42:p + 46])[0], jar[p:stop]))
        p = stop
    if p != end:
        raise PatchError("zip 目錄的長度對不上")
    return out, offset, jar[end + 20:]


def build(jar, drop, add):
    """drop：要拿掉的路徑，結尾是 / 代表整個資料夾。add：[(路徑, 內容)]，已經有的路徑會被換掉。"""
    entries, cd_offset, tail = _entries(jar)
    new = [(path.encode("utf-8"), data) for path, data in add]
    replaced = {path for path, _ in new}
    if len(replaced) != len(new):
        raise PatchError("同一個路徑放了兩次")
    gone = [d.encode("utf-8") for d in drop]
    for d in gone:
        if not any(n == d or (d.endswith(b"/") and n.startswith(d)) for n, _, _ in entries):
            raise PatchError("要拿掉的檔不在裡面：" + d.decode("utf-8"))

    def keep(name):
        return name not in replaced and not any(name == d or (d.endswith(b"/") and name.startswith(d)) for d in gone)

    # 每一段從自己的開頭到下一段的開頭，這樣不用解讀各種 zip 工具寫法不同的尾巴
    starts = sorted(o for _, o, _ in entries)
    if len(set(starts)) != len(starts) or starts[0] != 0:
        raise PatchError("zip 內容的排列不支援")
    stops = dict(zip(starts, starts[1:] + [cd_offset]))
    kept = {o for n, o, _ in entries if keep(n)}
    body, moved = bytearray(), {}
    for o in starts:
        if o in kept:
            moved[o] = len(body)
            body += jar[o:stops[o]]

    directory = bytearray()
    for _, o, record in entries:
        if o in kept:
            directory += record[:42] + struct.pack("<I", moved[o]) + record[46:]
    for name, data in new:
        meta = struct.pack("<HHHHHIIIHH", 20, 0x0800, 0, 0, 0x21, zlib.crc32(data), len(data), len(data), len(name), 0)
        directory += b"PK\x01\x02" + struct.pack("<H", 20) + meta + struct.pack("<HHHII", 0, 0, 0, 0, len(body)) + name
        body += b"PK\x03\x04" + meta + name + data
    count = len(kept) + len(new)
    return bytes(body + directory + b"PK\x05\x06" + struct.pack("<HHHHII", 0, 0, count, count, len(directory), len(body)) + tail)
