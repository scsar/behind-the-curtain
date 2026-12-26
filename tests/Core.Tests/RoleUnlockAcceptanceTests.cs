using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BehindTheCurtain.Core.Tests;

public sealed class RoleUnlockAcceptanceTests
{
    [Theory]
    [InlineData(TargetRole.Healer, ActionIds.Attack)]
    [InlineData(TargetRole.Attacker, ActionIds.Intercept)]
    [InlineData(TargetRole.Healer, ActionIds.Intercept)]
    public void UnlockedRoleActionUsesOneQuarterOfTheBaseWeight(TargetRole role, string action)
    {
        var settings = new PuppetSettings(attackWeight: 0.8, interceptWeight: 1.6);
        var baseWeight = action == ActionIds.Attack ? settings.AttackWeight : settings.InterceptWeight;

        Assert.Equal(baseWeight * 0.25, settings.GetRoleWeight(role, action), precision: 6);
    }

    [Theory]
    [InlineData(-0.1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(1.1, false)]
    [InlineData(double.NaN, false)]
    public void RoleUnlockScaleControlsWeightsAndRejectsOutOfRangeValues(double scale, bool valid)
    {
        var settings = WithRoleUnlockScale(scale);

        Assert.Equal(valid, settings.IsValid);
        if (!valid) return;

        Assert.Equal(settings.AttackWeight * scale, settings.GetRoleWeight(TargetRole.Healer, ActionIds.Attack));
        Assert.Equal(settings.InterceptWeight * scale, settings.GetRoleWeight(TargetRole.Attacker, ActionIds.Intercept));
        Assert.Equal(settings.InterceptWeight * scale, settings.GetRoleWeight(TargetRole.Healer, ActionIds.Intercept));
    }

    [Fact]
    public void ExplicitRoleWeightOverridesUnlockIncludingZero()
    {
        var overrides = new Dictionary<TargetRole, IReadOnlyDictionary<string, double>>
        {
            [TargetRole.Healer] = new Dictionary<string, double>
            {
                [ActionIds.Attack] = 0,
                [ActionIds.Intercept] = 0.125
            }
        };
        var settings = WithRoleUnlockScale(1, overrides);

        Assert.Equal(0, settings.GetRoleWeight(TargetRole.Healer, ActionIds.Attack));
        Assert.Equal(0.125, settings.GetRoleWeight(TargetRole.Healer, ActionIds.Intercept));
        Assert.Equal(settings.InterceptWeight, settings.GetRoleWeight(TargetRole.Attacker, ActionIds.Intercept));
    }

    [Theory]
    [InlineData(TargetRole.Healer)]
    [InlineData(TargetRole.Guard)]
    [InlineData(TargetRole.Attacker)]
    public void DefaultRoleWeightsOutsideTheThreeUnlockedCellsStayTheSame(TargetRole role)
    {
        var basic = new BasicActionSettings();
        var settings = new PuppetSettings(basic);
        var expected = new Dictionary<string, double>
        {
            [ActionIds.Surround] = role == TargetRole.Attacker ? basic.SurroundWeight
                : role == TargetRole.Guard ? basic.SurroundGuardWeight : 0,
            [ActionIds.Flank] = role == TargetRole.Attacker ? basic.FlankWeight : 0,
            [ActionIds.Harass] = role == TargetRole.Attacker ? basic.HarassWeight : 0,
            [ActionIds.Waver] = 0,
            [ActionIds.Pressure] = 0,
            [ActionIds.Hold] = role == TargetRole.Attacker ? 0 : settings.HoldWeight * settings.GuardHoldScale,
            [ActionIds.Spread] = role == TargetRole.Guard ? 0 : settings.SpreadWeight,
            [ActionIds.KeepDistance] = role == TargetRole.Healer ? settings.KeepDistanceWeight : 0,
            [ActionIds.Approach] = role == TargetRole.Healer ? settings.ApproachWeight * settings.RoleUnlockScale : settings.ApproachWeight
        };
        if (role != TargetRole.Healer) expected.Add(ActionIds.Attack, settings.AttackWeight);
        if (role == TargetRole.Guard) expected.Add(ActionIds.Intercept, settings.InterceptWeight);
        var actual = settings.RoleWeights[role].Where(cell =>
            !(role == TargetRole.Healer && cell.Key == ActionIds.Attack)
            && !(role != TargetRole.Guard && cell.Key == ActionIds.Intercept));

        Assert.Equal(expected.OrderBy(cell => cell.Key), actual.OrderBy(cell => cell.Key));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void InterceptProtectsHealAllyRegardlessOfRoleAndExcludesSelf(bool guardCanHeal, bool addCloserHealerWithoutHeal)
    {
        var world = new World();
        var guardPosition = new Vec2(0, 1);
        var allyPosition = new Vec2(0, 0);
        var threatPosition = new Vec2(0, 8);
        var guard = AddAgent(world, 10, TargetRole.Guard, guardPosition,
            guardCanHeal ? new[] { "weapon.melee", "armor.shield", "tool.mender" } : new[] { "weapon.melee", "armor.shield" });
        var ally = AddAgent(world, 13, TargetRole.Attacker, allyPosition, "weapon.melee", "tool.mender");
        if (addCloserHealerWithoutHeal)
            AddAgent(world, 14, TargetRole.Healer, new Vec2(0, 1.5), "weapon.melee");
        var threat = AddThreat(world, threatPosition);
        var board = world.GetBlackboard(Side.Puppets).Value;
        board.SetFact(TargetFactIds.HealerThreat, threat);
        board.SetFact("tactic", TacticId.GuardHealer);
        var settings = new PuppetSettings(moveSpeed: 0, weightJitter: 0);
        var brain = PuppetBrain.Create(world, settings, new DeterministicRandom(1)).Value;

        Assert.Equal(AiFailure.None, brain.Tick(0));
        var reservation = board.GetReservation($"intercept:{ally.Value}", 0);
        Assert.True(reservation.Success, $"Expected intercept reservation for Heal ally {ally.Value}.");
        Assert.Equal(guard, reservation.Value.Owner);
        Assert.False(board.GetReservation($"intercept:{guard.Value}", 0).Success);
        var decision = brain.GetDecision(guard).Value;
        Assert.Equal(ActionIds.Intercept, decision.Selection.ActionId);
        Assert.Equal(InterceptGeometry.ClosestPoint(guardPosition, allyPosition, threatPosition, settings), decision.Goal);
    }

    [Fact]
    public void KeepDistanceMovesBehindProtectAllyWithoutGuardRole()
    {
        var world = new World();
        var actorPosition = new Vec2(0, 6);
        var actor = AddAgent(world, 13, TargetRole.Healer, actorPosition, "weapon.melee", "tool.mender");
        AddAgent(world, 10, TargetRole.Attacker, new Vec2(5, 0), "weapon.melee", "armor.shield");
        AddThreat(world, new Vec2(0, 0));
        var settings = new PuppetSettings(moveSpeed: 0, weightJitter: 0);
        var brain = PuppetBrain.Create(world, settings, new DeterministicRandom(1)).Value;

        Assert.Equal(AiFailure.None, brain.Tick(0));
        var decision = brain.GetDecision(actor).Value;
        Assert.Equal(ActionIds.KeepDistance, decision.Selection.ActionId);
        Assert.Equal(new Vec2(5 + settings.GuardRearOffset, 0), decision.Goal);
    }

    // Aligned behind a Protect ally inside [KeepMin, KeepMax]: the stay-in-place branch follows Heal, not the role.
    [Theory]
    [InlineData(TargetRole.Attacker, true)]
    [InlineData(TargetRole.Healer, false)]
    public void KeepDistanceAlignmentHoldDependsOnHealNotRole(TargetRole role, bool canHeal)
    {
        var world = new World();
        var actorPosition = new Vec2(6, 0);
        var actor = AddAgent(world, 13, role, actorPosition,
            canHeal ? new[] { "weapon.melee", "tool.mender" } : new[] { "weapon.melee" });
        AddAgent(world, 10, TargetRole.Attacker, new Vec2(5, 0), "weapon.melee", "armor.shield");
        AddThreat(world, new Vec2(0, 0));
        var basic = new BasicActionSettings();
        var only = new Dictionary<string, double>
        {
            [ActionIds.Attack] = 0, [ActionIds.Approach] = 0, [ActionIds.Intercept] = 0, [ActionIds.Hold] = 0,
            [ActionIds.Spread] = 0, [ActionIds.Surround] = 0, [ActionIds.Flank] = 0, [ActionIds.Harass] = 0,
            [ActionIds.KeepDistance] = new PuppetSettings(basic).KeepDistanceWeight
        };
        var settings = new PuppetSettings(basic, moveSpeed: 0, weightJitter: 0,
            roleWeights: new Dictionary<TargetRole, IReadOnlyDictionary<string, double>> { [role] = only });
        var brain = PuppetBrain.Create(world, settings, new DeterministicRandom(1)).Value;

        Assert.Equal(AiFailure.None, brain.Tick(0));
        var decision = brain.GetDecision(actor).Value;
        Assert.Equal(ActionIds.KeepDistance, decision.Selection.ActionId);
        var behindAlly = new Vec2(Math.Min(settings.KeepMax, 5 + settings.GuardRearOffset), 0);
        Assert.Equal(canHeal ? actorPosition : behindAlly, decision.Goal);
    }

    private static PuppetSettings WithRoleUnlockScale(double scale,
        IReadOnlyDictionary<TargetRole, IReadOnlyDictionary<string, double>>? roleWeights = null)
    {
        // Keep the acceptance tests buildable before the constructor parameter exists.
        var constructor = Assert.Single(typeof(PuppetSettings).GetConstructors(), candidate =>
            candidate.GetParameters()[0].ParameterType == typeof(double)
            && candidate.GetParameters()[^1].Name == "roleUnlockScale");
        var args = constructor.GetParameters().Select(parameter => parameter.Name switch
        {
            "roleUnlockScale" => scale,
            "roleWeights" => roleWeights,
            _ => parameter.DefaultValue
        }).ToArray();
        return (PuppetSettings)constructor.Invoke(args);
    }

    private static AgentId AddAgent(World world, int value, TargetRole role, Vec2 position, params string[] equipment)
    {
        var id = new AgentId(value);
        Assert.True(world.AddWithLoadout(
            new AgentState(id, Side.Puppets, false, role, position, new Vec2(0, 1), .3),
            Loadout.Create(equipment).Value).Success);
        return id;
    }

    private static AgentId AddThreat(World world, Vec2 position)
    {
        var id = new AgentId(1);
        Assert.True(world.Add(new AgentState(id, Side.Players, true, TargetRole.Attacker, position, new Vec2(0, 1), .3)).Success);
        return id;
    }
}
