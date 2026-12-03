using GoodCopBadCop.Ambient;
using NUnit.Framework;
using UnityEngine;

public class FarmDogBrainTests
{
    static FarmDogSenses Far => new FarmDogSenses { PlayerDistance = float.MaxValue };
    static FarmDogSenses Near(float yaw = 0f) => new FarmDogSenses { PlayerDistance = 3f, PlayerYaw = yaw };

    static FarmDogBrainSettings Settings(float wander, float sit) => new FarmDogBrainSettings
    {
        idleTime = new Vector2(1f, 1f),
        wanderChance = wander,
        sitChance = sit,
        sitTime = new Vector2(5f, 5f),
        lickDelay = new Vector2(1f, 1f),
    };

    static void Run(FarmDogBrain b, float seconds, FarmDogSenses senses)
    {
        for (float t = 0f; t < seconds; t += 0.1f) b.Tick(0.1f, senses);
    }

    [Test]
    public void IdleTimeout_WithWanderChanceOne_RequestsWalk()
    {
        var brain = new FarmDogBrain(Settings(1f, 0f), 1);
        bool requested = false;
        brain.WalkRequested += () => requested = true;
        Run(brain, 1.2f, Far);
        Assert.AreEqual(FarmDogState.Walking, brain.State);
        Assert.IsTrue(requested);
    }

    [Test]
    public void CancelWalk_WhenNoTarget_ReturnsToIdle()
    {
        var brain = new FarmDogBrain(Settings(1f, 0f), 1);
        brain.WalkRequested += brain.CancelWalk;
        Run(brain, 1.2f, Far);
        Assert.AreEqual(FarmDogState.Idle, brain.State);
    }

    [Test]
    public void Walking_PlayerApproaches_StopsToIdle()
    {
        var brain = new FarmDogBrain(Settings(1f, 0f), 1);
        Run(brain, 1.2f, Far);
        Assert.AreEqual(FarmDogState.Walking, brain.State);
        brain.Tick(0.1f, Near());
        Assert.AreEqual(FarmDogState.Idle, brain.State);
        Assert.IsTrue(brain.PlayerNear);
    }

    [Test]
    public void Idle_PlayerNearBehind_TurnsThenIdles()
    {
        var brain = new FarmDogBrain(Settings(0f, 0f), 1);
        brain.Tick(0.1f, Near(150f));
        Assert.AreEqual(FarmDogState.Turning, brain.State);
        brain.Tick(0.1f, Near(5f));
        Assert.AreEqual(FarmDogState.Idle, brain.State);
    }

    [Test]
    public void Idle_WhileWatched_NeverLeaves()
    {
        var brain = new FarmDogBrain(Settings(1f, 0f), 1);
        Run(brain, 10f, Near());
        Assert.AreEqual(FarmDogState.Idle, brain.State);
    }

    [Test]
    public void Sitting_LickDelayElapses_LicksThenReturnsToSitting()
    {
        var brain = new FarmDogBrain(Settings(0f, 1f), 1);
        Run(brain, 1.2f, Far);
        Assert.AreEqual(FarmDogState.SittingDown, brain.State);
        Run(brain, 1.7f, Far);
        Assert.AreEqual(FarmDogState.Sitting, brain.State);
        Run(brain, 1.1f, Far);
        Assert.AreEqual(FarmDogState.Licking, brain.State);
        Run(brain, 4.1f, Far);
        Assert.AreEqual(FarmDogState.Sitting, brain.State);
    }

    [Test]
    public void Sitting_SitTimeElapses_StandsUpThenIdles()
    {
        var settings = Settings(0f, 1f);
        settings.lickDelay = new Vector2(100f, 100f);
        var brain = new FarmDogBrain(settings, 1);
        Run(brain, 1.2f, Far);
        Run(brain, 1.7f, Far);
        Assert.AreEqual(FarmDogState.Sitting, brain.State);
        Run(brain, 5.1f, Far);
        Assert.AreEqual(FarmDogState.StandingUp, brain.State);
        Run(brain, 1.4f, Far);
        Assert.AreEqual(FarmDogState.Idle, brain.State);
    }

    [Test]
    public void Sitting_WhileWatched_StaysSeatedAndDoesNotLick()
    {
        var brain = new FarmDogBrain(Settings(0f, 1f), 1);
        Run(brain, 1.2f, Far);
        Run(brain, 1.7f, Far);
        Assert.AreEqual(FarmDogState.Sitting, brain.State);
        Run(brain, 20f, Near());
        Assert.AreEqual(FarmDogState.Sitting, brain.State);
    }

    [Test]
    public void PlayerNear_UsesHysteresis()
    {
        var brain = new FarmDogBrain(Settings(0f, 0f), 1);
        brain.Tick(0.1f, new FarmDogSenses { PlayerDistance = 7f });
        Assert.IsFalse(brain.PlayerNear, "7 m is outside the 6 m notice radius");
        brain.Tick(0.1f, new FarmDogSenses { PlayerDistance = 5f });
        Assert.IsTrue(brain.PlayerNear);
        brain.Tick(0.1f, new FarmDogSenses { PlayerDistance = 7.5f });
        Assert.IsTrue(brain.PlayerNear, "stays aware until the 8 m lose radius");
        brain.Tick(0.1f, new FarmDogSenses { PlayerDistance = 8.5f });
        Assert.IsFalse(brain.PlayerNear);
    }
}
