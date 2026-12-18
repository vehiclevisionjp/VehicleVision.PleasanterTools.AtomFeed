using System.Security.Cryptography;
using CoreSecretProtector = VehicleVision.PleasanterTools.Core.Security.SecretProtector;

namespace VehicleVision.PleasanterTools.AtomFeed.Security;

/// <summary>DB に置く秘密の暗号化と復号。</summary>
public interface ISecretProtector
{
    /// <summary>鍵が設定されているか。</summary>
    bool IsConfigured { get; }

    /// <summary>暗号化する。<paramref name="context"/> は暗号文を持ち主に束縛する（復号時に同じ値が要る）。</summary>
    string Protect(string plainText, string context);

    /// <summary>復号する。改ざん・別の <paramref name="context"/>・別の鍵なら <see cref="CryptographicException"/>。</summary>
    string Unprotect(string protectedText, string context);
}

/// <summary>鍵が未設定のときの実装。**使おうとしたときに、設定名を挙げて止まる。**</summary>
public sealed class UnconfiguredSecretProtector : ISecretProtector
{
    public const string SettingName = "ATOMFEED_SECRET_KEY";

    public bool IsConfigured => false;

    public string Protect(string plainText, string context) => throw Missing();

    public string Unprotect(string protectedText, string context) => throw Missing();

    private static InvalidOperationException Missing() => new(
        $"秘密の鍵（{SettingName}）が設定されていません。API キーを保管・使用できません。"
        + "`--generate-secret-key` で鍵を作れます。");
}

/// <summary>
/// 共通部品（<c>Core.Security</c>）の <see cref="CoreSecretProtector"/> を、本アプリの <see cref="ISecretProtector"/> に合わせる。
/// </summary>
/// <remarks>
/// <para>
/// 暗号の実装は Core.Security に任せる。ここが持つのは、**失敗の形を従来どおりにすること**だけ。
/// Core は復号の失敗（改ざん・別の文脈・別の鍵・壊れた暗号文）を <c>null</c> で返すが、本アプリの呼び出し側
/// （<c>FeedStore</c>・<c>AppSettingsProvider</c>・SAML のリレー・<c>MailPayloadProtector</c>）は
/// <see cref="CryptographicException"/> を前提にしているため、<c>null</c> をその例外へ直す。
/// </para>
/// <para>
/// **書くのは常に <c>v2$</c>（文脈を認証データにした書式）。** 従来の <c>v1:</c> は読める。
/// 書き直した行は、この版より前のアプリでは読めない（一方向）。
/// </para>
/// <para>
/// **Data Protection の鍵束を使わない。** App Service では鍵の保存先が既定で一時領域になり、再起動で鍵を失うと保管した
/// API キーが全部使えなくなる。運用者が持つ 1 本の鍵を設定（<see cref="UnconfiguredSecretProtector.SettingName"/>）から受け取る。
/// 鍵を失うと復号できない。その場合は API キーを登録し直す。
/// </para>
/// </remarks>
public sealed class SecretProtectorAdapter : ISecretProtector
{
    private readonly CoreSecretProtector _inner;

    /// <param name="base64Key">256 ビットの鍵を Base64 にしたもの。</param>
    /// <exception cref="ArgumentException">Base64 でない、または 32 バイトでないとき（設定名を挙げる）。</exception>
    public SecretProtectorAdapter(string base64Key)
    {
        try
        {
            _inner = new CoreSecretProtector(base64Key);
        }
        catch (ArgumentException exception) when (!string.IsNullOrWhiteSpace(base64Key))
        {
            throw new ArgumentException(
                $"秘密の鍵（{UnconfiguredSecretProtector.SettingName}）は Base64 の 32 バイト（256 ビット）で与えてください。{exception.Message}",
                nameof(base64Key), exception);
        }
    }

    public bool IsConfigured => true;

    public string Protect(string plainText, string context) => _inner.Protect(plainText, context);

    public string Unprotect(string protectedText, string context)
    {
        ArgumentException.ThrowIfNullOrEmpty(protectedText);
        ArgumentException.ThrowIfNullOrEmpty(context);

        return _inner.Unprotect(protectedText, context)
            ?? throw new CryptographicException("暗号文を復号できません（改ざん・別の文脈・別の鍵・壊れた暗号文のいずれか）。");
    }
}
