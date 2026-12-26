"""讀模組 jar：代號、版本、相依、指紋。"""
import hashlib
import io
import json
import re
import tomllib
import zipfile
from pathlib import Path


def digests(path):
    """回傳 (sha1, sha256, 大小)。分段讀，大檔不整個進記憶體。"""
    one, two, size = hashlib.sha1(), hashlib.sha256(), 0
    with open(path, "rb") as f:
        while chunk := f.read(1 << 20):
            one.update(chunk)
            two.update(chunk)
            size += len(chunk)
    return one.hexdigest(), two.hexdigest(), size


def _manifest_mf(z, names):
    if "META-INF/MANIFEST.MF" not in names:
        return {}
    lines = z.read("META-INF/MANIFEST.MF").decode("utf-8", "replace").splitlines()
    return dict((k, v.strip()) for k, _, v in (line.partition(": ") for line in lines) if v)


def _parse(z):
    names = set(z.namelist())
    mf = _manifest_mf(z, names)
    info = {"id": None, "version": None, "name": None, "url": None, "license": "", "deps": set(), "provides": set()}
    if "META-INF/mods.toml" in names:
        data = tomllib.loads(z.read("META-INF/mods.toml").decode("utf-8-sig", "replace"))
        first = data["mods"][0]
        info.update(id=first.get("modId"), version=first.get("version"), name=first.get("displayName"),
                    url=first.get("displayURL") or data.get("displayURL"), license=str(data.get("license", "")))
        info["provides"] = {m["modId"].lower() for m in data["mods"]}
        for group in (data.get("dependencies") or {}).values():
            for dep in group if isinstance(group, list) else []:
                # 只在伺服器端要的相依，玩家不需要
                if dep.get("mandatory") and dep.get("side", "BOTH") != "SERVER":
                    info["deps"].add(dep["modId"].lower())
    if not info["id"] and "fabric.mod.json" in names:
        data = json.loads(z.read("fabric.mod.json").decode("utf-8", "replace"), strict=False)
        info.update(id=data.get("id"), version=data.get("version"), name=data.get("name"))
    if not info["id"]:
        info["id"] = mf.get("Automatic-Module-Name")
    if not info["version"] or "${file.jarVersion}" in str(info["version"]):
        info["version"] = mf.get("Implementation-Version") or ""
    # jar 裡包的 jar 也算有提供，不然會誤判缺相依
    for entry in names:
        if entry.startswith("META-INF/jarjar/") and entry.endswith(".jar"):
            with zipfile.ZipFile(io.BytesIO(z.read(entry))) as inner:
                info["provides"] |= _parse(inner)["provides"]
    if info["id"]:
        info["id"] = info["id"].lower()
        info["provides"].add(info["id"])
    info["deps"] -= info["provides"] | {"forge", "minecraft"}
    return info


def read(path):
    """讀不到代號回 None。"""
    try:
        with zipfile.ZipFile(path) as z:
            info = _parse(z)
    except Exception:  # 壞掉的檔略過，不能讓整批停下來
        return None
    if not info["id"]:
        return None
    info.update(path=Path(path), file=Path(path).name)
    info["name"] = re.sub("§.", "", str(info["name"] or info["id"])).strip()
    return info


def listing(path):
    """{路徑: CRC}，不含資料夾項目。比兩個 jar 內容是不是一樣用。"""
    with zipfile.ZipFile(path) as z:
        return {i.filename: i.CRC for i in z.infolist() if not i.is_dir()}


def signature(files):
    """內容指紋。不看 MANIFEST.MF：只差它的兩個檔當成同一版。"""
    text = "".join(f"{name}:{crc}\n" for name, crc in sorted(files.items()) if name != "META-INF/MANIFEST.MF")
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def version_key(version):
    """讓 1.10 排在 1.9 後面。"""
    return [(0, int(p), "") if p.isdigit() else (-1, 0, p) for p in re.findall(r"\d+|[A-Za-z]+", version or "")]


def scan(folder):
    """回傳 {代號: [jar 資訊，版本新的在前]}。"""
    found = {}
    for path in sorted(Path(folder).iterdir()):
        if path.is_file() and path.suffix.lower() == ".jar" and (info := read(path)):
            found.setdefault(info["id"], []).append(info)
    for copies in found.values():
        copies.sort(key=lambda j: version_key(j["version"]), reverse=True)
    return found
