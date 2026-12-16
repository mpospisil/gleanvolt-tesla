namespace Gleanvolt.Tesla.Link;

/// <summary>The car through TeslaBleHttpProxy. Not built yet: only the set-up check so far.</summary>
public sealed class ProxyLink(HttpClient http, TeslaLinkOptions options) : ITeslaLink
{
    private readonly HttpClient _http = http;

    private void EnsureSetUp()
    {
        if (options.ProxyUrl is null || string.IsNullOrWhiteSpace(options.Vin))
        {
            throw new TeslaLinkException(TeslaLinkFailure.NotSetUp, "The proxy's address and the car's VIN are not set.");
        }
    }

    public Task<TeslaChargeState> ReadAsync(CancellationToken ct) { EnsureSetUp(); throw new NotImplementedException(); }

    public Task WakeAsync(CancellationToken ct) { EnsureSetUp(); throw new NotImplementedException(); }

    public Task StartChargingAsync(CancellationToken ct) { EnsureSetUp(); throw new NotImplementedException(); }

    public Task StopChargingAsync(CancellationToken ct) { EnsureSetUp(); throw new NotImplementedException(); }

    public Task SetChargingAmpsAsync(int amps, CancellationToken ct) { EnsureSetUp(); throw new NotImplementedException(); }

    public Task<TeslaLinkCheck> CheckAsync(CancellationToken ct) { EnsureSetUp(); throw new NotImplementedException(); }
}
