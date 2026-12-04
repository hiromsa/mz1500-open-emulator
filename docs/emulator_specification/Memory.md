# メモリ (Memory) 設計メモ

承認日: 2026/08/30 (M1 実装に伴い確定)

## クラス構成
| クラス | 役割 |
|---|---|
| `Mz1500.Core.Memory.Mz1500Memory` | 全メモリ (RAM/ROM/VRAM/PCG) とバンク切替状態 |
| `Mz1500.Core.Memory.MemoryBankFlags` | バンクマッピングフラグ (MonitorLow/MonitorHigh/Pcg) |
| `Mz1500.Core.Memory.Z80MemoryBus` | Z80dotNet の IMemory 実装。MMIO (E000-E00F) をディスパッチ |
| `Mz1500.Core.Io.IoPortBus` | Z80 I/O ポート空間 (256B)。IIoPortDevice 登録型ディスパッチ |

## メモリ構成 (M1 時点)
- メイン RAM 64KB (`ram[0x10000]`)
- IPL ROM 4KB (`iplRom[0x1000]`、未ロード時 FFh 埋め)
- EXT ROM 8KB (`extRom[0x2000]`、6KB イメージは E800h 相当 (先頭 2KB を FFh) でロード)
- FONT ROM 4KB (`fontRom[0x1000]`、512キャラクタ)
- テキスト VRAM 4KB (`vram[0x1000]`)
- PCG RAM 24KB (`pcgRam[0x6000]`、B/R/G 各 8KB プレーン)

## バンク切替 (OUT E0h-E6h)
Common Source Code Project (`memory.cpp`) 準拠:

| ポート | 動作 |
|---|---|
| E0h | 0000-0FFF を RAM へ (MonitorLow クリア) |
| E1h | D000-FFFF を RAM へ (MonitorHigh クリア) |
| E2h | 0000-0FFF を IPL ROM へ (MonitorLow セット) |
| E3h | D000-FFFF を VRAM/EXT へ (MonitorHigh セット) |
| E4h | E2h+E3h と同じマッピング + PCG 解除 (辞書ROMモード相当) |
| E5h | PCG モード ON。データ下位2ビットでプレーン選択 (1=B, 2=R, 3=G、0=FONT ROM 読み出し) |
| E6h | PCG モード OFF |

- リセット直後: MonitorLow | MonitorHigh (IPL が 0000 番地から実行される)
- PCG マッピング時: 選択プレーン 8KB が D000-EFFF に、F000-FFFF は読み出し FFh
- 書き込みは ROM 領域で破棄 (dmy 扱い)

## メモリマップド I/O (E000-E00F、MonitorHigh かつ非 PCG 時のみ有効)
| アドレス | デバイス |
|---|---|
| E000-E003 | 8255 PPI (`Io.I8255`) |
| E004-E007 | 8253 PIT (`Io.I8253`) |
| E008 (R) | H-BLANK (bit7) / tempo (bit0) / ジョイスティック (`Io.VideoStatusPort`) |
| E008 (W) | bit0 = 8253 ch0 GATE 入力 (BEEP の ON/OFF、参照 memory.cpp SIG_I8253_GATE_0)。ソフトは音を止めるときカウンタをゲート OFF する (OUT0 が High 固定 = 無音)。bit7 = YM2151 アドレス (未実装) |
| E009-E00F | 未実装 (読み出し FFh) |

注意: PCG バンク時は E000-E00F も PCG RAM としてアクセスされる (参照実装準拠)。

## Z80 ポート (OUT/IN)
| ポート | デバイス | 実装 |
|---|---|---|
| 08-09 (0708-0709) | YM2151 (OPM) | `Ym2151Ports` → `Sound.Ym2151` (オプション、既定 ON / 設定可) |
| D8-DF | FDC (MZ-1E05 / MB8876) | `Storage.FloppyDiskInterface` (`Enabled` で着脱切替可) |
| E0-E6 | バンク切替 | `Mz1500Machine.MemoryBankPorts` → `Mz1500Memory` |
| E9 | PSG デュアル出力 | `Sound.PsgPorts` → 両 `Sn76489An` / `WavetableDcsg` |
| EA-EB | MZ-1R18 (64KB RAM ファイル) | `Memory.RamFileBoard` |
| F0 | PCG/テキスト優先度 | `Video.TextScreen` |
| F1 | カラーパレット | `Video.TextScreen` |
| F2/F3 | PSG L/R | `Sound.PsgPorts` → L/R `Sn76489An` / `WavetableDcsg` |
| F4-F7 | Z80 SIO (QD) | `Io.Z80Sio` → `Storage.QuickDisk` |
| F8-FA | MZ-1R12 (32KB CMOS RAM) | `Memory.CmosRamBoard` (`Enabled` で着脱切替可) |
| FC-FF | Z80 PIO | `Io.Z80Pio` |

## 拡張メモリボード
- **MZ-1R12 (`Memory.CmosRamBoard`)**: 32KB バッテリーバックアップ CMOS RAM (ポート `F8h` 読込でカウンタリセット、`F8h`/`F9h` 書込で上位7bit/下位8bit設定、`F9h` 読込・`FAh` 書込で自動インクリメント)。設定で有効/無効およびクリア可能。
- **MZ-1R18 (`Memory.RamFileBoard`)**: 64KB RAM ファイルボード (ポート `EBh` で `B` レジスタ上位 + データ下位により16bitアドレス設定、`EAh` 読み書きで自動インクリメント)。

## 既知の制限 / 今後
- 辞書 ROM (MZ-1R23) 等のオプションは将来対応
