using Gleanvolt.Tesla.Link;

namespace Gleanvolt.Tesla.Link.Tests;

/// <summary>
/// A car link for tests: a settable state, per-call failures and blocking, and every call recorded in <see cref="Calls"/>
/// as <c>Read</c>, <c>Wake</c>, <c>StartCharging</c>, <c>StopCharging</c> or <c>SetChargingAmps(n)</c>. Included by the plugin
/// test projects with <c>&lt;Compile Include&gt;</c>.
/// </summary>
public sealed class FakeTeslaLink : ITeslaLink
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TeslaLinkFailure> _failures = new();
    private readonly Dictionary<string, TaskCompletionSource> _blocks = new();

    /// <summary>What <see cref="ReadAsync"/> returns, unless <see cref="Asleep"/>.</summary>
    public TeslaChargeState State { get; set; } = new(Asleep: false, BatteryPercent: 50, ChargeLimitPercent: 80,
        Charging: TeslaChargingState.Stopped, ChargeAmps: 16);

    /// <summary>When true, a read says the car is asleep and nothing more.</summary>
    public bool Asleep { get; set; }

    /// <summary>What <see cref="CheckAsync"/> returns.</summary>
    public TeslaLinkCheck Check { get; set; } = new(true, "fake", null);

    /// <summary>Every call so far, in order.</summary>
    public List<string> Calls { get; } = new();

    /// <summary>Makes the next calls of <paramref name="call"/> (a name in <see cref="Calls"/>, without arguments) throw.</summary>
    public void Fail(string call, TeslaLinkFailure failure) { lock (_gate) { _failures[call] = failure; } }

    /// <summary>Stops <paramref name="call"/> failing.</summary>
    public void Heal(string call) { lock (_gate) { _failures.Remove(call); } }

    /// <summary>Makes <paramref name="call"/> wait until the returned source is completed.</summary>
    public TaskCompletionSource Block(string call)
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) { _blocks[call] = source; }
        return source;
    }

    public Task<TeslaChargeState> ReadAsync(CancellationToken ct) =>
        Run("Read", "Read", () => Asleep ? new TeslaChargeState(Asleep: true) : State, ct);

    public Task WakeAsync(CancellationToken ct) => Run("Wake", "Wake", () => 0, ct);

    public Task StartChargingAsync(CancellationToken ct) => Run("StartCharging", "StartCharging", () => 0, ct);

    public Task StopChargingAsync(CancellationToken ct) => Run("StopCharging", "StopCharging", () => 0, ct);

    public Task SetChargingAmpsAsync(int amps, CancellationToken ct) =>
        Run($"SetChargingAmps({amps})", "SetChargingAmps", () => 0, ct);

    public Task<TeslaLinkCheck> CheckAsync(CancellationToken ct) => Run("Check", "Check", () => Check, ct);

    private async Task<T> Run<T>(string recorded, string name, Func<T> result, CancellationToken ct)
    {
        TaskCompletionSource? block;
        TeslaLinkFailure? failure;
        lock (_gate)
        {
            Calls.Add(recorded);
            _blocks.TryGetValue(name, out block);
            failure = _failures.TryGetValue(name, out var f) ? f : null;
        }

        if (block is not null)
        {
            await block.Task.WaitAsync(ct);
        }

        if (failure is { } reason)
        {
            throw new TeslaLinkException(reason, $"{name} failed: {reason}.");
        }

        return result();
    }
}
