using System.Globalization;

using Gleanvolt.Chargers;

namespace Gleanvolt.Plugin.TeslaWallConnector;

/// <summary>
/// The plugin's settings. The maximum current and the phases are the installer's, entered on the page (the vitals do
/// not report them) and read on every use, so a change applies at once; the timings are fixed.
/// </summary>
public sealed class TeslaWallConnectorOptions(PluginSettings settings)
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "TeslaWallConnector";

    /// <summary>The maximum current when the page has none, or one Gleanvolt would refuse.</summary>
    public const int DefaultMaxCurrentAmps = 16;

    /// <summary>The phases when the page has none, or neither 1 nor 3.</summary>
    public const int DefaultPhases = 3;

    // What a charger reading's maximum may be (ChargerReadingRules).
    private const int LowestMaxCurrentAmps = 6;
    private const int HighestMaxCurrentAmps = 80;

    /// <summary>The highest current the installation allows: <c>maxCurrentAmps</c>, 6 to 80 A, else 16.</summary>
    public int MaxCurrentAmps => ReadInt("maxCurrentAmps") is { } amps && amps is >= LowestMaxCurrentAmps and <= HighestMaxCurrentAmps
        ? amps
        : DefaultMaxCurrentAmps;

    /// <summary>The phases the Wall Connector is wired for: <c>phases</c>, 1 or 3, else 3.</summary>
    public int Phases => ReadInt("phases") is { } phases && phases is 1 or 3 ? phases : DefaultPhases;

    /// <summary>How long a command may take with the car: Gleanvolt wants its answer within 10 s.</summary>
    public TimeSpan CommandBudget { get; init; } = TimeSpan.FromSeconds(9);

    /// <summary>
    /// After the plugin's own stop or pause reached the car, how long current still flowing is taken as the car ramping
    /// down rather than starting by itself.
    /// </summary>
    public TimeSpan StopGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// After the Wall Connector reports a vehicle plugged in, how long the car's own "cable out" or "not charging" is not
    /// believed: the proxy's cache or the ESP32's last word may still be from before the plug-in. A command in this
    /// window fails and Gleanvolt tries again; the wrong-car check never latches in it.
    /// </summary>
    public TimeSpan PlugInSettle { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long one read of the vitals may take: Gleanvolt wants a reading within 5 s.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(1.5);

    private int? ReadInt(string name) =>
        int.TryParse(settings.Get(name).Current, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
