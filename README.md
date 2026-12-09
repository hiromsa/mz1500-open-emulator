# MZ-1500 Open Emulator

Sharp MZ-1500 のエミュレータを C# (.NET 9) + Avalonia で実装したオープンソースプロジェクトです。

## 主な特徴・実装済み機能

- **CPU / タイミング**: Z80 (`Z80dotNet`) + スキャンライン粒度 (262 ライン × 228T) + ビデオバス調停ウェイト
- **メモリ / 拡張ボード**:
  - 64KB RAM / IPL ROM / EXT ROM / FONT ROM / テキスト・PCG VRAM / バンク切替
  - **MZ-1R12** (32KB CMOS RAM ボード、設定から有効化・クリア可)
  - **MZ-1R18** (64KB RAM ファイルボード)
- **ビデオ / 画面エフェクト**:
  - テキスト (40×25) + PCG + パレット
  - Screen Style: `None` (Dot by Dot) / `Smooth Pixel` (Scale2x/EPX) / `CRT Royale` (SkiaSharp SkSL シェーダー)
  - Color Profile: `Raw Digital RGB` / `CRT Phosphor`
  - アスペクト比切替 (1:1 / CRT 4:3 / Free)、整数倍スナップ、フルスクリーン
- **サウンド**:
  - **SN76489AN × 2 (DCSG)** + **1bit BEEP** (i8253 + DC ブロッカー / LPF)
  - **YM2151 (OPM)** オプションボード (`ymfm` 移植、4.00 MHz / 3.58 MHz 切替可)
  - チップ別音量・DCSG 5 段階パン設定・**Sound Monitor** (8ch Solo/ON/Mute・ピークメーター)
  - 拡張機能 (既定 OFF): DCSG 波形メモリ音源・マスターアルゴリズミック・リバーブ
- **ストレージ**:
  - **Quick Disk**: `.qdf` / `.mzt` / `.q20` の挿入・書き戻し、空ディスク作成、ライトプロテクト、自動キー入力、アクセスランプ
  - **CMT (テープ)**: `.mzt` 等からの PWM 再生、テープ録音保存 (`.mzt`)、高速ロード / 自動キーオプション
  - **QD / Tape ライブラリ**: 保存先フォルダを指定し、フォルダ・`.zip`・個別ファイルをコピー／展開して整理。A面/B面・複数枚組グルーピング、お気に入り・検索・そのまま差し替えセット (`Ctrl+L`)
  - **Floppy Disk (MZ-1E05 + MB8876 互換 FDC)**: 2 ドライブ、`.d88` (マルチバンク対応) / `.d77` / `.2d` 等の読み書き、空 2D/2DD 作成、単一マシン語 `.mzt`/`.qdf` → ブート可能 `.d88` 変換（設定から有効化可）
