"""發布工具的測試。執行：python -X utf8 test_publish.py"""
import base64
import contextlib
import hashlib
import io
import json
import shutil
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

import yaml

import jars
import manifest
import publish
import release
import sources

REPO = "someone/updater"
PACK_SHA = "a" * 64


def make_jar(folder, file, mod_id, version="1.0", deps=(), license_="MIT", url=None, extra=""):
    """做一個最小的假模組。deps 是必要的相依代號。"""
    toml = f'modLoader="javafml"\nlicense="{license_}"\n[[mods]]\nmodId="{mod_id}"\nversion="{version}"\n'
    toml += f'displayName="{mod_id.title()}"\n'
    if url:
        toml += f'displayURL="{url}"\n'
    for dep in deps:
        toml += f'[[dependencies.{mod_id}]]\nmodId="{dep}"\nmandatory=true\nside="CLIENT"\n'
    path = Path(folder) / file
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("META-INF/mods.toml", toml)
        z.writestr("data.txt", extra or file)
    return path


class FakeUploader:
    """假的 GitHub：清單和檔案都放在記憶體。"""

    def __init__(self, repo=REPO):
        self.lists, self.assets, self.calls = {}, {}, []
        self.broken = set()

    def read_list(self, channel):
        return self.lists.get(channel)

    def write_list(self, channel, text, old):
        assert self.lists.get(channel) == old, "清單在中途被改過"
        self.calls.append(("write_list", channel))
        self.lists[channel] = text

    def has_asset(self, name):
        return name in self.assets

    def upload(self, name, path):
        self.calls.append(("upload", name))
        self.assets[name] = Path(path).read_bytes()

    def fingerprint(self, url):
        self.calls.append(("check", url))
        if url in self.broken:
            raise release.PublishError("抓不到")
        name = url.rsplit("/", 1)[-1]
        if name in self.assets:
            data = self.assets[name]
            return hashlib.sha256(data).hexdigest(), len(data)
        return self.external[url]

    external: dict = {}


class FakeNet:
    """假的網路：Modrinth、CurseForge、GitHub 查詢都在記憶體裡。"""

    def __init__(self, uploader):
        self.uploader = uploader
        self.hashes, self.projects, self.remote, self.cf = {}, {}, {}, {}
        self.downloaded = []

    def publish_file(self, url, path, project=None, version=None):
        self.remote[url] = Path(path)
        sha1, sha256, size = jars.digests(path)
        self.uploader.external[url] = (sha256, size)
        if project:
            self.projects.setdefault(project, []).append(
                {"version": version, "file": Path(path).name, "url": url, "size": size, "sha1": sha1})

    def lookup(self, hashes):
        return {h: self.hashes[h] for h in hashes if h in self.hashes}

    def versions(self, project):
        return self.projects.get(project, [])

    def search(self, query):
        return []

    def listing(self, url, size):
        with zipfile.ZipFile(self.remote[url]) as z:
            return {i.filename: i.CRC for i in z.infolist()}

    def download(self, url, path):
        self.downloaded.append(url)
        shutil.copyfile(self.remote[url], path)

    def curseforge(self, slug):
        return self.cf.get(slug)

    def release_asset(self, url):
        return PACK_SHA, 10

    def sha1(self, path):
        return jars.digests(path)[0]


