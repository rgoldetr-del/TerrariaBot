# Bare-character navigation

The live movement path uses a **surface graph**, not tile-center A*. The same `SurfaceNavigator` checks reachability when `NeedsDriver` selects exploration, resource-gathering, ore and retreat destinations, then plans the actual route for `goto`, `explore`, `gather`, `mine`, and combat approach. There is one collision and movement model for both goal selection and live execution; no parallel tile A* prefilter remains.

## Ownership and invariants

- In live bot operation, the genuine Terraria desktop client remains the movement and physics runtime.
- The plugin reads the client's post-physics position and velocity telemetry (`x/y/vx/vy`) and sends real key states through ClientAdapter.
- TShock remains authoritative for the loaded tile map, NPCs, inventory, and player/account state.
- Production live-control code does not write player position/velocity, teleport the body, or simulate collisions/gravity. The isolated `MobilityTestRunner` seeds only the initial test pose in a disposable server world, then delegates every movement tick to the original `Terraria.Player.Update(slot)`.
- The base movement profile assumes the ordinary character: no hook, mount, wings, rocket boots, mobility accessories, buffs, or potions.

## Navigation representation

`SurfaceNavigator` snapshots the route area from the server's loaded world and builds player-sized stance nodes over actual supporting surfaces. It records full blocks, half blocks, hammered slopes, one-way platforms, ropes, actuated tiles, closed doors, liquids, and lava. A stance is accepted only when the real player hitbox is clear and a stable support surface exists (rope nodes are the intentional exception).

The exact live player pose is inserted as the graph's start node. It is not rounded to a tile center or rejected merely because the body is marginally supported at an edge. Positive/negative vertical client velocity takes precedence over a residual tile-probe overlap when deciding whether the player is already airborne. An airborne start node cannot launch a Jump edge, even if the map probe still clips the floor; it must first reach a stable landing surface. Every candidate transition is swept through the captured tile geometry and checked against vanilla lava collision; the liquid probe also covers the feet below the body rectangle and respects partial liquid fill height. Missing tile data and any part of a player hitbox outside the captured map window are unknown blockers, never walkable air or support.

## Movement primitives

| Primitive | Planning rule | Client input |
|---|---|---|
| Walk | Continuous supported, collision-free surface corridor; slopes and half blocks contribute their real support height. One-block step-up is accepted only if the swept hitbox remains clear and supported. | Left / Right with braking distance; Terraria's own `Collision.StepUp` handles native step-up. |
| Run-up | A supported and clear approach segment is validated before a longer jump. | Run in the launch direction, then request Jump. |
| Jump | A bounded vanilla-character jump envelope is swept against the player hitbox and landing surface. | Real Jump key; the controller holds it through the validated ascent and releases only at the observed apex (or a 900 ms safety timeout). It never shortens a jump merely because the player crossed the destination height. |
| Fall | A collision-free falling envelope must end on a stable landing surface and remain within the base safe-drop budget. | Horizontal steering; gravity and landing belong to Terraria. |
| Platform drop-through | Only a route edge originating on a one-way platform uses this primitive. | Brief Down without Jump pulse, then release both keys. |
| Rope climb | Consecutive rope nodes and the rope tile itself must connect the climb; the entire player-sized corridor is swept for solid blocks, closed doors and lava when entering, leaving or traversing the rope. | Up / Down while the genuine client overlaps the rope. |

The bare-character jump profile uses Terraria's default `jumpSpeed=5.01`, `jumpDuration=15`, and `gravity=0.4`. This gives a maximum vertical reach of about 98.07 pixels (6.12 tiles), so seven full tiles are correctly rejected without mobility equipment. The trajectory validator models the 16-tick held-speed phase and the gravity-driven deceleration phase, then the fall to the landing height. Candidate graph edges are limited to 176 pixels, while the swept flight check uses a conservative 2.5 px/tick horizontal speed. Longer jumps include a 48-pixel supported run-up; the manager does not advance from that waypoint just because the character is nearby. It requires grounded telemetry, the launch window, and at least 2.5 px/tick of real horizontal velocity in the planned direction. Shorter jumps can be launched without a separate run-up when the validated arc permits it. Falling uses vanilla gravity (0.4 px/tick²) and the 10 px/tick terminal-speed cap. Planned drops are capped at 320 pixels (20 tile-heights), leaving a margin below the vanilla 25-tile safe-fall threshold for a naked character; intermediate platforms create separate drop-through segments. These are conservative route-search bounds, **not a claim that a particular jump is guaranteed by the game**. The client executes the jump and its live telemetry is authoritative. Stage 2 adds a common tactical-recovery policy to the production manager and the genuine-engine test runner; it never replaces the game's movement or physics.

