using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Tesla.Link.Tests;

public class EspHomeLinkTests
{
    private const string User = "gleanvolt";
    private const string Password = " pass word ";

    private readonly FakeTimeProvider _time = new();

    private EspHomeLink Link(FakeEspHome esp) => new(
        esp.Client(),
        new TeslaLinkOptions(TeslaBackend.EspHome, null, null, new Uri("http://tesla-ble.test"), User, Password),
        _time);

    /// <summary>A device that answers every sensor the link reads, for an awake car.</summary>
    private static FakeEspHome AwakeCar(string charging = "Charging") => new FakeEspHome()
        .Get("sensor", "BLE Signal", FakeEspHome.Sensor("BLE Signal", -68))
        .Get("binary_sensor", "Asleep", FakeEspHome.Binary("binary_sensor", "Asleep", false))
        .Get("sensor", "Battery", FakeEspHome.Sensor("Battery", 62))
        .Get("number", "Charging Limit", FakeEspHome.Number("Charging Limit", 80))
        .Get("text_sensor", "Charging", FakeEspHome.Text("Charging", charging))
        .Get("number", "Charging Amps", FakeEspHome.Number("Charging Amps", 11))
        .Get("sensor", "Range", FakeEspHome.Sensor("Range", 150));

    /// <summary>Advances the fake clock in 100 ms steps until the call finishes (at most a minute).</summary>
    private async Task Run(Task call)
    {
        for (var i = 0; i < 600 && !call.IsCompleted; i++)
        {
            await Task.Delay(1);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }

        await call;
    }

    [Fact]
    public async Task Asleep_reads_only_the_asleep_sensor()
    {
        var esp = AwakeCar().Get("binary_sensor", "Asleep", FakeEspHome.Binary("binary_sensor", "Asleep", true));

        var state = await Link(esp).ReadAsync(CancellationToken.None);

        Assert.Equal(new TeslaChargeState(Asleep: true), state);
        Assert.Equal(["GET /sensor/BLE Signal", "GET /binary_sensor/Asleep"], esp.Requests);
    }

