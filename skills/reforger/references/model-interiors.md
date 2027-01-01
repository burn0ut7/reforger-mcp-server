# Interior lighting

Use the [model workflow](model-workflow.md#required-in-world-test) controls. Move the same matte and polished references from outside through the opening into the room, then across a partition. Hold exposure fixed first. If both references change abruptly at the same boundary, inspect volume coverage. If sunlight cuts through a solid wall, check the visible shell, gaps, winding, shadow casting and active LOD before tuning ambient light.

## Enterable buildings

Follow [FBX Import](https://community.bistudio.com/wiki/Arma_Reforger:FBX_Import) and [Portal Tools](https://community.bistudio.com/wiki/Arma_Reforger:Enfusion_Blender_Tools:_Portal_Tools). Trace the shipped `House_Village_E_1I01_base.et` and its furnished or assembled variant. Keep helpers separate from visual LOD simplification and triangulation.

1. **Room connectivity.** Build simple closed manifold `BSP_*` solids for walls, partitions, floors and ceilings. Model real openings with jambs and reveals so the solids remain closed. Run Enfusion mesh checks for open edges, intersections, slivers and nonplanar faces. Use shared `dummyvolume` (`D3975B51F51E6BD5`) for BSP, probe volumes and portal volumes.
2. **Ambient light and reflections.** Fit `BOXVOL_01` etc. to the interior. Align boundaries with openings and check corners and stacked floors. Add a production `GameEnvironmentProbeEntity` child derived from `Prefabs/Structures/Core/ProbeHouse_Base.et` to the building prefab. Check pairing with imported volumes and adjust edge blending in Visual → Volume Params. Keep this probe in the delivered prefab.
3. **Openings.** Give each participating window or door one untriangulated four-vertex `PRT_*` plane with `MatLightPortal`. Slightly overlap the aperture edges and centre it within the wall thickness, clear of both wall faces. Face exterior portals inward and enable Emit light for daylight. Disable it on structural portals between rooms. For spill through thin partitions, parent affected portals under a fitted `PRTVOL_*` clipping box. Verify exported hierarchy, normals and material links.
4. **Import.** Enable General → Common → Generate BSP and reimport. Leave Force create portals off because it bypasses room partitioning. Check logs for skipped or failed BSP and portal creation even when an XOB exists. Inspect BSP areas and portal counts against the floor plan. For missing walls or false connections temporarily export BSP geometry, occupancy and connectivity. Check the source and active room first, then refine grid size if thin solids disappear. Disable debug exports and reimport for delivery.
5. **Verify the assembled prefab.** Check low sun, overcast and night with local lights. In Play cross thresholds both ways with normal exposure too. Cycle working doors and inspect the next room, floor above and outside for leaks, abrupt reflections or brightness jumps. Retest the delivery import.

## Vehicle cabins

Trace a matching vehicle first. In `Mi8_base.et` inspect `VehicleLightPortalComponent → PortalInfoList`, animated door versus window entries, context names and local positions. Match the host’s setup and check door travel from both seats and exterior views in Play. Avoid assuming building BSP settings drive cabin doors.
