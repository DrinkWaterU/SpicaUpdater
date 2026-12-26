"""幫手動下載的模組找來源：先找 Modrinth 上內容相同的檔，再找 CurseForge 上那一個檔的下載頁。"""
import re
from pathlib import Path

import jars
import manifest
import net as network

SLUG_FROM_URL = re.compile(r"curseforge\.com/(?:minecraft/mc-mods|projects)/([\w-]+)")


def plain_name(file):
    """拿掉我們加在檔名前面的 [分類]。"""
    return re.sub(r"^(\[[^\]]*\]\s*)+", "", file)


def _slug(name):
    name = re.sub(r"\(.*?\)|\[.*?\]", "", name).lower().replace("'", "").replace("`", "")
    return re.sub(r"[^a-z0-9]+", "-", name).strip("-")


def slugs(entry, jar):
    url = SLUG_FROM_URL.search(str((jar or {}).get("url") or "") + " " + str(entry.get("page") or ""))
    guesses = [entry.get("curseforge"), url and url[1], _slug(entry["name"]), entry["id"].replace("_", "-"),
               entry["id"], entry["id"].replace("_", "")]
    return list(dict.fromkeys(g for g in guesses if g))


def needs_page(entry):
    """要玩家自己下載、而且下載頁還沒確認是哪一個檔的。"""
    base = entry.get("base") or {}
    if entry.get("不寫進清單") or entry.get("url") or entry.get("官方檔") or entry.get("可公開") or base.get("project"):
        return False
    target = base.get("sha256") or entry.get("sha256")
    return entry.get("下載頁對應") != target


def modrinth_twin(entry, jar, net, cache):
    """Modrinth 上和我們的檔只差 MANIFEST 或完全相同的那個檔。"""
    wanted = jars.signature(jars.listing(jar["path"]))
    size = entry["size"]
    projects = [entry["id"], _slug(entry["name"]), *net.search(entry["name"]), *net.search(entry["id"])]
    seen = set()
    for project in dict.fromkeys(p for p in projects if p):
        for version in net.versions(project):
            if version["url"] in seen or abs(version["size"] - size) > max(1 << 16, size // 20):
                continue
            seen.add(version["url"])
            remote = {n: c for n, c in net.listing(version["url"], version["size"]).items() if not n.endswith("/")}
            if jars.signature(remote) != wanted:
                continue
            cache.mkdir(parents=True, exist_ok=True)
            path = cache / f"{version['sha1']}.jar"
            if not path.exists():
                net.download(version["url"], path)
            sha1, sha256, got = jars.digests(path)
            if sha1 == version["sha1"] and jars.signature(jars.listing(path)) == wanted:
                return {"url": version["url"], "sha256": sha256, "size": got, "content": wanted}
    return None


def curseforge_file(entry, jar, name, size, net):
    """檔名和大小都相同才算。回傳 (專案代號, 那個檔的頁面)。"""
    names = {name, plain_name(name)}
    for slug in slugs(entry, jar):
        files = net.curseforge(slug)
        for file in files or []:
            if file.get("name") in names and file.get("filesize") == size and manifest.page_ok(file.get("url")):
                return slug, file["url"]
    return None


def remember_same(entry, jar):
    """客戶端這個檔記下來：之後清單換成官方檔，手上有它的人不用重抓。"""
    _, sha, size = jars.digests(jar["path"])
    item = {"sha256": sha, "size": size, "content": jars.signature(jars.listing(jar["path"]))}
    same = entry.get("same") or []
    if all(old["sha256"] != sha for old in same):
        entry["same"] = [*same, item]


def find(source, client, net, cache, save, say=print):
    """逐個找，找到一個就存一次。回傳 (Modrinth 找到的, CurseForge 找到的, 找不到的)。"""
    everything = [*source["mods"], *(e for o in source["options"] for e in (o["main"], *(o.get("needs") or [])))]
    twins, pages, missing = [], [], []
    for entry in filter(needs_page, everything):
        copies = (client or {}).get(entry["id"], [])
        jar = next((j for j in copies if j["file"] == entry["file"]), None)
        base = entry.get("base")
        twin = None
        if jar and not base:
            try:
                twin = modrinth_twin(entry, jar, net, Path(cache))
            except network.NetError as error:  # Modrinth 查不成還是要接著查下載頁
                say(f"{entry['name']}：{error}")
        if twin:
            entry["官方檔"] = twin
            remember_same(entry, jar)
            entry.pop("頁面待確認", None)
            twins.append(entry["name"])
            say(f"Modrinth 有相同內容的檔：{entry['name']}")
            save()
            continue
        try:
            # base 的手動模組：玩家抓的是官方原檔，用原檔的名字和大小找
            name, size, sha = (base["file"], base["size"], base["sha256"]) if base and base.get("sha256") \
                else (entry["file"], entry["size"], entry["sha256"])
            found = curseforge_file(entry, jar, name, size, net)
        except network.NetError as error:
            say(f"{entry['name']}：{error}")
            found = None
        if found:
            entry["curseforge"], entry["page"] = found
            entry["下載頁對應"] = sha
            entry.pop("頁面待確認", None)
            pages.append(entry["name"])
            say(f"找到下載頁：{entry['name']} → {entry['page']}")
            save()
        else:
            missing.append(f"{entry['name']}（{entry['file']}）")
            say(f"找不到：{entry['name']}")
    return twins, pages, missing
