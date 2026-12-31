# Read-only visual mesh preflight

Use this optional check during [model authoring](model-workflow.md#build-and-inspect-the-source). In Blender MCP, run the single Python block and append a call in the same `execute_blender_code` request. Follow its prompt contract. Substitute exact mesh names from the active view layer, grouped by integer visual LOD. Include each part once. Exclude colliders, helpers, bake sources and unrelated meshes.

For example, append `print(json.dumps(audit_lods({0: ["Body_LOD0", "Trim_LOD0"], 1: ["Body_LOD1"], 2: ["Body_LOD2"], 3: ["Body_LOD3"]}, probes_m={"joint": (0.1, 0, 0)}, tol_mm=1.0), sort_keys=True))`. Supply all actual levels. Omit `probes_m` when no contact points are known. Use Blender world XYZ in **metres** on an expected mating surface, such as a rim. A hole centre or an empty pivot can be far from the intended surface. Choose a tolerance for the actual fit. For articulated or deforming objects, run again at the relevant end poses with matching probes.

The check reads Blender 5.x [evaluated mesh data](https://docs.blender.org/api/5.0/bpy.types.Depsgraph.html) at the current pose and [active UV layer](https://docs.blender.org/api/5.0/bpy.types.MeshUVLoopLayer.html). It leaves selection, mode, frame, geometry and files alone.

```python
import bpy, json, math
from collections import Counter
from mathutils import Vector
from mathutils.geometry import closest_point_on_tri

def _texture_review(images):
    for name, image in images.items():
        if image is None:
            continue
        size = image[1]
        if not size or min(size) <= 0:
            yield f"{name}: verify texture dimensions before export"
        elif max(size) > 2048:
            yield f"{name}: {size[0]} x {size[1]} exceeds 2K. Resize or obtain explicit user approval."

def _declared_maps(material):
    todo, seen, images = [material.node_tree], set(), {}
    while todo:
        tree = todo.pop()
        if not tree or tree in seen:
            continue
        seen.add(tree)
        for node in tree.nodes:
            if node.type == 'GROUP':
                todo.append(node.node_tree)
            if node.type in {'TEX_IMAGE', 'TEX_ENVIRONMENT'}:
                img = node.image
                if img:
                    images[img.name_full] = [img.colorspace_settings.name,
                                             list(img.size) if img.has_data else None]
                else:
                    images[tree.name_full + '/' + node.name] = None
    return images

def audit_lods(groups, probes_m=None, tol_mm=1.0):
    ctx = bpy.context
    graph = ctx.evaluated_depsgraph_get()
    scale = ctx.scene.unit_settings.scale_length
    probes = {k: Vector(p) for k, p in (probes_m or {}).items()}
    levels, maps, notes, seen = {}, {}, [], set()
    if not groups or sorted(groups) != list(range(len(groups))):
        notes.append("Expected contiguous levels from 0")
    if len(groups) < 4:
        notes.append("Fewer than four visual levels supplied, justify any exception")
    for level, names in sorted(groups.items()):
        count, used, points, gaps = Counter(), set(), [], {}
        prefix = f"LOD{level}"
        if not names:
            notes.append(f"{prefix}: empty group")
        for name in sorted(names):
            label = f"{prefix}/{name}"
            if name in seen:
                notes.append(f"{label}: repeated object, skipped")
                continue
            seen.add(name)
            source = ctx.view_layer.objects.get(name)
            if not source or source.type != 'MESH' or source.mode != 'OBJECT':
                notes.append(f"{label}: missing, not mesh or not in Object Mode")
                continue
            obj = source.evaluated_get(graph)
            mesh = obj.data
            world = obj.matrix_world
            xyz = [(world @ v.co) * scale for v in mesh.vertices]
            tris = mesh.loop_triangles
            count['vertices'] += len(xyz)
            count['triangles'] += len(tris)
            if not xyz or not tris or not all(math.isfinite(x) for p in xyz for x in p):
                notes.append(f"{label}: empty or non-finite mesh, omitted from bounds")
                continue
            points.extend(xyz)
            issues = Counter()
            edge_use = Counter(loop.edge_index for loop in mesh.loops)
            issues['wire_edges'] = len(mesh.edges) - len(edge_use)
            issues['boundary_edges'] = sum(n == 1 for n in edge_use.values())
            issues['multi_face_edges'] = sum(n > 2 for n in edge_use.values())
            for index in sorted({t.material_index for t in tris}):
                slots = obj.material_slots
                mat = slots[index].material if index < len(slots) else None
                if mat:
                    used.add(mat.name_full)
                    if mat.name_full not in maps:
                        maps[mat.name_full] = _declared_maps(mat)
                        notes.extend(_texture_review(maps[mat.name_full]))
                else:
                    issues['unassigned_slots'] += 1
            layer = mesh.uv_layers.active
            uv = layer.uv if layer else None
            valid_uv = uv is not None and len(uv) == len(mesh.loops)
            if not valid_uv:
                issues['missing_or_incomplete_uv'] += 1
            for tri in tris:
                if valid_uv:
                    u, v, w = (uv[i].vector for i in tri.loops)
                    area = (v[0]-u[0]) * (w[1]-u[1]) - (v[1]-u[1]) * (w[0]-u[0])
                    if not math.isfinite(area) or abs(area) <= 1e-12:
                        issues['invalid_uv_triangles'] += 1
                a, b, c = (xyz[i] for i in tri.vertices)
                if (b - a).cross(c - a).length_squared <= 1e-24:
                    issues['degenerate_triangles'] += 1
                    continue
                for key, pt in probes.items():
                    mm = (closest_point_on_tri(pt, a, b, c) - pt).length * 1000
                    gaps[key] = min(gaps.get(key, math.inf), mm)
            if +issues:
                notes.append(f"{label}: {dict(+issues)}")
        bounds = [[op(p[i] for p in points) for i in range(3)]
                  for op in (min, max)] if points else []
        row = dict(vertices=count['vertices'], triangles=count['triangles'],
                   materials=len(used), used=sorted(used), bounds_m=bounds, gap_mm=gaps)
        levels[level] = row
        if level - 1 in levels and row['triangles'] >= levels[level - 1]['triangles']:
            notes.append(f"{prefix}: triangle count did not decrease")
        if bounds and level and levels.get(0, {}).get('bounds_m'):
            base = levels[0]['bounds_m']
            drift = max(abs(x - y) for a, b in zip(bounds, base) for x, y in zip(a, b)) * 1000
            row['max_bound_shift_mm'] = drift
            if drift > tol_mm:
                notes.append(f"{prefix}: bounds shifted beyond tolerance")
        for key in sorted(probes):
            if gaps.get(key, math.inf) > tol_mm:
                notes.append(f"{prefix}: check contact {key}")
    return dict(frame=ctx.scene.frame_current, metres_per_unit=scale, levels=levels,
                maps=maps, review=notes)
```

## Read the report

This is a source check. A standalone Workbench preview adds import evidence only. Visual acceptance requires the imported result in a lit World Editor scene or running game, including runtime tests where needed.

- Check the unit scale, frame and input coverage first. Omitted or invalid objects make totals incomplete. Place all levels at the same transform for comparisons. Bounds are world minima and maxima, including loose vertices. The largest change of any bound from LOD0 and the nearest triangle distance per probe are in millimetres. Nearby unrelated faces can mask lost endpoints. Check the join visually.
- Counts sum evaluated vertices and triangles across supplied meshes and count distinct materials referenced by triangles. Export splits, unrealized instances, other view layers, draw calls and engine costs require separate verification. Inspect repeated or increasing triangle counts and compare with the agreed budget. Findings call for review, without automatic budget failure.
- Edge counts use face incidence per mesh. One face indicates a boundary, more than two indicates a non-manifold edge. Intentional openings and separate shells can be valid. This misses vertex-only faults, winding errors and intersections. The UV check finds missing, non-finite or collapsed triangle UVs. Check deliberate trim mappings, repeats, overlaps, other UV sets and mip padding by eye.
- Review each texture warning against the maps used by the asset. Confirm final file dimensions even when a resident buffer passes. Above 2,048 pixels on either axis, use a smaller copy unless the user explicitly approved that exception.
- `maps` lists declared image nodes, including nested groups and disconnected nodes. Entries give colour space and resident pixel dimensions. A null size means the image has no loaded buffer. A null entry indicates an empty image node. This cannot establish file presence, final channel packing, shader use or Enfusion appearance. Continue with the [required in-world test](model-workflow.md#required-in-world-test).
