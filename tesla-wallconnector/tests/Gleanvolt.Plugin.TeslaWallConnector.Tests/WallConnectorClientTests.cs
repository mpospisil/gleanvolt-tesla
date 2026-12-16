using System.Net;
using Gleanvolt.Chargers;
using Gleanvolt.Providers.Testing;

namespace Gleanvolt.Plugin.TeslaWallConnector.Tests;

public sealed class WallConnectorClientTests : IAsyncLifetime
{
    private static readonly PluginInfo Plugin = new("tesla-wallconnector", "Tesla Wall Connector", "TeslaWallConnector", 8112, 80);

    private readonly FakeWallConnector _unit = new();
    private PluginHarness? _harness;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_harness is not null)
        {
            await _harness.DisposeAsync();
        }
    }

    private WallConnectorClient Client(string? host = "192.168.1.60")
    {
        _harness = new PluginHarness(Plugin, host is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?> { ["TeslaWallConnector:Host"] = host });
        return new WallConnectorClient(_harness.FakeClients(_unit), _harness.Settings);
    }

    [Fact]
    public async Task A_three_phase_charge_reads_its_power()
    {
        _unit.Charging(10);
        _unit.SessionEnergyWh = 1234;

        var vitals = await Client().GetVitalsAsync(CancellationToken.None);

        Assert.Equal(["/api/1/vitals"], _unit.Requests);
        Assert.True(vitals.VehicleConnected);
        Assert.True(vitals.ContactorClosed);
        Assert.Equal(11, vitals.EvseState);
        Assert.Equal(10, vitals.VehicleCurrentA);
        Assert.Equal(3, vitals.Phases.Count);
        Assert.Equal(1234, vitals.SessionEnergyWh);
        Assert.Equal(6900, VitalsMath.PowerWatts(vitals), 6);
        Assert.True(VitalsMath.Flowing(vitals));
    }

    [Fact]
    public async Task A_single_phase_unit_counts_one_phase()
    {
        _unit.Charging(16);
        _unit.CurrentsA = [16, 0, 0];
        _unit.VoltagesV = [230, 0, 0];

        var vitals = await Client().GetVitalsAsync(CancellationToken.None);

        Assert.Equal(16 * 230, VitalsMath.PowerWatts(vitals), 6);
    }

    [Fact]
    public void Flowing_needs_the_contactor_and_a_current()
    {
        static WallConnectorVitals V(bool closed, double amps) => new(true, closed, 11, amps, [(amps, 230)], 0);

        Assert.True(VitalsMath.Flowing(V(true, 1.0)));
        Assert.False(VitalsMath.Flowing(V(true, 0.9)));
        Assert.False(VitalsMath.Flowing(V(false, 16)));
    }

    [Fact]
    public void Power_is_never_negative()
    {
        var v = new WallConnectorVitals(true, true, 11, 0, [(-3, 230)], 0);

        Assert.Equal(0, VitalsMath.PowerWatts(v));
    }

    [Theory]
    [InlineData("<html>hello</html>")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("{\"something\":\"else\"}")]
    [InlineData("{\"vehicle_connected\":\"yes\",\"contactor_closed\":true}")]
    public async Task A_page_that_is_not_vitals_is_NotAWallConnector(string body)
    {
        _unit.Body = body;

        var error = await Assert.ThrowsAsync<WallConnectorException>(() => Client().GetVitalsAsync(CancellationToken.None));

        Assert.Equal(WallConnectorFailure.NotAWallConnector, error.Failure);
        Assert.Equal(["/api/1/vitals"], _unit.Requests);
    }

    [Fact]
    public async Task An_HTTP_error_is_NotAWallConnector()
    {
        _unit.Fail = System.Net.HttpStatusCode.NotFound;

        var error = await Assert.ThrowsAsync<WallConnectorException>(() => Client().GetVitalsAsync(CancellationToken.None));

        Assert.Equal(WallConnectorFailure.NotAWallConnector, error.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_server_error_is_Unreachable_as_a_rebooting_unit_answers(HttpStatusCode status)
    {
        _unit.Fail = status;

        var error = await Assert.ThrowsAsync<WallConnectorException>(() => Client().GetVitalsAsync(CancellationToken.None));

        Assert.Equal(WallConnectorFailure.Unreachable, error.Failure);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message);
    }

    [Fact]
    public async Task No_address_is_NoAddress()
    {
        var error = await Assert.ThrowsAsync<WallConnectorException>(() => Client(host: null).GetVitalsAsync(CancellationToken.None));

        Assert.Equal(WallConnectorFailure.NoAddress, error.Failure);
        Assert.Empty(_unit.Requests);
    }

    [Fact]
    public async Task A_connection_failure_is_Unreachable()
    {
        var client = new WallConnectorClient(
            (_harness = new PluginHarness(Plugin, new Dictionary<string, string?> { ["TeslaWallConnector:Host"] = "192.168.1.60" }))
                .FakeClients(new ThrowingHandler()),
            _harness.Settings);

        var error = await Assert.ThrowsAsync<WallConnectorException>(() => client.GetVitalsAsync(CancellationToken.None));

        Assert.Equal(WallConnectorFailure.Unreachable, error.Failure);
    }

    [Fact]
    public async Task A_body_that_never_ends_is_Unreachable_within_the_timeout()
    {
        var client = new WallConnectorClient(
            (_harness = new PluginHarness(Plugin, new Dictionary<string, string?> { ["TeslaWallConnector:Host"] = "192.168.1.60" }))
                .FakeClients(new StallingBodyHandler()),
            _harness.Settings,
            TimeSpan.FromMilliseconds(200));

        var read = client.GetVitalsAsync(CancellationToken.None);
        var finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(read, finished);
        var error = await Assert.ThrowsAsync<WallConnectorException>(() => read);
        Assert.Equal(WallConnectorFailure.Unreachable, error.Failure);
    }

    /// <summary>Sends the headers at once, then a body that never ends.</summary>
    private sealed class StallingBodyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StallingContent() });

        private sealed class StallingContent : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
                SerializeToStreamAsync(stream, context, CancellationToken.None);

            protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken) =>
                await Task.Delay(Timeout.Infinite, cancellationToken);

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("no route to host");
    }
}
