using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Gleanvolt.Tesla.Link;

/// <summary>
/// The car through TeslaBleHttpProxy 2.5.0, which speaks the Fleet API's shapes over Bluetooth. Reads never wake the car;
/// commands wait for the car's answer.
/// </summary>
internal sealed class ProxyLink(HttpClient http, TeslaLinkOptions options) : ITeslaLink
{
    private const double KmPerMile = 1.609344;
    private const string Asleep = "VEHICLE_SLEEP_STATUS_ASLEEP";

    public async Task<TeslaChargeState> ReadAsync(CancellationToken ct)
    {
        var body = await SendAsync(HttpMethod.Get, "body_controller_state", null, [], ct);
        if (Unwrap(body) is not { ValueKind: JsonValueKind.Object } bodyState
            || !bodyState.TryGetProperty("vehicleSleepStatus", out var sleep)
            || sleep.ValueKind != JsonValueKind.String)
        {
            // Not knowing whether the car sleeps, asking for its data could wake it.
            throw new TeslaLinkException(TeslaLinkFailure.Rejected, "The proxy's answer had no vehicleSleepStatus.");
        }

        if (sleep.GetString() == Asleep)
        {
            return new TeslaChargeState(Asleep: true);
        }

        var data = await SendAsync(HttpMethod.Get, "vehicle_data?endpoints=charge_state", null, [], ct);
        if (Unwrap(data) is not { ValueKind: JsonValueKind.Object } dataState
            || !dataState.TryGetProperty("charge_state", out var charge)
            || charge.ValueKind != JsonValueKind.Object)
        {
            throw new TeslaLinkException(TeslaLinkFailure.Rejected, "The proxy's answer had no charge_state.");
        }

        return new TeslaChargeState(
            Asleep: false,
            BatteryPercent: Number(charge, "battery_level"),
            ChargeLimitPercent: (int?)Number(charge, "charge_limit_soc"),
            Charging: charge.TryGetProperty("charging_state", out var state) && state.ValueKind == JsonValueKind.String ? MapState(state.GetString()) : TeslaChargingState.Unknown,
            ChargeAmps: (int?)Number(charge, "charge_amps"),
            RangeKm: Number(charge, "battery_range") is { } miles ? Math.Round(miles * KmPerMile, 1) : null);
    }

    public Task WakeAsync(CancellationToken ct) => CommandAsync("wake_up", null, [], ct);

    public Task StartChargingAsync(CancellationToken ct) => CommandAsync("charge_start", null, ["is_charging", "complete"], ct);

    public Task StopChargingAsync(CancellationToken ct) => CommandAsync("charge_stop", null, ["not_charging"], ct);

    public Task SetChargingAmpsAsync(int amps, CancellationToken ct) =>
        CommandAsync("set_charging_amps", JsonContent.Create(new Dictionary<string, string> { ["charging_amps"] = amps.ToString(System.Globalization.CultureInfo.InvariantCulture) }), [], ct);

    public async Task<TeslaLinkCheck> CheckAsync(CancellationToken ct)
    {
        try
        {
            EnsureSetUp();
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri("/api/proxy/1/version"));
            using var response = await Send(request, ct);
            var json = await ReadBody(response, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new TeslaLinkCheck(false, null, $"The proxy answered {(int)response.StatusCode}.");
            }

            string? version = null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("version", out var v)
                    && v.ValueKind == JsonValueKind.String)
                {
                    version = v.GetString();
                }
            }
            catch (JsonException)
            {
                // A proxy that answers but not with JSON is still there; the version is just unknown.
            }

            return new TeslaLinkCheck(true, version, null);
        }
        catch (TeslaLinkException error)
        {
            return new TeslaLinkCheck(false, null, error.Message);
        }
    }

    private async Task CommandAsync(string command, HttpContent? content, string[] successReasons, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, $"command/{command}?wait=true", content, successReasons, ct);

    /// <summary>
    /// Sends one request and returns the answer's JSON, or default when a success answer has none. A refusal whose reason is
    /// one of <paramref name="successReasons"/> (the car is already where the command leads) counts as success.
    /// </summary>
    private async Task<JsonElement> SendAsync(HttpMethod method, string path, HttpContent? content, string[] successReasons, CancellationToken ct)
    {
        EnsureSetUp();
        using var request = new HttpRequestMessage(method, BuildUri($"/api/1/vehicles/{Uri.EscapeDataString(options.Vin!)}/{path}")) { Content = content };
        using var response = await Send(request, ct);
        var text = await ReadBody(response, ct);

        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            // Handled below: a failure carries whatever text the proxy sent.
        }

        using (doc)
        {
            var root = doc?.RootElement ?? default;
            var inner = Unwrap(root);
            var isObject = inner.ValueKind == JsonValueKind.Object;
            var failed = !response.IsSuccessStatusCode
                || (isObject && inner.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.False);
            if (!failed)
            {
                return doc is null ? default : root.Clone();
            }

            var reason = isObject && inner.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()?.Trim() : null;
            if (!string.IsNullOrEmpty(reason))
            {
                if (successReasons.Any(s => reason == s || reason.EndsWith(": " + s, StringComparison.Ordinal)))
                {
                    return default;
                }
            }
            else
            {
                reason = string.IsNullOrWhiteSpace(text) ? response.StatusCode.ToString() : Truncate(text.Trim());
            }

            throw new TeslaLinkException(TeslaLinkFailure.Rejected, $"The proxy refused: {reason} (HTTP {(int)response.StatusCode}).");
        }
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200] + "...";

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw new TeslaLinkException(TeslaLinkFailure.Unreachable, $"The proxy at {options.ProxyUrl} cannot be reached: {error.Message}", error);
        }
        catch (OperationCanceledException error)
        {
            throw new TeslaLinkException(TeslaLinkFailure.TimedOut, "The car did not answer in time.", error);
        }
    }

    private static async Task<string> ReadBody(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException error)
        {
            throw new TeslaLinkException(TeslaLinkFailure.TimedOut, "The car did not answer in time.", error);
        }
    }

    private void EnsureSetUp()
    {
        if (options.ProxyUrl is null || string.IsNullOrWhiteSpace(options.Vin))
        {
            throw new TeslaLinkException(TeslaLinkFailure.NotSetUp, "The proxy's address and the car's VIN are not set.");
        }
    }

    private Uri BuildUri(string path) => new(options.ProxyUrl!.AbsoluteUri.TrimEnd('/') + path);

    /// <summary>Steps into the Fleet-API <c>response</c> wrappers (one or two deep, as the proxy nests them).</summary>
    private static JsonElement Unwrap(JsonElement element)
    {
        while (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("response", out var inner) && inner.ValueKind == JsonValueKind.Object)
        {
            element = inner;
        }

        return element;
    }

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static TeslaChargingState MapState(string? state) => state switch
    {
        "Disconnected" => TeslaChargingState.Disconnected,
        "Stopped" or "NoPower" => TeslaChargingState.Stopped,
        "Starting" => TeslaChargingState.Starting,
        "Charging" => TeslaChargingState.Charging,
        "Complete" => TeslaChargingState.Complete,
        _ => TeslaChargingState.Unknown,
    };
}
