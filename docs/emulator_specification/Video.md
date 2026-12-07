# ビデオ (Video) 設計メモ

承認日: 2026/08/30 (M1 実装に伴い確定)

## クラス構成
| クラス | 役割 |
|---|---|
| `Mz1500.Core.Video.TextScreen` | priority (F0h) / パレット (F1h) の状態管理 |
| `Mz1500.Core.Video.TextScreenRenderer` | テキスト+PCG のスキャンライン描画 |
| `Mz1500.Core.Io.VideoStatusPort` | E008h 読み取り (H-BLANK/tempo/AM7J ジョイスティック入力) |

## テキスト VRAM 構成 (D000h-DFFFh、MonitorHigh バンク時)
参照実装 (memory.cpp draw_line) 準拠。**docs\mz1500_specification 側の旧記載
(D400 をカラーアトリビュートとしていた) は誤りだったため修正済み。**

| 領域 | 内容 |
|---|---|
| D000-D3FF | テキストキャラクターコード (下位8ビット) |
| D400-D7FF | PCG キャラクターコード (下位8ビット) |
| D800-DBFF | カラーアトリビュート: bit2-0 背景色、bit6-4 前景色、bit7 コード bit11 |
| DC00-DFFF | PCG アトリビュート: bit3 PCG表示有効、bit7-6 PCGコード bit12-11 |

- リセット時: カラーアトリビュート領域は 71h (白文字/青背景) で初期化
- キャラクターコードは12ビット (512文字、FONT ROM 4KB = code << 3)
- PCG コードは13ビット (1024文字、各プレーン 8KB)

## 文字コード (MZ ディスプレイコード)
ASCII とは異なるシャープ独自のコード体系:
- 00h = 空白、01h-1Ah = A-Z、20h-29h = 0-9 (IPL 実機 ROM での表示から確認済み)
- 4Fh = 縦ドット (メニューの区切り)、61h = '!' (同上)
- 正式な全コード表は今後 docs\mz1500_specification に整備する

## 描画 (RenderScanline)
参照実装 draw_line の C# 移植:
- フレームバッファ: `byte[320*200]`、値は**色番号 (0-7、パレット適用前)**
- 1スキャライン = 40セル × 8ピクセル
- PCG 表示時 (priority bit0=1 かつ PCG アトリビュート bit3=1):
  - 3プレーン (B/R/G) を合成した 3ビット色
  - priority bit1=1: PCG が前面 / bit1=0: テキスト前面色が PCG より優先
- パレット (F1h): `palette[(data>>4)&7] = data & 7`、リセット時は恒等写像
- RGB 変換テーブル: 0=黒, 1=青, 2=赤, 3=マゼンタ, 4=緑, 5=シアン, 6=黄, 7=白

**パレット適用は表示側 (GUI/CLI) で 1 回だけ行う** (実機のパレットRAMと同じ位置づけ、
参照実装の `palette_pc[palette[src[x] & 7]]` と同一)。2026/08/31 まではレンダラが
パレットを適用した上で表示側が再度適用する**二重適用バグ**があり、非恒等パレットを
書くソフト (GALAGA: 実行時パレット [0,1,2,6,7,5,4,3]) で色が化けていた
(色番号4=白→マゼンタ、6=緑→白 に化ける。IPL はパレット不変化のため無症状)。

## CPU ウェイトステート (ビデオバス調停、2026/09/01 実装)
参照実装 memory.cpp / z80.cpp の WAIT モデル:
- **テキストVRAM (D000-DFFF、モニタ上位バンク)** への表示期間中のアクセス:
  CPU は **H-BLANK 開始クロック (160) まで停止** (CSP: WAIT ラインを EVENT_BLANK_S が解放)
- **PCG RAM (D000-EFFF、PCG バンク)** への表示期間中のアクセス: **clock 165 まで停止**
  (EVENT_BLANK_PCG = BLANK+5)。垂直帰線期間のラインでも水平ブランク基準で停止する
- **モニタROM (0000-0FFF、モニタ下位バンク)** へのアクセス: **+1 クロック/アクセス**
  (read_data8w/write_data8w の wait、フェッチ含む全アクセス)
- E000-E00F の MMIO はウェイトなし

実装: `VideoWaitController` が Z80MemoryBus の MemoryAccessHook で全アクセスを監視し、
`Z80Cpu.AddTStates` (Z80dotNet の `TStatesElapsedSinceReset` 非公開 setter を式ツリーで
呼び出し) でストールを注入。マシンタイムライン (1フレーム 59736T) は不変で、CPU の
実行命令数だけが減る = 実機速度。**これ未実装だとゲーム全体が実機より速く動く**
(PACMAN/GALAGA は表示期間中に PCG へ大量書き込みするため影響大)。

## タイミング (CRTC M60719 NTSC)
| 項目 | 値 |
|---|---|
| スキャンライン/フレーム | 262 |
| クロック (T状態)/ライン | 228 |
| 描画期間 | クロック 0-159 (H-BLANK 中は E008h bit7=0) |
| V-BLANK | ライン199 のクロック161 〜 ライン261 (8255 PC7 が Low) |
| フレームレート | 3579545 / 59736 ≒ 59.93 Hz |

Machine.RunFrame はこのタイミングで H-BLANK/V-BLANK を更新し、
ライン先頭で RenderScanline を呼ぶ (参照実装の event_vline + draw_line と同じ粒度)。

## 今後の課題
- ビットマップ VRAM (MZ-1500 は PCG をビットマップ的に使う) は PCG RAM として
  本実装済み (用途2「ビットマップPSG表示」は PCG/VRAM の正確なエミュレートで対応)
- カーソル点滅等のガントリは BIOS/ソフト側処理のため実装不要
