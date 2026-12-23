using System.IO;
using System.Net;
using System.Net.Http;

namespace Seq.App.Teams;

public sealed partial class TeamsApp
{
    /// <inheritdoc />
    protected override void OnAttached()
    {
        _log = Log.ForContext("Seq.App", App.Title);

        _httpClientHandler = new HttpClientHandler();
        if (!string.IsNullOrEmpty(WebProxy))
        {
            ICredentials? credentials = null;
            if (!string.IsNullOrEmpty(WebProxyUserName))
            {
                credentials = new NetworkCredential(WebProxyUserName, WebProxyPassword);
            }
            _httpClientHandler.Proxy = new WebProxy(WebProxy, BypassOnLocal: false, BypassList: null, credentials);
            _httpClientHandler.UseProxy = true;
        }
        else
        {
            _httpClientHandler.UseProxy = false;
        }

        var resourceName = UseTeamsStyles
            ? "Seq.App.Teams.AdaptiveCard.Resources.default-template-styles.json"
            : "Seq.App.Teams.AdaptiveCard.Resources.default-template.json";
        using var stream = GetType().Assembly.GetManifestResourceStream(resourceName);
        using var reader = new StreamReader(stream!);
        _defaultTemplate = reader.ReadToEnd();

        RegisterCustomFunctions();
    }
}