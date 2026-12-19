using System.Windows;
using Windows.Security.Credentials.UI;

namespace NetCompass;

/// <summary>
/// パスワードマネージャーを開く前の本人確認。Windows Hello（Microsoft Passport）の確認画面を出し、
/// PIN・指紋・顔のいずれかで本人と確認できたときだけ true を返す。
/// PIN などが設定されていない、確認できなかった、取り消した、のときは開かない（パスワードを守る側に倒す）
/// </summary>
internal static class PasswordAuth
{
    private const string Prompt = "NetCompass の保存済みパスワードを扱うため、本人確認をします。";

    public static async Task<bool> VerifyAsync(Window owner)
    {
        try
        {
            var avail = await UserConsentVerifier.CheckAvailabilityAsync().AsTask();
            if (avail != UserConsentVerifierAvailability.Available)
            {
                Notice(owner, avail switch
                {
                    UserConsentVerifierAvailability.DeviceNotPresent or UserConsentVerifierAvailability.NotConfiguredForUser
                        => "このパソコンでは Windows Hello が設定されていないため、パスワードマネージャーを開けません。\nWindows の「設定」→「アカウント」→「サインインオプション」で PIN を設定してください。",
                    UserConsentVerifierAvailability.DisabledByPolicy
                        => "組織のポリシーで Windows Hello が使えないため、パスワードマネージャーを開けません。",
                    UserConsentVerifierAvailability.DeviceBusy
                        => "Windows Hello の機器が使用中です。しばらくしてからもう一度お試しください。",
                    _ => "Windows Hello を利用できないため、パスワードマネージャーを開けません。",
                });
                return false;
            }

            var result = await UserConsentVerifier.RequestVerificationAsync(Prompt).AsTask();
            switch (result)
            {
                case UserConsentVerificationResult.Verified:
                    return true;
                case UserConsentVerificationResult.Canceled:
                    return false;   // 自分で取り消したときは、何も言わない
                case UserConsentVerificationResult.RetriesExhausted:
                    Notice(owner, "本人確認に失敗した回数が多すぎます。しばらくしてからもう一度お試しください。");
                    return false;
                default:
                    Notice(owner, "本人確認ができなかったため、パスワードマネージャーを開きませんでした。");
                    return false;
            }
        }
        catch (Exception ex)
        {
            Program.LogIgnored("PasswordAuth.VerifyAsync", ex);
            Notice(owner, "本人確認の画面を開けなかったため、パスワードマネージャーを開きませんでした。");
            return false;
        }
    }

    private static void Notice(Window owner, string text)
    {
        try { RetroMessage.Show(owner, text, "パスワードマネージャー"); }
        catch (Exception ex) { Program.LogIgnored("PasswordAuth.Notice", ex); }
    }
}
