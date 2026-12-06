# リリース手順 (配布)

## 決定事項 (2026/09/02)

- 配布方式: **自己完結型 (self-contained) win-x64** — .NET 9 ランタイムを同梱し、
  ユーザーは追加インストールなしで実行可能 (zip サイズは約 150〜200MB)
- 配布形態: ZIP アーカイブを **GitHub Releases** に添付
- ROM イメージ (IPL/FONT/EXT) は著作権の関係で**同梱しない**。
  ユーザーが実機から吸い出した ROM を exe と同じ場所の `rom\` フォルダに置くか、
  初回起動時のフォルダ選択 / `PC > ROM フォルダを選択...`（または `PC > 詳細設定 (Settings)... > システム`）で指定する
  (選択先は `%APPDATA%\Mz1500Emulator\settings.json` に永続化、`RomLocator` で解決)
- トリミング (PublishTrimmed) / AOT は**使用しない** (Avalonia のリフレクション使用に
  よる動作不具合リスクを避ける)
- PublishReadyToRun (R2R) を有効化 (起動・実行性能優先、サイズ増は許容)
- バージョン番号はリポジトリ直下の `Directory.Build.props` の `<Version>` 1か所で一元管理
  （ベータ開発中は `0.2.0-beta.1` → `0.2.0-beta.2`、正式版は `0.2.0` と更新。タグは `v<Version>` 形式）

## ビルド方法

```powershell
# Directory.Build.props のバージョンを自動使用
powershell -ExecutionPolicy Bypass -File scripts\publish-release.ps1
```

スクリプトの内容:

1. `dotnet publish src\Mz1500.Gui -c Release -r win-x64 --self-contained true
   -p:PublishReadyToRun=true -p:Version=<バージョン>`
2. `LICENSE` と `scripts\release-readme.txt` (→ README.txt) を同梱
3. ROM 置き場 `rom\` フォルダ (中に README.txt) を作成
4. `dist\Mz1500Emulator` フォルダを ZIP 化
   → `dist\Mz1500Emulator-vX.Y.Z-win-x64.zip`

## リリース前チェックリスト

1. `dotnet test` 全合格
2. publish 実行 → `dist\Mz1500Emulator\Mz1500.Gui.exe` が起動し IPL 画面
   (モニタ) が表示されること
3. exe のプロパティ → 詳細タブ でバージョンが反映されていること
4. zip を別フォルダへ解凍し、`rom\` に ROM 3 ファイルを置いて起動できること
5. ROM 無しで起動 → フォルダ選択ダイアログが表示されること

## GitHub Releases での公開手順

### gh CLI を使う場合

```powershell
# 1. バージョンを確定してタグを作成・push
git tag v0.1.0
git push origin v0.1.0

# 2. Release を作成して zip を添付 (Web で編集してもよい)
gh release create v0.1.0 dist\Mz1500Emulator-v0.1.0-win-x64.zip `
    --title "v0.1.0" `
    --notes "初回リリース。..."
```

### Web UI を使う場合

1. GitHub リポジトリ → Releases → **Draft a new release**
2. Choose a tag に `v0.1.0` を入力 → Create new tag
3. Attach binaries に zip をドラッグ
4. Release notes を記入 → **Publish release**

### gh CLI が無い環境での実施方法

`gh` CLI がインストールされていない環境では、Git Credential Manager の資格情報で
GitHub REST API を直接呼び出して同等の操作ができます。

1. トークン取得: `git credential fill` に `protocol=https` / `host=github.com` を渡す
   （**トークンをコンソールへ出力しないこと**）。
2. Release 作成: `POST https://api.github.com/repos/<owner>/<repo>/releases`
   （`tag_name` に push 済みタグ、`body` に Release notes を JSON で送信）。
3. 資産アップロード:
   `POST https://uploads.github.com/repos/<owner>/<repo>/releases/<id>/assets?name=<ファイル名>`
   - `curl` 使用時は `--data-binary "@<zipのパス>"` と **`@` を付ける**。
4. 完了確認: 応答 201 / asset の `state=uploaded` / `size` がローカル zip と一致することを確認。

### Release notes の記載項目 (テンプレート)

- 概要 (新機能・修正点)
- 必要要件: Windows 10/11 64bit、追加インストール不要 (ランタイム同梱)
- **ROM イメージは同梱されていない**旨と、実機からの吸い出しについて
- 使い方: 解凍 → `rom\` へ ROM 配置 (または初回起動時にフォルダ選択) →
  `Mz1500.Gui.exe` 実行 → QD / FD / Tape メニューから .qdf / .d88 / .mzt を挿入

## 既知の留意事項

- アンチウイルスの誤検知: 自己完結型 exe は低確率で誤検知されることがある。
  個人配布では署名なしで公開し、誤検知時は除外設定を案内するのが一般的
  (解消にはコード署名証明書が必要・有料)
- ランタイム同梱のためユーザーPCに .NET 9 は不要。逆に言うと
  「.NET Desktop Runtime 9.0 のインストールを案内する」のは
  フレームワーク依存配布の場合のみ必要 (本方式では不要)

## 今後の改善候補

- GitHub Actions による自動 publish & release (タグ push をトリガーにする)
- インストーラー版 (Inno Setup) の追加提供
- 自動アップデート確認
