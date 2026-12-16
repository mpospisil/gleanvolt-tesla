using Microsoft.Extensions.Configuration;
using Gleanvolt.Providers.Contracts;
using Gleanvolt.Providers.Contracts.Vehicle;
using Gleanvolt.Cars;
using Gleanvolt.Tesla.Link;
using Gleanvolt.Tesla.Link.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Gleanvolt.Plugin.Tesla.Tests;

/// <summary>The Tesla car plugin on a fake car link: what a reading says, what a sleeping car keeps, and that nothing wakes it.</summary>
public sealed class TeslaCarTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeTeslaLink _link = new();

    private TeslaCar Car() => new(new CarPollOptions(), _time, () => _link, NullLogger<TeslaCar>.Instance);

    [Fact]
    public async Task An_awake_charging_Tesla_reads_its_battery_and_plug()
    {
        _link.State = new TeslaChargeState(false, 63, 80, TeslaChargingState.Charging, 16, 312.5);
        var car = Car();

        var reading = await car.ReadAsync(null, CancellationToken.None);

        Assert.NotNull(reading);
        Assert.Equal(_time.GetUtcNow(), reading.CapturedAt);
        Assert.Equal(63, reading.SocPercent);
        Assert.Equal(312_500, reading.RangeMetres);
        Assert.Equal(CarChargeState.Charging, reading.ChargeState);
        Assert.Equal(CarPlugState.Connected, reading.PlugState);
        Assert.True(car.Status?.Healthy);
    }

    [Theory]
    [InlineData(TeslaChargingState.Complete, CarChargeState.Complete, CarPlugState.Connected)]
    [InlineData(TeslaChargingState.Stopped, CarChargeState.Idle, CarPlugState.Connected)]
    [InlineData(TeslaChargingState.Starting, CarChargeState.Idle, CarPlugState.Connected)]
    [InlineData(TeslaChargingState.Disconnected, CarChargeState.Idle, CarPlugState.Disconnected)]
    [InlineData(TeslaChargingState.Unknown, CarChargeState.Unknown, CarPlugState.Unknown)]
    public async Task Each_charging_state_maps_to_the_contract(TeslaChargingState tesla, CarChargeState charge, CarPlugState plug)
    {
        _link.State = new TeslaChargeState(false, 50, 80, tesla);

        var reading = await Car().ReadAsync(null, CancellationToken.None);

        Assert.Equal(charge, reading!.ChargeState);
        Assert.Equal(plug, reading.PlugState);
    }

    [Fact]
    public async Task An_asleep_Tesla_keeps_the_last_reading()
    {
        var car = Car();
        var first = await car.ReadAsync(null, CancellationToken.None);
        _link.Asleep = true;
        _time.Advance(TimeSpan.FromMinutes(2));

        var second = await car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(2, _link.Calls.Count(call => call == "Read"));
        Assert.Same(first, second);
        Assert.Same(first, car.LastReading);
        Assert.True(car.Status?.Healthy);
    }

    [Fact]
    public async Task Reading_never_wakes_the_car()
    {
        var car = Car();
        await car.ReadAsync(null, CancellationToken.None);
        _link.Asleep = true;
        _time.Advance(TimeSpan.FromMinutes(2));
        await car.ReadAsync(null, CancellationToken.None);
        _link.Fail("Read", TeslaLinkFailure.Unreachable);
        _time.Advance(TimeSpan.FromMinutes(2));
        await car.ReadAsync(null, CancellationToken.None);

        Assert.DoesNotContain("Wake", _link.Calls);
    }

    [Theory]
    [InlineData(TeslaLinkFailure.NotSetUp, ProviderStatusCodes.NotSetUp)]
    [InlineData(TeslaLinkFailure.Refused, ProviderStatusCodes.Refused)]
    public async Task No_backend_set_up_asks_the_owner(TeslaLinkFailure failure, string code)
    {
        _link.Fail("Read", failure);
        var car = Car();

        var reading = await car.ReadAsync(null, CancellationToken.None);

        Assert.Null(reading);
        Assert.False(car.Status?.Healthy);
        Assert.True(car.Status?.NeedsOwner);
        Assert.Equal(code, car.Status?.Code);
    }

    [Fact]
    public async Task An_unreachable_link_keeps_the_last_reading_without_the_owner()
    {
        var car = Car();
        var first = await car.ReadAsync(null, CancellationToken.None);
        _link.Fail("Read", TeslaLinkFailure.Unreachable);
        _time.Advance(TimeSpan.FromMinutes(2));

        var second = await car.ReadAsync(null, CancellationToken.None);

        Assert.Same(first, second);
        Assert.False(car.Status?.Healthy);
        Assert.False(car.Status?.NeedsOwner);
        Assert.Equal(ProviderStatusCodes.Unreachable, car.Status?.Code);
    }

    [Fact]
    public async Task The_charge_limit_shows_on_the_page_only()
    {
        _link.State = new TeslaChargeState(false, 63, 85, TeslaChargingState.Stopped);
        var car = Car();
        Assert.Null(car.ChargeLimitPercent);

        var reading = await car.ReadAsync(null, CancellationToken.None);

        Assert.Equal(85, car.ChargeLimitPercent);
        Assert.Equal(63, reading!.SocPercent);

        // Asleep, the limit it had is still the last it said.
        _link.Asleep = true;
        _time.Advance(TimeSpan.FromMinutes(2));
        await car.ReadAsync(null, CancellationToken.None);
        Assert.Equal(85, car.ChargeLimitPercent);
    }

    [Fact]
    public async Task An_asleep_read_after_an_unreachable_one_is_healthy()
    {
        var car = Car();
        _link.Fail("Read", TeslaLinkFailure.Unreachable);
        await car.ReadAsync(null, CancellationToken.None);
        Assert.False(car.Status?.Healthy);
        _link.Heal("Read");
        _link.Asleep = true;
        _time.Advance(TimeSpan.FromMinutes(2));

        await car.ReadAsync(null, CancellationToken.None);

        Assert.True(car.Status?.Healthy);
    }

    [Fact]
    public async Task An_asleep_read_after_not_set_up_is_healthy_and_needs_no_owner()
    {
        var car = Car();
        _link.Fail("Read", TeslaLinkFailure.NotSetUp);
        await car.ReadAsync(null, CancellationToken.None);
        Assert.True(car.Status?.NeedsOwner);
        _link.Heal("Read");
        _link.Asleep = true;
        _time.Advance(TimeSpan.FromMinutes(2));

        await car.ReadAsync(null, CancellationToken.None);

        Assert.True(car.Status?.Healthy);
        Assert.False(car.Status?.NeedsOwner);
    }

    [Fact]
    public async Task A_first_read_that_is_asleep_is_healthy()
    {
        _link.Asleep = true;
        var car = Car();

        var reading = await car.ReadAsync(null, CancellationToken.None);

        Assert.Null(reading);
        Assert.True(car.Status?.Healthy);
    }

    [Fact]
    public async Task An_awake_read_with_no_values_keeps_the_last_reading_is_healthy_and_updates_the_limit()
    {
        var car = Car();
        var first = await car.ReadAsync(null, CancellationToken.None);
        _link.Fail("Read", TeslaLinkFailure.Unreachable);
        _time.Advance(TimeSpan.FromMinutes(2));
        await car.ReadAsync(null, CancellationToken.None);
        _link.Heal("Read");
        _link.State = new TeslaChargeState(false, null, 90, TeslaChargingState.Unknown);
        _time.Advance(TimeSpan.FromMinutes(2));

        var second = await car.ReadAsync(null, CancellationToken.None);

        Assert.Same(first, second);
        Assert.True(car.Status?.Healthy);
        Assert.Equal(90, car.ChargeLimitPercent); // the car did say it
    }

    [Fact]
    public void The_poll_defaults_are_one_and_ten_minutes_and_the_section_overrides_them()
    {
        var none = TeslaCar.PollOptions(new ConfigurationBuilder().Build(), "Tesla");
        Assert.Equal(TimeSpan.FromMinutes(1), none.PollInterval);
        Assert.Equal(TimeSpan.FromMinutes(10), none.IdlePollInterval);

        var set = TeslaCar.PollOptions(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Tesla:PollInterval"] = "00:02:30" }).Build(), "Tesla");
        Assert.Equal(TimeSpan.FromSeconds(150), set.PollInterval);
        Assert.Equal(TimeSpan.FromMinutes(10), set.IdlePollInterval);
    }
}
