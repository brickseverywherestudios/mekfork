"""Turn one pull of an ARealmRecorded .dat replay into a C# replay timeline: what the bosses, adds,
helpers and the arena did, as AnoMech.Core.Game.ReplayStep records a scenario plays back between
the mechanics it simulates itself (see FruFullFightScenario).

Usage:
    python tools/replay_export_timeline.py <replay.dat> <pull> <Action.csv> <output.cs>
        --talk-offset 0.34 --anchor 17823:148.61 --window 0:170 --window 148.61:172.61 ...
        [--boss 17819 --boss 17823 ...] [--class Name] [--namespace A.B.C]

<pull> counts pulls by the first boss's spawn (--first-boss, default the first --boss). The steps
come in legs: leg 0 runs from the pull, which starts --talk-offset seconds before the boss's
first battle talk; leg k from the k-th --anchor BASE:AT on, at AT plus the seconds since that
BNpcBase spawned. A caller moves each leg with its own phase's start (a kill time). Only events
inside a --window LEG:FROM:TO ([from, to) in that leg's time) are kept.

Actors:
  - A --boss BNpcBase is the fight's one standing actor of that base: its steps reach whichever one
    is on the field when they play, so a simulated mechanic can own it in between.
  - The zone's pooled helpers (ModelChara 480 of the helper BNpcBase) are not spawned; their casts
    play from the scenario's own pool, standing where the helper stood.
  - Everything else is spawned from its own spawn packet, but for what a player owns (pets, an
    Astrologian's Earthly Star), which is left out.
  - Party members are named by role, from the party list and each job's role. Of two tanks, the
    one the first --buster action targets is the main tank.

Opcodes change every game build, so packets are found by shape and content, as in
replay_export_duty_init.py.
"""
from __future__ import annotations

import argparse
import collections
import csv
import math
import os
import struct
import sys

DATA_START = 0x36C
PLAYER, ENEMY = 0x1, 0x4
HELPER_MODEL = 480
# An ActionEffect: this header, then per target 0x40 bytes of effects, then each target's u64 id, then
# the target position.
EFFECT_HEADER = 0x30
NO_TARGET = 0xE0000000
BATTLE_TALK = 0x80000027
DIRECTOR_UPDATE = 0x6D

# Actor control categories replayed on NPCs, and on party members when an NPC sends them there.
NPC_CONTROLS = {0x02, 0x0E, 0x22, 0x23, 0x24, 0x27, 0x2F, 0x30, 0x31, 0x36, 0x3E, 0x3F, 0x46, 0x197, 0x25F,
                0x5FB, 0xDF, 0xE1, 0xF1}
PLAYER_CONTROLS = {0x22, 0x23, 0x2F}
TARGETABLE, TIMELINE, TETHER, HEADMARKER = 0x36, 0x197, 0x23, 0x22
SET_TARGET = 0x32

ROLE_BY_JOB = {
    19: "tank", 21: "tank", 32: "tank", 37: "tank",
    24: "RegenHealer", 33: "RegenHealer", 28: "ShieldHealer", 40: "ShieldHealer",
    20: "melee", 22: "melee", 30: "melee", 34: "melee", 39: "melee", 41: "melee",
    23: "PhysRangedDps", 31: "PhysRangedDps", 38: "PhysRangedDps",
    25: "CasterDps", 27: "CasterDps", 35: "CasterDps", 42: "CasterDps",
}
ROLES = ["MainTank", "OffTank", "RegenHealer", "ShieldHealer", "MeleeDpsA", "MeleeDpsB", "PhysRangedDps", "CasterDps"]


def u16(b, o): return struct.unpack_from("<H", b, o)[0]
def u32(b, o): return struct.unpack_from("<I", b, o)[0]
def u64(b, o): return struct.unpack_from("<Q", b, o)[0]
def f32(b, o): return struct.unpack_from("<f", b, o)[0]
def qpos(v): return v / 32.767 - 1000
def qrot(v): return v / 65535 * 2 * math.pi - math.pi


