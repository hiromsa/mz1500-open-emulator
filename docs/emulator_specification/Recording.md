# 録画機能 (FFmpeg MP4 録画)

MZ-1500 の画面 (320x200) とサウンド (48 kHz ステレオ) を **外部 ffmpeg.exe** へ
リアルタイム送信し、**MP4 (H.264 + AAC)** に録画する機能。

* 方式: 外部 ffmpeg.exe + リアルタイムパイプ方式 (ユーザー確認済み)
* 映像は色番号フレームを Gui 側でレンダリングした BGRA (素の 320x200、または
  CRT エフェクト込み + 録画解像度拡大 — 下記「録画解像度と画面エフェクト」)

## 実装構成 (`src\Mz1500.Core\Capture\`)

| クラス | 責務 |
|---|---|
| `FfmpegVideoRecorder` | 録画の本体: ffmpeg 起動、映像/音声の送信スレッド、停止処理、合成パス実行 |
| `FfmpegRecordingArguments` | ffmpeg コマンドライン構築 (録画パス / 合成パス) |
| `FfmpegLocator` | ffmpeg パス解決 (設定値 → PATH 探索、`ffmpeg.exe` と同階層の `ffprobe.exe` も同様) |
| `RecordingAudioTap` | 録音リングバッファ (エミュレーションスレッドが書き込み、WAV 書き出しスレッドが読む) |
| `RecordingFrameRenderer` (Gui) | 録画フレームのレンダリング: 画面エフェクト適用 (CRT Royale / Scale2x) と録画解像度への拡大 |
| `RecordingFrameConverter` | 色番号 (VRAM) → BGRA 変換と nearest 再サンプリング |
| `RecordingWavWriter` | 録音タップの内容を PCM16 ステレオ WAV に書き出す |

### データフロー

```
エミュレーションスレッド (EmulatorRunner.RunLoop)
  Machine.RunFrame()
    ├─ SoundSystem.AdvanceTo → PushSamples ──→ 再生リングバッファ (NAudio)
    │                    └─→ recordingTap.Write (録音タップへ複製)
    └─ FrameExecuted イベント (UI が登録)
         └─ RecordingFrameRenderer.Render(FrameBuffer, recordingPalette, target)
              ├─ CRT エフェクト ON かつ画面スタイル CrtRoyale:
              │    録画専用 CrtScreenRenderer で 320x200 にシェーダー描画 (オフスクリーン)
              ├─ CRT エフェクト ON かつ SmoothPixel: Scale2x (640x400)
              ├─ それ以外: パレット適用のみ (素の 320x200)
              └→ nearest 再サンプリングで録画解像度へ → BGRA
         └─ FfmpegVideoRecorder.SubmitFrame(renderedBgra)
              → チャネルへ (ffmpeg が遅れたら最古フレームを捨てる)

映像送信スレッド: チャネル → ffmpeg 標準入力 (rawvideo bgra 録画解像度)
                    → MP4 (H.264 veryfast CRF18) ← 一時ファイル <output>.m4v
WAV 書き出しスレッド: RecordingAudioTap.Drain → PCM16 WAV ← 一時ファイル <output>.wav

停止後の合成パス (UI スレッド): ffmpeg -i <m4v> -i <wav> -c:v copy -c:a aac
                                -b:a 192k -shortest <output.mp4>
  (映像は再エンコードせずコピーするため数秒で完了。合成後、一時ファイルは削除)
```

### スレッド設計

* `Start` / `StopAsync`: UI スレッド。Stop は映像送信スレッド join (5 秒タイムアウト →
  shutdown キャンセル + ffmpeg kill で待ちを解除) → ffmpeg 終了待ち (30 秒で
  タイムアウトして kill) → WAV 合成パス実行 (120 秒タイムアウト)
* `SubmitFrame`: エミュレーションスレッド (`EmulatorRunner.FrameExecuted`、
  Machine ロック内)。変換 1 回 + チャネル TryWrite のみで高速
* 映像送信と WAV 書き出しは**独立した 2 スレッド** (片方がブロックしても
  もう片方とエミュレーションは止まらない)
