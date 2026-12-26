# 斯碧卡更新器

開 Minecraft 之前自動把斯碧卡的模組和 SPICA 材質包更新好。給 Windows 上的 Prism Launcher 和 CurseForge 用。

## 玩家

1. 下載 `SpicaUpdater.exe`，點兩下。Windows 如果說「已保護您的電腦」，按「其他資訊」再按「仍要執行」。
2. 按「安裝」。
3. 用 Prism 的人：以後照平常開遊戲。用 CurseForge 的人：以後要玩，先點桌面的「斯碧卡」。

- 你自己裝的模組和存檔都不會動。換掉的舊模組放在遊戲資料夾的 `.spica-updater\backup`。
- 更新不成功時遊戲照樣能開，只是可能進不了伺服器。
- 不想用了：點桌面的「斯碧卡更新」（CurseForge 是打開更新器後按「進階」），最下面有「完全移除」。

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
- 發新版更新器：`src/Config.cs` 的 `Version` 加 1、重新建置，`source.yml` 寫 `updater: {version: 新的數字}`，`local.yml` 的 `updater_exe` 填 exe 位置，再發清單。
- 改 `src/JarPatch.cs` 或 `publish/jar_patch.py` 要兩邊一起改：同樣的原版和小檔一定要組出一模一樣的 jar，`test/patch/` 會檢查。
