using Dapr.Actors;
using Dapr.Actors.Runtime;
using Light.Interfaces;
using Light.Service;
using NSubstitute;
using Xunit;

namespace Actor.ServiceLight.Tests;

public class LightActorTests
{
    private const string Brightness = "brightness";
    private const string AutoDimReminder = "autodim";

    private static (TestableLightActor Actor, IActorStateManager State, ActorTimerManager Timers) Create()
    {
        var timers = Substitute.For<ActorTimerManager>();
        var host = ActorHost.CreateForTest<LightActor>(new ActorTestOptions { TimerManager = timers });
        var state = Substitute.For<IActorStateManager>();
        var actor = new TestableLightActor(host, state);
        return (actor, state, timers);
    }

    [Fact]
    public async Task IncreaseBrightnessAsync_AddsDeltaToStoredValueAndSavesIt()
    {
        var (actor, state, _) = Create();
        state.TryGetStateAsync<int>(Brightness, Arg.Any<CancellationToken>())
            .Returns(new ConditionalValue<int>(true, 4));

        var result = await actor.IncreaseBrightnessAsync(10);

        Assert.Equal(14, result);
        await state.Received(1).SetStateAsync(Brightness, 14, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task IncreaseBrightnessAsync_StartsFromZeroWhenNothingIsStored()
    {
        var (actor, state, _) = Create();
        state.TryGetStateAsync<int>(Brightness, Arg.Any<CancellationToken>())
            .Returns(new ConditionalValue<int>(false, default));

        var result = await actor.IncreaseBrightnessAsync(1);

        Assert.Equal(1, result);
        await state.Received(1).SetStateAsync(Brightness, 1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DecreaseBrightnessAsync_SubtractsDeltaFromStoredValueAndSavesIt()
    {
        var (actor, state, _) = Create();
        state.TryGetStateAsync<int>(Brightness, Arg.Any<CancellationToken>())
            .Returns(new ConditionalValue<int>(true, 11));

        var result = await actor.DecreaseBrightnessAsync(1);

        Assert.Equal(10, result);
        await state.Received(1).SetStateAsync(Brightness, 10, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DecreaseBrightnessAsync_CanGoBelowZero()
    {
        // Pins current behavior: there is no lower bound when decreasing by hand.
        var (actor, state, _) = Create();
        state.TryGetStateAsync<int>(Brightness, Arg.Any<CancellationToken>())
            .Returns(new ConditionalValue<int>(false, default));

        var result = await actor.DecreaseBrightnessAsync(2);

        Assert.Equal(-2, result);
        await state.Received(1).SetStateAsync(Brightness, -2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetBrightnessAsync_ReadsStateWithDefaultZero()
    {
        var (actor, state, _) = Create();
        state.GetOrAddStateAsync(Brightness, 0, Arg.Any<CancellationToken>()).Returns(7);

        var result = await actor.GetBrightnessAsync();

        Assert.Equal(7, result);
        await state.Received(1).GetOrAddStateAsync(Brightness, 0, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResetAsync_SavesZero()
    {
        var (actor, state, _) = Create();

        await actor.ResetAsync();

        await state.Received(1).SetStateAsync(Brightness, 0, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReceiveReminderAsync_AutoDim_DecreasesBrightnessByOneWhenAboveZero()
    {
        var (actor, state, _) = Create();
        state.GetOrAddStateAsync(Brightness, 0, Arg.Any<CancellationToken>()).Returns(5);

        await actor.ReceiveReminderAsync(AutoDimReminder, [], TimeSpan.Zero, TimeSpan.Zero);

        await state.Received(1).SetStateAsync(Brightness, 4, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReceiveReminderAsync_AutoDim_DoesNothingAtZero()
    {
        var (actor, state, _) = Create();
        state.GetOrAddStateAsync(Brightness, 0, Arg.Any<CancellationToken>()).Returns(0);

        await actor.ReceiveReminderAsync(AutoDimReminder, [], TimeSpan.Zero, TimeSpan.Zero);

        await state.DidNotReceive().SetStateAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReceiveReminderAsync_OtherReminder_IsIgnored()
    {
        var (actor, state, _) = Create();

        await actor.ReceiveReminderAsync("something-else", [], TimeSpan.Zero, TimeSpan.Zero);

        Assert.Empty(state.ReceivedCalls());
    }

    [Fact]
    public async Task OnActivate_RegistersAutoDimReminderEveryTwentySecondsStartingAfterOneSecond()
    {
        var timers = Substitute.For<ActorTimerManager>();
        var host = ActorHost.CreateForTest<LightActor>(new ActorTestOptions { TimerManager = timers });
        var actor = new TestableLightActor(host, Substitute.For<IActorStateManager>());

        await actor.ActivateAsync();

        await timers.Received(1).RegisterReminderAsync(Arg.Is<ActorReminder>(r =>
            r.Name == AutoDimReminder
            && r.DueTime == TimeSpan.FromSeconds(1)
            && r.Period == TimeSpan.FromSeconds(20)
            && r.State == null));
    }

    [Fact]
    public void LightData_DefaultsMatchStateKeyAndReminderName()
    {
        var data = new LightData();
        Assert.Equal(Brightness, data.Brightness);
        Assert.Equal(AutoDimReminder, data.AutoDimReminder);
    }

    // Actor.StateManager has no public setter; a subclass can replace it with the substitute.
    private sealed class TestableLightActor : LightActor
    {
        public TestableLightActor(ActorHost host, IActorStateManager state) : base(host)
        {
            StateManager = state;
        }

        public Task ActivateAsync() => OnActivateAsync();
    }
}
