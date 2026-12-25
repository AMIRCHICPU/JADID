using System.Net;
using System.Reflection;

namespace ParvazDM.Core.Engine;

public enum ProxyMode
{
    None = 0,
    System = 1,
    Manual = 2,
}

public sealed record ProxySettings
{
    public ProxyMode Mode { get; init; } = ProxyMode.System;
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 8080;
    public string? UserName { get; init; }
    /// <summary>Never persisted by Core; the app reads it from Windows Credential Manager.</summary>
    public string? Password { get; init; }
    public bool BypassLocal { get; init; } = true;
}

/// <summary>Builds the HttpClient the engine uses. One instance should be shared and rebuilt only when proxy settings change.</summary>
public static class HttpClientProvider
{
    public static string UserAgent { get; } =
        $"ParvazDM/{Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"} (Windows NT 10.0; Win64; x64)";

    public static HttpClient Create(ProxySettings? proxy = null, HttpMessageHandler? innerForTests = null)
    {
        HttpMessageHandler handler = innerForTests ?? CreateHandler(proxy ?? new ProxySettings());
        var client = new HttpClient(handler, disposeHandler: true)
        {
            // Per-request deadlines are applied by the engine; a global timeout would kill long transfers.
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.AcceptEncoding.Clear(); // identity only, byte ranges must map to the file
        return client;
    }

    private static SocketsHttpHandler CreateHandler(ProxySettings proxy)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            MaxConnectionsPerServer = 64,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
            ConnectTimeout = TimeSpan.FromSeconds(20),
            EnableMultipleHttp2Connections = true,
            UseCookies = false,
        };

        switch (proxy.Mode)
        {
            case ProxyMode.None:
                handler.UseProxy = false;
                break;
            case ProxyMode.System:
                handler.UseProxy = true;
                handler.Proxy = WebRequest.GetSystemWebProxy();
                handler.DefaultProxyCredentials = CredentialCache.DefaultCredentials;
                break;
            case ProxyMode.Manual:
                if (string.IsNullOrWhiteSpace(proxy.Host)) throw new ArgumentException("Proxy host is required.", nameof(proxy));
                var webProxy = new WebProxy(proxy.Host.Trim(), proxy.Port) { BypassProxyOnLocal = proxy.BypassLocal };
                if (!string.IsNullOrEmpty(proxy.UserName))
                    webProxy.Credentials = new NetworkCredential(proxy.UserName, proxy.Password ?? string.Empty);
                handler.UseProxy = true;
                handler.Proxy = webProxy;
                break;
        }
        return handler;
    }
}
