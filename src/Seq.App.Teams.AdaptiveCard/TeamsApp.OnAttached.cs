using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Seq.App.Teams;

public sealed partial class TeamsApp
{
    /// <inheritdoc />
    protected override void OnAttached()
    {
        _log = Log.ForContext("Seq.App", App.Title);

        _logEventLevels = ParseLogEventLevels(LogEventLevels);
        _excludedProperties = ParseExcludedProperties(PropertiesToExclude);
        _client = CreateHttpClient();

        var resourceName = UseTeamsStyles
            ? "Seq.App.Teams.AdaptiveCard.Resources.default-template-styles.json"
            : "Seq.App.Teams.AdaptiveCard.Resources.default-template.json";
        using var stream = GetType().Assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        _defaultTemplate = reader.ReadToEnd();

        RegisterCustomFunctions();
    }

    private HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler();
        if (!string.IsNullOrEmpty(WebProxy))
        {
            ICredentials? credentials = null;
            if (!string.IsNullOrEmpty(WebProxyUserName))
            {
                credentials = new NetworkCredential(WebProxyUserName, WebProxyPassword);
            }

            handler.Proxy = new WebProxy(WebProxy, BypassOnLocal: false, BypassList: null, credentials);
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }

        var client = new HttpClient(handler, disposeHandler: true);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }
}