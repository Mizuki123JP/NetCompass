# NetCompass

昔から親しまれてきたクラシックなUI・デザインと、モダンで独自の快適な機能を両立した、Windows用ブラウザーです。

タブを使いこなす機能、お気に入りの整理、小さなウィンドウで見続けられる MiniView など、大手ブラウザーにはない独自の機能を取り入れています。もちろん、ブラウザーの基本機能も一通りそろっています。

<img src="https://netcompass.prefwakasa.jp/img/img1.png" alt="NetCompassの画面" width="600">

---

- 現在のバージョン：**v1.10.7**
- 公式サイト：https://netcompass.prefwakasa.jp/

> **このリポジトリについて**
> NetCompass の安全性を確かめていただけるよう、ソースコードを公開しています。
> 「何をしているか」を、実際のコードで確認できます。

## 動作環境

- Windows 11 / Windows 10
- Microsoft Edge WebView2 ランタイム（Windows 11 には最初から入っています）

## 使いはじめ方

1. [公式サイト](https://netcompass.prefwakasa.jp/) から NetCompass をダウンロードします。
2. ZIP を展開し、`NetCompass.exe` をダブルクリックして起動します。
3. 上のアドレスバーに、サイトのアドレスや調べたい言葉を入力して Enter を押します。

いつも使うブラウザーにしたいときは、「編集」→「環境設定」→「全般」→「既定のブラウザーに設定...」を押してください。

## 主な機能

**タブ**
- タブグループ、ピン留め、保護、ミュート、多段タブ、タブの検索
- 使っていないタブを自動で休ませて、メモリを節約
- 前回のタブの復元、セッションのバックアップ（名前付きで保存も可能）

**見たいものを見やすく**
- 分割表示（左右・上下に2ページ並べる）
- MiniView（いつも最前面に出る小窓。動画を見ながら別の作業ができます）
- リーダー表示、ページ内のメモ・ハイライト、要素の非表示

**便利な道具**
- ウォッチ（ページの一部を監視して、変化があれば通知）
- ユーザースクリプト
- クイックコマンド（機能を検索して実行）
- お気に入り、あとで読む、スクラップブック
- 計算機能（アドレスバーに数式を入れると結果が出ます）
- サイトのアプリ化（PWA）、QRコード作成、翻訳

**快適・安全に**
- 広告ブロック、ポップアップブロック、追跡防止
- サイトごとの権限・設定
- Stealth ウィンドウ（履歴や Cookie を残さずに閲覧）
- パスワードマネージャー（Windows ユーザーだけが読める形で暗号化して保存。開くときは Windows Hello で本人確認）

機能の詳しい説明は、アプリ内の「ヘルプ」から確認できます。

## 安全性について

### 通信先

NetCompass のソースコードに書かれている、外部への通信先は次のとおりです。ページの閲覧そのもの（見に行くサイトへの通信）は除きます。

| 通信先 | 用途 |
| --- | --- |
| `netcompass.prefwakasa.jp` | 新しいバージョンの確認、更新ファイルの取得 |
| `netcompass-announcer.netcompass.workers.dev` | NetCompass 公式のお知らせの受信（設定でオフにできます） |
| `suggestqueries.google.com` / `api.bing.com` / `duckduckgo.com` | アドレスバーの検索候補 |
| `easylist-downloads.adblockplus.org` | 広告ブロックのフィルター取得 |
| `api.cognitive.microsofttranslator.com` | 翻訳（ご自身で API キーを設定したときだけ） |
| `discord.com` / `hooks.slack.com` | ウォッチの通知（ご自身で Webhook を設定したときだけ） |

通信先を確認したいときは、`NetCompass` フォルダー内のソースコードで、アドレスを検索してください。

### 更新の安全対策

更新ファイルは、公式サイトの HTTPS からだけ取得します。取得したファイルは、署名を確認してから実行ファイルを入れ替えます（`Updater.cs`）。

### 保存されるデータ

お気に入り・履歴・設定などのデータは、すべてお使いのパソコンの `%LocalAppData%\NetCompass` に保存されます。保存したパスワード、翻訳の API キー、Webhook の URL は、Windows のデータ保護機能（DPAPI）で暗号化して保存します。

### 配布ファイルの確認

配布されている実行ファイルが、このソースから作られたものかを確認したい場合は、[Releases](../../releases) に載せたファイルのハッシュ値（SHA-256）と照らし合わせてください。

PowerShell での確認方法：

```powershell
Get-FileHash .\NetCompass.exe -Algorithm SHA256
```

## ソースからビルドする

必要なもの：

- Windows 10 / 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)

```powershell
cd NetCompass
dotnet build -c Release
```

主な使用ライブラリ：

- [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2)（Web ページの表示）
- [QRCoder](https://www.nuget.org/packages/QRCoder)（QR コードの作成）

## アンインストール

1. NetCompass を終了します。
2. NetCompass のフォルダーを削除します。
3. 設定やお気に入りも消したいときは、`%LocalAppData%\NetCompass` も削除してください。
4. 既定のブラウザーにしていた場合は、Windows の「設定」→「アプリ」→「既定のアプリ」で、別のブラウザーを選び直してください。

## 不具合の報告・ご意見

[Issues](../../issues) からお寄せください。

## ライセンス

[LICENSE](LICENSE) をご覧ください。

本ソフトウェアは無保証で提供されます。本ソフトウェアの使用によって生じたいかなる損害についても、製作者は責任を負いません。

© 2026 Mizuki123_JP
