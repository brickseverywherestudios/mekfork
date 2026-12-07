# xivsim bridge: protocol notes

AnoMech joins a xivsim.com room as an ordinary player, so a static member who only uses the browser
sim can play the same fight. xivsim's server runs the fight (timeline, rolls, hit detection);
AnoMech reports the real character's movement and, later, draws what the server sends.

Decoded from captures of the browser client and from its bundle (`src.*.js`). xivsim has no public
API and trusts movement from the client: ask its developer before relying on this, and expect it
to change without notice.

## Transport: geckos.io 3 over WebRTC

- Signaling is HTTP at `<server>:<port>/.wrtc/v2`:
  1. `POST /connections` returns `{id, localDescription, userData}`. The server makes the offer.
  2. The client answers and `POST`s the answer to `/connections/<id>/remote-description`.
  3. The client polls `GET /connections/<id>/additional-candidates` on a backoff for the server's ICE
     candidates. No STUN or TURN servers are configured.
  4. The server opens a data channel labelled `geckos.io`.
- Messages are text:
  - A JSON message is `{"<event>": data}`.
  - Anything else is a raw message: xivsim's pipe player updates.
  - A reliable message is `{"<event>": {"MESSAGE": data, "RELIABLE": 1, "ID": "<24 chars>"}}`, sent 10
    times 150 ms apart. The receiver drops the repeats by `ID`.
- xivsim's server runs libdatachannel on libnice (its offer has no `ice2` option, and it opens a new
  port for each connection). It drops SIPSorcery's ICE checks without answering, so AnoMech
  overwrites two things SIPSorcery doesn't expose: its 4-character ufrag (browsers use 8) and its
  PRIORITY, which it writes little-endian. Which of the two the server minds is unknown.
- In AnoMech this is `AnoMech/Xivsim/GeckosChannel.cs`, on SIPSorcery. It is tested against
  `@geckos.io/server` 3.1 (`fake-server.mjs`); older geckos and a libnice build of
  node-datachannel accept it too.

## Joining a room

A room link is `https://www.xivsim.com/fru/#<server url>...<port>...<password>`. Joining one connects
straight to that game server. Creating a room goes through the lobby instead (`uid`, then queue `q`,
then `gameReady {url, port, password}`), which AnoMech doesn't do yet.

| Dir | Message | Notes |
|---|---|---|
| out | `password` (string) | |
| in | `passOK {t, m}` | t: room lifetime ms; m: map |
| out | `ping {}` (reliable) ×20 | one after another, each after the last `pong` |
| in | `pong {now}` (reliable) | server epoch ms. Delta = local − latency − now; the client keeps the median of 20 |
| in | `setId {id, players[], d, ap, sa, kr, am}` (reliable) | our seat, players already in, then damage, auto-pause, show AoEs, keep RNG, automarkers |
| out | `setPlayerData {id, job, name, inputType}` (reliable) | inputType 0 = standard |
| out | `mapLoaded {pid}` | after each `mapChange` too |
| in | `waymarkUpdate [{n, x, z, v}]` / `{c: true}` clears | |
| in | `partyPositions {mt..r2: id or -1}` | |

## The pipe update (raw)

`0|id|x|z|dirX|dirZ|state|velX|velZ`, every value except id and state ×10,000. Velocity is per
millisecond. The client sends its own about every 21 ms, and the server relays everyone's.

States: 0 idle, 1 walk, 2 jump, 3 dead, 4 knockback, 5 trapped.

## Space

- One xivsim unit is 4 yalms: maps are the game's models at quarter scale, and FRU's death wall is at
  radius 5.
- The origin is the arena centre.
- +z is the game's north: Crystallize Time spawns the dragon heads at (0, 3) and the crystal at
  (0, 4). **Unverified:** that +x is the game's east (see `XivsimSpace`).
- (100, 100) is xivsim's off-stage parking spot for hidden enemies and dummy hitboxes.

## Fight messages (server → client)

- **Enemies**
  - `newEnemy {i, name, x, z, j, k, m, s, a, t, b, v, o}`:
    - x, z: position.
    - j, k: the point it looks at.
    - m: mobile.
    - s: state.
    - a: aggro player id (false when unchanged).
    - b: active ability id.
    - t: targetable.
    - v: shown in the enemy list.
    - o: orbs.
  - `enemiesUpdate [...]` (~40 Hz) and `enemyUpdate {id, ...}` carry the same fields.
  - `hideEnemy` / `showEnemy {i}`, `rEnemy {id}`, `enemyCustomData {eid, ...}`.
