using System.Globalization;

using Gleanvolt.Chargers;
using Gleanvolt.Plugin.TeslaWallConnector.Resources;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Charger;
using Gleanvolt.Tesla.Link;

namespace Gleanvolt.Plugin.TeslaWallConnector;

/// <summary>
/// The Tesla Wall Connector (Gen 3) for Gleanvolt. The Wall Connector cannot be steered over its local API, so
/// readings come from its vitals over the LAN and commands go to the car over Bluetooth, through the car link.
///
/// <para><b>Reads</b> are vitals only, never the car: a reading answers within 5 s and never wakes it.</para>
///
/// <para><b>Remembered state.</b> The plugin remembers whether Gleanvolt paused (a setpoint below 5 A) or stopped
/// (charging not allowed), so a car it held reads <c>SuspendedEvse</c>, never "finished". A Tesla starts by itself (on
/// plug-in, on its schedule, from the app): current flowing against a pause or stop, or a new plug-in, makes the plugin
/// forget them and report what happens. The memory does not survive a restart: Gleanvolt then decides again.</para>
///
/// <para><b>The wrong car.</b> The Wall Connector does not say which car is plugged in. Before a start or a setpoint the
/// plugin asks the Tesla (waking it once if asleep) whether its cable is in; when it is not, another car is on the Wall
/// Connector and every start and setpoint is refused, with nothing sent, until the Wall Connector reports no
/// vehicle. Within <see cref="TeslaWallConnectorOptions.PlugInSettle"/> of a plug-in the car's word is not trusted yet:
/// a command it would decide fails instead, and nothing latches.</para>
///
/// <para><b>Commands</b> first read fresh vitals (nothing goes out on stale ones) and run within
/// <see cref="TeslaWallConnectorOptions.CommandBudget"/>. A pause or stop with nothing flowing sends nothing.</para>
/// </summary>
public sealed class TeslaWallConnectorCharger : PluginCharger
{
    /// <summary>The lowest current the plugin sets: Tesla's usual floor, still to be confirmed on hardware.</summary>
    public const int MinCurrentAmps = 5;

    internal const string WrongCarMessage = "Another car is on the Wall Connector; the Tesla is not plugged in.";
    internal const string NoVehicleMessage = "No car is plugged into the Wall Connector.";
    internal const string StillAsleepMessage = "The car did not wake up.";
    internal const string UnknownStateMessage = "The car's charging state is unknown.";
    internal const string TooSlowMessage = "The car did not answer in time.";
    internal const string NotSettledMessage = "The car has not reported its cable yet; trying again.";

    private readonly WallConnectorClient _client;
    private readonly Func<ITeslaLink> _links;
    private readonly TeslaWallConnectorOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<TeslaWallConnectorCharger> _logger;

    // What Gleanvolt asked for that neither the Wall Connector nor the car holds for the plugin. Null: not said since the
    // plugin started; reported as allowed, but not enough to call an idle car finished (SuspendedEv). A forgotten stop
    // becomes true.
    private bool? _allowed;

    // The setpoint the plugin sent in this plug-in session; null when it sent none.
    private int? _setpoint;

    // vehicle_connected in the newest vitals that were read; null before the first.
    private bool? _connected;

    // When the plugin's own stop or pause was last accepted by the car: flow within the grace after it is the car
    // still ramping down, not a car that started by itself.
    private DateTimeOffset? _stopSentAt;

    // When the vitals last showed vehicle_connected go from false to true; null when the plugin has not seen that edge
    // (a restart with the car already plugged in), which means no settle window.
    private DateTimeOffset? _pluggedInAt;

    public TeslaWallConnectorCharger(
        WallConnectorClient client, TeslaLinkFactory links, TeslaWallConnectorOptions options, TimeProvider time, ILogger<TeslaWallConnectorCharger> logger)
        : this(client, (links ?? throw new ArgumentNullException(nameof(links))).Create, options, time, logger)
    {
    }

