# Scripted events and cinematic playback

Use `workbench_animation` for exact-name native scene control or a reusable object timeline. Use `capture_video` for continuous motion review. The preview runs in embedded Play with the managed Workbench profile adapter. Creation and retrieval work without Workbench.

## Record simulated motion

Use `workbench_animation_record` for object transforms. The resulting animation uses the existing TimelineKit player, export and preview. Use `capture_video` for reviewing motion visually. It does not create keyframes.

### Motion recorder panel

**Enter gameplay or Game Master in Workbench Play, then press F7.** The recorder stays hidden in the lobby, slot selection and other menus. Click **Recorder** when a pointer is available. Use the mouse in the open panel. Close it with **Close** or F7 to return to game controls. Closing leaves a recording or preview running.

The shortcut uses `RST_ToggleMotionStudio` in `Configs/System/chimeraInputCommon.conf`. Include its .meta file for a new config. If the file already exists, keep its .meta and merge the action and `GlobalContext` addition with `ActionRefs +{ ... }`. Remove any older `RST_StudioControls` block. Restart Workbench after changing input bindings. Focus the Play viewport. The `studio` status reports whether the panel is available, F7 presses, and whether the on-foot forward and look actions are active.

#### Set up a world once

MotionLab is ready. For another test world, add the contents of the recorder export to your addon and reload scripts. Place one `Prefabs/Logic/MotionRecorder.et` from TimelineKit and name it `MotionRecorder`, or give one GenericEntity that name and add `RST_MotionRecorderComponent`. Leave **Auto Record** off and the Workbench studio enabled. Vehicles and props need no recorder component. Use a single copy of the shared player. Keep the authoring scripts, UI and recorder entity out of release missions.

#### Capture

In local Workbench Play, **Protect Driver** is on by default. It turns off damage for the driver or pilot while recording and releases that protection on departure, Stop, Cancel or teardown. A replacement driver gets the same protection. Existing invulnerability is preserved. Passengers and the vehicle keep their normal damage settings. This runs on the authority. A client-only recorder cannot grant protection on a remote server.

Long manual sessions keep recording across separate files of about ten minutes each. A large number of seat changes can also start a new part. The next part begins with the last pose of the previous one. Stop saves the final part. Earlier parts remain in **Saved takes**.

Use the arrows next to **Source**, **Start** and **Limit**. **Until stopped** is the default. Choose a time only if you want an automatic stop.

| Source | What to do |
| --- | --- |
| My vehicle | Enter a car or helicopter and click **Start recording**. If you’re on foot, the recorder waits for you to enter. Choose **First motion** to skip stationary time or **Immediately** to capture startup. |
| Aimed vehicle or prop | Look at a specific vehicle or model in the world before opening the menu. Click **Record object at crosshair**. The recorder keeps that object selected as you look away. This works for unnamed objects and AI vehicles. |
| Named target | Set **Target** on the recorder to the exact world entity name. That name appears as another source. Useful for an AI route or a subject you cannot see. |
| Drop crate or Drop boulder | Aim at a clear surface, choose **Drop height** and click **Drop at crosshair and record**. A temporary physics object appears above that point. It can hit other objects and is removed at the end. |
| Copy prop | Sample a model at the crosshair, then aim somewhere else to drop a copy. |
| Drop metal barrel, wooden pallet, chair or another preset | Choose an entry configured on the recorder in Workbench. Each has its own physics settings. |

Click **Stop & save** on the compact bar with a free cursor, or reopen the panel with F7 and click **Stop and save**. Exiting, changing seats, dying or respawning leaves the recorder on the original vehicle. If the vehicle itself disappears, **Subject gone** means Stop can save the available frames. **Cancel waiting** disarms before the first frame. Check for **Take saved**. Recording again creates a separate file.

#### Customize a drop

**Save a reusable prop in Workbench**

