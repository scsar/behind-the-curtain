using System;
using System.Collections.Generic;
using System.Linq;
using BehindTheCurtain.Core.Sim;
using Xunit;
using Xunit.Abstractions;

namespace BehindTheCurtain.Core.Tests;

public sealed class RoleUnlockTests(ITestOutputHelper output)
{
    [Fact]
    public void DuoMixedHealerOccupancy()
    {
        var frames = PuppetSimulation.Run("duo", "none", seed: 1, cast: true, loadout: "mixed").Frames;
        Assert.NotEmpty(frames);
        var actions = frames.Select(f => Assert.Single(f.Puppets, a => a.Role == TargetRole.Healer).CurrentAction).ToArray();
        foreach (var action in new[] { ActionIds.Attack, ActionIds.KeepDistance, ActionIds.Hold })
            output.WriteLine($"{action} {actions.Count(a => a == action)}/{frames.Count}");
    }

    [Fact]
    public void TuningExposesDefaultScale()
    {
        Assert.Equal(.25, new PuppetSettings().RoleUnlockScale);
        Assert.Equal(.25, new PuppetSettings(new BasicActionSettings()).RoleUnlockScale);
        Assert.Equal(.25, PuppetTuningBuilder.Defaults()["PuppetSettings.roleUnlockScale"]);
    }

    [Theory]
    [InlineData(TargetRole.Attacker)]
    [InlineData(TargetRole.Healer)]
    public void InterceptRequiresProtectAndUnlockedWeight(TargetRole role)
    {
        var settings = new PuppetSettings(weightJitter: 0, moveSpeed: 0);
        var locked = new PuppetSettings(weightJitter: 0, moveSpeed: 0, roleUnlockScale: 0);
        Assert.Equal(0, Score(Protect(role, false, 7, settings), ActionIds.Intercept).Score);
        Assert.True(Score(Protect(role, true, 7, settings), ActionIds.Intercept).Score > 0);
        Assert.Equal(0, Score(Protect(role, true, 7, locked), ActionIds.Intercept).Score);
    }

    [Theory]
    [InlineData(TargetRole.Attacker, ActionIds.Intercept)]
    [InlineData(TargetRole.Healer, ActionIds.Intercept)]
    [InlineData(TargetRole.Healer, ActionIds.Attack)]
    public void RoleIntentionMultipliesUnlockedWeight(TargetRole role, string action)
    {
        var settings = new PuppetSettings(weightJitter: 0, moveSpeed: 0);
        foreach (double multiplier in new[] { 0d, 1d, 2d })
        {
            var decision = action == ActionIds.Intercept
                ? Protect(role, true, 7, settings, multiplier)
                : HealerAttack(settings, 0, multiplier);
            var score = Score(decision, action);
            Assert.Equal(settings.GetRoleWeight(role, action), score.BaseWeight);
            Assert.Equal(score.BaseWeight * multiplier, score.Score, 8);
        }
    }

