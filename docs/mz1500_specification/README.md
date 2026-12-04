# MZ-1500 実機ハードウェア / ソフトウェア仕様メモ

Sharp MZ-1500 のハードウェア・周辺デバイス・BIOS / IPL 仕様の調査資料一覧です。
本エミュレータ自身の設計仕様は [docs/emulator_specification/](../emulator_specification/README.md) を参照してください。

## CPU / メモリ / バス

| ファイル | 内容 |
|---|---|
| [CpuArchitecture.md](CpuArchitecture.md) | Z80A CPU / クロック / 割り込み構造 |
| [HardwareIoMap.md](HardwareIoMap.md) | ハードウェア I/O ポートマップ全体 |
| [MemoryMap.md](MemoryMap.md) | メモリマップ / RAM・ROM・VRAM 配置 |
| [MemoryBank.md](MemoryBank.md) | OUT `E0h`-`E6h` バンク切替 / PCG マッピング |

## ビデオ / サウンド

| ファイル | 内容 |
|---|---|
| [VideoVram.md](VideoVram.md) | テキスト VRAM / カラーアトリビュート |
| [VideoPcg.md](VideoPcg.md) | PCG / プライオリティ (`F0h`) / パレット (`F1h`) |
| [SoundPsg.md](SoundPsg.md) | SN76489AN (DCSG) × 2 |
| [SoundBeep.md](SoundBeep.md) | 1bit BEEP (8253 PIT + 8255 PC0) |
| [SoundYm2151.md](SoundYm2151.md) | YM2151 (OPM) 拡張ボード仕様 |

## 周辺チップ / 入力 / ストレージ / ソフトウェア

| ファイル | 内容 |
|---|---|
| [Peripheral8255.md](Peripheral8255.md) | i8255 PPI |
| [PeripheralPrinter.md](PeripheralPrinter.md) | プリンタインターフェース |
| [IoSio.md](IoSio.md) | Z80 SIO (`F4h`-`F7h`) |
| [InputKeyboard.md](InputKeyboard.md) | キーボードマトリクス |
| [InputJoystick.md](InputJoystick.md) | ジョイスティック入力 |
| [StorageFdd.md](StorageFdd.md) | フロッピーディスク (MZ-1E05 / MB8876) |
| [StorageQuickDisk.md](StorageQuickDisk.md) | クイックディスク (QDF / MZT / SIO) |
| [StorageTapeCmt.md](StorageTapeCmt.md) | カセットテープ (CMT PWM / MZT) |
| [SoftwareBiosCall.md](SoftwareBiosCall.md) | モニタ BIOS コール |
| [SoftwareIplBoot.md](SoftwareIplBoot.md) | IPL ブートシーケンス |
| [SoftwareWorkArea.md](SoftwareWorkArea.md) | モニタワークエリア |