1. Stop Play. In World Editor select **MotionRecorder** and expand **RST_MotionRecorderComponent → Prop drops → Drop Props**. Use **+** for a new entry or edit an example on the world instance.
2. Give it a short name and pick a **Model** in the thumbnail picker. Choose an installed `.xob` model or a `.et` prop prefab with a root mesh. Only the root model is used. Attached pieces, scripts, material overrides and inventory are left out. Use **Aimed vehicle or prop** to record an existing object in motion.
3. Set **Mass** in kilograms and **Shape**. Start with **Box** for most props, **Sphere** for round props, or **Embedded** for models with suitable dynamic collision. **Surface** sets the contact material for Box or Sphere. The fallback is stone. These settings affect capture. Playback uses the recorded motion and its own collision settings.
4. Optionally set **Angles** in yaw, pitch and roll degrees, **Velocity** in world metres per second and **Spin** in radians per second. Y is up. Save the world and start Play.
5. Aim at a clear landing spot. Press **F7** in gameplay or Game Master, choose **Drop** followed by your prop's name with the **Source** arrows, set **Drop height** and click **Drop at crosshair and record**. Use **Stop and save** to finish.

**Copy a model in Play**

Aim at a prop, press **F7**, choose **Copy prop** and click **Copy model at crosshair**. The panel closes. Aim at the landing spot and reopen F7. The copied model is already selected. Choose the height and start the drop. This copies the model and its orientation at standard size. The original stays in place. A new copy replaces the previous temporary choice. To keep it for other sessions, add it to **Drop Props** in Workbench.

#### Vehicle impact audio

New vehicle takes with the base game impact component use RST4. The recorder listens for the game's front, side, roof and underside impact sounds. It keeps the strongest event between samples, with its surface, change in momentum and position relative to the vehicle. During playback the replica plays its own spatial sound. This works with playback collision off. Leave **Sound** enabled on the mission component. Scrubbing and late joins skip earlier impacts.

For older vehicle takes and hard stops without a native sound event, the player can estimate an impact from an abrupt, sustained loss of speed. Estimates can miss glancing hits, light bumps and contacts very close to the ends of a cut. A visual-only mesh has no vehicle sound component. Crash audio does not recreate damage, deformation or separate rotor strikes.

Check `impacts` during capture, `impactFrames` in the import result (milliseconds) and `impactSounds` and `impactFailures` during Studio preview. Check from near the path. Distance and the game's audio mix affect audibility.

#### Watch and trim

1. The newest take is selected after capture. **Play** starts it and **Pause** freezes it. **Replay** starts at the in point. **Stop** removes the preview and rewinds. No file import is needed.
2. Choose another saved recording with the **Take** arrows or return to **Latest**. To put a preview closer, look at a clear spot before opening the menu, then change **Preview** to **At crosshair**. This shifts the route horizontally and preserves its initial height above terrain. Preview copies have collision disabled. The original subject stays where it was.
3. Click or drag the time bar to seek. Use **−1 fr** and **+1 fr** to step one captured frame. **Set in** and **Set out** keep the range between those frames. **Reset** restores the full range. The yellow segment shows what will be saved.
4. Click **Save cut** to create a new recording and select it. The original remains available. Save the cut before switching takes or starting another recording. Changing takes discards unsaved trim marks.

The panel is for embedded Workbench Play. Aimed sources and physics drops require the simulation host. Use the center of a live 3D view, including a Game Master camera in a compatible test world. The lobby map is not a 3D picking surface. This is not a standalone Game Master extension.

#### MCP shortcuts

`workbench_animation_record` accepts `action="export"` for the studio folder, `action="takes"` for the 30 newest recordings, and `action="import", file="latest"` for a clip with an automatic name. Choose the exact returned `$profile:` filename when several takes exist. These shortcuts use the profile beside the configured Workbench logs. Use an absolute take path for another profile. Import reports the origin, retained keys and capture gaps.

Use `action="studio"` with the Workbench process ID and `command="status"` to inspect the selected take and preview. Use `latest`, `take` (value 0 is newest), `seek`, `in`, `out`, `save`, `reset`, `replay`, `pause` and `stop` for the panel workflow. Time values are milliseconds from the original take start and snap to recorded frames. **Record** and **Play** are toggles. Check state before retrying. For automation prefer the explicit start, finish and drop operations below. Use the saved cut’s selected path when importing for a mission.

### Automatic recording and direct commands

