using System.Net;
using System.Text;
using Gleanvolt.Chargers;
using Gleanvolt.Devices.Hosting;
using Gleanvolt.Providers.Testing;
using Gleanvolt.Tesla.Link;
using Microsoft.Extensions.DependencyInjection;

namespace Gleanvolt.Plugin.TeslaWallConnector.Tests;

/// <summary>
/// A tester's recording is attached to a public issue: the car's VIN must not be in it. The car link's HTTP clients are
/// registered as the plugin's Program.cs registers them, with the recorder in the chain.
/// </summary>
public sealed class RecordingTests : IAsyncDisposable
{
    private const string Vin = "5YJ3E1EA7KF000001";

    private readonly PluginHarness _harness = new(new PluginInfo("tesla-wallconnector", "Tesla Wall Connector", "TeslaWallConnector", 8112, 80));

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task A_recording_of_the_proxy_has_no_VIN_while_the_proxy_still_gets_it()
    {
        var proxy = new VinEchoingProxy();
        var recorder = new DeviceRecorder(TimeProvider.System);
        var services = new ServiceCollection();
        services.AddSingleton(recorder);
        services.AddTransient<RecordingHandler>();
        services.AddTeslaLinkClients(recording => recording.AddHttpMessageHandler<RecordingHandler>());
        services.AddHttpClient(TeslaLinkFactory.ProxyClientName).ConfigurePrimaryHttpMessageHandler(() => proxy);
        await using var provider = services.BuildServiceProvider();

        _harness.Settings.Get("backend").Save("proxy");
        _harness.Settings.Get("proxyUrl").Save("http://proxy.test:8080");
        _harness.Settings.Get("vin").Save(Vin);
        var links = new TeslaLinkFactory(_harness.Settings, provider.GetRequiredService<IHttpClientFactory>(), "TeslaWallConnector", TimeProvider.System);

        recorder.Start();
        var state = await links.Create().ReadAsync(CancellationToken.None);
        var recording = recorder.ToJson("tesla-wallconnector", "test", null);

        Assert.Equal(TeslaChargingState.Charging, state.Charging);
        Assert.All(proxy.Paths, path => Assert.Contains($"/api/1/vehicles/{Vin}/", path));
        Assert.Equal(2, recorder.Count);
        Assert.DoesNotContain(Vin, recording, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/api/1/vehicles/VIN/body_controller_state", recording);
        Assert.Contains("/api/1/vehicles/VIN/vehicle_data", recording);
    }

    /// <summary>A proxy that answers an awake, charging car and, as the real one may, names the VIN in its answers.</summary>
    private sealed class VinEchoingProxy : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            Paths.Add(path);
            var answer = path.Contains("body_controller_state", StringComparison.Ordinal)
                ? """{"vehicleSleepStatus":"VEHICLE_SLEEP_STATUS_AWAKE"}"""
                : """{"charge_state":{"battery_level":60,"charging_state":"Charging"}}""";
            var json = "{\"response\":{\"result\":true,\"vin\":\"" + Vin + "\",\"response\":" + answer + "}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
