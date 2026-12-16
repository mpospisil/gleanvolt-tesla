namespace Gleanvolt.Tesla.Link;

/// <summary>How far a car is charging.</summary>
public enum TeslaChargingState { Unknown, Disconnected, Stopped, Starting, Charging, Complete }

/// <summary>What the car reports. Asleep, nothing else is known: every other value is null.</summary>
public sealed record TeslaChargeState(
    bool Asleep,
    double? BatteryPercent = null,
    int? ChargeLimitPercent = null,
    TeslaChargingState Charging = TeslaChargingState.Unknown,
    int? ChargeAmps = null,
    double? RangeKm = null)
{
    /// <summary>True when a cable is plugged in.</summary>
    public bool CableIn => Charging is not (TeslaChargingState.Disconnected or TeslaChargingState.Unknown);
}

/// <summary>The result of checking the link's backend.</summary>
public sealed record TeslaLinkCheck(bool Reachable, string? BackendVersion, string? Problem);

/// <summary>Why a link call failed.</summary>
public enum TeslaLinkFailure { NotSetUp, Unreachable, Refused, TimedOut, Rejected }

/// <summary>A link call that failed, and why.</summary>
public sealed class TeslaLinkException(TeslaLinkFailure failure, string message, Exception? inner) : Exception(message, inner)
{
    /// <summary>A failure with no underlying exception.</summary>
    public TeslaLinkException(TeslaLinkFailure failure, string message)
        : this(failure, message, null)
    {
    }

    /// <summary>Why it failed.</summary>
    public TeslaLinkFailure Failure { get; } = failure;
}

/// <summary>The car, reached over Bluetooth by a backend.</summary>
public interface ITeslaLink
{
    /// <summary>Reads the car without waking it: Asleep is true and the rest null when it sleeps.</summary>
    Task<TeslaChargeState> ReadAsync(CancellationToken ct);

    /// <summary>Wakes the car.</summary>
    Task WakeAsync(CancellationToken ct);

    /// <summary>Starts charging. Already charging, or complete, is success.</summary>
    Task StartChargingAsync(CancellationToken ct);

    /// <summary>Stops charging. Not charging is success.</summary>
    Task StopChargingAsync(CancellationToken ct);

    /// <summary>Sets the charging current.</summary>
    Task SetChargingAmpsAsync(int amps, CancellationToken ct);

    /// <summary>Asks the backend whether it is reachable, and its version.</summary>
    Task<TeslaLinkCheck> CheckAsync(CancellationToken ct);
}
