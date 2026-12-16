using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Gleanvolt.Plugin.TeslaWallConnector.Tests;

/// <summary>
/// A Tesla Wall Connector (Gen 3) on the LAN, answering <c>GET /api/1/vitals</c>. The JSON is SYNTHETIC: Tesla does not
/// document the local API, so the field names come from the community (Home Assistant's tesla_wall_connector
/// integration and its <c>tesla-wall-connector</c> library), and the values are made up until a real unit's answer
/// replaces them. Any other path answers 404, so a test that asks for the wrong route fails instead of passing.
/// </summary>
internal sealed class FakeWallConnector : HttpMessageHandler
{
    public bool VehicleConnected { get; set; }

    public bool ContactorClosed { get; set; }

    public int EvseState { get; set; } = 1;

    public double VehicleCurrentA { get; set; }

    public double[] CurrentsA { get; set; } = [0, 0, 0];

    public double[] VoltagesV { get; set; } = [230, 230, 230];

    public double SessionEnergyWh { get; set; }

    /// <summary>Answers every call with this body and a 200 instead, when set.</summary>
    public string? Body { get; set; }

    /// <summary>Answers every call with this status instead, when set.</summary>
    public HttpStatusCode? Fail { get; set; }

    /// <summary>The path of every request, in order.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Three phases charging at <paramref name="amps"/> each.</summary>
    public void Charging(double amps)
    {
        VehicleConnected = true;
        ContactorClosed = true;
        EvseState = 11;
        VehicleCurrentA = amps;
        CurrentsA = [amps, amps, amps];
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!.AbsolutePath);

        if (Fail is { } status)
        {
            return Task.FromResult(new HttpResponseMessage(status));
        }

        if (request.RequestUri.AbsolutePath != "/api/1/vitals")
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        var json = Body ?? new JsonObject
        {
            ["contactor_closed"] = ContactorClosed,
            ["vehicle_connected"] = VehicleConnected,
            ["evse_state"] = EvseState,
            ["vehicle_current_a"] = VehicleCurrentA,
            ["currentA_a"] = CurrentsA[0],
            ["currentB_a"] = CurrentsA[1],
            ["currentC_a"] = CurrentsA[2],
            ["voltageA_v"] = VoltagesV[0],
            ["voltageB_v"] = VoltagesV[1],
            ["voltageC_v"] = VoltagesV[2],
            ["session_energy_wh"] = SessionEnergyWh,
        }.ToJsonString();

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
    }
}
