"""組裝、原始碼包、找下載頁的測試。跟 test_publish.py 一起跑：python -X utf8 test_publish.py"""
import hashlib
import io
import json
import shutil
import unittest
import zipfile
from pathlib import Path
from unittest import mock

import assemble
import jar_patch
import jars
import net as network
import pages
import release
import sources
from test_publish import PACK_SHA, REPO, Base, make_jar


class PatchCaseTest(unittest.TestCase):
    """更新器（C#）用同一份對照題，兩邊輸出要逐位元組相同。"""

    def test_case(self):
        folder = Path(__file__).resolve().parent.parent / "test" / "patch"
        case = json.loads((folder / "case.json").read_text("utf-8"))
        base = (folder / "base.jar").read_bytes()
        self.assertEqual(hashlib.sha256(base).hexdigest(), case["baseSha256"])
        add = [(a["path"], a["text"].encode("utf-8")) for a in case["add"]]
        out = jar_patch.build(base, case["drop"], add)
        self.assertEqual((hashlib.sha256(out).hexdigest(), len(out)), (case["sha256"], case["size"]))


ZH = "assets/mcwholidays/lang/zh_tw.json"
URL = "https://cdn.modrinth.com/data/h/official.jar"


class AssembleTest(Base):
    def setUp(self):
        super().setUp()
        (self.lang / "mcwholidays").mkdir(parents=True)
        (self.lang / "mcwholidays" / "zh_tw.json").write_text('{"a":"繁中"}', "utf-8")
        self.official = make_jar(self.root, "official.jar", "mcwholidays", "1.1.2", license_="All Rights Reserved")
        self.net.publish_file(URL, self.official, "macaws-holidays", "1.1.2")
        self.mine = self.client / "holidays.jar"
        shutil.copy(self.official, self.mine)
        with zipfile.ZipFile(self.mine, "a", zipfile.ZIP_DEFLATED) as z:
            z.write(self.lang / "mcwholidays" / "zh_tw.json", ZH)
        shutil.copy(self.mine, self.server / "holidays.jar")
        self.init()

    def build(self, channel="stable"):
        return self.run_cli("build", "--channel", channel)

    def test_manifest_entry(self):
        code, out = self.build()
        self.assertEqual(code, 0, out)
        entry = self.built("stable")["mods"][0]
        self.assertNotIn("url", entry)
        self.assertEqual(entry["base"]["url"], URL)
        self.assertEqual(entry["add"][0]["path"], ZH)
        self.assertIn(f"github.com/{REPO}/", entry["add"][0]["url"])
        # 清單寫的指紋就是照標準組出來的
        data = jar_patch.build(self.official.read_bytes(), [],
                               [(ZH, (self.lang / "mcwholidays" / "zh_tw.json").read_bytes())])
        self.assertEqual(entry["sha256"], hashlib.sha256(data).hexdigest())
        # 玩家手上那個壓縮方式不同的檔不用重抓
        self.assertEqual(entry["same"], [{"sha256": jars.digests(self.mine)[1], "size": self.mine.stat().st_size}])
        self.assertEqual(self.net.downloaded, [URL])
        self.build()
        self.assertEqual(self.net.downloaded, [URL], "抓過不重抓")

    def test_third_party_jar_never_uploaded(self):
        code, out = self.run_cli("publish", "--channel", "stable", "--yes")
        self.assertEqual(code, 0, out)
        names = list(self.uploader.assets)
        self.assertEqual(len(names), 1)
        self.assertTrue(names[0].endswith("-zh_tw.json"), names)
        data = self.uploader.assets[names[0]]
        self.assertTrue(names[0].startswith(hashlib.sha256(data).hexdigest()[:12]))
        forbidden = {jars.digests(p)[1] for p in (self.mine, self.official)}
        forbidden.add(json.loads(self.uploader.lists["stable"])["mods"][0]["sha256"])
        self.assertFalse(forbidden & {hashlib.sha256(d).hexdigest() for d in self.uploader.assets.values()})

    def test_even_marked_public_is_not_uploaded(self):
        self.edit(lambda s: self.entry(s, "mcwholidays").update(可公開=True))
        self.run_cli("publish", "--channel", "stable", "--yes")
        self.assertEqual([n for n in self.uploader.assets if n.endswith(".jar")], [])

    def test_content_difference_blocks_stable(self):
        (self.lang / "mcwholidays" / "zh_tw.json").write_text('{"a":"改過"}', "utf-8")
        code, out = self.build("stable")
        self.assertEqual(code, 1, out)
        self.assertIn("內容不同 " + ZH, out)
        code, out = self.build("test")
        self.assertEqual(code, 0, out)
        self.assertNotIn("same", self.built("test")["mods"][0])

    def test_missing_language_file_blocks(self):
        (self.lang / "mcwholidays" / "zh_tw.json").unlink()
        self.assertEqual(self.build("test")[0], 1)


