# Scale, colour and reflection check

Use this optional reference for [in-world model review](model-workflow.md#required-in-world-test). It gives any mod the same physical ruler, diffuse steps and reflection controls. A small, well-lit crop of the subject beside this card is useful even for an aircraft, a tree or a building. Keep a separate view of the whole object in its intended setting.

## Build once per test addon

1. In an isolated Blender MCP session in Object mode, run the Python block below with `print(build_strip(r"ABSOLUTE_EMPTY_TEST_DIRECTORY"))` appended to the same `execute_blender_code` request. Supply an actual private path. The directory must be empty. The function writes one FBX and two original RGBA TIFFs. It builds and removes only its temporary Blender data. Keep it outside every release.
2. In a private Workbench test addon, import both TIFFs under `Data`, keeping the suffixes. Assign the resulting EDDS resources to `BCRMap` and `NMOMap` on an opaque `MatPBRBasic` called `RFM_Surface`. Use neutral white colour, roughness scale 1 and normal power 1. Preserve the independent alpha channels. Import `RFM_Reference.fbx` as a **model**, bind its one material to the actual EMAT and inspect the assignments and all five imported levels. The FBX contains 2,892 / 1,596 / 684 / 372 / 156 triangles. No skinning or collision is needed.
3. Place the imported model in the **lit World Editor or game world**, near the subject and a comparable shipped surface. Use an environment with ground, sky, shadow casters and objects to reflect. In [the embedded Play fixture](model-review-fixture.md#repeat-a-view), call `Reference` with the real GUID-qualified XOB, position and rotation. It stays at LOD0 while `Show` and `Level` change the subject. For an initial check of the card alone, use zero offsets, zero angles and `Frame([0,0,0.45], [0,0,0], 37)` in metres and degrees. The rear centre is the origin. +Y is up and +Z faces the viewer. Scale stays 1.
4. Keep the tile normals parallel to the finish being compared. Move or rotate the card to avoid shadows from the asset or the spheres, glare and reflections of bright sky on the patches. Check from the camera. Turn it 180° around the face normal if the sphere shadows reach the tiles. Use `HideReference` for a second capture at the same held exposure. Check automatic exposure separately with the card removed.

## What to measure

The card is 300 × 60 mm and the backing is 4 mm thick. Overall depth is 47 mm. From viewer left to right, the three 40 mm diffuse tiles precede three 44 mm diameter spheres. The two-row ruler below the tiles spans exactly 100 mm in ten 10 mm steps. Equal horizontal and vertical sides on the front-facing tiles help catch distorted or rescaled evidence. The spheres are closer than the ruler, so account for perspective.

| Surface | Base RGB, each byte | Roughness byte | Metal byte | Expected behaviour |
| --- | ---: | ---: | ---: | --- |
| Dark, middle and light tiles | 35, 118, 231 | 224 | 0 | Approximately 1.68%, 18.12% and 79.91% linear diffuse inputs after sRGB decoding |
| Rough dielectric sphere | 118 | 242 | 0 | Broad response with soft highlights |
| Smooth dielectric sphere | 118 | 20 | 0 | Same base colour, sharper highlights and visible grazing reflections |
| Smooth metal sphere | 231 | 20 | 255 | Sharp environmental reflections, changing with the view |

The normals are flat and AO is full. Near a straight view, tile centres in local mm are (+125, 5, 4), (+75, 5, 4), (+25, 5, 4). Sphere centres are (−25, 0, 25), (−75, 0, 25), (−125, 0, 25).

- Use full-resolution, ungraded captures. Save lighting, weather, time, camera and HDR readings after settling. Match the framing for comparisons. Aim for many pixels per tile. Measure the central half of each tile. Record the per-channel median, 5th and 95th percentiles and fraction at clipping. Large variation on a single matte tile warrants a closer look at shadow, glare, compression and exposure. Check that dark, middle and light are distinct. Reject clipped or crushed readings and retake the view.
- These are **input** reflectances. A screen pixel also includes the sun, sky, ambient light, exposure, post-processing and display transform. The rendered middle patch can differ substantially from RGB 118. Compare the subject and a trusted peer under the same lighting and look for repeatable relative differences. Do not infer absolute albedo or a colour difference score from uncalibrated images. With no known neutral or exposure in a source photo, keep it for geometry and use better references for colour.
- Repeat in diffuse daylight, sun at a low angle and shade. Orbit a glossy feature under fixed lighting. Compare highlight width, tint, moving reflections and visible silhouette against the spheres and the peer. Flat or identical sphere responses warrant checking the map assignments, packed channels, compression and scene reflections first. If the controls move together with the asset, inspect the lighting setup before changing the material. Record unsupported or unverified effects.
- Keep the evidence, then remove the card and fixture. Confirm actual automatic rendering and placement at typical player distances. A clean reference card does not certify a model.

## Blender MCP source

```python
"""In Blender MCP, call build_strip(absolute_empty_folder) in an isolated session.
Rear centre origin, +Y toward the viewer, Z up. Bind the two maps to MatPBRBasic.
"""


def build_strip(output_dir):
    import bpy
    from math import sin, cos, pi
    from pathlib import Path
    from struct import pack

    root = Path(output_dir).expanduser().resolve()
    names = [f"RFM_Reference_LOD{i}" for i in range(5)]
    if bpy.context.mode != 'OBJECT' or any(n in bpy.data.objects for n in names) or 'RFM_Surface' in bpy.data.materials:
        raise RuntimeError("Use a clean Blender session in Object mode")
    root.mkdir(parents=True, exist_ok=True)
    if any(root.iterdir()):
        raise FileExistsError("Use an empty output folder")
    data = root / 'Data'
    data.mkdir()

    def tiff(nmo):
        # Original solid swatches. TIFF RGB, uncompressed, chunky, straight alpha.
        w, h = 1024, 512
        pixels = bytearray(w * h * 4)

        def fill(x, y, width, height, gray, rough=224, metal=0):
            rgba = (128, 128, metal, 255) if nmo else (gray, gray, gray, rough)
            row = bytes(rgba) * width
            for j in range(y, y + height):
                start = 4 * (j * w + x)
                pixels[start:start + len(row)] = row

        fill(0, 0, w, h, 64)
        for i, gray in enumerate((35, 118, 231)):
            fill(48 + 160*i, 48, 128, 128, gray)
        for i in range(10):
            for j in range(2):
                fill(112 + 32*i, 192 + 8*j, 32, 8, (231, 35)[(i+j) % 2])
        for i, values in enumerate(((118, 242, 0), (118, 20, 0), (231, 20, 255))):
            fill(i*256, 256, 256, 256, *values)
        tags = [(256,4,1,w), (257,4,1,h), (258,3,4,0), (259,3,1,1), (262,3,1,2),
                (273,4,1,0), (277,3,1,4), (278,4,1,h), (279,4,1,len(pixels)),
                (284,3,1,1), (338,3,1,2)]
        end = 14 + 12*len(tags)
        header = pack('<2sHIH', b'II', 42, 8, len(tags))
        for tag, kind, count, value in tags:
            offset = {258: end, 273: end + 8}.get(tag, value)
            header += pack('<HHII', tag, kind, count, offset)
        return header + pack('<I4H', 0, 8, 8, 8, 8) + pixels

    def geometry(n):
        # Millimetres here, metres at mesh creation. All four shells are closed.
        points = [(x,y,z) for y in (4,0) for x,z in ((150,30),(150,-30),(-150,-30),(-150,30))]
        normals, faces, uvs = [None]*8, [], []

        def quad(ids, coords):
            for tri in ((0,1,2), (0,2,3)):
                face = tuple(ids[i] for i in tri)
                if len(set(face)) == 3:  # Only one triangle at each pole.
                    faces.append(face)
                    uvs.extend((coords[i][0]/1024, 1-coords[i][1]/512) for i in tri)

        blank = [(800,288), (800,480), (992,480), (992,288)]
        quad((0,1,2,3), [(32,32), (32,224), (992,224), (992,32)])
        quad((7,6,5,4), blank)
        for i in range(4):
            j = (i+1) % 4
            quad((i,i+4,j+4,j), blank)
        for patch, x in enumerate((-25,-75,-125)):
            rings = []
            for j in range(n//2 + 1):
                a, ring = 2*pi*j/n, []
                for i in range(1 if j in (0,n//2) else n):
                    b = 2*pi*i/n
                    normal = (sin(a)*cos(b), sin(a)*sin(b), cos(a))
                    ring.append(len(points))
                    normals.append(normal)
                    points.append(tuple(p+22*q for p,q in zip((x,25,0), normal)))
                rings.append(ring)
            for j in range(n//2):
                for i in range(n):
                    ids, coords = [], []
                    for u,v in ((i,j), (i,j+1), (i+1,j+1), (i+1,j)):
                        ids.append(rings[v][u % len(rings[v])])
                        t = i+.5 if v in (0,n//2) else u
                        coords.append((patch*256 + 32 + 192*t/n, 288 + 384*v/n))
                    quad(ids, coords)
        return points, normals, faces, uvs

    owned = []
    try:
        scene = bpy.data.scenes.new('RFM_Temporary')
        owned.append(scene)
        scene.unit_settings.system = 'METRIC'
        scene.unit_settings.scale_length = 1
        mat = bpy.data.materials.new('RFM_Surface')
        owned.append(mat)
        mat.use_nodes = True
        nodes, link = mat.node_tree.nodes, mat.node_tree.links.new
        shader = next(node for node in nodes if node.type == 'BSDF_PRINCIPLED')
        for mode in ('BCR', 'NMO'):
            path = data / f'RFM_Surface_{mode}.tif'
            path.write_bytes(tiff(mode == 'NMO'))
            img = bpy.data.images.load(str(path), check_existing=False)
            owned.append(img)
            img.alpha_mode = 'CHANNEL_PACKED'
            img.colorspace_settings.name = 'sRGB' if mode == 'BCR' else 'Non-Color'
            tex = nodes.new('ShaderNodeTexImage')
            tex.image = img
            if mode == 'BCR':
                link(tex.outputs['Color'], shader.inputs['Base Color'])
                link(tex.outputs['Alpha'], shader.inputs['Roughness'])
            else:
                channels = nodes.new('ShaderNodeSeparateColor')
                link(tex.outputs['Color'], channels.inputs[0])
                link(channels.outputs[2], shader.inputs['Metallic'])

        objects = []
        for name, n in zip(names, (32,24,16,12,8)):
            points, normals, faces, uvs = geometry(n)
            mesh = bpy.data.meshes.new(name)
            owned.append(mesh)
            mesh.from_pydata([tuple(x*.001 for x in p) for p in points], [], faces)
            mesh.update()
            if mesh.validate() or len(mesh.loops) != len(uvs):
                raise RuntimeError(f'Invalid geometry in {name}')
            mesh.materials.append(mat)
            for loop, uv in zip(mesh.uv_layers.new(name='UVMap').data, uvs):
                loop.uv = uv
            for poly in mesh.polygons:
                poly.use_smooth = poly.index >= 12
            mesh.normals_split_custom_set([normals[v] or tuple(poly.normal)
                                           for poly in mesh.polygons for v in poly.vertices])
            obj = bpy.data.objects.new(name, mesh)
            owned.append(obj)
            objects.append(obj)
            scene.collection.objects.link(obj)

        layer = scene.view_layers[0]
        layer.update()
        target = root / 'RFM_Reference.fbx'
        with bpy.context.temp_override(scene=scene, view_layer=layer, selected_objects=objects,
                                       active_object=objects[0], object=objects[0]):
            result = bpy.ops.export_scene.fbx(
                filepath=str(target), check_existing=False, use_selection=True, object_types={'MESH'},
                axis_forward='-Z', axis_up='Y', apply_unit_scale=True, global_scale=1,
                use_mesh_modifiers=False, mesh_smooth_type='FACE', use_tspace=True,
                bake_anim=False, use_custom_props=False, path_mode='RELATIVE')
        if 'FINISHED' not in result or not target.stat().st_size:
            raise RuntimeError('FBX export failed')
        return str(target)
    finally:
        if owned:
            bpy.data.batch_remove(ids=owned)
```
