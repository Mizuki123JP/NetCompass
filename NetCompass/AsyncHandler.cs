namespace NetCompass;

/// <summary>
/// イベントハンドラーなど「戻り値を待てない」非同期処理を動かすための、ただ1つの入り口。
/// async void の中で例外が漏れると、アプリ全体の未処理例外になってしまう。
/// ここを通せば、本体（body）のどこで例外が起きても（最初の await より前でも）必ず捕まえて、
/// crash.log に残し、Program.ReportBackground の決まり（同じ種類は1回・間隔をあける）で知らせる。
///  ・async void は、このファイル以外では使わない（NetCompass.csproj の NcCheckAsyncVoid がビルド時に確かめる）
///  ・イベントには「(_, _) => AsyncHandler.Run(async () => { ... }, "場所の名前")」の形で登録する
///  ・それぞれの処理の中の try/catch（画面への個別のお知らせ）は、そのまま使ってよい。これは最後の守り
/// </summary>
public static class AsyncHandler
{
    public static async void Run(Func<Task> body, string where, Action<Exception>? onError = null)
    {
        try
        {
            await body();
        }
        catch (OperationCanceledException ex)
        {
            Program.LogIgnored(where, ex);   // 取り消しは不具合ではないので、知らせない
        }
        catch (Exception ex)
        {
            Program.ReportBackground(where, ex);
            if (onError != null)
            {
                try { onError(ex); }
                catch (Exception ex2) { Program.LogIgnored(where + ".onError", ex2); }
            }
        }
    }
}