## Runtime route following

The manager consumes the route using the genuine client's live center position, feet position, horizontal velocity and vertical velocity. Waypoints are advanced only after the observed player-sized pose enters the waypoint tolerance. A run-up waypoint is not considered reached until the character is grounded, in the take-off window, and moving at least 2.5 px/tick in the planned direction. Jump, fall and drop-through waypoints are not consumed until the client reports a grounded landing; climbing waypoints require measured vertical progress.

Long goals are split into bounded 96-tile planning segments. For an intermediate segment, the planner may finish at a reachable surface within a 32-tile horizontal and 12-tile vertical detour envelope around the segment anchor, rather than requiring the exact point on the straight line to the distant goal. The original destination remains unchanged; at the reached intermediate surface the manager immediately captures the new client pose and plans the next segment, without teleporting or synthesizing a landing. Horizontal steering uses measured velocity to add a braking margin; jump input is sent only for an explicit graph Jump edge and is held through the validated ascent until the measured apex. Drop-through sends a brief Down-only pulse and then releases both keys. All inputs are time-limited by the adapter; when an order becomes idle, blocked or expired the manager releases its managed keys.

Teleport, respawn, reconnect gaps and large client-position discontinuities invalidate old waypoints; the manager releases jump/drop-through state and rebuilds from the newly observed client pose. Ordinary fall and knockback movement are allowed a generous vanilla envelope so they do not trigger false resets.

A missing route is retried at most three times; a route that makes no physical progress is replanned up to four times. When either budget is exhausted the manager releases movement keys and reports the order as blocked. The needs planner then skips that target and its nearby resource area for one minute, filtering blocked candidates before the per-tick search cap, so a wall or unreachable tree does not hide the next reachable resource.

## Stage 2: Tactical recovery

The live controller classifies recovery from consecutive post-physics observations. A recovery action is never selected from a synthetic prediction:

- **Unexpected support loss:** a previously grounded player becomes airborne while the active route edge does not require that transition. The controller immediately replans from the current client coordinates and velocities. Planned Jump, Fall, DropThrough and Climb edges, plus a lower Walk waypoint that deliberately clears support, suppress this event.
- **Failed jump takeoff:** a Jump waypoint is still active, the real Jump key remains held, the player is still grounded, and no airborne transition has been observed after 450 ms. The controller clears stale jump memory, imposes a 450 ms retry cooldown and replans from the current pose.
- **Unexpected jump landing:** only after an actual airborne phase, a grounded sample outside the planned landing envelope (horizontal or vertical) is treated as a failed landing. A landing inside the envelope is consumed normally.
- **Stalled waypoint:** no new best distance to the active waypoint for 2.6 seconds. A full adapter input block, idle/expired order, route completion or pose discontinuity invalidates the prior grounded sample, so paused UI time cannot create a false recovery.

Recovery attempts are bounded per route episode. The manager hashes the ordered movement edges, waypoint coordinates and goal identity. Revisiting a previously failed route signature escalates immediately instead of cycling A→B→A. At most four distinct recovery replans are allowed before escalation. Small movements can refresh the no-progress watchdog, but they do **not** reset the recovery budget; only a waypoint confirmed by the player's real pose does. A successful milestone therefore starts a new bounded recovery episode.

After escalation, the controller makes at most one return attempt to the last verified safe surface using SurfaceNavigator and the current live pose. If that route is unavailable or the recovery route itself fails, the order becomes blocked and managed keys are released. The cause, attempt number, route signature and observed pose/velocity are written to the genuine-client log. Neither recovery path writes player position or velocity, teleports, forces a jump while airborne, nor changes vanilla physics.

