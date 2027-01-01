"""玩家端清單：驗證規則、從來源檔組出清單、發布前檢查、列出改了什麼。"""
import re
from urllib.parse import urlsplit

import assemble
import jar_patch
import jars

URL_HOSTS = {"cdn.modrinth.com", "github.com", "raw.githubusercontent.com"}
PAGE_HOSTS = {"www.curseforge.com", "modrinth.com", "github.com"}
NOTE_WORDS = ("實例", "資料夾", "選裝", "移走", "失敗")
DESC_WORDS = NOTE_WORDS + ("前置", "權限")
DESC_MAX = 25
COPYLEFT = re.compile(r"GPL|general public license", re.I)
RESERVED = re.compile(r"all[ -]?rights[ -]?reserved|^ARR$", re.I)


def _https(url, hosts):
    if not isinstance(url, str) or re.search(r"[\s\\]", url):
        return False
    parts = urlsplit(url)
    # netloc 要和主機名一模一樣：擋掉帳號@主機、自訂連接埠
    return parts.scheme == "https" and parts.netloc.lower() in hosts


def url_ok(url):
    return _https(url, URL_HOSTS)


def page_ok(url):
    return _https(url, PAGE_HOSTS)


def pack_number(file):
    match = re.fullmatch(r"SPICA-pack-v(\d+)\.zip", str(file))
    return int(match[1]) if match else None


def next_version(versions, today):
    used = [int(v.rsplit(".", 1)[1]) for v in versions if v.rsplit(".", 1)[0] == today]
    return f"{today}.{max(used, default=0) + 1}"


def _check_file(item, label, ext, errors):
    file = item.get("file")
    # CON、NUL 這類名字在 Windows 是裝置，更新器會整份清單不收
    if not isinstance(file, str) or re.search(r'[/\\:<>"|?*\x00-\x1f]|\.\.|^ |(?i:^(con|prn|aux|nul|com\d|lpt\d)\s*\.)', file) \
            or not file.lower().endswith(ext) or len(file) <= len(ext):
        errors.append(f"{label}：檔名要是單純的 {ext} 檔名（現在是 {file!r}）。")
    if not re.fullmatch(r"[0-9a-f]{64}", str(item.get("sha256", ""))):
        errors.append(f"{label}：指紋 sha256 不對。")
    if type(item.get("size")) is not int or item["size"] <= 0:
        errors.append(f"{label}：大小 size 不對。")


def _digest_ok(item):
    return bool(re.fullmatch(r"[0-9a-f]{64}", str(item.get("sha256", "")))) \
        and type(item.get("size")) is int and item["size"] > 0


def _inside_ok(path):
    """jar 裡的路徑。"""
    return isinstance(path, str) and path != "" and not path.startswith("/") \
        and not re.search(r"\\|:|(^|/)\.\.?(/|$)", path)


def _check_source(item, label, errors):
    """下載來源三選一：url、page、base（官方原版再組裝）。"""
    kinds = [k for k in ("url", "page", "base") if k in item]
    if len(kinds) != 1:
        errors.append(f"{label}：url、page、base 要剛好有一個。")
    if "url" in item and not url_ok(item["url"]):
        errors.append(f"{label}：url 只能是 Modrinth 或 GitHub 的 https。")
    if "page" in item and not page_ok(item["page"]):
        errors.append(f"{label}：page 只能是 https 的 {'、'.join(sorted(PAGE_HOSTS))}。")
    if "base" not in item:
        if "drop" in item or "add" in item:
            errors.append(f"{label}：drop、add 只能和 base 一起用。")
        return
    base = item["base"]
    _check_file(base, f"{label} 的 base", ".jar", errors)
    if ("url" in base) == ("page" in base) or ("url" in base and not url_ok(base["url"])) \
            or ("page" in base and not page_ok(base["page"])):
        errors.append(f"{label}：base 要有一個允許的 url 或 page。")
    if not all(_inside_ok(d) for d in item.get("drop", [])):
        errors.append(f"{label}：drop 裡有不對的路徑。")
    paths = [a.get("path") for a in item.get("add", [])]
    if not all(map(_inside_ok, paths)) or len(set(paths)) != len(paths):
        errors.append(f"{label}：add 的路徑不對或重複。")
    for added in item.get("add", []):
        if not _digest_ok(added) or not url_ok(added.get("url")):
            errors.append(f"{label}：add 的 {added.get('path')} 指紋、大小或網址不對。")


