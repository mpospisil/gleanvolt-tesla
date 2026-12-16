using System.Net;

namespace Gleanvolt.Tesla.Link.Tests;

public class ProxyLinkTests
{
    private const string Vin = "5YJ3E1EA7KF000001";

    private static ProxyLink Link(FakeProxy proxy) => new(
        proxy.Client(),
        new TeslaLinkOptions(TeslaBackend.Proxy, new Uri("http://proxy.test:8080"), Vin, null, null, null));

    [Fact]
    public async Task Read_of_an_asleep_car_asks_only_the_body_controller()
    {
        var proxy = new FakeProxy().On("body_controller_state", FakeProxy.BodyController(asleep: true));

        var state = await Link(proxy).ReadAsync(CancellationToken.None);

        Assert.True(state.Asleep);
        var request = Assert.Single(proxy.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.EndsWith($"/api/1/vehicles/{Vin}/body_controller_state", request.Url.AbsolutePath);
    }

    [Fact]
    public async Task Read_of_an_awake_car_maps_charge_state()
    {
        var proxy = new FakeProxy()
            .On("body_controller_state", FakeProxy.BodyController(asleep: false))
            .On("vehicle_data", FakeProxy.ChargeState(62, 80, "Charging", 11, 150));

        var state = await Link(proxy).ReadAsync(CancellationToken.None);

        Assert.Equal(new TeslaChargeState(false, 62, 80, TeslaChargingState.Charging, 11, 241.4), state);
        Assert.EndsWith($"/api/1/vehicles/{Vin}/vehicle_data?endpoints=charge_state", proxy.Requests[1].Url.PathAndQuery);
    }

    [Theory]
    [InlineData("Disconnected", TeslaChargingState.Disconnected)]
    [InlineData("Stopped", TeslaChargingState.Stopped)]
    [InlineData("Starting", TeslaChargingState.Starting)]
    [InlineData("Complete", TeslaChargingState.Complete)]
    [InlineData("NoPower", TeslaChargingState.Stopped)]
    [InlineData("Something new", TeslaChargingState.Unknown)]
    public async Task Read_maps_the_charging_state(string reported, TeslaChargingState expected)
    {
        var proxy = new FakeProxy()
            .On("body_controller_state", FakeProxy.BodyController(asleep: false))
            .On("vehicle_data", FakeProxy.ChargeState(50, 90, reported, 0, 100));

        var state = await Link(proxy).ReadAsync(CancellationToken.None);

        Assert.Equal(expected, state.Charging);
    }

    [Fact]
    public async Task Read_never_asks_to_wake()
    {
        var proxy = new FakeProxy()
            .On("body_controller_state", FakeProxy.BodyController(asleep: false))
            .On("vehicle_data", FakeProxy.ChargeState(62, 80, "Charging", 11, 150));

        await Link(proxy).ReadAsync(CancellationToken.None);

        Assert.All(proxy.Requests, r => Assert.DoesNotContain("wakeup", r.Url.ToString()));
    }

    [Fact]
    public async Task Set_amps_posts_a_string_value_and_waits()
    {
        var proxy = new FakeProxy().On("set_charging_amps", FakeProxy.Command(true, ""));

        await Link(proxy).SetChargingAmpsAsync(8, CancellationToken.None);

        var request = Assert.Single(proxy.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith($"/api/1/vehicles/{Vin}/command/set_charging_amps?wait=true", request.Url.PathAndQuery);
        Assert.Equal("""{"charging_amps":"8"}""", request.Body);
    }

    [Theory]
    [InlineData("wake_up")]
    [InlineData("charge_start")]
    [InlineData("charge_stop")]
    public async Task Commands_post_and_wait(string command)
    {
        var proxy = new FakeProxy().On(command, FakeProxy.Command(true, ""));
        var link = Link(proxy);

        await (command switch
        {
            "wake_up" => link.WakeAsync(CancellationToken.None),
            "charge_start" => link.StartChargingAsync(CancellationToken.None),
            _ => link.StopChargingAsync(CancellationToken.None),
        });

        var request = Assert.Single(proxy.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith($"/api/1/vehicles/{Vin}/command/{command}?wait=true", request.Url.PathAndQuery);
    }

    [Theory]
    [InlineData("is_charging")]
    [InlineData("complete")]
    public async Task Start_on_a_car_already_charging_is_done(string reason)
    {
        var proxy = new FakeProxy().On("charge_start", FakeProxy.Command(false, reason), HttpStatusCode.ServiceUnavailable);

        await Link(proxy).StartChargingAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stop_on_a_car_not_charging_is_done()
    {
        var proxy = new FakeProxy().On("charge_stop", FakeProxy.Command(false, "not_charging"), HttpStatusCode.ServiceUnavailable);

        await Link(proxy).StopChargingAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_refused_command_is_Rejected_with_the_reason()
    {
        var proxy = new FakeProxy().On("charge_start", FakeProxy.Command(false, "vehicle unavailable"), HttpStatusCode.ServiceUnavailable);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).StartChargingAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
        Assert.Contains("vehicle unavailable", error.Message);
    }

    [Fact]
    public async Task A_result_false_on_a_200_is_Rejected()
    {
        var proxy = new FakeProxy().On("charge_stop", FakeProxy.Command(false, "busy"));

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).StopChargingAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
        Assert.Contains("busy", error.Message);
    }

    [Fact]
    public async Task An_unreachable_proxy_is_Unreachable()
    {
        var proxy = new FakeProxy { Throws = new HttpRequestException("Connection refused") };

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Unreachable, error.Failure);
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Fact]
    public async Task A_cancelled_call_is_TimedOut()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var proxy = new FakeProxy().On("charge_start", FakeProxy.Command(true, ""));

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).StartChargingAsync(cts.Token));