1. Work in a test world. Put one copy of `RST_MotionRecorderComponent.c` under Scripts/Game. The MCP action `export` returns this source file. Add the component to a GenericEntity named `MotionRecorder`. In TimelineKit, you can place `Prefabs/Logic/MotionRecorder.et` and give it that name. It has no GC Lobby dependency.
2. For automatic capture on Play, enable **Auto Record**, keep **Target** at `@vehicle`, enable **Wait For Motion**, and set **Seconds** and **Fps**. Start the game, enter a vehicle and drive. The component observes the local occupied vehicle, including a passenger's view. Set Seconds to zero for manual stop or choose a positive duration for automatic saving. For an AI driver, set Target to the exact world name of its vehicle and let the AI drive normally. Named targets record on the server. Use a private authoring world. Each participating local client with @vehicle enabled can write its own take.
3. For interactive recording, leave Auto Record off. Use embedded Play with the installed runtime adapter. Call the tool with `{"action":"start","processId":1234,"target":"@vehicle","durationMs":30000,"fps":60}`, replacing the PID. Use the same processId and optional recorder name for `status`, `finish` and `cancel`. Check the returned recorder state, including after any uncertain call.
4. Wait for `saved` or explicitly finish before stopping Play. The log and status identify a file such as `$profile:RST_Motion_1797261650_0.txt` on the recording machine. The default Workbench directory is `Documents/My Games/ArmaReforgerWorkbench/profile`. Use the game or server profile for standalone captures. Keep the raw file.

The MCP default is `durationMs=0`, which waits for `finish`. Timed captures arm for up to five minutes and sample for 0.1 to 120 seconds. Both modes sample at up to 120 Hz, subject to actual frame rate. A stationary subject must move about 2.5 cm or rotate about half a degree when waiting is enabled. A vehicle settling at spawn can trigger this. Arm after settling for a precise start. The clock uses actual game milliseconds. A new target cannot take over a running recording. If the subject is removed, the last valid sample is retained until Stop or the selected timer. At least two samples are required. A failed file open leaves the take available for another finish attempt. Cancel discards the current unsaved take.

### Drop a prop

MCP can set `action="studio", command="sources"` to list the current choices. Use `command="source"` with the returned index as `value`. Source 4 uses the first Record click to copy and the next to drop. Source 5 onward depends on the Workbench list. For a one-off drop pass a GUID-qualified `.xob` or `.et` prop to `action="drop"` in the `mesh` argument. No preset is required.

Use an empty area in embedded Play. This action creates a real dynamic body that can collide with other objects. Only that temporary body is removed after recording. The following example uses the Arland test road. Change the world position for your map.

```json
{
  "action": "drop", "processId": 1234,
  "mesh": "{41C0A899269E25F8}Assets/Rocks/Granite/GraniteBoulder_01.xob",
  "shape": "box", "position": [1468,39,1147], "angles": [24,10,20],
  "velocity": [0,0,-3], "spin": [1,0.5,-0.3], "mass": 250,
  "fps": 60, "durationMs": 5500
}
```

Units are metres, yaw/pitch/roll degrees, m/s, radians/s and kg. The default `mesh` uses embedded geometry and remaps static layers to dynamic. Some scenery meshes pass through terrain even with the correct layer. Check the trajectory. The fitted `box` uses local bounds. The `sphere` uses half the shortest dimension as its radius. Both proxies use the game's stone material. Check for clipping at rest. The proxy only determines motion during capture. Playback collision still uses the chosen visual mesh and clip settings.

### Turn a take into an event

```json
{
  "action": "import", "file": "C:/Takes/RST_Motion_1797261650_0.txt",
  "name": "S105Roll", "positionTolerance": 0.01, "angleTolerance": 0.5,
  "collision": "both"
}
```

Use the actual absolute file path. Supply a GUID-qualified `mesh` override for an entity without a usable root mesh. The response contains `animation.clip`, `animation.config`, `animation.configMeta` and the world-space `origin` of the first selected frame. Pass the clip ID and origin to `workbench_animation` with play or seek. For mission playback copy the config pair, place the existing timeline anchor at that origin with zero heading and choose the clip. Avoid overlaying the moving copy on the original object. Keep the recorder out of the release world.

Import selects samples inclusively using optional `fromMs` and `toMs`, rebases time to zero, unwraps rotations and retains the first and last pose. Reduction tests each original sample against time-based linear interpolation. Position error is Euclidean distance. Angle error is the sum of absolute unwrapped Euler differences. Uniform scale tolerance is 0.0001. Set either user tolerance to zero to keep every sample. Inspect effectiveFps, maxGapMs and gapWarning. Large sampling gaps and turns exceeding 180 degrees per sample cannot be reconstructed reliably. Trim or adjust tolerances for the 512-key clip limit. Vehicle clips support 48,000 encoded bytes and other clips support 30,000.

