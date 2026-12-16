using Microsoft.Extensions.DependencyInjection;

namespace Gleanvolt.Tesla.Link;

/// <summary>The car link's named HTTP clients, as both plugins register them.</summary>
public static class TeslaLinkClients
{
    /// <summary>
    /// How long one request to the backend may take. Every link call runs under the caller's own deadline anyway; this
    /// only keeps a call without one (a page's check) from hanging for HttpClient's default 100 s.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Registers <see cref="TeslaLinkFactory.ProxyClientName"/> and <see cref="TeslaLinkFactory.EspHomeClientName"/>.
    /// <paramref name="recording"/> adds the plugin's recording handler. On the proxy's client it sits between two
    /// handlers that hide the car's VIN from it: the recording shows <c>/api/1/vehicles/VIN/...</c> and answers with the
    /// VIN replaced, while the proxy still gets the real VIN.
    /// </summary>
    public static IServiceCollection AddTeslaLinkClients(this IServiceCollection services, Action<IHttpClientBuilder>? recording = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var proxy = services.AddHttpClient(TeslaLinkFactory.ProxyClientName, client => client.Timeout = Timeout)
            .AddHttpMessageHandler(() => new VinRedaction.Hide());
        recording?.Invoke(proxy);
        proxy.AddHttpMessageHandler(() => new VinRedaction.Restore());

        var espHome = services.AddHttpClient(TeslaLinkFactory.EspHomeClientName, client => client.Timeout = Timeout);
        recording?.Invoke(espHome);

        return services;
    }
}