def _check_words(text, words, label, errors):
    bad = [w for w in words if w in text]
    if bad:
        errors.append(f"{label}：玩家看得到的字不能出現「{'、'.join(bad)}」。")


def validate(m):
    """回傳違反清單格式的地方；空的代表可以用。"""
    errors = []
    if m.get("format") != 1:
        errors.append("format 只能是 1。")
    if not re.fullmatch(r"\d{4}-\d\d-\d\d\.\d+", str(m.get("version", ""))):
        errors.append("version 要像 2027-01-03.1。")
    for note in m.get("notes", []):
        if not isinstance(note, str):
            errors.append("notes 每一條都要是文字。")
        else:
            _check_words(note, NOTE_WORDS, "notes", errors)

    ids, files = [], []

    def mod(item):
        mod_id = item.get("id")
        label = item.get("name") or mod_id or "（沒有名字）"
        if not isinstance(mod_id, str) or not mod_id or mod_id != mod_id.lower() or not item.get("name"):
            errors.append(f"{label}：要有小寫的 id 和 name。")
        ids.append(mod_id)
        files.append(str(item.get("file")).lower())
        _check_file(item, label, ".jar", errors)
        _check_source(item, label, errors)
        if not all(_digest_ok(s) for s in item.get("same", [])):
            errors.append(f"{label}：same 的指紋或大小不對。")

    for item in m.get("mods", []):
        mod(item)
    keys = []
    for option in m.get("options", []):
        label = f"選裝 {option.get('name')}"
        keys.append(option.get("key"))
        if not option.get("key") or str(option["key"]).startswith("@") or not option.get("name") or type(option.get("recommended")) is not bool:
            errors.append(f"{label}：key、name、recommended（true/false）都要有。")
        desc = option.get("desc") or ""
        if not desc or len(desc) > DESC_MAX:
            errors.append(f"{label}：說明要有，而且 {DESC_MAX} 字以內。")
        _check_words(desc, DESC_WORDS, label, errors)
        for item in [option.get("main") or {}, *option.get("needs", [])]:
            mod(item)

    removed = [r.get("id") for r in m.get("remove", [])]
    if not all(isinstance(r, str) and r and r == r.lower() for r in removed):
        errors.append("remove 每一筆都要有小寫的 id。")
    for label, values in (("代號", ids), ("檔名", files), ("選裝 key", keys), ("remove 的代號", removed)):
        double = sorted({str(v) for v in values if values.count(v) > 1})
        if double:
            errors.append(f"{label}重複：{'、'.join(double)}。")
    if set(ids) & set(removed):
        errors.append(f"同一個代號又要裝又要移走：{'、'.join(sorted(map(str, set(ids) & set(removed))))}。")

    if pack := m.get("pack"):
        _check_file(pack, "材質包", ".zip", errors)
        if pack_number(pack.get("file")) is None:
            errors.append("材質包檔名要像 SPICA-pack-v18.zip。")
        if not url_ok(pack.get("url")):
            errors.append("材質包 url 只能是 Modrinth 或 GitHub 的 https。")
        _check_words(pack.get("desc") or "", DESC_WORDS, "材質包說明", errors)
    if updater := m.get("updater"):
        if type(updater.get("version")) is not int or not url_ok(updater.get("url")):
            errors.append("updater 的 version 要是整數、url 要是 GitHub 的 https。")
        _check_file(dict(updater, file="SpicaUpdater.exe"), "updater", ".exe", errors)
    return errors


def all_entries(m):
    yield from m.get("mods", [])
    for option in m.get("options", []):
        yield option["main"]
        yield from option.get("needs", [])