## Driver and passengers

Drive as usual with `@vehicle`. To include passengers from the beginning, have them sit down before the vehicle moves. A named vehicle also records the occupants it can see, including AI. RST3 and RST4 takes store the seated character prefab, compartment name and occupied time range. Reforger assigns different runtime IDs to different copies of a car, so the recorder distinguishes identically named seats by their zero-based order. No player names or player IDs are stored.

Import preserves these intervals, even when trimming. Look at `crew` in the import result or edit **Crew** in the vehicle track. For example, the front passenger in the S105 test occupies the seat from 1586 ms until just before 5101 ms.

```json
{
"crew": [
  {"seat":"PilotCompartment","character":"{E45F1E163F5CA080}Prefabs/Characters/Factions/BLUFOR/US_Army/Character_US_SL.et"},
  {"seat":"Passenger_r01","character":"{11EB9A0D2A5899EA}Prefabs/Characters/Factions/CIV/GenericCivilians/Character_CIV_DenimJacket_1.et","fromMs":1586,"untilMs":5101}
]
}
```

Use the vehicle's exact compartment name. Optional `index` defaults to 0, `fromMs` to 0 and `untilMs` to -1, which keeps the rider through the final pose. A handoff can use the same end and start time. Avoid overlaps. The limit is 128 intervals per clip. An explicit mesh import discards the vehicle and crew. RST1 and RST2 have no seat history. You can assign crew manually in the clip or resource.

Playback creates local character copies in the replica’s native seats with AI disabled. Keep all referenced addons available on clients. Characters use their prefab appearance. Custom gear, face overrides, gestures and getting in or out on foot are outside the recording. Occupants appear and disappear at the captured seat changes. With `@vehicle`, leaving the vehicle ends the current seat interval. The same vehicle continues to be sampled, including later occupants. Check `occupants` after seating finishes, since the engine can take several frames to confirm entry. Stop the clip to remove the replicas.

## Starting with the engine running

Use **Engine → Recorded or on** for full vehicle recordings. The first selected sample determines whether the engine starts running, including after a trim. The same rule applies on resume after a silent seek. A recorded off state remains off until a running sample. **Force on** and **Force off** override this behavior. A pose-only take has no ignition history and defaults to on. A paused or finished clip stops its engine.

For a car the native cinematic start skips the ignition delay. Reforger supplies idle RPM, then the simulated transmission, throttle and wheel contact determine revs. It does not expose an exact engine RPM setter. For a helicopter the player checks height over terrain at the current pose because native altitude can be stale on spawn. An already-spinning airborne take uses the native airborne start. A stationary rotor at startup can spool up normally. Use a live pass to check `engineOn`, `rotors`, `rpm`, `secondRotorRpm` and `spinningRotors`. A frozen pose cannot verify blade movement.

## Complete vehicle playback

Install the updated RST_TimelinePlayer.c, RST_TimelineClip.c and RST_MotionRecorderComponent.c together. A vehicle track uses a GUID-qualified .et in **Vehicle**. Leave Mesh empty. Engine has three modes. Auto follows recorded engine state and defaults to running on older clips. Force on and Force off override it during live playback. Pause, silent seek, the waiting pose and completion turn the engine off. The replica is local and seats are disabled. Keep playable vehicles separate.

RST2, RST3 and RST4 takes identify the actual prefab, including the authored livery and parts. Car samples include engine state, RPM, throttle, steering, brake, gear, clutch and handbrake. Helicopter samples include engine state and main rotor RPM. The helicopter throttle command follows the engine state because its native simulation has no throttle getter. The game simulates running gear, rotor motion, sound and particle effects. RPM is a recorded reference used during key reduction. The vehicle's native systems determine actual RPM and surface effects. The recording stores impact events and uses the vehicle’s own sounds at playback. Vehicle damage and customizations made after spawning are outside the take.

For an RST1 recording whose source prefab is known, provide `vehicle` on import. The player estimates driving inputs from motion. An explicit `mesh` selects the legacy appearance without simulation. Existing mesh-only clips remain unchanged. Example for the beige MotionLab car:

