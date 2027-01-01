# From idea to tested mod

Use this for a new feature, a new addon or any gameplay change that several players see. A small fix needs only the parts it touches.

## 1. Settle the behavior

Write down in a few lines what the player does, what everyone else sees, and what must hold after death, reconnect and mission end. Decide which machine owns each piece of state. Ask only when the answer changes the design.

## 2. Find the owner of the behavior

The game usually has a system that already does most of it.

- `script_api(names=[...])` shows a class, its bases, derived types and the mods that change it. Add `members` to find a method anywhere in the chain. Without `names`, `members="proto TraceMove"` finds which class declares it. Use this instead of guessing names in text searches.
- `pak_resolve(resource)` shows a prefab, config or layout with all its parents merged and says which file supplied each value. Use `find` for one component or value.
- `pak_search_text` finds callers and real uses. Read two callers before relying on an unfamiliar method.
- The game ships manuals as script comments. Search the topic and read its section: `RplDocs.c` (replication), `WorldSystemsDocs.c`, `EventSystemDocs.c`, `InputManagerDocs.c`, `MenuManagerDocs.c`.

## 3. Choose the smallest extension point

Take the first one that fits:

1. A config or prefab value.
2. A child prefab, or an override of the original prefab when every instance must change.
3. A new component on the prefabs that need it.
4. A `modded class`, when existing code must behave differently. Call `super`, tag new members, and check `moddedIn` for other mods that change the same method.
5. A new world system or game mode component for behavior that belongs to no single entity.

To change a component that a prefab inherits, or replace it with your subclass, keep the component's inherited GUID: `MyDamageComponent "{inherited GUID}" { }`. With a new GUID it is added as a second component beside the first, which can break the entity.

Avoid copying a whole game file. The copy keeps old behavior after the next game update.

## 4. Design for multiplayer first

Gameplay state belongs to the authority, which is the server. Clients ask, the server decides, and everyone sees replicated results.

- The entity needs an `RplComponent`, including the root of a prefab whose children replicate.
- State: mark fields `[RplProp(onRplName: "Method")]`, change them on the authority and call `Replication.BumpMe()`. Nothing is sent without it. `Method` runs on proxies only, so call the same update yourself on the authority.
- Requests and events: `[RplRpc(channel, receiver)]` with `Rpc(Method, args)`.

| Called on | Receiver `Server` | Receiver `Owner` | Receiver `Broadcast` |
| --- | --- | --- | --- |
| Server | server | owning client, or server if it owns the item | all clients, not the server |
| Client that owns the item | server | itself | itself |
| Client that does not own it | **dropped** | **dropped** | itself |

A client therefore cannot send a request through a door, a vehicle it does not own or the game mode. Send it through something the player owns, such as a component on their player controller, and let the server find the target.

- Check every request on the server: distance, state, permission, cost. Never trust values from the client.
- Late joiners get replicated properties and `RplSave`/`RplLoad` data. They never get past RPCs, so anything lasting must be state.
- Sound, particles and UI run on clients. Skip them on a dedicated server.
- Entities placed in the world must exist identically on server and clients at load. Spawn runtime entities on the server only, from a prefab.

## 5. Write code that lasts

- Follow [scripting conventions](scripting-style.md). Set defaults through `[Attribute]` so designers can change them in the prefab.
- Editing a world also runs components. Skip gameplay when `GetGame().InPlayMode()` is false.
- Null-check every `FindComponent`, entity and player lookup at its use. Entities can be deleted between frames.
- Prefer events and timed calls to `EOnFrame`. If every frame is necessary, enable its event mask only while active and avoid searches inside it.
- Remove invoker handlers and queued calls in `OnDelete`, and clear static state between missions.
- Put player-facing text in the string table, never in code.

## 6. Check in this order

During editing, initiate [script checks](script-checks.md) after related saves. Preview eligible method bodies and validate structural changes with a full check or normal Workbench Reload. For final verification, use the following sequence.

1. `addon_check(addonDirectory)` for broken links, wrong GUIDs, unknown classes and missing labels. Run it after every resource change. Never invent a GUID: copy the full `{GUID}path` from an installed resource or from the file's own `.meta`.
2. Reload and fix compile errors.
3. Play in the editor for behavior, in the small [`MpTest` world](workbench-workflow.md#choose-the-test-world) unless the test needs another. Play and runtime calls return script errors; check them even when it looks right. For anything delayed, use `log_wait` instead of asking again.
4. For anything replicated, a dedicated server with two clients: one acts, the other watches. Editor Play runs as authority and hides missing replication.
5. Join late, then reconnect, and compare the state with the first client.
6. Try the unhappy cases: death or deletion during the action, two players at once, repeated use, leaving a vehicle, mission end.

Run long tests in `test_server` and [keep working meanwhile](workbench-workflow.md#work-while-a-test-runs) where the next step does not depend on them.

See [Workbench operations](workbench-workflow.md) for how to run steps 2 to 5.

## 7. Done means

- The behavior from step 1 was seen working on the machines that matter.
- `addon_check` is clean, or each remaining item is explained.
- No new script errors in the server and client logs.
- Test helpers and debug output are removed.
- The report says what was tested live, what was not, and any known limits.