def downloads(m):
    """清單裡每一個會從網路抓的東西（url、sha256、size）。"""
    for entry in all_entries(m):
        for item in (entry, entry.get("base") or {}, *entry.get("add", [])):
            if "url" in item:
                yield item
    for item in (m.get("pack"), m.get("updater")):
        if item:
            yield item


def is_manual(item):
    return "page" in item or "page" in item.get("base", {})


def fetch_size(item):
    """玩家為了這一筆要抓多少。"""
    if "base" in item:
        return item["base"]["size"] + sum(a["size"] for a in item.get("add", []))
    return item["size"]


def jar_of(entry, client):
    """客戶端資料夾裡對應這一筆的 jar。"""
    copies = (client or {}).get(entry["id"], [])
    return next((j for j in copies if j["file"] == entry.get("file")), copies[0] if copies else None)


class Result:
    def __init__(self):
        self.manifest, self.errors, self.warnings = None, [], []
        self.uploads = {}  # 資產名 -> 指紋
        self.files = {}  # 指紋 -> 本機檔（組裝用的小檔、原始碼包）
        self.no_reference = []
        self.no_page, self.no_page_required, self.unconfirmed = [], [], []

    def problem(self, strict, text):
        (self.errors if strict else self.warnings).append(text)

    def group(self, strict, title, lines):
        """同一類問題併成一段，幾十行重複的話管理員不會看。"""
        if lines:
            self.problem(strict, f"{title}（{len(lines)} 個）" + "".join(f"\n      - {line}" for line in lines))


def _same(entry, content, sha, jar):
    """清單給的檔換了壓縮方式，玩家手上內容相同的舊檔不用重抓。"""
    known = list(entry.get("same") or [])
    if jar and jars.signature(jars.listing(jar["path"])) == content:
        _, mine, size = jars.digests(jar["path"])
        known.append({"sha256": mine, "size": size, "content": content})
    found = {s["sha256"]: s["size"] for s in known if s.get("content") == content and s["sha256"] != sha}
    return [{"sha256": k, "size": v} for k, v in found.items()]


def _patched(out, entry, jar, item, asset_url, assembler, required, stable):
    """組裝的項目。回傳 item；缺下載頁回 None；拿不到原版回 False（改當一般手動）。"""
    name, base = item["name"], entry["base"]
    try:
        built = assembler.assemble(entry) if assembler else None
    except (jar_patch.PatchError, OSError) as error:
        out.errors.append(f"{name}：組裝沒成功：{error}")
        return None
    if not built:
        out.no_reference.append(name)
        return False
    source = {"file": base["file"], "sha256": built["base_sha256"], "size": built["base_size"]}
    if base.get("url"):
        source["url"] = base["url"]
    elif entry.get("page"):
        source["page"] = entry["page"]
        if entry.get("頁面待確認"):
            out.unconfirmed.append((required, f"{name}：{entry['page']}"))
    else:
        out.no_page.append(name)
        return None
    item.update(sha256=built["sha256"], size=built["size"], base=source)
    if built["drop"]:
        item["drop"] = built["drop"]
    item["add"] = []
    for added in built["add"]:
        item["add"].append({"path": added["path"], "sha256": added["sha256"], "size": added["size"],
                            "url": asset_url(added["name"])})
        out.uploads[added["name"]] = added["sha256"]
        out.files[added["sha256"]] = added["local"]
    if same := _same(entry, jars.signature(built["listing"]), built["sha256"], jar):
        item["same"] = same
    if jar and (lines := assemble.differences(built["listing"], jars.listing(jar["path"]))):
        shown = lines[:10] + (["…還有 %d 個" % (len(lines) - 10)] if len(lines) > 10 else [])
        out.group(stable, f"{name}：組出來的和客戶端現在的檔不一樣", shown)
    return item