```json
{
  "action": "import",
  "file": "C:/Takes/RST_Motion_1797263035_0.txt",
  "name": "S105BeigeDrive",
  "vehicle": "{54C3CC22DEBD57BE}Prefabs/Vehicles/Wheeled/S105/S105_beige.et",
  "engine": "on",
  "collision": "off"
}
```

Use the actual take path. During playback the replica follows a physics target 40 ms ahead. This lets the native simulation interpolate between updates instead of forcing a transform every frame. A live vehicle can deviate from the recorded path, especially under load, at impacts or on different terrain. Seek positions and reduction errors describe the keyframes. Measure live movement separately. Native prefab scripts and child components can still run. Test in an isolated world and use collision off for visual review. Keep players clear of the path, especially with moving collision enabled. Verify the chosen prefab in multiplayer before use.

## Which player

| Need | Mechanism | Limits |
| --- | --- | --- |
| Existing authored movie, camera, audio, FX or Scenario Framework sequence | Pass the CinematicEntity name as `scene` | Calls the native scene, including its authored side effects. No public arbitrary-time seek or runtime key editor in the inspected interface. |
| Skeletal clip on a compatible model | Base AnimationPlayerComponent and its .anm resource | Requires an appropriate component, mesh and animation. This tool does not author bone animation. |
| Custom moving props, staggered events, exact frame review | Create a clip with transform tracks and named cues | Scripted movement with configurable collision during playback and at settlement. Mission code owns multiplayer authority. |

### Evidence and design

Inspected Workbench 1.9.0.42 and PAK revision `8949f46a3d58410488a14e50c4ade9f5`. Read paths below relative to `game/core/data.pak/scripts/` for generated engine declarations and `game/data/data007.pak/scripts/Game/` for game code. Native declarations establish callable signatures. The installed search excludes binary world content and cannot identify every authoring format or inherited override.

