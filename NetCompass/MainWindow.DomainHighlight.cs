using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NetCompass;

/// <summary>アドレスバーのドメイン強調（IE8 風）。入力していないときだけ、色分けした文字を入力欄に重ねて見せる</summary>
public partial class MainWindow
{
    private void InitDomainHighlight()
    {
        AddressBox.TextChanged += (_, _) => UpdateDomainHighlight();
        AddressBox.IsKeyboardFocusWithinChanged += (_, _) => UpdateDomainHighlight();
        Loaded += (_, _) => UpdateDomainHighlight();
        // カーソルを乗せている間は強調をやめて、全体を通常の文字色で見せる
        AddressBox.MouseEnter += (_, _) => UpdateDomainHighlight();
        AddressBox.MouseLeave += (_, _) => UpdateDomainHighlight();
    }

    private void UpdateDomainHighlight()
    {
        string text = AddressBox.Text;
        var range = App.Settings.Data.HighlightDomain && !AddressBox.IsKeyboardFocusWithin && !AddressBox.IsMouseOver ? DomainRange(text) : null;
        DomainText.Inlines.Clear();
        if (range is not { } r)
        {
            DomainText.Visibility = Visibility.Collapsed;
            AddressBox.ClearValue(Control.ForegroundProperty);
            return;
        }
        AddPart(text[..r.Start], "C_7A7A7A");
        AddPart(text.Substring(r.Start, r.Length), "C_000000");
        AddPart(text[(r.Start + r.Length)..], "C_7A7A7A");
        DomainText.Visibility = Visibility.Visible;
        AddressBox.Foreground = Brushes.Transparent;
    }

    private void AddPart(string text, string brushKey)
    {
        var run = new Run(text);
        run.SetResourceReference(TextElement.ForegroundProperty, brushKey);
        DomainText.Inlines.Add(run);
    }

    // 利用者ごとに別々のサイトを作れるサービスは、1つ左の名前まで含めて強調する
    private static readonly string[] SharedHosts =
        { "github.io", "pages.dev", "workers.dev", "web.app", "firebaseapp.com", "netlify.app", "vercel.app", "blogspot.com", "azurewebsites.net" };

    /// <summary>表示中の文字のうち、ドメインにあたる範囲。http / https 以外は null</summary>
    private static (int Start, int Length)? DomainRange(string text)
    {
        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0 && !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        int start = scheme < 0 ? 0 : scheme + 3;
        int end = text.IndexOfAny(new[] { '/', '?', '#', '\\' }, start);
        if (end < 0) end = text.Length;
        if (end <= start) return null;
        int at = text.LastIndexOf('@', end - 1, end - start);   // 「ユーザー名@」は強調しない
        if (at >= 0) start = at + 1;
        string host = text[start..end];
        int colon = host.LastIndexOf(':');
        if (colon > host.LastIndexOf(']')) host = host[..colon];
        if (host.Length == 0 || host.Contains(' ')) return null;
        if (IPAddress.TryParse(host.Trim('[', ']'), out _)) return (start, host.Length);
        if (!host.Contains('.')) return scheme < 0 ? null : (start, host.Length);

        var p = host.Split('.');
        int take = 2;
        if (p.Length >= 3)
        {
            string second = p[^2].ToLowerInvariant(), lastTwo = (p[^2] + "." + p[^1]).ToLowerInvariant();
            if ((p[^1].Length == 2 && second is "co" or "ne" or "or" or "ac" or "ad" or "ed" or "go" or "gr" or "lg" or "com" or "net" or "org" or "gov" or "edu")
                || SharedHosts.Contains(lastTwo)) take = 3;
        }
        int length = string.Join(".", p.Skip(Math.Max(0, p.Length - take))).Length;
        return (start + host.Length - length, length);
    }
}