def _attach_source(out, entry, jar, source_zip, stable):
    """GPL 的 jar 上傳時要一起附原始碼，少了就擋。"""
    name = entry.get("name")
    try:
        got = source_zip(entry["id"], jar["path"]) if source_zip and jar else None
    except (jar_patch.PatchError, OSError) as error:
        out.errors.append(f"{name}：原始碼打包沒成功：{error}")
        return
    if not got:
        out.errors.append(f"{name}：要附原始碼，但找不到（local.yml 的 plugin_source，和客戶端的 jar）。")
        return
    path, sha, missing, modified, private = got
    if missing:
        out.errors.append(f"{name}：原始碼包少了 jar 裡這些類別的原始碼：{'、'.join(missing)}")
    out.group(stable, f"{name}：原始碼有改過還沒提交的檔，確認和 jar 是同一版", modified)
    out.group(False, f"{name}：原始碼包會公開，這些檔裡有本機路徑", private)
    out.uploads[assemble.asset_name(sha, f"{entry['id']}-source.zip")] = sha
    out.files[sha] = path


def build(source, channel, version, asset_url, client, server, prev=None, base=None, updater=None,
          assembler=None, source_zip=None):
    """組清單並檢查。

    client、server 是 jars.scan 的結果（沒設定位置就 None）。prev 是同一個清單上次發的，
    base 是正式清單上次發的（玩家手上的東西）。asset_url(資產名) 給出公開倉庫的網址。
    updater 是 (版本, 指紋, 大小)。
    """
    out = Result()
    stable = channel == "stable"
    prev = prev or base
    repo_prefix = asset_url("")

    def convert(entry, required):
        name = entry.get("name") or entry.get("id")
        item = {k: entry.get(k) for k in ("id", "name", "file", "sha256", "size")}
        jar = jar_of(entry, client)
        if "base" in entry:
            done = _patched(out, entry, jar, item, asset_url, assembler, required, stable)
            if done is not False:
                return done
        elif official := entry.get("官方檔"):
            if not jar or jars.signature(jars.listing(jar["path"])) == official["content"]:
                item.update({k: official[k] for k in ("url", "sha256", "size")})
                if same := _same(entry, official["content"], official["sha256"], jar):
                    item["same"] = same
                return item
            out.warnings.append(f"{name}：客戶端換過檔了，之前找到的官方檔不能用，重跑 pages。")
        url = None if "base" in entry else entry.get("url")
        if url and not entry.get("可公開") and url.startswith(repo_prefix):
            out.errors.append(f"{name}：寫了可公開: false，卻指到公開倉庫。")
        if not url and entry.get("可公開") and "base" not in entry:
            if jar and RESERVED.search(jar["license"].strip()):
                out.errors.append(f"{name}：jar 裡寫保留所有權利，不能改成可公開。")
            asset = f"{entry.get('sha256')}.jar"
            out.uploads[asset] = entry.get("sha256")
            url = asset_url(asset)
            if entry.get("附原始碼"):
                _attach_source(out, entry, jar, source_zip, stable)
            elif jar and COPYLEFT.search(jar["license"]):
                out.errors.append(f"{name}：GPL 授權的檔要公開就得附原始碼（來源檔加「附原始碼: true」）。")
        if url:
            item["url"] = url
        elif entry.get("page"):
            item["page"] = entry["page"]
            if entry.get("頁面待確認"):
                out.unconfirmed.append((required, f"{name}：{entry['page']}"))
        else:
            out.no_page.append(name)
            return None
        return item

    required_ids = {e["id"] for e in source["mods"]}
    mods = []
    for entry in source["mods"]:
        if entry.get("不寫進清單"):
            continue
        item = convert(entry, True)
        if item:
            mods.append(item)
        else:
            out.no_page_required.append(f"{entry['name']}（{entry['file']}）")

    options = []
    for option in source["options"]:
        if option["main"].get("不寫進清單"):
            continue
        main = convert(option["main"], False)
        needs = [convert(e, False) for e in option.get("needs") or [] if e["id"] not in required_ids]
        if not main or None in needs:
            out.warnings.append(f"選裝「{option['name']}」缺下載來源，這次不寫進清單。")
            continue
        options.append({"key": option["key"], "name": option["name"], "desc": option["desc"],
                        "recommended": option.get("recommended", False), "main": main, "needs": needs})

    out.group(False, "缺官方原檔的參考檔（local.yml 的 originals），列成一般手動："
              "缺這個模組的玩家抓到的原版會對不上指紋", out.no_reference)
    out.group(stable, "必裝但缺下載頁 page" + ("" if stable else "，這次的測試清單沒寫它們"), out.no_page_required)
    title = "下載頁是從 jar 抄的（頁面待確認），打開看是不是那個檔的下載頁"
    out.group(stable, "必裝：" + title, [line for required, line in out.unconfirmed if required])
    out.group(False, "選裝：" + title, [line for required, line in out.unconfirmed if not required])

    current = {e["id"] for e in source["mods"]}
    for option in source["options"]:
        current |= {option["main"]["id"]} | {e["id"] for e in option.get("needs") or []}
    dropped = set(source["不再管"])

    remove = {}
    for rule in source["remove"]:
        if not rule.get("id") or rule.get("代號待確認"):
            out.errors.append(f"remove 裡的「{rule.get('name')}」代號待確認，查到代號填進 id 才能發。")
            continue
        remove[rule["id"]] = {"id": rule["id"], **({"force": True} if rule.get("force") else {})}
    # 移走過的要一直留著：很久沒開遊戲的玩家還沒移到
    for old in (base, prev):
        for rule in (old or {}).get("remove", []):
            if rule["id"] in current:
                out.warnings.append(f"上一版要玩家移走 {rule['id']}，這次又加回來了，確認是故意的。")
            elif rule["id"] not in dropped:
                remove.setdefault(rule["id"], rule)

    m = {"format": 1, "version": version, "notes": list(source["notes"]), "mods": mods, "options": options,
         "remove": list(remove.values())}
    if pack := source.get("pack"):
        m["pack"] = {k: pack.get(k) for k in ("file", "sha256", "size", "url", "desc")}
    if source.get("updater"):
        if updater:
            m["updater"] = {"version": updater[0], "url": asset_url(f"{updater[1]}.exe"),
                            "sha256": updater[1], "size": updater[2]}
            out.uploads[f"{updater[1]}.exe"] = updater[1]
        else:
            out.errors.append("來源檔寫了 updater，但 local.yml 沒有 updater_exe。")
    out.manifest = m
    out.errors += validate(m)
    if not mods:
        out.errors.append("必裝清單是空的。")

    if prev:
        gone = {e["id"] for e in all_entries(prev)} - current - set(remove) - dropped
        for mod_id in sorted(gone):
            out.errors.append(f"{mod_id} 從清單消失了。要玩家刪掉就寫進 remove，只是不再管就寫進「不再管」。")
    _check_new_manual(out, source, base)
    _check_folders(out, source, stable, client, server, dropped | set(remove))
    if not source["notes"]:
        out.warnings.append("notes 是空的，玩家看不到這次更新了什麼。")
    return out