- `GameLib/generated/Entities/CinematicEntity.c` lines 16–30 exposes Play, Pause, Stop, IsPlaying, Isfinished, loop controls, one finish callback and camera functions. The adapter observes status without replacing the callback or forcing camera/loop changes. Inactive cannot distinguish paused from stopped. Inspect state after dispatch. Stopping a native scene does not unwind its events.
- [Bohemia’s cinematic tutorial layer](https://github.com/BohemiaInteractive/Arma-Reforger-Samples/blob/main/SampleMod_CinematicTutorial/Scenes/Cinematic_Tutorial_default.layer) stores a scene and its tracks in a world layer. Its nested camera channels, animation flag and script event keyframes show distinct functions. `GameLib/generated/Components/AnimationPlayerComponent.c` lines 16–34 prepares an animation resource, start time, speed and loop. A single animation resource is not a general world event.
- `Cinematics/GeneralCinematicTrack.c` lines 16–68 parses the part of the name before the first underscore, reserves player, resolves the target again on apply, sets scale, orientation and world translation, then updates the entity. `SCR_CinematicTrackBase.c` lines 11–37 also contains a split-name helper. The custom player binds exact names once and uses one composed world transform. `PhysicsCinematicTrack.c` lines 10–42 changes velocities on a physics body. Such impulses cannot be scrubbed by simply seeking a clock.
- `ScenarioFramework/Actions/SCR_ScenarioFrameworkActionPlayCinematic.c` lines 8–20 looks up a named scene and plays it. `SCR_ScenarioFrameworkActionOnCinematicFinished.c` lines 11–36 registers completion actions. `Cinematics/ScenarioFrameworkActionCinematicTrack.c` lines 10–31 resolves the scene component and activates an action by name. These are integration precedents, not evidence of synchronized playback for every peer.
- `game/data/data007.pak/Prefabs/Rocks/Granite/Granite_Boulder_01.et` lines 1–15 references Rock_Base.et and a static rigid body. `Components/SCR_MultiPartDeployableItemComponent.c` lines 693–718 shows a local preview by spawning a GenericEntity and assigning a VObject. `Core/generated/Entities/IEntity.c` lines 388–404 documents world bounds and visual object ownership. This is how a mesh preview avoids moving the static collider.
- `Core/generated/World/BaseWorld.c` lines 257–263 supplies the world clock in milliseconds and the frame number. `game.c` lines 211–215 provides the game queue. `Core/generated/System/ScriptModule.c` lines 57–63 exposes compilation under a parent script module, used to check the generated player and factory together without running them.

## Author and review

Use a unique clip name per exported factory. This input uses a mesh resource already installed with the game. No asset is copied.

```json
{
  "action": "create",
  "spec": {
    "name": "Drop",
    "tracks": [
      {
        "target": "Stone_01",
        "mesh": "{41C0A899269E25F8}Assets/Rocks/Granite/GraniteBoulder_01.xob",
        "keys": [
          {"ms": 0, "p": [0, 5, 2], "ease": "in"},
          {"ms": 1000, "p": [0, 0, 0], "r": [0, 180, 0], "ease": "out"},
          {"ms": 1500, "p": [0, 0, -1], "r": [0, 230, 0]}
        ]
      }
    ],
    "cues": [{"ms": 1000, "name": "Impact"}]
  }
}
```

The result includes the content ID, JSON path, shared player source, clip factory and duration. Outputs stay under the server data directory. Identical inputs reuse the clip. Export revisions use a separate source hash. Modified files are preserved. Use `read` with the ID to retrieve the spec, change only the keys that need work and call `create` again. Keep the earlier ID for comparisons.

- Keys are absolute integer milliseconds, strictly increasing per track. The longest track or last cue defines duration. Shorter tracks hold their first and last poses outside the keyed interval. A late first key delays motion, not visibility.
- Each key defines a complete pose. Position is metres, Y up, with optional additive world origin at playback. Rotation is unwrapped yaw, pitch, roll in degrees, default zero. Scale defaults to 1. Use continuous angles such as 350 to 370 for a short turn. Returned equivalent Euler angles can wrap. Outgoing curves are linear, quadratic in or out, smoothstep or hold.
- With a mesh the target is a label. Without a mesh it is an exact, unique world entity name. Use unparented visual props without physics or replication. Avoid targets controlled by other systems. Bind failure releases acquired targets. Stop restores named transforms and removes spawned meshes and any owned physics bodies. Finish retains the pose for inspection.
- Names use 1–64 ASCII letters, digits or underscores, starting with a letter. Limits are 32 tracks, 512 total keys, 64 ordered cues, one hour, 30,000 encoded record bytes. Cue-only clips are allowed. No user script text is accepted.
- All live calls below use the current processId. Use `check` with clip to compile the generated pair under the Game module. This verifies compilation only. Use `play` with clip and optional origin or start silently with `seek`, clip, origin and ms. `status` returns the active session, actual transforms, time, cue cursor, camera and world. Only one preview owns the world at a time. Use its session for pause, resume, seek, replay and stop. A world change, reload or stop invalidates it. On uncertainty, observe status before doing anything else.
- For a static pose use a screenshot. For a few specific instants `workbench_animation_review` takes processId, session, windowId and times. It seeks silently and returns 1–6 PNGs. Terrain height samples the pivot X/Z. The lower bound is an axis-aligned box, not the mesh contact point.
- For the entire motion use [video capture](window-capture.md) with animationSession. Inspect the MP4 and the offline review page. Compare key times and adjacent frames around contact, look for penetrations or implausible velocity changes and check the last pose. Refine the spec and record again only if the motion needs reassessment. Replay in real time to verify cue count and ordering. Silent scrub and render deliberately skip cue delivery.
- For native scenes use only processId, scene and action status, play, pause or stop. These actions address authored scenes independently of the preview player. Use live recording for native playback.

## Collision modes

Use `collision` at clip level or override it on each spawned mesh track. New meshes default to `"both"`. Choose `"moving"` for collision only before the final frame, `"settled"` for static collision only at the end, or `"off"` for visuals only. Named world entities stay visual. Legacy track solidAtEnd true selects settled and false selects off. Replace that field to opt into a new mode. Previously saved clip IDs retain their original behavior.

A moving track reuses a movable body in SimulationState.COLLISION and drives its pose from keys. The final pose (including a silent end seek) swaps it for a static body or removes it. Inspect `solid` and `body` in preview poses. Seeking changes collision even when effects are muted. Use off for a purely visual review. Check embedded mesh geometry, trace character and vehicle layers during motion and after settlement, and leave room for the full path. This does not model momentum, impact damage or automatic AI rerouting. On a dedicated server run the same timed motion when any track has moving collision. If only settled collision is needed, bind and seek once at the deadline. Reconstruct late joins from the replicated start timestamp.

Keep audio tails short by setting each cue's lifetimeMs to clip duration plus desired tail minus cue time.

## Particle and sound cues

### Vary effects reproducibly

Use a seeded pattern in a create spec. A trackless clip can carry effects, clock markers or both. The same pattern can be added alongside recorded tracks. Each choice is a full effect object, including optional sound and event. Offsets use the clip origin or the named target. Keep the number of simultaneous effects low and inspect them in real time.

```json
{
  "name": "SignalDemo",
  "tracks": [],
  "cues": [
    {
      "ms": 0,
      "name": "Ready"
    },
    {
      "ms": 3200,
      "name": "Clear"
    }
  ],
  "patterns": [
    {
      "name": "Puff",
      "seed": 77,
      "startMs": 350,
      "count": 4,
      "minGapMs": 400,
      "maxGapMs": 740,
      "choices": [
        {
          "p": [
            0,
            0,
            0
          ],
          "particle": "{2647741E60BE9355}Particles/Enviroment/Hit_dirt_enter_01.ptc",
          "size": 1,
          "lifetimeMs": 820
        },
        {
          "p": [
            -1,
            0,
            1
          ],
          "particle": "{2647741E60BE9355}Particles/Enviroment/Hit_dirt_enter_01.ptc",
          "size": 1.2,
          "lifetimeMs": 820
        },
        {
          "p": [
            2,
            0,
            1
          ],
          "particle": "{2647741E60BE9355}Particles/Enviroment/Hit_dirt_enter_01.ptc",
          "size": 1.4,
          "lifetimeMs": 820
        }
      ]
    }
  ]
}
```

The first effect occurs at startMs. Later gaps are chosen in the inclusive range. With multiple choices the same index cannot occur twice consecutively. Every occurrence carries the pattern name. Up to 16 patterns, 32 choices per pattern and 64 total cues are allowed. Give each pattern its own seed for independent variation. Explicit cues must remain ordered. Equal-time explicit cues come first, then pattern order. The compiler writes the expanded cues into the immutable clip and config. Store the original recipe separately to generate variations. Read returns the exact expanded list for inspection or editing. Duration ends at the last key or cue. Effect lifetime can extend beyond that time.

Add optional `fx` to a named cue. Use a GUID-qualified base-game `.ptc` for particles, a base-game `.acp` with its exact `event` for spatial audio, or both. Prefer stock sounds. Trace the ACP and event together in a vanilla prefab or script with PAK search. Verify both in Play before choosing custom assets. For example, the small brick destruction component pairs these resources.

```json
{
  "ms": 1350,
  "name": "FirstImpact",
  "fx": {
    "p": [
      0,
      -0.6,
      0
    ],
    "target": "Rock_01",
    "particle": "{B0D882F853DE2783}Particles/Enviroment/Building_Explosion_Smoke.ptc",
    "size": 0.2,
    "sound": "{53CB8C37D0722255}Sounds/Destruction/Buildings/Destruction_Buildings_Brick_Small.acp",
    "event": "SOUND_BUILDING_DESTRUCTION",
    "lifetimeMs": 5000
  }
}
```

`p` is a required world-axis offset in metres from the clip origin or the selected track at the cue. Omit target for stationary FX. Size scales particle size and velocity. Lifetime caps the one-shot in milliseconds. Use real-time Play to check particleStarts, soundStarts, effectFailures and liveParticles/liveSounds during the cue. Confirm placement visually. A handle alone does not prove audibility. Check audioOutputVolume alongside liveSounds. Report silent output separately and preserve user volume settings. Pause freezes motion only. Stop, seek and replay clear active effects. For a full FX pass use ordinary live video with durationMs. The MP4 is silent and frame-stepped renders suppress FX. For a smaller contact puff, use {2647741E60BE9355}Particles/Enviroment/Hit_dirt_enter_01.ptc from dirt.gamemat.

The reference pairing comes from `Prefabs/Structures/Core/Destruction/DestructibleBuildingComponent_Brick_Small.ct` and its inherited generic component. Check the acoustic fit for each scene. `AudioSystem.PlayEvent` uses a spatial transform and `ParticleEffectEntity.SpawnParticleEffect` uses world space. No microphone or desktop audio is captured.

Use size 0.01–10 (default 1) and lifetimeMs 1–60000 (default 8000). Playback samples one point per cue. Instances do not follow the target. Stop requests may leave a natural particle tail. Finished clips retain their final pose while tails expire. A failed effect increments effectFailures without interrupting motion. Dedicated servers skip local effects.

A missing collider produces `collision_failed` and releases the clip's owned props. Physics.CreateDynamic with collision-only simulation handles motion. Physics.CreateStatic handles the end pose. Both use embedded geometry and preserve the authored layers. Check the layer response on each target platform. A trace does not measure the cost of many simultaneous contacts.

## Configurable playback

The `create` result includes an editable native `RST_TimelineClip` resource as well as the original script export. Copy `player` and `definition` into Scripts/Game once. Copy `config` and `configMeta` as a pair under Configs/Timelines for each clip. Use `resource` in the owning addon's clip picker. Keep one definition of each script class and each resource GUID across loaded addons. For new clips no generated factory or new script class is required. The owning addon supplies its trigger and replication.

Load with `RST_TimelineClip.LoadClip(path)`. Create one `RST_ConfiguredPlayer` per run, validate `Configure(clip, collision, speed, yaw, particles, sound)`, then bind, seek, resume and stop with the ordinary player API. Collision 0 preserves track and clip choices, 1 selects both, 2 moving, 3 settled and 4 off. Speed ranges from 0.1 to 4. It retimes keys, cues and effect cutoffs. It does not change sound pitch. Integer millisecond keys must stay distinct after scaling. Yaw is in degrees. Each clip can contain 32 tracks, 512 ordered keys in total and 64 cues. For custom data fail closed when Configure returns false and log m_sProblem. Dispose of the failed player. Keep scene-specific settings and activation in the mission addon.

A config is an editable copy of that export. Changes in Workbench do not update the immutable MCP revision. For matching preview and game playback, update the JSON and select the newly exported resource. Confirm the saved resource database includes all new .conf and .et files. After adding these resources, restart Workbench and the game clients if GUID resolution fails.

For multiplayer object timelines, preserve the server revision and start timestamp on a relevant anchor. Revision zero stays idle. For positive elapsed time, subtract the authored delay, seek silently, and resume only while time remains. Never replay missed cues on join. Verify the initial pose and cue counters with a fresh client after settlement. Test joining mid-clip and before activation separately. Match the final character and vehicle collision layers, and distinguish cue delivery from an audible sound.

## Script factory handoff

Copy the generated RST_TimelinePlayer.c once and the chosen RST_Clip_*.c factories to an owning addon's scripts/Game module when integrating. Keep one revision per factory name and a consistent player version. No MCP server, profile adapter or Workbench classes are required by those files.

```c
protected ref RST_TimelinePlayer m_Event;

//------------------------------------------------------------------------------------------------
void StartEvent(vector origin)
{
	if (m_Event)
		return;

	m_Event = RST_Clip_Drop.Create();
	m_Event.m_OnCue.Insert(OnCue);
	if (!m_Event.Play(origin))
		ReleaseEvent();
}

//------------------------------------------------------------------------------------------------
void OnCue(string name, int scheduledMs)
{
	PrintFormat("Cue %1 at %2 ms", name, scheduledMs);
}

//------------------------------------------------------------------------------------------------
void ReleaseEvent()
{
	if (!m_Event)
		return;

	m_Event.m_OnCue.Remove(OnCue);
	m_Event.Stop();
	m_Event = null;
}
```

The owner keeps a strong reference, calls ReleaseEvent on teardown, and decides when to replay or remove settled props. Cues fire in order on a tick crossing their times, including ties and time zero. Resume after a silent seek delivers only later cues. Replay restarts the cue cursor. Use cue names as a boundary for mission-owned logic. The mission addon defines trigger authority, start time, join-in-progress behavior, collision and one-shot side effects separately. Never treat client visual cues as authoritative world changes.

## Validation

The live Arland test used origin [1468,31,1142], editor camera [1458,33,1141] looking at [1468,31,1142]. Two actors settled after 2980 ms. The 30 fps render produced 91 decoded frames including the terminal pose, no held frames and 182 pose records. A separate real-time recording returned 102 frames over 3.4 seconds. Additional checks covered silent seek, pause/resume, concurrent preview rejection, stale sessions, partial bind rollback, same-time cues, replay, cleanup and compilation of the two-file export. No positive test of an existing authored CinematicEntity or multiplayer synchronization is implied.
