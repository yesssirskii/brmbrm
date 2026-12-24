using BrmBrm.Common;
using BrmBrm.Interfaces;
using Microsoft.Extensions.Options;

namespace BrmBrm.Services;

/// <summary>
/// Emails the team about things nobody would otherwise notice: money problems (failed refunds and payouts, disputes) and new reports.
/// Goes to Email:AlertTo; without it, the problem is only in the log. Never put personal data in an alert.
/// </summary>
public class AlertService(EmailQueue emails, IOptions<EmailOptions> options, ILogger<AlertService> logger)
{
    public void Send(string subject, string text)
    {
        logger.LogError("Alert: {Subject}. {Text}", subject, text);
        Email(subject, text);
    }

    /// <summary>Something to act on that isn't an error, like a new report.</summary>
    public void Notify(string subject, string text)
    {
        logger.LogInformation("Alert: {Subject}. {Text}", subject, text);
        Email(subject, text);
    }

    private void Email(string subject, string text)
    {
        if (options.Value.AlertTo is { Length: > 0 } to)
            emails.Enqueue(new EmailMessage(to, $"BrmBrm alert: {subject}", $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>", text));
    }
}