def _check_new_manual(out, source, base):
    manual = [e for e in out.manifest["mods"] if is_manual(e)]
    if not base:
        if manual:
            out.warnings.append(f"還沒有發過正式清單，沒辦法判斷哪些是新模組（目前手動下載 {len(manual)} 個）。")
        return
    had = {e["id"]: e for e in all_entries(base)}
    allowed = {e["id"] for e in source["mods"] if e.get("允許手動")}
    for item in manual:
        if item["id"] not in had:
            if item["id"] not in allowed:
                out.errors.append(f"{item['name']}：新的必裝模組不能自動下載。先找能自動下載的來源；"
                                  "決定照發就加一行「允許手動: true」。")
        elif had[item["id"]]["sha256"] != item["sha256"]:
            out.warnings.append(f"{item['name']} 換版了，但它是手動下載的：更新器不會幫玩家換，要請玩家自己抓。")


def _check_folders(out, source, stable, client, server, ignored):
    """和實際的模組資料夾比對。"""
    if client is None or server is None:
        out.problem(stable, "local.yml 沒寫 client_mods 和 server_mods，沒辦法比對伺服器版本。")
    client, server_known = client or {}, server is not None
    server = server or {}
    listed_mods = [e for e in source["mods"] if not e.get("不寫進清單")]

    provided, needed = set(), {}
    for entry in listed_mods:
        jar = jar_of(entry, client)
        if not jar:
            out.warnings.append(f"{entry['name']}：客戶端資料夾找不到，沒辦法檢查它需要什麼。")
            continue
        if jar["version"] != entry.get("version") \
                or jar["path"].stat().st_size != entry.get("size"):
            out.warnings.append(f"{entry['name']}：客戶端資料夾的檔和來源檔不一樣，換過檔的話請先跑 init。")
        provided |= jar["provides"]
        for dep in jar["deps"]:
            needed.setdefault(dep, entry["name"])
    for dep in sorted(set(needed) - provided):
        out.errors.append(f"{needed[dep]} 需要 {dep}，但必裝清單沒有它，缺的玩家會開不了遊戲。")

    for option in source["options"]:
        own = [j for j in (jar_of(e, client) for e in [option["main"], *(option.get("needs") or [])]) if j]
        have = provided.union(*(j["provides"] for j in own))
        for dep in sorted(set().union(*(j["deps"] for j in own)) - have):
            out.errors.append(f"選裝「{option['name']}」需要 {dep}，但清單沒有帶它。")

    if not server_known:
        return
    out.group(False, "兩邊版本不同、已註明可以（清單用客戶端那版）", [
        f"{e['name']}：清單 {e.get('version')}、伺服器 {server[e['id']][0]['version']}" for e in listed_mods
        if e.get("版本可不同") and server.get(e["id"]) and server[e["id"]][0]["version"] != e.get("version")])
    for entry in listed_mods:
        if entry.get("純客戶端"):
            continue
        copies = server.get(entry["id"])
        if not copies:
            if not (jar := jar_of(entry, client)) or not jar["provides"] & set(needed):
                out.problem(stable, f"伺服器已經沒有 {entry['name']}。要玩家刪掉就搬到 remove，只是不再管就寫進「不再管」。")
        elif copies[0]["version"] != entry.get("version") and not entry.get("版本可不同"):
            out.problem(stable, f"{entry['name']} 版本不同：清單 {entry.get('version')}、伺服器 {copies[0]['version']}。"
                        "要和伺服器重開同時發；不影響連線的話寫「版本可不同: true」。")
    listed = {e["id"] for e in source["mods"]} | {o["main"]["id"] for o in source["options"]}
    for mod_id in sorted((set(client) & set(server)) - listed - ignored):
        out.problem(stable, f"{mod_id} 客戶端和伺服器都有，但清單沒寫，請先跑 init。")


