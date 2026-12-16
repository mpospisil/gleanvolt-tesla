namespace Gleanvolt.Plugin.TeslaWallConnector;

/// <summary>
/// What the Wall Connector's <c>/api/1/vitals</c> says. <see cref="EvseState"/> is Tesla's own number, kept as it comes:
/// the API is undocumented, so no table of its values is assumed.
/// </summary>
public sealed record WallConnectorVitals(bool VehicleConnected, bool ContactorClosed, int? EvseState,
    double VehicleCurrentA, IReadOnlyList<(double CurrentA, double VoltageV)> Phases, double SessionEnergyWh);

/// <summary>What the vitals add up to.</summary>
public static class VitalsMath
{
    /// <summary>A phase with less than this is not wired or not live, and is not counted.</summary>
    public const double LivePhaseVolts = 100;

    /// <summary>The current from which energy is taken to flow.</summary>
    public const double FlowingAmps = 1.0;

    /// <summary>The sum of current times voltage over the live phases, never negative.</summary>
    public static double PowerWatts(WallConnectorVitals v)
    {
        var watts = 0.0;
        foreach (var (currentA, voltageV) in v.Phases)
        {
            if (voltageV > LivePhaseVolts)
            {
                watts += currentA * voltageV;
            }
        }

        return Math.Max(0, watts);
    }

    /// <summary>The contactor is closed and the car draws a current.</summary>
    public static bool Flowing(WallConnectorVitals v) => v.ContactorClosed && v.VehicleCurrentA >= FlowingAmps;
}
