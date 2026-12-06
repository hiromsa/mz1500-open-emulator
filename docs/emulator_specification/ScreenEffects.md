# 画面エフェクト (ScreenFilterMode / ColorProfileMode) 設計

画面表示の見た目を変える「**画面スタイル (ScreenFilterMode)**」と
「**色調 (ColorProfileMode)**」の 2 軸を独立して切り替える機能。
実装日: 2026/11/08。

## ステータス
**実装完了 (2026/11/08)**。テスト 188 件合格 (パレット 4 件 + Scale2x 6 件を含む)、
GUI 起動確認済み。CRT Royale の見た目は目視確認を推奨 (シェーダー自体は
ラスタパイプラインで実行検証済み)。

## モード定義

### ScreenFilterMode (画面スタイル)
| 値 | 内容 | 実装方式 |
|---|---|---|
| `None` | 何もしない (Dot by Dot)。320x200 をデバイスピクセルへ最近傍拡大 | 既存の `ScreenControl` CPU パイプライン (WriteableBitmap) |
| `SmoothPixel` | ドット角丸補間 (Scale2x / EPX)。塗りつぶし・直線は崩さず、斜めに隣接する異色ドットの角だけを丸める | **方法A: CPU で Scale2x** (仕様書の方法B GPU シェーダーは整数倍以外の倍率で角丸半径も歪むため不採用) |
| `CrtRoyale` | CRT モニター風: Phosphor Glow / 200 本スキャンライン / アパーチャーグリル / ビネット | **GPU: SkSL (`SKRuntimeEffect`)** を `ICustomDrawOperation` で描画 |

