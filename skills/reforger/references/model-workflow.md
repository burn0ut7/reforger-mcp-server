# Blender to Enfusion model workflow

Use this for any Reforger mod. Author models, PBR textures and materials through **Blender MCP**. Import and test through **Reforger MCP**. Reuse evidence only for unchanged material, geometry, setup and behaviour.

**Visual acceptance requires the actual imported asset in a lit World Editor scene or a running game world.** A Workbench Resource Browser thumbnail or standalone model, material or animation preview can verify import and help diagnose issues. It cannot pass lighting, reflection, integration, LOD or behaviour checks. Inspect static results in the World Editor viewport with the intended environment active. Use Play or the game for appearance and behaviour that depend on runtime state. If only a preview is available, report **in-world visual QA unverified**.

**Texture limit.** Use the smallest suitable map up to 2K. Both width and height must be at most 2,048 pixels for every authored, baked, packed, exported or imported texture, including atlases and masks. Check actual file dimensions before export and import. Preserve oversized originals and make a compliant working copy. If a larger map is necessary, explain which asset and map need it, the proposed dimensions and the visible benefit. Wait for explicit user approval before exceeding the limit. Approval applies only to the specified exception.

## Establish the target

- Identify the subject or design, physical size, pivot, intended viewing distances, visible faces, repeated elements, moving parts, neighbours and likely peak count. [Trace a comparable shipped asset](workflows.md) from prefab to mesh, materials, attachments and overrides. Check the existing pipeline and whether another asset already supplies any of the geometry.
- **Geometry references.** For real objects inspect multiple actual photos from complementary angles, including the back, underside and joins. Anchor scale to a drawing or known measurement. Match perspective, crop, pose and orientation before comparing contours and landmark ratios. Retain source links, units, variant differences, assumptions and intentional changes such as fictional markings. For a fictional subject, check against the approved design, scale anchors and real construction or material analogues. A generated image or another game model cannot establish real dimensions or fidelity.
- **Colour references.** Use several independently lit photos of the same finish, preferably with known neutrals and diffuse light. Reject clipped highlights, crushed blacks, flash glare, tinted lighting, bad white balance, heavy grading and uncertain exposure for colour sampling. Such photos may still establish shape. Compare diffuse midtones against nearby neutrals and known materials. Record disagreement as a range. A display pixel includes lighting and tone mapping, so never copy it straight into albedo.

### Reuse and cleanup

- Start with the smallest set that supports the requested gameplay. Check stock art, the project library and work already assigned to other contributors. Prefer an existing model with different placement or a shared support when it fits. A unique installation detail needs a clear use in play or an explicit fidelity requirement.
- Keep the audit within the requested asset families. If the goal is to consolidate accessories, preserve the host models, their finishes, source files and active variants. Tell collaborators which files they own and which objects must stay unchanged.
- Before retiring an asset, trace its GUID, path, inherited prefab fields, scripted spawns and shared materials. Check attachment transforms, moving parents, contact geometry and interaction targets. Test the replacement in context before removing the last reference. Preserve a restorable copy and verify that unrelated resources stayed unchanged.
- Treat the budgets below as planning aids. A high count alone does not justify degrading an existing asset. If optimization is in scope, compare the candidate with the approved original at the closest intended view under matched lighting. Retain the original if detail, readability, reflections, contacts or animation regress.

## Set a budget before detailing

Use the asset's **projected size, silhouette complexity, interaction and visible count**. A large object on the horizon may need fewer triangles than a single moving part at arm's length. A flat surface may occupy the entire screen and need only a few triangles. Set a budget for the visible assembly and split it among its parts.