def read_segments(path):
    with open(path, "rb") as f:
        buf = f.read()
    if buf[:11] != b"FFXIVREPLAY":
        sys.exit(f"{path}: not a FFXIVREPLAY file")
    segs = []
    off, end = DATA_START, DATA_START + struct.unpack_from("<i", buf, 0x48)[0]
    while off + 12 <= end:
        opcode, length, ms, actor = struct.unpack_from("<HHII", buf, off)
        if off + 12 + length > end:
            break
        segs.append((opcode, ms, actor, buf[off + 12:off + 12 + length]))
        off += 12 + length
    return segs


# ---------------------------------------------------------------- opcode identification

def share(v, pred):
    return sum(1 for x in v if pred(x)) / len(v)


def identify(by_op):
    ops = {}
    def best(name, cands):
        if cands:
            ops[name] = max(cands, key=lambda op: len(by_op[op]))
    def sized(n): return [op for op, v in by_op.items() if len(v[0][2]) == n]
    best("npc_spawn", [op for op in sized(656) if share(by_op[op], lambda x: x[1] >> 28 == ENEMY) > 0.95])
    best("object_spawn", [op for op in sized(64) if share(by_op[op], lambda x: x[1] >> 28 == ENEMY and u32(x[2], 8) == x[1]) > 0.95])
    best("cast", [op for op in sized(32) if share(by_op[op], lambda x: u16(x[2], 0) == u32(x[2], 4) and f32(x[2], 8) >= 0) > 0.9])
    best("move", [op for op in sized(16) if share(by_op[op], lambda x: 50 < qpos(u16(x[2], 6)) < 150 and 50 < qpos(u16(x[2], 0xA)) < 150) > 0.9])
    best("set_pos", [op for op in sized(24) if share(by_op[op], lambda x: 50 < f32(x[2], 8) < 150 and 50 < f32(x[2], 0x10) < 150) > 0.9])
    best("map_effect", [op for op in sized(16) if share(by_op[op], lambda x: u32(x[2], 0) >> 16 == 0x8003) > 0.9])
    best("despawn", [op for op in sized(8) if share(by_op[op], lambda x: u32(x[2], 4) >> 28 == ENEMY) > 0.9])
    def control_like(n):
        out = []
        for op in sized(n):
            cats = collections.Counter(u16(b, 0) for _, _, b in by_op[op])
            if sum(c for k, c in cats.items() if k < 0x800) >= 0.99 * len(by_op[op]) and len(cats) > 2:
                out.append((len(cats), op))
        return out
    ac = control_like(24)
    if ac:
        ops["control"] = max(ac)[1]
    act = [op for op in sized(32) if op != ops.get("cast")
           and share(by_op[op], lambda x: u16(x[2], 0) == SET_TARGET) > 0.3]
    best("control_target", act)
    best("director", [op for op, v in by_op.items() if len(v[0][2]) >= 0x20 and op != ops.get("cast")
                      and share(v, lambda x: u32(x[2], 0) == DIRECTOR_UPDATE and u32(x[2], 4) >> 16 == 0x8003) > 0.1])
    party = [op for op, v in by_op.items() if len(v[0][2]) == 0xE58]
    if party:
        ops["party"] = party[0]
    effects = {}
    for op, v in by_op.items():
        n = len(v[0][2])
        targets = (n - 0x38) // 0x48
        if n == EFFECT_HEADER + targets * 0x48 + 8 and targets in (1, 8, 16, 24, 32) and share(v, lambda x: u32(x[2], 8) < 100000) > 0.95:
            effects[op] = targets
    ops["effects"] = effects
    missing = [k for k in ("npc_spawn", "cast", "control", "move", "set_pos", "map_effect", "despawn", "party") if k not in ops]
    if missing:
        sys.exit(f"opcodes not found: {missing}")
    return ops


# ---------------------------------------------------------------- the pull

