# GUI (Avalonia) 設計

M4 マイルストーン。Avalonia 12.1 デスクトップアプリ。

## ステータス
**実装完了 (2026/08/31)**。基本操作 (起動/表示/キー入力/QD・テープ挿入/リセット/音声) が動作。

## 構成 (Mz1500.Gui)
| クラス | 責務 |
|---|---|
| `EmulatorRunner` | 専用スレッドでマシンを 59.94fps で駆動 (Stopwatch ペーシング)。0.25 秒以上遅延したら再同期 (巻き戻し補追いなし)。`Post`/`Invoke` で UI スレッドからエミュレーションスレッド上でアクション実行 (メディア挿入・リセット等の競合防止)。`FrameVersion` をフレーム完了ごとにインクリメント |
| `MainWindow` (+axaml) | 画面表示・キー入力・メニュー。8ms の DispatcherTimer で `FrameVersion` をポーリングし、変更があればフレームバッファを 2x ビットマップへ展開 |
| `KeyMap` | Avalonia `Key` (+KeySymbol) → キーボードマトリクスの Windows VK コード変換 |
| `RecentFileHistory` | QD / FD1 / FD2 メニュー用の直近挿入イメージ履歴 (最大 10 件、重複は先頭移動で統合)。`%APPDATA%\Mz1500Emulator\recent_qd.json` / `recent_fd1.json` / `recent_fd2.json` に JSON 保存し、起動時に復元する |

*   画面: `ScreenControl` が 320x200 色番号フレームバッファ + F1h パレット合成色 (0xAARRGGBB) を
    受け取り、**コントロールのデバイスピクセルサイズに最近傍 (Dot by Dot) 拡大**して
    WriteableBitmap へ書き込む (任意倍率・任意 DPI でピクセルシャープ。
    Avalonia 12 は nearest neighbor スケーリング指定が不可のため自前実装)。
    **画面スタイル (ScreenFilterMode) と色調 (ColorProfileMode) の切り替えに対応
    (2026/11/08、詳細は [ScreenEffects.md](ScreenEffects.md))**:
    None (従来の Dot by Dot) / SmoothPixel (Scale2x/EPX 角丸、CPU) /
    CrtRoyale (CRT シェーダー、SkiaSharp SKRuntimeEffect + ICustomDrawOperation)、
    色調は RawDigital / CrtPhosphor の 8 色 LUT 切替
*   アスペクト: Square Pixels (1:1、規定) / CRT 4:3 (実機の CRT 見た目) / Free Stretch。
    Snap to Integer Scale ON で 1:1 時に整数倍へスナップ
*   キー入力: ウィンドウの KeyDown/KeyUp を Tunnel で捕捉 → `runner.Post` でマシンへ。
    F12 = リセット (マシンへは渡らない)
*   音声: `MachineAudioOutput` (NAudio WaveOut)。デバイスなしでも起動できるよう try/catch
*   起動時: 実行ファイルから上位へ `romsample` を検索し自動ロード。
    **メディアは挿入なしで起動** (モニタ/IPL が立ち上がる。`qdfsample` の自動挿入は廃止、
    2026/08/31)。
    **起動引数に .qdf / .mzt / .q20 を渡すと挿入して自動ブート** (2026/09/02、
    `MainWindow.FindMediaPathArgument` → `BootMedia`)。
    **ドラッグ&ドロップは挿入のみ (リセットなし)** — 実機同様のディスク差し替え
    (PCG ロード済みの状態から別ディスクへ) に対応