class ReferenceBaseTest(Base):
    """不在 Modrinth 的：玩家自己下載原版，更新器再組裝。"""

    def setUp(self):
        super().setUp()
        (self.lang / "iv" / "gvp").mkdir(parents=True)
        (self.lang / "iv" / "gvp" / "zh_tw.json").write_text("{}", "utf-8")
        (self.pub / "patch" / "gvp").mkdir(parents=True)
        (self.pub / "patch" / "gvp" / "general_pretuned_cars_zh_tw.json").write_text("{ }", "utf-8")
        self.original = make_jar(self.root, "Original.jar", "gvp", license_="All Rights Reserved")
        mine = self.client / "[x] Original.jar"
        shutil.copy(self.original, mine)
        with zipfile.ZipFile(mine, "a") as z:
            z.write(self.lang / "iv" / "gvp" / "zh_tw.json", "assets/gvp/language/zh_tw.json")
            z.write(self.pub / "patch" / "gvp" / "general_pretuned_cars_zh_tw.json",
                    "assets/general_pretuned_cars/language/zh_tw.json")
        shutil.copy(mine, self.server / mine.name)

    def test_with_reference(self):
        self.write_local(repo=REPO, originals={"gvp": str(self.original)})
        self.init()
        self.edit(lambda s: self.entry(s, "gvp").update(page="https://www.curseforge.com/x", 允許手動=True))
        code, out = self.run_cli("build", "--channel", "stable")
        self.assertEqual(code, 0, out)
        entry = self.built("stable")["mods"][0]
        self.assertEqual(entry["base"]["sha256"], jars.digests(self.original)[1])
        self.assertEqual(entry["base"]["file"], "Original.jar")
        self.assertIn("page", entry["base"])
        self.assertNotIn("page", entry)
        self.assertEqual(len(entry["add"]), 2)

    def test_without_reference_is_plain_manual(self):
        self.init()
        self.edit(lambda s: self.entry(s, "gvp").update(page="https://www.curseforge.com/x"))
        code, out = self.run_cli("build", "--channel", "test")
        self.assertEqual(code, 0, out)
        self.assertIn("參考檔", out)
        self.assertIn("page", self.built()["mods"][0])
        self.assertNotIn("base", self.built()["mods"][0])


class UnlistedTest(Base):
    def test_unlisted_mod_is_left_alone(self):
        self.both("core.jar", "core")
        self.both("map-1.jar", "xaerominimap", "1")
        (self.server / "map-1.jar").unlink()
        make_jar(self.server, "map-2.jar", "xaerominimap", "2")
        self.init()
        code, out = self.run_cli("build", "--channel", "stable")
        self.assertEqual(code, 0, out)
        self.assertEqual([m["id"] for m in self.built("stable")["mods"]], ["core"])
        self.assertNotIn("xaerominimap", [r["id"] for r in self.built("stable")["remove"]])


class SourceZipTest(Base):
    ID = "watermedia_youtube_plugin"

    def setUp(self):
        super().setUp()
        self.both("core.jar", "core")
        jar = make_jar(self.client, "yt.jar", self.ID, license_="GNU General Public License v3.0")
        with zipfile.ZipFile(jar, "a") as z:
            z.writestr("org/x/Main.class", b"c")
            z.writestr("org/x/Main$1.class", b"c")
            z.writestr("org/x/shaded/Lib.class", b"c")
        self.src = self.root / "plugin"
        (self.src / "src" / "org" / "x").mkdir(parents=True)
        (self.src / "src" / "org" / "x" / "Main.java").write_text("class Main {}", "utf-8")
        self.tracked = ["src/org/x/Main.java"]
        self.write_local(repo=REPO, plugin_source={self.ID: str(self.src)})
        self.init()

    def publish_stable(self):
        return self.run_cli("publish", "--channel", "stable", "--yes")

    def test_jar_and_source_uploaded(self):
        code, out = self.publish_stable()
        self.assertEqual(code, 0, out)
        names = sorted(self.uploader.assets)
        self.assertEqual(len(names), 2)
        source = next(n for n in names if n.endswith(f"-{self.ID}-source.zip"))
        with zipfile.ZipFile(io.BytesIO(self.uploader.assets[source])) as z:
            self.assertEqual(z.namelist(), self.tracked)
        self.assertIn(("check", release.asset_url(REPO, source)), self.uploader.calls)

    def test_same_source_same_fingerprint(self):
        jar = self.client / "yt.jar"
        lister = lambda folder: (self.tracked, [])
        first = assemble.source_zip(self.src, jar, self.root / "c", lister)[1]
        self.assertEqual(first, assemble.source_zip(self.src, jar, self.root / "c", lister)[1])

    def test_no_source_blocks(self):
        self.write_local(repo=REPO)
        code, out = self.publish_stable()
        self.assertEqual(code, 1, out)
        self.assertIn("原始碼", out)
        self.assertEqual(self.uploader.calls, [])

    def test_missing_class_source_blocks(self):
        self.tracked = []
        code, out = self.publish_stable()
        self.assertEqual(code, 1, out)
        self.assertIn("org/x/Main.java", out)

    def test_uncommitted_source_blocks_stable(self):
        self.modified = ["src/org/x/Main.java"]
        self.assertEqual(self.publish_stable()[0], 1)

    def test_gpl_without_source_flag_blocked(self):
        self.edit(lambda s: s["options"][0]["main"].update(附原始碼=False))
        code, out = self.run_cli("build", "--channel", "test")
        self.assertEqual(code, 1, out)
        self.assertIn("GPL", out)


