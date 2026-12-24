# installer — Filee Rust 的安裝／解除安裝程式

這是上游 Filee 自己的安裝程式 `src/Filee.Setup`（Avalonia，MIT，Copyright (c) Filee contributors，授權全文見
[LICENSE-Filee.txt](LICENSE-Filee.txt)）的 **fork**，取代原本的 Inno Setup 腳本。Fork 而不是補丁：改它不會讓 `patches/hosted.patch` 變大。

外觀仍是上游的：640×420 卡片、DonutLogo、ShimmerBar、CheckBurst、SoftBackdrop、選項面板；`Styles/Soft.axaml`、`SoftPalette`、`AppLanguages`、
圖示和 17 語言翻譯都用相對路徑連到 `../upstream/src/Filee.App`（所以要先有 `upstream/`：`python 工具/update.py --init`）。
我們自己的字串在 `i18n/en.json`、`i18n/zh-TW.json`，同名的 key 蓋過上游（其他語言沒有我們的檔時，我們有的 key 用英文，其餘用上游的翻譯）。

## 跟上游的差異

| 項目 | 上游 Filee.Setup | 這個 fork |
|---|---|---|
| 產品 | `Filee.exe`、`Filee` | `filee-rust.exe`、`Filee Rust`；`app\Filee.exe`（hosted）只用來下載引擎 |
| 身分 | Filee 的 AppId `{C8686E06-…}_is1` | Inno 版 Filee Rust 的 AppId `{6B0F3C5E-2D1A-4E57-9E2B-F11EE0717E01}_is1`；原版 Filee 的 key 只讀（找它的資料夾、請它 `--quit`） |
| 預設範圍 | 所有使用者（Program Files） | 目前使用者（`%LOCALAPPDATA%\Programs\Filee Rust`）；選項面板或 `/ALLUSERS` 才裝所有使用者 |
| 選項 | 右鍵選單（含 Win11 頂層）、開機啟動、PATH 的 cli、桌面捷徑 | 開機啟動（`HKCU Run\FileeRust`）、7-Zip、每週引擎更新、六個引擎下載；右鍵選單／PATH／桌面捷徑拿掉 |
| 完成頁 | 「啟動 Filee」 | 只有「完成」；互動安裝結束一律啟動 `filee-rust.exe --settings`（未提權） |
| 靜默 | `/VERYSILENT` 也啟動 Filee | 靜默什麼都不啟動；`/SELFUPDATE=1` 例外：最後一定 `filee-rust.exe --background` |
| 更新說明投影片 | 有 | 拿掉（那是上游的更新說明） |
| `/PORTABLE` | 有 | 拿掉 |
| 解除安裝 | `Filee.exe --uninstall-cleanup`、可選刪設定 | `filee-rust.exe --quit`；刪程式檔、7-Zip、`engine-update.disabled`、Run 值、`HKCU\Software\Classes\*\shell\FileeLite`、捷徑、解除安裝項目；資料一律保留 |
| 解除安裝做不完時 | 保留解除安裝項目 | 同上游：資料夾裡有程式結束不掉就在刪任何東西前停下；有檔案刪不掉也改不了名就保留解除安裝項目、`uninstall.json`、`uninstall.exe`，可以再解除一次 |
| 提權時請別的程式結束 | 清理指令以登入使用者身分跑 | `--quit`（原版 Filee、舊的 Filee Rust）一律以登入使用者身分跑，做不到就不跑 |
| 提權解除安裝認哪個資料夾 | `/DIR` 或自己所在的資料夾，有 `uninstall.json` 就算 | 有管理員權限時，還要登錄檔的 `InstallLocation` 就是它：所有使用者的項目（`HKLM`）；目前使用者的項目只在 UAC 關閉這類「本來就有權限」的情況才算，提權提示之後只認 `HKLM` |
| 安裝資料夾使用者可寫（自訂 `D:\…`）時的解除安裝 | 提權參數不帶資料夾 | 帶 `/DIR=`，提權的那份從 `ElevatedCopy` 的副本執行也認得自己是第一階段 |
| 提權的 Setup 無法以登入使用者身分啟動程式 | 改用管理員權限啟動 | 只記錄、不啟動；唯一例外是自更新而且沒有未提權的 Setup 在等（外殼原本就以管理員身分執行），外殼仍要開回來 |
| 經由 junction 到達的資料夾 | 一律不刪 | 有管理員權限時不刪；沒有時照實際位置刪（目前使用者的安裝，設定檔或 Programs 搬到別的磁碟也照常清乾淨） |
| 打包器 | `build/tools/make-setup.cs`（讀 `EngineDownloads`） | `tools/make-setup.cs`（引擎固定六個，不需 `Filee.Engines`） |

## 從上游搬來的檔（升版時一起對）

跟著 v2.8.0：`Platform/ElevatedCopy.cs`（Setup 在使用者可改的資料夾時，先複製到只有管理員能寫的 `%SystemRoot%\Temp` 子資料夾再要求管理員權限）、
解除安裝的順序（`Program.cs`：先提權、提權後才做副本，副本等所有第一階段結束）、`Platform/NativeLibraries.cs`（Skia／HarfBuzz 內嵌在程式裡，啟動時寫到這次專用的資料夾再用完整路徑載入；
提權時放 `%SystemRoot%\Temp`、只有系統管理員可改；軟體繪圖，不帶 ANGLE）、`Installation/LinkSafeDelete.cs`、
`Installation/FileSwap.cs`、`Controls/DonutLogo.cs`、`Platform/NativeMethods.cs`（只取用得到的部分），
`SystemUiFontCollection.cs` 用相對路徑連上游的。csproj 的 `EmbedSetupNatives`、`CheckSetupIsOneFile` 兩個 target 也是上游的。

## 命令列

見 [SetupOptions.cs](SetupOptions.cs) 開頭。Inno 的開關照收（`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR= /TASKS= /MERGETASKS= /LOG= /NOICONS /CURRENTUSER /ALLUSERS …`），
工作名稱：`startup`、`sevenzip`、`engineupdate`、`engines`、`engines\libreoffice|tesseract|pandoc|ghostscript|ffmpeg|calibre`。
已安裝的 Filee Rust 自更新時跑的是 `Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /SELFUPDATE=1 /LOG=<檔>`（舊外殼，改不了）。

## 建置與測試

```powershell
python 工具\build_release.py                # 整個產品，步驟 8 發佈這個專案並打包
python 工具\build_release.py --setup-only   # 只做步驟 8（沿用 build\stage）
dotnet test installer\tests                 # 參數解析、選項、安裝／解除安裝的檔案與登錄結果（記憶體登錄檔，不啟動 Filee；
                                            # junction 測試會叫 cmd 的 mklink /J，視窗樣式測試不開視窗）
                                            # ElevatedCopy 測試會在 %TEMP% 建權限受限的資料夾再清掉；用管理員身分跑時那幾個直接略過
                                            # 上游換引擎版本、下載大小變了時 EngineSizeTests 會失敗：改 i18n 的大小
```
