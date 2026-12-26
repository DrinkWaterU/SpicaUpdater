"""上傳、發布紀錄、退回、壓縮檔。會寫到 GitHub 的只有 GitHub 這個類別。"""
import base64
import hashlib
import json
import shutil
import subprocess
import tempfile
import urllib.request
import zipfile
from pathlib import Path

import jars
import manifest

TAG = "files"


class PublishError(Exception):
    pass


def asset_url(repo, name):
    return f"https://github.com/{repo}/releases/download/{TAG}/{name}"


def _run_gh(args, data=None):
    done = subprocess.run(["gh", *args], input=data, capture_output=True, text=True, encoding="utf-8")
    return done.returncode, done.stdout, done.stderr


class GitHub:
    """檔案放在 files 這個 release，清單放在倉庫的 lists/（換清單是一次到位，不會有空窗）。"""

    def __init__(self, repo, run=_run_gh):
        self.repo, self.run, self._assets = repo, run, None

    def _gh(self, args, data=None):
        code, out, err = self.run(args, data)
        if code:
            raise PublishError(f"GitHub 指令沒成功：{err.strip()}")
        return out

    def _list_path(self, channel):
        return f"repos/{self.repo}/contents/lists/{channel}.json"

    def _list_info(self, channel):
        code, out, err = self.run(["api", self._list_path(channel)], None)
        if code == 0:
            return json.loads(out)
        if "HTTP 404" in err:
            return None
        raise PublishError(f"讀不到 GitHub 上的清單：{err.strip()}")

    def read_list(self, channel):
        info = self._list_info(channel)
        if info is None or "content" not in info:
            return None
        return base64.b64decode(info["content"]).decode("utf-8")

    def write_list(self, channel, text, old):
        body = {"message": f"更新 {channel} 清單", "content": base64.b64encode(text.encode()).decode()}
        info = self._list_info(channel)
        live = base64.b64decode(info["content"]).decode("utf-8") if info and "content" in info else None
        if live != old:
            raise PublishError("GitHub 上的清單剛剛被改過了，請再發布一次。")
        if info:
            body["sha"] = info["sha"]
        # 清單太長放不進命令列，用標準輸入給
        self._gh(["api", "-X", "PUT", self._list_path(channel), "--input", "-"], json.dumps(body))

    def has_asset(self, name):
        if self._assets is None:
            code, out, err = self.run(["release", "view", TAG, "--repo", self.repo, "--json", "assets"], None)
            if code == 0:
                self._assets = {a["name"] for a in json.loads(out)["assets"] if a.get("state", "uploaded") == "uploaded"}
            elif "not found" in err.lower():
                self._gh(["release", "create", TAG, "--repo", self.repo, "--title", TAG, "--notes", "更新器下載用"])
                self._assets = set()
            else:
                raise PublishError(f"讀不到 GitHub 的檔案清單：{err.strip()}")
        return name in self._assets

    def upload(self, name, path):
        with tempfile.TemporaryDirectory() as temp:
            copy = Path(temp) / name
            shutil.copyfile(path, copy)
            self._gh(["release", "upload", TAG, str(copy), "--repo", self.repo, "--clobber"])

    def fingerprint(self, url):
        """照玩家的方式抓一次（不登入），回傳 (sha256, 大小)。只算不存檔。"""
        digest, size = hashlib.sha256(), 0
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "mod-hash-lookup"})
            with urllib.request.urlopen(request, timeout=60) as response:
                while chunk := response.read(1 << 20):
                    digest.update(chunk)
                    size += len(chunk)
        except OSError as error:
            raise PublishError(f"抓不到 {url}（{error}）")
        return digest.hexdigest(), size


class History:
    """發出去過的清單，退回和比對都靠它。要跟著 git 提交。"""

    def __init__(self, folder):
        self.folder = Path(folder)

    def all(self, channel):
        """[(清單, 是不是退回版)]，舊到新。"""
        found = []
        for path in (self.folder / channel).glob("*.json"):
            data = json.loads(path.read_text("utf-8"))
            found.append((data, path.name.endswith(".rollback.json")))
        return sorted(found, key=lambda x: _order(x[0]["version"]))

    def latest(self, channel):
        found = self.all(channel)
        return found[-1][0] if found else None

    def versions(self):
        return [m["version"] for channel in ("test", "stable") for m, _ in self.all(channel)]

    def save(self, channel, data, rollback=False):
        folder = self.folder / channel
        folder.mkdir(parents=True, exist_ok=True)
        name = data["version"] + (".rollback.json" if rollback else ".json")
        (folder / name).write_text(dump(data), "utf-8", newline="\n")


def _order(version):
    date, _, number = version.rpartition(".")
    return date, int(number)


def dump(data):
    return json.dumps(data, ensure_ascii=False, indent=1) + "\n"


