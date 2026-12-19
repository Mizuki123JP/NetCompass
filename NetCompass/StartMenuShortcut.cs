using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NetCompass;

/// <summary>
/// スタートメニュー（自分のアカウント用）に NetCompass のショートカットを作る。
/// Windows の検索は、スタートメニューのショートカットを「アプリ」として拾うので、
/// zip を展開して使う NetCompass でも「netcompass」で検索できるようになる。
/// 書き込み先はユーザーフォルダーだけなので管理者権限は不要。
/// 実行ファイルを移動したあとにもう一度押せば、ショートカットの参照先が新しい場所に更新される
/// </summary>
public static class StartMenuShortcut
{
    private const string FileName = "NetCompass.lnk";

    /// <summary>ショートカットの場所（%AppData%\Microsoft\Windows\Start Menu\Programs\NetCompass.lnk）</summary>
    public static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), FileName);

    public static bool Exists() => File.Exists(ShortcutPath);

    /// <summary>ショートカットを作る（あれば上書き）。すでにあったときは true を返す</summary>
    public static bool Create()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルの場所を取得できません");
        var path = ShortcutPath;
        bool existed = File.Exists(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe) ?? "");
            link.SetDescription("NetCompass - レトロな見た目のブラウザー");
            link.SetIconLocation(exe, 0);
            try { WinProps.SetAppUserModelId((WinProps.IPropertyStore)link, WinProps.MainAppId); }
            catch (Exception ex) { Program.LogIgnored("StartMenuShortcut.Create", ex); }
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
        return existed;
    }

    /// <summary>
    /// ショートカットを作る（あれば上書き）。インストールしたサイトのアプリ（PWA）用に、引数・アイコン・
    /// AppUserModelID（タスクバーでアプリごとに分けて並べ、ピン留めしたときに同じアプリとして扱うための名前）も指定できる
    /// </summary>
    internal static void CreateLink(string path, string arguments, string description, string iconPath, string? appUserModelId)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルの場所を取得できません");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetArguments(arguments);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe) ?? "");
            link.SetDescription(description);
            link.SetIconLocation(File.Exists(iconPath) ? iconPath : exe, 0);
            if (!string.IsNullOrEmpty(appUserModelId))
            {
                try { WinProps.SetAppUserModelId((WinProps.IPropertyStore)link, appUserModelId); }
                catch (Exception ex) { Program.LogIgnored("StartMenuShortcut.CreateLink", ex); }   // 付けられなくても、ショートカットとしては使える
            }
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    // ===== COM（IShellLink）。メンバーの並び順が大事なので、使わないものも省かずに宣言している =====

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
