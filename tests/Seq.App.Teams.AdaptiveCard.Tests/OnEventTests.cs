using NUnit.Framework;
using Seq.Apps;
using Seq.Apps.LogEvents;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LogEventLevel = Seq.Apps.LogEvents.LogEventLevel;
using SerilogLevel = Serilog.Events.LogEventLevel;

namespace Seq.App.Teams.Tests;

// drives the app the way the Seq host does: settings -> Attach -> OnAsync, with a local HTTP server as Teams
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
internal sealed class OnEventTests
{
    private const string TEMPLATE = /*lang=json,strict*/ "{\"level\":\"${Level}\",\"props\":\"${Properties}\"}";

    [Test]
    public async Task TestCardIsSentInTeamsEnvelope()
    {
        using var teams = new FakeTeams();
        var host = new FakeHost();
        var app = CreateApp(host, teams.Url);

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(host.Problems, Is.Empty);
        Assert.That(teams.Requests, Has.Count.EqualTo(1));

        using var message = JsonDocument.Parse(teams.Requests.Single());
        var attachment = message.RootElement.GetProperty("attachments")[0];
        var card = attachment.GetProperty("content");

        Assert.That(message.RootElement.GetProperty("type").GetString(), Is.EqualTo("message"));
        Assert.That(attachment.GetProperty("contentType").GetString(), Is.EqualTo("application/vnd.microsoft.card.adaptive"));
        Assert.That(card.GetProperty("level").GetString(), Is.EqualTo("Warning"));
        Assert.That(card.GetProperty("props").GetProperty("Simple").GetInt32(), Is.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task TestDefaultTemplates(bool useTeamsStyles)
    {
        using var teams = new FakeTeams();
        var host = new FakeHost();
        var app = CreateApp(host, teams.Url, a =>
        {
            a.CardTemplate = null;
            a.UseTeamsStyles = useTeamsStyles;
        });

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(host.Problems, Is.Empty);
        Assert.That(teams.Requests, Has.Count.EqualTo(1));
        Assert.That(teams.Requests.Single(), Does.Contain("AdaptiveCard"));
    }

    [TestCase(null, true)]
    [TestCase("", true)]
    [TestCase("Warning", true)]
    [TestCase("Error, Warning", true)]
    [TestCase("warning", true)]
    [TestCase("Error,Fatal", false)]
    [TestCase("error", false)]
    public async Task TestLevelFilter(string? levels, bool sent)
    {
        using var teams = new FakeTeams();
        var host = new FakeHost();
        var app = CreateApp(host, teams.Url, a => a.LogEventLevels = levels);

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(host.Problems, Is.Empty);
        Assert.That(teams.Requests, Has.Count.EqualTo(sent ? 1 : 0));
    }

    [Test]
    public async Task TestUnknownLevelIsReported()
    {
        using var teams = new FakeTeams();
        var host = new FakeHost();
        var app = CreateApp(host, teams.Url, a => a.LogEventLevels = "Error,Wrong,42");

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(teams.Requests, Is.Empty);
        Assert.That(host.Problems, Has.Count.EqualTo(2));
        Assert.That(host.Problems, Has.One.Contains("Wrong"));
        Assert.That(host.Problems, Has.One.Contains("42"));
    }

    [Test]
    public async Task TestExcludedProperties()
    {
        using var teams = new FakeTeams();
        var host = new FakeHost();
        var evt = CreateEvent();
        var app = CreateApp(
            host,
            teams.Url,
            a => a.PropertiesToExclude = "[Properties][Simple]\r\n[Properties][Nested][Secret]\n[Properties][Missing][Path]\n[Properties][Text][Path]");

        // send twice: exclusion must not depend on state left by the previous event
        await SendAsync(app, evt).ConfigureAwait(false);
        await SendAsync(app, evt).ConfigureAwait(false);

        Assert.That(host.Problems, Is.Empty);
        Assert.That(teams.Requests, Has.Count.EqualTo(2));

        foreach (var request in teams.Requests)
        {
            using var message = JsonDocument.Parse(request);
            var props = message.RootElement.GetProperty("attachments")[0].GetProperty("content").GetProperty("props");

            Assert.That(props.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(["Text", "Nested"]));
            Assert.That(props.GetProperty("Nested").EnumerateObject().Select(p => p.Name), Is.EquivalentTo(["Public"]));
        }

        // event data belongs to the host and must stay intact
        Assert.That(evt.Data.Properties.Keys, Is.EquivalentTo(["Simple", "Text", "Nested"]));
        Assert.That(((Dictionary<string, object?>)evt.Data.Properties["Nested"]).Keys, Is.EquivalentTo(["Secret", "Public"]));
    }

    [Test]
    public async Task TestInvalidExcludedPropertyIsReported()
    {
        using var teams = new FakeTeams();
        var host = new FakeHost();
        var app = CreateApp(host, teams.Url, a => a.PropertiesToExclude = "[Properties][Simple\\]");

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(host.Problems, Has.One.Contains("[Properties][Simple\\]"));
        Assert.That(teams.Requests.Single(), Does.Contain("Simple"));
    }

    [Test]
    public async Task TestServerErrorIsLogged()
    {
        using var teams = new FakeTeams { StatusCode = HttpStatusCode.BadRequest };
        var host = new FakeHost();
        var app = CreateApp(host, teams.Url);

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(host.Problems, Has.Count.EqualTo(1));
        Assert.That(host.Problems[0], Does.Contain("server replied 400 BadRequest: \"teams response\""));
    }

    [Test]
    public async Task TestTraceLogsServerReply()
    {
        using var teams = new FakeTeams();
        var host = new FakeHost();
        var app = CreateApp(host, teams.Url, a => a.TraceEnabled = true);

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(host.Messages, Has.One.EqualTo("Server replied 200 OK: \"teams response\""));
    }

    [TestCase(null)]
    [TestCase("not a url")]
    public async Task TestInvalidUrlIsLogged(string? url)
    {
        var host = new FakeHost();
        var app = CreateApp(host, url);

        await SendAsync(app, CreateEvent()).ConfigureAwait(false);

        Assert.That(host.Problems, Has.Count.EqualTo(1));
    }

    [Test]
    public void TestAppIsDisposable()
    {
        var app = CreateApp(new FakeHost(), "http://localhost/");

        // the Seq host disposes apps that implement IDisposable
        Assert.That(app, Is.InstanceOf<IDisposable>());
        Assert.DoesNotThrow(() => ((IDisposable)(object)app).Dispose());
    }

    private static TeamsApp CreateApp(FakeHost host, string? url, Action<TeamsApp>? configure = null)
    {
        var app = new TeamsApp
        {
            TeamsBaseUrl = url,
            CardTemplate = TEMPLATE,
        };

        configure?.Invoke(app);
        app.Attach(host);
        return app;
    }

    private static Task SendAsync(TeamsApp app, Event<LogEventData> evt)
    {
        return ((ISubscribeToAsync<LogEventData>)app).OnAsync(evt);
    }

    private static Event<LogEventData> CreateEvent()
    {
        return new(
            id: "event-id",
            eventType: 1,
            timestamp: new DateTime(2020, 1, 22, 18, 19, 59, DateTimeKind.Utc),
            new LogEventData()
            {
                Id = "event-id",
                Level = LogEventLevel.Warning,
                MessageTemplate = "template {message}",
                RenderedMessage = "rendered message",
                // same types as the Seq host uses
                Properties = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    { "Simple", 1 },
                    { "Text", "text" },
                    { "Nested", new Dictionary<string, object?>(StringComparer.Ordinal) { { "Secret", "secret" }, { "Public", "public" } } },
                },
            });
    }

    private sealed class FakeHost : IAppHost, ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public FakeHost()
        {
            Logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(this).CreateLogger();
        }

        public Apps.App App { get; } = new("app-id", "app title", new Dictionary<string, string>(StringComparer.Ordinal), ".");

        public Host Host { get; } = new("http://localhost", "instance name");

        public ILogger Logger { get; }

        public string StoragePath => ".";

        public IReadOnlyList<string> Messages => [.. _events.Select(Render)];

        public IReadOnlyList<string> Problems => [.. _events.Where(e => e.Level >= SerilogLevel.Warning).Select(Render)];

        public void Emit(LogEvent logEvent)
        {
            _events.Enqueue(logEvent);
        }

        private static string Render(LogEvent logEvent)
        {
            return logEvent.RenderMessage(CultureInfo.InvariantCulture);
        }
    }

