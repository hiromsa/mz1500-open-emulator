# サウンド設計メモ (実機準拠)

承認日: 2026/08/30 (M2 実装に伴い確定)

> **注**: このファイルは**実機の MZ-1500 に存在するサウンド機能**の仕様。
> 実機に存在しない追加機能 (YM2151 ボード / DCSG 波形メモリ音源 / アルゴリズミック・
> リバーブ / 音量・パン設定 / チャンネルモニター) は「[エミュ独自の追加機能](#エミュ独自の追加機能-実機に存在しない)」の章を参照。

## MZ-1500 のサウンド構成 (参照実装準拠)

| 音源 | チップ | 接続 | 出力チャネル |
|---|---|---|---|
| PSG 1 (左) | SN76489AN | ポート F2h (W) | 左 |
| PSG 2 (右) | SN76489AN | ポート F3h (W) | 右 |
| PSG 両方 | (上記2基へ同時書込) | ポート E9h (W) | 左+右 |
| BEEP | 8253 PIT ch0 → AND(8255 PC0) → 1bit | MMIO E004h-E007h | 左+右 |

- PSG クロック: CPU と同じ 3.579545 MHz。音量テーブル: 最大 8000、減衰 1step = -2dB (15=無音)
- 8253 ch0 入力クロック: PHI/16 = **CPU/4 = 894,886.25 Hz** (NTSC)
- BEEP マスク: 8255 ポート C bit0 (PC0) で 8253 ch0 出力を AND ゲート。
  PC0=0 でミュート、PC0=1 で通過。**参照実装 (CSP) では PSG 側はこのゲートの対象外**
  (実機の内蔵スピーカーは全音源をミキシングするが、CSP は BEEP のみゲートしている。
  本実装も CSP 準拠とし、PSG は常時ミキシング)

## エミュ独自の追加機能 (実機に存在しない)

実機の MZ-1500 に存在しないサウンド関連の追加機能は、実機準拠の仕様と混在させないため
以下の個別ファイルに分離している。**すべて既定は OFF / ユーザーが設定した場合のみ有効**:

| 機能 | ファイル | 内容 |
|---|---|---|
| YM2151 (OPM) ボード | [Ym2151.md](Ym2151.md) | 実機非搭載の FM 音源ボード (ユーザー改変 CSP ビルド由来)。ポート 0708h/0709h |
| DCSG 波形メモリ音源 | [SoundEnhancements.md](SoundEnhancements.md) | トーン 3ch を 32bit 位相アキュムレータ + 32 サンプル波形テーブルに置換 (SCC 風) |
| アルゴリズミック・リバーブ | [SoundEnhancements.md](SoundEnhancements.md) | 全音源マスターに掛かる Schroeder / Freeverb 型リバーブ (Pre-delay + コム 5 基 + オールパス 3 基) |
| 音量・パン設定 / DCSG チャンネルモニター | [SoundMonitor.md](SoundMonitor.md) | ミックス設定とサウンドドライバー開発用のモニター UI |

## クラス構成 (Mz1500.Core\Sound\)

- `ISoundChip`: 音源チップ抽象化インターフェース (Name / Reset / Initialize / Mix)。
  **音源差し替え要件 (PSG→SCC 等) に対応する差し替えポイント**
- `DcsgChipBase`: DCSG 共通コア (2026/11/08 抽出)。ラッチプロトコル / 減衰テーブル /
  ノイズ LFSR / モニター機能 (チャンネルミュート・メーター) / ゲインを保持し、
  トーン生成だけを派生クラスに委ねる。`CopyStateFrom` でチップ状態を丸ごと
  複製できる (レトロ ↔ 波形メモリ切替時に演奏を止めないための仕組み。
  波形メモリ版 `WavetableDcsg` は [SoundEnhancements.md](SoundEnhancements.md) 参照)
- `Sn76489An`: SN76489AN (CSP sn76489an.cpp 移植)。**既定のチップ**。矩形波フリップフロップ。
  - ラッチプロトコル (bit7=1: コマンド / bit7=0: 周波数第2バイト)、10bit 分周器 (0→0x400)
  - ノイズ: 15bit LFSR (17bit 空間、FB=0x10000、タップ bit4/bit8)、rate3 は ch2 分周器追従
  - Mix: 1サンプル = diff (1/16 クロック单位) ずつ位相を進め、エッジ補間を実施
- `Pcm1Bit`: BEEP (1bit PCM)。**T状態精度のデューティ比積算**により矩形波を正確に合成。
  信号が2フレーム以上変化しない場合は DC オフセット抑制のためフェードアウト (CSP pcm1bit.cpp 準拠)。
  さらに出力段に **1次ハイパス (DC ブロッカー、fc=10Hz、`dcCutHz` で変更可)** を通す (2026/09/02 追加)。
  実機のスピーカーアンプは AC 結合で DC を通さないが、CSP 準拠のロジックだけでは音の停止時
  (8253 GATE OFF → OUT0 が High 固定 / PC0 マスク → Low 固定) にフルスケールの DC ステップが
  約 200ms の尾付きで出力され、発音のたびにプチノイズとして聞こえるため、これを実機挙動に
  合わせて除去する。**fc は低く保つこと**: カットオフをトーン周期に近づけると矩形波の平坦部が
  毎サンプル `2π·fc/fs × 振幅` ずつ変調され「ざらつき」として聞こえる
  (fc=100Hz で ripple 105/8000、fc=10Hz で 10/8000)。停止時の放電過渡は fc=10Hz では
  16ms 時定数の約 10Hz 帯パルスとなりスピーカーでは再生されない。
  また **1次ローパス (`speakerLpfHz`、既定 2.5kHz)** も実機スピーカーの帯域模倣として有効化
  (2026/09/02 追加): 窓デューティ積算では分数位置のエッジが 1 サンプルの中間値として現れ、
  その 1 サンプル段差 (フルスケールエッジの隣に 5-6k のジャンプ) が「ビリビリ」として聞こえる。
  LPF はこの遷移を実機同様に数サンプルへ分散する (CSP の PCM1BIT にも過去 LPF サポートの実績あり)
- `PsgPorts`: E9h/F2h/F3h の IIoPortDevice (E9h は両 PSG へ同時書込)
- `SoundMixer`: 全チップの加算ミキシング (int 積算 → クリップ)
- `SoundSystem`: T状態 → サンプル数スケジューリングとリングバッファ (2秒分、48kHz ステレオ float)。
  `AdvanceTo(tState)` をマシンがスキャンライン末尾で呼ぶ (スキャンライン粒度更新)。
  バッファフル時はドロップ (ブロックしない)。`Read(Span<float>)` は再生側スレッドから呼ばれる

## T状態とサンプルの同期

- `tStatesPerSample = CpuClockHz / SampleRate`。サンプル k は [k×tps, (k+1)×tps) をカバー
- SoundSystem は `floor(t / tps)` で完全サンプル数を数える (誤差蓄積なし)
- Pcm1Bit は自身の `samplesRendered` で同一の窓位置を自己管理 (同一式・同一演算で一致)
- 8253 は `AdvanceTo` で1パルスずつカウントし、出力エッジの T状態タイムスタンプを
  OutputChanged イベントで通知 → BEEP 積算に反映 (パルス粒度 = 4T状態)

## I8253 カウント動作 (M2 で追加、2026/09/02 に CSP 完全準拠へ改修)

- モード 0/1/2/3/4/5 の出力生成を CSP i8253.cpp 準拠で実装
- カウント書込はアクセスモードのバイト列 (LSB/MSB/LSB+MSB) 完了時に適用。
  モード 0/4 は常時再始動、モード 2/3 は未始動時のみ始動 (動作中はリロード時に新値採用)、
  モード 1/5 は GATE トリガ待ち
- **クロック供給**:
  - ch0 は定数クロック (CPU/4) を `AdvanceTo` で供給
  - ch1/ch2 は**レベル駆動** `WriteClockLine(ch, level, tState)`: 立下りエッジ (High→Low)
    で 1 カウント。ch1 は BLANK 反転線 (各ライン clock 160 で L / 220 で H、
    参照 memory.cpp BLANK_CLK_S/E)。ch2 は OUT1 を直結 (`Mz1500Machine.OnPitOutputChanged`)
- **クロック飲み込み (delay)**: カウント書込・GATE 立ち上がりの後、count_reg のカウンタへの
  ロードは最初の入力クロックで行われる。書込時は `delay = prev_in ? 2 : 1`
  (prev_in = クロック入力線の現在レベル)。ROPOKO (ch1=392 / ch2=1 再武装) は
  OUT1 立下り直後の再武装で prev_in=false → delay=1 → **INT 20Hz** (CSP 実測と一致)。
  PACMAN ジングル (ch2 再武装時 OUT1=High) は delay=2
- **terminal count の状態変更順序**: モード 0/1/4/5 の終端で `Started=false / Count=0x10000`
  を OUT 立ち上げ (イベント発火) の**前**に実行する。イベント経由で同期的に走る割り込み
  ハンドラの再武装 (Started=true, delay 設定) を上書きしないため
  (CSP では割り込み受理が命令境界のため input_clock 完了後に再武装されるため同等)
- **GATE**: ch0 GATE は **E008h 書込み bit0** で制御 (メモリマップド I/O)。
  ソフトは BEEP を止めるとき GATE=0 を書き、OUT0 が High 固定 (直流) になって無音になる
  (PC0 サウンドゲートはマスク用で別経路)。ch1/ch2 GATE は High 固定。
  `SetGate` API は CSP input_gate 準拠 (H→L で停止+モード 2/3 は OUT High、
  L→H で delay=1 設定して再始動)

## Mz1500.Audio (NAudio 統合)

- `SoundSystemSampleProvider`: ISampleProvider 実装。NAudio 3.x は `Read(Span<float>)` 界面
- `MachineAudioOutput`: `NAudio.Wave.WaveOut` (NAudio 3.x で WaveOutEvent から改名) を使用。
  プロパティは `BufferMilliseconds` + `NumberOfBuffers` (旧 DesiredLatency は廃止)

## 検証方法

- `dotnet test` → サウンド関連の全テスト (PSG / 8253 / Pcm1Bit / SoundSystem / マシン統合に
  加え、2026/11/08 からは波形メモリ・リバーブ・音量パン・モニターも含む。2026/11/08 時点で
  221 件)。Pcm1Bit には DC ブロッカーとスピーカー LPF の回帰テストを含む (定常 DC の減衰 /
  矩形波の振幅維持 / トーン停止後 60ms の DC 残留 < 400 / 平坦部 ripple < 25)
- `dotnet run --project src\Mz1500.Cli -- --frames 180 --soundtest --wav out.wav --no-text`
  → Z80 テストプログラム (1200h にポーク) が PSG 左右異音 (A4/C5)、BEEP 1kHz、
  ホワイトノイズを演奏し、WAV に出力される (ピーク振幅・L/R 分離を確認済み)。
  BEEP 停止後の 5ms 窓平均が ±1000 に即収束することで DC ブロッカーの効きを確認できる
  (修正前は -8700 から約 200ms かけて減衰する DC の尾が残った)

## 今後の課題

- **BEEP 音質の微細な残件 (優先度低、2026/09/02 時点でユーザー許容)**
  - 経過: CSP 準拠の 1bit PCM 出力の「発音のたびのプチノイズ (停止時 DC ステップ)」を
    DC ブロッカー (fc=10Hz) で解消。続く「ざらつき」(DC ブロッカーが矩形波平坦部を変調、
    fc=100Hz で ripple 105) も fc=10Hz で解消。最後に「ビリビリ」(分数位置エッジが
    1 サンプルの中間値として現れ前後 1 サンプルに 5400-6300 の段差) をスピーカー LPF
    (2500Hz) で丸め、最大瞬間差分 11996→4476 (1/2.7) まで低減したが、実聴では
    わずかなざらつきが残る
  - 改善案 (実施する場合はこの順で検討):
    1. `speakerLpfHz` を 2000Hz まで下げる (1 行変更。高域トーン 2kHz が -3dB 超になるトレードオフ)
    2. LPF を 2 次 (12dB/oct) 化する (基本波への影響を保ったままエッジ丸めを強化、実装 10 行程度)
    3. エッジ表現方式の変更: サブサンプル補間 (ポリフェーズ) によるリサンプリング、
       または PSG (Sn76489An) 方式の位相アキュムレータでエッジをサンプル位置精度で
       合成する (音質最良だが実装規模が大きい)
  - 検証手段: IPL 起動 WAV (`--frames 150 --wav ipl.wav --no-text`) の BEEP 区間
    (579-703ms, 884Hz) のゼロクロス間隔/サンプル間差分分析。
    段差の指標: トーンエッジ (>12000) と 1500-12000 の中間段差の数と最大値
  - 関連回帰テスト: `Pcm1BitTests.SquareTone_KeepsFlatPlateausWithoutRipple` (ripple < 25)
- 8253 OUT0 → Z80 PIO PA4 (タイマー割り込み) は PIO 実装時に接続
- YM2151 (OPM) は実装済み (2026/09/02、[Ym2151.md](Ym2151.md) 参照)。残課題:
  - `Ym2151.IrqChanged` を Z80 INT へ接続するオプション (参照実装は未接続、需要が出た場合)
  - YM2151 ON/OFF とクロックの設定保存 (GUI 設定ファイルは未実装、セッション限界)
- GUI (M4) で MachineAudioOutput を統合し、実時間ペースで RunFrame を駆動する (済)
