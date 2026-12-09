using MailArchiver.Models;

namespace MailArchiver.ViewModels;

public sealed record MailSyncLogViewModel(
    int AccountId,
    string EmailAddress,
    DateTime LastSync,
    MailSyncTrigger Trigger,
    IReadOnlyList<SyncFailureRecord> Failures);
