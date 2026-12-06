# サウンドモニターとミックス設定 — 実機に存在しないエミュ独自機能

> **注**: 実機の MZ-1500 には音量・パンの調整もチャンネルモニターの概念も存在せず、
> 実機のステレオ配線は DCSG 1 = 左 / DCSG 2 = 右の固定。以下はサウンドドライバー開発と
> 演奏の利便性のためのエミュレーター独自機能。実機準拠のサウンド実装は
> [Sound.md](Sound.md)、追加音源 / エフェクトは [SoundEnhancements.md](SoundEnhancements.md)
> と [Ym2151.md](Ym2151.md) を参照。

## 音量・パン設定 (2026/11/08 追加)

GUI の `PC > 詳細設定 (Settings)... > サウンド`（または `Sound > 音量・パン・詳細設定...`、settings.json に永続化、起動時に自動適用）で
音量を線形ゲイン (1.0 = フルレベル、0 = 無音) で設定する。スライダーは 0-100%:

| 項目 | 対象 | 実装 |
|---|---|---|
| Master | 全音源の合算出力 | `SoundSystem.MasterVolume` (volatile float、ring buffer への書込時に float スケール) |
| DCSG 1 / DCSG 2 | PSG (SN76489AN) 2 基 | `Sn76489An.LeftGain / RightGain` プロパティ (`Mz1500Machine.SetDcsgVolume(chipIndex, volume)` がチップ別に設定) |
| BEEP | 1bit PCM スピーカー | `Pcm1Bit.LeftGain / RightGain` (`SetBeepVolume`) |
| YM2151 | OPM ボード | `Ym2151.SetOutputVolume` が線形ゲイン (0.0〜1.0) を固定小数点スケールに変換し、`Mix()` 出力時に適用 |

### DCSG のパン (5 段階)

`AudioPan` 列挙 (Left / CenterLeft / Center / CenterRight / Right) をチップの
(LeftGain, RightGain) = 音量 × (1,0) / (1,0.5) / (1,1) / (0.5,1) / (0,1) に写像する
(`AudioPanGains.GetGains`)。`Mz1500Machine.SetDcsgPan(chipIndex, pan)` で設定。

- **既定は両チップとも Center ((1, 1) = 両側フル)** — ユーザー指定の既定値。実機の
  ステレオ配線 (DCSG 1 → 左チャネル、DCSG 2 → 右チャネル) を再現するには
  DCSG 1 = L、DCSG 2 = R に設定する
- Settings ダイアログではスナップ付きスライダー (-2..+2 の 5 目盛り、
  下に L ・ C ・ R のラベル) で入力する

- ゲインは各チップの出力加算時に掛かるため、チップ間のミキシング比率 (CSP 準拠の
  レベル関係) は変えずにバランスだけ調整できる
- 変更は `EmulatorRunner.Invoke` でエミュレーションスレッド上のマシンへ即時反映
  (演奏中のリアルタイム調整可)
- テスト: `SoundVolumeTests` (チップ別ゲイン / パン 5 段階のゲイン写像 / パン×音量の
  組合せ / リセットで設定保持) / `DcsgMonitorTests` (チャンネルミュート / Solo / レベル)

## DCSG チャンネルモニター (Solo / ON / Mute + レベルバー、2026/11/08 追加)

`Sound > サウンドモニター...`（または `Debug > サウンドモニター...`）で開く非モーダルウィンドウ。サウンドドライバー開発時の音のデバッグ用。

- 8 チャンネル (DCSG 1 / DCSG 2 × T1 / T2 / T3 / Noise) ごとに表示:
  - **スイッチ**: ON → SOLO → MUTE をクリックでサイクルするボタン (緑 / 琥珀 / 赤)。
    SOLO は**全チップ横断**で他のチャンネルを消す (例: DCSG 1 T1 だけを鳴らす)。
    状態は settings.json (`dcsgSwitches`、0 = on / 1 = solo / 2 = mute) に保存され、
    起動時に復元・適用される。`machine.Reset()` でも解除されない (モニター設定のため)
  - **レベルバー**: DCSG チップが Mix 中にチャンネルごとの出力ピーク (ユーザー設定の
    ゲイン適用前、最音量減衰段を 1.0 とする 0-1) を記録し、モニターが 30 Hz で
    ポーリングする。表示は「発音で最大 → 約 1 秒で減衰」のインジケーターで、
    音量値は参照しない。MUTE 中のチャンネルはバーも 0 になる
- Core 実装: `DcsgChipBase.SetChannelMuted / IsChannelMuted / GetChannelLevel`
  (レトロ / 波形メモリ両チップ共通)、
  `Mz1500Machine.SetDcsgChannelSwitch / GetDcsgChannelSwitch / IsDcsgChannelAudible /
  GetDcsgChannelLevels`。Solo の優先判定は Machine 側で両チップ 8 チャンネルに対して
  計算し、各チップへチャンネルミュートとして適用する
- テスト: `DcsgMonitorTests` (ミュートで無音 / チャンネル別の独立 / レベル追従 /
  リセットでミュート保持 / Solo・Mute の組合せ / 出力統合 / レベルスナップショット)
