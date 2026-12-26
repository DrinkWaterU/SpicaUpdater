"""所有「往外讀」的動作（寫 GitHub 的在 release.py）。只送指紋、模組代號、專案代號。"""
import hashlib
import io
import json
import time
import urllib.error
import urllib.parse
import urllib.request
import zipfile

AGENT = "mod-hash-lookup"
FILTER = {"game_versions": '["1.20.1"]', "loaders": '["forge"]'}


class NetError(Exception):
    pass


class Net:
    def __init__(self):
        self._last = 0.0

    def _open(self, url, body=None, headers=None, timeout=60):
        headers = {"User-Agent": AGENT, "Content-Type": "application/json", **(headers or {})}
        return urllib.request.urlopen(urllib.request.Request(url, body, headers), timeout=timeout)

    def _json(self, url, body=None):
        try:
            with self._open(url, body) as response:
                return json.load(response)
        except (OSError, ValueError) as error:
            raise NetError(f"連不上 {urllib.parse.urlsplit(url).netloc}，等一下再試。（{error}）")

    def lookup(self, hashes):
        """回傳 {sha1: Modrinth 下載網址}。"""
        if not hashes:
            return {}
        body = json.dumps({"hashes": hashes, "algorithm": "sha1"}).encode()
        found = {}
        for sha1, version in self._json("https://api.modrinth.com/v2/version_files", body).items():
            for file in version.get("files", []):
                if file.get("hashes", {}).get("sha1") == sha1:
                    found[sha1] = file["url"]
        return found

    def versions(self, project):
        """1.20.1 forge 的版本：[{version, file, url, size, sha1}]。沒有這個專案回空的。"""
        url = f"https://api.modrinth.com/v2/project/{urllib.parse.quote(project)}/version?" + urllib.parse.urlencode(FILTER)
        try:
            with self._open(url) as response:
                data = json.load(response)
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return []
            raise NetError(f"Modrinth 回了 {error.code}，等一下再試。")
        except (OSError, ValueError) as error:
            raise NetError(f"連不上 Modrinth。（{error}）")
        out = []
        for version in data:
            files = version.get("files", [])
            for file in [f for f in files if f.get("primary")] or files[:1]:
                out.append({"version": version["version_number"], "file": file["filename"], "url": file["url"],
                            "size": file["size"], "sha1": file["hashes"]["sha1"]})
        return out

    def search(self, query):
        facets = '[["project_type:mod"],["versions:1.20.1"],["categories:forge"]]'
        params = urllib.parse.urlencode({"query": query, "facets": facets, "limit": 5})
        return [hit["slug"] for hit in self._json("https://api.modrinth.com/v2/search?" + params)["hits"]]

    def listing(self, url, size):
        """遠端 zip 的 {路徑: CRC}，只抓尾端的目錄。"""
        span = 1 << 18
        while True:
            try:
                with self._open(url, headers={"Range": f"bytes={max(0, size - span)}-{size - 1}"}) as response:
                    tail, partial = response.read(), response.status == 206
            except OSError as error:
                raise NetError(f"讀不到 {url}（{error}）")
            try:
                with zipfile.ZipFile(io.BytesIO(tail)) as z:
                    return {i.filename: i.CRC for i in z.infolist()}
            except zipfile.BadZipFile:
                if not partial or len(tail) < span or span >= 1 << 25:
                    raise NetError(f"{url} 的目錄讀不懂。")
                span *= 4

    def download(self, url, path):
        temp = path.with_suffix(".part")
        try:
            with self._open(url) as response, open(temp, "wb") as out:
                while chunk := response.read(1 << 20):
                    out.write(chunk)
        except OSError as error:
            temp.unlink(missing_ok=True)
            raise NetError(f"抓不到 {url}（{error}）")
        temp.replace(path)

    def curseforge(self, slug):
        """第三方的 CurseForge 查詢：[{name, filesize, url}]。沒有這個專案回 None。"""
        # 純數字是專案編號：少數專案用代號查不到
        path = slug if slug.isdigit() else f"minecraft/mc-mods/{urllib.parse.quote(slug)}"
        url = f"https://api.cfwidget.com/{path}"
        for wait in (0, 4, 8, 15):
            time.sleep(max(wait, self._last + 1 - time.monotonic()))
            try:
                with self._open(url) as response:
                    self._last = time.monotonic()
                    if response.status == 200:
                        return json.load(response).get("files", [])
            except urllib.error.HTTPError as error:
                self._last = time.monotonic()
                if error.code in (403, 404):
                    return None
            except (OSError, ValueError):
                self._last = time.monotonic()
        raise NetError(f"cfwidget 一直沒回 {slug}，等一下再跑一次。")

    def release_asset(self, url):
        """問 GitHub 這個發布檔的指紋和大小（唯讀，不用下載整包）。"""
        head, _, name = url.partition("/releases/download/")
        repo = head.removeprefix("https://github.com/")
        tag, _, file = name.partition("/")
        answer = self._json(f"https://api.github.com/repos/{repo}/releases/tags/{tag}")
        for asset in answer.get("assets", []):
            if asset["name"] == file and str(asset.get("digest", "")).startswith("sha256:"):
                return asset["digest"][7:], asset["size"]
        raise NetError(f"GitHub 的 {tag} 版找不到 {file}，先確認材質包發布了沒。")

    @staticmethod
    def sha1(path):
        digest = hashlib.sha1()
        with open(path, "rb") as f:
            while chunk := f.read(1 << 20):
                digest.update(chunk)
        return digest.hexdigest()
