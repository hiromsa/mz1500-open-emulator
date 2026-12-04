# ソリューション構成・プロジェクト分割

承認日: 2026/08/29

## 構成

```
mz1500-open-emulator\
├── Mz1500.sln
├── src\
│   ├── Mz1500.Core\          … エミュレーションコア (UI非依存の純ロジック)
│   │   ├── Cpu\              … Z80dotNet統合、割り込みスケジューラ、クロック管理
│   │   ├── Memory\           … RAM/ROM、メモリマップ、バンク切替、MMIO
│   │   ├── Video\            … テキストVRAM、ビットマップVRAM、PCG、パレット
│   │   ├── Sound\            … ISoundChip抽象化、SN76489AN、YM2151、BEEP、ミキサー
│   │   ├── Storage\          … クイックディスク、CMT、MZT/QDFパーサ
│   │   ├── Input\            … キーボードマトリクス、ジョイスティック
│   │   ├── Io\               … i8255 PPI、i8253 PIT、Z80 SIO 等の汎用チップ
│   │   ├── Debugger\         … トレース、ブレークポイント、ダンプ、音源レジスタ監視
│   │   └── Machine\          … Mz1500Machine: 全デバイス接続とメインループ (スキャンライン駆動)
│   ├── Mz1500.Audio\         … NAudio 統合層 (Core の音声生成を ISampleProvider に接続)
│   ├── Mz1500.Cli\           … ヘッドレス実行 (GUIなしで .mzt/.qdf 実行、ログ/画面ダンプ出力)
│   └── Mz1500.Gui\           … Avalonia UI アプリ
└── tests\
    └── Mz1500.Core.Tests\    … xUnit テストプロジェクト
```

## 依存方向

```
Mz1500.Gui ──→ Mz1500.Core
           ──→ Mz1500.Audio ──→ Mz1500.Core
Mz1500.Cli ──→ Mz1500.Core
Mz1500.Core.Tests ──→ Mz1500.Core
Mz1500.Core ──→ Z80dotNet (NuGet) のみ
Mz1500.Audio ──→ NAudio (NuGet)
```

## 設計意図

1. **Core は NAudio / Avalonia を一切参照しない**。UI・音声出力ライブラリから完全に独立させ、
   高凝集・疎結合・テスト容易性を構造で保証する
2. Core はサンプルデータ (`float[]`) やフレームバッファ (`int[]` 等のピクセル配列) の生成までを担い、
   「どう出力するか」は Audio / Gui の責務とする
3. **Mz1500.Cli** はサウンドドライバーの自動テスト用途
   (例: `mzt` を起動 → Nフレーム実行 → 音源レジスタ書き込みログと画面イメージを出力 → 終了)。
   GUI を使わない回帰テスト・CI 組み込みを可能にする
4. **Mz1500.Audio** を独立させ、NAudio 依存を隔離。将来の音源差し替え (PSG→SCC 等) や
   出力方式変更の影響を最小化する
