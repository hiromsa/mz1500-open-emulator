# MZ-1500 クイックディスク (QuickDisk / QD) 仕様
キーワード: `MZ-1500`, `QuickDisk`, `QD`, `QDF`, `MZT`, `Z80SIO`, `SIO`, `Storage`, `Media`, `Emulator`, `仕様`
【情報源: Common Source Code Project quickdisk.cpp / quickdisk.h / mz700.cpp 精査、
qdfsample/sample.qdf・sample.MZT 実測 (2026/08/30)。旧記載の実機情報 (紅茶羊羹氏サイト) も併記】

MZ-1500 の主力外部ストレージであるクイックディスク (QD) は、Z80 SIO を使用してシリアルデータ通信を行います。
本書は CSP 参照実装を精査した結果であり、C# 実装の一次情報源です。

## 1. ハードウェア I/O (Z80 SIO)
*   **`F4h` (R/W)**: SIO Ch.A データ … データ転送に使用
*   **`F5h` (R/W)**: SIO Ch.B データ … 未使用 (DTR 制御線のみ使用)
*   **`F6h` (R/W)**: SIO Ch.A コントロール
*   **`F7h` (R/W)**: SIO Ch.B コントロール … DTRB (モーター) のため使用
    ※ mz700.cpp はエイリアステーブル `z80_sio_addr[4]={0,2,1,3}` で F4h-F7h を SIO に接続
*   **信号マッピング** (mz700.cpp 配線 / quickdisk.cpp):
    *   INSERT → **DCDA** (L=メディア挿入)
    *   PROTECT → **CTSA** (H=ライトプロテクト。CSP はファイルの ReadOnly 属性で判定)
    *   HOME → **DCDB** (L=ヘッドがホーム位置 / H=リセット時・ディスク末端・DTRB L→H)
    *   RTSA → **WRGA** ライトゲート (L=書込、H=読出)
    *   DTRB → **MTON** (H→L エッジでモーター起動)
    *   SIO の SYNC 出力 → QD: 1=SIO がハントフェーズ突入 / 0=同期文字検出済み
    *   SIO の RXDONE 出力 → QD: 受信バッファに空き → 次データ送出要求 (フロー制御)
    *   (実機情報: RTSB = VFO イネーブル。CSP では未実装)
*   **通信クロック**: 送受信とも **101,562.5 Hz** (×1 同期モード)。
    BISYNC 8bit で 1 バート = **78.77μs ≈ 282T** (@3.579545MHz、約 12.4KB/s)

## 2. デバイス状態機械 (CSP QUICKDISK クラスの動作)
### 読み出し
1. DTRB が H→L → モーター ON。**100μs 後** (EVENT_RESTORE) に restore():
   home=L (DCDB)、buffer_ptr=0、send_data() 開始。モーター稼働中の再 H→L は
   書込モード時=送出再開、それ以外=restore 再登録 (先頭へ巻き戻し)
2. send_data(): buffer から 1 バイトずつ SIO へ送出 (`SIG_Z80SIO_RECV_CH0`)。
   *   DATA_BREAK マーカでは BREAK 信号を送り、SIO が同期を確立するまで待機
   *   SIO から RXDONE が来るたびに次バイトを送出 (SIO の受信レートに同期)
3. **1 秒間**データ送出/書込みが無いと EVENT_END → end_of_disk():
   モーター停止 (mton=H かつ wrga=H=読込モード時は restore 予約=先頭へ巻き戻し)、home=H。
   buffer 末尾/EMPTY 到達時も同様

### 書き込み
1. RTSA が H→L → 書込開始 (first_data=true, write_ptr=0)
2. SIO の送出データを 1 バイト受ける毎に buffer へ書込み。先頭に **SYNC SYNC (16h 16h) を自動挿入**
3. BREAK 送出 → write_crc() でブロック確定 (CRC 2 バイト=FFh プレースホルダ + SYNC×2 + BREAK)
4. RTSA が L→H、または SIO がハントへ移行 (SYNC 入力=1) でも write_crc() 確定
   (後者は確定後に send_data() を呼びベリファイ読み出しを開始)

## 3. 内部ブロックバッファ
*   `uint16_t buffer[65536]`。0x00-0xFF=データ、**0x100=DATA_BREAK** (ブロック区切り)、
    **0x101=DATA_EMPTY** (未記録)。マーカ定数: SYNC=**16h**、MARK=**A5h**、CRC=**FFh**
*   バッファ上のブロック構造:
    `BREAK | SYNC SYNC | A5 | ブロックID(1) | サイズ(LE 2B) | データ… | CRC(2B) | SYNC SYNC | BREAK`
*   **BLOCK-FILE (ディレクトリ、常に先頭)**:
    `BREAK | SYNC SYNC | A5 | ブロック総数(1) | CRC CRC | SYNC SYNC | BREAK`
*   ブロックID: ヘッダ=**0** (BSD=2)、データ=**5** (BSD=3/最終=7)。
    BSD = MZT ヘッダ属性 03h のデータを **1026 バイト**毎に分割する形式
*   **インフォメーションブロック (ヘッダブロックのデータ 64 バイト)**:

| オフセット | サイズ | 内容 | MZT ヘッダからのマッピング |
|---|---|---|---|
| +0 | 1 | 属性 | mzt[0x00] |
| +1 | 17 | ファイル名 | mzt[0x01..0x11] |
| +18 | 1 | LOCK | mzt[0x3E] |
| +19 | 1 | SECRET | mzt[0x3F] |
| +20 | 2 | サイズ | mzt[0x12..0x13] |
| +22 | 2 | ロードアドレス | mzt[0x14..0x15] |
| +24 | 2 | 実行アドレス | mzt[0x16..0x17] |
| +26 | 38 | コメント | 0 埋め |

*   アクセスランプ: read_signal(0) で accessed フラグを 1 回だけ返す (UI 用)

## 4. CRC
*   **CRC-16/ARC**: 多項式 **0xA001** (反射/LSB first)、初期値 0、出力 XOR なし
*   適用範囲: **DATA_MARK (A5h) からデータ末尾まで** (先行 SYNC×2、末尾 CRC×2・SYNC×2 を除く)

## 5. .qdf イメージ (生 QD イメージ)
*   サイズ **0x14010 = 81,936 バイト固定** (空き領域はゼロ埋め)
*   先頭 16 バイト: `"-QD format-"` + `FFh`×5 (無ければオフセット 0 から raw 扱い)
*   書き込み形式: 16B ヘッダ → ゼロ GAP **2032+2793 バイト** → ブロック列 → 0x14010 迄ゼロ埋め
*   ブロックの物理形式: 先行 SYNC×**8** + `A5 フラグ サイズ(L) サイズ(H) データ… CRC(L) CRC(H)`
    + 後続 SYNC×**4** + GAP (BLOCK-FILE 直後 **2793**、データブロック後 **254**)
*   読み込み: **2700 バイト目から**走査。SYNC 連続と 00h をスキップし A5h を探索。
    *   最初のブロック (BLOCK-FILE) は A5 を含む **4 バイト**をそのまま格納
    *   以降: A5 + ブロックフラグ + サイズ (LE 2B) + データ + CRC (2B) を読み、
        バッファには `SYNC SYNC … SYNC SYNC BREAK` として格納
    *   A5 が見つからない異常ブロック: 連続 SYNC≥4 の後に 00h でブロック終端と判定し CRC 検証。
        不一致なら 0x16 を 1 バイト追加して再検証 (BiSync 1 バイト欠け回復)
*   **sample.qdf 実測** (81,936B): BLOCK-FILE@0x12F1 (ブロック数=4) → hdr@0x1DEF →
    data@0x1F44 (8,192B) → hdr@0x4058 → data@0x41AD (48,640B)。内容は sample.MZT と同一

## 6. .mzt / .q20 → QD 変換 (open_disk)
MZT (128B ヘッダ+本体、複数ファイル連結可) から QD ブロック構造をバッファ上に**合成**:
1. BLOCK-FILE を生成 (ブロック数は後から埋める)
2. ファイル毎に インフォメーションブロック (上表 64B) + データブロック (attr=03h は BSD 分割)
3. 各ブロック書込みの度に BLOCK-FILE のブロック数 (buffer[4]) を更新
※ mz700win の "PAT:" パッチ機能は CSP でも無効 (#if 0) → 実装不要

## 7. QD → .mzt / .qdf 保存 (close_disk / release_disk)
*   書込あり (modified) かつ非プロテクト時のみ保存。拡張子が .mzt/.q20/.qdf 以外は .mzt を付加
*   MZT 形式: buffer[4]=ブロック数、buffer_ptr=10 から走査。
    id=`buffer[ptr+3]&1`、bsd_id=`&7`、size=`buffer[ptr+4..5]`。
    ヘッダブロック→128B MZT ヘッダを再構成、データブロック→本体を出力。
    BSD (3/7) は蓄積してファイル単位で連結
*   QDF 形式: §5 の形式で保存 (CRC を再計算)

## 8. ソフトウェア・インターフェース (BIOS)
BIOS 経由でのアクセス (QDTBL, `$FA00`)
*   `$1130` (QDPA): コマンド (01=Ready check, 02=Format, 03=Read, 04=Write, 05=Header point clear, 06=Motor off)
*   `$1131` (QDPB): パラメータフラグ
*   `$1132` (QDPC): DATA先頭アドレス1
*   `$1134` (QDPE): DATAバイト数1
*   エラーコード (Acc): 40(ファイルなし), 41(ハードエラー), 46(ライトプロテクト), 53(容量不足), 54(未フォーマット)

## 9. 実機メモ (紅茶羊羹氏サイト由来)
*   媒体はスパイラル 1 トラックのシーケンシャルアクセス、記録方式は MFM
*   実機の物理フォーマット: メディアトップ → (160ms 禁止領域) → BLOCK-FILE → DATA-FILE 1..n → END。
    BLOCK-FILE: SEND BREAK(220ms) → SYNC(0.7ms) → DATA MARK → BLOCKS(1B) → CRC#1,2 → SYNC。
    DATA-FILE: SEND BREAK(初回 220ms/2 回目以降 50ms) → SYNC → DATA MARK → FILE DATA → CRC#1,2 → SYNC
    ※ エミュレータ上では時間 GAP はバイト GAP (ゼロ埋め) として扱われる