- **Hitboxes:** `newEnemyAbility {id, enemyId, name, visible, sticky, castTime, castStart, potency,
  activeAbility, afterEffect, afterEffectDuration, persists, enemyPersistence, persistenceDuration,
  afterEffectCharge, persistenceColor, customTexture, rotation, shape}`. The shapes:
  - `circle {x, z, radius}`
  - `pie {x, z, radius, angleStart, angleEnd}`
  - `line {x, z, width, length, targetX, targetZ}`
  - `donut {x, z, radius, sr}`, where sr is the inner radius

  The rest of the hitbox messages:
  - `castStart` is server epoch ms.
  - `potency` 999999 is lethal.
  - `abilityEnded {e, a}` and `abilityRadiusUpdate {enemyId, id, percentage}`.
- **Orbs and tethers**
  - `newOrb`, `orbExpired`, `orbRadiusChange`.
  - `newTether {i, s, st, t, tt, b, l, c, ...}`, `tetherUpdate`, `tetherColor`, `tetherExpired`.
  - Colours are RGB ints.
- **Players**
  - `buff {i, p, c, d}` and `buffExpired {i, p}`. Names are in `XivsimBuffs`: FRU's are 105–124.
  - `playerDamageTaken {id, potency, a}`, `healAll`.
  - `playerMarker`, `playerFloorMarker`, `removePlayerFloorMarker`, `markerExpired`.
- **Movement forced on the player**
  - `akb {x, z, s}`: knock back by (x, z) at speed s.
  - `rkb {x, z, f, s}`: knock away from (x, z) by f at speed s.
  - `overridePosition {x, z}`.
  - `trap {e, p}` / `untrap`. When p is false the client answers `trapped {x, z, e, p}`.
- **Fight-specific drawing**
  - `showRelativityCircles`.
  - `generateRotatingAnimations`, `placeRotatingAnimations`, `removeRotatingAnimations`.
  - `mapFruExaData`, `mapFruExaGlow`, `mapFruExaRemove`.
  - `addTowers [{x, z, scale, duration, birth, t}]`.
- **Room**
  - `mapChange {m}`, `tts {m}`, `playSound`, `eSound`, `chat`.
  - `gamePaused` / `gameUnpaused`, `reset` (answer `resetOK {i}`).
  - `newPlayer`, `playerDisconnected`, `playersUpdate`, `playerUpdate`, `inputTypeChanged`, `botFail`.

## Crystallize Time

One recorded run with two players and no bots, so it may not show everything xivsim does with a
full party. Times are from the `Crystallize Time` cast starting.

- `mapChange {m: "e12s2"}`, then enemies: Gaia (1) at the centre, six Hourglasses (2-7) parked at
  (100, 100), `Crystal2` (8) at (0, 4).
- 0 s: Crystallize Time, 5 s cast.
- 6.1 s: each player gets buffs 114 Dark Aero III (14 s), 115 Wyrmclaw (40 s) and 106 Rewind
  (33 s); each comes with a sticky ability of the same timer (`Dark Aero III` radius 3.75, `Rewind
  Drop` persisting 30 s). The hourglasses move to radius 2.75 on the north-south axis and the
  diagonals.
- 9.3 s: two `Dragonhead` orbs at (0, 3), angular speed ±0.00026 rad/ms, 30 s life; tethers from
  Gaia, yellow (0xFFFF00) to the north and south hourglasses and purple (0x6C3BAA) to one diagonal
  pair, 5.6 s.
- 16 s, 21.4 s, 26.8 s: Maelstrom (radius 3, 1.2 s) from the yellow pair, then the untethered
  pair, then the purple pair.
- 23.5 s, then every 1.6-3.2 s: Tidal Light, a 10-wide line advancing 2.5 at a time.
- The run was paused at 29 s, so nothing after that has been seen.

## Client → server

| Group | Messages |
|---|---|
| Fight control | `loadTimeline {f, p}`, `pause {v}`, `reset`, `ability {i, a, tt, t}` |
| Room settings | `setDamage`, `setAutoPause`, `setShowAoe`, `setKeepRNG`, `setAutomarkers` |
| Party and markers | `setPartyPosition {r, i}`, `setHeadmarker {i, m}`, `waymarkRequest {w: [{n, x, z, v}], c}` |
| Bots and enemies | `addBot`, `fillParty`, `removeBots`, `addEnemy`, `removeEnemy`, `adminAbility` |
| Player events | `wallDeath {i}`, `trapped {x, z, e, p}`, `chat` |

## Working offline

```
npm install @geckos.io/server@3
node tools/xivsim/fake-server.mjs 3000 devpassword
```

Then join `http://127.0.0.1/#http://127.0.0.1...3000...devpassword` from the AnoMech xivsim window
(`/anomech xivsim`), or run `XivsimClientTests` by name.
