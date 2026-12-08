# Online co-op networking

## Audit

The lobby service authenticates slots and distributes match setup. The legacy
gameplay endpoint exchanges immutable input frames over HTTP. Each game waits
for the next response in its draw-driven physics loop. Missing input can
be replaced with neutral input, but even the host's pad traverses the relay
before affecting gameplay. Client catch-up is bounded by render cadence.

Local co-op uses the same Level and GameData for every Bob. GameData creates
and removes Bobs from the player slots and rebuilds them at level transitions.
Level advances blocks and hazards, Bobs, collisions and object interactions in
an established order. A death calls back into GameData and can trigger statistics,
effects and shared reset logic. Checkpoints affect the level piece and the
starting positions and clocks used by reset. Campaign loading swaps in a new
GameData. These paths are shared with local play and should remain intact.

Generation already accepts seeds and mode parameters. Desktop online code
avoids process-randomized string hashing for seed fallbacks. That does not
establish cross-platform determinism. Physics uses floating-point state,
multiple clocks and mutable collision/contact state. Character-specific
fields, object state, RNG, replay records and queued game actions extend
beyond the player's position and velocity.

## Architecture and trade-offs

Keep the existing lobby and use a host-owned tick stream for gameplay. The
host samples its pad and the latest inputs from authenticated remote slots.
The host steps the existing game at 60 Hz using a monotonic accumulator.
A stalled socket or absent peer must never hold up that step. Changes to
membership and chosen input are included in the host's ordered tick stream.
Guests consume that stream using the existing game and can catch up from
a bounded history. Keep the old HTTP exchange available for legacy sessions.

A WebSocket is a dependency-free first transport for the desktop relay.
It shares the lobby's address, credentials and TLS configuration. The relay
permits one connection per slot and bounds outbound queues and replay.
WebSockets provide reliable, ordered delivery. A later snapshot transport
needs independently sequenced delivery for transient state to avoid TCP
head-of-line blocking. This version has no host migration. If the host
or relay goes away, clients can continue the level locally.

The host-owned input stream is an incremental compatibility stage. Guests
still replay gameplay. A player-pose message by itself cannot restore the
state required for collision prediction. The next boundary is an explicit
world snapshot covering player controllers, hazard/platform clocks and
contact state, interactive objects, campaign/checkpoint state and RNG.
Establish stable object IDs and generation/version hashes before enabling
authoritative repair. Use reliable events with stable IDs for effects, death,
respawn, level readiness and transitions. Local prediction and replay should
call gameplay movement against historical collision proxies and suppress
effects during replay. Keep interpolated render poses outside gameplay state.

## Verification

Set `CLOUDBERRY_NET_DEBUG=1` before starting the game to see local and
received ticks, the playback queue and checksum mismatches. The host sends a
small diagnostic checksum every three ticks. It covers the level physics
counter, player position and velocity, and death flags. It is a divergence
signal and does not repair state. The host does not wait for guest inputs.

The automated lobby tests also check authenticated stream routing,
buffered host frames and rejection of gameplay frames from a guest.

To run the headless game probe on Linux, pass a published game directory
containing the native libraries and built content and a published lobby
server DLL. The harness builds its probe into that game directory. The
following runs a Free Play match with a brief guest outage and a Story
match with asymmetric latency.

```sh
python -B tests/multiplayer/run.py /path/to/game /path/to/LobbyServer.dll \
  /tmp/cloudberry-multiplayer freeplay:busy:2:public story:slow:2:private
```

The relay adds TCP delivery delays, jitter or a connection cut. Its
fixed-delay profiles are `baseline`, `rtt30`, `rtt60`, `rtt100`, `rtt150`
and `rtt250`. The probe compares shared physics ticks and player positions.
It does not emulate individual IP packet loss or validate native peers.

### Measured results

Two Linux game processes ran against a separate lobby service. Both used
the software renderer and independent virtual controller inputs. Story and
Free Play were both exercised. Frame comparisons use only ticks observed
on both processes.

| Measured relay RTT | Average simulation steps/s | Shared samples | Position mismatches |
| ---: | ---: | ---: | ---: |
| 0.4 ms | 60.0 | 203 | 0 |
| 31.0 ms | 60.1 | 141 | 0 |
| 61.3 ms | 59.8 | 196 | 0 |
| 101.5 ms | 60.2 | 131 | 0 |
| 151.5 ms | 60.0 | 91 | 0 |
| 251.5 ms | 59.9 | 84 | 0 |

A 450 ms delivery stall to the guest produced 174 more matching samples.
Cutting the guest connection let it continue locally while the host kept
ticking and removed its character after about three seconds.

The host sent about 1.56–1.63 kB/s of gameplay payload in the fixed-delay
runs. Guest upload was about 0.28–0.41 kB/s. These figures exclude protocol
headers. The whole game process consumed about 2.1–2.2 CPU cores per
instance, including the software renderer. An isolated networking CPU
profile remains outstanding. The Windows, macOS and Linux archives were
built separately. Native interoperability and physical controller
validation remain open.

### Remaining acceptance work

Guest controls still take the round trip through the host. The client
requires explicit restorable collision and controller state, prediction
with acknowledged input replay, and interpolation of interpolable remote
poses. The diagnostic checksum covers only a subset of gameplay state and
cannot recover divergence. Snapshot deltas, state recovery, independent
snapshot delivery, clock synchronization, mid-match rejoin and migration
also remain open. The matrix covers two rendered game clients with
asymmetric TCP delay. Packet loss and reordering, mixed local/remote
players, long sessions, three and four rendered clients, and targeted
death, respawn, platform and level-transition scenarios need separate
verification.
