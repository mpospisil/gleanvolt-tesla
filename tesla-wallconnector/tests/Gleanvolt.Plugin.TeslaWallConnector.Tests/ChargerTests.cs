using System.Net;
using Gleanvolt.Chargers;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Charger;
using Gleanvolt.Providers.Testing;
using Gleanvolt.Tesla.Link;
using Gleanvolt.Tesla.Link.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.TeslaWallConnector.Tests;

/// <summary>
/// The Wall Connector charger through the SDK's test hub: readings from the (synthetic) vitals, commands through the
/// fake car link. Every link call is in <see cref="FakeTeslaLink.Calls"/>; reads never reach the car.
/// </summary>
public sealed class ChargerTests : IAsyncLifetime
{
    private const string WrongCar = "Another car is on the Wall Connector; the Tesla is not plugged in.";

    private static readonly PluginInfo Plugin = new("tesla-wallconnector", "Tesla Wall Connector", "TeslaWallConnector", 8112, 80);
    private static readonly ChargerLimits Limits = new(5, 16, 3, 230);

    private readonly FakeWallConnector _unit = new();
    private readonly FakeTeslaLink _link = new() { State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Stopped, 16) };
    private PluginHarness _harness = null!;

    public Task InitializeAsync()
    {
        _harness = new PluginHarness(Plugin, new Dictionary<string, string?> { ["TeslaWallConnector:Host"] = "192.168.1.60" });

        // A car plugged in and idle, unless a test says otherwise.
        _unit.VehicleConnected = true;
        _unit.EvseState = 4;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private TeslaWallConnectorCharger Charger(TimeProvider? time = null)
    {
        var options = new TeslaWallConnectorOptions(_harness.Settings);
        var client = new WallConnectorClient(_harness.FakeClients(_unit), _harness.Settings, options.RequestTimeout);
        return new TeslaWallConnectorCharger(client, () => _link, options, time ?? TimeProvider.System, NullLogger<TeslaWallConnectorCharger>.Instance);
    }

    private Task<ChargerTestHub> ConnectAsync(TeslaWallConnectorCharger charger) => _harness.ConnectAsync(charger, Limits);

    // The Tesla is the car drawing: the Wall Connector shows the flow and the car says it is charging.
    private void TeslaCharges(double amps)
    {
        _unit.Charging(amps);
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Charging, (int)amps);
    }

    private void StopsFlowing()
    {
        _unit.ContactorClosed = false;
        _unit.VehicleCurrentA = 0;
        _unit.CurrentsA = [0, 0, 0];
        _unit.EvseState = 4;
    }

    [Fact]
    public async Task A_charging_car_reads_Charging_with_its_power()
    {
        _unit.Charging(10);
        var hub = await ConnectAsync(Charger());

        var reading = await hub.ReadAsync();

        Assert.Equal(new ChargerCapabilities(5, 16, 3), hub.Capabilities);
        Assert.Equal(ChargerState.Charging, reading.Status);
        Assert.Equal(3 * 230 * 10, reading.PowerWatts, precision: 6);
        Assert.Equal(10, reading.CurrentAmps);
        Assert.Equal(16, reading.MaxCurrentAmps);
        Assert.True(reading.ChargingAllowed);
        Assert.Equal("11", reading.Mode);
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public async Task An_unplugged_Wall_Connector_reads_Available()
    {
        _unit.VehicleConnected = false;
        var hub = await ConnectAsync(Charger());

        var reading = await hub.ReadAsync();

        Assert.Equal(ChargerState.Available, reading.Status);
        Assert.Equal(0, reading.PowerWatts);
    }

    [Fact]
    public async Task Pause_while_flowing_stops_the_car_and_reads_SuspendedEvse_at_0_A()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        Assert.True((await hub.SetChargingAllowedAsync(true)).Succeeded);
        TeslaCharges(10);
        _link.Calls.Clear();

        var result = await hub.SetCurrentAsync(0);
        StopsFlowing();
        var reading = await hub.ReadAsync();

        Assert.True(result.Succeeded, result.Error);
        // Read without a wake: the stop goes only to a Tesla that is itself charging.
        Assert.Equal(["Read", "StopCharging"], _link.Calls);
        Assert.True(charger.Paused);
        Assert.Equal(ChargerState.SuspendedEvse, reading.Status);
        Assert.Equal(0, reading.CurrentAmps);
        Assert.True(reading.ChargingAllowed);
    }

    [Fact]
    public async Task Pause_with_nothing_flowing_sends_nothing()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var result = await hub.SetCurrentAsync(0);
        var reading = await hub.ReadAsync();

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(_link.Calls);
        Assert.True(charger.Paused);
        Assert.Equal(ChargerState.SuspendedEvse, reading.Status);
    }

    [Fact]
    public async Task Stop_with_nothing_flowing_sends_nothing_and_reads_SuspendedEvse()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var result = await hub.SetChargingAllowedAsync(false);
        var reading = await hub.ReadAsync();

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(_link.Calls);
        Assert.True(charger.Stopped);
        Assert.Equal(ChargerState.SuspendedEvse, reading.Status);
        Assert.False(reading.ChargingAllowed);
    }

    [Fact]
    public async Task Resume_sets_amps_then_starts()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(true);
        await hub.SetCurrentAsync(0);
        _link.Calls.Clear();

        var result = await hub.SetCurrentAsync(8);

        Assert.True(result.Succeeded, result.Error);
        // The read is the wrong-car check every start and setpoint makes; then the amps go first, then the start.
        Assert.Equal(["Read", "SetChargingAmps(8)", "StartCharging"], _link.Calls);
        Assert.False(charger.Paused);
        Assert.Equal(8, (await hub.ReadAsync()).CurrentAmps);
    }

    [Fact]
    public async Task A_setpoint_under_a_stop_sets_the_amps_and_does_not_start()
    {
        var hub = await ConnectAsync(Charger());
        await hub.SetChargingAllowedAsync(false);

        var result = await hub.SetCurrentAsync(8);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "SetChargingAmps(8)"], _link.Calls);
    }

    [Fact]
    public async Task A_start_under_a_pause_does_not_reach_the_car()
    {
        _link.Asleep = true;
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetCurrentAsync(0);

        var result = await hub.SetChargingAllowedAsync(true);

        Assert.True(result.Succeeded, result.Error);
        // Nothing will be sent, so the car is neither read nor woken.
        Assert.Empty(_link.Calls);
        Assert.True((await hub.ReadAsync()).ChargingAllowed);
        Assert.True(charger.Paused);
        Assert.False(charger.Stopped);
    }

    [Fact]
    public async Task An_asleep_Tesla_is_woken_once_before_a_start()
    {
        _link.Asleep = true;
        var wake = _link.Block("Wake");
        var hub = await ConnectAsync(Charger());

        var command = hub.SetChargingAllowedAsync(true);
        await PluginHarness.Eventually(() => _link.Calls.Contains("Wake"), "the car is woken");
        _link.Asleep = false;
        wake.SetResult();
        var result = await command;

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "Wake", "Read", "StartCharging"], _link.Calls);
    }

    [Fact]
    public async Task A_Tesla_that_stays_asleep_fails_the_start_without_latching()
    {
        _link.Asleep = true;
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var result = await hub.SetChargingAllowedAsync(true);

        Assert.False(result.Succeeded);
        Assert.Equal(["Read", "Wake", "Read"], _link.Calls);
        Assert.False(charger.WrongCarLatched);
    }

    [Fact]
    public async Task A_Tesla_without_its_cable_in_latches_wrong_car_and_sends_nothing_more()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var first = await hub.SetChargingAllowedAsync(true);
        _link.Calls.Clear();
        var second = await hub.SetChargingAllowedAsync(true);
        var setpoint = await hub.SetCurrentAsync(10);

        Assert.False(first.Succeeded);
        Assert.Equal(WrongCar, first.Error);
        Assert.True(charger.WrongCarLatched);
        Assert.False(second.Succeeded);
        Assert.Equal(WrongCar, second.Error);
        Assert.False(setpoint.Succeeded);
        Assert.Equal(WrongCar, setpoint.Error);
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public async Task A_car_whose_charging_state_is_unknown_fails_without_latching()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Unknown);
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var result = await hub.SetChargingAllowedAsync(true);

        Assert.False(result.Succeeded);
        Assert.Equal("The car's charging state is unknown.", result.Error);
        Assert.False(charger.WrongCarLatched);
        Assert.Equal(["Read"], _link.Calls);
    }

    [Fact]
    public async Task An_unreachable_car_after_a_wake_fails_with_that_reason_without_latching()
    {
        _link.Asleep = true;
        var wake = _link.Block("Wake");
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var command = hub.SetChargingAllowedAsync(true);
        await PluginHarness.Eventually(() => _link.Calls.Contains("Wake"), "the car is woken");
        _link.Fail("Read", TeslaLinkFailure.Unreachable);
        wake.SetResult();
        var result = await command;

        Assert.False(result.Succeeded);
        Assert.Equal("Read failed: Unreachable.", result.Error);
        Assert.False(charger.WrongCarLatched);
        Assert.Equal(["Read", "Wake", "Read"], _link.Calls);
    }

    [Fact]
    public async Task No_car_on_the_Wall_Connector_fails_a_start_without_reaching_the_Tesla()
    {
        _unit.VehicleConnected = false;
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var result = await hub.SetChargingAllowedAsync(true);

        Assert.False(result.Succeeded);
        Assert.Equal("No car is plugged into the Wall Connector.", result.Error);
        Assert.False(charger.WrongCarLatched);
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public async Task Unplugging_clears_the_wrong_car_latch()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(true);
        Assert.True(charger.WrongCarLatched);

        _unit.VehicleConnected = false;
        await hub.ReadAsync();
        _unit.VehicleConnected = true;
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Stopped);
        _link.Calls.Clear();
        var result = await hub.SetChargingAllowedAsync(true);

        Assert.False(charger.WrongCarLatched);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "StartCharging"], _link.Calls);
    }

    [Fact]
    public async Task A_failed_vitals_read_does_not_clear_the_wrong_car_latch()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(true);
        Assert.True(charger.WrongCarLatched);

        _unit.Fail = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsAnyAsync<Exception>(() => hub.ReadAsync());
        _unit.Fail = null;
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Stopped);
        _link.Calls.Clear();
        var result = await hub.SetChargingAllowedAsync(true);

        Assert.True(charger.WrongCarLatched);
        Assert.False(result.Succeeded);
        Assert.Equal(WrongCar, result.Error);
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public async Task A_car_that_starts_by_itself_reads_Charging_and_the_pause_is_forgotten()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetCurrentAsync(0);
        Assert.True(charger.Paused);

        _unit.Charging(11);
        var reading = await hub.ReadAsync();

        Assert.Equal(ChargerState.Charging, reading.Status);
        Assert.Equal(11, reading.CurrentAmps);
        Assert.False(charger.Paused);
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public async Task A_car_that_starts_by_itself_under_a_stop_reads_Charging_and_the_stop_is_forgotten()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetCurrentAsync(8);
        await hub.SetChargingAllowedAsync(false);
        _link.Calls.Clear();

        _unit.Charging(6.6);
        var reading = await hub.ReadAsync();

        // The measured current, not the 8 A set before the stop.
        Assert.Equal(ChargerState.Charging, reading.Status);
        Assert.Equal(7, reading.CurrentAmps);
        Assert.False(charger.Stopped);
        Assert.True(reading.ChargingAllowed);
        Assert.Empty(_link.Calls);
    }

    private async Task<(TeslaWallConnectorCharger Charger, ChargerTestHub Hub, FakeTimeProvider Time)> PausedWhileFlowingAsync()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var charger = Charger(time);
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(true);
        TeslaCharges(10);
        Assert.True((await hub.SetCurrentAsync(0)).Succeeded);
        _link.Calls.Clear();
        return (charger, hub, time);
    }

    [Fact]
    public async Task Flow_10_s_after_the_plugins_own_stop_keeps_the_pause()
    {
        var (charger, hub, time) = await PausedWhileFlowingAsync();

        time.Advance(TimeSpan.FromSeconds(10));
        var reading = await hub.ReadAsync();

        Assert.True(charger.Paused);
        Assert.Equal(ChargerState.Charging, reading.Status);
        Assert.Equal(3 * 230 * 10, reading.PowerWatts, precision: 6);
        Assert.Equal(0, reading.CurrentAmps);
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public async Task Flow_40_s_after_the_plugins_own_stop_clears_the_pause()
    {
        var (charger, hub, time) = await PausedWhileFlowingAsync();

        time.Advance(TimeSpan.FromSeconds(40));
        var reading = await hub.ReadAsync();

        Assert.False(charger.Paused);
        Assert.Equal(ChargerState.Charging, reading.Status);
        Assert.Equal(10, reading.CurrentAmps);
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public async Task Flow_10_s_after_the_plugins_own_stop_keeps_the_stop()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var charger = Charger(time);
        var hub = await ConnectAsync(charger);
        TeslaCharges(10);
        Assert.True((await hub.SetChargingAllowedAsync(false)).Succeeded);
        Assert.Equal(["Read", "StopCharging"], _link.Calls);

        time.Advance(TimeSpan.FromSeconds(10));
        var held = await hub.ReadAsync();
        time.Advance(TimeSpan.FromSeconds(30));
        var after = await hub.ReadAsync();

        Assert.False(held.ChargingAllowed);
        // Forgotten after the grace: allowed again, never null, so Gleanvolt keeps steering.
        Assert.True(after.ChargingAllowed);
        Assert.False(charger.Stopped);
    }

    [Fact]
    public async Task A_new_plug_in_forgets_a_stop()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(false);
        Assert.Equal(ChargerState.SuspendedEvse, (await hub.ReadAsync()).Status);

        _unit.VehicleConnected = false;
        Assert.Equal(ChargerState.Available, (await hub.ReadAsync()).Status);
        _unit.VehicleConnected = true;
        var reading = await hub.ReadAsync();

        Assert.False(charger.Stopped);
        Assert.Equal(ChargerState.Preparing, reading.Status);
        Assert.True(reading.ChargingAllowed);
        Assert.Equal(0, reading.CurrentAmps);
    }

    [Fact]
    public async Task After_an_unplug_the_setpoint_and_allowed_are_still_reported()
    {
        var hub = await ConnectAsync(Charger());
        await hub.SetCurrentAsync(8);
        await hub.SetChargingAllowedAsync(false);

        _unit.VehicleConnected = false;
        var reading = await hub.ReadAsync();

        Assert.Equal(ChargerState.Available, reading.Status);
        Assert.Equal(0, reading.CurrentAmps);
        Assert.True(reading.ChargingAllowed);
    }

    [Fact]
    public async Task A_car_that_stopped_by_itself_while_allowed_reads_SuspendedEv()
    {
        var hub = await ConnectAsync(Charger());
        await hub.SetChargingAllowedAsync(true);
        _unit.SessionEnergyWh = 12000;

        var reading = await hub.ReadAsync();

        Assert.Equal(ChargerState.SuspendedEv, reading.Status);
        Assert.True(reading.ChargingAllowed);
    }

    [Fact]
    public async Task A_command_without_fresh_vitals_fails_and_sends_nothing()
    {
        _unit.Charging(10);
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        _unit.Fail = HttpStatusCode.ServiceUnavailable;

        var start = await hub.SetChargingAllowedAsync(true);
        var setpoint = await hub.SetCurrentAsync(8);
        var pause = await hub.SetCurrentAsync(0);
        var stop = await hub.SetChargingAllowedAsync(false);

        Assert.False(start.Succeeded);
        Assert.False(setpoint.Succeeded);
        Assert.False(pause.Succeeded);
        Assert.False(stop.Succeeded);
        Assert.Contains("503", stop.Error);
        Assert.Empty(_link.Calls);
        Assert.False(charger.Paused);
        Assert.False(charger.Stopped);
        var status = await hub.WaitForStatusAsync(s => !s.Healthy);
        Assert.Equal(ProviderStatusCodes.Unreachable, status.Code);
    }

    [Fact]
    public async Task After_a_restart_an_idle_connected_car_is_preparing_not_finished()
    {
        _unit.SessionEnergyWh = 8000;
        var before = Charger();
        await before.SetChargingAllowedAsync(true, CancellationToken.None);
        await before.SetCurrentAsync(0, CancellationToken.None);
        Assert.True(before.Paused);

        // The plugin restarts: what it remembered is gone.
        var after = Charger();
        var hub = await ConnectAsync(after);
        var reading = await hub.ReadAsync();

        // Never null while the Wall Connector reads (Gleanvolt makes no decision on null); never SuspendedEv either.
        Assert.Equal(ChargerState.Preparing, reading.Status);
        Assert.True(reading.ChargingAllowed);
        Assert.Equal(0, reading.CurrentAmps);
        Assert.False(after.Paused);
    }

    [Fact]
    public async Task After_a_restart_a_setpoint_starts_a_car_that_holds_its_own_stop()
    {
        // Gleanvolt paused on its way down (charge_stop); the Tesla holds that stop by itself. The plugin restarts and
        // remembers no pause, so the setpoint alone would set amps on a car that never starts again.
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Stopped, 16);
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var result = await hub.SetCurrentAsync(10);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "SetChargingAmps(10)", "StartCharging"], _link.Calls);
    }

    [Theory]
    [InlineData(TeslaChargingState.Charging)]
    [InlineData(TeslaChargingState.Starting)]
    [InlineData(TeslaChargingState.Complete)]
    public async Task A_setpoint_on_a_car_that_is_not_stopped_only_sets_the_amps(TeslaChargingState state)
    {
        _link.State = new TeslaChargeState(false, 50, 80, state, 16);
        var hub = await ConnectAsync(Charger());

        var result = await hub.SetCurrentAsync(10);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "SetChargingAmps(10)"], _link.Calls);
    }

    [Fact]
    public async Task Three_amps_pauses()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(true);
        TeslaCharges(10);
        _link.Calls.Clear();

        var result = await hub.SetCurrentAsync(3);
        StopsFlowing();
        var reading = await hub.ReadAsync();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "StopCharging"], _link.Calls);
        Assert.True(charger.Paused);
        Assert.Equal(ChargerState.SuspendedEvse, reading.Status);
        Assert.Equal(0, reading.CurrentAmps);
    }

    [Fact]
    public async Task A_setpoint_above_the_maximum_is_clamped()
    {
        // Already charging, so the setpoint is only the amps (a Stopped car would also be started).
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Charging, 16);
        var hub = await ConnectAsync(Charger());

        var result = await hub.SetCurrentAsync(40);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "SetChargingAmps(16)"], _link.Calls);
        Assert.Equal(16, (await hub.ReadAsync()).CurrentAmps);
    }

    [Fact]
    public async Task The_maximum_and_phases_come_from_the_page()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Charging, 16);
        _harness.Settings.Get("maxCurrentAmps").Save("10");
        _harness.Settings.Get("phases").Save("1");
        // Gleanvolt's charge control set up to match: it refuses a charger whose range does not fit.
        var hub = await _harness.ConnectAsync(Charger(), new ChargerLimits(5, 10, 1, 230));

        var result = await hub.SetCurrentAsync(16);

        Assert.Equal(new ChargerCapabilities(5, 10, 1), hub.Capabilities);
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "SetChargingAmps(10)"], _link.Calls);
        Assert.Equal(10, (await hub.ReadAsync()).MaxCurrentAmps);
    }

    [Theory]
    [InlineData("4", "2", 16, 3)]
    [InlineData("81", "3", 16, 3)]
    [InlineData("many", "x", 16, 3)]
    [InlineData("32", "1", 32, 1)]
    public void An_unusable_page_value_falls_back_to_the_default(string max, string phases, int expectedMax, int expectedPhases)
    {
        _harness.Settings.Get("maxCurrentAmps").Save(max);
        _harness.Settings.Get("phases").Save(phases);

        var options = new TeslaWallConnectorOptions(_harness.Settings);

        Assert.Equal(expectedMax, options.MaxCurrentAmps);
        Assert.Equal(expectedPhases, options.Phases);
        Assert.Equal(TimeSpan.FromSeconds(9), options.CommandBudget);
        Assert.Equal(TimeSpan.FromSeconds(1.5), options.RequestTimeout);
    }

    [Fact]
    public async Task A_car_that_never_answers_fails_in_time()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var charger = Charger(time);
        var hub = await ConnectAsync(charger);
        _link.Block("Read");

        var command = hub.SetChargingAllowedAsync(true);
        await PluginHarness.Eventually(() => _link.Calls.Contains("Read"), "the car is read");
        time.Advance(TimeSpan.FromSeconds(8.9));
        await Task.Delay(100);
        Assert.False(command.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(0.2));
        var result = await command;

        Assert.False(result.Succeeded);
        Assert.Equal("The car did not answer in time.", result.Error);
        Assert.Equal(["Read"], _link.Calls);
        Assert.Contains("did not answer in time", charger.LastCommand);
    }

    [Fact]
    public async Task A_link_that_times_out_says_the_car_did_not_answer_in_time()
    {
        _link.Fail("StartCharging", TeslaLinkFailure.TimedOut);
        var hub = await ConnectAsync(Charger());

        var result = await hub.SetChargingAllowedAsync(true);

        Assert.False(result.Succeeded);
        Assert.Equal("The car did not answer in time.", result.Error);
    }

    [Fact]
    public async Task A_refused_command_fails_with_the_links_reason()
    {
        _link.Fail("SetChargingAmps", TeslaLinkFailure.Rejected);
        var charger = Charger();
        var hub = await ConnectAsync(charger);

        var result = await hub.SetCurrentAsync(10);

        Assert.False(result.Succeeded);
        Assert.Equal("SetChargingAmps failed: Rejected.", result.Error);
        Assert.Contains("Rejected", charger.LastCommand);
    }

    [Fact]
    public async Task A_vitals_page_from_another_device_asks_the_owner()
    {
        _unit.Body = "{\"something\":\"else\"}";
        var hub = await ConnectAsync(Charger());

        await Assert.ThrowsAnyAsync<Exception>(() => hub.ReadAsync());

        var status = await hub.WaitForStatusAsync(s => !s.Healthy);
        Assert.True(status.NeedsOwner);
        Assert.Equal(ProviderStatusCodes.ServiceChanged, status.Code);
        Assert.StartsWith("Zařízení na adrese neodpovídá jako Tesla Wall Connector", status.Messages!["cs"]);
    }

    [Fact]
    public async Task Reset_forgets_everything_the_charger_remembered()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(false);
        await hub.SetCurrentAsync(8);
        await hub.SetCurrentAsync(0);
        Assert.True(charger.WrongCarLatched);
        Assert.True(charger.Paused);

        charger.Reset();

        Assert.False(charger.WrongCarLatched);
        Assert.False(charger.Paused);
        Assert.False(charger.Stopped);
        Assert.Null(charger.LastCommand);
        Assert.Null(charger.LastReading);
    }

    // ---- Just after a plug-in the car may not have reported its cable yet: no wrong-car latch then ----

    private const string NotYet = "The car has not reported its cable yet; trying again.";

    // The Wall Connector sees no vehicle, then one: the plug-in the plugin times its settle window from.
    private async Task<(TeslaWallConnectorCharger Charger, ChargerTestHub Hub, FakeTimeProvider Time)> PluggedInAsync()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var charger = Charger(time);
        var hub = await ConnectAsync(charger);
        _unit.VehicleConnected = false;
        await hub.ReadAsync();
        _unit.VehicleConnected = true;
        await hub.ReadAsync();
        return (charger, hub, time);
    }

    [Fact]
    public async Task A_stale_Disconnected_10_s_after_plug_in_fails_the_start_without_latching()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var (charger, hub, time) = await PluggedInAsync();

        time.Advance(TimeSpan.FromSeconds(10));
        var result = await hub.SetChargingAllowedAsync(true);

        Assert.False(result.Succeeded);
        Assert.Equal(NotYet, result.Error);
        Assert.False(charger.WrongCarLatched);
        Assert.Equal(["Read"], _link.Calls);
    }

    [Fact]
    public async Task A_Disconnected_70_s_after_plug_in_latches_wrong_car()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var (charger, hub, time) = await PluggedInAsync();

        time.Advance(TimeSpan.FromSeconds(70));
        var result = await hub.SetCurrentAsync(10);

        Assert.False(result.Succeeded);
        Assert.Equal(WrongCar, result.Error);
        Assert.True(charger.WrongCarLatched);
        Assert.Equal(["Read"], _link.Calls);
    }

    [Theory]
    [InlineData(TeslaChargingState.Disconnected, false)]
    [InlineData(TeslaChargingState.Stopped, false)]
    [InlineData(TeslaChargingState.Complete, false)]
    [InlineData(TeslaChargingState.Unknown, true)]
    public async Task A_pause_with_flow_10_s_after_plug_in_and_a_car_not_charging_fails_and_sends_nothing(TeslaChargingState state, bool asleep)
    {
        _link.State = new TeslaChargeState(false, 50, 80, state);
        _link.Asleep = asleep;
        var (charger, hub, time) = await PluggedInAsync();
        _unit.Charging(10);

        time.Advance(TimeSpan.FromSeconds(10));
        var result = await hub.SetCurrentAsync(0);

        Assert.False(result.Succeeded);
        Assert.Equal(NotYet, result.Error);
        Assert.False(charger.WrongCarLatched);
        Assert.True(charger.Paused);
        Assert.Equal(["Read"], _link.Calls);
    }

    [Fact]
    public async Task A_stop_with_flow_70_s_after_plug_in_and_an_asleep_car_latches_wrong_car()
    {
        _link.Asleep = true;
        var (charger, hub, time) = await PluggedInAsync();
        _unit.Charging(10);

        time.Advance(TimeSpan.FromSeconds(70));
        var result = await hub.SetChargingAllowedAsync(false);

        Assert.True(result.Succeeded, result.Error);
        Assert.True(charger.WrongCarLatched);
        Assert.Equal(["Read"], _link.Calls);
    }

    [Fact]
    public async Task A_stop_with_flow_10_s_after_plug_in_still_stops_a_Tesla_that_is_charging()
    {
        var (charger, hub, time) = await PluggedInAsync();
        TeslaCharges(10);

        time.Advance(TimeSpan.FromSeconds(10));
        var result = await hub.SetChargingAllowedAsync(false);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "StopCharging"], _link.Calls);
        Assert.True(charger.Stopped);
    }

    [Fact]
    public async Task The_settle_window_is_an_option_of_60_s()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), new TeslaWallConnectorOptions(_harness.Settings).PlugInSettle);
    }

    // ---- A stop or pause reaches the Tesla only when the Tesla itself is the car charging ----

    private async Task<(TeslaWallConnectorCharger Charger, ChargerTestHub Hub)> FlowingAsync()
    {
        var charger = Charger();
        var hub = await ConnectAsync(charger);
        _unit.Charging(10);
        return (charger, hub);
    }

    [Fact]
    public async Task A_pause_under_the_wrong_car_latch_sends_nothing()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var (charger, hub) = await FlowingAsync();
        await hub.SetCurrentAsync(8);
        Assert.True(charger.WrongCarLatched);
        _link.Calls.Clear();

        var pause = await hub.SetCurrentAsync(0);
        var paused = charger.Paused;
        var stop = await hub.SetChargingAllowedAsync(false);

        Assert.True(pause.Succeeded, pause.Error);
        Assert.True(stop.Succeeded, stop.Error);
        Assert.Empty(_link.Calls);
        // Each is remembered; the stop's own vitals then see the visitor still drawing, which forgets the pause.
        Assert.True(paused);
        Assert.True(charger.Stopped);
    }

    [Fact]
    public async Task A_pause_with_an_asleep_Tesla_while_current_flows_latches_wrong_car_and_sends_nothing()
    {
        _link.Asleep = true;
        var (charger, hub) = await FlowingAsync();

        var result = await hub.SetCurrentAsync(0);

        Assert.True(result.Succeeded, result.Error);
        // Never woken: a sleeping Tesla cannot be the car drawing.
        Assert.Equal(["Read"], _link.Calls);
        Assert.True(charger.WrongCarLatched);
        Assert.True(charger.Paused);
    }

    [Fact]
    public async Task A_stop_with_the_Teslas_cable_out_while_current_flows_latches_wrong_car_and_sends_nothing()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Disconnected);
        var (charger, hub) = await FlowingAsync();

        var result = await hub.SetChargingAllowedAsync(false);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read"], _link.Calls);
        Assert.True(charger.WrongCarLatched);
        Assert.True(charger.Stopped);
    }

    [Theory]
    [InlineData(TeslaChargingState.Stopped)]
    [InlineData(TeslaChargingState.Complete)]
    public async Task A_pause_with_the_Tesla_plugged_in_but_not_charging_sends_nothing(TeslaChargingState state)
    {
        _link.State = new TeslaChargeState(false, 50, 80, state);
        var (charger, hub) = await FlowingAsync();

        var result = await hub.SetCurrentAsync(0);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read"], _link.Calls);
        Assert.False(charger.WrongCarLatched);
        Assert.True(charger.Paused);
    }

    [Fact]
    public async Task A_stop_with_the_Tesla_starting_stops_it()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Starting);
        var (charger, hub) = await FlowingAsync();

        var result = await hub.SetChargingAllowedAsync(false);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["Read", "StopCharging"], _link.Calls);
        Assert.True(charger.Stopped);
    }

    [Fact]
    public async Task A_pause_when_the_Teslas_charging_state_is_unknown_fails_and_sends_nothing()
    {
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Unknown);
        var (charger, hub) = await FlowingAsync();

        var result = await hub.SetCurrentAsync(0);

        Assert.False(result.Succeeded);
        Assert.Equal("The car's charging state is unknown.", result.Error);
        Assert.Equal(["Read"], _link.Calls);
        Assert.False(charger.WrongCarLatched);
        Assert.True(charger.Paused);
    }

    [Fact]
    public async Task A_pause_when_the_link_fails_fails_with_its_reason_and_sends_nothing()
    {
        _link.Fail("Read", TeslaLinkFailure.Unreachable);
        var (charger, hub) = await FlowingAsync();

        var result = await hub.SetCurrentAsync(0);

        Assert.False(result.Succeeded);
        Assert.Equal("Read failed: Unreachable.", result.Error);
        Assert.Equal(["Read"], _link.Calls);
        Assert.False(charger.WrongCarLatched);
        Assert.True(charger.Paused);
    }

    [Fact]
    public async Task A_start_ends_the_grace_so_a_later_self_start_is_reported()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var charger = Charger(time);
        var hub = await ConnectAsync(charger);
        await hub.SetChargingAllowedAsync(true);
        TeslaCharges(10);
        Assert.True((await hub.SetCurrentAsync(0)).Succeeded);   // our stop: the grace starts
        StopsFlowing();
        _link.State = new TeslaChargeState(false, 50, 80, TeslaChargingState.Stopped);
        Assert.True((await hub.SetCurrentAsync(8)).Succeeded);   // resume: amps and a start
        Assert.True((await hub.SetCurrentAsync(0)).Succeeded);   // nothing flowing yet: nothing sent, no new grace
        Assert.Contains("StartCharging", _link.Calls);

        time.Advance(TimeSpan.FromSeconds(10));
        TeslaCharges(9);
        var reading = await hub.ReadAsync();

        // Within 30 s of the first stop, but a start came after it: this flow is the car's own.
        Assert.False(charger.Paused);
        Assert.Equal(ChargerState.Charging, reading.Status);
        Assert.Equal(9, reading.CurrentAmps);
    }
}