class Base(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="spica-pub-"))
        self.addCleanup(shutil.rmtree, self.root, True)
        self.client, self.server = self.root / "client" / "mods", self.root / "server"
        self.pub = self.root / "publish"
        for folder in (self.client, self.server, self.pub):
            folder.mkdir(parents=True)
        self.uploader = FakeUploader()
        self.uploader.external = {}
        self.net = FakeNet(self.uploader)
        self.modrinth = self.net.hashes
        self.lang = self.root / "lang"
        self.tracked, self.modified = [], []
        self.write_local(repo=REPO)

    def write_local(self, **extra):
        local = {"client_mods": str(self.client), "server_mods": str(self.server), "lang_dir": str(self.lang), **extra}
        (self.pub / "local.yml").write_text(yaml.safe_dump(local, allow_unicode=True), "utf-8")

    def both(self, file, mod_id, version="1.0", on_modrinth=True, **kw):
        """客戶端和伺服器都有的模組。"""
        path = make_jar(self.client, file, mod_id, version, **kw)
        shutil.copy(path, self.server / file)
        if on_modrinth:
            self.on_modrinth(path)
        return path

    def on_modrinth(self, path):
        sha1, sha256, size = jars.digests(path)
        url = f"https://cdn.modrinth.com/data/x/{sha1}.jar"
        self.modrinth[sha1] = url
        self.uploader.external[url] = (sha256, size)

    def run_cli(self, *args):
        out = io.StringIO()
        self.uploader.external[release_pack_url()] = (PACK_SHA, 10)
        with contextlib.redirect_stdout(out):
            code = publish.main(
                list(args), root=self.pub,
                uploader=lambda repo: self.uploader,
                net=self.net,
                git_files=lambda folder: (self.tracked, self.modified))
        return code, out.getvalue()

    def source(self):
        return yaml.safe_load((self.pub / "source.yml").read_text("utf-8"))

    def edit(self, change):
        src = self.source()
        change(src)
        sources.save(self.pub / "source.yml", src)

    def entry(self, src, mod_id):
        return next(m for m in src["mods"] if m["id"] == mod_id)

    def built(self, channel="test"):
        return json.loads((self.pub / "out" / f"{channel}.json").read_text("utf-8"))

    def init(self):
        code, out = self.run_cli("init")
        self.assertEqual(code, 0, out)
        return out


def release_pack_url():
    return sources.PACK_URL.format(n=18)


class JarTest(Base):
    def test_id_order_and_file_version(self):
        path = self.client / "a.jar"
        with zipfile.ZipFile(path, "w") as z:
            z.writestr("META-INF/mods.toml", 'license="MIT"\n[[mods]]\nmodId="AbC"\nversion="${file.jarVersion}"\n')
            z.writestr("META-INF/MANIFEST.MF", "Implementation-Version: 2.5\nAutomatic-Module-Name: other\n")
        jar = jars.read(path)
        self.assertEqual((jar["id"], jar["version"]), ("abc", "2.5"))

    def test_fabric_and_manifest_name(self):
        with zipfile.ZipFile(self.client / "f.jar", "w") as z:
            z.writestr("fabric.mod.json", '{"id":"Fab","version":"9"}')
        with zipfile.ZipFile(self.client / "k.jar", "w") as z:
            z.writestr("META-INF/MANIFEST.MF", "Automatic-Module-Name: the.Kotlin\n")
        self.assertEqual(jars.read(self.client / "f.jar")["id"], "fab")
        self.assertEqual(jars.read(self.client / "k.jar")["id"], "the.kotlin")

    def test_broken_files_skipped(self):
        (self.client / "bad.jar").write_bytes(b"not a zip")
        (self.client / "note.txt").write_text("x", "utf-8")
        (self.client / "sub").mkdir()
        make_jar(self.client, "good.jar", "good")
        self.assertEqual(list(jars.scan(self.client)), ["good"])


def good_manifest():
    mod = {"id": "a", "name": "A", "file": "a.jar", "sha256": "0" * 64, "size": 1,
           "url": "https://cdn.modrinth.com/a.jar"}
    manual = {"id": "b", "name": "B", "file": "[中文] b.jar", "sha256": "1" * 64, "size": 1,
              "page": "https://www.curseforge.com/b"}
    opt = dict(mod, id="c", file="c.jar")
    return {"format": 1, "version": "2027-01-03.1", "notes": [], "mods": [mod, manual],
            "options": [{"key": "c", "name": "C", "desc": "說明", "recommended": False, "main": opt, "needs": []}],
            "remove": [{"id": "citadel", "force": True}],
            "pack": {"file": "SPICA-pack-v18.zip", "sha256": "2" * 64, "size": 1, "desc": "材質包",
                     "url": release_pack_url()}}