1. Establish the closest credible and typical views, camera resolution, vertical FOV, number on screen and target hardware. Include zoom, interiors and inspection views only if players can use them. Choose two shipped peers with similar viewing conditions, construction and animation. Compare the same unit of work, for example a single wall section, the entire facade or the complete building.
2. Estimate the pixels a feature spans in the centre of a perspective view. For a front-facing length `s` at depth `d` in the same units, use `pixels ≈ viewport_height × s / (2 × d × tan(vertical_FOV / 2))`. Check actual projections for angled, very wide or deep shapes. At 1080 px high and 60° vertical, a 10 cm part at 0.5 m spans about 187 px. A 10 m facade at 100 m spans about 94 px.
3. Spend geometry on silhouettes, changing parallax, visible thickness, deformation and exposed openings. Bake relief that is shallow at the closest view. Filter detail that becomes subpixel at transition distances. Adjust after measuring the exported triangles, split vertices, sections, materials, animation and scene cost.

### Starting ranges

Use these **near-view estimates** for planning. Start low, prefer measured peers and raise the budget only for a visible benefit. Keep approved close geometry intact when simplifying distant views. Set the **far budget by [screen size](#far-lod-by-screen-size)**.

| Viewing or construction case | LOD0 triangles | Near material slots in use | Texture approach |
| --- | ---: | ---: | --- |
| Dense scatter, distant set dressing, grass clump | 8–500 | 1 | Shared sheet, trim or foliage atlas |
| Small repeated detail, simple furnishing, sign or rock | 100–2,000 | 1 | Shared sheet or 256–1,024 px |
| Ordinary walk-up prop, fence section or architectural module | 500–6,000 | 1–2 | 512–2,048 px, reuse trim or tile sets |
| Complex foreground object, mechanism, detailed sculpture | 3,000–15,000 | 1–3 | 1,024–2,048 px on visible surfaces |
| First-person or inspection object with exposed moving parts | 8,000–50,000 | 1–7 | 1,024–2,048 px per justified set, split close details by use |
| Shrub or tree with a visible crown | 500–20,000 | 1–3 | Shared bark and foliage, evaluate alpha coverage |
| Deforming garment or wearable layer | 3,000–18,000 | 1–3 | 1,024–2,048 px, combine compatible layers |
| Detailed character head or body mesh | 15,000–60,000 | 2–7 | Separate visible skin, hair and clothing needs |
| Building shell, from simple outbuilding to accessible multi-storey | 5,000–120,000 | 2–15 | Tile and trim by surface type, share repeated modules |
| Vehicle body, from light transport to large articulated hull | 25,000–185,000 | 4–35 | Separate exterior, cabin and common parts, budget the assembled prefab |

The [Bohemia Model Performance table](https://community.bistudio.com/wiki/Arma_Reforger:Model_Performance) gives **faces** for specific base meshes in build 1.6.0.119. Examples from first to last level include a barracks shell at 11,036 → 98, a more complex one at 119,760 → 92, a light vehicle base at 36,022 → 70 and a character body at 57,088 → 1,296. These are historical comparisons. The table above is an authoring aid. Count the triangulated export in the active build and include additional pieces and variants in the scene estimate.

### Far LOD by screen size

Use the longest meaningful projected span of the silhouette at the **largest size where the far level appears**. For a front-facing span at 1080 px high and 60° vertical FOV, the [projection formula](#set-a-budget-before-detailing) gives `pixels ≈ 935 × span / depth`. A 3 m object at 60 m spans about `935 × 3 / 60 ≈ 47 px`.

These **project heuristics** give starting triangle counts, independent of engine limits and switch thresholds. Start at the low end of the simple range. Reserve the complex range for gaps, branches or moving parts still visible at the switch.

| Projected span | Example at 1080p, 60° vertical | Simple shape (triangles) | Complex shape (triangles) |
| --- | --- | ---: | ---: |
| Under 8 px | 5 cm fitting at 8 m ≈ 6 px | 2–12 | 6–16 |
| 8 to <16 px | 25 cm prop at 20 m ≈ 12 px | 2–12 | 8–32 |
| 16 to <32 px | 1 m sign at 40 m ≈ 23 px | 4–24 | 16–64 |
| 32 to <64 px | 3 m gate at 60 m ≈ 47 px | 8–36 | 32–128 |
| 64 to <128 px | 10 m facade at 100 m ≈ 94 px | 12–72 | 64–300 |
| 128 px and up | 20 m span at 100 m ≈ 187 px | Fit the outline | Fit visible gaps and motion |

- Check projected width and covered pixels. A 60 × 2 px strip may need only two triangles. A closed box needs 12. Go below the ranges where possible. Cull optional detail below 8 px only if it disappears without a visible jump.
- Merge static parts into a simple outer shell and omit hidden interiors. Preserve extents, contact points, attachment axes and apparent finish. Sum all visible parts per assembly, then multiply by instance count.
- [Force levels](#required-in-world-test) to compare appearance, then retest automatic switches during movement and zoom in both directions. Use 300 triangles or more if matched views show a cheaper proxy closes important gaps or loses motion. Add a level only when required or when it improves appearance or measured cost.

### Resolution, memory and scene cost

- Budget density on the **visible surface**. A region spanning 700 pixels and one half of its UV sheet width needs about 1,400 source texels across the sheet to deliver one per pixel in that view. Compare 1K and 2K using the actual mip chain. Repeating brickwork can use a tiled set across many metres. Reserve unique area for distinctive wear, signs, faces or markings. Check seams between modules and keep texture scale consistent with neighbours.
- Count unique resident maps separately from package bytes. A pair of 8-bit-per-pixel compressed maps with full mip chains costs roughly 0.67 / 2.67 / 10.67 MiB at 512 / 1,024 / 2,048 square (`width × height × 2 × 4/3` bytes). Check real formats, extra masks, variants and streaming. Require a visible gain over a smaller set before choosing a larger one.
- Multiply count at each LOD by its triangles and sections. For example, 300 repeated meshes at 800 triangles contribute 240,000 triangles before shadows. Ten near at 800, 60 middle at 200 and 230 far at 24 contribute 25,520. Count shared textures once. Verify batching in-engine. Sections, passes, skinning, transparent layers, collision and overdraw cost separately.
- For dense or expensive uses, capture the same representative scene with and without the addition. Record available CPU/GPU frame times, draws, memory and load behaviour on the target settings. Distinguish observations from estimates. Revise the costly part and repeat the comparison.

## Build and inspect the source

For enterable buildings or vehicle cabins, [plan interior lighting](model-interiors.md) before export. Check building BSP, portals and probe volumes separately from visual meshes.

For repeatable measurements across meshes and levels, use the optional [read-only Blender MCP preflight](model-preflight.md).

1. Use Blender MCP to inspect the scene, units, selection and existing work. Isolate the build, preserve unrelated data and save editable source and export settings outside shipped content. If the connection fails, repair it or identify the blocker. Keep editor interaction on the respective MCPs.
2. Author original geometry at 1:1 in metres. Verify bounds, pivots, local axes, attachment normals and mating depth after conversion. Bohemia's [FBX workflow](https://community.bistudio.com/wiki/Arma_Reforger:FBX_Import) uses Blender +Y forward, +Z up to Enfusion +Z forward, +Y up. Check a measured feature after import to catch double conversion. For small parts compare local `IEntity.GetBounds` on an unscaled mesh owner. `GetWorldBounds` is quantized. Check assembled contacts separately. Inspect seams, wall thickness, negative space, edge radii, intersections, floating pieces and clearances through full travel.
3. Audit the evaluated, triangulated visual meshes at every level. Find loose, duplicate, degenerate, unintended open or non-manifold geometry, coplanar faces, winding, bad smoothing and tangent seams. Keep bake and export triangulation consistent. Check collider shapes, layers and physical materials separately. Verify unique mesh and material names, transforms and hierarchy. Check the FBX import flags for Export Scene Hierarchy (sockets) and Export Skinning (weights) when required. Disable Add Leaf Bones when exporting a rig. For skinning, verify bind pose and bone names, normalized weights, no stray or unweighted vertices and at most four influences per vertex. Test extreme bends and rigid attachments across LODs.
4. Inspect UVs with a checker and final maps. Compare texel density at player distance, fix stretches, flips, unintended overlaps, seam breaks, mirrored text and inadequate mip padding. Inspect the smallest legible markings and direction of grain. Bake shallow detail while keeping silhouette, openings, buttons and contact geometry where parallax matters.
5. Render the actual model from matching reference views and review those images before export. Compare measured landmarks and gaps as well as overall proportions. Correct the source, then verify the same features again after import.

## Tune the material in Enfusion

Author original PBR maps at physical grain scale. For standard opaque MatPBRBasic use [Bohemia's texture profiles](https://community.bistudio.com/wiki/Arma_Reforger:Textures). Confirm the actual shader contract for glass, masks, camouflage or layered surfaces.

| Source suffix | RGB | Alpha |
| --- | --- | --- |
| `_BCR` | Base colour in sRGB, free of cast shadows, highlights and baked AO | Linear roughness, higher is rougher |
| `_NMO` | Linear R = normal +X, G = normal −Y, B = metalness | Linear ambient occlusion, white is unoccluded |

- Use straight, independent channels. Convert a Blender/OpenGL tangent normal to DirectX by inverting green **once**. Check individual source channels and imported results, including alpha, suffix-selected settings, colour space, compression and mipmaps. Confirm the actual `.emat` assignments, colour multipliers, normal gain and roughness/specular settings on the loaded mesh. A Blender node graph alone cannot establish these.
- Treat paint, polymer, rubber and fabric as dielectrics. Reserve metallic response for exposed metal. Match diffuse value, highlight width and strength, reflection sharpness and tint under moving light or view. First check that the neutral controls and shipped peer look right. If all drift together, correct the test setup before changing the asset. Compare raised and recessed details under opposing raking light for inverted normals. Investigate plastic-looking metal, wet cloth, chalky rubber, sparkle and disappearing grain in the relevant channel before changing overall colour.

**Isolate lighting mismatches.** In Blender use scene lights and world, record the view transform and exposure, and compare a broad source with a grazing key. Match light direction and apparent softness in-world. Compare against the same controls in each renderer. If only the asset differs, swap in a known matte material on a test copy. A defect that persists points to geometry, split normals or shadows. If it clears, isolate normal, roughness, metalness and AO one at a time. Keep display transforms out of exported maps.

## Make useful LODs

Default to **at least four distinct visual levels** (`_LOD0` through `_LOD3`). Use five (`_LOD0`–`_LOD4`) when the brief calls for it or another step smooths a visible jump. Keep suffixes contiguous. Explain any exception with measured cost and screen size. For intermediate levels, try half the previous triangle count. Tune towards the [far budget](#far-lod-by-screen-size) by silhouette, shading and observed [switching behaviour](https://community.bistudio.com/wiki/Arma_Reforger:Level_Of_Detail). Review intermediate reductions manually. Keep dimensions, pivots, material identity, structural openings, attachment endpoints and readable negative spaces stable. Preserve the mass of trees, rooflines and thin edges at distance. Verify actual cost falls without duplicates, skipped levels or a sudden final block.

**Reject a visible jump in local colour, brightness or finish at a gameplay transition.** Compare the same feature across each adjacent pair, especially LOD0 → LOD1 and any level reachable during close inspection or zoom. Fine detail may soften gradually. A bright trim strip suddenly revealing a dark backing, a change of hue or a glossy patch turning matte fails even if the silhouette, material names and whole-object average match.

Preserve the area each finish covers at the switch. Keep a simplified surface where relief hides a different material. When detail becomes subpixel, carry its appearance into the proxy's base colour, normals, roughness and metalness as appropriate. Check UV placement, mip bleed, material assignments and vertex normals before retinting. Keep lighting and reflections out of albedo. Simplify elsewhere if removing a small feature would change the apparent material.

## Required in-world test

Record the world, actual resource revision, instance, camera and light setup. The evidence must show that instance rendered **inside the world**, including at least one view in its intended surroundings. A successful import, a Blender render or a detached Workbench preview leaves the visual test open. If an editor view omits a required effect, verify it in Play or the game before passing that check.

1. **Import the delivery revision.** Follow [Workbench ownership](workbench-workflow.md#use-your-own-workbench) and [import](workbench-workflow.md#import-models-textures-and-sounds). Use the advertised Reforger MCP schema and [recover missing tooling](mcp-recovery.md) if needed. Check each result, warnings, fresh `.edds` and `.xob`, material links, `.meta` settings, LOD count and `addon_check`. Confirm the mounted prefab or mesh instance uses those exact resources. A stale or fallback material invalidates the review.
2. **Reuse a test scene.** Place the actual object at a known origin beside a size reference, an 18% linear grey card, an off-white matte patch, a rough dielectric, a polished metal sphere and a comparable shipped material. Include a ground plane, shadows and scenery to reflect. Also inspect the asset at scale in its intended environment or assembly. Use the [Blender MCP scale and material reference](model-reference-strip.md) when the test addon lacks these controls. Keep test fixtures, cameras and test-only probes in a separate test addon outside the release. For embedded Play, the [optional review fixture](model-review-fixture.md) puts `RFM_ModelReviewComponent` on one dedicated test entity.
3. **Repeat the camera and lighting.** Record pose, FOV, resolution, detail settings, time, weather and lighting. Frame front, side, rear, oblique and critical contacts at the closest player distance and at normal gameplay distance. Capture neutral diffuse light, direct sun or grazing light, and shade. Lock exposure for matched views and check that the patches hold detail. Record a fresh baseline if exposure changes between light setups. Keep white balance fixed where supported. If unavailable, mark colour as uncalibrated and compare only relative to controls in the same light. Reject clipped or colour-shifted frames for colour decisions. Also check normal game exposure.
4. **Check adjacent levels and automatic switches separately.**
   - **Matched views.** Force each imported level at identical framing from several angles. Alternate neighbouring levels at the same projected size near their switch. Hold pose, light and exposure steady and let textures settle. Compare the [same surface](#make-useful-lods) in diffuse and grazing light. Inspect small contrasting regions, highlight strength, seams, skin, shadows and joined parts that can switch independently.
   - **Player view.** Release overrides. Approach and retreat with the production prefab at fixed FOV. Where zoom is available, also hold the camera position and aim fixed and sweep the gameplay FOV in and out. Reproduce reported distances and zoom stops. Capture just before and after each visible change in both directions. Try a lower geometric detail setting. Watch at normal speed and display size for flashes, shimmer, flicker or gaps. Use matching crops to diagnose a jump. A difference visible only under magnification needs confirmation at gameplay size.
   - **Decision.** Record distance, FOV and on-screen size at the switch. Only label an automatic level when confirmed. If the jump persists with one level held, investigate mip selection, streaming, exposure or lighting before changing geometry. Reimport fixes and repeat the same views and both directions. Leave untested transitions unverified.
5. **Use supported controls.** In edit mode use [camera inspection and restoration](workbench-workflow.md#inspect-the-open-world-visually). `workbench_camera` controls pose only. Use verified fixture or diagnostic controls where available. If the editor cannot isolate a level or lock exposure, run that check in a test fixture and document any gap. In embedded Play, `workbench_runtime_call` can call a public method on a test component. Confirm these engine methods with `script_api` for the installed build before using them in a fixture.
   - On the active test camera, [BaseWorld](https://community.bistudio.com/wikidata/external-data/arma-reforger/EnfusionScriptAPIPublic/interfaceBaseWorld.html) provides `GetCurrentCameraId()`, `SetCameraHDRBrightness(cam, positiveValue)` and `GetCameraHDRBrightness(cam)`. Verify the exposure held after settling. Restore the original mode and value (`-1` for auto). Brightness readback alone does not identify the prior mode.
   - On each mesh-owning [IEntity](https://community.bistudio.com/wikidata/external-data/arma-reforger/EnfusionScriptAPIPublic/interfaceIEntity.html), use `SetFixedLOD(index)` and `SetFixedLOD(-1)` for automatic selection. Verify through rendered differences or supported diagnostics. LOD factors only bias switching. Neither exposure nor LOD is a camera-tool argument.
6. **Review actual pixels.** Inspect fresh Reforger MCP `capture_screenshot` PNGs after streaming settles. Keep raw captures, label any crops, and use `capture_sequence` for motion. Check scale, clipping, UVs, normals, reflections, contact shadows, alpha sorting, z-fighting and culling. Exercise runtime-only states in Play, including deformation and active screens where applicable. Restore settings and camera, clear overrides and keep authored worlds untouched. If a control or state cannot be verified, report the missing check and keep that result unverified. An import receipt, preview or fixed-level lineup alone cannot pass.

### Inspect joints and seams up close

- At the closest intended view, inspect both sides of each visible joint head-on and obliquely in the lit world. Check moving parts through full travel, including both limits. Use reference photos of the same variant to distinguish real part lines and clearances from false seams. Intentional overlap must stay hidden. Reject exposed penetration, clipping, floating edges and unintended gaps.
- Inspect the evaluated mesh with export triangulation for folded slivers or inward-facing triangles, even on manifold surfaces. Check separate parts together for overlaps. Trace suspect edges under grazing light and compare local UV directions where useful.
- Follow continuous surfaces across UV wraps and tangent splits under diffuse and grazing light. Check for stretched or misaligned patterns, abrupt changes in colour, roughness or highlights, and mip bleed as distance changes.
- For each fix, compare matched close and oblique in-world captures before and after reimport. Repeat the same poses, lighting and exposure. A passing distant view or coarse LOD cannot clear a visible close-up defect.

### Add the checks that fit the asset

| Use | Additional evidence |
| --- | --- |
| Scattered or instanced scenery | Dense patch, grazing and overhead views, terrain contact, scale variation, shadows, distant repetition and culling |
| Foliage, cutouts and transparent surfaces | Bright and dark backgrounds, wind silhouette, mip coverage, overdraw, edge halos, sorting and shadow flicker |
| Modular architecture and large structures | Join identical and rotated modules, inspect inside and out, wall thickness, doors, stairs, light leaks, long sightlines and collision at walking height |
| Vehicles and machinery | Exterior and operator views, full articulation, suspension or hinges, glass, mirrors, detached or damaged states where used |
| Characters and deforming meshes | Rest pose and extreme poses, silhouette and clipping with other layers, rig and skin transitions, distant crowds |
| Close interaction or precision detail | First- and third-person appearance, contact points, scale in use, occlusion through motion, legibility and fine-detail shimmer |

## Independent review and handoff

Have an independent reviewer compare the actual imported captures directly to the original photographs or approved design and measured dimensions at 1:1, with the brief, variant and intentional deviations. Request a fresh assessment of proportions, silhouettes, joins, landmarks, finishes and transitions before sharing suspected faults. Use a separate reviewer when authorized. If unavailable, label a separate self-check and leave independent approval outstanding. Never substitute synthetic references. Fix failures at source, reimport, repeat affected views and neighbouring transitions, and obtain follow-up review on the final revision.

Use one short record per asset or matched set. Identify individual exceptions.

- [ ] **Target** — variant, photo or design references and measurement links, colour exclusions, intended distances and deviations.
- [ ] **Build** — revision and resource IDs, dimensions, contacts, UVs, skin, collision, per-level counts, map sizes, measured or estimated cost and budget exceptions.
- [ ] **World** — world name, placed instance, lit World Editor / Play / game, fixture and surroundings, camera and light settings, controls, raw captures, adjacent-level comparisons, paired automatic switch frames with distance and FOV, runtime coverage.
- [ ] **Decision** — reviewer, defects with evidence, fixes and matched retests, pass / fail / unverified per check, remaining gaps.
