using System.Linq;
using BehindTheCurtain.Core.Sim;
using Xunit;

namespace BehindTheCurtain.Core.Tests;

public class HealerApproachTests
{
    private static readonly AgentId Guard = new(10);
    private static readonly AgentId Threat = new(1);
    private static readonly AgentId Replacement = new(2);

    [Fact]
    public void ReconnectedGuardCannotResumeProtectionFromTheWrongSide()
    {
        var (world, brain) = StartProtection();
        Assert.True(world.UpdatePosition(Threat, new Vec2(0, 3), new Vec2(0, 1)).Success);
        Assert.True(world.ReduceTension(Guard, 1, 1).Success);
        Assert.Equal(AiFailure.None, brain.Tick(1));
        Assert.False(world.CanAct(Guard));
        for (long tick = 2; tick <= 1 + world.StateSettings.GroggyTicks; tick++)
            Assert.Equal(AiFailure.None, brain.Tick(tick));
        Assert.True(world.CanAct(Guard));
        Assert.Equal(0, InheritedAttack(brain));
    }

    [Fact]
    public void ProtectionContinuesAgainstANewThreatAlreadyInRange()
    {
        var (world, brain) = StartProtection();
        world.GetBlackboard(Side.Puppets).Value.SetFact(TargetFactIds.HealerThreat, Replacement);
        Assert.Equal(AiFailure.None, brain.Tick(1));
        Assert.True(InheritedAttack(brain) > 0);
    }

    private static (World, PuppetBrain) StartProtection()
    {
        var world = new World();
        var forward = new Vec2(0, 1);
        world.Add(new AgentState(Guard, Side.Puppets, false, TargetRole.Guard, new Vec2(0, 4), forward, .3),
            new PuppetInitialState(PuppetKind.Humanized));
        world.Add(new AgentState(new AgentId(13), Side.Puppets, false, TargetRole.Healer, new Vec2(0, 0), forward, .3));
        world.Add(new AgentState(Threat, Side.Players, true, TargetRole.Attacker, new Vec2(0, 5), forward, .3));
        world.Add(new AgentState(Replacement, Side.Players, true, TargetRole.Attacker, new Vec2(0, 3), forward, .3));
        var board = world.GetBlackboard(Side.Puppets).Value;
        board.SetFact(TargetFactIds.HealerThreat, Threat);
        board.SetFact("tactic", TacticId.GuardHealer);
        var settings = new PuppetSettings(moveSpeed: 0, weightJitter: 0, reevaluationIntervalTicks: 1);
        var brain = PuppetBrain.Create(world, settings, new DeterministicRandom(1),
            new DirectorProfile(tuneBudgetPerSecond: 0)).Value;
        Assert.Equal(AiFailure.None, brain.Tick(0));
        Assert.Equal(ActionIds.Attack, brain.GetDecision(Guard).Value.Selection.ActionId);
        Assert.True(InheritedAttack(brain) > 0);
        return (world, brain);
    }

    private static double InheritedAttack(PuppetBrain brain) =>
        brain.GetDecision(Guard).Value.Selection.Scores.Single(s => s.ActionId == ActionIds.Attack).InheritedRoleScore;

    [Fact]
    public void BoldHealerApproachesUnderTensionWithoutOscillation()
    {
        var first = PuppetSimulation.Run("healer", "bold", stress: "tension");
        Assert.Contains(first.Frames.SelectMany(f => f.Puppets),
            p => p.Role == TargetRole.Healer && p.CurrentAction == ActionIds.Approach);
        Assert.True(first.MaxSwitchesInWindow <= 3);
        Assert.Empty(PuppetSweep.ContractViolations(first, new PuppetScenarioSettings()));
        var repeat = PuppetSimulation.Run("healer", "bold", stress: "tension");
        Assert.Equal(InterceptRegressionTests.Hash(first), InterceptRegressionTests.Hash(repeat));
    }
}
