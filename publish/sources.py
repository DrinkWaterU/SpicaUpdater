"""來源檔 source.yml：第一次由模組資料夾產生，之後只更新「檔案的事實」，手改的欄位保留。"""
from pathlib import Path

import yaml

import assemble
import jars
import manifest
import pages

PACK_URL = "https://github.com/DrinkWaterU/LegendEternal2-pack/releases/download/v{n}/SPICA-pack-v{n}.zip"

# 授權准許放公開倉庫的。其他一律不准，要放得人工改。
PUBLIC = {"escalated", "textanimator", "academyoutfit", "ivrenderfix", "watermedia_youtube_plugin"}
NEEDS_SOURCE = {"watermedia_youtube_plugin"}
NOTES = {mod: "授權寫保留所有權利，不可公開" for mod in
         ("mts", "mtsofficialpack", "oamp", "gvp", "automotives", "mcwholidays", "pokebike")}
NOTES["watermedia_youtube_plugin"] = "GPL-3，公開時要附原始碼"
UNLISTED = {mod: "玩家自己換新版不該被換回舊的" for mod in ("xaerominimap", "xaeroworldmap")}

# CurseForge 專案代號跟模組代號差很多、猜不到的（都查過檔名和大小）。connectivity 只能用專案編號查。
CURSEFORGE = {
    "better_weaponry": "better-weaponry-mod", "cosmeticarmorreworked": "cosmetic-armor-reworked",
    "craftingtweaks": "crafting-tweaks", "easy_npc": "easy-npc-core", "gunsmithlib": "gunsmith-lib",
    "oneenoughitem": "one-enough-item", "customnpcs": "customnpcs-unofficial", "cnpcplus": "cnpc-plus-fix",
    "dochi_npc": "dochi-s-npc-core", "dochi_warfare_vehicle": "dochi-s-warfare-expanded",
    "npcpathfindinglegacy": "cnpc-npcpathfinding", "ftblibrary": "ftb-gui-library", "connectivity": "470193",
}

OPTIONS = [
    {"key": "video", "name": "畫框影片", "desc": "畫框可以播 YouTube、B 站的影片",
     "main": "watermedia_youtube_plugin", "needs": ["watermedia"]},
    {"key": "outfit", "name": "裝備外觀", "desc": "看得到身上配件，要搭配 SPICA 材質包",
     "main": "academyoutfit", "needs": []},
    {"key": "textanimator", "name": "Text Animator", "desc": "劇情文字會晃動、變色",
     "main": "textanimator", "needs": []},
    {"key": "bridging", "name": "BridgingMod", "desc": "搭橋、往外放方塊比較順手",
     "main": "bridgingmod", "needs": ["yet_another_config_lib_v3"]},
    {"key": "ivfix", "name": "IV 顯示修正", "desc": "載具常看不見或很卡的人再開",
     "main": "ivrenderfix", "needs": []},
]
# 代號都從舊 jar 讀過。force：公告寫過「沒刪會連不進伺服器」。
REMOVE = [
    {"id": "dragnvehicles", "name": "DragN's Vehicles"},
    {"id": "iwannaskate", "name": "I Wanna Skate", "force": True},
    {"id": "citadel", "name": "Citadel", "force": True},
    {"id": "bettercombat", "name": "Better Combat", "force": True},
    {"id": "cnpccombat", "name": "CNPC BetterCombat", "force": True},
    {"id": "immediatelyfast", "name": "ImmediatelyFast"},
]
PACK_DESC = "學院專屬的物品與外觀圖案"

HEADER = """# 斯碧卡更新器的來源檔。init 產生，可以手改；改完跑 diff 看結果。
# init 會重寫：file、version、sha256、size、Modrinth 的 url。其他欄位保留你改的。
# 自己寫的 # 註解下次 init 會不見，要記事請用「備註:」。
# notes：給玩家看的這次更新內容。remove：要移走的（force: true＝留著會連不進伺服器）。
# 不再管：從清單拿掉、但不用從玩家電腦移走的代號。
# 可公開: false 不會上傳。版本可不同: true 不擋版本差異。不寫進清單: 原因（更新器完全不管它）。
# base／add／drop：抓官方原版再放進我們的小檔。add 是「jar 裡的路徑: 檔案」。
# 官方檔、下載頁對應、curseforge：pages 指令填的。curseforge 可以手填專案代號幫它找。
# 頁面待確認: true 是從 jar 抄來的網址，確認是那個檔的官方下載頁後刪掉這行。
# 允許手動: true 代表你決定新的必裝模組讓玩家自己抓。
"""