    private static PuppetDecision HealerAttack(PuppetSettings settings, int offset, double? intention = null)
    {
        var world = new World();
        var actor = Add(world, 13, TargetRole.Healer, new Vec2(0, 0), "weapon.melee", "tool.mender");
        double range = world.GetAttackRange(actor, settings).Value;
        double distance = offset < 0 ? Math.BitDecrement(range) : offset > 0 ? Math.BitIncrement(range) : range;
        Add(world, 1, TargetRole.Attacker, new Vec2(0, distance));
        if (intention.HasValue)
            Assert.Equal(AiFailure.None, world.GetBlackboard(Side.Puppets).Value.SetIntention(
                TargetRole.Healer + ":" + ActionIds.Attack, intention.Value));
        return Decide(world, actor, settings);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void HealerAttacksThroughExactRangeAndApproachesBeyondIt(int offset)
    {
        var weights = new Dictionary<TargetRole, IReadOnlyDictionary<string, double>>
        {
            [TargetRole.Healer] = new Dictionary<string, double>
            {
                [ActionIds.KeepDistance] = 0, [ActionIds.Hold] = 0, [ActionIds.Spread] = 0
            }
        };
        var decision = HealerAttack(new PuppetSettings(roleWeights: weights), offset);
        if (offset > 0)
        {
            Assert.Equal(0, Score(decision, ActionIds.Attack).Score);
            Assert.True(Score(decision, ActionIds.Approach).Score > 0);
            Assert.Equal(ActionIds.Approach, decision.Selection.ActionId);
            return;
        }
        Assert.Equal(ActionIds.Attack, decision.Selection.ActionId);
        Assert.Equal(new AgentId(1), decision.Target);
        Assert.Null(decision.Cause);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void KeepDistanceUsesReservationOrHealAlignment(bool aligned, bool reserved, bool canHeal)
    {
        var role = aligned ? TargetRole.Healer : TargetRole.Attacker;
        var world = new World();
        var weights = new Dictionary<TargetRole, IReadOnlyDictionary<string, double>>
        {
            [role] = new Dictionary<string, double> { [ActionIds.KeepDistance] = 2 }
        };
        var settings = new PuppetSettings(roleWeights: weights, weightJitter: 0, moveSpeed: 0);
        var position = aligned ? new Vec2(6, 0) : new Vec2(0, settings.KeepMax + 1);
        var actor = Add(world, 10, role, position,
            canHeal ? new[] { "weapon.melee", "tool.mender" } : new[] { "weapon.melee" });
        var ally = Add(world, 12, TargetRole.Attacker, new Vec2(5, 0), "weapon.melee", "armor.shield");
        Add(world, 1, TargetRole.Attacker, new Vec2(0, 0));
        var board = world.GetBlackboard(Side.Puppets).Value;
        Assert.Equal(AiFailure.None, board.SetIntention(role + ":" + ActionIds.KeepDistance, 1));
        if (reserved) Assert.True(board.Reserve($"intercept:{actor.Value}", ally, 10, 0).Success);
        var decision = Decide(world, actor, settings);
        Assert.Equal(ActionIds.KeepDistance, decision.Selection.ActionId);
        var behind = new Vec2(5 + settings.GuardRearOffset, 0);
        Assert.Equal(reserved ? new Vec2(0, settings.KeepMax) : canHeal ? position : behind, decision.Goal);
    }

    private static AgentId Add(World world, int number, TargetRole role, Vec2 position, params string[] gear)
    {
        var id = new AgentId(number);
        var human = number == 1;
        var agent = new AgentState(id, human ? Side.Players : Side.Puppets, human, role, position, new Vec2(0, 1), .3);
        Assert.True(human ? world.Add(agent).Success : world.AddWithLoadout(agent, Loadout.Create(gear).Value).Success);
        return id;
    }

    private static PuppetDecision Decide(World world, AgentId actor, PuppetSettings settings)
    {
        var brain = PuppetBrain.Create(world, settings, new DeterministicRandom(1)).Value;
        Assert.Equal(AiFailure.None, brain.Tick(0));
        var decision = brain.GetDecision(actor).Value;
        Assert.True(decision.Selection.Reevaluated);
        return decision;
    }

    private static PuppetDecision Protect(TargetRole role, bool shield, double distance, PuppetSettings settings,
        double? intention = null)
    {
        var world = new World();
        Add(world, 13, TargetRole.Healer, new Vec2(0, 0), "weapon.melee", "tool.mender");
        var actor = Add(world, 10, role, new Vec2(0, 1),
            shield ? new[] { "weapon.melee", "armor.shield" } : new[] { "weapon.melee" });
        var threat = Add(world, 1, TargetRole.Attacker, new Vec2(0, 1 + distance));
        var board = world.GetBlackboard(Side.Puppets).Value;
        board.SetFact("tactic", TacticId.GuardHealer);
        board.SetFact(TargetFactIds.HealerThreat, threat);
        if (intention.HasValue)
            Assert.Equal(AiFailure.None, board.SetIntention(role + ":" + ActionIds.Intercept, intention.Value));
        return Decide(world, actor, settings);
    }

    private static ActionScore Score(PuppetDecision decision, string action) =>
        Assert.Single(decision.Selection.Scores, s => s.ActionId == action);

    [Fact]
    public void ShieldAttackerInheritsInterceptOnAttack()
    {
        var decision = Protect(TargetRole.Attacker, true, 1, new PuppetSettings(weightJitter: 0, moveSpeed: 0));
        Assert.Equal(ActionIds.Attack, decision.Selection.ActionId);
        var inherited = Score(decision, ActionIds.Attack).InheritedRoleScore;
        output.WriteLine($"Inherited attacks {(inherited > 0 ? 1 : 0)}/1");
        Assert.True(inherited > 0);
        var locked = Protect(TargetRole.Attacker, true, 1,
            new PuppetSettings(weightJitter: 0, moveSpeed: 0, roleUnlockScale: 0));
        Assert.Equal(ActionIds.Attack, locked.Selection.ActionId);
        Assert.Equal(0, Score(locked, ActionIds.Attack).InheritedRoleScore);
    }
}
