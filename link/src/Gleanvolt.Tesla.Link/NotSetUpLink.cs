namespace Gleanvolt.Tesla.Link;

/// <summary>The link while no backend is chosen: every call says the owner has not set one up.</summary>
internal sealed class NotSetUpLink : ITeslaLink
{
    private static TeslaLinkException NotSetUp() => new(TeslaLinkFailure.NotSetUp, "No Bluetooth backend is chosen yet.");

    public Task<TeslaChargeState> ReadAsync(CancellationToken ct) => Task.FromException<TeslaChargeState>(NotSetUp());

    public Task WakeAsync(CancellationToken ct) => Task.FromException(NotSetUp());

    public Task StartChargingAsync(CancellationToken ct) => Task.FromException(NotSetUp());

    public Task StopChargingAsync(CancellationToken ct) => Task.FromException(NotSetUp());

    public Task SetChargingAmpsAsync(int amps, CancellationToken ct) => Task.FromException(NotSetUp());

    public Task<TeslaLinkCheck> CheckAsync(CancellationToken ct) => Task.FromException<TeslaLinkCheck>(NotSetUp());
}
