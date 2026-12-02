using System.Numerics;
using AnoMech.Core.Game.Party;
using AnoMech.Core.SimObjects;

namespace AnoMech.Core.Game;

// One NPC of a recorded pull, as its spawn packet had it (tools/replay_export_timeline.py).
// Standing: the fight's one actor of its BNpcBase, which steps reach wherever it came from (a
// simulated mechanic may own it in between). Listed: it was targetable at some point, so it shows
// in the enemy list while visible.
public sealed record ReplayActor(
    uint BNpcBaseId,
    uint NameId,
    byte Level,
    uint ModelCharaId,
    uint LayoutId,
    uint DisplayFlags,
    byte ModelState,
    byte ModeAttributeFlags,
    bool IsHostile,
    Vector3 Position,
    float Rotation,
    NpcAppearance? Appearance,
    SpawnStatus[]? Statuses,
    bool Standing,
    bool Listed)
{
    private const uint HiddenUntilShownBit = 0x20000;

    public EnemySpawnConfig SpawnConfig => new(
        BNpcBaseId: BNpcBaseId,
        NameId: NameId,
        Level: Level,
        EnemyList: Standing ? EnemyListMode.Always : Listed ? EnemyListMode.OnlyWhenVisible : EnemyListMode.Never,
        Visibility: (DisplayFlags & HiddenUntilShownBit) != 0 ? SpawnVisibility.HiddenUntilShown : SpawnVisibility.Visible,
        Placement: new Placement(Position, Rotation),
        ModelCharaId: ModelCharaId,
        InitialModeAttributeFlags: ModeAttributeFlags,
        DisplayFlags: DisplayFlags,
        LayoutId: LayoutId,
        IsHostile: IsHostile,
        Appearance: Appearance,
        Statuses: Statuses,
        ModelState: ModelState);
}

// Who a step names: a recorded actor, a party member by seat, or no one.
public readonly record struct ReplayRef(int? ActorIndex, PartyRole? Role)
{
    public static readonly ReplayRef None = new(null, null);
    public static ReplayRef Actor(int index) => new(index, null);
    public static ReplayRef Of(PartyRole role) => new(null, role);
    public bool IsNone => ActorIndex is null && Role is null;
}

// One thing a recorded pull's server did, at At seconds into its leg. Positions are
// scenario-local.
public abstract record ReplayStep(float At)
{
    internal abstract void Play(ReplayPlayer player);

    public static ReplayStep Spawn(float at, int actor) => new SpawnStep(at, actor);
    public static ReplayStep Despawn(float at, int actor) => new DespawnStep(at, actor);
    public static ReplayStep Cast(float at, int actor, uint actionId, float seconds, ReplayRef target, Vector3 position, float rotation)
        => new CastStep(at, actor, actionId, seconds, target, position, rotation);
    public static ReplayStep HelperCast(float at, uint actionId, float seconds, ReplayRef target, Vector3 position, float rotation)
        => new HelperCastStep(at, actionId, seconds, target, position, rotation);
    public static ReplayStep Instant(float at, int actor, uint actionId, float animationLock, ReplayRef target, Vector3 ground)
        => new InstantStep(at, actor, actionId, animationLock, target, ground);
    public static ReplayStep HelperInstant(float at, uint actionId, float animationLock, ReplayRef target, Vector3 ground, Vector3 helper, float rotation)
        => new HelperInstantStep(at, actionId, animationLock, target, ground, helper, rotation);
    public static ReplayStep Control(float at, ReplayRef who, uint category, uint arg1, uint arg2, uint arg3, uint arg4, int refArg, ReplayRef reference)
        => new ControlStep(at, who, category, [arg1, arg2, arg3, arg4], refArg, reference);
    public static ReplayStep Target(float at, int actor, ReplayRef target) => new TargetStep(at, actor, target);
    public static ReplayStep Place(float at, int actor, Vector3 position, float rotation) => new PlaceStep(at, actor, position, rotation);
    public static ReplayStep Move(float at, int actor, Vector3 position, float rotation, float speed) => new MoveStep(at, actor, position, rotation, speed);
    public static ReplayStep Turn(float at, int actor, float rotation) => new TurnStep(at, actor, rotation);
    public static ReplayStep MapEffect(float at, uint flags, byte index) => new MapEffectStep(at, flags, index);
    public static ReplayStep EventObject(float at, int key, uint eobjId, uint layoutId, uint gimmickId, Vector3 position, float rotation,
        byte targetable, byte hidden, float radius, byte eventState, uint arg2, ushort timelineState)
        => new EventObjectStep(at, key, new EventObjectSpawnConfig
        {
            EObjId = eobjId,
            LayoutId = layoutId,
            GimmickId = gimmickId,
            Placement = new Placement(position, rotation),
            TargetableStatus = targetable,
            Hidden = hidden != 0,
            Radius = radius,
            EventState = eventState,
            Arg2 = arg2,
            TimelineState = timelineState,
        });
    public static ReplayStep EventObjectDespawn(float at, int key) => new EventObjectDespawnStep(at, key);

    private sealed record SpawnStep(float At, int Actor) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Spawn(Actor);
    }

    private sealed record DespawnStep(float At, int Actor) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Actor(Actor)?.Despawn();
    }

    private sealed record CastStep(float At, int Actor, uint ActionId, float Seconds, ReplayRef Aim, Vector3 Position, float Rotation) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Cast(Actor, ActionId, Seconds, Aim, Position, Rotation);
    }

    private sealed record HelperCastStep(float At, uint ActionId, float Seconds, ReplayRef Aim, Vector3 Position, float Rotation) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.HelperCast(ActionId, Seconds, 2.1f, Aim, Position, Position, Rotation);
    }

    private sealed record InstantStep(float At, int Actor, uint ActionId, float AnimationLock, ReplayRef Aim, Vector3 Ground) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Instant(Actor, ActionId, AnimationLock, Aim, Ground);
    }

    private sealed record HelperInstantStep(float At, uint ActionId, float AnimationLock, ReplayRef Aim, Vector3 Ground, Vector3 Helper, float Rotation)
        : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.HelperCast(ActionId, 0f, AnimationLock, Aim, Ground, Helper, Rotation);
    }

    private sealed record ControlStep(float At, ReplayRef Who, uint Category, uint[] Args, int RefArg, ReplayRef Reference) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Control(Who, Category, Args, RefArg, Reference);
    }

    private sealed record TargetStep(float At, int Actor, ReplayRef Aim) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Actor(Actor)?.SetTarget(player.Resolve(Aim), follow: false);
    }

    private sealed record PlaceStep(float At, int Actor, Vector3 Position, float Rotation) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Actor(Actor)?.SetPosition(new Placement(Position, Rotation));
    }

    private sealed record MoveStep(float At, int Actor, Vector3 Position, float Rotation, float Speed) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Actor(Actor)?.MoveTo(Position, Speed, Rotation);
    }

    private sealed record TurnStep(float At, int Actor, float Rotation) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.Actor(Actor)?.SetRotation(Rotation);
    }

    private sealed record MapEffectStep(float At, uint Flags, byte Index) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.World.Map.AddEffect(Flags, Index);
    }

    private sealed record EventObjectStep(float At, int Key, EventObjectSpawnConfig Config) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.SpawnEventObject(Key, Config);
    }

    private sealed record EventObjectDespawnStep(float At, int Key) : ReplayStep(At)
    {
        internal override void Play(ReplayPlayer player) => player.EventObject(Key)?.Despawn();
    }
}
