using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BehindTheCurtain.Core.Tests;

public class HealerApproachAcceptanceTests
{
    private static readonly AgentId Guard = new AgentId(10);
    private static readonly AgentId Healer = new AgentId(13);
    private static readonly AgentId Threat = new AgentId(1);

    [Theory]
    [InlineData(0)]
    [InlineData(0.25)]
    [InlineData(1)]
    public void HealerApproachUsesTheUnlockScale(double scale)
    {
        var settings = new PuppetSettings(roleUnlockScale: scale);
        Assert.Equal(settings.ApproachWeight * scale, settings.GetRoleWeight(TargetRole.Healer, ActionIds.Approach));
    }

    [Fact]
    public void HealerApproachesAHumanJustOutsideItsRange()
    {
        var world = new World();
        world.Add(new AgentState(Healer, Side.Puppets, false, TargetRole.Healer, new Vec2(0, 0), new Vec2(0, 1), .3));
        var settings = new PuppetSettings(weightJitter: 0, roleWeights: new Dictionary<TargetRole, IReadOnlyDictionary<string, double>>
        {
            [TargetRole.Healer] = new Dictionary<string, double>
            { [ActionIds.KeepDistance] = 0, [ActionIds.Hold] = 0, [ActionIds.Spread] = 0 }
        });
        double range = world.GetAttackRange(Healer, settings).Value;
        AddHuman(world, Threat, new Vec2(0, range + .5));
        var brain = PuppetBrain.Create(world, settings, new DeterministicRandom(1)).Value;
        Assert.Equal(AiFailure.None, brain.Tick(0));
        Assert.Equal(ActionIds.Approach, brain.GetDecision(Healer).Value.Selection.ActionId);
    }

    [Fact]
    public void ProtectiveAttackContinuesAfterTheThreatSlipsPastTheGuard()
    {
        var (world, brain, settings) = StartProtectiveAttack();
        Move(world, Threat, new Vec2(0, 3));
        var decision = NextDecision(brain, settings, 1);
        Assert.Equal(ActionIds.Attack, decision.Selection.ActionId);
        Assert.True(Score(decision, ActionIds.Attack).InheritedRoleScore > 0);
        Assert.Equal(0, Score(decision, ActionIds.Intercept).Score);
        Assert.Equal("protective attack(막아서기 상속)", decision.Cause!.Reason);

        decision = NextDecision(brain, settings, 1 + settings.ReevaluationIntervalTicks);
        Assert.Equal(ActionIds.Attack, decision.Selection.ActionId);
        Assert.True(Score(decision, ActionIds.Attack).InheritedRoleScore > 0);
    }

    [Fact]
    public void ProtectiveAttackEndsOutOfRangeAndDoesNotResumeFromTheWrongSide()
    {
        var (world, brain, settings) = StartProtectiveAttack();
        Move(world, Threat, new Vec2(0, 1));
        var decision = NextDecision(brain, settings, 1);
        Assert.Equal(ActionIds.Intercept, decision.Selection.ActionId);
        Assert.Equal(0, Score(decision, ActionIds.Attack).InheritedRoleScore);

        Move(world, Threat, new Vec2(0, 3));
        decision = NextDecision(brain, settings, 1 + settings.ReevaluationIntervalTicks);
        Assert.Equal(ActionIds.Intercept, decision.Selection.ActionId);
        Assert.Equal(0, Score(decision, ActionIds.Attack).InheritedRoleScore);
    }

    [Fact]
    public void AnotherHumanInRangeDoesNotKeepTheProtectiveAttack()
    {
        var (world, brain, settings) = StartProtectiveAttack();
        Move(world, Threat, new Vec2(0, 1));
        AddHuman(world, new AgentId(2), new Vec2(0, 5));
        var decision = NextDecision(brain, settings, 1);
        Assert.True(Score(decision, ActionIds.Attack).Product > 0);
        Assert.Equal(0, Score(decision, ActionIds.Attack).InheritedRoleScore);
        Assert.Equal(ActionIds.Intercept, decision.Selection.ActionId);
    }

