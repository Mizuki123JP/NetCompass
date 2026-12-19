namespace NetCompass;

/// <summary>ミニキャラのハト「Noa」（ドット絵）。エラー画面・NetCompass ポータル・Stealth の案内ページ・内部ページ（バージョン情報／ヘルプ／接続テスト）・バージョン情報ウィンドウの隅にとまらせる。マウスを乗せると少し飛ぶ。ミニゲームで遊べるのはエラー画面だけ</summary>
public static class Mascot
{
    /// <summary>ハトの名前</summary>
    public const string Name = "Noa";

    public const string Css =
        ".hato{display:block;width:30px;height:27px;}" +
        ".hato svg{display:block;width:30px;height:27px;}" +
        ".hato .fly{display:none;}" +
        ".hato:hover .stand{display:none;}" +
        ".hato:hover .fly{display:block;transform:translateY(-3px);}";

    public const string Html =
        "<span class='hato' title='Noa'>" +
        "<svg class='stand' viewBox='0 0 10 9' shape-rendering='crispEdges'><rect x='1' y='2' width='3' height='1' fill='#a2a2a2'/><rect x='1' y='3' width='1' height='1' fill='#000'/><rect x='2' y='3' width='2' height='1' fill='#a2a2a2'/><rect x='1' y='4' width='8' height='1' fill='#a2a2a2'/><rect x='2' y='5' width='1' height='1' fill='#306eb6'/><rect x='3' y='5' width='1' height='1' fill='#5087c7'/><rect x='4' y='5' width='3' height='1' fill='#a2a2a2'/><rect x='7' y='5' width='2' height='1' fill='#6c6c6c'/><rect x='2' y='6' width='3' height='1' fill='#a2a2a2'/><rect x='5' y='6' width='2' height='1' fill='#6c6c6c'/><rect x='7' y='6' width='1' height='1' fill='#a2a2a2'/><rect x='4' y='7' width='3' height='1' fill='#a2a2a2'/><rect x='6' y='8' width='1' height='1' fill='#f4a13a'/></svg>" +
        "<svg class='fly' viewBox='0 0 10 9' shape-rendering='crispEdges'><rect x='6' y='0' width='2' height='1' fill='#6c6c6c'/><rect x='5' y='1' width='3' height='1' fill='#6c6c6c'/><rect x='1' y='2' width='3' height='1' fill='#a2a2a2'/><rect x='5' y='2' width='3' height='1' fill='#6c6c6c'/><rect x='1' y='3' width='1' height='1' fill='#000'/><rect x='2' y='3' width='4' height='1' fill='#a2a2a2'/><rect x='6' y='3' width='2' height='1' fill='#6c6c6c'/><rect x='1' y='4' width='9' height='1' fill='#a2a2a2'/><rect x='2' y='5' width='1' height='1' fill='#306eb6'/><rect x='3' y='5' width='1' height='1' fill='#5087c7'/><rect x='4' y='5' width='4' height='1' fill='#a2a2a2'/><rect x='8' y='5' width='2' height='1' fill='#6c6c6c'/><rect x='2' y='6' width='7' height='1' fill='#a2a2a2'/><rect x='4' y='7' width='3' height='1' fill='#a2a2a2'/></svg>" +
        "</span>";
}