    private sealed class FakeTeams : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly ConcurrentQueue<string> _requests = new();

        public FakeTeams()
        {
            (_listener, var port) = StartListener();
            Url = $"http://localhost:{port.ToString(CultureInfo.InvariantCulture)}/hook?sig=a%2Fb";
            _ = ServeAsync();
        }

        public string Url { get; }

        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;

        public IReadOnlyCollection<string> Requests => _requests;

        public void Dispose()
        {
            _listener.Close();
        }

        private static (HttpListener Listener, int Port) StartListener()
        {
            for (var attempt = 1; ; attempt++)
            {
                int port;
                using (var probe = new TcpListener(IPAddress.Loopback, 0))
                {
                    probe.Start();
                    port = ((IPEndPoint)probe.LocalEndpoint).Port;
                }

                var listener = new HttpListener();
                listener.Prefixes.Add($"http://localhost:{port.ToString(CultureInfo.InvariantCulture)}/");
                try
                {
                    listener.Start();
                    return (listener, port);
                }
                catch (HttpListenerException) when (attempt < 5)
                {
                    // another process took the port after the probe released it
                    listener.Close();
                }
            }
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    // listener is stopped
                    return;
                }

                using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                {
                    _requests.Enqueue(await reader.ReadToEndAsync().ConfigureAwait(false));
                }

                // the webhook url carries its signature in the query, so it must arrive unchanged
                var isExpectedUrl = string.Equals(context.Request.RawUrl, "/hook?sig=a%2Fb", StringComparison.Ordinal);
                context.Response.StatusCode = (int)(isExpectedUrl ? StatusCode : HttpStatusCode.NotFound);
                context.Response.Close("teams response"u8.ToArray(), willBlock: false);
            }
        }
    }
}
