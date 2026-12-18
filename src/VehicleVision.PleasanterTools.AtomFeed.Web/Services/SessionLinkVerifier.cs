using Microsoft.Extensions.Primitives;
using SessionLink = VehicleVision.PleasanterTools.SessionLink;

namespace VehicleVision.PleasanterTools.AtomFeed.Web.Services;

/// <summary>Pleasanter が返した本人（Pleasanter のログインの本人確認の結果）。</summary>
public sealed record PleasanterSsoIdentity(int TenantId, int UserId, string LoginId, string? Name, int? DeptId);

/// <summary>本人確認の結果の種類。</summary>
public enum PleasanterSsoStatus
{
    /// <summary>本人と確かめられた（許可する所属の指定があれば、それも満たす）。</summary>
    Authenticated,

    /// <summary>未ログイン（cookie が無い・期限切れ）。</summary>
    Unauthenticated,

    /// <summary>ログインしているが、許可する組織・グループに該当しない。</summary>
    NotAllowed,

    /// <summary>Pleasanter が利用者の API 利用を許していない（HTTP 403）。Pleasanter の管理者が許可するまで、結果は変わらない。</summary>
    ApiUnavailable,

    /// <summary>Pleasanter に問い合わせられない・応答が想定外。</summary>
    UpstreamError,
}

/// <summary>本人確認の結果。<paramref name="Reason"/> は監査ログに残す短い理由（英小文字とハイフン）。画面へは出さない。</summary>
public sealed record PleasanterSsoVerification(PleasanterSsoStatus Status, PleasanterSsoIdentity? Identity = null, string? Reason = null)
{
    public static PleasanterSsoVerification Unauthenticated(string reason) => new(PleasanterSsoStatus.Unauthenticated, Reason: reason);

    public static PleasanterSsoVerification Error(string reason) => new(PleasanterSsoStatus.UpstreamError, Reason: reason);
}

/// <summary>Pleasanter のログインの設定。管理画面の項目と、本人確認の接続の項目（有効にする前は空でもよい）。</summary>
/// <param name="Admin">管理画面で決める項目（有効か・ログインの URL・自動登録・許可する所属など）。</param>
/// <param name="Connection">本人確認の接続の項目（内部 URL・cookie の名前・待ち時間）。無効で内部 URL が空なら <c>null</c>。</param>
public sealed record PleasanterSsoConfig(
    SessionLink.PleasanterSsoAdminSettings Admin,
    SessionLink.PleasanterSsoOptions? Connection);

