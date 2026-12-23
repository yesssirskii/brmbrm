using BrmBrm.Common;
using BrmBrm.Interfaces;
using Microsoft.Extensions.Options;

namespace BrmBrm.Services;

/// <summary>
/// Emails the team about money problems nobody would otherwise notice (failed refunds and payouts, disputes).
/// Goes to Email:AlertTo; without it, the problem is only in the log. Never put personal data in an alert.
/// </summary>
public class AlertService(EmailQueue emails, IOptions<EmailOptions> options, ILogger<AlertService> logger)
{
    public void Send(string subject, string text)
    {
        logger.LogError("Alert: {Subject}. {Text}", subject, text);
        if (options.Value.AlertTo is { Length: > 0 } to)
            emails.Enqueue(new EmailMessage(to, $"BrmBrm alert: {subject}", $"<p>{System.Net.WebUtility.HtmlEncode(text)}</p>", text));
    }
}
