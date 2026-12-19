namespace NetCompass;

/// <summary>OS のドラッグを始める前の条件。WPF に依存せず検証できるように分離する。</summary>
internal static class DownloadDragPolicy
{
    internal static bool CanDrag(bool completed, bool finalizing, string? path, bool exists)
        => completed && !finalizing && !string.IsNullOrWhiteSpace(path) && exists;

    internal static bool PassedThreshold(double dx, double dy, double horizontal, double vertical)
        => Math.Abs(dx) >= horizontal || Math.Abs(dy) >= vertical;
}