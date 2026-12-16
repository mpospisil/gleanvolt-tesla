using System.Text.Json;

using Gleanvolt.Chargers;

namespace Gleanvolt.Plugin.TeslaWallConnector;

/// <summary>Why a read of the Wall Connector failed.</summary>
public enum WallConnectorFailure
{
    /// <summary>No address is set yet.</summary>
    NoAddress,

    /// <summary>Nothing answered at the address.</summary>
    Unreachable,

    /// <summary>It answered, but not with a Wall Connector's vitals.</summary>
    NotAWallConnector,
}

/// <summary>A read of the Wall Connector failed.</summary>
public sealed class WallConnectorException(WallConnectorFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public WallConnectorFailure Failure { get; } = failure;
}

/// <summary>
/// The Wall Connector's local HTTP API (Gen 3, undocumented by Tesla; field names as the community, Home Assistant's
/// tesla_wall_connector, has them): <c>GET /api/1/vitals</c>. The address is the plugin's saved <c>Host</c>, read on
/// every call so a change on the page applies at once.
/// </summary>
public sealed class WallConnectorClient
{
    /// <summary>The named HTTP client the unit is called with.</summary>
    public const string HttpClientName = "wall-connector";

    /// <summary>The reading must answer within 5 s, so one call gets less.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(1.5);

    private const string VitalsPath = "api/1/vitals";

    private static readonly (string Current, string Voltage)[] PhaseFields =
        [("currentA_a", "voltageA_v"), ("currentB_a", "voltageB_v"), ("currentC_a", "voltageC_v")];

    private readonly IHttpClientFactory _clients;
    private readonly PluginSettings _settings;
    private readonly TimeSpan _timeout;

    public WallConnectorClient(IHttpClientFactory clients, PluginSettings settings, TimeSpan? timeout = null)
    {
        _clients = clients;
        _settings = settings;
        _timeout = timeout ?? DefaultTimeout;
    }

    /// <summary>Reads the vitals.</summary>
    public async Task<WallConnectorVitals> GetVitalsAsync(CancellationToken cancellationToken)
    {
        var address = DeviceAddress.Parse(_settings.Address.Current, 80)?.ToHttpBase()
            ?? throw new WallConnectorException(WallConnectorFailure.NoAddress, "No address for the Wall Connector is set.");
        using var http = _clients.CreateClient(HttpClientName);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(new Uri(address, VitalsPath), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WallConnectorException(WallConnectorFailure.Unreachable, $"{address.Authority} did not answer within {_timeout.TotalSeconds:0.#} s.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new WallConnectorException(WallConnectorFailure.Unreachable, $"{address.Authority} could not be reached: {ex.Message}", ex);
        }

        using (response)
        {
            // A server error is transient, as a rebooting unit answers; any other refusal is not a Wall Connector's.
            if ((int)response.StatusCode >= 500)
            {
                throw new WallConnectorException(WallConnectorFailure.Unreachable,
                    $"{address.Authority} answered HTTP {(int)response.StatusCode} to {VitalsPath}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new WallConnectorException(WallConnectorFailure.NotAWallConnector,
                    $"{address.Authority} answered HTTP {(int)response.StatusCode} to {VitalsPath}: is this a Tesla Wall Connector?");
            }

            string body;
            try
            {
                // Under the same cap as the request: GetAsync buffers the body today, but a change to how it is read
                // must not leave the body uncapped.
                body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new WallConnectorException(WallConnectorFailure.Unreachable, $"{address.Authority} could not be read: {ex.Message}", ex);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new WallConnectorException(WallConnectorFailure.Unreachable, $"{address.Authority} did not answer within {_timeout.TotalSeconds:0.#} s.", ex);
            }

            return Parse(body);
        }
    }

    private static WallConnectorVitals Parse(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new WallConnectorException(WallConnectorFailure.NotAWallConnector, $"The answer to {VitalsPath} is not JSON.", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new WallConnectorException(WallConnectorFailure.NotAWallConnector, $"The answer to {VitalsPath} is not a JSON object.");
            }

            // The two flags are what a vitals page cannot do without; anything else missing reads as zero.
            if (Flag(root, "vehicle_connected") is not { } connected || Flag(root, "contactor_closed") is not { } closed)
            {
                throw new WallConnectorException(WallConnectorFailure.NotAWallConnector,
                    $"The answer to {VitalsPath} has no vehicle_connected and contactor_closed: is this a Tesla Wall Connector?");
            }

            var phases = new List<(double CurrentA, double VoltageV)>();
            foreach (var (current, voltage) in PhaseFields)
            {
                phases.Add((Number(root, current) ?? 0, Number(root, voltage) ?? 0));
            }

            return new WallConnectorVitals(
                connected,
                closed,
                root.TryGetProperty("evse_state", out var state) && state.ValueKind == JsonValueKind.Number && state.TryGetInt32(out var evse) ? evse : null,
                Number(root, "vehicle_current_a") ?? 0,
                phases,
                Number(root, "session_energy_wh") ?? 0);
        }
    }

    private static bool? Flag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static double? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
}