- **入力**:
  - キーボード / ソフトウェアキーボード (`Ctrl+K`) / 特殊キーカスタム割り当て
  - **ゲームコントローラー → キー入力割り当て** (XInput / WinMM 対応、プロファイル保存・連射・本体操作割り当て)
  - **AM7J ジョイスティックアダプタ** (紅茶羊羹氏制作の同人ハードウェア、1P/2P・ボタン毎コントローラー割り当て・`E008h` 4 相出力対応。参考: http://www.maroon.dti.ne.jp/youkan/mz700/joy_am7j.html)
    ※ **AM7J 対応ソフト、またはゲーム側への AM7J 対応パッチ適用が前提**です（本エミュレータ本体にパッチ機能はありません）。未対応ソフトは上のゲームコントローラー割り当て機能をご利用ください。
- **ツール**:
  - スクリーンショット保存 (`Ctrl+F2`) / エフェクト込みクリップボードコピー (`Ctrl+F3`)
  - 画面 + 音声の **MP4 録画** (`Ctrl+R`、外部 `ffmpeg.exe` が必要)
  - **統合デバッガ** (`Ctrl+Shift+D`: Z80 逆アセンブラ・レジスタ・メモリ/スタック・サウンド書き込みトレース・PCG/VRAM/パレット検査)
  - ヘッドレス実行 CLI (`Mz1500.Cli`)

## ダウンロード (配布版)

[Releases](https://github.com/hiromsa/mz1500-open-emulator/releases) から
`Mz1500Emulator-v*.zip` をダウンロードし、任意のフォルダに解凍して
`Mz1500.Gui.exe` を実行してください（Windows 10/11 64bit、**.NET ランタイムの事前インストール不要**）。

**ROM イメージは著作権保護のため同梱されていません。** お持ちの MZ-1500 実機から吸い出した次の 3 ファイルを、解凍フォルダ内の `rom\` に置くか、初回起動時のフォルダ選択画面（`PC > ROM フォルダを選択...` または `PC > 詳細設定 (Settings)... > システム`）で指定してください。

- `IPL.ROM` (10,240 バイト)
- `FONT.ROM` (4,096 バイト)
- `EXT.ROM` (6,144 バイト)

> 実機 ROM をお持ちでない場合でも、クリーンルーム互換 ROM プロジェクトである
> [mz1500-open-monitor](https://github.com/hiromsa/mz1500-open-monitor) (`IPL.ROM` / `EXT.ROM`、現在ベータ版) と
> [mz1500-open-font](https://github.com/hiromsa/mz1500-open-font) (`FONT.ROM`) を組み合わせて動作させることができます。
> ※互換モニタは現在ベータ版であり純正モニタ（`1Z-009B` / `9Z-502M`）の完全互換ではないため、用途やソフトウェア・周辺機器によっては正常に動作しない／挙動が異なる場合があります。

ディスク / テープイメージ (`.d88`, `.qdf`, `.mzt` 等) は各メニュー（`FD` / `QD` / `Tape`）から挿入できるほか、実行ファイルへの起動引数やウィンドウへのドラッグ＆ドロップにも対応しています。

## 主なショートカット

| キー | 動作 |
|---|---|
| `F12` | リセット |
| `Ctrl+P` | ポーズ / 再開 |
| `Ctrl+,` | Settings ダイアログ |
| `Ctrl+L` | QD / Tape ライブラリ選択画面 |
| `Ctrl+1`〜`8` | 画面倍率 100%〜800% |
| `Ctrl+Enter` / `画面ダブルクリック` | フルスクリーン切替 |
| `Ctrl+F2` | スクリーンショット保存 (PNG) |
| `Ctrl+F3` | 画面をクリップボードへコピー (エフェクト込み) |
| `Ctrl+R` | MP4 録画 開始 / 停止 |
| `Ctrl+Shift+D` | 統合デバッガを開く |

## ビルド・開発 (開発者向け)

### 必要環境
- Windows 10 / 11 (x64)
- .NET 9 SDK (`net9.0-windows`)

### コマンド

```powershell
# ビルド
dotnet build Mz1500.sln

# GUI 起動
dotnet run --project src\Mz1500.Gui

# テスト実行 (実機 ROM / サンプルイメージ無しでも動作する単体テストが実行されます)
dotnet test Mz1500.sln

# CLI ヘッドレス実行例
dotnet run --project src\Mz1500.Cli -- --frames 120 --roms <rom-dir>
```

自己完結型配布 ZIP の作成方法は [docs/emulator_specification/Release.md](docs/emulator_specification/Release.md) を参照してください。

### ソリューション構成

- `src/Mz1500.Core` — エミュレーションコア（UI 非依存）
- `src/Mz1500.Audio` — NAudio 音声出力アダプタ
- `src/Mz1500.Cli` — ヘッドレス実行・テスト補助 CLI
- `src/Mz1500.Gui` — Avalonia デスクトップ UI
- `tests/Mz1500.Core.Tests` — xUnit テスト

## ドキュメント

| パス | 内容 |
|---|---|
| [docs/mz1500_specification/](docs/mz1500_specification/README.md) | MZ-1500 実機のハードウェア / ソフトウェア仕様メモ |
| [docs/emulator_specification/](docs/emulator_specification/README.md) | 本エミュレータの設計・決定事項 |

> ローカル開発用テストデータ（実機 ROM やディスクイメージ）を置く場合は、`.gitignore` で除外されている `romsample/`・`qdfsample/` フォルダを利用できます。これらはリポジトリには含まれません。

## ライセンス・謝辞

- 本プロジェクトは **GNU General Public License Version 2 or later (GPL-2.0-or-later)** のもとで公開されています（[LICENSE](LICENSE) を参照）。
- 実装にあたって参照・移植したプロジェクトおよび利用ライブラリ（Common Source Code Project, ymfm, Z80dotNet, NAudio, Avalonia, Semi.Avalonia, SkiaSharp 等）の著作権表記・ライセンス条件については [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を参照してください。
- Sharp 株式会社および MZ-1500 の権利者とは無関係の非公式エミュレータです。ROM イメージおよびソフトウェアの著作権は各権利者に帰属します。
