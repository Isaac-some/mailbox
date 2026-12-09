using System.Globalization;
using System.Net;
using MailArchiver.Models;
using MailArchiver.Utilities;

namespace MailArchiver.Services;

public static class MailSyncDiagnosticReport
{
    public static string OperationLabel(string operation) => operation switch
    {
        "Synchronize" => "收取邮件",
        "FullResync" => "重新同步",
        "ValidateConnection" => "验证连接",
        "VerifyCredential" => "导入后验证",
        "PrepareSending" => "验证发件",
        _ => "未识别的邮箱操作"
    };

    public static string Format(SyncFailureRecord record, string emailAddress, MailProviderKind? provider,
        string? imapHost, int? imapPort, MailAuthenticationMethod incomingAuth, DateTime lastSync, string version)
    {
        var time = DateTimeHelper.EnsureUtc(record.OccurredAtUtc);
        var source = record.Trigger switch
        {
            MailSyncTrigger.Manual => "用户操作触发，例如打开邮箱、刷新或重新同步",
            MailSyncTrigger.Automatic => "应用后台任务触发，例如批量校验导入的邮箱",
            _ => "历史记录未记录触发来源"
        };
        var auth = incomingAuth switch
        {
            MailAuthenticationMethod.Password => "密码或应用专用密码",
            MailAuthenticationMethod.OAuth2 => "OAuth 2.0 令牌授权",
            _ => "未记录"
        };
        var host = PublicMailHost(imapHost);
        var configuration = host is not null && imapPort is > 0 and <= 65535
            ? $"IMAP（收件协议）服务器 {host}，端口 {imapPort}"
            : "未记录可分享的 IMAP 服务器地址";
        var outcome = lastSync > DateTime.UnixEpoch && DateTimeHelper.EnsureUtc(lastSync) > time
            ? $"该邮箱之后至少成功同步过一次。最新一次成功时间为 {FormatUtc(lastSync)}。"
            : "当前没有晚于这次失败的成功同步记录。";
        var evidence = ExplainEvidence(record);

        return $"""
            邮箱助手故障报告
            报告生成版本 v{version}，故障环境为运行邮箱助手的设备或服务器。
            故障记录时间 {FormatUtc(time)}
            邮箱 {emailAddress}
            服务商 {provider?.ToString() ?? "未记录"}
            操作 {OperationLabel(record.Operation)}
            触发来源 {source}

            应用如何判定这次失败
            {ExplainStage(record.FailureStage)}
            {ExplainCode(record.ErrorCode)}

            当时留下的诊断证据
            {evidence}

            生成报告时的账号配置
            {configuration}。当前配置的收件认证方式为{auth}。这是查看报告时的配置，故障当时实际使用的通道以诊断证据为准。
            {outcome}

            请根据记录区分可确认的现象、可能原因和需要补充的证据，并给出优先检查的步骤。
            """;
    }

    internal static string? PublicMailHost(string? host) => host?.ToLowerInvariant() switch
    {
        "imap.gmail.com" or "imap.mail.yahoo.com" or "imap.gmx.com" or "imap.gmx.net" or "outlook.office365.com"
            => host.ToLowerInvariant(),
        _ => null
    };

    private static string FormatUtc(DateTime time) =>
        DateTimeHelper.EnsureUtc(time).ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

    private static string ExplainStage(string stage) => stage switch
    {
        nameof(MailFailureStage.CredentialValidation) => "应用检查本地导入的凭据格式时发现问题。",
        nameof(MailFailureStage.ProxyHandshake) => "尝试通过代理建立邮件连接时失败。",
        nameof(MailFailureStage.TargetConnect) => "应用将这次错误归为连接或网络传输失败。仅这一分类无法判断连接是否已建立、是否已开始登录。",
        nameof(MailFailureStage.Tls) => "建立 TLS 加密连接或验证服务器证书时失败。",
        nameof(MailFailureStage.ProtocolGreeting) => "应用收到了无法按预期处理的邮件协议响应。旧记录可能没有具体命令。",
        nameof(MailFailureStage.Authentication) => "邮箱登录、令牌授权或收件权限检查未通过。",
        nameof(MailFailureStage.RateLimit) => "任务受到访问频率或同步配额限制。具体来源以记录到的状态码为准。",
        nameof(MailFailureStage.Cancelled) => "同步中途停止。记录可能无法区分主动取消和超时。",
        _ => "记录未能细分失败环节。"
    };

