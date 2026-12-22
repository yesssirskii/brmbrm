using System.Net.Http.Headers;
using BrmBrm.Common;
using BrmBrm.Interfaces;
using Microsoft.Extensions.Options;

namespace BrmBrm.Services;

/// <summary>
/// Sends email through Resend's HTTP API (https://resend.com/docs/api-reference/emails/send-email).
/// HTTP rather than SMTP, because Railway doesn't allow outgoing SMTP on every plan.
/// </summary>
public class ResendEmailSender(HttpClient http, IOptions<EmailOptions> options, ILogger<ResendEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (message.Template is { } template)
        {
            using var templated = await PostAsync(new
            {
                from = options.Value.From,
                to = new[] { message.To },
                subject = message.Subject,
                template = new { id = template.Id, variables = template.Variables },
            }, ct);
            if (templated.IsSuccessStatusCode)
            {
                LogSent(message);
                return;
            }
            // A 4xx means nothing was sent, e.g. the template is a draft or a variable was renamed.
            // The code still has to arrive, so send the built-in design.
            if ((int)templated.StatusCode is < 400 or >= 500)
                throw await FailureAsync(templated, ct);
            logger.LogWarning("Resend refused the template {TemplateId}, sending the built-in design instead. {Error}",
                template.Id, (await FailureAsync(templated, ct)).Message);
        }

        // Resend doesn't accept html or text together with a template.
        using var response = await PostAsync(new
        {
            from = options.Value.From,
            to = new[] { message.To },
            subject = message.Subject,
            html = message.Html,
            text = message.Text,
        }, ct);
        if (!response.IsSuccessStatusCode)
            throw await FailureAsync(response, ct);
        LogSent(message);
    }

    private async Task<HttpResponseMessage> PostAsync(object payload, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ResendApiKey);
        return await http.SendAsync(request, ct);
    }

    private static async Task<HttpRequestException> FailureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        // Resend explains the problem in the body, e.g. an unverified domain. It never contains the key.
        var body = await response.Content.ReadAsStringAsync(ct);
        return new HttpRequestException($"Resend answered {(int)response.StatusCode}: {body}");
    }

    private void LogSent(EmailMessage message) =>
        logger.LogInformation("Sent the email \"{Subject}\" through Resend.", message.Subject.Split(':')[0]);
}