*   メニュー:
    **PC** (一時停止/再開, 本体リセット, ROM フォルダを選択, 詳細設定..., バージョン情報..., 終了) /
    **Device** (接続拡張デバイス・YM2151 等の ON/OFF) /
    **FD** (Drive 1 / Drive 2: Insert, Eject, Write Protected, Select Bank (マルチバンク時), Recent Files 10 件 / Create Blank 2D・2DD Disk / Bootable .D88 変換) /
    **QD** (Insert, ライブラリからセット..., ライブラリ管理..., Eject, Write Protected, 挿入履歴 10 件, 空ディスク作成) /
    **Tape** (Insert, ライブラリからセット..., ライブラリ管理..., Eject, Rewind, Record 等) /
    **Input** (特殊キー割り当て & ヘルプ..., ソフトウェアキーボード..., ゲームコントローラー / MZ-1X03 設定) /
    **Sound** (サウンドモニター..., DCSG 音色スタイル, マスターリバーブ, 音量・パン・詳細設定...) /
    **Screen** (100%〜800%, Fullscreen, Aspect 3種, 整数倍スナップ, Screen Style 3種, Color Profile 2種) /
    **Capture** (スクリーンショット保存/コピー, MP4 録画) /
    **State** (クイックセーブ/ロード, 巻き戻し/やり直し) /
    **Debug** (統合デバッガ..., サウンドモニター..., 一時停止/再開, 1フレーム進める)
    ※QD / FD の履歴サブメニューはファイル選択時にメニューを自動で閉じる。
*   **FD メニュー (2026/12/02)**: Drive 1 (FD1) / Drive 2 (FD2) の 2 ドライブに対応。
    `.d88` / `.d77` / `.d8e` / `.1dd`（マルチバンク D88 のバンク切替対応）および `.2d` ほか
    標準ベタイメージの挿入・取り出し・ライトプロテクト切替・空 2D/2DD ディスク (.d88) 作成が可能。
    Eject 時またはウィンドウ終了時に変更内容をイメージへ書き戻す。
    さらに `Convert .MZT / .QDF to Bootable .D88...` から、単一マシン語プログラム (attribute `0x01`、
    ロード範囲 `1200h`〜`CDFFh`) を含む `.mzt` / `.qdf` / `.q20` / `.mzf` / `.m12` を `IPLPRO`
    ブート可能な 2D `.d88` へ変換して保存できる（マルチファイル構成や非マシン語、アドレス範囲外、
    実行時追加ロードが必要なプログラムは非対応として案内ダイアログを表示）。
    ウィンドウへのドラッグ＆ドロップや起動引数での FD1 挿入（起動引数時は自動ブート）にも対応。
    ステータスバー右端に **FD1 / FD2 アクセスランプ** を表示（アクセス検出で 300ms 点灯）。
*   **QD / Tape ライブラリ (`MediaLibraryWindow` / `LibraryManagerWindow`, 2026/12/06)**:
    `QD` / `Tape` メニュー（または `Ctrl+L`）から開く非モーダルライブラリ機能。
    設定で指定した保存先フォルダ（既定 `%APPDATA%\Mz1500Emulator\library`）へ、追加・ドロップしたフォルダや `.zip`・個別メディア（`.qdf` / `.q20` / `.mzt` / `.mzf` / `.m12`）を非同期でコピー／展開して取り込み、カタログ情報を `%APPDATA%\Mz1500Emulator\library.json` に永続化する。
    選択画面・管理画面ともに `ListBox` 仮想化 (`VirtualizingStackPanel`) と存在キャッシュにより大量タイトルでも高速に絞り込み・表示でき、A面・B面や複数ディスク（`Disk 1/2`、`Program/Data` 等）を自動グルーピング（手動での統合・分離・ラベル変更も可）。
    選択時はゲームを中断しないようリセットなしでセットしてライブラリ選択画面を自動で閉じ、`.mzt` は呼び出し元メニュー（`QD` / `Tape`）やヘッダ指定に応じて QD / Tape どちらへもセット可能。グルーピングされたタイトルを選択した場合は、`QD` メニュー内にそのグループのメディア一覧（ラジオ選択）を追加し、画面を開き直さずにディスク・面の切り替えを行える。
*   **QD メニュー (2026/09/02)**: File から独立。Insert はファイル選択ダイアログ、Eject は
    取り出し (`CloseDisk`、書き込みがあればイメージへ書き戻し)。区切り線の下に直近挿入
    イメージの履歴 10 件を表示し、**選択するとそのまま挿入**できる。
    現在挿入中のイメージにはチェック (Radio)、ファイルが見つからない項目は無効表示、
    アクセスキーは 1〜9, 0 (10 番目)、フルパスはツールチップに表示。
    履歴は `RecentFileHistory` が永続化する。
    **挿入 → Q キー / F12 リセットでの起動手順は [BootWorkflow.md](BootWorkflow.md) 参照**。
    **ウィンドウへのドラッグ&ドロップでディスク差し替え (挿入のみ、リセットなし)** も可
    (2026/09/02。PCG ロード済みの 2 枚運用に対応)
