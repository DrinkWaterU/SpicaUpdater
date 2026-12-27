"""官方原版＋我們的小檔組成玩家拿到的 jar，以及 GPL 外掛要附的原始碼包。"""
import io
import re
import shutil
import subprocess
import zipfile
from pathlib import Path

import jar_patch
import jars
import manifest

IV = "assets/{0}/language/zh_tw.json"
# 不轉發別人的 jar。add 是「jar 裡的路徑: 小檔」，patch/ 開頭的在 publish/，其他在 local.yml 的 lang_dir。
BASES = {
    "mts": {"project": "immersive-vehicles", "version": "24.0.0-1.20.1",
            "add": {IV.format("mts"): "iv/mts/zh_tw.json", "assets/mts/lang/zh_tw.json": "iv/mts/lang_zh_tw.json"}},
    "mtsofficialpack": {"project": "immersive-vehicles-official-content-pack", "version": "29",
                        "add": {IV.format("mtsofficialpack"): "iv/mtsofficialpack/zh_tw.json"}},
    "oamp": {"project": "immersive-vehicles-official-automobile-pack", "version": "OAmP-V3",
             "add": {IV.format("oamp"): "iv/oamp/zh_tw.json"}},
    "automotives": {"project": "create-automotives", "version": "1.1",
                    "add": {IV.format("automotives"): "iv/automotives/zh_tw.json"}},
    "mcwholidays": {"project": "macaws-holidays", "version": "1.1.2",
                    "add": {"assets/mcwholidays/lang/zh_tw.json": "mcwholidays/zh_tw.json"}},
    "securitycraft": {"project": "security-craft", "version": "v1.10.2.1",
                      "add": {"assets/securitycraft/lang/zh_tw.json": "securitycraft/zh_tw.json"}},
    "xercamusic": {"project": "music-maker-mod", "version": "1.20.1-1.2.0",
                   "add": {"assets/xercamusic/lang/zh_tw.json": "xercamusic/zh_tw.json"}},
    # 官方版帶的 com/eliotlash 會和別的模組撞套件，遊戲開不起來
    "pokebike": {"project": "pokebike", "version": "4.1", "drop": ["com/eliotlash/"],
                 "add": {"META-INF/mods.toml": "patch/pokebike/mods.toml",
                         "assets/pokebike/lang/zh_tw.json": "pokebike/zh_tw.json"}},
    # 不在 Modrinth：沒有 project，原版靠 local.yml 的參考檔
    "gvp": {"add": {IV.format("gvp"): "iv/gvp/zh_tw.json",
                    IV.format("general_pretuned_cars"): "patch/gvp/general_pretuned_cars_zh_tw.json"}},
}


def asset_name(sha, name):
    """GitHub 會改掉特殊字元，先自己換掉；開頭放指紋免得撞名。"""
    return f"{sha[:12]}-{re.sub(r'[^A-Za-z0-9._-]', '_', name)}"


