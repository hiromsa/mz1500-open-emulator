# MZ-1500 Z80 SIO 仕様 (CSP z80sio.cpp 準拠)
キーワード: `MZ-1500`, `Z80SIO`, `SIO`, `QuickDisk`, `F4h`, `割り込み`, `IM2`, `Emulator`, `仕様`
【情報源: Common Source Code Project z80sio.cpp / z80sio.h / mz700.cpp 精査 (2026/08/30)】

## 1. MZ-1500 での構成
*   **QD 用 SIO**: ポート **F4h-F7h**。Ch.A=QD データ転送、Ch.B=DTRB (モーター)。
    送受信クロック = **101,562.5 Hz** (両ch、同期モード ×1)
*   RS-232C 用 SIO (MZ-1R23): ポート B0h-B3h、1200 baud ×16 … M3 では対象外
*   デイジーチェーン: **Z80PIO → SIO(RS) → SIO(QD)**、IM2 ベクタ割り込み
*   ポートと内部アドレスの対応 (mz700.cpp のエイリアス):
    F4h→0 (ChA データ) / F5h→2 (ChB データ) / F6h→1 (ChA 控制) / F7h→3 (ChB 制御)
*   FIFO サイズ: send=1、recv=4、rtmp (受信シフト前段)=8

## 2. レジスタ実装メモ
### 書き込み (制御ポート。WR0 の bit0-2 で対象レジスタを指定)
*   **WR0**: コマンド bit3-5 = 100: ステータス割込解除 / 011: チャネルリセット /
    100(0x20): 次受信割込有効化 (受信割込モード1 用) / 101: 送信割込解除 / 110: エラー解除 /
    111: EOI (ChA のみ全体)。bit6-7 = CRC リセット系 (実質 no-op)
*   **WR1**: bit0=Ext/Status 割込、bit1=送信バッファ空き割込、bit3-4=受信割込モード、
    bit2=ステータス影響ベクタ (ChB 側で判定)、bit5=WAIT/READY (未実装)
*   **WR2**: 割り込みベクタ (ChB 側 port[1].wr[2] に保持、RR2 で返す)
*   **WR3**: bit0=受信イネーブル、bit1=SYNC 文字をバッファへ格納しない、
    bit3+4 (0x11)=ハント突入、bit5=オートイネーブル (DCD/CTS の L で受信/送信を自動有効化)、
    bit6-7=受信ビット長
*   **WR4**: bit2-3=モード (BISYNC=0x10)、bit0=ストップビット、bit6-7=クロック倍率
    (同期モードは ×1=00)。MONOSYNC=(wr4&0x3c)==0、BISYNC==(wr4&0x3c)==0x10
*   **WR5**: bit0=TX CRC、**bit1=RTS (1→RTSA=L 出力)**、bit2=CRC 多項式、bit3=TX イネーブル、
    **bit4=ブレーク送出 (1 の間 BREAK 出力)**、bit6-7=送信ビット長、**bit7=DTR (1→DTR=L 出力)**
*   **WR6/WR7**: SYNC 文字 (QD では 16h, 16h を設定して BISYNC 同期検出に使用)
*   データポートへ書いたデータは送信 FIFO へ。MONOSYNC 時はデータ値から 5/4/3/2/1 ビット
    sync 文字を推定する実装あり (MZ-1500 QD では未使用)

### 読み出し
*   **RR0**: bit0=受信データあり、bit1=割り込みペンディング (ChA のみ・両ch 判定)、
    bit2=送信バッファ空き、bit3=DCD、**bit4=SYNC/HUNT (未同期時に 1)**、bit5=CTS、
    bit6=アンダーラン、bit7=ブレーク検出
*   **RR1**: 基底 **8Eh** | bit0=全送信完了、bit5=オーバーラン (他エラーは簡易)
*   **RR2**: ベクタ。ChB かつ WR1 bit2=1 ならステータス影響ベクタ
    `vector = WR2 & F1h | (affect << 1)` (affect: チャネル内優先度 0=送信/1=ステータス/
    2=受信/3=エラー、ChA は +4)
*   読み書き後、レジスタポインタは 0 に戻る

## 3. 送受信タイミング
*   `interval = 10^6 / clock × bits_x2 / 2` [μs]。
    bits_x2 = (WR4&1)×2 + データビット×2 + (非同期時)スタート/ストップ分、
    クロック倍率 ×16/32/64 で乗算。BISYNC 8bit ×1 → 16 → **78.77μs/バイト**
*   受信: write_signal(RECV) で rtmp FIFO へ → rx_interval 後に受信確定 → recv FIFO (4 段)。
    あふれはオーバーラン割込。rtmp 空で受信確定時は RXDONE 出力 (QD のフロー制御用)
*   ハント中: rtmp のバイトが WR6 (MONOSYNC) / WR6→WR7 (BISYNC) と一致するか判定。
    WR3 bit1=0 なら SYNC 文字は recv FIFO に入れない。同期確立で sync=true、SYNC 出力=0、
    Ext/Status 割込。ハント突入 (WR3 0x11) で SYNC 出力=1
*   送信: TX イネーブルで送信イベントがシフトreg→送出 (SENDA 出力)。空きで送信割込+TXDONE

## 4. 割り込み
*   チャネル内優先度: エラー > 受信 > Ext/Status > 送信。ChA > ChB。
    in_service 中は_iei/_oei チェーンで下位マスク。RETI 検出 or WR0 EOI で in_service 解除
*   **Z80dotNet v1.1.0 接続方法** (リフレクション確認済み):
    `Z80Processor.RegisterInterruptSource(IZ80InterruptSource)`、
    `IZ80InterruptSource.IntLineIsActive` (割込要求)、`ValueOnDataBus` (IM2 ベクタ下位バイト)。
    複数登録可 (登録順が優先度)

## 5. シグナル I/F (write_signal)
`SIG_Z80SIO_RECV_CH0/1` (データ受信)、`BREAK_CH0/1`、`DCD_CH0/1`、`CTS_CH0/1`、
`SYNC_CH0/1` (外部同期)、`TX_CLK/RX_CLK_CH0/1` (外部クロック、MZ-1500 QD では未使用)、
`CLEAR_CH0/1` (受信バッファクリア ハック)
