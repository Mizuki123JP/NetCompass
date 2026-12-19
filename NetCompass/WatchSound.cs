using System.IO;
using System.Media;
using System.Windows;

namespace NetCompass;

/// <summary>ウォッチの通知の音（Windows の「Windows Notify.wav」。NetCompass に埋め込んであるので、Windows の設定に関係なく鳴る）</summary>
public static class WatchSound
{
    private static SoundPlayer? _player;

    public static void Play()
    {
        try
        {
            if (!App.Settings.Data.WatchSound) return;
            if (_player == null)
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/notify.wav"));
                if (info == null) return;
                var ms = new MemoryStream();
                using (info.Stream) info.Stream.CopyTo(ms);
                ms.Position = 0;
                _player = new SoundPlayer(ms);
                _player.Load();
            }
            _player.Play();   // 裏で鳴らす（画面を止めない）
        }
        catch (Exception ex) { Program.LogIgnored("WatchSound.Play", ex); }
    }
}
