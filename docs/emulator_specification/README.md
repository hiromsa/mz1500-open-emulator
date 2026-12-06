# MZ-1500 エミュレータ (C#) 設計仕様書インデックス

このフォルダには、C# で開発する MZ-1500 エミュレータ **自身の設計・決定事項** を機能ごとの `.md` ファイルで記録しています。

- MZ-1500 実機のハードウェア / ソフトウェア仕様は [docs/mz1500_specification/](../mz1500_specification/README.md) を参照してください。

## 決定済み事項サマリー

| 項目 | 決定内容 |
|---|---|
| ターゲットフレームワーク | .NET 9 (`net9.0-windows`、Windows 限定) |
| UI フレームワーク | Avalonia 12 + Semi.Avalonia |
| Z80 CPU コア | Z80dotNet v1.1.0 (NuGet) |
| 音声出力 | NAudio v3.0.1 (NuGet) |
| テスト | xUnit |
| エミュレーション精度 | 命令単位実行 + T状態管理 + スキャンライン粒度のデバイス更新 |
| ライセンス | GNU General Public License Version 2 or later (`LICENSE` / `THIRD_PARTY_NOTICES.md`) |

## アーキテクチャ要件

1. **音源チップの抽象化**: PSG (SN76489AN) / YM2151 / BEEP を `ISoundChip` で抽象化
2. **イメージローダー**: `.d88` / `.qdf` / `.mzt` / `.q20` 等の読み込み・書き戻し
3. **実機相当の描画とタイミング**: テキスト/PCG VRAM・パレット・ビデオバス調停ウェイト
4. **UI とロジックの分離**: `Mz1500.Core` は UI/音声ライブラリ非依存のクラスライブラリとする

## 機能別ドキュメント

| ファイル | 内容 | ステータス |
|---|---|---|
| [SolutionStructure.md](SolutionStructure.md) | ソリューション構成・プロジェクト分割 | 実装済み |
| [Cpu.md](Cpu.md) | CPU (Z80dotNet 統合・T状態管理) | 実装済み |
| [Memory.md](Memory.md) | メモリ (メモリマップ・バンク切替・MMIO・I/Oポート) | 実装済み |
| [Video.md](Video.md) | ビデオ (テキスト/PCG VRAM・パレット・CRTCタイミング) | 実装済み |
| [Sound.md](Sound.md) | サウンド (実機準拠: SN76489AN ×2 / BEEP / 8253タイマ / NAudio出力) | 実装済み |
| [Ym2151.md](Ym2151.md) | YM2151 (OPM) ボード (`ymfm` 移植、実機に存在しない追加ハードウェア) | 実装済み |
| [SoundEnhancements.md](SoundEnhancements.md) | サウンド拡張 (DCSG 波形メモリ音源 + アルゴリズミック・リバーブ、既定 OFF) | 実装済み |
| [SoundMonitor.md](SoundMonitor.md) | サウンドモニターとミックス設定 (音量・パン設定 / DCSG チャンネルモニター) | 実装済み |
| [Storage.md](Storage.md) | ストレージ (FDD: MZ-1E05・MB8876 / Z80 SIO / QD / CMT / D88 変換) | 実装済み |
| [Gui.md](Gui.md) | GUI (Avalonia: 画面・キー入力・メディア挿入・設定・音声) | 実装済み |
| [ScreenEffects.md](ScreenEffects.md) | 画面エフェクト (`None` / `SmoothPixel` / `CrtRoyale` + `RawDigital` / `CrtPhosphor`) | 実装済み |
| [Recording.md](Recording.md) | 録画 (FFmpeg MP4 録画: 映像 stdin + 一時 WAV mux、H.264+AAC) | 実装済み |
| [Input.md](Input.md) | 入力 (キーボードマトリクス・Z80 PIO・割り込みアーキテクチャ) | 実装済み |
| [BootWorkflow.md](BootWorkflow.md) | メディア起動ワークフロー (挿入 → IPL 自動ブート・GUI/CLI 手順・書き戻し) | 実装済み |
| [Release.md](Release.md) | リリース手順 (自己完結型 publish・GitHub Releases 公開・ROM 同梱不可の方針) | 整備済み |
| [Debugger.md](Debugger.md) | デバッグ支援機能 (統合デバッガ: Z80 / メモリ / サウンド / PCG・VRAM) | 実装済み (CLI 連携は将来対応) |

## CLI 動作確認例

```powershell
# IPL 起動確認 (任意でローカルの ROM フォルダを指定)
dotnet run --project src\Mz1500.Cli -- --frames 120 --roms <rom-dir>

# サウンドテスト WAV 出力 (ROM 不要)
dotnet run --project src\Mz1500.Cli -- --frames 180 --soundtest --wav out.wav --no-text
```