    [Fact]
    public async Task Awake_read_maps_every_sensor()
    {
        var esp = AwakeCar();

        var state = await Link(esp).ReadAsync(CancellationToken.None);

        Assert.Equal(new TeslaChargeState(false, 62, 80, TeslaChargingState.Charging, 11, 241.4), state);
        Assert.DoesNotContain(esp.Requests, r => r.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Paths_escape_entity_names()
    {
        var esp = AwakeCar();
        var seen = new List<string>();
        var link = new EspHomeLink(
            new HttpClient(new Recorder(esp, seen)),
            new TeslaLinkOptions(TeslaBackend.EspHome, null, null, new Uri("http://tesla-ble.test/"), User, Password),
            _time);

        await link.ReadAsync(CancellationToken.None);

        Assert.Contains("http://tesla-ble.test/number/Charging%20Amps", seen);
        Assert.Equal("/number/Charging%20Amps", EspHomeEntities.Path("number", "Charging Amps"));
    }

    [Theory]
    [InlineData("Disconnected", TeslaChargingState.Disconnected)]
    [InlineData("No Power", TeslaChargingState.Stopped)]
    [InlineData("Stopped", TeslaChargingState.Stopped)]
    [InlineData("Starting", TeslaChargingState.Starting)]
    [InlineData("Calibrating", TeslaChargingState.Starting)]
    [InlineData("Complete", TeslaChargingState.Complete)]
    [InlineData("Unknown", TeslaChargingState.Unknown)]
    public async Task Read_maps_the_charging_text(string text, TeslaChargingState expected)
    {
        var state = await Link(AwakeCar(text)).ReadAsync(CancellationToken.None);

        Assert.Equal(expected, state.Charging);
    }

    [Fact]
    public async Task No_data_from_the_car_yet_is_Unreachable_and_nothing_else_is_read()
    {
        // ESPHome sends a text sensor with no state yet as an empty value; the binary sensor then reads OFF regardless.
        var esp = AwakeCar(charging: "");

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(esp).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Unreachable, error.Failure);
        Assert.Equal("The ESP32 has not heard from the car yet.", error.Message);
        Assert.Equal(["GET /sensor/BLE Signal", "GET /binary_sensor/Asleep", "GET /text_sensor/Charging"], esp.Requests);
    }

    [Fact]
    public async Task Sensors_without_a_state_read_as_null()
    {
        var esp = AwakeCar()
            .Get("sensor", "Battery", FakeEspHome.Sensor("Battery", null))
            .Get("number", "Charging Amps", FakeEspHome.Number("Charging Amps", null));

        var state = await Link(esp).ReadAsync(CancellationToken.None);

        Assert.Null(state.BatteryPercent);
        Assert.Null(state.ChargeAmps);
        Assert.Equal(80, state.ChargeLimitPercent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[true]")]
    [InlineData("""{"id":"binary_sensor/Asleep","value":"ON"}""")]
    [InlineData("""{"id":"binary_sensor/Asleep"}""")]
    public async Task An_unclear_asleep_answer_is_Rejected_and_nothing_else_is_read(string body)
    {
        var esp = AwakeCar().Get("binary_sensor", "Asleep", body);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(esp).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
        Assert.Equal(["GET /sensor/BLE Signal", "GET /binary_sensor/Asleep"], esp.Requests);
    }

    [Fact]
    public async Task An_ESP32_that_has_lost_the_car_is_Unreachable_and_nothing_else_is_read()
    {
        // The BLE client's RSSI sensor publishes NaN (null in the web_server's JSON) when the Bluetooth connection
        // closes, and has no state before the first one; every other entity keeps its last value.
        var esp = AwakeCar().Get("sensor", "BLE Signal", FakeEspHome.Sensor("BLE Signal", null));

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(esp).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Unreachable, error.Failure);
        Assert.Equal("The ESP32 has lost the car.", error.Message);
        Assert.Equal(["GET /sensor/BLE Signal"], esp.Requests);
    }

    [Fact]
    public async Task A_malformed_sensor_answer_is_Rejected_and_truncated()
    {
        var esp = AwakeCar().Get("sensor", "Battery", "<html>" + new string('x', 500) + "</html>");

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(esp).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
        Assert.True(error.Message.Length < 300, error.Message);
    }

    [Fact]
    public async Task A_missing_entity_is_Rejected_and_named()
    {
        var esp = AwakeCar().GetStatus("sensor", "Range", HttpStatusCode.NotFound, "");

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(esp).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Rejected, error.Failure);
        Assert.Contains("Range", error.Message);
    }

    [Fact]
    public async Task Set_amps_posts_then_waits_until_the_number_reads_back()
    {
        var old = FakeEspHome.Number("Charging Amps", 16);
        var esp = new FakeEspHome()
            .Get("number", "Charging Amps", old, old, FakeEspHome.Number("Charging Amps", 8))
            .Post("number", "Charging Amps", "set");

        await Run(Link(esp).SetChargingAmpsAsync(8, CancellationToken.None));

        Assert.Equal(1, esp.Count("POST /number/Charging Amps/set"));
        Assert.Contains("POST /number/Charging Amps/set?value=8", esp.Requests);
        Assert.Equal(3, esp.Count("GET /number/Charging Amps"));
    }

    [Fact]
    public async Task Set_amps_already_at_the_value_posts_nothing()
    {
        var esp = new FakeEspHome()
            .Get("number", "Charging Amps", FakeEspHome.Number("Charging Amps", 8))
            .Post("number", "Charging Amps", "set");

        await Link(esp).SetChargingAmpsAsync(8, CancellationToken.None);

        Assert.Equal(0, esp.Count("POST /number/Charging Amps/set"));
    }

    [Fact]
    public async Task Set_amps_that_never_reads_back_times_out()
    {
        var esp = new FakeEspHome()
            .Get("number", "Charging Amps", FakeEspHome.Number("Charging Amps", 16))
            .Post("number", "Charging Amps", "set");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2), _time);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Run(Link(esp).SetChargingAmpsAsync(8, cts.Token)));

        Assert.Equal(TeslaLinkFailure.TimedOut, error.Failure);
        Assert.Equal(1, esp.Count("POST /number/Charging Amps/set"));
        Assert.InRange(esp.Count("GET /number/Charging Amps"), 4, 6);
    }

    [Fact]
    public async Task Start_when_the_switch_is_already_on_posts_nothing()
    {
        var esp = AwakeCar()
            .Get("switch", "Charger", FakeEspHome.Binary("switch", "Charger", true))
            .Post("switch", "Charger", "turn_on");

        await Link(esp).StartChargingAsync(CancellationToken.None);

        Assert.Equal(0, esp.Count("POST /switch/Charger/turn_on"));
    }

    [Fact]
    public async Task Start_on_a_complete_car_posts_nothing()
    {
        var esp = AwakeCar("Complete")
            .Get("switch", "Charger", FakeEspHome.Binary("switch", "Charger", false))
            .Post("switch", "Charger", "turn_on");

        await Link(esp).StartChargingAsync(CancellationToken.None);

        Assert.Equal(0, esp.Count("POST /switch/Charger/turn_on"));
    }

    [Fact]
    public async Task Start_turns_the_switch_on_and_waits_for_it()
    {
        var off = FakeEspHome.Binary("switch", "Charger", false);
        var esp = AwakeCar("Stopped")
            .Get("switch", "Charger", off, off, FakeEspHome.Binary("switch", "Charger", true))
            .Post("switch", "Charger", "turn_on");

        await Run(Link(esp).StartChargingAsync(CancellationToken.None));

        Assert.Equal(1, esp.Count("POST /switch/Charger/turn_on"));
        Assert.Equal(3, esp.Count("GET /switch/Charger"));
    }

    [Fact]
    public async Task Stop_when_the_switch_is_already_off_posts_nothing()
    {
        var esp = new FakeEspHome()
            .Get("switch", "Charger", FakeEspHome.Binary("switch", "Charger", false))
            .Post("switch", "Charger", "turn_off");

        await Link(esp).StopChargingAsync(CancellationToken.None);

        Assert.Equal(0, esp.Count("POST /switch/Charger/turn_off"));
    }

    [Fact]
    public async Task Stop_turns_the_switch_off_and_waits_for_it()
    {
        var on = FakeEspHome.Binary("switch", "Charger", true);
        var esp = new FakeEspHome()
            .Get("switch", "Charger", on, FakeEspHome.Binary("switch", "Charger", false))
            .Post("switch", "Charger", "turn_off");

        await Run(Link(esp).StopChargingAsync(CancellationToken.None));

        Assert.Equal(1, esp.Count("POST /switch/Charger/turn_off"));
    }

    [Fact]
    public async Task Wake_presses_the_button_and_waits_until_the_car_is_awake()
    {
        var asleep = FakeEspHome.Binary("binary_sensor", "Asleep", true);
        var esp = new FakeEspHome()
            .Get("binary_sensor", "Asleep", asleep, FakeEspHome.Binary("binary_sensor", "Asleep", false))
            .Post("button", "Wake up", "press");

        await Run(Link(esp).WakeAsync(CancellationToken.None));

        Assert.Equal(["POST /button/Wake up/press", "GET /binary_sensor/Asleep", "GET /binary_sensor/Asleep"], esp.Requests);
    }

    [Fact]
    public async Task A_wrong_password_is_Refused()
    {
        var esp = AwakeCar();
        esp.Auth = (User, "other");

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(esp).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Refused, error.Failure);
        Assert.Contains("the ESP32's web password", error.Message);
    }

    [Fact]
    public async Task The_right_password_is_sent_as_given()
    {
        var esp = AwakeCar();
        esp.Auth = (User, Password);

        var state = await Link(esp).ReadAsync(CancellationToken.None);

        Assert.False(state.Asleep);
    }

    [Fact]
    public async Task An_unreachable_device_is_Unreachable()
    {
        var esp = new FakeEspHome { Throws = new HttpRequestException("Connection refused") };

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(esp).ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.Unreachable, error.Failure);
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Fact]
    public async Task A_cancelled_call_is_TimedOut()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => Link(AwakeCar()).ReadAsync(cts.Token));

        Assert.Equal(TeslaLinkFailure.TimedOut, error.Failure);
    }

    [Fact]
    public async Task No_address_is_NotSetUp()
    {
        var link = new EspHomeLink(new FakeEspHome().Client(), new TeslaLinkOptions(TeslaBackend.EspHome, null, null, null, null, null), _time);

        var error = await Assert.ThrowsAsync<TeslaLinkException>(() => link.ReadAsync(CancellationToken.None));

        Assert.Equal(TeslaLinkFailure.NotSetUp, error.Failure);
    }

    [Fact]
    public async Task Check_reports_the_ESPHome_version()
    {
        var esp = new FakeEspHome().Get("text_sensor", "Version", FakeEspHome.Text("Version", "2026.12.0"));

        var check = await Link(esp).CheckAsync(CancellationToken.None);

        Assert.Equal(new TeslaLinkCheck(true, "2026.12.0", null), check);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"value":5}""")]
    public async Task Check_tolerates_odd_version_bodies(string body)
    {
        var esp = new FakeEspHome().Get("text_sensor", "Version", body);

        var check = await Link(esp).CheckAsync(CancellationToken.None);

        Assert.True(check.Reachable);
        Assert.Null(check.BackendVersion);
    }

    [Fact]
    public async Task Check_with_a_wrong_password_says_so_without_throwing()
    {
        var esp = new FakeEspHome().Get("text_sensor", "Version", FakeEspHome.Text("Version", "2026.12.0"));
        esp.Auth = (User, "other");

        var check = await Link(esp).CheckAsync(CancellationToken.None);

        Assert.False(check.Reachable);
        Assert.Contains("the ESP32's web password", check.Problem);
    }

    [Fact]
    public async Task Check_of_an_unreachable_device_says_so_without_throwing()
    {
        var esp = new FakeEspHome { Throws = new HttpRequestException("Connection refused") };

        var check = await Link(esp).CheckAsync(CancellationToken.None);

        Assert.False(check.Reachable);
        Assert.NotNull(check.Problem);
    }

    [Fact]
    public void Paths_match_the_yaml()
    {
        var yaml = File.ReadAllText(YamlPath());
        var names = typeof(EspHomeEntities)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name != nameof(EspHomeEntities.ComponentCommit))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.Matches(new Regex($@"name: {Regex.Escape(name)}\r?$", RegexOptions.Multiline), yaml));
        Assert.Matches(new Regex($@"^  tesla_ble_ref: {EspHomeEntities.ComponentCommit}\r?$", RegexOptions.Multiline), yaml);
    }

    private static string YamlPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "esphome", "tesla-ble-gleanvolt.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("esphome/tesla-ble-gleanvolt.yaml was not found above the test's directory.");
    }

    /// <summary>Records the absolute URLs the link asks for, then hands the request on.</summary>
    private sealed class Recorder(HttpMessageHandler inner, List<string> seen) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Add(request.RequestUri!.AbsoluteUri);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
