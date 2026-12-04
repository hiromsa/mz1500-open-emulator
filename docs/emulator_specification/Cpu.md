# CPU (Z80) 設計メモ

承認日: 2026/08/30 (M1 実装に伴い確定)

## 使用ライブラリ
- **Z80dotNet v1.1.0** (Konamiman 氏, MIT, .NET Standard 2.0) を NuGet で参照

## 実行方式
- **命令単位実行**: `Z80Processor.ExecuteNextInstruction()` を1命令ずつ呼び出し、
  `TStatesElapsedSinceReset` (long) を Machine 側で監視してスキャンライン粒度の
  デバイス更新タイミングを計る
- `Start()` / `Continue()` の自動実行ループは使用しない (割り込みチェックを
  自前で制御するため。将来的に IZ80InterruptSource 登録方式に移行する余地あり)
- 1命令実行のオーバーラン (最大23T状態) は許容し、次ラインの目標 T状態は
  フレーム先頭からの絶対値で管理して遅れを蓄積させない

## クラス構成
- `Mz1500.Core.Cpu.Z80Cpu`: Z80Processor のラッパー
  - `TStatesElapsed`: TStatesElapsedSinceReset を long で公開
  - `AddTStates(long)`: ビデオバス調停ウェイト用の T状態加算
  - `RegisterInterruptSource(IZ80InterruptSource)`: IM2 / IM1 割り込みソース登録
  - `BeforeInstruction`: `RunUntilTState` 内で各命令実行前に現在 PC を通知するオプションフック
  - `RunUntilTState(long)`: 目標 T状態まで命令実行
  - `Reset()`: PC=0、割り込み禁止、T状態カウンタリセット

## メモリ/ポート接続
- `Memory`: `Z80MemoryBus` (IMemory 実装) → Mz1500Memory + MMIO デバイスへディスパッチ
- `PortsSpace`: `IoPortBus` (IMemory 実装) → 登録済み IIoPortDevice へディスパッチ
  (未登録ポートは読み出し FFh / 書き込み破棄)

## 既知の制限 (Z80dotNet 側)
- BIT 命令のフラグ 3/5、INI/IND/OUTI 系の H/C/P/V フラグが実機と異なる場合がある
  (ドキュメント宣言済み。MZ-1500 の主要ソフトへの影響は小さいと想定)

## 今後の課題 / 補足
- 割り込み (IM2 / 直結 INT) およびビデオバス調停ウェイトは実装済み (`MachineInterruptTests` / `MachineWaitTests`)。