class PagesTest(Base):
    def test_modrinth_error_still_checks_curseforge(self):
        mine = self.manual()
        page = "https://www.curseforge.com/minecraft/mc-mods/manualmod/files/1"
        self.net.cf["manualmod"] = [{"name": "m.jar", "filesize": mine.stat().st_size, "url": page}]
        self.init()
        with mock.patch.object(self.net, "search", side_effect=network.NetError("壞了")):
            self.run_cli("pages")
        self.assertEqual(self.entry(self.source(), "manualmod")["page"], page)

    def manual(self, file="[分類]m.jar", mod_id="manualmod", **kw):
        path = self.both(file, mod_id, on_modrinth=False, **kw)
        return path

    def test_modrinth_twin(self):
        mine = self.manual()
        twin = self.root / "twin.jar"
        with zipfile.ZipFile(mine) as a, zipfile.ZipFile(twin, "w", zipfile.ZIP_DEFLATED) as b:
            for name in a.namelist():
                b.writestr(name, a.read(name))
            b.writestr("META-INF/MANIFEST.MF", "Built-By: someone else\n")
        url = "https://cdn.modrinth.com/data/t/twin.jar"
        self.net.publish_file(url, twin, "manualmod", "1.0")
        self.init()
        code, out = self.run_cli("pages")
        self.assertEqual(code, 0, out)
        code, out = self.run_cli("build", "--channel", "stable")
        self.assertEqual(code, 0, out)
        entry = self.built("stable")["mods"][0]
        self.assertEqual((entry["url"], entry["sha256"]), (url, jars.digests(twin)[1]))
        self.assertEqual(entry["same"][0]["sha256"], jars.digests(mine)[1])
        self.init()  # 重跑 init 不能把找到的結果蓋掉
        self.assertEqual(self.entry(self.source(), "manualmod")["官方檔"]["url"], url)

    def test_different_content_is_not_a_twin(self):
        mine = self.manual()
        other = make_jar(self.root, "other.jar", "manualmod", extra="不一樣")
        self.net.publish_file("https://cdn.modrinth.com/data/t/other.jar", other, "manualmod", "1.0")
        self.init()
        self.run_cli("pages")
        self.assertNotIn("官方檔", self.entry(self.source(), "manualmod"))

    def test_curseforge_replaces_project_page(self):
        mine = self.manual(url="https://www.curseforge.com/minecraft/mc-mods/some-pack")
        page = "https://www.curseforge.com/minecraft/mc-mods/some-pack/files/7"
        self.net.cf["some-pack"] = [
            {"name": "m.jar", "filesize": 1, "url": "https://www.curseforge.com/wrong"},
            {"name": "m.jar", "filesize": mine.stat().st_size, "url": page}]
        self.init()
        self.assertTrue(self.entry(self.source(), "manualmod")["頁面待確認"])
        code, out = self.run_cli("pages")
        entry = self.entry(self.source(), "manualmod")
        self.assertEqual(entry["page"], page)
        self.assertNotIn("頁面待確認", entry)
        self.assertEqual(self.run_cli("build", "--channel", "stable")[0], 0)
        # 換版後舊的下載頁作廢
        for folder in (self.client, self.server):
            (folder / "[分類]m.jar").unlink()
        self.manual("m2.jar", extra="新版")
        self.init()
        self.assertNotIn("page", self.entry(self.source(), "manualmod"))

    def test_not_found_is_listed(self):
        self.manual()
        self.init()
        code, out = self.run_cli("pages")
        self.assertIn("找不到 1 個", out)

    def test_plain_name(self):
        self.assertEqual(pages.plain_name("[甲][乙] a [1].jar"), "a [1].jar")
