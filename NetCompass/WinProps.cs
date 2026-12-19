using System.Runtime.InteropServices;

namespace NetCompass;

/// <summary>
/// Windows のシェルのプロパティ（AppUserModelID など）を、ウィンドウやショートカットに付ける部品。
/// インストールしたサイトのアプリ（PWA）を、タスクバーで NetCompass 本体とは別のアプリとして並べ、
/// タスクバーにピン留めしたときに、そのアプリとして起動し直せるようにするために使う
/// </summary>
internal static class WinProps
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
        public PropertyKey(Guid f, uint p) { FormatId = f; PropertyId = p; }
    }

    /// <summary>PROPVARIANT（文字列 VT_LPWSTR だけを使う）</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr p;
        public IntPtr p2;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(ref PropertyKey key, out PropVariant pv);
        void SetValue(ref PropertyKey key, ref PropVariant pv);
        void Commit();
    }

    /// <summary>NetCompass 本体の AppUserModelID（PWA は、ウィンドウごとに別の ID を付ける）</summary>
    internal const string MainAppId = "NetCompass.Browser";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    internal static void SetProcessAppId() => SetCurrentProcessExplicitAppUserModelID(MainAppId);

    private static readonly Guid AppUserModelFmt = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static PropertyKey Key(uint pid) => new(AppUserModelFmt, pid);
    private const uint PidRelaunchCommand = 2, PidRelaunchIcon = 3, PidRelaunchName = 4, PidId = 5;
    private const ushort VT_LPWSTR = 31;

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pv);

    private static void SetString(IPropertyStore store, uint pid, string value)
    {
        var key = Key(pid);
        var pv = new PropVariant { vt = VT_LPWSTR, p = Marshal.StringToCoTaskMemUni(value) };
        try { store.SetValue(ref key, ref pv); }
        finally { PropVariantClear(ref pv); }
    }

    /// <summary>ショートカット（IShellLink から取り出した IPropertyStore）に AppUserModelID を付ける</summary>
    internal static void SetAppUserModelId(IPropertyStore store, string id)
    {
        SetString(store, PidId, id);
        store.Commit();
    }

    /// <summary>
    /// ウィンドウに AppUserModelID と、タスクバーにピン留めしたときの起動のしかた（コマンド・名前・アイコン）を付ける
    /// </summary>
    internal static void ApplyToWindow(IntPtr hwnd, string id, string relaunchCommand, string displayName, string iconPath)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store == null) return;
        try
        {
            SetString(store, PidId, id);
            SetString(store, PidRelaunchCommand, relaunchCommand);
            SetString(store, PidRelaunchName, displayName);
            if (!string.IsNullOrEmpty(iconPath)) SetString(store, PidRelaunchIcon, iconPath + ",0");
            store.Commit();
        }
        finally { Marshal.ReleaseComObject(store); }
    }
}
