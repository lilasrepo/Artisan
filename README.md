# Artisan（繁中服移植版）

功能齊全的製作插件，可以自動計算並執行製作手法，也能依清單大量製作。

這是 [PunishXIV/Artisan](https://github.com/PunishXIV/Artisan) 的非官方移植版，供繁體中文版 FFXIV 使用。所有插件的安裝方式和說明請看[插件總覽](https://github.com/lilasrepo/DalamudPlugins#readme)。

## 功能

- 自動執行製作手法，或只提示下一步
- 製作清單：連同半成品一起排好順序
- 重複製作同一個配方
- 可匯入並指定製作巨集

## 安裝

1. 在遊戲內輸入 `/xlsettings`，切到「實驗性功能」分頁。
2. 在「自訂插件存放庫」貼上下面的網址，按 **+**，再儲存。

   ```
   https://raw.githubusercontent.com/lilasrepo/DalamudPlugins/main/pluginmaster.json
   ```

3. 輸入 `/xlplugins`，搜尋 **Artisan** 並安裝。

## 使用方式

輸入 `/artisan` 開啟視窗，或打開製作筆記後使用旁邊出現的選項。

| 指令 | 說明 |
|---|---|
| `/artisan` | 開啟主視窗 |
| `/artisan lists` | 開啟製作清單 |
| `/artisan lists <ID> start` | 開始執行指定的清單 |
| `/artisan macros` | 開啟巨集 |
| `/artisan repeat` | 開啟重複製作 |
| `/artisan repeat stop` | 停止重複製作 |
| `/artisan automode` | 切換自動執行模式 |
| `/artisan settings` | 開啟設定 |

## 繁中版差異

- 國際版嵌在遊戲原生視窗裡的部分按鈕與高亮效果無法使用，請改從 Artisan 自己的視窗操作。

## 問題回報

請到 [DalamudPlugins 的 Issues](https://github.com/lilasrepo/DalamudPlugins/issues) 回報，**不要回報給原作者**。

## 原作者與授權

- 原作者：Taurenkey
- 原始 repo：[PunishXIV/Artisan](https://github.com/PunishXIV/Artisan)
- 授權依原始 repo 為準，著作權屬於原作者。
- 使用第三方插件可能違反遊戲規範，請自行評估並承擔風險。

---

**English**: Unofficial port of [PunishXIV/Artisan](https://github.com/PunishXIV/Artisan) for the Traditional Chinese FFXIV client. All original work belongs to its authors. Please report problems with this port [here](https://github.com/lilasrepo/DalamudPlugins/issues), not to the original authors.
