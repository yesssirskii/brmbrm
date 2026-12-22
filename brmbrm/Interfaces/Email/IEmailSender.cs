namespace BrmBrm.Interfaces;

/// <summary>
/// With a <paramref name="Template"/>, Resend builds the email from the template stored there.
/// Html and Text are then only the backup, for when Resend refuses the template.
/// </summary>
public record EmailMessage(string To, string Subject, string Html, string Text, EmailTemplate? Template = null);

/// <summary>A published Resend template. Values go into its HTML as they are, so encode anything a user typed.</summary>
public record EmailTemplate(string Id, IReadOnlyDictionary<string, string> Variables);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}
