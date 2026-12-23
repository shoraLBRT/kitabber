using System.Net;
using System.Net.Http.Json;
using Platform.Testing.Containers;

namespace Platform.Api.Tests;

/// <summary>
/// A test takes a letter by its kind, not by its place (#641): two letters asked for one after another are sent in
/// parallel and may reach Mailpit in the other order. Mailpit itself is played by a handler, so Docker is not needed.
/// </summary>
public sealed class MailpitClientTests
{
    private const string _recipient = "owner@example.com";
    private const string _registration = "Код подтверждения почты: 111111";
    private const string _signIn = "Код для входа: 222222";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LetterIsTakenByItsKindWhenAnEarlierOneArrivesAfterIt()
    {
        // The registration letter was asked for first and arrived last.
        using var mailbox = new Mailbox([_signIn, _registration]);
        using var mailpit = new MailpitClient(Mailbox.Address, mailbox);

        // The place says nothing about the kind: the last to arrive is not the last asked for.
        Assert.Equal(_registration, (await mailpit.SearchAsync(_recipient, Ct))[0].Subject);

        Assert.Equal(_signIn, (await mailpit.WaitForAsync(_recipient, "Код для входа", 1, _timeout, Ct)).Subject);
        Assert.Equal(_registration, (await mailpit.WaitForAsync(_recipient, "Код подтверждения", 1, _timeout, Ct)).Subject);
    }

    [Fact]
    public async Task LettersOfAnotherKindAreNotWaitedForInstead()
    {
        // Two letters are there, but the second sign-in code comes only later.
        using var mailbox = new Mailbox(
            [_signIn, _registration], [_signIn, _registration], [_signIn, _registration, "Код для входа: 333333"]);
        using var mailpit = new MailpitClient(Mailbox.Address, mailbox);

        var second = await mailpit.WaitForAsync(_recipient, "Код для входа", 2, _timeout, Ct);

        Assert.Equal("Код для входа: 333333", second.Subject);
    }

    // The Mailpit API over the subjects that have arrived, in the order of arrival: each search sees the next state, and
    // the last one stays. The id of a letter is its place.
    private sealed class Mailbox(params string[][] states) : HttpMessageHandler
    {
        public static readonly Uri Address = new("http://mailpit.test/");

        private int _searches;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            object body;
            if (path == "/api/v1/search")
            {
                var arrived = states[Math.Min(_searches++, states.Length - 1)];
                body = new { messages = arrived.Select((subject, i) => new { ID = $"{i}", Subject = subject }).Reverse() };
            }
            else
            {
                var id = path[(path.LastIndexOf('/') + 1)..];
                body = new { ID = id, Subject = states[^1][int.Parse(id, System.Globalization.CultureInfo.InvariantCulture)] };
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(body, options: new System.Text.Json.JsonSerializerOptions()),
            });
        }
    }
}
