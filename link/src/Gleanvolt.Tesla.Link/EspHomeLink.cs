namespace Gleanvolt.Tesla.Link;

/// <summary>The car through an ESP32 running ESPHome. Not built yet.</summary>
public sealed class EspHomeLink(HttpClient http, TeslaLinkOptions options, TimeProvider time) : ITeslaLink
{
    private readonly HttpClient _http = http;
    private readonly TeslaLinkOptions _options = options;
    private readonly TimeProvider _time = time;

    public Task<TeslaChargeState> ReadAsync(CancellationToken ct) => throw new NotImplementedException();

    public Task WakeAsync(CancellationToken ct) => throw new NotImplementedException();

    public Task StartChargingAsync(CancellationToken ct) => throw new NotImplementedException();

    public Task StopChargingAsync(CancellationToken ct) => throw new NotImplementedException();

    public Task SetChargingAmpsAsync(int amps, CancellationToken ct) => throw new NotImplementedException();

    public Task<TeslaLinkCheck> CheckAsync(CancellationToken ct) => throw new NotImplementedException();
}