The engine runner uses the same cause classifier. Its M069 fixture removes real supporting tiles after a flat route has already been planned, then requires a recorded UnexpectedSupportLoss, a genuine Player.Update fall, a replan from the resulting live pose and arrival at the destination. M070 inserts a real two-block wall into an already planned straight Walk route; it requires the 2.6-second no-progress watchdog to record StalledWaypoint, replan a route containing a genuine Jump edge from the live pose and finish the trip. The report records whether the recovery route contained a Jump edge. Steering tests additionally cover failed takeoff timing, unexpected landing envelopes, expected support-loss suppression, input-block suppression, the 2.6-second watchdog and repeated-route escalation.

## Navigation memory and exploration

The controller records a landing only after live telemetry confirms that a waypoint was reached. Grounded, successful Walk/Jump/Fall/DropThrough waypoints also update the last verified safe surface. If normal route recovery exhausts its budget, the controller makes one bounded attempt to return to that surface through the same collision-checked planner; it does not teleport or steer blindly. If no verified safe surface exists or that route is unavailable, the order is reported blocked and movement keys are released. Failed jump/fall/drop landings and stalled waypoints are recorded separately from successful ones. Memory is scoped to the bot and world name/dimensions, persisted atomically, bounded in size, and flushed during plugin shutdown. Recently failed landing surfaces receive a temporary bounded route-cost penalty; successful use reduces that penalty and earns a small preference. Memory never turns a wall, lava tile, missing support, or unsafe trajectory into a valid edge.

Exploration uses a deterministic frontier list around the current pose, in both horizontal directions and across several height bands. Candidate scoring deprioritizes recently attempted, failed, and visited coordinates. Each candidate must still pass the production surface planner before an explore order is issued. Unreachable candidates are remembered as attempts, and completed explore destinations are marked visited so the next decision can choose a different sector.

## Changing terrain during a trip

Each surface plan stores a fingerprint of the exact captured tile region, including active/actuated/solid state, platform/rope/door flags, slope/half-block shape and liquid level/type. While a route is active, the manager rechecks that same region at a bounded two-second interval. If a navigation-relevant tile changed, it discards stale waypoints and plans again from the genuine client's latest position and velocity. Decorative metadata does not churn the route. Long journeys still move to the next bounded segment and capture a new region from the observed pose.

Gather range uses the same seven-tile axis-aligned range as the action controller. A gather route ends at any reachable, grounded stance inside that range rather than requiring the character to stand beside the resource's tile.

## Verification boundary

The former isolated harness used shadow Terraria types and procedurally assembled synthetic maps. It has been removed because it could only test the planner's internal geometry assumptions; it could not establish vanilla movement, collision, jump reach, fall behavior or rope/platform physics. Its results must not be treated as mobility-engine coverage.

The replacement steering unit suite checks only the pure input-decision layer. It does not test this surface graph. The required vanilla-engine scenario catalogue is maintained in `tests/MOBILITY_TEST_MATRIX.md`; the runner now contains 68 unique end-to-end cases (66 baseline mobility scenarios plus M069 support-loss recovery and M070 stalled-waypoint recovery). Each case is not marked PASS until the headless runner executes the exact Terraria 1.4.6.2 movement/update and collision methods against genuine game objects and records observed player positions/velocities.

Fall/drop-through validation stores the player's foot position and grounded state on both sides of every genuine `Player.Update` call. It separately counts real support-loss transitions, Down-only platform-drop transitions, the corresponding grounded landings and the maximum consecutive drop-input pulse. The current catalogue includes mirrored ledge exits, lower and narrow platform landings, multiple platform layers, momentum in both directions, the 20-tile safe-drop boundary and a 21-tile rejected drop. The test report includes the takeoff/landing ticks and the measured drop pulse; a planner-only route or a final position without the required motion sequence is not sufficient for PASS.

The base profile remains a naked character: no hooks, mounts, wings, rocket boots, mobility accessories, buffs or potions. Closed doors remain blockers; swimming and fluid-specific movement are outside the current planner profile. These are scope restrictions, not claims that the underlying Terraria mechanics have been tested.