class ValidateTest(unittest.TestCase):
    def test_good(self):
        self.assertEqual(manifest.validate(good_manifest()), [])

    def test_bad_values(self):
        cases = {
            "檔名帶路徑": lambda m: m["mods"][0].update(file="../a.jar"),
            "檔名帶磁碟": lambda m: m["mods"][0].update(file="c:a.jar"),
            "副檔名": lambda m: m["mods"][0].update(file="a.exe"),
            "http": lambda m: m["mods"][0].update(url="http://cdn.modrinth.com/a.jar"),
            "別的主機": lambda m: m["mods"][0].update(url="https://example.com/a.jar"),
            "帳號混淆": lambda m: m["mods"][0].update(url="https://github.com@example.com/a.jar"),
            "下載頁主機": lambda m: m["mods"][1].update(page="https://curseforge.com/b"),
            "沒有來源": lambda m: m["mods"][1].pop("page"),
            "兩種來源": lambda m: m["mods"][0].update(page="https://github.com/a"),
            "指紋": lambda m: m["mods"][0].update(sha256="xyz"),
            "大小": lambda m: m["mods"][0].update(size=0),
            "必裝又移走": lambda m: m["remove"].append({"id": "a"}),
            "代號重複": lambda m: m["mods"].append(dict(m["mods"][0], file="z.jar")),
            "檔名重複": lambda m: m["mods"][1].update(file="A.jar"),
            "格式": lambda m: m.update(format=2),
            "版本": lambda m: m.update(version="1"),
            "材質包副檔名": lambda m: m["pack"].update(file="SPICA-pack-v18.jar"),
            "說明用字": lambda m: m["options"][0].update(desc="需要前置"),
            "說明太長": lambda m: m["options"][0].update(desc="長" * 26),
            "公告用字": lambda m: m.update(notes=["更新失敗"]),
        }
        for name, change in cases.items():
            with self.subTest(name):
                m = good_manifest()
                change(m)
                self.assertNotEqual(manifest.validate(m), [])

    def test_next_version(self):
        self.assertEqual(manifest.next_version([], "2027-01-03"), "2027-01-03.1")
        self.assertEqual(manifest.next_version(["2027-01-03.2", "2027-01-03.10", "2027-01-02.99"],
                                               "2027-01-03"), "2027-01-03.11")


class InitTest(Base):
    def test_required_is_both_sides_plus_dependencies(self):
        self.both("core.jar", "core", deps=["lib"])
        make_jar(self.client, "lib.jar", "lib")
        make_jar(self.client, "mine.jar", "minimapmine")
        make_jar(self.server, "serveronly.jar", "serveronly")
        self.init()
        self.assertEqual([m["id"] for m in self.source()["mods"]], ["core", "lib"])

    def test_defaults(self):
        self.both("core.jar", "core")
        make_jar(self.client, "ta.jar", "textanimator")
        self.init()
        src = self.source()
        self.assertEqual([r["id"] for r in src["remove"]],
                         ["dragnvehicles", "iwannaskate", "citadel", "bettercombat", "cnpccombat", "immediatelyfast"])
        ta = next(o for o in src["options"] if o["key"] == "textanimator")
        self.assertTrue(ta["main"]["可公開"])
        self.assertFalse(ta["recommended"])
        self.assertFalse(self.entry(src, "core")["可公開"])
        for option in sources.OPTIONS:
            self.assertLessEqual(len(option["desc"]), 25, option["desc"])

    def test_file_name_kept_until_content_changes(self):
        self.both("core.jar", "core")
        make_jar(self.client, "old-name.jar", "textanimator", "1.0")
        self.init()
        self.edit(lambda s: s["options"][0]["main"].update(file="ta-1.0.jar"))
        self.init()
        self.assertEqual(self.source()["options"][0]["main"]["file"], "ta-1.0.jar")
        (self.client / "old-name.jar").unlink()
        make_jar(self.client, "ta-1.1.jar", "textanimator", "1.1")
        self.init()
        self.assertEqual(self.source()["options"][0]["main"]["file"], "ta-1.1.jar")

    def test_rerun_keeps_hand_edits(self):
        self.both("core-1.jar", "core", "1.0", on_modrinth=False, url="https://github.com/a/b")
        self.init()
        self.assertTrue(self.entry(self.source(), "core")["頁面待確認"])

        def hand(src):
            core = self.entry(src, "core")
            core.update(name="手改名", page="https://modrinth.com/mod/core", 版本可不同=True, 備註="記事")
            del core["頁面待確認"]
            src["notes"] = ["新內容"]
            src["remove"] = [{"id": "zzz", "name": "Z"}]
        self.edit(hand)
        for folder in (self.client, self.server):
            (folder / "core-1.jar").unlink()
        self.both("core-2.jar", "core", "2.0", on_modrinth=False)
        self.init()
        src = self.source()
        core = self.entry(src, "core")
        self.assertEqual((core["file"], core["version"], core["name"], core["page"]),
                         ("core-2.jar", "2.0", "手改名", "https://modrinth.com/mod/core"))
        self.assertTrue(core["版本可不同"])
        self.assertNotIn("頁面待確認", core)
        self.assertEqual((core["備註"], src["notes"], src["remove"]), ("記事", ["新內容"], [{"id": "zzz", "name": "Z"}]))

    def test_disallowed_display_url_not_used(self):
        self.both("core.jar", "core", on_modrinth=False, url="http://www.curseforge.com/x")
        self.init()
        self.assertNotIn("page", self.entry(self.source(), "core"))

    def test_duplicate_picks_newest(self):
        make_jar(self.client, "core-1.9.jar", "core", "1.9")
        self.both("core-1.10.jar", "core", "1.10")
        out = self.init()
        self.assertEqual(self.entry(self.source(), "core")["file"], "core-1.10.jar")
        self.assertIn("兩份", out)


