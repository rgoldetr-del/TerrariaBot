# Bare-character navigation

The live movement path uses a **surface graph**, not the former tile-center movement A*. The old tile search remains only for selecting candidate exploration destinations; it is no longer used to execute `goto`, `explore`, `gather`, `mine`, or combat approach routes.

## Ownership and invariants

- The genuine Terraria desktop client is the only movement and physics runtime.
- The plugin reads the client's post-physics position and velocity telemetry (`x/y/vx/vy`) and sends real key states through ClientAdapter.
- TShock remains authoritative for the loaded tile map, NPCs, inventory, and player/account state.
- No plugin or adapter code writes player position/velocity, teleports the body, or simulates collisions/gravity.
- The base movement profile assumes the ordinary character: no hook, mount, wings, rocket boots, mobility accessories, buffs, or potions.

## Navigation representation

`SurfaceNavigator` snapshots the route area from the server's loaded world and builds player-sized stance nodes over actual supporting surfaces. It records full blocks, half blocks, hammered slopes, one-way platforms, ropes, actuated tiles, closed doors, liquids, and lava. A stance is accepted only when the real player hitbox is clear and a stable support surface exists (rope nodes are the intentional exception).

The exact live player pose is inserted as the graph's start node. It is not rounded to a tile center or rejected merely because the body is marginally supported at an edge. Every candidate transition is swept through the captured tile geometry and checked against vanilla lava collision.

## Movement primitives

| Primitive | Planning rule | Client input |
|---|---|---|
| Walk | Continuous supported, collision-free surface corridor; slopes and half blocks contribute their real support height. | Left / Right with braking distance. |
| Run-up | A supported and clear approach segment is validated before a longer jump. | Run in the launch direction, then request Jump. |
| Jump | A bounded vanilla-character jump envelope is swept against the player hitbox and landing surface. | Real Jump key; the controller holds it during ascent when appropriate and releases on observed apex/target height. |
| Fall | A collision-free falling envelope must end on a stable landing surface and remain within the base safe-drop budget. | Horizontal steering; gravity and landing belong to Terraria. |
| Platform drop-through | Only a route edge originating on a one-way platform uses this primitive. | Brief Down + Jump pulse, then release both keys. |
| Rope climb | Consecutive rope nodes and the rope tile itself must connect the climb. | Up / Down while the genuine client overlaps the rope. |

The current conservative planning envelope is 112 pixels upward (seven tile heights), 176 pixels between graph stances for a jump edge, and 320 pixels for a planned drop. These values are route-search bounds, **not a claim that a particular jump is guaranteed by the game**. The client executes the jump and its live telemetry is authoritative. If a movement primitive fails to make progress, the manager releases managed keys, replans from the observed pose, and retries within a bounded recovery budget.

## Runtime route following

The manager follows world-space surface waypoints (center X and foot Y), not tile coordinates. It advances waypoints only after the genuine client reaches the corresponding landing/stance tolerance. Long walking runs are collapsed; run-up, jump, fall, drop-through, and climb transitions remain explicit. Progress tracking uses observed displacement and route index; a stalled route is replanned from the actual current position.

Gather range uses the same seven-tile axis-aligned range as the action controller. A gather route ends at any reachable, grounded stance inside that range rather than requiring the character to stand beside the resource's tile.

## Verification boundary

The isolated .NET harness tests surface graph construction and route choice on synthetic maps: marginal edge support, ordinary walking, one-block jumps, run-up across a gap, a seven-tile rise, platform drop-through, rope climbing, and rejection of a full-height wall. The Windows CI job also builds ClientAdapter/ClientLauncher and runs their protocol tests.

Those checks do not launch Terraria or prove exact jump reachability, collision behavior, tick timing, or fall damage in a live 1.4.6.2 world. Those values still require the user's full in-game pass after the implementation and CI suite are complete. The route graph is deliberately conservative and never bypasses vanilla client physics to force a landing.