        Assert.Equal(TeslaLinkFailure.TimedOut, error.Failure);
    }

    [Fact]
    public async Task A_success_reason_with_a_prefix_is_still_done()
    {
        var proxy = new FakeProxy().On("charge_start", FakeProxy.Command(false, "car could not execute command: is_charging"), HttpStatusCode.ServiceUnavailable);

        await Link(proxy).StartChargingAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stop_answered_is_charging_is_Rejected()
    {
        var proxy = new FakeProxy().On("charge_stop", FakeProxy.Command(false, "is_charging"), HttpStatusCode.ServiceUnavailable);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).StopChargingAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
    }

    [Theory]
    [InlineData("command did not complete")]
    [InlineData("incomplete")]
    public async Task Free_text_containing_complete_is_Rejected(string reason)
    {
        var proxy = new FakeProxy().On("charge_start", FakeProxy.Command(false, reason), HttpStatusCode.ServiceUnavailable);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).StartChargingAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
    }

    [Fact]
    public async Task A_non_JSON_error_body_containing_complete_is_Rejected_and_truncated()
    {
        var body = "<html>could not complete " + new string('x', 500) + "</html>";
        var proxy = new FakeProxy().On("charge_start", body, HttpStatusCode.ServiceUnavailable);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).StartChargingAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
        Assert.True(error.Message.Length < 300);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("42")]
    [InlineData("""{"response":{"response":{"vehicleSleepStatus":7}}}""")]
    public async Task A_malformed_body_controller_answer_is_Rejected(string json)
    {
        var proxy = new FakeProxy()
            .On("body_controller_state", json)
            .On("vehicle_data", FakeProxy.ChargeState(62, 80, "Charging", 11, 150));

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
        Assert.DoesNotContain(proxy.Requests, r => r.Url.AbsolutePath.EndsWith("vehicle_data"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"response":{"response":{"charge_state":5}}}""")]
    public async Task A_malformed_vehicle_data_answer_is_Rejected(string json)
    {
        var proxy = new FakeProxy()
            .On("body_controller_state", FakeProxy.BodyController(asleep: false))
            .On("vehicle_data", json);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(proxy).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("""{"version":5}""")]
    [InlineData("")]
    public async Task Check_tolerates_odd_version_bodies(string json)
    {
        var proxy = new FakeProxy().On("/api/proxy/1/version", json);

        var check = await Link(proxy).CheckAsync(CancellationToken.None);

        Assert.True(check.Reachable);
        Assert.Null(check.BackendVersion);
    }

    [Fact]
    public async Task Check_reports_the_proxy_version()
    {
        var proxy = new FakeProxy().On("/api/proxy/1/version", """{"version":"2.5.0"}""");

        var check = await Link(proxy).CheckAsync(CancellationToken.None);

        Assert.True(check.Reachable);
        Assert.Equal("2.5.0", check.BackendVersion);
        Assert.Null(check.Problem);
    }

    [Fact]
    public async Task Check_of_an_unreachable_proxy_says_so_without_throwing()
    {
        var proxy = new FakeProxy { Throws = new HttpRequestException("Connection refused") };

        var check = await Link(proxy).CheckAsync(CancellationToken.None);

        Assert.False(check.Reachable);
        Assert.NotNull(check.Problem);
    }
}