class SourceError(Exception):
    pass


def load(path):
    if not path.exists():
        raise SourceError("還沒有 source.yml，請先跑 init。")
    try:
        data = yaml.safe_load(path.read_text("utf-8"))
    except yaml.YAMLError as error:
        raise SourceError(f"source.yml 格式打錯了，看一下這個位置：{error}")
    if not isinstance(data, dict):
        raise SourceError("source.yml 是空的或格式不對。")
    for key, empty in (("notes", []), ("mods", []), ("options", []), ("remove", []), ("不再管", [])):
        if data.get(key) is None:
            data[key] = empty
    # 「否」「no 」這類字在程式裡都算「是」，開關只收 true／false
    for item in [*entries(data), *data["options"], *data["remove"]]:
        for key in ("可公開", "版本可不同", "頁面待確認", "允許手動", "代號待確認", "附原始碼", "recommended", "force"):
            if key in item and type(item[key]) is not bool:
                raise SourceError(f"source.yml 的「{item.get('name') or item.get('id')}」：{key} 只能寫 true 或 false。")
    return data


def save(path, source):
    text = HEADER + yaml.safe_dump(source, allow_unicode=True, sort_keys=False, width=1000)
    temp = path.with_suffix(".tmp")
    temp.write_text(text, "utf-8", newline="\n")
    temp.replace(path)


def entries(source):
    """來源檔裡所有有檔案的項目。"""
    yield from source["mods"]
    for option in source["options"]:
        yield option["main"]
        yield from option.get("needs") or []


def _choose(copies, server_copies):
    """同代號有兩份：版本新的 → 和伺服器一樣的 → 檔名沒有中括號的。"""
    server_hashes = {jars.digests(j["path"])[1] for j in server_copies}
    newest = [j for j in copies if jars.version_key(j["version"]) == jars.version_key(copies[0]["version"])]
    return min(newest, key=lambda j: (jars.digests(j["path"])[1] not in server_hashes,
                                      j["file"].startswith("["), j["file"]))


def _refresh(entry, jar, found):
    sha1, sha256, size = jar["digest"]
    changed = entry.get("sha256") != sha256
    mod_id = jar["id"]
    if mod_id in UNLISTED:
        entry.setdefault("不寫進清單", UNLISTED[mod_id])
    if rule := assemble.BASES.get(mod_id):
        entry.setdefault("base", {k: rule[k] for k in ("project", "version") if k in rule})
        if rule.get("drop"):
            entry.setdefault("drop", list(rule["drop"]))
        entry.setdefault("add", dict(rule["add"]))
    entry.setdefault("id", jar["id"])
    entry.setdefault("name", jar["name"])
    # 同一個檔就留著來源檔裡的檔名：客戶端的可能是舊名字，或玩家看不懂的名字
    if changed or not entry.get("file"):
        entry["file"] = jar["file"]
    entry.update(version=jar["version"], sha256=sha256, size=size)
    if sha1 in found:
        entry["url"] = found[sha1]
    elif changed:
        entry.pop("url", None)
    entry.setdefault("可公開", mod_id in PUBLIC and mod_id not in assemble.BASES)
    if mod_id in NEEDS_SOURCE:
        entry.setdefault("附原始碼", True)
    if mod_id in CURSEFORGE:
        entry.setdefault("curseforge", CURSEFORGE[mod_id])
    if jar["id"] in NOTES:
        entry.setdefault("備註", NOTES[jar["id"]])
    # page 這個鍵只要在（就算是空的），就是人決定過了，不再蓋
    if "url" not in entry and not entry["可公開"] and "page" not in entry and not (entry.get("base") or {}).get("project") \
            and manifest.page_ok(jar["url"]):
        entry["page"] = jar["url"]
        entry["頁面待確認"] = True


def _refresh_base(entry, jar, net, originals, messages):
    """記下官方原版是哪一個檔；並把客戶端現在的檔記進 same。"""
    base = entry.get("base")
    if base is None:
        return
    if base.get("project"):
        found = [v for v in net.versions(base["project"]) if v["version"] == str(base.get("version"))]
        if len(found) != 1:
            raise SourceError(f"{entry['name']}：Modrinth 的 {base['project']} 找不到唯一的 {base.get('version')} 版。")
        base.update({k: found[0][k] for k in ("file", "url", "size", "sha1")})
    elif (reference := originals.get(entry["id"])) and Path(reference).is_file():
        _, sha, size = jars.digests(reference)
        base.update(file=Path(reference).name, sha256=sha, size=size)
    elif not base.get("sha256"):
        messages.append(f"{entry['name']}：local.yml 的 originals 沒有它的官方原檔。")
    pages.remember_same(entry, jar)


