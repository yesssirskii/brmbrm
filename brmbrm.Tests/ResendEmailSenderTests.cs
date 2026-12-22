using System.Net;
using System.Text.Json;
using BrmBrm.Common;
using BrmBrm.Interfaces;
using BrmBrm.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BrmBrm.Tests;

public class ResendEmailSenderTests
{
    private sealed class RecordingHandler(params HttpStatusCode[] answers) : HttpMessageHandler
    {
        public List<JsonElement> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement);
            return new HttpResponseMessage(answers[Bodies.Count - 1]) { Content = new StringContent("{}") };
        }
    }

    private static readonly EmailMessage Plain = new("ana@example.com", "Your BrmBrm code: 123456", "<p>123456</p>", "123456");

    private static readonly EmailMessage Templated = Plain with
    {
        Template = new EmailTemplate("template-id", new Dictionary<string, string> { ["NAME"] = "Ana", ["CODE"] = "123456" }),
    };

    private static Task SendAsync(RecordingHandler handler, EmailMessage message) =>
        new ResendEmailSender(new HttpClient(handler), Options.Create(new EmailOptions { ResendApiKey = "test" }),
            NullLogger<ResendEmailSender>.Instance).SendAsync(message, CancellationToken.None);

    [Fact]
    public async Task Sends_the_template_with_its_variables_and_no_html_or_text()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK);
        await SendAsync(handler, Templated);

        var body = Assert.Single(handler.Bodies);
        Assert.Equal("template-id", body.GetProperty("template").GetProperty("id").GetString());
        Assert.Equal("Ana", body.GetProperty("template").GetProperty("variables").GetProperty("NAME").GetString());
        Assert.Equal("123456", body.GetProperty("template").GetProperty("variables").GetProperty("CODE").GetString());
        Assert.Equal(Templated.Subject, body.GetProperty("subject").GetString());
        Assert.False(body.TryGetProperty("html", out _));
        Assert.False(body.TryGetProperty("text", out _));
    }

    [Fact]
    public async Task Sends_the_built_in_design_when_Resend_refuses_the_template()
    {
        var handler = new RecordingHandler(HttpStatusCode.UnprocessableEntity, HttpStatusCode.OK);
        await SendAsync(handler, Templated);

        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal(Templated.Html, handler.Bodies[1].GetProperty("html").GetString());
        Assert.False(handler.Bodies[1].TryGetProperty("template", out _));
    }

    [Fact]
    public async Task Does_not_send_again_when_Resend_has_a_server_error()
    {
        var handler = new RecordingHandler(HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(handler, Templated));
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task Sends_html_and_text_without_a_template()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK);
        await SendAsync(handler, Plain);

        var body = Assert.Single(handler.Bodies);
        Assert.Equal(Plain.Html, body.GetProperty("html").GetString());
        Assert.Equal(Plain.Text, body.GetProperty("text").GetString());
        Assert.False(body.TryGetProperty("template", out _));
    }
}
