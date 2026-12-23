namespace NetCompass;

/// <summary>Stealth ウィンドウの新しいタブに表示する案内ページ</summary>
public static class StealthPage
{
    /// <summary>新しいタブの行き先として渡す目印（実際のURLではない。開くとこの案内ページになる）</summary>
    public const string Marker = "netcompass:stealth";

    public static string Html => Metro(Template.Replace("/*__MASCOT_CSS__*/", Mascot.Css).Replace("<!--__MASCOT__-->", Mascot.Html));

    /// <summary>MetroUI テーマでは、新しいタブのポータルと同じく、アクセント色の帯に白い見出し、本文は白地にする</summary>
    private static string Metro(string html)
    {
        if (ThemeManager.CurrentAccent is not { } accent) return html;
        var a = "#" + accent;
        var css = "<style>body{background:#fff;color:#222;font-family:'Segoe UI','Yu Gothic UI',Meiryo,sans-serif}"
            + ".wrap{padding-top:0}.hd{background:" + a + ";border:0;color:#fff;padding:32px 20px 0;margin-bottom:20px}"
            + ".hd h1{color:#fff;margin-bottom:12px}h1,h2{font-family:'Segoe UI Light','Segoe UI','Yu Gothic UI Light',sans-serif;font-weight:300}"
            + "h2{font-size:20px;color:" + a + ";border-color:#d4d4d4}.lead,.note{color:#666}</style>";
        return html.Replace("</head>", css + "</head>");
    }

    private const string Template = """
<!DOCTYPE html>
<html lang="ja">
<head>
<meta charset="utf-8">
<title>Stealth</title>
<style>
  html, body { margin: 0; height: 100%; }
  body { background: #2F3747; color: #E4EBF5; font-family: Meiryo, "Yu Gothic UI", sans-serif; font-size: 14px; line-height: 1.7; }
  .wrap { max-width: 640px; margin: 0 auto; padding: 56px 28px; }
  h1 { margin: 0 0 6px; font-size: 28px; letter-spacing: 2px; }
  .lead { margin: 0 0 28px; color: #AEBBD0; }
  h2 { margin: 26px 0 6px; padding-bottom: 4px; border-bottom: 1px solid #55627A; font-size: 14px; color: #A9C6E8; }
  ul { margin: 6px 0 0; padding-left: 22px; }
  li { margin: 2px 0; }
  .note { margin-top: 30px; color: #8D9BB3; font-size: 12px; }
  /* Noa は見出しの下の線にとまる */
  .hd { display: flex; align-items: flex-end; justify-content: space-between; gap: 12px; margin: 0 0 14px; border-bottom: 1px solid #55627A; }
  .hd h1 { margin: 0 0 4px; }
  /*__MASCOT_CSS__*/
</style>
</head>
<body>
<div class="wrap">
  <div class="hd"><h1>Stealth</h1><!--__MASCOT__--></div>
  <p class="lead">このウィンドウで開いたページは、NetCompass に記録されません。</p>

  <h2>保存されないもの</h2>
  <ul>
    <li>閲覧履歴・開いていたタブ（次回の起動時に復元されません）</li>
    <li>Cookie・サイトのデータ・キャッシュ（Stealth のウィンドウをすべて閉じると破棄されます）</li>
    <li>パスワードやフォームの入力内容</li>
    <li>この間に答えた権限（カメラ・位置情報など）の許可・ブロックと、拡大率の変更</li>
  </ul>

  <h2>残るもの</h2>
  <ul>
    <li>ダウンロードしたファイル（ダウンロードの一覧からは、Stealth を閉じると消えます）</li>
    <li>お気に入りへの追加や、環境設定の変更など、自分で行った操作</li>
  </ul>

  <p class="note">閲覧しているサイト、勤務先や学校のネットワーク、プロバイダーからは、アクセスが見える場合があります。</p>
</div>
</body>
</html>
""";
}
