# 看圖王（ViewKing）

<p align="center">
  <strong><a href="#繁體中文">繁體中文</a></strong>：
  <a href="#功能預覽">預覽</a> ·
  <a href="#專案特點">特點</a> ·
  <a href="#下載方式">下載</a> ·
  <a href="#安裝方式">安裝</a> ·
  <a href="#使用方式">使用</a> ·
  <a href="#常用快捷鍵">快捷鍵</a> ·
  <a href="#常見問題faq">FAQ</a>
  <br />
  <strong><a href="#english">English</a></strong>:
  <a href="#key-features">Features</a> ·
  <a href="#download">Download</a> ·
  <a href="#installation">Installation</a> ·
  <a href="#usage">Usage</a> ·
  <a href="#keyboard-shortcuts">Shortcuts</a> ·
  <a href="#faq">FAQ</a>
</p>

<a id="繁體中文"></a>

一款只有 **`278 KB`**、**免安裝任何 Runtime（利用 Windows 10/11 內建 `.NET Framework 4.8`）**、下載單檔雙擊即用的極速大資料夾看圖與管理工具。

> **Download**: 前往 [Releases](https://github.com/XBenQ/ViewKing/releases/latest) 下載 **`ViewKing.exe`**（看圖王單檔執行檔），直接雙擊即可開始使用，無須安裝 `.NET 8` 或 `ASP.NET Core`。

---

## 功能預覽

<p align="center">
  <img src="docs/images/card_01.png" alt="看圖王 ViewKing v3.5 主視覺與 278 KB 零環境亮點" width="32%" />
  <img src="docs/images/card_02.png" alt="看圖王 ViewKing v3.5 13.7x 極速預掃與分頁瀏覽" width="32%" />
  <img src="docs/images/card_03.png" alt="看圖王 ViewKing v3.5 檔案總管操作與圖片編輯壓縮" width="32%" />
</p>

---

## 專案特點

- **極致輕量零相依（`278 KB` 單檔 `.exe`）**：零外部 NuGet 套件，內嵌 `GZip` 壓縮前端 UI 與多尺寸簡約圖標，採用系統內建 `HttpListener` 與 Edge/Chrome App Mode 無網址列視窗。
- **極速預掃引擎（實測加速 13.7 倍）**：
  - 單次開檔＋64 KB 純位元組 EXIF 方向掃描，省去雙重解碼開銷。
  - 預建 `00..ff` 縮圖目錄直寫＋記憶體 `SHA1` 雜湊索引表，二次開啟與 `/cache-summary` 僅需毫秒級。
  - **由前往後依序派工**：尚未全部預跑完也能順暢點分頁先看前面已經跑好的圖片；前景操作時背景自動禮讓。
  - 實測 24 核 CPU 純縮圖速度達 **`449.7 img/s`**（舊版 `32.8 img/s`），100 張實圖冷掃＋建索引＋全縮圖僅 `401 ms`。
- **瀏覽器式分頁標籤列（`#libTabsBar`）**：
  - 新增資料夾立刻出現即時進度分頁標籤（顯示至小數點後 1 位 `%`，與右下角背景進度對齊）。
  - 每張分頁右側附獨立 `✕` 刪除鈕（按住 `Shift` 可免確認直刪），採樂觀更新即時消失不卡頓。
  - `libDataCache` 記憶體快取連同資料夾樹結構，已預建分頁切換零延遲。
- **完整看圖與多維度分類**：
  - **7 種分類模式**：依資料夾、依年月、依年份、依格式、依類型（圖片／影片）、依檔案大小區間、平面混合。
  - **縮圖網格／詳細資料列表**一鍵切換，支援欄位點擊排序與左欄可拉伸／貼左完全收合（`Ctrl+B`）。
  - **大圖燈箱**：支援滑鼠滾輪平滑縮放（`10%`～`800%`）、`50%`／`100%`／`200%` 快捷鈕、數字輸入、拖曳平移、雙擊還原與影片播放。
  - **高速關鍵字搜尋**（`Ctrl+F` / `/`）：支援空白多詞 `AND`、`-排除`、Windows `\` 路徑相容與黃底關鍵字高亮。
- **內建檔案總管功能**：
  - 支援 `Shift` 範圍連選、`Ctrl` 多選勾選、右鍵選單與浮動選取操作列。
  - **複製／剪下／貼上**（同步寫入 Windows 系統剪貼簿，可直接與檔案總管互通貼上）、重新命名（`F2`）、檔案總管定位強制置頂前景。
  - **刪除一律移至 Windows 資源回收筒**，安全可還原。
- **內建圖片編輯與指定大小智慧保質壓縮**：
  - 支援自由／比例裁切（`1:1`、`4:3`、`16:9`、`3:2`）、左右旋轉 `90°`、水平翻轉。
  - 另存 `WebP`、`JPEG`、`PNG`、`BMP`，並列「原本大小」與「預估輸出大小」，支援輸入目標 `KB`/`MB`（預設智慧保質：高畫質二分逼近＋必要時微縮長寬避免馬賽克；亦可保持原解析度）。
- **個人化設定與完整雙語（`繁體中文` / `English`）**：
  - 深色／淺色／跟隨系統模式、6 組預設強調色＋自訂色票。
  - 三種確認視窗（移除索引、刪除檔案、覆蓋原檔）均附「以後不再詢問」勾選框，並可於設定內隨時重新開關。

---

## 下載方式

- **一般使用者（免安裝單檔版）**：前往 [GitHub Releases](https://github.com/XBenQ/ViewKing/releases/latest) 下載 **`ViewKing.exe`**（`278 KB`，即看圖王單檔主程式）。
- **開發者（取得原始碼）**：
  ```bash
  git clone https://github.com/XBenQ/ViewKing.git
  cd ViewKing
  ```

---

## 安裝方式

- **環境需求**：Windows 10 / 11（內建 `.NET Framework 4.8`），建議搭配 Microsoft Edge 或 Google Chrome 作為獨立視窗前端。
- **免安裝版**：無須任何安裝程式或額外 SDK／Runtime（免裝 `.NET 8` / `ASP.NET Core`），將 `ViewKing.exe` 放在任意固定資料夾（或隨身碟）直接雙擊即可啟動。首次執行會於同層目錄自動建立 `data/` 資料夾保存索引與縮圖快取。
- **開發者自行編譯**：無須安裝 Visual Studio 或任何 NuGet 套件，在 Windows 10/11 直接雙擊或執行 `build.bat` 即可透過系統內建編譯器編譯出單檔 `ViewKing.exe`：
  ```bat
  build.bat
  ```

---

## 使用方式

1. **啟動與新增資料夾**：雙擊 `ViewKing.exe` 開啟獨立視窗，點選 **「＋ 選擇資料夾」** 或 **「輸入路徑」**（例如 `D:\Photos`）。
2. **多工瀏覽與分頁切換**：新增後頂部 `#libTabsBar` 會立即出現分頁標籤並於右下角顯示預建進度 `%`；尚未完全跑完時即可直接點進觀看前段已完成的圖片，也可同時再新增其他資料夾。
3. **分類與搜尋**：透過上方分類下拉選單切換 **7 種分類模式**，或按 `Ctrl+F` / `/` 進行多詞與 `-排除` 關鍵字搜尋；右側可切換縮圖網格與詳細資料列表。
4. **圖片管理與編輯**：使用 `Shift` 連選、`Ctrl` 多選並透過右鍵或快捷鍵執行複製／剪下／貼上（與系統剪貼簿互通）、`F2` 改名或 `Delete` 移至資源回收筒；點開燈箱後可滾輪縮放、輸入 `%` 數字，或開啟編輯器裁切與壓縮至指定檔案大小。
5. **系統匣與結束程式**：關閉視窗後預設留駐右下角系統匣以便單一實例秒開；若需完整結束（如覆蓋更新 `.exe` 前），請於系統匣圖示按右鍵選擇「結束程式」。

### 常用快捷鍵

| 快捷鍵 | 功能 |
| :--- | :--- |
| `Ctrl+F` / `/` | 聚焦搜尋框 |
| `Ctrl+B` | 收合／展開左側資料夾欄 |
| `Shift` + 點擊 | 範圍連選圖片／檔案 |
| `Ctrl` + 點擊 | 多選切換單項 |
| `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | 複製／剪下／貼上（互通系統剪貼簿） |
| `F2` | 重新命名選取檔案 |
| `Delete` | 移至 Windows 資源回收筒 |
| `←` / `→` / 滾輪 | 燈箱切換上／下一張、平滑縮放 |

### 常見問題（FAQ）
- **為什麼 Release 檔名是 `ViewKing.exe` 而不是 `看圖王.exe`？** GitHub Releases 會自動將非 ASCII（中文）檔名重命名為 `default.exe`，故統一採用英文 `ViewKing.exe`。
- **索引與縮圖會佔用雲端空間或上傳嗎？** 不會，所有資料皆僅存放於程式同層的本機 `data/` 資料夾，完全離線運作。

## 隱私與授權

- 所有索引與縮圖快取皆只存於程式同層的 `data/` 本機資料夾內，完全離線運作、不上傳任何資料。
- 採用 [MIT License](LICENSE) 開源釋出。

---

<a id="english"></a>

# ViewKing (看圖王) — English

A blazing-fast Windows image & video browser/manager packaged as a single **`278 KB`** executable. It runs on the built-in **`.NET Framework 4.8`** in Windows 10/11 with **zero installation and zero external dependencies** — just download and double-click.

> **Download**: Get **`ViewKing.exe`** from [Releases](https://github.com/XBenQ/ViewKing/releases/latest). No `.NET 8` or `ASP.NET Core` installation required.

---

## Key Features

- **Ultra-lightweight Single File (`278 KB`)**: Zero NuGet dependencies. Embeds a `GZip`-compressed web UI and multi-size icon inside one `.exe`, powered by Windows' built-in `HttpListener` and an Edge/Chrome App Mode window.
- **13.7x Faster Pre-warming Engine**:
  - Single-open file handling with 64 KB raw byte EXIF orientation scanning eliminates double-decode overhead.
  - Pre-created `00..ff` thumbnail buckets + in-memory `SHA1` cache hash table deliver millisecond-level repeat opens and `/cache-summary` lookups.
  - **Front-to-back ordered pre-warming**: Browse earlier images smoothly while remaining thumbnails keep building in the background; background workers automatically yield to foreground viewing.
  - Benchmarked at **`449.7 img/s`** on 24 CPU cores (up from `32.8 img/s`), scanning and pre-warming 100 real JPEGs end-to-end in `401 ms`.
- **Browser-style Tab Bar (`#libTabsBar`)**:
  - Adding a folder creates a tab immediately with live pre-warm progress aligned to 1 decimal place (`%`).
  - Independent `✕` button per tab (`Shift+click` skips confirmation) with optimistic instant removal.
  - `libDataCache` stores parsed library data and folder trees in memory for instant tab switching.
- **Rich Viewing & 7 Grouping Modes**:
  - **7 grouping modes**: Folder, Year-Month, Year, File Extension, Kind (Image/Video), Size Bucket, and Flat.
  - Instant toggle between **Thumbnail Grid** and sortable **Details List**, plus a resizable/collapsible folder sidebar (`Ctrl+B`).
  - **Lightbox viewer**: Smooth mouse-wheel zoom (`10%`–`800%`), `50%` / `100%` / `200%` presets, custom numeric `%` input, drag-to-pan, double-click reset, and inline video playback.
  - **Fast search** (`Ctrl+F` / `/`): Multi-word `AND`, `-exclude`, Windows `\` path matching, and yellow keyword highlights.
- **Built-in File Explorer Operations**:
  - `Shift` range selection, `Ctrl` multi-selection, context menu, and floating selection bar.
  - **Copy / Cut / Paste** synced with the Windows system clipboard, Rename (`F2`), and foreground-enforced **Reveal in Explorer**.
  - **Safe Delete** always moves files to the Windows Recycle Bin.
- **Built-in Image Editor & Target-size Compression**:
  - Crop (free / `1:1` / `4:3` / `16:9` / `3:2`), rotate ±`90°`, flip horizontally.
  - Export to `WebP`, `JPEG`, `PNG`, or `BMP` with side-by-side **original vs. estimated size** and smart quality target-size (`KB`/`MB`) compression.
- **Personalization & Full Bilingual UI (`繁體中文` / `English`)**:
  - Dark / Light / System themes, 6 preset accent colors + custom picker.
  - All 3 confirmation dialogs (remove library, delete files, overwrite original) include a **"Don't ask again"** checkbox with toggles in Settings.

---

## Download

- **End users (portable single file)**: Download **`ViewKing.exe`** (`278 KB`) from [GitHub Releases](https://github.com/XBenQ/ViewKing/releases/latest).
- **Developers (source code)**:
  ```bash
  git clone https://github.com/XBenQ/ViewKing.git
  cd ViewKing
  ```

---

## Installation

- **Requirements**: Windows 10 / 11 (built-in `.NET Framework 4.8`), Microsoft Edge or Google Chrome recommended for the standalone app window.
- **Portable**: No installer or extra SDK/Runtime needed. Place `ViewKing.exe` in any folder (or USB drive) and double-click to launch. On first run, a local `data/` directory is created beside the executable for indexes and thumbnail caches.
- **Build from source**: No Visual Studio or NuGet packages required. Run `build.bat` on Windows 10/11 to compile `ViewKing.exe` using the built-in compiler:
  ```bat
  build.bat
  ```

---

## Usage

1. **Launch & add a folder**: Double-click `ViewKing.exe`, then click **"＋ Select Folder"** or **"Enter Path"** (e.g., `D:\Photos`).
2. **Browse while pre-warming**: A tab appears immediately in `#libTabsBar` with bottom-right progress `%`. You can start viewing already-cached images right away and queue additional folders in parallel.
3. **Group & search**: Switch between the **7 grouping modes**, press `Ctrl+F` / `/` for multi-word and `-exclude` search, and toggle between Grid and Details List views.
4. **Manage & edit**: Use `Shift`/`Ctrl` multi-select with Copy/Cut/Paste (Windows clipboard synced), `F2` to rename, or `Delete` to send to the Recycle Bin. Open the lightbox to zoom or launch the editor to crop and compress to a target file size.
5. **System tray & exit**: Closing the window minimizes ViewKing to the system tray for instant single-instance reopening. Right-click the tray icon and choose **Exit** to terminate cleanly before updating the `.exe`.

### Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+F` / `/` | Focus search box |
| `Ctrl+B` | Collapse / expand folder sidebar |
| `Shift` + Click | Range select items |
| `Ctrl` + Click | Toggle multi-selection |
| `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | Copy / Cut / Paste (system clipboard) |
| `F2` | Rename selected file |
| `Delete` | Move to Recycle Bin |
| `←` / `→` / Wheel | Lightbox prev/next, smooth zoom |

### FAQ
- **Why is the release binary named `ViewKing.exe` instead of `看圖王.exe`?** GitHub Releases automatically renames non-ASCII (Chinese) filenames to `default.exe`, so the English filename `ViewKing.exe` is used consistently.
- **Does it upload any photos or indexes?** No. All indexes and thumbnail caches stay strictly inside the local `data/` folder next to the executable (100% offline).

## Privacy & License

- All indexes and thumbnail caches are stored locally inside `data/` next to the executable. Nothing is uploaded.
- Released under the [MIT License](LICENSE).
