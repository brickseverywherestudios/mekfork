using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AnoMech.Core.EnemyActions;
using AnoMech.Core.SimObjects;

namespace AnoMech.Core.Game;

// Plays a recorded pull's steps (ReplayStep) on the sim: its NPCs spawn from their own spawn
// packets, cast, move and send what retail sent, and party members stand in for the recorded
// players by seat. An action plays as `actionFor` defines it when it has an EnemyAction there, and
// otherwise purely visually, hitting no one. Helper casts come from the zone's pool, linked to
// `helperParent`.
public sealed class ReplayPlayer(SimWorld world, IReadOnlyList<ReplayActor> actors, Func<uint, EnemyAction?> actionFor, Func<SimEnemy?> helperParent)
{
    private const uint NoTarget = 0xE0000000;
    private const uint TargetableCategory = 0x36;
    private const uint ActionTimelineCategory = 0x197;
    private const float DefaultAnimationLock = 2.1f;
    // A cast aimed farther than this from its caster is aimed at the ground there.
    private const float GroundTargetDistance = 0.5f;

    private readonly Dictionary<int, SimEnemy> spawned = new();
    private readonly Dictionary<int, SimEventObject> eventObjects = new();

    internal SimWorld World => world;

    public void Schedule(IEnumerable<ReplayStep> steps, Func<float, float?> when)
    {
        foreach (var step in steps)
            if (when(step.At) is { } at)
                world.Events.Add(at, () => step.Play(this));
    }

    internal SimEnemy? Actor(int index)
    {
        var actor = actors[index];
        if (actor.Standing)
            return world.Children.OfType<SimEnemy>().LastOrDefault(e => e.BNpcBaseId == actor.BNpcBaseId && e.IsActive && !e.Dead);
        return spawned.TryGetValue(index, out var enemy) && enemy.IsActive ? enemy : null;
    }

    internal SimCharacter? Resolve(ReplayRef target)
        => target.Role is { } role ? world.Party.Get(role) : target.ActorIndex is { } index ? Actor(index) : null;

    internal SimEventObject? EventObject(int key) => eventObjects.TryGetValue(key, out var eo) && eo.IsActive ? eo : null;

    internal void Spawn(int index)
    {
        var actor = actors[index];
        var enemy = actor.Standing ? world.SpawnOrAdoptEnemy(actor.SpawnConfig) : world.SpawnEnemy(actor.SpawnConfig);
        if (enemy is not null && !actor.Standing) spawned[index] = enemy;
    }

    internal void SpawnEventObject(int key, EventObjectSpawnConfig config)
    {
        if (world.SpawnEventObject(config) is { } eo) eventObjects[key] = eo;
    }

    internal void Cast(int index, uint actionId, float seconds, ReplayRef target, Vector3 position, float rotation)
    {
        if (Actor(index) is not { } caster) return;
        var action = actionFor(actionId) ?? Visual(actionId, seconds, DefaultAnimationLock);
        if (Resolve(target) is { } character)
        {
            caster.Cast(action, character);
            return;
        }
        if (Vector3.Distance(caster.Position, position) > GroundTargetDistance)
        {
            caster.Cast(action, position);
            return;
        }
        caster.SetRotation(rotation);
        caster.Cast(action with { Cast = action.Cast with { FaceTarget = false } });
    }

    internal void Instant(int index, uint actionId, float animationLock, ReplayRef target, Vector3 ground)
    {
        if (Actor(index) is not { } caster) return;
        var action = actionFor(actionId) ?? Visual(actionId, 0f, animationLock);
        if (Resolve(target) is { } character) caster.Cast(action, character);
        else caster.Cast(action, ground);
    }

    internal void HelperCast(uint actionId, float seconds, float animationLock, ReplayRef target, Vector3 aim, Vector3 at, float rotation)
    {
        if (helperParent() is not { } parent) return;
        var action = actionFor(actionId) ?? Visual(actionId, seconds, animationLock);
        CastTarget castTarget = Resolve(target) is { } character ? character : aim;
        parent.CastFromHelper(action, castTarget, new Placement(at, rotation));
    }

    internal void Control(ReplayRef who, uint category, uint[] args, int refArg, ReplayRef reference)
    {
        if (Resolve(who) is not { } character) return;
        if (category == TargetableCategory)
        {
            character.SetTargetable(args[0] != 0);
            return;
        }
        if (category == ActionTimelineCategory)
        {
            character.PlayActionTimeline((ushort)args[0]);
            return;
        }
        var sent = (uint[])args.Clone();
        if (refArg is >= 0 and < 4) sent[refArg] = Resolve(reference)?.EntityId ?? NoTarget;
        character.ActorControl.Send(category, sent[0], sent[1], sent[2], sent[3]);
    }

    private static EnemyAction Visual(uint actionId, float seconds, float animationLock) => new(actionId)
    {
        Cast = new() { AnimationLock = animationLock > 0f ? animationLock : DefaultAnimationLock, CastSecondsOverride = seconds },
    };
}