### ColorProfileMode (色調)
| 値 | 内容 |
|---|---|
| `RawDigital` | デジタル RGB 原色 (従来どおり) |
| `CrtPhosphor` | ブラウン管の蛍光体色調 (彩度を落とし、暖色寄りのピークホワイト、黒浮き #121216) |

色調は**表示側で 1 回だけ**適用する (`ScreenColorPalette.GetArgbColors(mode)` が
8 色 0xAARRGGBB テーブルを返し、`MainWindow.LoadColorPalette()` が `argbColors` に
ロード → F1h パレット合成 → `Screen.Present`)。フレームバッファは常に色番号 0-7 の
ままなので、F1h パレット再定義 (色番号→色番号) も両プロファイルでそのまま動作する。

## CrtPhosphor パレット (8 色 0xAARRGGBB)
| 色番号 | 色名 | RGB | HEX |
|---|---|---|---|
| 0 | Black | 18,18,22 | `#121216` |
| 1 | Blue | 45,85,235 | `#2D55EB` |
| 2 | Red | 230,55,45 | `#E6372D` |
| 3 | Magenta | 220,65,215 | `#DC41D7` |
| 4 | Green | 55,225,75 | `#37E14B` |
| 5 | Cyan | 65,220,230 | `#41DCE6` |
| 6 | Yellow | 240,230,70 | `#F0E646` |
| 7 | White | 242,240,232 | `#F2F0E8` |

RawDigital は従来のデジタル RGB (`TextScreen.RgbColors` と同一)。

## 実装構成
| ファイル | 責務 |
|---|---|
| `Mz1500.Core\Video\ScreenFilterMode.cs` | 画面スタイル enum (UI 非依存) |
| `Mz1500.Core\Video\ColorProfileMode.cs` | 色調 enum (UI 非依存) |
| `Mz1500.Core\Video\ScreenColorPalette.cs` | プロファイル別 8 色 LUT (0xAARRGGBB) |
| `Mz1500.Core\Video\Scale2xFilter.cs` | Scale2x (EPX) 本体 (`Apply(ReadOnlySpan<uint>, Span<uint>, w, h)`) |
| `Mz1500.Gui\ScreenControl.cs` | `FilterMode` プロパティ、パイプライン分岐 (None / SmoothPixel / CrtRoyale)、`CrtRoyaleUnavailable` |
| `Mz1500.Gui\CrtScreenRenderer.cs` | CRT Royale の実体: SKBitmap フレーム + ブラー用 SKSurface + SkSL シェーダー管理 |
| `Mz1500.Gui\CrtScreenDrawOperation.cs` | `ICustomDrawOperation` 実装。`ISkiaSharpApiLeaseFeature` から SkCanvas を取得し renderer.Draw を呼ぶ |
| `Mz1500.Gui\MainWindow.axaml(.cs)` | Screen メニュー (Screen Style 3 択 / Color Profile 2 択の Radio)、切替ハンドラ、設定反映 |
| `Mz1500.Gui\EmulatorSettings.cs` | `ScreenFilter` / `ColorProfile` を文字列 (enum 名) で settings.json に永続化 |
| `tests\Mz1500.Core.Tests\ScreenColorPaletteTests.cs` | パレット表の一致検証 |
| `tests\Mz1500.Core.Tests\Scale2xFilterTests.cs` | EPX 特性 (単色不変 / 直線不変 / 単独ドット / 斜め角丸 / 対側角不変) |

## SmoothPixel (方法A) のパイプライン
```
色番号フレーム (320x200 byte[])
  → パレット適用 (0xAARRGGBB) → composedSource[64000]
  → Scale2xFilter.Apply → scaledSource[256000] (640x400)
  → 最近傍展開 (xMap/yMap は 640x400 基準に再構築) → WriteableBitmap
```
None は composedSource (320x200) から直接展開する既存経路。
`mapSourceWidth/Height` で map の基準解像度を追跡し、モード切替・サイズ変更時に
再構築する。60fps 時の追加コストは Scale2x 1 回 (64000 ピクセルの 4 近傍比較) のみ。

## Scale2x (EPX) の判定式
中心 P、上 A、右 B、左 C、下 D (境界は clamp)。出力 2x2 = E0..E3:
```
if (C != B && A != D) {          // 2 色が斜めでぶつかる角だけが対象
    if (A == C) E0 = A;          // 左上角を丸める
    if (A == B) E1 = B;          // 右上
    if (D == C) E2 = C;          // 左下
    if (D == B) E3 = D;          // 右下
}
```
同色の塗りつぶし・直線は `C == B || A == D` で除外され、一切崩れない。
単独ドットも 4 近傍が同色のため 2x2 ブロックに拡大されるだけ。

## CrtRoyale のパイプライン (SKRuntimeEffect / SkSL)
```
SKBitmap (320x200 Bgra8888) ← UpdateFrame でパレット適済ピクセルを書き込み
  → SKImage.FromPixels (毎フレーム新規作成、旧 image は 1 フレーム遅延 Dispose)
  → blur: SKSurface(320x200) へ SKImageFilter.CreateBlur(2.5) で描画 → Snapshot
  → SkSL シェーダー (uniform: rectOffset / rectSize / sourceSize、
      child: baseTexture / blurTexture)
      baseTexture  = SKSamplingOptions(SKFilterMode.Nearest)  ← ピクセル座標の正確さのため必須
      blurTexture  = SKSamplingOptions(SKFilterMode.Linear)   ← glow の滑らかな光源
  → effect.ToShader(uniforms, children) → SKCanvas.DrawRect(矩形) + 事前黒クリア
```
**座標系の重要事項 (2026/11/08 修正)**: `fragCoord` は**キャンバス全体の座標**であり、
DrawRect の矩形ローカル座標ではない。`uv = (fragCoord - rectOffset) / rectSize` と
一度矩形内へシフトしてから正規化する (しないとレターボックスのマージン分だけ
テクスチャの左上部分が欠け、右下端が clamp された色で伸びる)。
4x4 象限テクスチャ + 矩形 (100,50)-(300,250) のコンソール検証で
矩形中央→テクスチャ中央 / 矩形内左上→テクスチャ左上 / 矩形外→描画なし を確認済み。
またリサイズ後の残像対策として、CustomDrawOperation の描画前にコントロール領域を
黒で FillRectangle する (コンポジタは custom op の Bounds のみ再描画するため)。

シェーダー内容 (仕様書どおり):
1. **Phosphor Glow**: `baseColor.rgb + blurColor.rgb * 0.25`
2. **スキャンライン**: `sin(uv.y * 200 * 2π)`、輝度で減衰係数を mix(0.25, 0.10, lum)
   (明るい部分ほど暗い隙間が細くなるビーム幅特性)
3. **アパーチャーグリル**: `mod(fragCoord.x, 3)` で RGB 交互に ±12% 強調 (DIP ピクセル周期)
4. **ビネット**: `pow((uv.x(1-uv.x))(uv.y(1-uv.y)) * 15, 0.10)` (歪みなしフラット画面)
5. 補正乗算 1.15 → clamp

## Avalonia 12 / SkiaSharp 3.119 の実装メモ (判明事項)
*   `ICustomDrawOperation` は `Avalonia.Rendering.SceneGraph` 名前空間。
    `Bounds` / `HitTest(Point)` / `Render(ImmediateDrawingContext)` に加え
    **`IEquatable<ICustomDrawOperation>` と `IDisposable` も継承**している
    (実装必須。Equals は false 固定、Dispose は空実装でよい)。
    リフレクションで `GetMethods()` を見ても継承インターフェースのメンバーは
    出てこないので注意。
*   `ImmediateDrawingContext.TryGetFeature` は**非ジェネリック** (`object? TryGetFeature(Type)`)。
    `context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is ISkiaSharpApiLeaseFeature f` で受ける。
*   **`ISkiaSharpApiLease.Lease()` の `SkCanvas` は DIP 座標系**
    (レンダーセッションの DPI スケール transform が**適用済み**。`ApiLease` は
    lease 時の TotalMatrix を保存し Dispose で復元するだけ)。
    `RenderScaling` を乗算して渡すと**二重スケール**になり、CRT Royale で
    「画面が DPI 倍に拡大されて右下にはみ出す」バグになった (2026/11/08 修正:
    DIP の Bounds をそのまま SKRect に渡すのが正)。
    `resolution` uniform も DIP サイズでよい (スキャンライン本数は sourceSize 基準、
    アパーチャーグリルの縞周期のみ DPI で変わる)
*   `SKRuntimeEffect.CreateShader(sksl, out errors)` の SkSL は
    `uniform shader xxx;` + `half4 main(float2 fragCoord)` 形式 (Skia runtime effect)。
    uniforms / children はインデクサ初期化子 `{ ["resolution"] = new[]{ ... } }` が使える
    (`float[]` → `SKRuntimeEffectUniform`、`SKShader` → `SKRuntimeEffectChild` の暗黙変換あり)。
*   SkSL はラスタ (CPU) サーフェスでも動作するため、コンソールプロジェクトで
    コンパイル + DrawRect まで実行検証できる (本実装の検証に使用)。
*   `SKImage.FromPixels(info, bitmap.GetPixels())` はピクセルメモリを**参照するだけ**。
    同一アドレスを再利用して GPU に渡すとテクスチャキャッシュに古い内容が残る恐れが
    あるため、**毎フレーム新しい SKImage を作り、旧 image は 1 フレーム遅延で Dispose**
    する (描画コマンドが参照中の解放を防ぐ)。

## 制限事項・動作仕様
*   CRT Royale 不可環境 (シェーダーコンパイル失敗) では **None へ自動フォールバック**
    し、ステータスバーに通知。以後再試行しない (`CrtRoyaleUnavailable` で確認可)。
*   CRT Royale 中の Save Screenshot (Ctrl+F2) は **エフェクト適用前の素のフレーム**
    (320x200) を PNG 保存する (WriteableBitmap を保持しないため)。エフェクト込みの
    キャプチャが必要な場合は OS 側の画面キャプチャを使用。
*   色調変更は即時反映 (`Screen.Present` で現フレームを再展開)。画面スタイル変更は
    次のフレーム更新 (最大 8ms) までに反映。
*   設定は `settings.json` に `"ScreenFilter": "None"` / `"ColorProfile": "RawDigital"`
    の形 (JsonStringEnumConverter) で保存され、起動時に復元する。
    未知の enum 値は既定値 (None / RawDigital) に戻す。
*   Aspect (1:1 / CRT 4:3 / Free)・Snap to Integer Scale・100%〜800% (Ctrl+1〜Ctrl+8) は
    全モードでそのまま併用可 (CrtRoyale は「デバイスピクセル矩形へのシェーダー描画」
    なので 4:3 や整数スナップの矩形にそのまま追従する)。

## UI (Screen メニュー)
```
Screen
├─ 等倍 100%〜8倍 800% (Ctrl+1〜Ctrl+8)
├─ フルスクリーン (Fullscreen)
├─ アスペクト比 (Aspect Ratio): 正方形ピクセル (1:1) / CRT 4:3 / 自由伸縮 (Free) (Radio)
├─ 整数倍スケールにスナップ (CheckBox)
├─ 画面スタイル (Style): なし (ドットバイドット) / スムースピクセル (角丸) /
│                        CRT Royale (走査線 + 滲み)   (Radio)
└─ カラープロファイル (Color): デジタル RGB (標準) / CRT 蛍光体 (ソフト発色)  (Radio)
```
(2026/11/08: ユーザー指示により Settings ダイアログへの追加は行わず
Screen メニューの Radio 項目のみとした)