    [Fact]
    public void OrdinaryAttackDoesNotBecomeProtectiveFromTheWrongSide()
    {
        var world = ProtectWorld(new Vec2(0, 3));
        var (brain, settings) = Brain(world);
        Assert.Equal(AiFailure.None, brain.Tick(0));
        var decision = brain.GetDecision(Guard).Value;
        Assert.Equal(ActionIds.Attack, decision.Selection.ActionId);
        Assert.Equal(0, Score(decision, ActionIds.Attack).InheritedRoleScore);

        MarkThreat(world);
        decision = NextDecision(brain, settings, 1);
        Assert.Equal(0, Score(decision, ActionIds.Attack).InheritedRoleScore);
        Assert.Equal(ActionIds.Intercept, decision.Selection.ActionId);
    }

    [Fact]
    public void AnotherGuardsReservationStillStopsTheInheritance()
    {
        var (world, brain, settings) = StartProtectiveAttack();
        var reserved = world.GetBlackboard(Side.Puppets).Value.Reserve("intercept:13", new AgentId(11), 1000, 0);
        Assert.True(reserved.Success);
        Move(world, Threat, new Vec2(0, 3));
        var decision = NextDecision(brain, settings, 1);
        Assert.Equal(0, Score(decision, ActionIds.Attack).InheritedRoleScore);
        Assert.Equal(0, Score(decision, ActionIds.Intercept).Score);
    }

    // Healer (0,0), guard (0,4), threat (0,5): the guard stands between them and can already strike.
    private static (World, PuppetBrain, PuppetSettings) StartProtectiveAttack()
    {
        var world = ProtectWorld(new Vec2(0, 5));
        MarkThreat(world);
        world.ReduceTension(Guard, .6, 0);
        var (brain, settings) = Brain(world);
        Assert.Equal(AiFailure.None, brain.Tick(0));
        var decision = brain.GetDecision(Guard).Value;
        Assert.Equal(ActionIds.Attack, decision.Selection.ActionId);
        Assert.True(Score(decision, ActionIds.Attack).InheritedRoleScore > 0);
        return (world, brain, settings);
    }

    private static World ProtectWorld(Vec2 threat)
    {
        var world = new World();
        world.Add(new AgentState(Guard, Side.Puppets, false, TargetRole.Guard, new Vec2(0, 4), new Vec2(0, 1), .3));
        world.Add(new AgentState(Healer, Side.Puppets, false, TargetRole.Healer, new Vec2(0, 0), new Vec2(0, 1), .3));
        AddHuman(world, Threat, threat);
        return world;
    }

    private static (PuppetBrain, PuppetSettings) Brain(World world)
    {
        // KeepDistanceSpeed must be positive; this keeps the healer in place for the whole test.
        var settings = new PuppetSettings(moveSpeed: 0, keepDistanceSpeed: 1e-6, weightJitter: 0);
        return (PuppetBrain.Create(world, settings, new DeterministicRandom(1), new DirectorProfile(tuneBudgetPerSecond: 0)).Value, settings);
    }

    private static void MarkThreat(World world)
    {
        var board = world.GetBlackboard(Side.Puppets).Value;
        board.SetFact(TargetFactIds.HealerThreat, Threat);
        board.SetFact("tactic", TacticId.GuardHealer);
    }

    private static void AddHuman(World world, AgentId id, Vec2 position) =>
        Assert.True(world.Add(new AgentState(id, Side.Players, true, TargetRole.Attacker, position, new Vec2(0, 1), .3)).Success);

    private static void Move(World world, AgentId id, Vec2 position) =>
        Assert.True(world.UpdatePosition(id, position, new Vec2(0, 1)).Success);

    // Ticks through one full interval, so the guard has been reevaluated exactly once.
    private static PuppetDecision NextDecision(PuppetBrain brain, PuppetSettings settings, long from)
    {
        for (long tick = from; tick < from + settings.ReevaluationIntervalTicks; tick++)
            Assert.Equal(AiFailure.None, brain.Tick(tick));
        return brain.GetDecision(Guard).Value;
    }

    private static ActionScore Score(PuppetDecision decision, string id) =>
        decision.Selection.Scores.Single(score => score.ActionId == id);
}