class BuildTest(Base):
    def ready(self):
        self.both("core.jar", "core")
        self.init()

    def build(self, channel="stable"):
        return self.run_cli("build", "--channel", channel)

    def history(self, channel="stable"):
        release.History(self.pub / "history").save(channel, self.built(channel))

    def test_build_and_local_paths_not_leaked(self):
        self.ready()
        code, out = self.build()
        self.assertEqual(code, 0, out)
        self.assertEqual(manifest.validate(self.built("stable")), [])
        for file in (self.pub / "out" / "stable.json", self.pub / "source.yml"):
            self.assertNotIn(self.root.name, file.read_text("utf-8"))

    # 擋下一：兩邊版本不同
    def test_block_version_mismatch(self):
        self.ready()
        (self.server / "core.jar").unlink()
        make_jar(self.server, "core.jar", "core", "2.0")
        code, out = self.build("stable")
        self.assertEqual(code, 1)
        self.assertIn("版本不同", out)
        code, out = self.build("test")
        self.assertEqual(code, 0, out)
        self.assertIn("版本不同", out)
        self.edit(lambda s: self.entry(s, "core").update(版本可不同=True))
        self.assertEqual(self.build("stable")[0], 0)

    # 擋下二：從清單消失
    def test_block_silent_disappearance(self):
        self.both("gone.jar", "gone")
        self.ready()
        self.build()
        self.history()
        (self.server / "gone.jar").unlink()
        (self.client / "gone.jar").unlink()
        self.edit(lambda s: s.update(mods=[m for m in s["mods"] if m["id"] != "gone"]))
        for channel in ("test", "stable"):
            code, out = self.build(channel)
            self.assertEqual(code, 1, out)
            self.assertIn("不再管", out)
        self.edit(lambda s: s.update(不再管=["gone"]))
        self.assertEqual(self.build()[0], 0)

    def test_block_mod_no_longer_on_server(self):
        self.both("gone.jar", "gone")
        self.ready()
        (self.server / "gone.jar").unlink()
        self.assertEqual(self.build("stable")[0], 1)
        self.assertEqual(self.build("test")[0], 0)
        self.edit(lambda s: self.entry(s, "gone").update(純客戶端=True))
        self.assertEqual(self.build("stable")[0], 0)

    # 擋下三：檔案沒上傳完就換清單
    def test_block_list_before_files_verified(self):
        self.ready()
        self.uploader.broken.add(next(iter(self.modrinth.values())))
        code, out = self.run_cli("publish", "--channel", "test", "--yes")
        self.assertEqual(code, 1, out)
        self.assertNotIn("test", self.uploader.lists)
        self.assertEqual(release.History(self.pub / "history").all("test"), [])

    # 擋下四：新的必裝模組不能自動下載
    def test_block_new_manual_required(self):
        self.ready()
        self.build()
        self.history()
        self.both("new.jar", "newmod", on_modrinth=False, url="https://github.com/a/new")
        self.init()
        self.edit(lambda s: self.entry(s, "newmod").pop("頁面待確認"))
        for channel in ("test", "stable"):
            code, out = self.build(channel)
            self.assertEqual(code, 1, out)
            self.assertIn("自動下載", out)
        self.edit(lambda s: self.entry(s, "newmod").update(允許手動=True))
        self.assertEqual(self.build()[0], 0)

    def test_manual_without_page(self):
        self.both("m.jar", "manual", on_modrinth=False)
        self.ready()
        code, out = self.build("test")
        self.assertEqual(code, 0, out)
        self.assertEqual([m["id"] for m in self.built("test")["mods"]], ["core"])
        self.assertIn("缺下載頁", out)
        self.assertEqual(self.build("stable")[0], 1)

    def test_problems_are_grouped(self):
        for n in range(3):
            self.both(f"m{n}.jar", f"manual{n}", on_modrinth=False)
        self.ready()
        out = self.build("stable")[1]
        self.assertEqual(out.count("缺下載頁 page"), 1)
        self.assertIn("（3 個）", out)

    def test_allowed_version_difference_is_listed(self):
        self.ready()
        (self.server / "core.jar").unlink()
        make_jar(self.server, "core.jar", "core", "2.0")
        self.edit(lambda s: self.entry(s, "core").update(版本可不同=True))
        code, out = self.build("stable")
        self.assertEqual(code, 0, out)
        self.assertIn("伺服器 2.0", out)

    def test_unconfirmed_page(self):
        self.both("m.jar", "manual", on_modrinth=False, url="https://github.com/a/m")
        self.ready()
        self.assertEqual(self.build("test")[0], 0)
        code, out = self.build("stable")
        self.assertEqual(code, 1)
        self.assertIn("頁面待確認", out)

    def test_private_is_page_only_and_never_uploaded(self):
        self.both("secret.jar", "secret", on_modrinth=False, url="https://github.com/a/s")
        self.both("open.jar", "escalated", on_modrinth=False)
        self.ready()
        self.edit(lambda s: self.entry(s, "secret").pop("頁面待確認"))
        code, out = self.run_cli("publish", "--channel", "stable", "--yes")
        self.assertEqual(code, 0, out)
        live = {m["id"]: m for m in json.loads(self.uploader.lists["stable"])["mods"]}
        self.assertNotIn("url", live["secret"])
        self.assertIn(f"github.com/{REPO}/", live["escalated"]["url"])
        self.assertEqual(list(self.uploader.assets), [live["escalated"]["sha256"] + ".jar"])

    def test_private_with_own_repo_url_blocked(self):
        self.ready()
        self.edit(lambda s: self.entry(s, "core").update(url=release.asset_url(REPO, "x.jar")))
        self.assertEqual(self.build("test")[0], 1)

    def test_flags_must_be_true_or_false(self):
        self.ready()
        self.edit(lambda s: self.entry(s, "core").update(可公開="否"))
        code, out = self.build("test")
        self.assertEqual(code, 1)
        self.assertIn("true 或 false", out)

    def test_reserved_license_cannot_be_public(self):
        self.both("r.jar", "reserved", on_modrinth=False, license_="All Rights Reserved")
        self.ready()
        self.edit(lambda s: self.entry(s, "reserved").update(可公開=True))
        code, out = self.build("test")
        self.assertEqual(code, 1)
        self.assertIn("保留所有權利", out)

    def test_missing_dependency_blocked(self):
        self.both("core.jar", "core", deps=["lib"])
        make_jar(self.client, "lib.jar", "lib")
        self.init()
        self.edit(lambda s: s.update(mods=[m for m in s["mods"] if m["id"] != "lib"]))
        code, out = self.build("test")
        self.assertEqual(code, 1)
        self.assertIn("lib", out)

    def test_new_shared_mod_not_in_source(self):
        self.ready()
        self.both("late.jar", "late")
        code, out = self.build("stable")
        self.assertEqual(code, 1)
        self.assertIn("late", out)

    def test_unknown_remove_id_blocked(self):
        self.ready()
        self.edit(lambda s: s["remove"].append({"id": "", "name": "某模組", "代號待確認": True}))
        code, out = self.build("test")
        self.assertEqual(code, 1)
        self.assertIn("代號待確認", out)

    def test_removal_is_carried_over(self):
        self.ready()
        self.build()
        self.history()
        self.edit(lambda s: s.update(remove=[]))
        self.assertEqual(self.build()[0], 0)
        self.assertIn("citadel", [r["id"] for r in self.built("stable")["remove"]])

    def test_option_dropped_when_no_source(self):
        make_jar(self.client, "y.jar", "bridgingmod")
        self.ready()
        code, out = self.build("stable")
        self.assertEqual(code, 0, out)
        self.assertEqual(self.built("stable")["options"], [])
        self.assertIn("BridgingMod", out)


