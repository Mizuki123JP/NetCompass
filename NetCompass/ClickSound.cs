using System.IO;
using System.Media;
using System.Windows;

namespace NetCompass;

/// <summary>ページを移動するときのクリック音（IE 風。初期値はオフ）</summary>
public static class ClickSound
{
    private static SoundPlayer? _player;
    private static DateTime _last;

    public static void Play()
    {
        try
        {
            if (!App.Settings.Data.NavigationClickSound) return;
            var now = DateTime.UtcNow;
            if ((now - _last).TotalMilliseconds < 300) return;   // 続けて移動しても、重ねて鳴らさない
            _last = now;
            if (_player == null)
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/click.wav"));
                if (info == null) return;
                var ms = new MemoryStream();
                using (info.Stream) info.Stream.CopyTo(ms);
                ms.Position = 0;
                _player = new SoundPlayer(ms);
                _player.Load();
            }
            _player.Play();
        }
        catch (Exception ex) { Program.LogIgnored("ClickSound.Play", ex); }
    }
}
