using Gleanvolt.Cars;
using Gleanvolt.Plugin.Tesla.Resources;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;
using Gleanvolt.Tesla.Link;

namespace Gleanvolt.Plugin.Tesla;

/// <summary>
/// A Tesla read over Bluetooth through the shared car link, on the car layer. It never wakes the car: asleep, the car
/// says nothing and the last reading stays (Gleanvolt shows it with its age). A link that has no backend set up, or
/// whose backend refuses, needs the owner; any other failure is the layer's "unreachable" and the next read may heal it.
/// </summary>
public sealed class TeslaCar : PluginCar
{
    private readonly Func<ITeslaLink> _links;
    private readonly TimeProvider _clock;
    private readonly ILogger<TeslaCar> _logger;
    private int _chargeLimit = -1;

    /// <summary>The layer's poll options with a Tesla's defaults (1 and 10 minutes), overridden from <paramref name="section"/>.</summary>
    public static CarPollOptions PollOptions(IConfiguration configuration, string section)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var poll = new CarPollOptions { PollInterval = TimeSpan.FromMinutes(1), IdlePollInterval = TimeSpan.FromMinutes(10) };
        configuration.GetSection(section).Bind(poll);
        poll.Validate(section);
        return poll;
    }

    /// <summary>With the link made by <paramref name="links"/>, once per read.</summary>
    public TeslaCar(CarPollOptions options, TimeProvider time, TeslaLinkFactory links, ILogger<TeslaCar> logger)
        : this(options, time, (links ?? throw new ArgumentNullException(nameof(links))).Create, logger)
    {
    }

    /// <summary>With the link from <paramref name="links"/>, for tests.</summary>
    public TeslaCar(CarPollOptions options, TimeProvider time, Func<ITeslaLink> links, ILogger<TeslaCar> logger)
        : base(options, time)
    {
        ArgumentNullException.ThrowIfNull(links);
        _links = links;
        _clock = time;
        _logger = logger;
    }

    /// <summary>
    /// The car's charge limit, as last said. For the plugin's page only: the contract has no field for it, so Gleanvolt
    /// never sees it.
    /// </summary>
    public int? ChargeLimitPercent => Volatile.Read(ref _chargeLimit) is var limit and >= 0 ? limit : null;

    protected override async Task<VehicleReading?> FetchAsync(VehicleInfo? car, CancellationToken cancellationToken)
    {
        var state = await _links().ReadAsync(cancellationToken).ConfigureAwait(false);

        // Asleep: nothing new, and the car stays asleep. The last reading and its age are what Gleanvolt shows.
        if (state.Asleep)
        {
            Healthy();
            return null;
        }

        Volatile.Write(ref _chargeLimit, state.ChargeLimitPercent ?? -1);
        var reading = new VehicleReading(
            _clock.GetUtcNow(),
            SocPercent: state.BatteryPercent,
            RangeMetres: state.RangeKm * 1000,
            ChargeState: state.Charging switch
            {
                TeslaChargingState.Charging => CarChargeState.Charging,
                TeslaChargingState.Complete => CarChargeState.Complete,
                TeslaChargingState.Stopped or TeslaChargingState.Starting or TeslaChargingState.Disconnected => CarChargeState.Idle,
                _ => CarChargeState.Unknown,
            },
            PlugState: state.Charging switch
            {
                TeslaChargingState.Unknown => CarPlugState.Unknown,
                TeslaChargingState.Disconnected => CarPlugState.Disconnected,
                _ => CarPlugState.Connected,
            });

        // A reading with none of the four says nothing: the layer keeps the last one.
        if (reading.SocPercent is null && reading.RangeMetres is null && reading.ChargeState is CarChargeState.Unknown && reading.PlugState is CarPlugState.Unknown)
        {
            // The link answered: it is working, whatever the car had to say. The charge limit above is kept.
            Healthy();
            return null;
        }

        return reading;
    }

    protected override void OnFetchFailed(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is TeslaLinkException { Failure: TeslaLinkFailure.NotSetUp })
        {
            Problem(Say.Of(nameof(PageText.NotSetUp)), ProviderStatusCodes.NotSetUp, needsOwner: true);
        }
        else if (exception is TeslaLinkException { Failure: TeslaLinkFailure.Refused })
        {
            _logger.LogWarning("The car link refused: {Reason}", exception.Message);
            Problem(Say.Of(nameof(PageText.Refused)).Format(exception.Message), ProviderStatusCodes.Refused, needsOwner: true);
        }
        else
        {
            _logger.LogWarning("Reading the Tesla failed ({Reason}).", exception.Message);
            base.OnFetchFailed(exception);
        }
    }
}