/// <summary>Pleasanter のログインの本人確認と所属の確認を、共有部品 SessionLink で行う（Issue #192・#203）。</summary>
/// <remarks>
/// <para>
/// <b>cookie の選別・本人確認（<c>POST /api/users/get</c> を <c>Own</c> で絞る）・所属の取得と判定は SessionLink に任せる。</b>
/// 本アプリが持つのは、結果を入口・再検証が使う形（<see cref="PleasanterSsoVerification"/>）へ写すことだけ。
/// 設定の読み取りは SessionLink の <see cref="SessionLink.PleasanterSsoAdminSettings"/>・<see cref="SessionLink.PleasanterSsoOptions"/>（<see cref="PleasanterSsoConfig"/>）。
/// </para>
/// <para>
/// 転送する cookie は、設定の名前の<b>完全一致</b>（と ASP.NET Core の分割 <c>C1</c>…）。本アプリの cookie（<c>atomfeed_</c>）に重なる名前は、設定の読み取りが拒否する。
/// </para>
/// <para>
/// 所属は、本人の cookie で Pleasanter に聞く（<c>api/groups/get</c>。直接・組織経由・入れ子の所属は Pleasanter が展開済み）。
/// 許可する組織・グループは、SessionLink の許可の一覧（<see cref="SessionLink.LoginAccessEvaluator"/>）で判定する。
/// </para>
/// <para>
/// ⚠️ <b>利用者の API 利用が禁止されている（403）ときは、本アプリの API キーでの代わりの確認をしない</b>（Issue #203 で廃止）。
/// その利用者はログインできず、<see cref="PleasanterSsoStatus.ApiUnavailable"/> を返す。Pleasanter の管理者が API の利用を許可するまで、結果は変わらない。
/// </para>
/// <para>
/// <b>SessionLink の client は要求ごとに作る。</b> 設定（内部 URL・cookie の名前・待ち時間）は管理画面から再起動なしで変わるため。
/// ハンドラーは <see cref="IHttpMessageHandlerFactory"/> のもの（cookie を覚えない・転送を追わない。<c>Program.cs</c> が登録する）を使い回し、
/// SessionLink が client と一緒に破棄しないように包んで渡す。
/// </para>
/// </remarks>
/// <param name="handlers">ハンドラーの工場。名前は <see cref="HttpClientName"/>。</param>
/// <param name="logger">ログの出し先。</param>
public sealed class SessionLinkVerifier(
    IHttpMessageHandlerFactory handlers,
    ILogger<SessionLinkVerifier> logger,
    IConfiguration? appConfiguration = null)
{
    /// <summary>Pleasanter への問い合わせに使う名前付きハンドラーの名前（cookie を覚えない・転送を追わない）。</summary>
    public const string HttpClientName = "VehicleVision.AtomFeed.PleasanterSso";

    /// <summary>要求の cookie で、Pleasanter に本人を聞く。許可する所属の指定があれば、所属も確かめる。</summary>
    /// <param name="cookieHeaders">ブラウザから届いた <c>Cookie</c> ヘッダの生値。</param>
    /// <param name="config">本アプリの Pleasanter のログインの設定。</param>
    /// <param name="cancellationToken">要求の取り消し。</param>
    public async Task<PleasanterSsoVerification> VerifyAsync(
        StringValues cookieHeaders,
        PleasanterSsoConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        var settings = config.Admin;
        if (!settings.Enabled || config.Connection is not { } connection)
        {
            return PleasanterSsoVerification.Error("disabled");
        }

        using var client = new SessionLink.PleasanterSsoClient(
            // 本アプリは、突き合わせの結果が確かなものだけを通す（厳格な検証）
            connection with { StrictVerification = true },
            new PooledHandler(handlers.CreateHandler(HttpClientName)));

        string[] headers = [.. cookieHeaders.OfType<string>()];
        if (client.GetForwardingCookie(headers) is null)
        {
            // **送るものが無ければ聞くまでもない。** 名前の違う cookie・値の不正な cookie・長すぎる cookie も、ここで落ちる
            return PleasanterSsoVerification.Unauthenticated("no-cookie");
        }

        var session = await client.VerifyAsync(headers, cancellationToken: cancellationToken).ConfigureAwait(false);
        switch (session.Status)
        {
            case SessionLink.SessionCheck.NotLoggedIn:
                // 0.6.0 から FailureReason に Unauthorized（401）などが付くが、判定は Status だけで行い、印も変えない（Issue #195）
                logger.LogInformation("Pleasanter は未ログインと答えました。");
                return PleasanterSsoVerification.Unauthenticated("not-logged-in");

            case SessionLink.SessionCheck.ApiUnavailable:
                logger.LogInformation("Pleasanter が利用者の API 利用を許していないため、ログインできません。Pleasanter の管理者へ API の利用の許可を依頼してください。");
                return new PleasanterSsoVerification(PleasanterSsoStatus.ApiUnavailable, Reason: "api-unavailable");

            case SessionLink.SessionCheck.Verified when session.TenantId is { } tenantId:
                break;

            default:
                var reason = ReasonOf(session.FailureReason);
                logger.LogWarning("Pleasanter の本人確認が成り立ちませんでした（{Reason}）。", reason);
                return PleasanterSsoVerification.Error(reason);
        }

        var privileged = appConfiguration is not null && appConfiguration.GetValue<int?>("PleasanterSso:PrivilegedTenantId") == session.TenantId.Value
            && appConfiguration.GetSection("PleasanterSso:PrivilegedUsers").Get<string[]>() is { } privilegedUsers
            && privilegedUsers.Contains(session.LoginId, StringComparer.Ordinal);
        var requireTenantManager = appConfiguration?.GetValue<bool>("PleasanterSso:RequireTenantManager") == true;
        var tenantManagerOrPolicy = appConfiguration?.GetValue<bool>("PleasanterSso:TenantManagerOrLoginPolicy") == true;
        if (!privileged && requireTenantManager && (session.TenantManager != true || tenantManagerOrPolicy))
        {
            return new PleasanterSsoVerification(PleasanterSsoStatus.NotAllowed, Reason: "tenant-manager-required");
        }

        if (!privileged && !(tenantManagerOrPolicy && session.TenantManager == true))
        {
            var policy = appConfiguration?.GetSection("PleasanterSso:LoginPolicy")
                .Get<SessionLink.LoginPolicyRules>(o => o.ErrorOnUnknownConfiguration = true);
            if (policy is null && tenantManagerOrPolicy)
            {
                return new PleasanterSsoVerification(PleasanterSsoStatus.NotAllowed, Reason: "login-policy-denied");
            }

            if (policy is not null)
            {
                var outcome = await client.EvaluateLoginPolicyAsync(
                    headers, session.TenantId.Value, session, policy, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!outcome.Allowed)
                {
                    return outcome.Membership switch
                    {
                        SessionLink.MembershipCheck.Found => new PleasanterSsoVerification(PleasanterSsoStatus.NotAllowed, Reason: "login-policy-denied"),
                        SessionLink.MembershipCheck.NotLoggedIn => PleasanterSsoVerification.Unauthenticated("membership-not-logged-in"),
                        SessionLink.MembershipCheck.ApiUnavailable => PleasanterSsoVerification.Error("membership-api-unavailable"),
                        _ => PleasanterSsoVerification.Error("membership-failed"),
                    };
                }
            }
        }

        var identity = new PleasanterSsoIdentity(
            session.TenantId.Value, session.UserId, session.LoginId.Trim(), session.DisplayName, session.DeptId);
        if (!settings.HasMembershipRestriction)
        {
            LogAuthenticated(identity);
            return new PleasanterSsoVerification(PleasanterSsoStatus.Authenticated, identity);
        }

        var rules = settings.ToLoginAccessRules();
        var membership = await client.GetMembershipAsync(
            headers,
            identity.TenantId,
            session,
            rules.NeedsGroups
                ? SessionLink.MembershipScope.DepartmentId | SessionLink.MembershipScope.Groups
                : SessionLink.MembershipScope.DepartmentId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        switch (membership.Status)
        {
            case SessionLink.MembershipCheck.Found when membership.Membership is { } found:
                var decision = SessionLink.LoginAccessEvaluator.Evaluate(rules, identity.TenantId, identity.UserId, found);
                if (!decision.Allowed)
                {
                    logger.LogInformation("Pleasanter SSO の許可した所属に該当しないため拒否しました（{Reason}）。", decision.Reason);
                    return new PleasanterSsoVerification(PleasanterSsoStatus.NotAllowed, Reason: "membership-not-allowed");
                }

                LogAuthenticated(identity);
                return new PleasanterSsoVerification(PleasanterSsoStatus.Authenticated, identity);

            case SessionLink.MembershipCheck.NotLoggedIn:
                return PleasanterSsoVerification.Unauthenticated("membership-not-logged-in");

            case SessionLink.MembershipCheck.ApiUnavailable:
                logger.LogWarning("Pleasanter が所属の問い合わせを許していないため、所属を確かめられませんでした。");
                return PleasanterSsoVerification.Error("membership-api-unavailable");

            default:
                logger.LogWarning("Pleasanter から所属を取得できませんでした。");
                return PleasanterSsoVerification.Error("membership-failed");
        }
    }

    /// <summary>SessionLink の失敗の理由を、監査ログに残す短い理由（英小文字とハイフン）へ写す。<b>画面へは出さない。</b></summary>
    /// <remarks>
    /// SessionLink 0.6.0 から、未ログイン（<c>SessionCheck.NotLoggedIn</c>）にも理由（<c>NoCookie</c>・<c>Unauthorized</c>）が付く（Issue #195）。
    /// 本アプリは未ログインを <c>Status</c> で判定するので、ここへは来ない。来ても、未ログインの既存の印（<c>no-cookie</c>・<c>not-logged-in</c>）にそろえる。
    /// </remarks>
    public static string ReasonOf(SessionLink.SessionFailureReason reason) => reason switch
    {
        SessionLink.SessionFailureReason.NoCookie => "no-cookie",
        SessionLink.SessionFailureReason.Unauthorized => "not-logged-in",
        SessionLink.SessionFailureReason.Redirect => "redirect",
        SessionLink.SessionFailureReason.NotJson => "not-json",
        SessionLink.SessionFailureReason.UnexpectedStatus => "unexpected-status",
        SessionLink.SessionFailureReason.ResponseTooLarge => "too-large",
        SessionLink.SessionFailureReason.Timeout => "timeout",
        SessionLink.SessionFailureReason.Unreachable => "unreachable",
        SessionLink.SessionFailureReason.UnexpectedShape => "unexpected-shape",
        SessionLink.SessionFailureReason.NotSingle => "not-single",
        _ => "failed",
    };

    private void LogAuthenticated(PleasanterSsoIdentity identity) =>
        logger.LogInformation(
            "Pleasanter が本人を返しました（TenantId {TenantId}、UserId {UserId}）。",
            identity.TenantId,
            identity.UserId);

    /// <summary>SessionLink は渡されたハンドラーを client と一緒に破棄する。工場のハンドラーの寿命は工場に任せる。</summary>
    private sealed class PooledHandler(HttpMessageHandler handler) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker invoker = new(handler, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            invoker.SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                invoker.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