class Assembler:
    def __init__(self, cache, root, lang_dir, originals, net, say=print):
        self.cache, self.root, self.net, self.say = Path(cache), Path(root), net, say
        self.lang_dir = Path(lang_dir) if lang_dir else None
        self.originals = originals or {}
        self._done = {}

    def original(self, mod_id, base):
        """官方原版在本機的位置；拿不到回 None。抓過的不重抓。"""
        self.cache.mkdir(parents=True, exist_ok=True)
        if url := base.get("url"):
            path = self.cache / f"{base['sha1']}.jar"
            if not path.exists() or self.net.sha1(path) != base["sha1"]:
                if not manifest.url_ok(url):
                    raise jar_patch.PatchError(f"原版網址不在允許的主機：{url}")
                self.say(f"下載官方原版 {base['file']}（{base['size'] / 1048576:.1f} MB）")
                self.net.download(url, path)
                if self.net.sha1(path) != base["sha1"]:
                    path.unlink()
                    raise jar_patch.PatchError(f"{base['file']} 下載回來指紋不對，再跑一次。")
            return path
        if not base.get("sha256"):
            return None
        path = self.cache / f"{base['sha256']}.jar"
        reference = self.originals.get(mod_id)
        if not path.exists() and reference and Path(reference).is_file() and jars.digests(reference)[1] == base["sha256"]:
            shutil.copyfile(reference, path)
        return path if path.exists() else None

    def small_file(self, value):
        if ".." in value or Path(value).is_absolute():
            raise jar_patch.PatchError(f"add 的檔案位置要是相對路徑：{value}")
        if value.startswith("patch/"):
            return self.root / value
        if not self.lang_dir:
            raise jar_patch.PatchError("local.yml 沒寫 lang_dir，找不到繁中檔。")
        return self.lang_dir / value

    def assemble(self, entry):
        """回傳組好的資料；拿不到原版回 None。"""
        base = entry["base"]
        original = self.original(entry["id"], base)
        if not original:
            return None
        files = []
        for inside, value in (entry.get("add") or {}).items():
            path = self.small_file(value)
            if not path.is_file():
                raise jar_patch.PatchError(f"找不到要放進 {entry['name']} 的檔：{value}")
            files.append((inside, path, path.read_bytes()))
        drop = list(entry.get("drop") or [])
        key = (str(original), tuple(drop), tuple((i, v) for i, _, v in files))
        if key not in self._done:
            data = jar_patch.build(original.read_bytes(), drop, [(i, v) for i, _, v in files])
            with zipfile.ZipFile(io.BytesIO(data)) as z:
                inside = {i.filename: i.CRC for i in z.infolist() if not i.is_dir()}
            temp = self.cache / "assemble.part"
            temp.write_bytes(data)
            _, sha, size = jars.digests(temp)
            temp.replace(self.cache / f"{sha}.jar")
            _, base_sha, base_size = jars.digests(original)
            self._done[key] = sha, size, inside, base_sha, base_size
        sha, size, inside, base_sha, base_size = self._done[key]
        add = [{"path": i, "sha256": jars.digests(p)[1], "size": len(v), "name": asset_name(jars.digests(p)[1], p.name),
                "local": p} for i, p, v in files]
        return {"sha256": sha, "size": size, "drop": drop, "add": add, "listing": inside,
                "base_sha256": base_sha, "base_size": base_size}


def differences(expected, actual):
    """兩份 {路徑: CRC} 的差別，用中文列。"""
    lines = []
    for name in sorted(set(expected) | set(actual)):
        if name not in expected:
            lines.append(f"組出來少了 {name}")
        elif name not in actual:
            lines.append(f"組出來多了 {name}")
        elif expected[name] != actual[name]:
            lines.append(f"內容不同 {name}")
    return lines


def git_files(folder):
    """(git 追蹤的檔, 改過還沒提交的檔)。只讀。"""
    def run(*args):
        done = subprocess.run(["git", "--no-optional-locks", "-C", str(folder), *args],
                              capture_output=True, encoding="utf-8")
        if done.returncode:
            raise jar_patch.PatchError(f"讀不到原始碼的 git 紀錄：{done.stderr.strip()}")
        return [x for x in done.stdout.split("\0") if x]
    return run("ls-files", "-z"), run("diff", "HEAD", "--name-only", "--relative", "-z", "--", ".")


def source_zip(folder, jar, cache, lister=git_files):
    """把追蹤的原始碼打包。同樣內容每次打出同樣的檔。回傳 (位置, 指紋, 缺的類別, 沒提交的檔, 帶本機路徑的檔)。"""
    folder = Path(folder)
    tracked, modified = lister(folder)
    buffer, private = io.BytesIO(), []
    with zipfile.ZipFile(buffer, "w") as z:
        for name in sorted(tracked):
            data = (folder / name).read_bytes()
            if re.search(rb"[A-Za-z]:[/\\]+Users[/\\]", data):
                private.append(name)
            info = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            z.writestr(info, data, zipfile.ZIP_DEFLATED, 9)
    # jar 裡自己寫的每個類別都要有對應的 .java（shaded 是別人的函式庫）
    with zipfile.ZipFile(jar) as z:
        classes = [n[:-6] + ".java" for n in z.namelist()
                   if n.endswith(".class") and "$" not in n and "/shaded/" not in n]
    missing = [c for c in classes if not any(t == c or t.endswith("/" + c) for t in tracked)]
    cache = Path(cache)
    cache.mkdir(parents=True, exist_ok=True)
    temp = cache / "source.part"
    temp.write_bytes(buffer.getvalue())
    sha = jars.digests(temp)[1]
    path = cache / f"{sha}.zip"
    temp.replace(path)
    return path, sha, missing, modified, private