* 録画は常に実時間。送信が追いつかずチャネル (容量 8 フレーム) が満杯のときは
  最古フレームを捨てて現状維持 (`FramesDropped` でカウント、停止時にステータス表示)
* 録画中に ffmpeg が自力で終了したら `Exited` イベントで検知し State を Failed に
  更新 (UI の表示更新タイマーが検知してステータスバーにエラーを表示)

## ffmpeg コマンドライン

**録画パス (映像のみをライブで送信):**

```
ffmpeg -hide_banner -loglevel error -y
  -f rawvideo -use_wallclock_as_timestamps 1 -pixel_format bgra -video_size <recording width>x<height>
    -framerate 59.9401 -probesize 4096 -analyzeduration 0 -i -
  -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -f mp4
  <output>.m4v
```

**合成パス (停止後、1 回だけ実行):**

```
ffmpeg -hide_banner -loglevel error -y
  -i <output>.m4v -i <output>.wav
  -c:v copy -c:a aac -b:a 192k -shortest <output.mp4>
```

* 音声は録画中に `RecordingWavWriter` が PCM16 ステレオ WAV に書き出す
  (48 kHz、`SoundSystem` と同じサンプルレート)
* `-framerate` には実フレームレート `HardwareConstants.FramesPerSecond` (≒59.93) を
  使用 (60 としない)。30fps 選択時は 2 フレームに 1 個を送り `-framerate 29.97`
* 一時ファイルは出力ファイル名の拡張子を置換した名前
  (`xxx.mp4` → `xxx.m4v` / `xxx.wav`。`.mp4.wav` のような二重拡張子は避ける)

### 映像タイムスタンプと 2 プロセス方式の理由 (実測による)

1. **映像タイムスタンプは受信時刻** (`-use_wallclock_as_timestamps 1`):
   フレーム数基準の PTS では、映像と音声の到着ペースがわずかにでもズレると
   ffmpeg の demuxer/muxer が片方を律速し、音声データの欠落が蓄積して
   音と映像がズレた (実測: 89% の音声がドロップ)。受信時刻 PTS なら
   両ストリームのタイムラインが実時間に揃い、この問題が起きない
2. **音声をライブの ffmpeg に入力しない**: ffmpeg の demuxer は単一スレッドで
   両入力を交互に読むため、名前付きパイプで音声を同時送信すると
   映像 demux の進行に音声 demux が律速され、録音データが欠落した
   (`-thread_queue_size` 拡大でも解決せず)。音声を WAV ファイルに書き出して
   停止後に合成する構成にしたことでデッドロックが構造的に不可能になり、
   実測で映像/音声の長さ差が 10-13 ms 以内 (≒1 フレーム) に収まっている
3. ffmpeg が自力で終了した場合 (例: 出力先が無効で書き込めない) は `process.Exited`
   イベントで検知して録画を Failed にする。検知がないと sender が待ちのまま
   無限に待ち続けるため

## 映像・音声の同期

録画開始時に以下を UI スレッドから順に実行し、両ストリームの起点を揃える:

1. `audio.Stop()` (NAudio 停止、再生中の古い音を捨てる)
2. エミュレーションスレッド上で: `SoundSystem.ClearOutputBuffer()` →
   `recorder.Start(...)` → `SoundSystem.SetRecordingTap(tap)`
3. `audio.Start()`

以降の映像フレームと音声サンプルはどちらも「録画開始以降に生成されたもの」だけが
記録され、同一のエミュレーションタイムライン上にあるためズレない。ポーズ中は
フレーム/サンプルとも生成が止まるため、動画内では詰められて整合する。

映像のタイムスタンプはフレーム到着時刻 (実時間)、音声はサンプル数 (エミュ
タイムライン = 実時間) なので、合成ファイルでも両者は揃う
(統合テスト `AvSync_MeasuresStreamDurations` で実測: 差 10-13 ms)。

## 録画解像度と画面エフェクト

設定 (`録画・撮影` タブ) で録画解像度と画面エフェクトの反映を選べる
(`FfmpegScalePercent` / `FfmpegRecordCrtFilter`)。両方とも**録画開始時に確定**
され、録画中の設定変更は次の録画から反映される。

