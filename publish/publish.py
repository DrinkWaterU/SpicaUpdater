"""斯碧卡更新器的發布工具。

  python publish.py init [客戶端 mods 位置]   讀模組資料夾，產生或更新 source.yml
  python publish.py pages                     幫手動下載的模組找官方檔或下載頁
  python publish.py diff                      列出換了什麼並檢查，不上傳
  python publish.py build --channel test|stable
  python publish.py publish --channel test|stable --yes
  python publish.py rollback --channel test|stable --yes
  python publish.py zip [--channel stable] [--all]
"""
import argparse
import datetime
import sys
from pathlib import Path

import yaml

import assemble
import jar_patch
import jars
import manifest
import net as network
import pages
import release
import sources

NO_REPO = "OWNER/REPO"


class Tool:
    def __init__(self, root, uploader, net, git_files):
        self.root, self.uploader, self.net, self.git_files = Path(root), uploader, net, git_files
        self.history = release.History(self.root / "history")
        self.source_path = self.root / "source.yml"
        local = self.root / "local.yml"
        try:
            self.local = (yaml.safe_load(local.read_text("utf-8")) or {}) if local.exists() else {}
        except yaml.YAMLError as error:
            raise sources.SourceError(f"local.yml 格式打錯了（路徑不要用雙引號）：{error}")
        self._scans = {}
        self.cache = self.root / "out" / "cache"
        self.assembler = assemble.Assembler(self.cache, self.root, self.local.get("lang_dir"),
                                            self.local.get("originals"), net)

    def scan(self, key, override=None):
        """沒設定回 None；設定了卻找不到要直接停，不能當成沒有模組。"""
        folder = override or self.local.get(key)
        if not folder:
            return None
        if not Path(folder).is_dir():
            raise sources.SourceError(f"{key} 寫的資料夾不存在。")
        if folder not in self._scans:
            self._scans[folder] = jars.scan(folder)
            if not self._scans[folder]:
                raise sources.SourceError(f"{key} 的資料夾裡沒有讀得到的模組。")
        return self._scans[folder]

    def source_zip(self, mod_id, jar):
        folder = (self.local.get("plugin_source") or {}).get(mod_id)
        if not folder or not Path(folder).is_dir():
            return None
        return assemble.source_zip(folder, jar, self.cache, self.git_files)

    def local_files(self, shas):
        """{指紋: 本機檔}。大小不對的不用算指紋。"""
        # 組裝好的檔以指紋命名放在 cache
        found = {sha: self.cache / f"{sha}.jar" for sha in shas if (self.cache / f"{sha}.jar").exists()}
        for key in ("client_mods", "server_mods"):
            for copies in (self.scan(key) or {}).values():
                for jar in copies:
                    if jar["path"].stat().st_size in shas.values():
                        sha = jars.digests(jar["path"])[1]
                        if sha in shas:
                            found.setdefault(sha, jar["path"])
        return found

    def updater(self, source):
        exe = self.local.get("updater_exe")
        if not source.get("updater") or not exe or not Path(exe).is_file():
            return None
        _, sha, size = jars.digests(exe)
        return source["updater"].get("version"), sha, size

    def build(self, channel, prev=None):
        source = sources.load(self.source_path)
        repo = self.local.get("repo") or NO_REPO
        version = manifest.next_version(self.history.versions(), datetime.date.today().isoformat())
        result = manifest.build(
            source, channel, version, lambda name: release.asset_url(repo, name),
            self.scan("client_mods"), self.scan("server_mods"),
            prev=prev or self.history.latest(channel), base=self.history.latest("stable"),
            updater=self.updater(source), assembler=self.assembler, source_zip=self.source_zip)
        return source, result

    # ---- 指令 ----

    def init(self, folder):
        client = self.scan("client_mods", folder)
        if client is None:
            raise sources.SourceError("請給客戶端的 mods 位置，或寫在 local.yml 的 client_mods。")
        server = self.scan("server_mods")
        if server is None:
            raise sources.SourceError("local.yml 要寫 server_mods，才知道哪些是必裝。")
        old = sources.load(self.source_path) if self.source_path.exists() else None
        source, messages = sources.init(old, client, server, self.net, self.local.get("originals"))
        sources.save(self.source_path, source)
        for line in messages:
            print(line)
        auto = [e for e in source["mods"] if e.get("url")]
        print(f"寫好 source.yml：必裝 {len(source['mods'])} 個（Modrinth 自動下載 {len(auto)} 個，"
              f"{sum(e['size'] for e in auto) / 1048576:.0f} MB），選裝 {len(source['options'])} 項。")
        return 0

    def pages(self):
        source = sources.load(self.source_path)
        client = self.scan("client_mods")
        if client is None:
            raise sources.SourceError("local.yml 要寫 client_mods。")
        twins, found, missing = pages.find(source, client, self.net, self.cache,
                                           lambda: sources.save(self.source_path, source))
        sources.save(self.source_path, source)
        print(f"Modrinth 找到相同的檔 {len(twins)} 個、CurseForge 找到下載頁 {len(found)} 個、"
              f"找不到 {len(missing)} 個。")
        for line in missing:
            print("  ・" + line)
        return 0

    def diff(self):
        _, stable = self.build("stable")
        print("== 和上次正式清單比 ==")
        for line in manifest.changes(self.history.latest("stable"), stable.manifest):
            print("  " + line)
        self.summary(stable)
        self.report(stable, "正式清單")
        return 0

    def summary(self, result):
        mods = result.manifest["mods"]
        groups = {"自動下載": [e for e in mods if "url" in e],
                  "官方原版組裝": [e for e in mods if "url" in e.get("base", {})],
                  "手動": [e for e in mods if manifest.is_manual(e)]}
        print(f"== 統計 ==\n  必裝寫進清單 {len(mods)} 個：" + "、".join(
            f"{label} {len(items)} 個（{sum(map(manifest.fetch_size, items)) / 1048576:.1f} MB）"
            for label, items in groups.items()))
        hosted = [name for name in result.uploads if name.endswith(".jar") and len(name) == 68]
        print(f"  選裝 {len(result.manifest['options'])} 項、要移走 {len(result.manifest['remove'])} 個、"
              f"要上傳 {len(result.uploads)} 個檔（其中整個 jar {len(hosted)} 個）。")
        if result.no_page:
            print(f"  缺下載頁 {len(result.no_page)} 個（必裝 {len(result.no_page_required)} 個）。")

    def report(self, result, name):
        if result.warnings:
            print(f"== 提醒（{len(result.warnings)}）==")
            for line in result.warnings:
                print("  ・" + line)
        if result.errors:
            print(f"== {name}會擋下（{len(result.errors)}）==")
            for line in result.errors:
                print("  ✗ " + line)

    def build_command(self, channel):
        _, result = self.build(channel)
        self.summary(result)
        self.report(result, "這份清單")
        if result.errors:
            print("沒有產生清單，先處理上面擋下的項目。")
            return 1
        out = self.root / "out"
        out.mkdir(exist_ok=True)
        (out / f"{channel}.json").write_text(release.dump(result.manifest), "utf-8", newline="\n")
        print(f"寫好 out/{channel}.json（版本 {result.manifest['version']}，還沒上傳）。")
        return 0

    def publisher(self, yes):
        """沒加 --yes 或沒設倉庫時，完全不連 GitHub。"""
        if not yes:
            raise release.PublishError("上面是預覽。確定要上傳公開倉庫，指令後面加 --yes。")
        repo = self.local.get("repo")
        if not repo or repo == NO_REPO or repo.count("/") != 1:
            raise release.PublishError("local.yml 的 repo 還沒填（帳號/倉庫名），不能發布。")
        return self.uploader(repo)

    def publish(self, channel, yes):
        if not yes:
            _, result = self.build(channel)
            for line in manifest.changes(self.history.latest(channel), result.manifest):
                print("  " + line)
            self.report(result, "這份清單")
        hub = self.publisher(yes)
        old_text, previous = release.remote_previous(hub, channel, self.history)
        source, result = self.build(channel, previous)
        for line in manifest.changes(previous, result.manifest):
            print("  " + line)
        self.report(result, "這份清單")
        if result.errors:
            return 1
        shas = {e["sha256"]: e["size"] for e in sources.entries(source)}
        files = {**self.local_files(shas), **result.files}
        if updater := self.updater(source):
            files[updater[1]] = Path(self.local["updater_exe"])
        release.send(result.manifest, channel, old_text, hub, self.history, files, result.uploads,
                     repo=self.local["repo"])
        print(f"發布好了：{channel} 清單 {result.manifest['version']}。記得把 history 提交到 git。")
        return 0

    def rollback(self, channel, yes):
        today = datetime.date.today().isoformat()
        data, bad, added = release.rollback_manifest(channel, self.history, today)
        print(f"退回 {channel} 清單的 {bad}，新版本 {data['version']}。")
        print("  要玩家移走：" + ("、".join(added) or "沒有"))
        problems = manifest.validate(data)
        if problems:
            raise release.PublishError("退回的清單不合規則：" + " ".join(problems))
        hub = self.publisher(yes)
        old_text, _ = release.remote_previous(hub, channel, self.history)
        release.send(data, channel, old_text, hub, self.history, {}, {}, rollback=True)
        print("退回好了。source.yml 還是壞掉那版的內容，下次發布前記得改回來。")
        return 0

    def zip(self, channel, everything):
        found = self.history.all(channel)
        if not found:
            raise release.PublishError(f"{channel} 還沒發布過，沒有清單可以打包。")
        data = found[-1][0]
        old = found[-2][0] if len(found) > 1 and not everything else None
        source = sources.load(self.source_path)
        shas = {s["sha256"]: s["size"] for e in manifest.all_entries(data) for s in (e, *e.get("same", []))}
        names = {r["id"]: r.get("name", r["id"]) for r in source["remove"] if r.get("id")}
        target = release.make_zip(data, old, self.local_files(shas), names, self.root / "out")
        print(f"寫好 out/{target.name}（{target.stat().st_size / 1048576:.1f} MB）。")
        return 0