    /// <summary>With the car link made by <paramref name="links"/>, once per command.</summary>
    internal TeslaWallConnectorCharger(
        WallConnectorClient client, Func<ITeslaLink> links, TeslaWallConnectorOptions options, TimeProvider time, ILogger<TeslaWallConnectorCharger> logger)
    {
        _client = client;
        _links = links;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>5 A up to the page's maximum, on the page's phases; paused at 0 A by stopping the car.</summary>
    public override ChargerCapabilities Capabilities => new(MinCurrentAmps, _options.MaxCurrentAmps, _options.Phases);

    /// <summary>Gleanvolt paused the charge (a setpoint below <see cref="MinCurrentAmps"/>) and it has not resumed.</summary>
    public bool Paused { get; private set; }

    /// <summary>Gleanvolt stopped the charge (charging not allowed) and has not allowed it again.</summary>
    public bool Stopped => _allowed == false;

    /// <summary>
    /// The Tesla said its cable is out while the Wall Connector has a vehicle: another car is on it. Starts and
    /// setpoints are refused until the Wall Connector reports no vehicle.
    /// </summary>
    public bool WrongCarLatched { get; private set; }

    /// <summary>The last command and how it ended, in English, for the page; null before the first.</summary>
    public string? LastCommand { get; private set; }

    /// <summary>The Wall Connector's own state in the newest vitals, as it sends it.</summary>
    public WallConnectorVitals? LastVitals { get; private set; }

    public override async Task<ChargerReading> ReadAsync(CancellationToken cancellationToken)
    {
        var vitals = await ReadVitalsAsync(cancellationToken).ConfigureAwait(false);
        var flowing = VitalsMath.Flowing(vitals);

        var status = !vitals.VehicleConnected ? ChargerState.Available
            : flowing ? ChargerState.Charging
            : Paused || Stopped ? ChargerState.SuspendedEvse
            : _allowed == true && vitals.SessionEnergyWh > 0 ? ChargerState.SuspendedEv
            : ChargerState.Preparing;

        LastReading = new ChargerReading(
            _time.GetUtcNow(),
            status,
            VitalsMath.PowerWatts(vitals),
            // Never null while the Wall Connector reads: Gleanvolt takes null as "could not be read" and decides nothing.
            CurrentAmps: Paused ? 0 : _setpoint ?? MeasuredAmps(vitals),
            ChargingAllowed: _allowed ?? true,
            MaxCurrentAmps: _options.MaxCurrentAmps,
            Mode: vitals.EvseState?.ToString(CultureInfo.InvariantCulture));

        RaiseChanged();
        return LastReading;
    }

    public override Task SetCurrentAsync(int amps, CancellationToken cancellationToken) =>
        amps < MinCurrentAmps
            ? CommandAsync($"Pause ({amps} A)", (vitals, link, ct) => HoldAsync(vitals, link, pause: true, ct), cancellationToken)
            : CommandAsync($"Set {amps} A", (vitals, link, ct) => SetpointAsync(amps, vitals, link, ct), cancellationToken);

    public override Task SetChargingAllowedAsync(bool allowed, CancellationToken cancellationToken) =>
        allowed
            ? CommandAsync("Start", StartAsync, cancellationToken)
            : CommandAsync("Stop", (vitals, link, ct) => HoldAsync(vitals, link, pause: false, ct), cancellationToken);

    /// <summary>The address changed on the page: what was learnt about the old Wall Connector, and its car, is forgotten.</summary>
    public override void Reset()
    {
        _allowed = null;
        _setpoint = null;
        _connected = null;
        Paused = false;
        WrongCarLatched = false;
        LastCommand = null;
        LastVitals = null;
        _stopSentAt = null;
        _pluggedInAt = null;
        base.Reset();
    }

    // A pause or a stop. Always remembered first. It reaches the Tesla only when the Tesla itself is the car drawing:
    // nothing flows, or another car is on the Wall Connector, and nothing is sent. The car is read, never woken: a
    // sleeping Tesla cannot be the car drawing.
    private async Task HoldAsync(WallConnectorVitals vitals, ITeslaLink link, bool pause, CancellationToken cancellationToken)
    {
        if (pause)
        {
            Paused = true;
        }
        else
        {
            _allowed = false;
        }

        if (WrongCarLatched || !VitalsMath.Flowing(vitals))
        {
            return;
        }

        var car = await link.ReadAsync(cancellationToken).ConfigureAwait(false);

        // Just plugged in, a car that does not say it is charging may only not have said so yet: nothing is sent, nothing
        // latched, and the command fails so Gleanvolt asks again.
        if (WithinPlugInSettle() && (car.Asleep || car.Charging is not (TeslaChargingState.Charging or TeslaChargingState.Starting)))
        {
            throw new InvalidOperationException(NotSettledMessage);
        }

        if (car.Asleep || car.Charging == TeslaChargingState.Disconnected)
        {
            LatchWrongCar();
            return;
        }

        switch (car.Charging)
        {
            case TeslaChargingState.Charging or TeslaChargingState.Starting:
                await link.StopChargingAsync(cancellationToken).ConfigureAwait(false);
                _stopSentAt = _time.GetUtcNow();
                break;
            case TeslaChargingState.Unknown:
                throw new InvalidOperationException(UnknownStateMessage);
            default:
                // Plugged in but not charging: the Tesla is not what draws, and has nothing to stop.
                break;
        }
    }

    // A setpoint, and the start when Gleanvolt wants the car charging but it is not: out of a pause, or a car that reads
    // Stopped (a Tesla holds a stop by itself, so after a plugin restart, which forgets the pause Gleanvolt set on its way
    // down, the car's own state is what tells). Amps first so the car does not start at whatever it held before. The pause
    // is let go only once the start is done. Under a stop nothing starts.
    private async Task SetpointAsync(int amps, WallConnectorVitals vitals, ITeslaLink link, CancellationToken cancellationToken)
    {
        var car = await CheckTheCarAsync(vitals, link, cancellationToken).ConfigureAwait(false);

        var limit = Math.Min(amps, _options.MaxCurrentAmps);
        await link.SetChargingAmpsAsync(limit, cancellationToken).ConfigureAwait(false);
        _setpoint = limit;

        if ((Paused || car.Charging == TeslaChargingState.Stopped) && _allowed != false)
        {
            await StartChargingAsync(link, cancellationToken).ConfigureAwait(false);
        }

        Paused = false;
    }

    // A start. Under a pause nothing is sent, so the car is not read or woken either: the setpoint is 0 A until
    // Gleanvolt raises it, and that setpoint makes the wrong-car check.
    private async Task StartAsync(WallConnectorVitals vitals, ITeslaLink link, CancellationToken cancellationToken)
    {
        if (!Paused)
        {
            await CheckTheCarAsync(vitals, link, cancellationToken).ConfigureAwait(false);
            await StartChargingAsync(link, cancellationToken).ConfigureAwait(false);
        }

        _allowed = true;
    }

    // Is the Tesla the car on the Wall Connector? Asleep, it is woken once. Only a definite "cable out" latches: an
    // unknown state, a car that stays asleep or a link that fails says nothing about which car is plugged in.
    private async Task<TeslaChargeState> CheckTheCarAsync(WallConnectorVitals vitals, ITeslaLink link, CancellationToken cancellationToken)
    {
        if (WrongCarLatched)
        {
            throw new InvalidOperationException(WrongCarMessage);
        }

        if (!vitals.VehicleConnected)
        {
            throw new InvalidOperationException(NoVehicleMessage);
        }

        var car = await link.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (car.Asleep)
        {
            await link.WakeAsync(cancellationToken).ConfigureAwait(false);
            car = await link.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (car.Asleep)
            {
                throw new InvalidOperationException(StillAsleepMessage);
            }
        }

        if (car.Charging == TeslaChargingState.Unknown)
        {
            throw new InvalidOperationException(UnknownStateMessage);
        }

        if (car.Charging == TeslaChargingState.Disconnected && WithinPlugInSettle())
        {
            throw new InvalidOperationException(NotSettledMessage);
        }

        if (!car.CableIn)
        {
            LatchWrongCar();
            throw new InvalidOperationException(WrongCarMessage);
        }

        return car;
    }

    // A start from the plugin ends the grace of an earlier stop: flow after it is no longer the car ramping down.
    private async Task StartChargingAsync(ITeslaLink link, CancellationToken cancellationToken)
    {
        _stopSentAt = null;
        await link.StartChargingAsync(cancellationToken).ConfigureAwait(false);
    }

    private void LatchWrongCar()
    {
        WrongCarLatched = true;
        _logger.LogWarning("The Wall Connector has a vehicle but the Tesla is not the car on it: another car is plugged in. Nothing is sent to the Tesla until it is unplugged.");
    }

    private static int MeasuredAmps(WallConnectorVitals vitals) =>
        (int)Math.Clamp(Math.Round(vitals.VehicleCurrentA, MidpointRounding.AwayFromZero), 0, ChargerReadingRules.MaxCurrentAmps);

    // Every command: fresh vitals, then the command, all within the budget. A failure surfaces as its message, which
    // is what Gleanvolt logs.
    private async Task CommandAsync(string what, Func<WallConnectorVitals, ITeslaLink, CancellationToken, Task> run, CancellationToken cancellationToken)
    {
        using var budget = new CancellationTokenSource(_options.CommandBudget, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);

        try
        {
            try
            {
                var vitals = await ReadVitalsAsync(linked.Token).ConfigureAwait(false);
                await run(vitals, _links(), linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(TooSlowMessage, ex);
            }
            catch (TeslaLinkException ex) when (ex.Failure == TeslaLinkFailure.TimedOut)
            {
                throw new TimeoutException(TooSlowMessage, ex);
            }

            LastCommand = $"{what}: done.";
        }
        catch (Exception ex)
        {
            LastCommand = $"{what}: {ex.Message}";
            throw;
        }
        finally
        {
            RaiseChanged();
        }
    }

    // Reads the vitals and applies what they say to the remembered state. A failed read changes nothing remembered:
    // it is not a vehicle_connected that went false.
    private async Task<WallConnectorVitals> ReadVitalsAsync(CancellationToken cancellationToken)
    {
        WallConnectorVitals vitals;
        try
        {
            vitals = await _client.GetVitalsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (WallConnectorException ex)
        {
            Failed(ex);
            throw;
        }

        if (vitals.VehicleConnected && _connected == false)
        {
            _pluggedInAt = _time.GetUtcNow();
        }
        else if (!vitals.VehicleConnected)
        {
            _pluggedInAt = null;
        }

        if (!vitals.VehicleConnected || _connected == false)
        {
            // Unplugged, or plugged in again since the last vitals: a new session. The car forgets its own stop.
            if (Paused || Stopped || WrongCarLatched)
            {
                _logger.LogInformation("The Wall Connector's vehicle was unplugged: the pause, stop and wrong-car check are forgotten.");
            }

            Paused = false;
            WrongCarLatched = false;
            _setpoint = null;
            _stopSentAt = null;
            if (Stopped)
            {
                _allowed = true;
            }
        }
        else if (VitalsMath.Flowing(vitals) && (Paused || Stopped) && !WithinStopGrace())
        {
            // The car started by itself: report it as it is, and let Gleanvolt decide again.
            _logger.LogInformation("The car draws {Amps} A against the plugin's {Held}: it is forgotten.", vitals.VehicleCurrentA, Paused ? "pause" : "stop");
            Paused = false;
            _setpoint = null;
            if (Stopped)
            {
                _allowed = true;
            }
        }

        _connected = vitals.VehicleConnected;
        LastVitals = vitals;
        Healthy();
        return vitals;
    }

    private bool WithinPlugInSettle() => _pluggedInAt is { } at && _time.GetUtcNow() - at < _options.PlugInSettle;

    private bool WithinStopGrace() => _stopSentAt is { } sent && _time.GetUtcNow() - sent < _options.StopGrace;

    private void Failed(WallConnectorException ex)
    {
        _logger.LogWarning("Reading the Wall Connector failed: {Reason}", ex.Message);

        switch (ex.Failure)
        {
            case WallConnectorFailure.NoAddress:
                Problem(SharedText.NoAddress, ProviderStatusCodes.NotSetUp, needsOwner: true);
                break;
            case WallConnectorFailure.NotAWallConnector:
                Problem(Words.From(PageText.ResourceManager, nameof(PageText.NotAWallConnector)).Format(ex.Message), ProviderStatusCodes.ServiceChanged, needsOwner: true);
                break;
            default:
                Problem(SharedText.Unreachable.Format(ex.Message), ProviderStatusCodes.Unreachable, needsOwner: false);
                break;
        }
    }
}
