using VehicleVision.PleasanterTools.AtomFeed.Admin;
using VehicleVision.PleasanterTools.AtomFeed.Localization;
using VehicleVision.PleasanterTools.Core.Web;
using SessionLink = VehicleVision.PleasanterTools.SessionLink;

namespace VehicleVision.PleasanterTools.AtomFeed.Web.Services;

/// <summary>Core の認証設定に、本アプリの設定名・役割・多言語メッセージを渡す。</summary>
public static class AtomFeedAuthenticationSettings
{
    public const string Prefix = "ATOMFEED_";
    public const string OwnCookiePrefix = "atomfeed_";

    public static SessionLink.PleasanterSsoOptionKeys PleasanterSsoKeys { get; } = new(Prefix);
    public static SamlSettingKeys SamlKeys { get; } = new(Prefix);

    /// <summary>
    /// 転送する cookie の名前の既定。**Pleasanter の認証 cookie だけ**（SessionLink の既定と同じ。Issue #192）。
    /// Core.Web の既定（<c>Pleasanter_SessionGuid</c> も含む）は使わない。<c>Pleasanter_SessionGuid</c> を送ると、
    /// Pleasanter の <c>TokenCheck</c> が有効なときに API が通らなくなる（SessionLink の利用マニュアル 5 章）。
    /// </summary>
    public const string DefaultPleasanterSsoCookieNames = ".AspNetCore.Cookies";