def remote_previous(uploader, channel, history):
    """GitHub 上現在的清單。比本機紀錄新代表別台電腦發過，不能蓋掉。"""
    text = uploader.read_list(channel)
    if text is None:
        return None, history.latest(channel)
    live = json.loads(text)
    mine = history.latest(channel)
    if not mine or _order(live["version"]) > _order(mine["version"]):
        raise PublishError(f"GitHub 上的 {channel} 清單（{live['version']}）比本機的 history 新。先把 history 拿到最新再發。")
    return text, live


def send(data, channel, old_text, uploader, history, files, uploads, rollback=False, say=print, repo=None):
    """傳檔 → 每個網址真的抓得到且指紋對 → 最後才換清單。files 是 {指紋: 本機檔}。"""
    extra = []
    for name, sha in uploads.items():
        path = files.get(sha)
        if name.endswith("-source.zip"):
            extra.append({"url": asset_url(repo, name), "sha256": sha, "size": Path(path).stat().st_size})
        if uploader.has_asset(name):
            continue
        if not path or jars.digests(path)[1] != sha:
            raise PublishError(f"要上傳的檔找不到或被換過了（指紋 {sha[:12]}…），請先跑 init。")
        say(f"上傳 {Path(path).name}")
        uploader.upload(name, path)

    checked = set()
    for channel_name in ("test", "stable"):
        for old, _ in history.all(channel_name):
            checked |= {(e["url"], e["sha256"]) for e in manifest.downloads(old)}
    # 剛上傳的（含原始碼包）不一定寫在清單裡，也要抓得到才算數
    targets = [*manifest.downloads(data), *extra]
    todo = list({(e["url"], e["sha256"]): e for e in targets if (e["url"], e["sha256"]) not in checked}.values())
    say(f"確認 {len(todo)} 個下載網址抓得到而且指紋對…")
    for item in todo:
        if uploader.fingerprint(item["url"]) != (item["sha256"], item["size"]):
            raise PublishError(f"下載回來的檔指紋不對，清單沒有換：{item['url']}")
    uploader.write_list(channel, dump(data), old_text)
    history.save(channel, data, rollback)


def rollback_manifest(channel, history, today):
    """上一份清單換個新版本號；壞版新加的模組列成要移走。"""
    found = history.all(channel)
    if len(found) < 2:
        raise PublishError("沒有上一份清單可以退回。")
    if found[-1][1]:
        raise PublishError("上一次發的已經是退回版，再退會把壞掉那版叫回來。改好來源檔後重新發布。")
    bad, good = found[-1][0], found[-2][0]
    data = json.loads(json.dumps(good))
    data["version"] = manifest.next_version(history.versions(), today)
    kept = {e["id"] for e in manifest.all_entries(good)}
    remove = {r["id"]: r for r in data["remove"]}
    added = [e["id"] for e in manifest.all_entries(bad) if e["id"] not in kept]
    for mod_id in added:
        remove.setdefault(mod_id, {"id": mod_id})
    data["remove"] = list(remove.values())
    return data, bad["version"], added


def _hashes(item):
    return [item["sha256"], *(s["sha256"] for s in item.get("same", []))]


def make_zip(data, old, files, names, folder):
    """給不裝更新器的玩家。old 有給就只放和它不同的。回傳壓縮檔位置。"""
    had = {e["sha256"] for e in manifest.all_entries(old)} if old else set()
    manual, packed = [], []
    for group, items in (("mods", data["mods"]),
                         ("選裝（不裝也能進服）", [e for o in data["options"] for e in [o["main"], *o["needs"]]])):
        for item in items:
            if item["sha256"] in had:
                continue
            path = next((files[s] for s in _hashes(item) if s in files), None)
            if path:
                packed.append((path, f"{group}/{item['file']}"))
            elif manifest.is_manual(item):
                manual.append(f"  {item['name']}：{item.get('page') or item['base']['page']}")
            else:
                raise PublishError(f"電腦裡找不到 {item['file']}（要和清單同一版）。")
    text = [f"斯碧卡學院　模組更新（{data['version']}）", ""]
    text += [f"・{note}" for note in data["notes"]]
    text += ["", "先把遊戲關掉。"]
    if data["remove"]:
        text += ["", "一、mods 資料夾裡有這些的話請刪掉："]
        text += [f"  {names.get(r['id'], r['id'])}" for r in data["remove"]]
    text += ["", "二、把壓縮檔裡「mods」資料夾的檔案放進你的 mods 資料夾，同一個模組的舊檔要刪掉。",
             "  「選裝」資料夾裡的想用再放。"]
    if manual:
        text += ["", "三、這幾個要自己到網頁下載：", *manual]
    if pack := data.get("pack"):
        text += ["", f"材質包（選用）：{pack['url']}"]
    folder.mkdir(parents=True, exist_ok=True)
    target = folder / f"spica-{data['version']}.zip"
    with zipfile.ZipFile(target, "w", zipfile.ZIP_STORED) as z:
        for path, arc in packed:
            z.write(path, arc)
        z.writestr("更新說明.txt", ("﻿" + "\r\n".join(text) + "\r\n").encode("utf-8"))
    return target