class PublishTest(Base):
    def ready(self):
        self.both("core.jar", "core")
        self.init()

    def test_needs_yes_and_repo(self):
        self.ready()
        code, out = self.run_cli("publish", "--channel", "test")
        self.assertEqual(code, 1)
        self.assertIn("--yes", out)
        self.write_local()
        code, out = self.run_cli("publish", "--channel", "test", "--yes")
        self.assertEqual(code, 1)
        self.assertIn("repo", out)
        self.assertEqual(self.uploader.calls, [])

    def test_order_upload_check_then_list(self):
        self.both("open.jar", "escalated", on_modrinth=False)
        self.ready()
        code, out = self.run_cli("publish", "--channel", "test", "--yes")
        self.assertEqual(code, 0, out)
        kinds = [c[0] for c in self.uploader.calls]
        self.assertEqual(kinds[-1], "write_list")
        self.assertLess(kinds.index("upload"), kinds.index("check"))
        self.assertNotIn("stable", self.uploader.lists)
        self.assertEqual(len(release.History(self.pub / "history").all("test")), 1)

    def test_remote_newer_than_history_blocked(self):
        self.ready()
        other = good_manifest()
        other["version"] = "2999-01-01.1"
        self.uploader.lists["stable"] = json.dumps(other)
        code, out = self.run_cli("publish", "--channel", "stable", "--yes")
        self.assertEqual(code, 1, out)
        self.assertEqual(self.uploader.calls, [])

    def test_rollback(self):
        self.ready()
        self.run_cli("publish", "--channel", "stable", "--yes")
        first = json.loads(self.uploader.lists["stable"])
        self.both("bad.jar", "bad")
        self.init()
        code, out = self.run_cli("publish", "--channel", "stable", "--yes")
        self.assertEqual(code, 0, out)
        second = json.loads(self.uploader.lists["stable"])
        code, out = self.run_cli("rollback", "--channel", "stable")
        self.assertEqual(code, 1)
        code, out = self.run_cli("rollback", "--channel", "stable", "--yes")
        self.assertEqual(code, 0, out)
        live = json.loads(self.uploader.lists["stable"])
        self.assertEqual(live["mods"], first["mods"])
        self.assertNotIn(live["version"], (first["version"], second["version"]))
        self.assertIn("bad", [r["id"] for r in live["remove"]])
        # 連退兩次會把壞版叫回來
        self.assertEqual(self.run_cli("rollback", "--channel", "stable", "--yes")[0], 1)

    def test_zip(self):
        self.both("old.jar", "old")
        self.ready()
        self.run_cli("publish", "--channel", "stable", "--yes")
        self.both("manual.jar", "manual", on_modrinth=False, url="https://github.com/a/m")
        self.init()
        self.edit(lambda s: self.entry(s, "manual").update(允許手動=True, 頁面待確認=False))
        code, out = self.run_cli("publish", "--channel", "stable", "--yes")
        self.assertEqual(code, 0, out)
        code, out = self.run_cli("zip")
        self.assertEqual(code, 0, out)
        with zipfile.ZipFile(next((self.pub / "out").glob("*.zip"))) as z:
            names = z.namelist()
            text = z.read("更新說明.txt").decode("utf-8-sig")
        self.assertIn("mods/manual.jar", names)
        self.assertNotIn("mods/old.jar", names)
        self.assertIn("Citadel", text)


