# サウンド拡張機能 — 実機に存在しない追加機能

> **注**: このファイルに記載する機能は、実機の MZ-1500 には存在しない
> エミュレーター独自の追加機能。**どちらも既定は OFF** で、何も設定しなければ
> 本来の MZ-1500 の音のまま。実機準拠のサウンド実装は [Sound.md](Sound.md)、
> 実機に存在しない追加ハードウェア (YM2151 ボード) は [Ym2151.md](Ym2151.md)、
> 音量・パン設定と DCSG チャンネルモニターは [SoundMonitor.md](SoundMonitor.md) を参照。

## DCSG 波形メモリ音源 (WavetableDcsg、2026/11/08 追加)

**既定は OFF** (`machine.DcsgWavetableEnabled = false`)。OFF のときは従来どおり
`Sn76489An` (矩形波フリップフロップ) が使われ、**何もしなければ本来の MZ-1500 の音**。
有効化するとトーン 3ch が「32bit 位相アキュムレータ + 32 サンプル波形テーブル」に置き換わる
(SCC / ナムコ波形メモリ風のモダンな音になる)。ノイズ ch (LFSR) は従来と完全同一で、
ゲームの SE やドラムパートは壊れない。

| 項目 | 内容 |
|---|---|
| 位相アキュムレータ | 32bit (2^32 で wrap、整数演算なので誤差が蓄積しない)。上位 5bit → テーブル index、次の 15bit → 補間係数 |
| 波形テーブル | 32 サンプルの `sbyte` (-128..127) 固定配列。`DcsgWaveformTable` にハードコード |
| 再生 | 隣接サンプルの**線形補間** (エイリアス低減)、振幅 = 減衰テーブル値 × table/128 |
| 周波数 | **stock DCSG と同一式** `clock / (32 × divider)` — 既存ソフトは音程が変わらない |
| 波形選択 | `DcsgWaveform`: `Square` (レトロ相当 ±127 矩形) / `RoundedSaw` (既定、角の丸いノコギリ) / `PulseTriangle` (37.5% パルス + 三角ミックス、DC 完全除去) / `PulseStack` (異なるデューティ比の矩形 5 つを積み重ねた階段波形、最も倍音が多い) |
| チャンネル別指定 | `WavetableDcsg.SetWaveform(channel, waveform)` (0-2 個別)。Machine 経由では全体一括 (`machine.DcsgWaveform`) |
| 切替 | `machine.DcsgWavetableEnabled` を ON にすると `Sn76489An` ↔ `WavetableDcsg` をミキサーが差し替える。**`CopyStateFrom` でレジスタ・チャンネル状態・位相を引き継ぐため演奏中でも切替可**。I/O ポート (E9h/F2h/F3h) はアクティブチップへ届く (`PsgPorts` はデリゲートでアクティブチップを解決) |
| ノイズ | stock と同一の LFSR + エッジ補間ロジック (bit 単位で一致することをテストで保証) |

設定場所:
- **GUI**: `PC > 詳細設定 (Settings)... > サウンド`（または `Sound > 音量・パン・詳細設定...`）の「DCSG sound style」(Wavetable トグル + 波形コンボボックス)、および `Sound > DCSG (PSG) 音色スタイル`。
  settings.json (`dcsgWavetableEnabled` / `dcsgWaveform`) に永続化され起動時に自動適用される
- **CLI**: `--wavetable [square|saw|pulse|stack]` (既定 saw)

## アルゴリズミック・リバーブ (AlgorithmicReverb、2026/11/08 追加)

**既定は OFF** (`machine.ReverbEnabled = false`)。有効化すると **全音源 (DCSG × 2 + BEEP +
YM2151) をミックスしたマスター信号**に空間系リバーブがかかる。VST 等の外部プラグインは
使わず、`float[]` リングバッファのみの IIR 構成 (畳み込み不使用、1 サンプルあたり
数十回の積算で実時間動作)。

パイプライン (Schroeder / Freeverb トポロジー):

1. **Pre-Delay** (既定 30ms、0-100ms 可): 単一のステレオ リングバッファ。原音の鋭い
   アタックが鳴った「後」に残響が始まり、音が濁るのを防ぐ
2. **Comb Filter × 5 基** (並列): 遅延は**素数ミリ秒** 29 / 31 / 37 / 41 / 43ms。
   フィードバック = Room Size (0-1 → 0.55-0.95、常時安定)。フィードバックループ内に
   1 次 LPF (**Damping** 0-1) があり高音を吸音する。bank 出力は feedback で正規化するため
   共振利得が Room Size によらずほぼ一定 (発散しない)
3. **All-pass Filter × 3 基** (直列): 素数ミリ秒 5 / 7 / 11ms、係数 0.5。残響をモワッと
   拡散 (Diffusion) させる
4. **Mix**: `out = Dry × 入力 + Wet × 残響`。Wet 0-1 (既定 0.35)、Dry 0-1 (既定 1.0)
5. **ステレオ・ワイド化**: 右チャンネルのコム / オールパス遅延を ~0.5ms (sampleRate/2000)
   ずらし、広がりのあるステレオ空間を作る

- 配線: `SoundSystem.AddEffect(reverb)` でマスターに登録。エフェクトはミックス後
  (float -1..1 化後) にインプレース処理され、リングバッファ書き込み時に ±1 に clamp される。
  `ISoundEffect` インターフェースで一般化 (将来のエフェクト追加ポイント)
- パラメータはすべて `volatile float` で、演奏中でも UI スレッドから即時変更可
  (`machine.SetReverbMix / SetReverbRoomSize / SetReverbDamping / SetReverbPreDelay`)
- `machine.Reverb` プロパティで `AlgorithmicReverb` インスタンスに直接アクセスも可能
- machine.Reset() で残響バッファもクリアされる (`SoundSystem.Reset` が effect.Reset を呼ぶ)

設定場所:
- **GUI**: `PC > 詳細設定 (Settings)... > サウンド`（または `Sound > 音量・パン・詳細設定...`）の「Reverb」(Enable + Wet / Room size / Damping スライダー)、および `Sound > マスターリバーブ (残響効果)`。
  settings.json (`reverbEnabled` / `reverbWet` / `reverbRoomSize` / `reverbDamping`) に
  永続化され起動時に自動適用される
- **CLI**: `--reverb` (Wet 35% / Room 70% / Damping 20% で ON)

## 検証

- xUnit 33 件追加 (計 221 件合格)
  - `WavetableDcsgTests`: 周波数が stock DCSG と同一 (divider 254 → 約 440Hz) /
    波形テーブルの範囲・極性・DC フリー / 波形別の出力差 / **ノイズが stock と bit 単位で一致** /
    `CopyStateFrom` で位相連続 / ゲイン / メーター
  - `AlgorithmicReverbTests`: Dry パススルー (bit 一致) / Pre-delay 内は wet 0 /
    インパルス応答の減衰 / room size 1 + damping 0 でも有限値 (発散なし) /
    L≠R のステレオ tail / Room Size で残響長が伸びる / Reset で tail クリア
  - `MachineWavetableReverbTests`: 既定で両機能 OFF / 切替時にレジスタ保持 /
    ポート書き込みが新チップに届く / **トーン停止後にリバーブ tail が残る** (E2E)
  - `SoundSystemTests`: エフェクトがマスター出力に反映される / 無効時は完全バイパス (bit 一致)
- CLI E2E: `--soundtest --wav` で stock と `--wavetable saw --reverb` を出力比較 —
  stock は tail 完全無音 (peak 0.72)、wavetable+reverb は音停止後の tail 0.032 を確認