class Pull:
    def __init__(self, segs, ops, pull_index, first_boss):
        starts = sorted(ms for op, ms, a, b in segs if op == ops["npc_spawn"] and u32(b, 0x40) == first_boss)
        if not 1 <= pull_index <= len(starts):
            sys.exit(f"pull {pull_index} not found: {len(starts)} pulls")
        self.start = starts[pull_index - 1]
        self.end = starts[pull_index] if pull_index < len(starts) else 1 << 62
        before = [s for s in segs if s[1] < self.start]
        self.segs = [s for s in segs if self.start <= s[1] < self.end]
        parties = [b for op, ms, a, b in before + self.segs if op == ops["party"]]
        self.jobs = {}
        for b in parties[-1:]:
            for i in range(8):
                m = i * 0x1C8
                if u32(b, m + 0x38):
                    self.jobs[u32(b, m + 0x38)] = b[m + 0x55]


def roles_of(pull, ops, busters):
    by_role = collections.defaultdict(list)
    for entity, job in pull.jobs.items():
        by_role[ROLE_BY_JOB.get(job, "melee")].append(entity)
    tanks = by_role["tank"]
    first = next((u32(b, 0xC) for op, ms, a, b in pull.segs if op == ops["cast"] and u16(b, 0) in busters
                  and u32(b, 0xC) in tanks), None)
    if first in tanks:
        tanks = [first] + [t for t in tanks if t != first]
    roles = {}
    for entity, role in zip(tanks, ["MainTank", "OffTank"]):
        roles[entity] = role
    for entity, role in zip(by_role["melee"], ["MeleeDpsA", "MeleeDpsB"]):
        roles[entity] = role
    for role in ("RegenHealer", "ShieldHealer", "PhysRangedDps", "CasterDps"):
        for entity in by_role[role][:1]:
            roles[entity] = role
    return roles


# ---------------------------------------------------------------- export