*   **設定ダイアログ (2026/11/08)**: PC > 詳細設定 (Settings)... (`Ctrl+,`) で非モーダルウィンドウ
    (既に開いていれば前面化) を表示:
    *   **Volume**: Master / DCSG 1 / DCSG 2 / BEEP / YM2151 のスライダー (0-100%)。
        DCSG 1・2 にはさらに**パン (5 段階のスナップ付きスライダー、下に L ・ C ・ R
        ラベル)** があり、既定は両チップとも中央 (実機配線は DCSG1 = L / DCSG2 = R)。
        変更は `runner.Invoke` で実行中マシンへ即時反映
        (`Mz1500Machine.SetMasterVolume / SetDcsgVolume(chip, vol) / SetDcsgPan(chip, pan) /
        SetBeepVolume / SetYm2151Volume`)、
        変更のたび settings.json に保存し次回起動時に自動適用。
        詳細は [SoundMonitor.md](SoundMonitor.md)
    *   **DCSG sound style (2026/11/08)**: Wavetable トグル (既定 OFF = 本来の矩形波) と
        波形コンボボックス (Square (retro) / Rounded saw / Pulse + triangle /
        Pulse stack (rich harmonics)、既定 Rounded saw)。
        ON にすると DCSG のトーン 3ch が波形メモリ音源に置き換わる (演奏中の切替も可)。
        詳細は [SoundEnhancements.md](SoundEnhancements.md)
    *   **Reverb (2026/11/08)**: 全音源マスターにかかるアルゴリズミック・リバーブ。
        Enable チェック (既定 OFF) と Wet / Room size / Damping スライダー (0-100%)。
        変更は即時反映 (`SetReverbMix / SetReverbRoomSize / SetReverbDamping / ReverbEnabled`)。
        いずれも settings.json (`dcsgWavetableEnabled` / `dcsgWaveform` / `reverbEnabled` /
        `reverbWet` / `reverbRoomSize` / `reverbDamping`) に永続化され起動時に自動適用。
        詳細は [SoundEnhancements.md](SoundEnhancements.md)
    *   **Quick Disk auto key**: QD 挿入時に指定キーを自動入力する機能。
        Enabled (既定 OFF) / キーテキスト 10 文字 (既定 "q") / Space / Enter チェック。
        実機 MZ-1500 のキーボードに ESC キーは存在しないため Esc は用意していない
        (キーマトリクスに割り当てがない。ユーザー確認済み)
*   **QD 自動キーの仕組み**: キー列は `KeyMap.CharToVirtualKey` で文字→VK 変換し、
    `Mz1500.Core.Input.KeyboardAutoTyper` が `Mz1500Machine.RunFrame` のフレーム末尾で
    進行 (各キー 3 フレーム押下 → 2 フレーム間隔で次へ、`machine.Reset()` でキャンセル)。
    発火経路は QD メニューの Insert / 履歴選択 / ドラッグ&ドロップ
    (**起動引数の自動ブートでは発火しない** — IPL がキー不要でロード開始するため)
*   **各種アクセスランプ (2026/11/08)**: ステータスバー右端に **REC / TAPE / QD / FD1 / FD2** の各インジケータランプを配置
    （なお、以前はステータスバーに表示していた Frame / PC= は統合デバッガ `DebuggerWindow` 上部バーへ移設済み）。
    QD ランプは `QuickDisk.ReadAccessLamp()` (CSP `read_signal(0)` 相当、
    accessed フラグを 1 回だけ返す) を表示タイマ (8ms) でポーリングし、
    アクセス検出で 300ms 点灯 (オレンジ / 消灯グレー)