### 録画解像度 (`FfmpegScalePercent`)

100% ~ 400% を 50% 刻みで指定 (100% = 320x200、150% = 480x300、200% = 640x400、
250% = 800x500、300% = 960x600、350% = 1120x700、400% = 1280x800)。
出力は nearest 再サンプリングで拡大されるため、ドットのエッジはシャープなまま。

### 画面エフェクトの反映 (`FfmpegRecordCrtFilter`)

ON で録画開始したときの**画面スタイル (`Screen` メニューの ScreenFilterMode) を反映**:

| 画面スタイル | 録画への反映 |
|---|---|
| `CrtRoyale` | 録画専用 `CrtScreenRenderer` で 320x200 にシェーダー描画 (Phosphor Glow / スキャンライン / アパーチャーグリル / ビネット) → nearest 拡大 |
| `SmoothPixel` | Scale2x (640x400) → nearest 拡大 |
| `None` | 素の 320x200 → nearest 拡大 (OFF と同じ) |

OFF では常に素の 320x200 (拡大のみ)。色調 (ColorProfileMode) は両方で反映される。

### 実装上の注意 (負荷)

* CRT Royale シェーダーは SkiaSharp のオフスクリーン (CPU ラスタライザ) で
  **320x200 に描画してから nearest 拡大**する。録画解像度で直接描画すると
  400% で 60 ms/フレーム (エミュレーション全体がスローダウンして同期が壊れる)
  ため、描画は常にネイティブ解像度に固定している
  (実測: 320x200 で 4.5-5.3 ms/フレーム、400% でも合計 15 ms/フレーム)
* CRT Royale の表示用レンダリングとは**別インスタンス** (録画専用) を使い、
  GPU オブジェクトの競合を避けている
* シェーダーがコンパイルできない環境では素のフレームにフォールバックする

## 録画パレット

* 録画には **RawDigital / CrtPhosphor のカラープロファイルを適用した表示用パレット**
  を使用 (画面表示と同じ色で録画される)
* UI は `ComposePaletteLookup` で合成パレットを更新する際、エミュレーション
  スレッドから読めるよう `volatile uint[]` の参照スワップでスナップショットを渡す
  (配列を書き換えないことでデータ競合を回避)

## 制限事項 / 将来対応

* CRT エフェクト込み録画は実装済み (上記「録画解像度と画面エフェクト」)。
  CRT Royale は CPU ラスタライザで 320x200 に描画したものを拡大する簡易方式のため、
  アパーチャーグリルの周期は拡大率に応じて粗くなる (表示の GPU シェーダーと
  厳密には一致しない)
* エンコーダは libx264 固定。LGPL ビルド (libx264 非搭載) の ffmpeg では
  録画開始時にエラーとなる (stderr の内容をステータスバーに表示)
* `loglevel error` のため ffmpeg の詳細ログは保存しない (エラー時のみ例外に添付)
* 停止時に合成パス (数秒) が必要なため、停止から保存完了までわずかな待ちがある
  (ステータスバーに「Recording saved: ...」が表示されたら使用可能)

## テスト (`tests\Mz1500.Core.Tests\Capture\`)

| ファイル | 内容 |
|---|---|
| `FfmpegRecordingArgumentsTests` | 引数構築 (映像入力・wallclock PTS・エンコーダ・合成パス・出力パス) |
| `FfmpegLocatorTests` | パス解決 (設定値 / PATH 探索 / 不在時例外) |
| `RecordingAudioTapTests` | リングバッファ (書き込み/分割読み出し/ラップアラウンド/溢れドロップ/Close) |
| `RecordingFrameConverterTests` | BGRA 変換 (バイト順・マスク・フルフレーム・サイズ検証) |
| `SoundSystemRecordingTapTests` | SoundSystem のタップ複製・音量適用・解除・バッファクリア |
| `FfmpegVideoRecorderTests` | 単体 (frameSkip 計算・実行ファイル不在・Start 前の SubmitFrame) |
| `FfmpegVideoRecorderIntegrationTests` | 実 ffmpeg による MP4 生成 (60/30fps・異常系・**A/V 同期実測**)。ffmpeg 未導入環境ではスキップ |