    private static string ExplainCode(string code) => code switch
    {
        nameof(MailFailureCode.GmailCredentialFormatInvalid) => "Gmail 应用专用密码在去掉空白后不是预期的 16 位。",
        nameof(MailFailureCode.AuthenticationRejected) => "应用记录到认证被拒绝。凭据失效、账号限制或授权方式不匹配都可能导致拒绝。",
        nameof(MailFailureCode.ReceivingAuthorizationRejected) => "Outlook 可用的收件通道未通过授权，可能涉及 Microsoft Graph 权限或 IMAP 登录。",
        nameof(MailFailureCode.ProxyUnavailable) => "代理未成功建立到邮件服务端口的连接。记录未确认代理拒绝的具体原因。",
        nameof(MailFailureCode.TargetUnavailable) => "目标连接或数据传输未完成，单凭分类无法区分本机网络、代理路径和服务商响应。",
        nameof(MailFailureCode.TlsFailed) => "应用无法建立可信的加密会话，需要结合证书或握手证据区分原因。",
        nameof(MailFailureCode.ProtocolFailed) => "邮件协议操作失败，具体原因以服务器状态和记录到的操作为准。",
        nameof(MailFailureCode.RateLimited) => "应用将这次中断归类为限流或配额限制。无明确状态码时，无法确定限制来自哪里。",
        nameof(MailFailureCode.Cancelled) => "这次尝试未完整执行。",
        _ => "记录未提供足以确定原因的错误分类。"
    };

    private static string ExplainEvidence(SyncFailureRecord record)
    {
        // Interpret a closed set of signals. Never copy free-form server responses or exception messages.
        var signals = new[] { record.ExceptionCategory }
            .Concat(record.DiagnosticDetail?.Split(" / ", StringSplitOptions.RemoveEmptyEntries) ?? [])
            .Select(DescribeSignal)
            .OfType<string>()
            .Distinct()
            .ToArray();
        return signals.Length == 0
            ? "这条记录没有保存可进一步判读的底层状态、服务器响应码或连接步骤。"
            : string.Join("\n", signals.Select(signal => $"- {signal}"));
    }

    private static string? DescribeSignal(string signal)
    {
        var known = signal switch
        {
            "TimeoutException" or "Socket TimedOut" => "底层报超时，操作未在规定时间内完成。",
            "Socket HostNotFound" or "Socket NoData" or "Socket TryAgain" => "系统未能解析服务器域名，或 DNS 查询未完成。",
            "Socket ConnectionRefused" => "系统收到连接拒绝，目标端口未接受这次连接。",
            "Socket ConnectionReset" or "Socket ConnectionAborted" => "建立中的连接被重置或中断。",
            "Socket NetworkUnreachable" or "Socket HostUnreachable" => "系统报告网络或目标主机不可达。",
            "SslHandshakeException" => "邮件客户端记录了 TLS 握手失败。",
            "AuthenticationException" => "底层报告认证失败，具体是邮箱认证还是证书认证需结合失败环节判断。",
            "ProxyProtocolException" => "代理协议交互失败。",
            "IMAP No" => "IMAP 服务器返回 NO，表示命令被拒绝或执行失败。",
            "IMAP Bad" => "IMAP 服务器返回 BAD，表示命令或协议状态不被接受。",
            "IMAP Bye" => "IMAP 服务器返回 BYE，表示服务器结束会话。",
            "IOException" => "网络流或其他输入输出操作异常，原始异常未保留更具体的数据。",
            "TaskCanceledException" or "OperationCanceledException" => "底层操作被取消，记录没有确认取消来源。",
            "IMAP connect" => "异常发生在连接 IMAP 服务器的调用中，尚未进入邮箱登录。",
            "IMAP authenticate" => "IMAP 连接已建立，异常发生在随后执行的登录或令牌获取调用中。",
            _ => null
        };
        if (known is not null)
            return known;

        foreach (var prefix in new[] { "Graph HTTP ", "OAuth HTTP ", "HTTP ", "SMTP " })
        {
            if (!signal.StartsWith(prefix, StringComparison.Ordinal) || signal.Length < prefix.Length + 3 ||
                !int.TryParse(signal.AsSpan(prefix.Length, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var status))
                continue;
            var suffix = signal[(prefix.Length + 3)..];
            if (prefix == "Graph HTTP " && suffix.StartsWith(", Retry-After ", StringComparison.Ordinal)
                && suffix.EndsWith('s') && int.TryParse(suffix.AsSpan(14, suffix.Length - 15),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                return $"Microsoft Graph 收件接口返回 HTTP {status}。记录中的重试等待时间为 {seconds} 秒。";
            if (suffix.Length != 0)
                continue;
            if (prefix == "SMTP " && status is >= 400 and <= 599)
                return $"SMTP 发件服务器返回 {status}。{(status < 500 ? "这是暂时失败状态。" : "这是永久失败或当前请求被拒绝的状态。")}";
            if (prefix == "SMTP " || status is < 400 or > 599)
                continue;
            var meaning = status switch
            {
                401 => "请求未通过身份认证。",
                403 => "访问被拒绝，可能涉及权限或服务策略。",
                404 => "请求的接口或资源未找到。",
                429 => "请求过多，接口返回限流状态。",
                >= 500 => "服务器或网关报告处理失败。",
                _ => "接口未能完成请求。"
            };
            var endpoint = prefix == "Graph HTTP " ? "Microsoft Graph 收件接口"
                : prefix == "OAuth HTTP " ? "OAuth 令牌接口" : "HTTP 接口";
            return $"{endpoint}返回 HTTP {status}。{meaning}";
        }
        return null;
    }
}