def changes(old, new):
    """用中文列出兩份清單的差別。"""
    if not old:
        return [f"第一次發布：必裝 {len(new['mods'])} 個、選裝 {len(new['options'])} 項、要移走 {len(new['remove'])} 個。"]
    lines = []
    before = {e["id"]: e for e in all_entries(old)}
    after = {e["id"]: e for e in all_entries(new)}
    lines += [f"新增：{after[i]['name']}（{after[i]['file']}）" for i in after if i not in before]
    lines += [f"不在清單了：{before[i]['name']}" for i in before if i not in after]
    for mod_id, item in after.items():
        was = before.get(mod_id)
        if was and was["sha256"] != item["sha256"]:
            lines.append(f"換檔：{item['name']}　{was['file']} → {item['file']}")
        elif was and any(was.get(k) != item.get(k) for k in ("url", "page", "base", "add")):
            lines.append(f"改下載來源：{item['name']}")
    for label, key, field in (("必裝", "mods", "id"), ("要移走", "remove", "id"), ("選裝", "options", "key")):
        was, now = {x[field] for x in old.get(key, [])}, {x[field] for x in new[key]}
        if key != "mods":
            lines += [f"{label}多了：{x}" for x in sorted(now - was)]
            lines += [f"{label}少了：{x}" for x in sorted(was - now)]
    if (old.get("pack") or {}).get("file") != (new.get("pack") or {}).get("file"):
        lines.append(f"材質包：{(new.get('pack') or {}).get('file', '不管了')}")
    if old.get("updater") != new.get("updater"):
        lines.append("更新器本身換版了。")
    if old.get("notes") != new.get("notes"):
        lines.append("玩家看到的更新內容：" + "；".join(new["notes"]))
    return lines or ["清單內容沒有改變。"]