def init(source, client, server, net, originals=None):
    """source 是舊內容（沒有就 None）。回傳 (新內容, 要告訴管理員的話)。"""
    messages = []
    fresh = source is None
    source = source or {"notes": [], "updater": None, "pack": {}, "mods": [], "options": [],
                        "remove": [dict(r) for r in REMOVE], "不再管": []}
    chosen = {}
    for mod_id, copies in client.items():
        chosen[mod_id] = _choose(copies, server.get(mod_id, []))
        if len(copies) > 1:
            messages.append(f"客戶端的 {mod_id} 有兩份，用 {chosen[mod_id]['file']}。")

    old = {m["id"]: m for m in source["mods"]}
    wanted = set(client) & set(server)
    if fresh:
        source["options"] = [
            {"key": o["key"], "name": o["name"], "desc": o["desc"], "recommended": False,
             "main": {"id": o["main"]}, "needs": [{"id": n} for n in o["needs"]]}
            for o in OPTIONS if o["main"] in client]
    skip = set(source["不再管"]) | {r["id"] for r in source["remove"]}
    skip |= {o["main"]["id"] for o in source["options"]}
    wanted -= skip
    # 必裝模組需要的東西也得必裝，不然缺的玩家開不了遊戲
    queue = sorted(wanted | set(old))
    provided = {p for mod_id in queue if mod_id in chosen for p in chosen[mod_id]["provides"]}
    while queue:
        mod_id = queue.pop()
        if mod_id not in chosen:
            continue
        for dep in sorted(chosen[mod_id]["deps"] - provided):
            if dep in client and dep not in skip and dep not in wanted and dep not in old:
                wanted.add(dep)
                queue.append(dep)
                provided |= chosen[dep]["provides"]
                messages.append(f"{dep} 只有客戶端有，但 {mod_id} 需要它，列為必裝。")

    missing_needs = [e["id"] for e in entries(source) if e["id"] not in chosen]
    for mod_id in sorted(set(missing_needs)):
        messages.append(f"客戶端資料夾找不到 {mod_id}，來源檔裡的資料保持原樣。")
    new = sorted(wanted - set(old))
    if new and not fresh:
        messages.append("新增的必裝：" + "、".join(new))

    targets = [old.get(mod_id, {"id": mod_id}) for mod_id in sorted(wanted | set(old))]
    for option in source["options"]:
        targets += [option["main"], *(option.get("needs") or [])]
    used = {e["id"] for e in targets} & set(chosen)
    for mod_id in used:
        chosen[mod_id]["digest"] = jars.digests(chosen[mod_id]["path"])
    found = net.lookup(sorted(chosen[m]["digest"][0] for m in used))
    for entry in targets:
        if entry["id"] in chosen:
            jar = chosen[entry["id"]]
            _refresh(entry, jar, found)
            _refresh_base(entry, jar, net, originals or {}, messages)
            if entry.get("官方檔"):
                pages.remember_same(entry, jar)
            # pages 找到的下載頁只對那一個檔，換版就作廢
            target = (entry.get("base") or {}).get("sha256") or entry["sha256"]
            if entry.get("下載頁對應") not in (None, target):
                entry.pop("下載頁對應")
                entry.pop("page", None)
                messages.append(f"{entry['name']} 換版了，下載頁要重找（跑 pages）。")
    source["mods"] = [e for e in targets[:len(wanted | set(old))] if "file" in e]
    source["options"] = [o for o in source["options"] if "file" in o["main"]]
    for option in source["options"]:
        option["needs"] = [e for e in option.get("needs") or [] if "file" in e]

    messages += _refresh_pack(source, net)
    return source, messages


def _refresh_pack(source, net):
    pack = source.get("pack")
    if pack is None:  # 寫 pack: null 代表這次不管材質包
        return []
    pack.setdefault("file", "SPICA-pack-v18.zip")
    pack.setdefault("desc", PACK_DESC)
    number = manifest.pack_number(pack["file"])
    if number is None:
        raise SourceError("pack 的 file 要長得像 SPICA-pack-v18.zip。")
    if not str(pack.get("url", "")).endswith("/" + pack["file"]):
        pack["url"] = PACK_URL.format(n=number)
    pack["sha256"], pack["size"] = net.release_asset(pack["url"])
    return []
