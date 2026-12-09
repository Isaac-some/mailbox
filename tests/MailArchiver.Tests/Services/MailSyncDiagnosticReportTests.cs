using MailArchiver.Models;
using MailArchiver.Services;

namespace MailArchiver.Tests.Services;

public sealed class MailSyncDiagnosticReportTests
{
    [Fact]
    public void Legacy_timeout_explains_the_evidence_and_records_a_later_success()
    {
        var time = new DateTime(2026, 12, 9, 1, 49, 13, DateTimeKind.Utc);
        var report = MailSyncDiagnosticReport.Format(new SyncFailureRecord
        {
            Operation = "Synchronize",
            ErrorCode = "TargetUnavailable",
            FailureStage = "TargetConnect",
            ExceptionCategory = "TimeoutException",
            OccurredAtUtc = time,
            JobId = "internal-job-id"
        }, "sample@gmail.com", MailProviderKind.Gmail, "imap.gmail.com", 993,
            MailAuthenticationMethod.Password, time.AddMinutes(38), "2.4.7");

        Assert.Contains("历史记录未记录触发来源", report);
        Assert.Contains("底层报超时", report);
        Assert.Contains("无法判断连接是否已建立", report);
        Assert.Contains("imap.gmail.com，端口 993", report);
        Assert.Contains("2026-12-09 02:27:13 UTC", report);
        Assert.DoesNotContain("TargetUnavailable", report);
        Assert.DoesNotContain("TargetConnect", report);
        Assert.DoesNotContain("internal-job-id", report);
    }

    [Fact]
    public void Report_explains_connection_step_and_protocol_status_and_omits_untrusted_details()
    {
        var exception = new HttpRequestException("Bearer secret-token", null, System.Net.HttpStatusCode.Forbidden);
        exception.Data["MailArchiver.ImapStep"] = "IMAP authenticate";
        var failure = MailConnectionFailurePolicy.Classify(exception);
        var report = MailSyncDiagnosticReport.Format(new SyncFailureRecord
        {
            Trigger = MailSyncTrigger.Manual,
            Operation = "Synchronize",
            DiagnosticDetail = failure.DiagnosticDetail + " / HTTP 404 private-server-secret",
            ExceptionCategory = failure.ExceptionCategory
        }, "sample@example.test", MailProviderKind.Custom, "private-server-secret", 993,
            MailAuthenticationMethod.OAuth2, DateTime.UnixEpoch, "2.4.7");

        Assert.Contains("用户操作触发", report);
        Assert.Contains("HTTP 403。访问被拒绝", report);
        Assert.Contains("IMAP 连接已建立", report);
        Assert.DoesNotContain("secret", report);
        Assert.DoesNotContain("HTTP 404", report);
    }
}