class Exporter:
    def __init__(self, args):
        self.args = args
        segs = read_segments(args.replay)
        by_op = collections.defaultdict(list)
        for op, ms, a, b in segs:
            by_op[op].append((ms, a, b))
        self.ops = identify(by_op)
        bosses = [int(x) for x in args.boss]
        self.bosses = set(bosses)
        self.pull = Pull(segs, self.ops, args.pull, int(args.first_boss or bosses[0]))
        self.roles = roles_of(self.pull, self.ops, {int(x) for x in args.buster})
        self.anchors = sorted((int(b), float(at)) for b, at in (a.split(":") for a in args.anchor))
        self.windows = [(int(w.split(":")[0]), float(w.split(":")[1]), float(w.split(":")[2])) for w in args.window]
        self.actors = {}        # entity -> index
        self.actor_rows = []
        self.spawn_info = {}    # entity -> spawn dict
        self.helpers = set()
        self.helper_base = None
        self.steps = []
        self.positions = {}
        self.casts = {}         # (entity, action) -> fight time the cast ends
        self.targetable = set()
        self.objects = {}       # event object entity -> key

    # time
    def fight_time(self, ms):
        return self.time_of(ms)

    def prepare_clock(self):
        talk = next((ms for op, ms, a, b in self.pull.segs if op == self.ops.get("director")
                     and u32(b, 0) == DIRECTOR_UPDATE and u32(b, 8) == BATTLE_TALK), None)
        if talk is None:
            sys.exit("no battle talk found to start the pull's clock")
        self.zero = talk - self.args.talk_offset * 1000
        self.anchor_ms = []
        for base, at in self.anchors:
            ms = next((ms for op, ms, a, b in self.pull.segs if op == self.ops["npc_spawn"] and u32(b, 0x40) == base), None)
            if ms is None:
                sys.exit(f"anchor BNpcBase {base} never spawns in this pull")
            self.anchor_ms.append((ms, at))

    def time_of(self, ms):
        self.leg = 0
        at = (ms - self.zero) / 1000
        for leg, (anchor_ms, anchor_at) in enumerate(self.anchor_ms, 1):
            if ms >= anchor_ms:
                self.leg, at = leg, anchor_at + (ms - anchor_ms) / 1000
        return at

    def in_window(self, t):
        return any(leg == self.leg and lo <= t < hi for leg, lo, hi in self.windows)

    # actors
    def target_ref(self, entity):
        if entity in (0, NO_TARGET):
            return "ReplayRef.None"
        if entity in self.roles:
            return f"ReplayRef.Of(PartyRole.{self.roles[entity]})"
        if entity in self.actors:
            return f"ReplayRef.Actor({self.actors[entity]})"
        return None

    def ensure_actor(self, entity):
        if entity in self.actors:
            return self.actors[entity]
        spawn = self.spawn_info.get(entity)
        if spawn is None:
            return None
        index = len(self.actor_rows)
        self.actors[entity] = index
        self.actor_rows.append(spawn)
        return index

    def step(self, t, text):
        self.steps.append((self.leg, t, text))

    def run(self):
        self.prepare_clock()
        ops = self.ops
        npc_spawns = [(ms, a, b) for op, ms, a, b in self.pull.segs if op == ops["npc_spawn"]]
        helper_bases = collections.Counter(u32(b, 0x40) for _, _, b in npc_spawns if u16(b, 0x70) == HELPER_MODEL)
        self.helper_base = helper_bases.most_common(1)[0][0] if helper_bases else None
        for ms, a, b in npc_spawns:
            if u32(b, 0x10 + 0x44) >> 28 == PLAYER:
                continue
            self.spawn_info[a] = self.decode_spawn(b)
            if u32(b, 0x40) == self.helper_base and u16(b, 0x70) == HELPER_MODEL:
                self.helpers.add(a)
        for op, ms, a, b in self.pull.segs:
            if op == ops["control"] and u16(b, 0) == TARGETABLE and u32(b, 4):
                self.targetable.add(a)
        effect_ops = ops["effects"]
        for op, ms, a, b in self.pull.segs:
            t = max(0.0, self.time_of(ms))
            if op == ops["npc_spawn"]:
                self.on_spawn(t, a, b)
            elif op == ops.get("object_spawn"):
                # Before the pull the server is resetting the zone (its entrance barrier, which the
                # scenario's own zone-in spawns and opens); a player's ground effects are theirs.
                if ms >= self.zero and u32(b, 0x14) >> 28 != PLAYER:
                    self.on_object_spawn(t, a, b)
            elif op == ops["despawn"]:
                self.on_despawn(t, u32(b, 4))
            elif op == ops["cast"]:
                self.on_cast(t, a, b)
            elif op in effect_ops:
                self.on_effect(t, a, b, effect_ops[op])
            elif op == ops["control"]:
                self.on_control(t, a, b)
            elif op == ops.get("control_target"):
                self.on_control_target(t, a, b)
            elif op == ops["set_pos"]:
                self.on_set_pos(t, a, b)
            elif op == ops["move"]:
                self.on_move(t, a, b)
            elif op == ops["map_effect"]:
                if self.in_window(t):
                    flags = u16(b, 4) | (u16(b, 6) << 16)
                    self.step(t, f"ReplayStep.MapEffect({flt(t)}, 0x{flags:08X}, {b[8]})")

    def decode_spawn(self, b):
        c = 0x10
        base = u32(b, c + 0x30)
        statuses = [(u16(b, c + 0x88 + 12 * i), u16(b, c + 0x88 + 12 * i + 2)) for i in range(30) if u16(b, c + 0x88 + 12 * i)]
        x, y, z = struct.unpack_from("<fff", b, c + 0x1F0)
        return dict(base=base, level=b[c + 0x76], name=u32(b, c + 0x34), layout=u32(b, c + 0x38), display=u32(b, c + 0x54),
                    model=u16(b, c + 0x60), rot=qrot(u16(b, c + 0x62)), state=b[c + 0x83], attr=b[c + 0x84],
                    hostile=b[c + 0x75] != 0, pos=(x, y, z), main=u64(b, c + 0x10), off=u64(b, c + 0x18),
                    equip=[u32(b, c + 0x1FC + 4 * i) for i in range(10)], custom=list(b[c + 0x252:c + 0x252 + 26]),
                    statuses=statuses)

    def on_spawn(self, t, a, b):
        if a not in self.spawn_info or a in self.helpers or not self.in_window(t):
            return
        index = self.ensure_actor(a)
        self.step(t, f"ReplayStep.Spawn({flt(t)}, {index})")

    def on_object_spawn(self, t, a, b):
        if not self.in_window(t):
            return
        x, y, z = (f32(b, 0x34) - 100, f32(b, 0x38), f32(b, 0x3C) - 100)
        key = self.objects.setdefault(a, len(self.objects))
        self.step(t, f"ReplayStep.EventObject({flt(t)}, {key}, {u32(b, 4)}, 0x{u32(b, 0xC):X}, 0x{u32(b, 0x18):X}, "
                     f"new Vector3({flt(x)}, {flt(y)}, {flt(z)}), {flt(qrot(u16(b, 0x22)))}, {b[2]}, {b[3]}, "
                     f"{flt(f32(b, 0x1C))}, {b[0x26]}, 0x{u32(b, 0x30):X}, {u16(b, 0x2C)})")

    def on_despawn(self, t, entity):
        if not self.in_window(t):
            return
        if entity in self.actors:
            self.step(t, f"ReplayStep.Despawn({flt(t)}, {self.actors[entity]})")
        elif entity in self.objects:
            self.step(t, f"ReplayStep.EventObjectDespawn({flt(t)}, {self.objects[entity]})")

    def where(self, entity):
        return self.positions.get(entity)

    def on_cast(self, t, a, b):
        if a >> 28 != ENEMY:
            return
        action, seconds, target = u16(b, 0), f32(b, 8), u32(b, 0xC)
        # Even out of the windows: a cast's own hit is not a separate action.
        self.casts[(a, action)] = t + seconds
        if not self.in_window(t):
            return
        pos = (qpos(u16(b, 0x18)) - 100, qpos(u16(b, 0x1A)), qpos(u16(b, 0x1C)) - 100)
        rot = qrot(u16(b, 0x10))
        ref = self.target_ref(target) if target != a else "ReplayRef.None"
        at = f"new Vector3({flt(pos[0])}, {flt(pos[1])}, {flt(pos[2])})"
        if a in self.helpers:
            self.step(t, f"ReplayStep.HelperCast({flt(t)}, {action}, {flt(seconds)}, {ref or 'ReplayRef.None'}, {at}, {flt(rot)})")
            return
        index = self.ensure_actor(a)
        if index is None:
            return
        self.step(t, f"ReplayStep.Cast({flt(t)}, {index}, {action}, {flt(seconds)}, {ref or 'ReplayRef.None'}, {at}, {flt(rot)})")

    def on_effect(self, t, a, b, targets):
        if not self.in_window(t) or a >> 28 != ENEMY:
            return
        action = u32(b, 8)
        ends = self.casts.get((a, action))
        if ends is not None and ends - 0.5 <= t <= ends + 3:
            return
        lock = f32(b, 0x10)
        animation_target = u32(b, 0)
        count = b[0x21]
        first = next((u32(b, EFFECT_HEADER + targets * 0x40 + 8 * i) for i in range(min(count, targets))), 0)
        target = first if animation_target in (a, 0, NO_TARGET) else animation_target
        pos_off = EFFECT_HEADER + targets * 0x48
        ground = (qpos(u16(b, pos_off)) - 100, qpos(u16(b, pos_off + 2)), qpos(u16(b, pos_off + 4)) - 100)
        ref = self.target_ref(target) if target not in (a,) else "ReplayRef.None"
        at = f"new Vector3({flt(ground[0])}, {flt(ground[1])}, {flt(ground[2])})"
        rot = qrot(u16(b, 0x1A))
        if a in self.helpers:
            where = self.where(a) or (ground, rot)
            self.step(t, f"ReplayStep.HelperInstant({flt(t)}, {action}, {flt(lock)}, {ref or 'ReplayRef.None'}, {at}, "
                         f"new Vector3({flt(where[0][0])}, {flt(where[0][1])}, {flt(where[0][2])}), {flt(where[1])})")
            return
        index = self.ensure_actor(a)
        if index is None:
            return
        self.step(t, f"ReplayStep.Instant({flt(t)}, {index}, {action}, {flt(lock)}, {ref or 'ReplayRef.None'}, {at})")

    def control_args(self, a, b, n):
        args = [u32(b, 4 + 4 * i) for i in range(n)]
        ref_index, ref = -1, "ReplayRef.None"
        for i, value in enumerate(args):
            if value >> 28 in (PLAYER, ENEMY):
                resolved = self.target_ref(value)
                if resolved is None and value in self.spawn_info and value not in self.helpers:
                    self.ensure_actor(value)
                    resolved = self.target_ref(value)
                if resolved is not None:
                    ref_index, ref = i, resolved
                    args[i] = 0
                    break
        return args, ref_index, ref

    def on_control(self, t, a, b):
        if not self.in_window(t):
            return
        category = u16(b, 0)
        if a >> 28 == PLAYER:
            if category not in PLAYER_CONTROLS or a not in self.roles:
                return
            who = f"ReplayRef.Of(PartyRole.{self.roles[a]})"
        else:
            if category not in NPC_CONTROLS or a in self.helpers:
                return
            index = self.ensure_actor(a)
            if index is None:
                return
            who = f"ReplayRef.Actor({index})"
        args, ref_index, ref = self.control_args(a, b, 5)
        self.step(t, f"ReplayStep.Control({flt(t)}, {who}, 0x{category:X}, {', '.join(f'0x{x:X}' for x in args[:4])}, {ref_index}, {ref})")

    def on_control_target(self, t, a, b):
        if not self.in_window(t) or a >> 28 != ENEMY or a in self.helpers or u16(b, 0) != SET_TARGET:
            return
        index = self.ensure_actor(a)
        ref = self.target_ref(u32(b, 0x18))
        if index is None or ref is None:
            return
        self.step(t, f"ReplayStep.Target({flt(t)}, {index}, {ref})")

    def on_set_pos(self, t, a, b):
        if a >> 28 != ENEMY:
            return
        pos = (f32(b, 8) - 100, f32(b, 0xC), f32(b, 0x10) - 100)
        rot = qrot(u16(b, 0))
        self.positions[a] = (pos, rot)
        if a in self.helpers or not self.in_window(t):
            return
        index = self.ensure_actor(a)
        if index is not None:
            self.step(t, f"ReplayStep.Place({flt(t)}, {index}, new Vector3({flt(pos[0])}, {flt(pos[1])}, {flt(pos[2])}), {flt(rot)})")

    def on_move(self, t, a, b):
        if a >> 28 != ENEMY:
            return
        pos = (qpos(u16(b, 6)) - 100, qpos(u16(b, 8)), qpos(u16(b, 0xA)) - 100)
        rot = qrot(u16(b, 0))
        last = self.positions.get(a)
        self.positions[a] = (pos, rot)
        if a in self.helpers or not self.in_window(t):
            return
        index = self.ensure_actor(a)
        if index is None:
            return
        speed = 6.0
        if last is not None:
            distance = math.dist((last[0][0], last[0][2]), (pos[0], pos[2]))
            if distance < 0.05:
                self.step(t, f"ReplayStep.Turn({flt(t)}, {index}, {flt(rot)})")
                return
            speed = min(30.0, max(1.0, distance / 0.3))
        self.step(t, f"ReplayStep.Move({flt(t)}, {index}, new Vector3({flt(pos[0])}, {flt(pos[1])}, {flt(pos[2])}), {flt(rot)}, {flt(speed)})")

    # output
    def actor_line(self, s):
        x, y, z = s["pos"]
        appearance = "null"
        if s["main"] or s["off"] or any(s["equip"]) or any(s["custom"]):
            appearance = (f"new NpcAppearance(0x{s['main']:X}, 0x{s['off']:X}, [{', '.join(f'0x{e:X}' for e in s['equip'])}], "
                          f"[{', '.join(f'0x{c:02X}' for c in s['custom'])}])")
        statuses = "null" if not s["statuses"] else "[" + ", ".join(f"new SpawnStatus({i}, {p})" for i, p in s["statuses"]) + "]"
        standing = "true" if s["base"] in self.bosses else "false"
        return (f"new ReplayActor({s['base']}, {s['name']}, {s['level']}, {s['model']}, 0x{s['layout']:X}, 0x{s['display']:X}, {s['state']}, "
                f"0x{s['attr']:X}, {str(s['hostile']).lower()}, new Vector3({flt(x - 100)}, {flt(y)}, {flt(z - 100)}), {flt(s['rot'])}, "
                f"{appearance}, {statuses}, Standing: {standing}, Listed: {str(s.get('listed', False)).lower()})")

    def write(self, out_path, class_name, namespace):
        for entity, index in self.actors.items():
            self.actor_rows[index]["listed"] = entity in self.targetable
        L = []
        w = L.append
        w("// <auto-generated>")
        w("//   Produced by tools/replay_export_timeline.py")
        w(f"//   Pull {self.args.pull} of a replay: {len(self.actor_rows)} actors, {len(self.steps)} steps.")
        w("//   Re-run the exporter to refresh; do not edit by hand.")
        w("// </auto-generated>")
        w("using System.Numerics;")
        w("using AnoMech.Core.Game;")
        w("using AnoMech.Core.Game.Party;")
        w("using AnoMech.Core.SimObjects;")
        w("")
        w(f"namespace {namespace};")
        w("")
        w(f"internal static class {class_name}")
        w("{")
        w("    public static readonly ReplayActor[] Actors =")
        w("    [")
        for row in self.actor_rows:
            w(f"        {self.actor_line(row)},")
        w("    ];")
        w("")
        w("    public static readonly ReplayStep[][] Legs =")
        w("    [")
        for leg in range(len(self.anchor_ms) + 1):
            w("        [")
            for _, _, text in sorted((s for s in self.steps if s[0] == leg), key=lambda s: s[1]):
                w(f"            {text},")
            w("        ],")
        w("    ];")
        w("}")
        with open(out_path, "w", encoding="utf-8", newline="\n") as f:
            f.write("\n".join(L) + "\n")


def flt(v):
    s = f"{v:.3f}".rstrip("0").rstrip(".")
    return ("0" if s in ("-0", "") else s) + "f"


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("replay")
    ap.add_argument("pull", type=int)
    ap.add_argument("action_csv", help="Action sheet CSV, for nothing but sanity: unknown action ids are dropped")
    ap.add_argument("output")
    ap.add_argument("--talk-offset", type=float, default=0.0)
    ap.add_argument("--anchor", action="append", default=[])
    ap.add_argument("--window", action="append", default=[])
    ap.add_argument("--boss", action="append", default=[])
    ap.add_argument("--first-boss")
    ap.add_argument("--buster", action="append", default=[])
    ap.add_argument("--class", dest="class_name")
    ap.add_argument("--namespace")
    args = ap.parse_args(argv)
    exporter = Exporter(args)
    exporter.run()
    class_name = args.class_name or os.path.splitext(os.path.basename(args.output))[0]
    namespace = args.namespace or "AnoMech"
    exporter.write(args.output, class_name, namespace)
    print(f"{args.output}: {len(exporter.actor_rows)} actors, {len(exporter.steps)} steps, roles {exporter.roles}")


if __name__ == "__main__":
    main(sys.argv[1:])