*   **サウンドモニター (2026/11/08)**: Sound > サウンドモニター...（または Debug > サウンドモニター...）で非モーダルウィンドウ
    (既に開いていれば前面化)。DCSG 1 / DCSG 2 × T1 / T2 / T3 / Noise の 8 チャンネルごとに
    **Solo / ON / Mute スイッチ** (クリックで ON → SOLO → MUTE をサイクル、SOLO は
    全チャンネル横断で他を消す) と**ピークレベルバー** (発音で最大 → 約 1 秒で減衰する
    インジケーター、音量値は参照しない) を表示。スイッチ状態は settings.json に保存され
    起動時に復元・適用される (machine.Reset でも解除されない)。
    詳細は [SoundMonitor.md](SoundMonitor.md)
*   ショートカット: **Ctrl+Enter / Alt+Enter / F11** = フルスクリーン、
    **画面ダブルクリック** = フルスクリーン切替 (メニュー/ショートカットと同じ
    `ToggleFullscreen` 経路。メニュー/ステータスバーの自動非表示・元 WindowState 復帰も共通)、
    **Ctrl+1〜Ctrl+8** = 100%〜800%、**Ctrl+P** = ポーズ、**Ctrl+F2** = スクリーンショット、
    **Ctrl+Shift+D** = 統合デバッガ、**Ctrl+K** = ソフトウェアキーボード、
    F12 = リセット。※素の F1-F5/F9 キーは実機のファンクションキーとして転送される
    (F2 をホストショートカットに使わない理由)。
    ダブルクリックは画面領域の `Border` (Background=Black で全域ヒットテスト可能) に
    `DoubleTapped` を配線し、`ScreenControl` からのバブルも受けるため
    レターボックスの黒帯上でも発火する (2026/09/02)

## 判明事項 (Avalonia 12.1 移行メモ)
*   **`StatusBar`/`StatusBarItem` コントロールは存在しない** → Border + TextBlock で代替
*   **`OpenFileDialog`/`FileDialogFilter` (レガシー API) は削除** →
    `StorageProvider.OpenFilePickerAsync` + `FilePickerOpenOptions`/`FilePickerFileType`
*   **`RenderOptions.BitmapScalingMode` は廃止** (AVLN2000 エラー) → 上記 2x ブロック展開で対応
*   XAML のイベントハンドラ (Click 等) に**対応メソッドがコードビハインドに無いと
    InitializeComponent が生成されず、`CS0103: InitializeComponent が見つかりません`
    としてしか現れない** (XAML 側エラーが出ないので注意)
*   **判明事項 (2026/08/31): Avalonia `Key` 列挙子の値は Windows VK と異なる**
    (`Key.F=0x31`, `Key.G=0x32`, `Key.A=0x2C`, `Key.D1=0x23`, `Key.Space=0x12`…)。
    文字・数字も `(int)key` で返してはならず、`KeyMap` が ASCII 範囲へシフト変換する
    (修正前は F/G/H → '1'/'2'/'3' が入力されるバグだった。回帰テスト `KeyMapTests`)
*   Key enum の OEM キー名は Windows VK と異なる: `OemOpenBrackets`/`OemCloseBrackets` など。
    文字/数字は VK と同値
*   **Avalonia 12 の `ICustomDrawOperation` は `IEquatable<>` / `IDisposable` も継承**
    (実装必須)。`ImmediateDrawingContext.TryGetFeature` は非ジェネリック
    (`TryGetFeature(Type)`)。`ISkiaSharpApiLease.SkCanvas` は **DIP 座標系**
    (DPI スケール transform 適用済み) — RenderScaling を乗算すると二重スケールで
    画面がはみ出す (2026/11/08 修正)。
    詳細は [ScreenEffects.md](ScreenEffects.md)
*   .axaml は UTF-8 BOM で保存すること (日本語を含む場合の解析安全性)

## 今後の拡張候補
*   ウインドウサイズ/位置・各種 View 設定の保存 (JSON 設定ファイル)
*   Tape の取り外し (イジェクト) メニュー、挿入中メディア表示
*   テープ モーター操作 (PLAY/STOP)、APSS
