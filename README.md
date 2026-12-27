# 斯碧卡更新器

開 Minecraft 之前自動把斯碧卡的模組和 SPICA 材質包更新好。給 Windows 上的 Prism Launcher、CurseForge 和 XMCL 用，其他啟動器也能更新。

## 玩家

1. 下載 [SpicaUpdater.exe](https://github.com/DrinkWaterU/SpicaUpdater/releases/download/files/SpicaUpdater.exe)，點兩下。Windows 如果說「已保護您的電腦」，按「其他資訊」再按「仍要執行」。
2. 按「安裝」。
3. 用 Prism 的人：以後照平常開遊戲。用其他啟動器的人：以後要玩，先點桌面的「斯碧卡」。找不到遊戲時，照畫面說的把遊戲打開，它會自己找到。

- 你自己裝的模組和存檔都不會動。換掉的舊模組放在遊戲資料夾的 `.spica-updater\backup`。
- 更新不成功時遊戲照樣能開，只是可能進不了伺服器。
- 不想用了：點桌面的「斯碧卡更新」（Prism 以外是打開更新器後按「進階」），最下面有「完全移除」。

## 它會寫哪些地方

- 遊戲裡：`mods`、`resourcepacks`、`.spica-updater`，還有 `options.txt` 的材質包那一行。
- 遊戲外：`%LOCALAPPDATA%\SpicaUpdater`、桌面捷徑、Prism 那個實例的「開始前指令」。
- 模組只從 Modrinth 和 GitHub 用 https 下載，指紋對了才放進去。兩邊都沒有的模組會請你到官方網頁下載，不轉發別人的檔案。

## 維護

需要 .NET SDK（只用它的編譯器）、Git Bash、Python 3.11 以上和 PyYAML。

```
sh build.sh          # 產生 out/SpicaUpdater.exe
sh test.sh           # 全部測試；sh test.sh PlanTests 只跑一組
cd publish
python -m unittest discover -p "test_*.py"
```

發布一次更新（先把 `publish/local.example.yml` 複製成 `local.yml` 填好）：

```
python publish.py init                         # 讀客戶端的 mods，更新 source.yml
python publish.py diff                         # 看換了什麼
python publish.py publish --channel test --yes     # 先發測試清單，自己試
python publish.py publish --channel stable --yes   # 發給玩家
python publish.py rollback --channel stable --yes  # 發錯了，退回上一版
```

- 測試清單：在自己電腦的 `%LOCALAPPDATA%\SpicaUpdater\settings.json` 把 `channel` 改成 `test`。
- 第一次安裝用的下載點是 Releases 裡的 `SpicaUpdater.exe`，發新版時也要換：`gh release upload files out/SpicaUpdater.exe --clobber`。
- 發新版更新器：`src/Config.cs` 的 `Version` 加 1、重新建置，`source.yml` 寫 `updater: {version: 新的數字}`，`local.yml` 的 `updater_exe` 填 exe 位置，再發清單。
- 改 `src/JarPatch.cs` 或 `publish/jar_patch.py` 要兩邊一起改：同樣的原版和小檔一定要組出一模一樣的 jar，`test/patch/` 會檢查。

## 倉庫裡別人的東西

[Releases](https://github.com/DrinkWaterU/SpicaUpdater/releases/tag/files) 只放授權准許轉發的模組。其他模組由玩家的電腦直接向 Modrinth 或官方網頁拿。

| 模組 | 作者 | 授權 | 我們改了什麼 |
|---|---|---|---|
| CustomNPC Items 1.3.1 | Kriperinq、UrgedCrane，感謝 infdev | [CC BY-NC 3.0](https://creativecommons.org/licenses/by-nc/3.0/)，不能拿來賣 | 沒有改 |
| Create: Escalated 1.2.1 | rbasamoyai | [MIT](licenses/MIT.txt) | 加繁體中文語言檔 |
| Text Animator 2.5.4 | Snownee，感謝 Flechazo098、SettingDust | [Apache 2.0](licenses/Apache-2.0.txt) | 加繁體中文語言檔 |
| Immersive Vehicles Render Fix | Smart Stream Labs | [MIT](licenses/MIT.txt) | 沒有改 |
| WaterMedia YouTube Plugin 2.1.3-spica9 | SrRapero720，內含 NewPipe Team 的 NewPipeExtractor | [GPL 3.0](licenses/GPL-3.0.txt) | 斯碧卡修改版，原始碼是 Releases 裡的 `-source.zip` |

作者不希望檔案放在這裡的話，請開 Issue，我們會拿掉。
