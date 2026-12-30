# Bare-character navigation

The live movement path uses a **surface graph**, not the former tile-center movement A*. The old tile search remains only as a cheap candidate-reachability prefilter when `NeedsDriver` selects exploration, resource-gathering, or retreat destinations. It is never used to execute movement, generate live waypoints, or control the genuine client; `SurfaceNavigator` revalidates and plans every actual route for `goto`, `explore`, `gather`, `mine`, and combat approach.

## Ownership and invariants

- The genuine Terraria desktop client is the only movement and physics runtime.
- The plugin reads the client's post-physics position and velocity telemetry (`x/y/vx/vy`) and sends real key states through ClientAdapter.
- TShock remains authoritative for the loaded tile map, NPCs, inventory, and player/account state.
- No plugin or adapter code writes player position/velocity, teleports the body, or simulates collisions/gravity.
- The base movement profile assumes the ordinary character: no hook, mount, wings, rocket boots, mobility accessories, buffs, or potions.

## Navigation representation

`SurfaceNavigator` snapshots the route area from the server's loaded world and builds player-sized stance nodes over actual supporting surfaces. It records full blocks, half blocks, hammered slopes, one-way platforms, ropes, actuated tiles, closed doors, liquids, and lava. A stance is accepted only when the real player hitbox is clear and a stable support surface exists (rope nodes are the intentional exception).

The exact live player pose is inserted as the graph's start node. It is not rounded to a tile center or rejected merely because the body is marginally supported at an edge. Positive/negative vertical client velocity takes precedence over a residual tile-probe overlap when deciding whether the player is already airborne. An airborne start node cannot launch a Jump edge, even if the map probe still clips the floor; it must first reach a stable landing surface. Every candidate transition is swept through the captured tile geometry and checked against vanilla lava collision; the liquid probe also covers the feet below the body rectangle and respects partial liquid fill height.

## Movement primitives

| Primitive | Planning rule | Client input |
|---|---|---|
| Walk | Continuous supported, collision-free surface corridor; slopes and half blocks contribute their real support height. One-block step-up is accepted only if the swept hitbox remains clear and supported. | Left / Right with braking distance; Terraria's own `Collision.StepUp` handles native step-up. |
| Run-up | A supported and clear approach segment is validated before a longer jump. | Run in the launch direction, then request Jump. |
| Jump | A bounded vanilla-character jump envelope is swept against the player hitbox and landing surface. | Real Jump key; the controller holds it during ascent when appropriate and releases on observed apex/target height. |
| Fall | A collision-free falling envelope must end on a stable landing surface and remain within the base safe-drop budget. | Horizontal steering; gravity and landing belong to Terraria. |
| Platform drop-through | Only a route edge originating on a one-way platform uses this primitive. | Brief Down + Jump pulse, then release both keys. |
| Rope climb | Consecutive rope nodes and the rope tile itself must connect the climb. | Up / Down while the genuine client overlaps the rope. |

The bare-character jump profile uses Terraria's default `jumpSpeed=5.01`, `jumpDuration=15`, and `gravity=0.4`. This gives a maximum vertical reach of about 98.07 pixels (6.12 tiles), so seven full tiles are correctly rejected without mobility equipment. The trajectory validator models the 16-tick held-speed phase and the gravity-driven deceleration phase, then the fall to the landing height. Candidate graph edges are limited to 176 pixels, while the swept flight check uses a conservative 2.5 px/tick horizontal speed. Longer jumps include a 48-pixel supported run-up; the manager does not advance from that waypoint just because the character is nearby. It requires grounded telemetry, the launch window, and at least 2.5 px/tick of real horizontal velocity in the planned direction. Shorter jumps can be launched without a separate run-up when the validated arc permits it. Falling uses vanilla gravity (0.4 px/tick²) and the 10 px/tick terminal-speed cap. Planned drops are capped at 320 pixels (20 tile-heights), leaving a margin below the vanilla 25-tile safe-fall threshold for a naked character; intermediate platforms create separate drop-through segments. These are conservative route-search bounds, **not a claim that a particular jump is guaranteed by the game**. The client executes the jump and its live telemetry is authoritative. If a movement primitive fails to make progress, the manager releases managed keys, replans from the observed pose, and retries within a bounded recovery budget.

## Runtime route following

The manager follows world-space surface waypoints (center X and foot Y), not tile coordinates. It advances waypoints only after the genuine client reaches the corresponding landing/stance tolerance. Long walking runs are collapsed; run-up, jump, fall, drop-through, and climb transitions remain explicit. Walk edges rely on the client's native slope/step-up collision response and do not inject an extra reactive jump; Jump is sent only for a graph-planned jump edge. Long goals are split into bounded 96-tile planning segments and replanned from the client's new measured pose after each segment. Progress tracking uses observed displacement and route index; a stalled route is replanned from the actual current position.

Gather range uses the same seven-tile axis-aligned range as the action controller. A gather route ends at any reachable, grounded stance inside that range rather than requiring the character to stand beside the resource's tile.

## Verification boundary

The isolated .NET harness tests surface graph construction and route choice on synthetic maps: marginal edge support and airborne edge departure, ordinary walking, native step-up/jump over a one-block obstacle, run-up across a gap, a six-tile rise within the 6.12-tile base reach, plus rejection of a seven-tile rise, slopes in both orientations, platform drop-through including stacked platforms, continuous/broken rope, closed doors, actuated blocks, broad lava hazards, long-distance segment replanning, and rejection of a full-height wall. The Windows CI job also builds ClientAdapter/ClientLauncher and runs their protocol tests.

Those checks do not launch Terraria or prove exact jump reachability, collision behavior, tick timing, or fall damage in a live 1.4.6.2 world. Those values still require the user's full in-game pass after the implementation and CI suite are complete. The route graph is deliberately conservative and never bypasses vanilla client physics to force a landing.