    /// <summary>Pleasanter のログインの設定を読む。読み取りと検証は SessionLink（<see cref="SessionLink.PleasanterSsoAdminSettings"/>・<see cref="SessionLink.PleasanterSsoOptions"/>）。</summary>
    public static PleasanterSsoConfig ReadPleasanterSso(Func<string, string?> valueOf)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        var keys = PleasanterSsoKeys;
        try
        {
            var admin = SessionLink.PleasanterSsoAdminSettings.FromValues(valueOf, Prefix, AdminRoles.All, AdminRoles.Editor);

            // 接続の項目は、無効でも検証する（保存したあとに有効にして初めて分かる、を避ける）。
            // 内部 URL が空の無効な設定では、URL の欄だけ仮の値で通し、接続の項目は持たない
            var hasInternalUrl = !string.IsNullOrWhiteSpace(valueOf(keys.InternalBaseUrlKey));
            var parsed = SessionLink.PleasanterSsoOptions.FromValues(
                key => key == keys.AllowInternalHttpKey
                    // 内部 URL はサーバ間。Core.Web の頃から http も認めているので、http のときは許す（設定の項目は増やさない）
                    ? (valueOf(keys.InternalBaseUrlKey)?.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true ? "true" : null)
                    : key == keys.InternalBaseUrlKey && !hasInternalUrl && !admin.Enabled
                        ? "https://pleasanter.invalid/"
                        : valueOf(key),
                Prefix,
                OwnCookiePrefix);
            SessionLink.PleasanterSsoOptions? connection = hasInternalUrl || admin.Enabled ? parsed : null;

            return new PleasanterSsoConfig(admin, connection);
        }
        catch (SessionLink.PleasanterSsoSettingException exception)
        {
            throw Translate(exception, valueOf);
        }
    }

    public static SamlOptions ReadSaml(Func<string, string?> valueOf) =>
        Translate(() => SamlOptions.FromValues(valueOf, SamlKeys, AdminRoles.All, AdminRoles.Editor));

    /// <summary>SessionLink の設定の誤りを、本アプリの多言語の設定の誤り（<see cref="SettingException"/>）へ写す。</summary>
    private static SettingException Translate(SessionLink.PleasanterSsoSettingException exception, Func<string, string?> valueOf)
    {
        var key = exception.Key;
        var value = valueOf(key)?.Trim() ?? string.Empty;
        var keys = PleasanterSsoKeys;
        string messageKey;
        object[] args;
        switch (exception.Error)
        {
            case SessionLink.PleasanterSsoSettingError.Required:
            case SessionLink.PleasanterSsoSettingError.RequiredWhenEnabled:
                messageKey = ServerMessageKeys.SettingRequiredWhenEnabled;
                args = [keys.EnabledKey, key];
                break;
            case SessionLink.PleasanterSsoSettingError.BooleanInvalid:
                messageKey = ServerMessageKeys.SettingBooleanValueInvalid;
                args = [key, value];
                break;
            case SessionLink.PleasanterSsoSettingError.IntegerRangeInvalid:
                messageKey = ServerMessageKeys.SettingIntegerRangeInvalid;
                var (minimum, maximum) = key == keys.RevalidateMinutesKey
                    ? (SessionLink.PleasanterSsoAdminSettings.MinimumRevalidateMinutes, SessionLink.PleasanterSsoAdminSettings.MaximumRevalidateMinutes)
                    : key == keys.TimeoutSecondsKey
                        ? (SessionLink.PleasanterSsoOptions.MinimumTimeoutSeconds, SessionLink.PleasanterSsoOptions.MaximumTimeoutSeconds)
                        : (1, SessionLink.PleasanterSsoOptions.MaximumCookieValueLength);
                args = [key, minimum, maximum, value];
                break;
            case SessionLink.PleasanterSsoSettingError.UnknownValue:
                messageKey = ServerMessageKeys.SettingUnknownValue;
                args = [key, value, key == keys.UnknownUserKey
                    ? string.Join(" / ", Enum.GetNames<SessionLink.PleasanterSsoUnknownUserPolicy>())
                    : string.Join(" / ", AdminRoles.All)];
                break;
            case SessionLink.PleasanterSsoSettingError.CookieNameInvalid:
                messageKey = ServerMessageKeys.SsoCookieNameInvalidChars;
                args = [key, value];
                break;
            case SessionLink.PleasanterSsoSettingError.CookieNameOverlapsOwn:
                messageKey = ServerMessageKeys.SsoCookieNameOverlapsOwn;
                args = [key, OwnCookiePrefix, value];
                break;
            case SessionLink.PleasanterSsoSettingError.CookieNamesEmpty:
                messageKey = ServerMessageKeys.SsoCookieNamesEmpty;
                args = [key];
                break;
            case SessionLink.PleasanterSsoSettingError.UrlInvalid:
            case SessionLink.PleasanterSsoSettingError.HttpNotAllowed:
                messageKey = ServerMessageKeys.SsoInternalUrlInvalid;
                args = [key, value];
                break;
            case SessionLink.PleasanterSsoSettingError.BrowserUrlInvalid:
                messageKey = ServerMessageKeys.SsoBrowserUrlInvalid;
                args = [key, value];
                break;
            case SessionLink.PleasanterSsoSettingError.IdListTooLong:
                messageKey = ServerMessageKeys.SsoIdListTooLong;
                args = [key];
                break;
            case SessionLink.PleasanterSsoSettingError.IdListInvalid:
                messageKey = ServerMessageKeys.SsoIdListInvalid;
                args = [key];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(exception), exception.Error, "未知の Pleasanter のログインの設定エラーです。");
        }

        return new SettingException(messageKey, args, exception);
    }

    private static T Translate<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (AuthenticationSettingException exception)
        {
            var messageKey = exception.Error switch
            {
                AuthenticationSettingError.RequiredWhenEnabled => ServerMessageKeys.SettingRequiredWhenEnabled,
                AuthenticationSettingError.BooleanValueInvalid => ServerMessageKeys.SettingBooleanValueInvalid,
                AuthenticationSettingError.IntegerRangeInvalid => ServerMessageKeys.SettingIntegerRangeInvalid,
                AuthenticationSettingError.UnknownValue => ServerMessageKeys.SettingUnknownValue,
                AuthenticationSettingError.AbsoluteUrlInvalid => ServerMessageKeys.SettingAbsoluteUrlInvalid,
                AuthenticationSettingError.CertificateRequired => ServerMessageKeys.SamlCertificateRequired,
                AuthenticationSettingError.LoginIdClaimRequired => ServerMessageKeys.SamlLoginIdClaimRequired,
                AuthenticationSettingError.CertificatePemIncomplete => ServerMessageKeys.SamlCertificatePemIncomplete,
                AuthenticationSettingError.CertificatePemUnreadable => ServerMessageKeys.SamlCertificatePemUnreadable,
                AuthenticationSettingError.CertificateNotFound => ServerMessageKeys.SamlCertificateNotFound,
                AuthenticationSettingError.CertificateUnreadable => ServerMessageKeys.SamlCertificateUnreadable,
                _ => throw new ArgumentOutOfRangeException(nameof(exception), exception.Error, "未知の認証設定エラーです。"),
            };
            throw new SettingException(messageKey, [.. exception.Arguments], exception.InnerException);
        }
    }
}
