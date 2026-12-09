using MailArchiver.Models;

namespace MailArchiver.ViewModels;

public sealed record MailSyncLogViewModel(
    int AccountId,
    string EmailAddress,
    DateTime LastSync,
    MailProviderKind? Provider,
    string? ImapHost,
    int? ImapPort,
    MailAuthenticationMethod IncomingAuth,
    MailSyncTrigger Trigger,
    IReadOnlyList<SyncFailureRecord> Failures);
