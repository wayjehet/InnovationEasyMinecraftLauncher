# 資源包（主題包）

啟動器的外觀（每個部位的圖、九宮格、像素風、配色）可以打包成 zip 分享，格式仿 Minecraft 材質包。

```
MyTheme.zip
├─ pack.mcmeta
├─ pack.png                                   （選用）預覽圖
└─ assets/ieml/textures/gui/
   ├─ btn_primary.png
   ├─ btn_primary.png.mcmeta                  九宮格／像素風
   ├─ btn_primary_hover.png                   狀態圖：_hover／_pressed／_disabled
   └─ background.png …                        部位名見 Assets/README.txt
```

zip 根目錄或只包一層資料夾都可以。舊版素材包（根目錄 PNG ＋ `skin.json`）也能匯入。

## pack.mcmeta

```json
{
  "pack": { "pack_format": 1, "description": "說明文字" },
  "ieml": {
    "id": "my-theme", "name": "我的主題", "author": "你", "version": "1.0.0",
    "colors": { "Accent": "#F06292", "Window": "#FFF0F5", "Panel": "#FFE4EC",
                "Line": "#F8BBD0", "Text": "#4A1F33", "Muted": "#9C6B80", "OnAccent": "#FFFFFF" }
  }
}
```
`colors` 可只寫要改的幾項；匯入時會問要不要套用配色。`id` 省略就用 zip 檔名；同 id 再匯入＝更新。

### 圖示、標題、簡介

- **圖示**：zip 根目錄（或單層資料夾內）的 `pack.png`，顯示在資源包卡片上（縮成 48×48）。
- **標題** `ieml.name`、**簡介** `ieml.description`：可以寫成一般字串，也可以分語言：
  ```json
  "name": { "default": "櫻花", "zh-CN": "樱花", "ja": "桜", "en": "Sakura" },
  "description": { "zh-TW": "粉色系…", "en": "A pink pack…" }
  ```
  語言代碼像 `zh-TW`／`zh-CN`／`ja`／`en`。啟動器依目前語言挑：完全相同 ＞ 同語系（`zh-CN` 看得到 `zh-TW`）＞ `default` ＞ `en` ＞ 任一個。沒有 `ieml.description` 時，會退回 MC 原本的 `pack.description`（字串或 `{"text":"…"}`）。
- **作者** `ieml.author`、**版本** `ieml.version`。
- **不用手寫**：設置頁每張卡片有「編輯資訊」（改已匯入的包），「匯出目前外觀」也會先讓你填圖示／標題／簡介／作者／版本；表單上方的語言選單可切換正在編輯哪個語言，圖示接受 png／jpg／bmp／gif（≤ 10 MB，會縮成最長邊 256 的 PNG）。匯出時填的資訊會記住，下次自動帶入。

## 九宮格與像素風（部位名.png.mcmeta）

```json
{ "gui": { "scaling": { "type": "nine_slice", "width": 24, "height": 24, "border": 8 } },
  "ieml": { "pixel": true } }
```
`gui.scaling.border`（MC 1.20.2+ 的 GUI 精靈寫法）＝九宮格邊距（圖片像素，也接受 left/top/right/bottom 物件，取最大值）；`ieml.pixel`＝放大時不平滑。

## 動態圖與循環影片（1.4.0）

`assets/ieml/textures/gui/` 裡每個部位除了 `.png`，也可以放：

| 格式 | 說明 |
|---|---|
| `部位名.gif`、`部位名.webp` | 動態圖。解開後全部放記憶體（上限 128 MB、600 格、8192 px），支援九宮格與像素風 |
| `部位名.mp4`、`部位名.webm` | 靜音循環影片（用 Windows 的 MediaPlayer；建議 H.264 MP4，WebM 要系統有解碼器）。不支援九宮格，只有拉伸／Cover |

- 同一層（使用者 Assets ＞ 資源包 ＞ exe 旁）裡同一部位有多種格式時：影片 ＞ 動圖 ＞ PNG。不同層仍照原本優先順序，例如使用者自己放的 PNG 會蓋過資源包的影片。
- 狀態圖也可以動：`btn_primary_hover.gif` 等。
- 動圖／影片只在畫面上用到時才播放，視窗最小化會暫停。影片播不出來時自動退回下一層或預設樣式。
- 設定九宮格／像素風：`部位名.gif.mcmeta`（格式同 `.png.mcmeta`）。
- 縮圖、標誌這類不會動的地方，動圖取第一格；影片不顯示。
- 單檔上限：圖／動圖 20 MB、影片 100 MB；資源包總計 200 MB。

## 語言包（1.4.0）

```
assets/ieml/lang/
├─ ko.json                    語言檔：{"MainWindow.005": "설정", …}，缺的鍵退回繁體中文
├─ en.json                    也可以只覆蓋內建語言的幾個鍵
└─ modnames.ko.json           模組名稱對照：{"Sodium": "…"}
```

- `pack.mcmeta` 的 `ieml.languages` 寫新增語言的顯示名稱：`"languages": { "ko": "한국어" }`，啟用後會出現在 設置 → 語言。
- 語言代碼像 `ko`、`zh-HK`、`pt-BR`（2–3 個字母，可加 `-區域`）。
- 覆蓋順序：內建 Lang ＜ 資源包（清單上面的優先）＜ 使用者自己的 `%AppData%\InnovationEasyLauncher\Lang\`。模組名稱對照：內建 ＜ 插件 ＜ 資源包 ＜ 使用者。
- 啟用／停用／匯入／移除資源包，語言即時重新載入。已選的語言若是某資源包提供的，停用該包會暫時退回系統語言，再啟用會自動切回。
- 語言檔必須是合法 JSON（鍵→文字），否則整包匯入失敗並指出檔名。

## 優先順序與安全

- 圖片：使用者自己放的 `%AppData%\InnovationEasyLauncher\Assets\` ＞ 啟用中的資源包（設置頁清單上面的優先）＞ exe 旁 `Assets\` ＞ 內建預設。拉伸設定取「提供該部位圖片」的那一包。
- 匯入到 `%AppData%\InnovationEasyLauncher\ThemePacks\<id>\`，新匯入的直接啟用並放最上面；啟用、停用、排序、移除立即生效。
- **可同時啟用多個**（設置頁分成「已啟用」「未啟用」兩區）：卡片可用滑鼠拖曳——在兩區之間拖＝啟用／停用，在「已啟用」裡拖＝調整順序（放在某張的上半＝它前面、下半＝它後面）；也有 ▲▼／啟用／停用按鈕。把 `.zip` 直接拖進這個區塊（或拖進去多個）＝匯入。
- 多包疊加：每個部位取「已啟用清單裡最上面、而且有這個部位圖片」的那一包，所以可以一包只換按鈕、另一包只換背景。
- 只收已知部位名的圖（PNG／GIF／WebP／MP4／WebM，檢查檔頭；PNG 與動圖另檢查、尺寸 ≤ 8192×8192、單檔 ≤ 20 MB、總計 ≤ 200 MB、≤ 400 個檔案），其餘檔案一律略過，不會寫出 `ThemePacks\<id>\` 之外。資源包不含任何程式碼。
- 「匯出目前外觀」會把你自己放在素材資料夾的圖＋目前配色輸出成這個格式。

程式碼：`IEML.App/ThemePacks.cs`（管理）、`ThemePackEditor.cs`（設置頁 UI）；`ArtAssets.Find`／`SkinManager.Options` 負責接入。範例：`sakura-example-themepack.zip`。