class GitHubTest(unittest.TestCase):
    """只驗指令的組法；執行器換成假的，不會真的叫 gh。"""

    def test_write_list_uses_stdin(self):
        seen = []
        live = json.dumps({"sha": "s", "content": base64.b64encode(b"old").decode()})
        hub = release.GitHub(REPO, run=lambda args, data=None: seen.append((args, data)) or (0, live, ""))
        with self.assertRaises(release.PublishError):  # 中途被改過就不蓋
            hub.write_list("test", "x", "other")
        hub.write_list("test", "x" * 50000, "old")
        args, data = seen[-1]
        self.assertIn("--input", args)
        self.assertEqual(base64.b64decode(json.loads(data)["content"]), b"x" * 50000)
        self.assertTrue(all(len(a) < 1000 for a in args))

    def test_missing_list_is_none_other_errors_raise(self):
        hub = release.GitHub(REPO, run=lambda args, data=None: (1, "", "gh: Not Found (HTTP 404)"))
        self.assertIsNone(hub.read_list("test"))
        hub = release.GitHub(REPO, run=lambda args, data=None: (1, "", "HTTP 500"))
        with self.assertRaises(release.PublishError):
            hub.read_list("test")


def load_tests(loader, tests, pattern):
    """兩個測試檔一起跑。"""
    if __name__ == "__main__":
        sys.modules["test_publish"] = sys.modules[__name__]
    import test_assemble
    tests.addTests(loader.loadTestsFromModule(test_assemble))
    return tests


if __name__ == "__main__":
    unittest.main()
