using System.Windows;

namespace NetCompass;

public partial class MainWindow
{
    private void Announcements_Click(object sender, RoutedEventArgs e) => AnnouncementWindow.Open();

    private void OnAnnouncementStoreChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(UpdateAnnouncementsMenu));
    }

    private void UpdateAnnouncementsMenu()
    {
        if (AnnouncementsMenuItem == null) return;
        int unread = AnnouncementStore.UnreadCount;
        AnnouncementsMenuItem.Header = unread > 0
            ? $"NetCompassからのお知らせ（未読 {unread} 件）(_N)..."
            : "NetCompassからのお知らせ(_N)...";
    }
}
