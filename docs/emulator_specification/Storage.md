# ストレージ (FD / クイックディスク / CMT) 設計

M3 マイルストーン（QD / CMT）および FDD 拡張（MZ-1E05 + MB8876）。実機仕様の詳細は `docs\mz1500_specification\` の以下を参照:
[FDD](../mz1500_specification/StorageFdd.md) /
[QuickDisk](../mz1500_specification/StorageQuickDisk.md) /
[CMT](../mz1500_specification/StorageTapeCmt.md) /
[Z80 SIO](../mz1500_specification/IoSio.md)

## ステータス
**実装完了（QD/CMT: 2026/08/31、FD: 2026/12/02）。** 起動手順・使い方 (利用者視点のワークフロー) は
[BootWorkflow.md](BootWorkflow.md) を参照。

## スコープ
1. **FD (MZ-1E05 + MB8876)**: .d88 (マルチバンク対応) / .d77 / .d8e / .1dd / .2d 等ベタイメージの読み書き、フォーマット、書き戻し
2. **QD**: .qdf / .mzt を QD ドライブに挿入 → IPL の `Q` 起動でロード・実行
   (検証データ: qdfsample/sample.qdf = GALAGA、loader→0xB000・本体→0x1200・実行 0x3700)
3. **CMT**: .mzt をテープに挿入 → 8255 Port C (PC5 読み出し/PC3 モーター) 経由でロード
   (検証データ: qdfsample/sample.MZT)
4. **CMT 録音**: 8255 Port C (PC1/MIC) 出力の PWM 波形をデコードし `.mzt` イメージとして保存 (`DataRecorder.GetRecordedMztBytes` / `ClearRecording`)
5. **MZ-1E05 着脱オプション**: `FloppyDiskInterface.Enabled` により FDD インターフェースの有効/無効を切替可能（GUI 設定で既定 OFF）

## クラス構成 (Mz1500.Core)
| クラス | 場所 | 責務 |
|---|---|---|
| `FloppyDiskImage` / `FloppyMediaType` | `Storage\` | D88 マルチバンク・ベタ (.2d 等) イメージ読み込み・書き戻し・空ディスク作成 |
| `Mb8876Fdc` | `Storage\` | CSP `mb8877.cpp` (`HAS_MB8876` 負論理) 移植。4 ドライブ、`AdvanceTo(T)` 駆動 |
| `FloppyDiskInterface` | `Storage\` | MZ-1E05 (D8h-DFh): モータータイマ (ON 560ms / OFF 1500ms)、DDh サイド選択 (CSP/MZDiskExplorer D88 互換)、DEh 密度、DFh IRQ |
| `FloppyInterruptSource` | `Io\` | `IZ80InterruptSource` アダプタ (DFh 有効時の DRQ 割り込み) |
| `Z80Sio` | `Io\Z80Sio.cs` | CSP z80sio.cpp 移植。2ch、FIFO、ハント/同期、割り込み。`AdvanceTo(T)` 駆動 |
| `QuickDiskImage` | `Storage\` | ushort[65536] ブロックバッファ + QDF/MZT 読み書き + CRC-16/ARC (純粋ロジック、UI 非依存) |
| `QuickDisk` | `Storage\` | モーター/ホーム/書込ゲート状態機械。SIO と信号接続。`AdvanceTo(T)` |
| `DataRecorder` | `Storage\` | CMT: MZT→48kHz 波形生成・再生、8255 PC1/3/4/5 接続。`AdvanceTo(T)` |
| `SioInterruptSource` | `Io\` | `IZ80InterruptSource` アダプタ (IntLineIsActive / ValueOnDataBus=RR2) |

*   `IoPortBus`: F4h-F7h の NullIoPortDevice を `Z80Sio` に置換
    (アドレス変換 F4→0 / F5→2 / F6→1 / F7→3)
*   `Mz1500Machine`: RunFrame 内で `Sio.AdvanceTo(T)` / `QuickDisk.AdvanceTo(T)` /
    `DataRecorder.AdvanceTo(T)` を既存 Pit/Sound と同じパターンで呼ぶ
*   `Z80Cpu`: SIO を `RegisterInterruptSource` で登録 (IPL が IM2 を設定する前提)
*   `I8255`: PC5 (EAR) 入力メソッド追加、PC3 エッジ→DataRecorder、PC4=remote 入力は既存

## タイミング方針
*   SIO 1 バイト = 78.77μs ≈ **282T**。スキャンライン (228T) 粒度の AdvanceTo で誤差 ≤228T
  (<1 バイト分)。RunFrame 内の表示期間/H-BLANK の 2 箇所で AdvanceTo を呼べば ≤160T
*   CMT: 48000Hz → 1 サンプル = **74.57T**。AdvanceTo で T 状態からサンプル消費を算出
*   QD の restore (100μs) / END (1秒) イベントも T 状態タイムスタンプで管理

## 実装順序 (次セッション)
1. **完了 (2026/08/30)**: `QuickDiskImage` (QDF パース / MZT 変換 / CRC-16/ARC) + 単体テスト 6 件
   … sample.qdf / sample.MZT 使用。実装で判明した事項は下記「実装メモ」参照
2. **完了 (2026/08/30)**: `Z80Sio` (レジスタ/割り込み/BISYNC ハント、T 状態イベント駆動) + 単体テスト 10 件
3. **完了 (2026/08/30)**: `QuickDisk` デバイス + SIO 接続 + `SioInterruptSource` + 結合テスト 5 件
4. **完了 (2026/08/30)**: Machine 配線 + CLI `--qd`/`--key` + 回帰テスト — **sample.qdf (GALAGA) が
   IPL からロードされ実行されることを確認** (0xB000 ローダー → 0x1200 本体 → ゲーム動作)
5. **完了 (2026/08/31)**: `DataRecorder` (CMT) + CLI `--tape`/`--key C` + テスト 6 件 —
   **MZT→PWM 再生で IPL 'C' がヘッダを検出し "IPL IS LOADING GALAGA DATA" と
   データロードに入ることを確認** (完全ロードは実テープ同様 ~8 分)

## 実装メモ (Z80Sio / QuickDisk / マシン接続時に判明)
*   **IPL の QD ドライバ動作** (EXT.ROM F220〜 + RAM 転送 FC00-FE90 領域、逆アセンブルで確認):
    *   起動時 DCD-A (ディスク挿入) を検出すると **キー入力前に自動で QD ロードを開始** する
    *   SIO 初期化: chB WR1=0 / WR2=ベクタ、chA WR4=0x10 (BISYNC) / WR6=WR7=0x16 / WR3=0xD0
        (受信無効でハント宣言) → DTRB L でモーター開始 → RR0 DCD チェック →
        鍵盤チェック (`LD (E000),0E8h` / `LD A,(E001)` / `AND 81h` — 修飾キーが押されていたら中断)
    *   ブロック読み出し: FD13 のポーリングループ (RR0 bit4 ハント解除待ち、タイムアウトあり)、
        FDDA ループ (RR0 bit0 受信待ち → IN F4)。ブロック境界ごとに再ハントする
*   **8255 ポート B がキーボード未接続だった** (M1 からの見落とし)。I8255 に `PortBDataSource`
    (Func<byte>) を追加し読み出し時Always最新化 — これが QD ロード中断の原因だった
    (ポート B が常時 00h → 上記の `AND 81h` が常に Z → ドライバ即エラー終了)
*   SIO の `request_next_data` 部分は参照実装どおり **2 つの独立した if** にする必要がある:
    RXDONE コールバックが rtmp に次バイトを補充した後、空き状態を再評価する
    (1 つの if に統合するとコールバック内で登録された受信イベントが上書きされストリームが止まる)
*   QD の `send_data` は **1 呼び出しで最大 1 データバイト** (BREAK スキップのみループ)。
    ペーシングは SIO の受信確定 → RXDONE → send_data の連鎖で行う
*   WR3=0xD0 のように **bit0 (受信イネーブル) を立てずに書くと実ハント状態は変化しない**
    ((data & 0x11)==0x11 が必要)。CSP の CTS→SYNC フォールスルー (break 忘れ) により
    ディスク挿入時に sync=false (ハント中扱い) になるが、IPL は 0xD3 再書き込みで回復する
*   マシンの駆動順序: スキャンライン末尾で `QuickDisk.AdvanceTo` → `QdSio.AdvanceTo`
    (QuickDiskTests と同じ順)。誤差 ≤1 スキャンライン (228T < 1 バート 282T)

## 実装メモ (DataRecorder 実装時に判明)
*   CSP では MZT ロード時 `is_wav=true` が設定されるため、**再生は 1 サンプル 1 バイト**
    (FFh=H/00h=L) の逐次処理 (event_callback の RLE ループは t77 等の非 is_wav 形式用)
*   波形は 48kHz 固定。1 サンプル = CPU/48000 ≈ **74.57T**。スキャンライン末尾の
    AdvanceTo で 1 ラインあたり約 3 サンプル消化
*   ヘッダブロックは **2 回録音** される (1 回目と 2 回目の間に '0' ビット×256 + '1'×1)。
    チェックサムはブロックデータ中の '1' データビット総数 16bit (開始ビットは不含) を
    上位バイト→下位バイトの順で付加
*   リモート (モーター) は 8255 ポート C bit3 (TRIG) の **L→H エッジでトグル**。
    テープ末端で自動的に remote=OFF。CSP の reset() はテープを排出するが、本実装の
    Reset() は巻き戻しのみ (イメージ保持 — QuickDisk と同じ方針)
*   録音 (PC1/MIC → イメージ化) は CSP にも逆デコードが存在しないため未実装のまま
*   実機の CMT ロードは実時間 (~8 分) かかるため、回帰テストは波形エンコード検証
    (PWM→ビット→バイト→ヘッダ復号) とモーター/EAR/ポート C 配線の単体検証に留め、
    IPL 'C' との結合は CLI 実行確認 (ヘッダ検出 + "IPL IS LOADING" 表示) で担保

## 実装メモ (QuickDiskImage 実装時に判明)
*   ブロック CRC は **リトルエンディアン格納** (値の下位バイトが先)。sample.qdf のブロック
    ファイル (payload A5 04) の CRC 値は 0x937A で `7A 93` の順に格納されている
*   `sample.qdf` と `sample.MZT` は第 1 ファイルの名前のみ実データとして異なる
    (qdf="GALAGA PCG" / MZT="GALAGA DATA")。属性・サイズ・ロード/実行アドレス・ボディは
    2 ファイルとも完全一致するため、テストは名前以外を比較する
*   内部リーダ (`QdfReader`, ref struct) はパース系メソッドへ **参照渡し (`ref`)** が必須。
    値渡しするとメソッド内の `Position` 更新が呼び出し元に伝播せず、ブロック境界がずれて
    異常ブロックが連鎖する (C ポーティング時の注意点)
*   参照実装 (CSP) 準拠の細部:
    *   末尾 BiSync スキップ + DATA_EMPTY マーク書き込みは **正常ブロック (0xA5 開始) のみ**。
        異常ブロックの解析はブロック末尾 0x00 まで自前で消費する
    *   異常ブロック解析中の EOF / サイズ不足 (CRC 2 バイト未満) は C では未定義動作になる
        箇所を C# 側で明示ガードしている

## 実装メモ (FD / MZ-1E05 / MB8876 実装時に判明)
*   **ポート `DDh`（サイドセレクト）の極性と `.d88` 表裏配置**:
    実機 `EXT.ROM`（F67Ch〜F68Bh）は **論理 Side 0 選択時に `FFh` (`bit0 = 1`)、論理 Side 1 選択時に `FEh` (`bit0 = 0`)** を出力する。
    `mz1500.exe` (CSP `mz700/floppy.cpp`) および `MZDiskExplorer` (`MzDisk/MzDisk.cpp`, `Disk.cpp`) の両方において、
    MZ-80B/700/1500/2000/2200/2500 用 `.d88` イメージでは **論理トラック `t` を D88 の `C = t / 2, H = 1 - (t % 2)` に配置**し
    （すなわち論理 Side 0 / `IPLPRO` が `C=0, H=1, R=1`）、`FloppyDiskInterface` は CSP と同じく `value & 1` を反転せずにそのまま渡す。
    これにより既存の MZ-1500 用 `.d88` イメージ・`mz1500.exe`・`MZDiskExplorer` と相互互換となる。
*   **起動時の自動 FD チェック**:
    MZ-1E05（`D8h`〜`DFh`）接続時は IPL が起動直後に `D9h`（トラックレジスタ）読み書きで
    FDC の存在を検出し、自動的に FD ブートを試みる。FD が未挿入の場合は約 2〜3 秒の
    スピンアップ・NotReady タイムアウト後に `MAKE READY FD` と選択メニューが表示される
    （実機同様の挙動）。そのため QD / テープ手動起動のテスト等ではメニュー表示完了後の
    フレームでキー入力を行う。
*   **シーク音・ヘッドロード音**: 省略（QD / CMT と同方針）。
*   **MB8876 負論理データバスとディスク上のデータ**:
    MZ-1E05 は負論理データバスの MB8876 を直結しているため、`.d88`/`.2d` のセクタデータは
    ビット反転された状態で格納されており、FDC が `Read/Write Register` で `~data` を返すことで
    `EXT.ROM` の `INI` ループが正論理の `"IPLPRO"` やプログラム本体をそのまま読み出す。
*   **単一マシン語 `.mzt` / `.qdf` → ブート可能 `.d88` 変換 (`BootableD88Converter`)**:
    1 エントリのみ・attribute `0x01`（マシン語）・ロード範囲 `1200h`〜`CDFFh` を満たすプログラムを、
    `MZDiskExplorer` / `mz1500.exe` 互換の 2D `.d88` 配置（`H = 1 - (logicalTrack % 2)`、全セクタビット反転格納）で出力する。
    論理セクタ 0 (`C=0, H=1, R=1`) に `IPLPRO` レコード (`0x03`, `master=0xFF`, `startSector=48`)、論理セクタ 15 (`C=0, H=1, R=16`) にビットマップ、
    論理セクタ 16..23 (`C=0, H=0, R=1..8`) に空ディレクトリ (`0x80`)、論理セクタ 48 (`C=1, H=0, R=1`) 以降に本体を格納する。
    マルチファイル構成や BASIC 等の別属性、ROM/ワーク領域と重なるロードアドレスは変換対象外としてエラー理由を返す。

## 決定事項・リスク
*   SIO 割り込みは Z80dotNet の `RegisterInterruptSource` を使用。PIO とのデイジーチェーン
    優先度は登録順で代替 (QD ロード中に PIO 割り込みが競合しない想定)
*   8253 ch1/ch2 (V-BLANK 割り込み経路) は M3 では未実装のまま。IPL の QD ロードが
    割り込み前提でないかは実装時に確認 (SIO 割り込み+ポーリングで動く見込み)
*   QD シークノイズ音 (CSP の NOISE) は M3 では省略
*   CSP の QDF 異常ブロック回復 (BiSync 1 バイト欠け対策) も移植する (市販 QDF 対応)
*   CMT 録音 (PWM→MZT 逆変換) に対応 (`DataRecorder.GetRecordedMztBytes` / `ClearRecording`)