def main(argv, root=None, uploader=release.GitHub, net=None, git_files=assemble.git_files):
    parser = argparse.ArgumentParser(prog="publish.py", description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("init").add_argument("mods", nargs="?")
    commands.add_parser("pages")
    commands.add_parser("diff")
    for name in ("build", "publish", "rollback"):
        sub = commands.add_parser(name)
        sub.add_argument("--channel", choices=("test", "stable"), required=True)
        if name != "build":
            sub.add_argument("--yes", action="store_true")
    sub = commands.add_parser("zip")
    sub.add_argument("--channel", choices=("test", "stable"), default="stable")
    sub.add_argument("--all", action="store_true")
    args = parser.parse_args(argv)
    try:
        tool = Tool(root or Path(__file__).resolve().parent, uploader, net or network.Net(), git_files)
        match args.command:
            case "init":
                return tool.init(args.mods)
            case "pages":
                return tool.pages()
            case "diff":
                return tool.diff()
            case "build":
                return tool.build_command(args.channel)
            case "publish":
                return tool.publish(args.channel, args.yes)
            case "rollback":
                return tool.rollback(args.channel, args.yes)
            case "zip":
                return tool.zip(args.channel, args.all)
    except (sources.SourceError, release.PublishError, network.NetError, jar_patch.PatchError) as error:
        print(f"停下來了：{error}")
    except KeyError as error:
        print(f"停下來了：source.yml 有一筆少了 {error} 欄位。")
    return 1


if __name__ == "__main__":
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8")
    sys.exit(main(sys.argv[1:]))
