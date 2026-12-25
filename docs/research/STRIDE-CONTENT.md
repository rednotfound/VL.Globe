# Stride content on the globe: what vvvv already has, what other globe engines do, and options for VL.Globe

Date: 2026-12-25. Asked by the maintainer: how does the content of vvvv's Stride world get onto the globe? Should VL.Globe
build its own layer kinds (deck.gl's way), connect to what Stride and vvvv already offer (instancing, ShaderFX,
particles, models), or do some of each?

Sources: the VL.Stride 2026.8.0 packs restored in the NuGet cache (`VL.Stride`, `VL.Stride.Runtime`,
`VL.Stride.Windows`; the `.vl` files read as XML, the help patches by the nodes they use), Stride 4.3.0.2507's
`Stride.Engine`, the community packs in the same cache, and primary web documentation. Each fact gives its source.
**[unverified]** marks a fact I infer or remember but did not read. vvvv was not started. Nothing here was run.

The local state this builds on:

- **The camera is camera-relative.** GlobeCamera's view matrix is rotation only, and the eye, in double, rides in an
  internal `GlobeCameraFrame` component (`src/VL.Globe/Engine/Camera/GlobeCameraFrame.cs`; docs/ARCHITECTURE.md
  "Rendering is camera-relative"). Anything placed in absolute scene coordinates is drawn as if the eye were at the
  centre of the earth, so it lands on the camera. `ToGlobe` is absolute and only correct under OrbitCamera.
- **Radius 1.** The globe is 1 scene unit for 6,378,137 m (`GlobeCoordinates.EarthRadius`), so 1 m = 1.57e-7 units. A
  float32 near magnitude 1 has a step of 1.19e-7 units (0.76 m). That is why the absolute path was 0.54 m off at street
  level, and why the camera-relative path is within 0.008 mm (docs/ARCHITECTURE.md, `CameraRelativeFacts`).
- **GlobePositionComponent** (`src/VL.Globe/GlobePosition.cs`) is already a globe anchor. Its processor puts a
  `TransformLink` on the entity. At draw time the link computes `GlobeCoordinates.Place` (`src/VL.Globe/GlobeCoordinates.cs`):
  metres scaled to units, turned east-north-up (+X east, +Y up, -Z north), and translated by `position - eye`, the
  subtraction done in double. The entity's own Transformation, **and that of its child entities**, is therefore in local
  metres. Height Reference Ground reads the DEM at the anchor only.
- **Inputs** (docs/DESIGN-NODES-3.md, decided 2026-12-21): `Input` takes data layers, `Scene` takes single Stride
  entities with GlobePositionComponent, `Environment` takes lights. A model layer in Input (deck.gl's ScenegraphLayer)
  is planned but not built (docs/ROADMAP.md, 2026-12-21 entry).
- **Draw order.** The globe's tiles are Stride meshes in the Opaque stage. The vector layers are drawn by an
  `EntityRendererComponent` in the transparent stage, where vvvv binds the scene's depth **read-only**
  (`VLForwardRenderer.BindDepthAsResourceDuringTransparentRendering`). 3D buildings therefore depth-test on a copy of
  their own (NOTES.md, "3D buildings showed their insides"; `src/VL.Globe/Engine/Gpu/VectorRenderer.cs` header).

---

## 1. What vvvv and Stride already offer

Read in the NuGet cache: `vl.stride/2026.8.0/help/**` (help patches), `vl.stride.runtime/2026.8.0/*.vl`
(node definitions), and `vl.stride.windows/.../VL.Stride.Assets.Windows.vl`.

| node | pack / file | what it takes | help patch (VL.Stride `help/`) |
|---|---|---|---|
| `InstancingSpreadComponent` | VL.Stride.Runtime, `VL.Stride.Engine.vl` | `Matrices` (Spread of Matrix), `Instance Count`, `Instancing Type`, `Enabled` → a component on the entity that holds the model | `Models/HowTo Instancing Spread`, `Models/Explanation Overview Instancing`, `Misc/Example Instanced Spheres`, `Misc/Example World Cities` |
| `InstancingBufferComponent` | same | `Matrices` and `Inverse Matrices` as GPU buffers, `Instance Count`, `Bounding Box`, `SetInstanceCount` (for a compute shader's output) | `Models/Example Compute Shader Instancing with Oversampling`, `Rendering/Example GPU Particle System with Mesh` |
| `InstancingEntityTransformComponent` | same | "Collects the instance transformations from the TransformComponent of other entities" (its Summary) | `Models/Explanation Overview Instancing` |
| `InstanceComponent` | same | "makes an entity an instance of another instanced entity" (the help's note), e.g. one per physics body | `Models/Explanation Overview Instancing` |
| `ModelTransformUsage` (`SetModelTransformUsage`) | Stride.Engine enum `Ignore / PreMultiply / PostMultiply` (strings in `Stride.Engine.dll`) | "defines how the world matrix of the instanced entity gets multiplied with the instance transformations" (help note); the help sets `PostMultiply` | `Models/Explanation Overview Instancing` |
| `ColorPerInstance`, `ValuePerInstance` | VL.Stride.Runtime, `VL.Stride.Rendering.ShaderFX.vl` | "Upload a collection of colors [values] to the GPU to control a float4 [float] shader parameter per instance" (their Summaries); wired into a material pin | `Models/HowTo Different Color or Material Properties per Instance`, `Overview/Explanation GPU input nodes for shaders` |
| `DynamicMesh`, `DynamicBufferMesh`, `DynamicDrawArgsBuffer`, `MeshEntity`, `MeshRenderer` | VL.Stride.Runtime | vertices (`Pos3Norm3Tex2`, `Pos4` ...) and indices from a Spread or a GPU buffer; "If you use a DrawArgsBuffer, you can change the DrawCount without ReCreating the Mesh" (help note) | `Rendering/HowTo Dynamic Mesh`, `Rendering/HowTo Dynamic Buffer Mesh with Indirect Draw Option`, `Rendering/HowTo Dynamic Model` |
| `DynamicBuffer`, `ImmutableBuffer`, `ComputeBuffer`, `ReadBack*`, `Dynamic/ImmutableTexture1D/2D/3D` | VL.Stride.Runtime | Spreads → GPU buffers and textures, and back again | `Rendering/Explanation Overview Buffers and Textures` |
| `ComputeFXGraph`, `DrawFXGraph`, `DirectDispatcher`, `CalcDispatchArgs1D`, `BufferIn`, `GetItemBuffer`, `SetItemRWBuffer` | VL.Stride.Runtime, ShaderFX | patched or `.sdsl` compute and draw shaders on buffers | `Rendering/HowTo Write into a VertexBuffer in a Compute Shader`, `ShaderFX/HowTo Patch a Drawing Shader`, `ShaderFX/HowTo Create a Custom ShaderFX Node` |
| ShaderFX matrices: `World`, `View`, `Projection`, `WorldView`, `ViewProjection`, `WorldViewProjection`, `Eye`, `SetTransforms`, `SV_InstanceId` | VL.Stride.Runtime, ShaderFX | the draw's own transforms inside a patched shader | `ShaderFX/HowTo Patch a Drawing Shader` |
| GPU particles (`ParticleSystemMesh`, `Simulation`, `SimulationShader`, `GenerateTransformationsShader`) | help-patch-local definitions over the nodes above | particle state in a `ComputeBuffer`, transforms into `InstancingBufferComponent` | `Rendering/Example GPU Particle System`, `... with Mesh`, `... with PBR` |
| `Text` (3D text entity) | VL.Stride.Runtime | string, `FontAndParagraph`, optional Quality / Safety area pixels (help note) | `Models/Reference Text` |
| `FileModel`, `AssetModel`, `AssetPrefab`, `LoadProject` | VL.Stride.Windows, `VL.Stride.Assets.Windows.vl` | a model file; the Gray Book lists ".fbx;.dae;.3ds;.gltf;.glb;.obj;.blend;.x;.md2;.md3;.dxf;.ply;.stl;.stp" — https://thegraybook.vvvv.org/reference/libraries/3d/models.html | the Gray Book page |
| `EntityRendererComponent` (+ `DrawerRenderStage`) | VL.Stride.Runtime | any `IGraphicsRendererBase` drawn in a chosen stage with the scene's RenderView; VL.Globe's own GPU path uses it | `Rendering/HowTo Dynamic Buffer Mesh ...` (as `RenderEntity`) |

How big data is usually fed, judging by the help patches:

- **Up to a few 10,000 items on the CPU:** a `Spread<Matrix>` from a `ForEach` (`TransformSRT` per item) goes into
  `InstancingSpreadComponent`, and a `Spread<RGBA>` goes into `ColorPerInstance` on the material
  (`Example Instanced Spheres`, `HowTo Different Color ... per Instance`).
- **Larger counts, or counts that move every frame:** state lives in a `ComputeBuffer`, a compute shader writes the
  matrices, and `InstancingBufferComponent` draws them (`Example GPU Particle System with Mesh`,
  `Example Compute Shader Instancing with Oversampling`).
- **Custom geometry:** `DynamicBufferMesh` with a draw-args buffer (`HowTo Dynamic Buffer Mesh with Indirect Draw Option`).
- vvvv's own geo example, `Misc/Example World Cities`, reads `Worldcities.csv` (`FileReader`, `ParseData`, a `LatLong`
  field) and places one instance per city through `Map (Range)` and `InstancingSpreadComponent`. That is a flat,
  linear lon/lat mapping, with no sphere and no precision handling (read from its node list; the patch was not run).

Stride-side facts that matter here:

- The instancing entity's own world matrix is combined with each instance's matrix through `ModelTransformUsage`. So an
  instancing entity that carries a GlobePositionComponent can take **instance matrices in local metres** around the
  anchor. This is the key fact for option (b)/(c) below. Which product `PostMultiply` forms (instance x entity, or the
  other way round) was not read in Stride's source **[unverified]**. The help uses it for "entity transform applied
  after the instances".
- Stride's lights, shadow cascades and culling work in world space. Under camera-relative rendering the world origin
  is the eye, which is what float32 wants.

## 2. Community libraries

| library | what | relevance |
|---|---|---|
| **VL.Fuse** (NuGet `VL.Fuse` 1.0.3-beta08 in the cache; https://github.com/TheFuseLab/VL.Fuse) | "A library for visually programming on the GPU" (README), MIT. Help folders in the package: Particles (Emission, Simulation, Steering, Trails, Vectorfields, Rendering: `HowTo Use InstancedRenderer`, `HowTo Use Imposter Renderer`, `HowTo Render Particles With Material`), Compute, Fluid, Geometry (`HowTo Draw sphere imposters`), Raymarch, SDF, Rendering (`HowTo Use Indirect Renderer for charts`) | the de-facto GPU toolkit. Its renderers are Stride entities, so they inherit an anchor's transform like any entity **[unverified for every renderer]**. Its particle positions are float in whatever space the patch chooses: under VL.Globe that must be the anchor's metres |
| **VL.Stride.Text3D** 2.4.0 (cache) | "Set of nodes to create and render (extruded) 3d text in VL.Stride" (nuspec) | labels as geometry inside an anchored entity |
| **VL.Assimp** 0.0.9-alpha (cache) | "Assimp model loading in VL" (nuspec); `AssimpEntity` (its help `Reference assimp`, which ships `low poly buildings.fbx`) | another model source for Scene or a model layer |
| **VL.IO.Ply**, **VL.Alembic**, **VL.Nvidia.CUDA** (cache, dependencies of VL.Fuse) | PLY point clouds and meshes, Alembic caches, CUDA | point clouds (PLY) → local-metre buffers |
| **VL.PolyTools**, **VL.Rhino.3dm** (cache) | 2D polygon tools; Rhino files | geometry sources, CPU side |

No vvvv package was found that places Stride content on a geographic globe. VL.Globe would be the first. Only the cache
and one GitHub page were read. The vvvv forum was searched only for model loading (https://forum.vvvv.org/t/stride-load-3d-object/22892
and the Gray Book page above), not for globes.

## 3. How other globe engines put engine content on a globe

The problem is the same everywhere. The earth is about 6.4e6 m across, a float32 holds about 7 significant digits, and
street level needs millimetres to centimetres. Every engine keeps positions in double on the CPU and gives the GPU
**small numbers relative to something near the camera**.

| engine | how engine content gets a place | the precision mechanism |
|---|---|---|
| **Cesium for Unreal** | the `CesiumGeoreference` puts the Unreal level at a place on the globe: "the entire Unreal Engine world moves to a new place on the globe, including all of the objects in it". One actor is anchored by "the CesiumGlobeAnchor component", which takes a "movable actor" and stores longitude/latitude/height or ECEF — https://cesium.com/learn/unreal/unreal-placing-objects/ | UE5's "double-precision coordinates for its CPU-side vector and matrix types" plus origin rebasing: `CesiumOriginShift` on the pawn moves the georeference origin, "it is essential that every object in the level have a CesiumGlobeAnchorComponent", and by default the origin shifts "when entering a new sub-level" (same page). The class reference: https://cesium.com/learn/cesium-unreal/ref-doc/classUCesiumOriginShiftComponent.html |
| **Cesium for Unity** | "The CesiumGlobeAnchor will maintain the double-precision global coordinates for the parent game object"; content near the georeference origin is "the same as adding them to any other Unity scene" — https://www.cesium.com/learn/unity/unity-placing-objects/ | Unity's floats are "insufficient to represent accurate vertex positions on a global scale". Origin shifting keeps the origin near the camera, and without anchors objects "get misplaced" after a shift (same page) |
| **ArcGIS Maps SDK for Unity** | `ArcGISLocationComponent` "is used to place an GameObject at specific geographic/projected coordinates", with ground / absolute / relative-to-ground modes — https://developers.arcgis.com/unity/maps/location-component/ | Unity's high-precision framework: "the HPRoot component is automatically added to set the Origin position". `HPTransform` (child of HPRoot) converts double to float (same page) |
| **deck.gl** | no engine objects. Everything is a layer: `ScenegraphLayer` "renders a number of instances of a complete glTF scenegraph", per item `getPosition`, `getOrientation` ([pitch, yaw, roll]°), `getScale`, `getTranslation` ("[x, y, z] in meters"), `getTransformMatrix` (overrides the rest); glTF animations via `_animations` — https://deck.gl/docs/api-reference/mesh-layers/scenegraph-layer. `SimpleMeshLayer` does the same for one mesh — https://deck.gl/docs/api-reference/mesh-layers/simple-mesh-layer | local data in `meter-offsets` "from a reference geo-location that is specified by coordinateOrigin" (x east, y north, z up). The offset systems "trade accuracy for performance by approximating the projection with a linearized local projection system", and for lack of 64-bit floats "deck.gl may apply a dynamic translation ... determined by the viewport" — https://deck.gl/docs/developer-guide/coordinate-systems. The hybrid 32-bit offset mode replaced emulated fp64 as the default — https://medium.com/vis-gl/how-sometimes-assuming-the-earth-is-flat-helps-speed-up-rendering-in-deck-gl-c43b72fd6db4 and https://deck.gl/docs/developer-guide/fp64 |
| **CesiumJS** | a model or particle system gets a `modelMatrix` from `Transforms.eastNorthUpToFixedFrame` ("a 4x4 transformation matrix from a reference frame with an east-north-up axes centered at the provided origin") or `headingPitchRollToFixedFrame` — https://cesium.com/learn/cesiumjs/ref-doc/Transforms.html | relative-to-center (RTC: vertices relative to a tile or model centre, e.g. glTF's `CESIUM_RTC`) and relative-to-eye (RTE: the eye subtracted on the GPU from a double split into two floats, `EncodedCartesian3`), after Ohlarik's "Precisions, Precisions" — https://help.agi.com/AGIComponents/html/BlogPrecisionsPrecisions.htm, https://github.com/liwcv/glTF/blob/master/extensions/1.0/Vendor/CESIUM_RTC/README.md, https://community.cesium.com/t/does-cesium-render-relative-to-center-or-relative-to-eye/8596 |
| **Google Photorealistic 3D Tiles in Unreal** | through Cesium for Unreal, as above (deck.gl's `Tile3DLayer` also has "a Google 3D Tiles example" — docs/research/DATAVIZ-LAYERS.md) | as Cesium |

What they chose and why:

- **Engine plugins (Cesium for Unreal/Unity, ArcGIS for Unity) chose the anchor and a local frame.** Engine content
  keeps the engine's own tools (physics, animation, materials, particles) and works in local metres. The plugin adds one
  component per object and keeps the local origin near the camera. They did not build a "model layer". The engine
  already is one.
- **Data libraries (deck.gl, kepler.gl, CesiumJS primitives) chose data-driven layers.** One layer draws thousands of
  items and does the precision trick itself, in a local offset frame from an origin (deck.gl) or RTC/RTE (Cesium).
- **vvvv is both an engine and a data tool**, so VL.Globe needs both ways, as docs/DESIGN-NODES-3.md section 1 already
  concluded. VL.Globe's camera-relative frame is RTE done on the CPU for the whole scene: Stride gets `position - eye`.
  GlobePositionComponent is RTC per entity (the anchor in double, the children in float metres). Cesium for Unreal
  needs origin rebasing, but VL.Globe does not: its origin is always the eye, so nothing has to be rebased.

## 4. The options for VL.Globe

| | option | precision under the camera-relative frame | cost to build | how a user patches it | risk |
|---|---|---|---|---|---|
| **a** | Scene + GlobePositionComponent per entity (exists) | exact: anchor in double, `position - eye` in double, then float near 0 | none | Model/Sphere/particle entity + GlobePositionComponent into its Components → Scene | one component per object: fine for 1-100 objects, not for 10,000 (one entity each, a TransformLink each) |
| **b** | an anchor with children in local metres: "GlobeAnchor" | exact at the anchor; children are float metres, 0.3 mm at 5 km from it. The ENU plane leaves the sphere by d²/2R (0.2 m at 1.6 km, 7.8 m at 10 km), so content much wider than a few km needs (c)'s per-item positions or more anchors | mostly exists: GlobePositionComponent already does this; needs a help patch, and perhaps a `Group`-like node | build any Stride scene in metres (+X east, +Y up, -Z north) as children of one anchored entity: FUSE particles, Text3D, physics, FileModel | low. Only the DEM is read at the anchor, so children do not follow the ground. The local axes must be learned (Stride's -Z is north) |
| **c1** | instancing with vvvv's own nodes, positions via a VL.Globe helper | exact if the matrices are **relative to the anchor**: offsets computed in double (ECEF difference rotated into the anchor's ENU, curvature included), stored as float metres. Broken if built with `ToGlobe` (absolute: 0.4-0.8 m steps, and drawn around the camera under GlobeCamera) | small: one static node, e.g. `ToLocal (anchor, coordinate, height) → Vector3 metres` and a spread form | features → `ToLocal` per item → `TransformSRT` → Spread<Matrix> → `InstancingSpreadComponent` on an entity with GlobePositionComponent at the anchor, `ColorPerInstance` on its material. Exactly vvvv's own help idioms | per-item terrain height needs the DEM on the CPU (`GroundAt` exists inside). Stride's culling bounding box of a camera-relative instanced entity was not checked **[unverified]**. Datasets spanning continents: the anchor stays exact and float metres up to ~6000 km keep ~0.5 m, so global sets want a few anchors or (c2) |
| **c2** | a model layer in Input (deck.gl's ScenegraphLayer): Stride `Model` + dataset → one layer | exact: the layer computes per-item camera-relative matrices itself, every frame, from double (RTE per item), as the tiles do now | medium to large: per-frame matrix upload, materials, the Environment's light, picking, shadows, per-item ground height, the layer order | `ModelLayer (Model, Features or Coordinates, Size, Color, Rotation ...)` → Input, the same pins as MarkerStyle and friends | medium. Either it reuses Stride's instancing (`InstancingUserArray` on an internal entity, which gets Stride's PBR and shadows for free) or it draws through our own renderer (consistent with our layers, but then Stride materials must be reimplemented). The first is the cheaper and safer variant |
| **d** | VL.Globe's frame exposed to ShaderFX (`GeoToView`) | for global per-vertex data (wind particles over the planet) the GPU needs RTE: the eye as two floats (high/low), as Cesium's `EncodedCartesian3`, or positions in local metres relative to an anchor near the eye | medium: ShaderFX nodes (`ValueIn` for eye high/low + an ENU rotation; an SDSL function lon/lat/h → camera-relative) plus documentation | inside a FUSE/ShaderFX graph: `GeoToView(lon, lat, h)` replaces `World` for that position | high for little gain now. Most user shaders can run in (b)'s local metres instead. The double-to-float split and the double precision of lon/lat on the GPU need care (float lon/lat is ~1 m) |
| **e** | Stride content inside the globe's layer order and depth | — | large | — | what breaks today: (1) opaque Scene entities draw before our vector layers (Opaque stage, before our transparent-stage renderer) and write the scene depth, so roads and buildings are hidden behind models correctly, and models hide behind terrain tiles correctly. (2) Transparent user content (additive particles, alpha) draws in the same transparent stage as our layers with read-only depth, and **our buildings' depth lives in a private copy**, so particles behind a building show through it **[inferred from NOTES.md, not tested]**. (3) A model cannot sit "between" two of our layers (under the labels, above the roads). (4) Our labels may draw over nearer models, depending on how they test depth **[unverified]**. Fixes: draw the vector layers in the Opaque stage, where depth is writable (docs/RESEARCH-STRIDE.md item 4), or write the buildings' depth back to the scene's |

## 5. Recommendation

**Connect first, build little.** vvvv already has everything for drawing (instancing, ShaderFX, FUSE, models, text).
What it lacks is only **where on the earth, in numbers the GPU can hold**. That is the one thing VL.Globe should own,
in the two forms every engine surveyed uses: an anchor with a local metre frame (the engine plugins' choice), and a
data-driven layer (deck.gl's choice) only where a dataset with lon/lat makes it worth it.

Order:

1. **Smallest first step: (b) + (c1).** Document what already works and add one helper:
   - A help patch, `HowTo Build a scene in metres at a place`: one entity with GlobePositionComponent and Stride content
     as its children (a FileModel, Text, a GPU particle system), in metres, with the axes named.
   - A static node `ToLocal [Globe]` (name to be decided): anchor Coordinate + Coordinate(s) + heights → `Vector3`
     metres in the anchor's east-up-south frame, computed in double with the earth's curvature. This is deck.gl's
     `meter-offsets`/`coordinateOrigin`, but exact rather than linearised. Its inverse, `FromLocal`, for picking.
   - A second help patch, `HowTo Instance a model per feature`: features → ToLocal → TransformSRT → Spread<Matrix> →
     `InstancingSpreadComponent` (+ `ColorPerInstance`) on an anchored entity. This uses only vvvv's own nodes, so users
     learn the Stride idioms they already know.
   - Tests: a CPU test of ToLocal against `Place` (the same point, two paths, double), and a GPU readback test that an
     instanced item 5 km from its anchor lands on the right pixel at street level (the package-testing ladder's
     shader-readback rung).
2. **Then (c2), the model layer in Input**, when a user has a dataset of thousands of items, or of items spread over
   more than one region, or needing per-item ground height. Build it on Stride's instancing inside the layer, with
   matrices made camera-relative per frame in double, so Stride's materials, lights and shadows come for free. Its
   pins follow the existing GlobeStyle family (docs/DESIGN-DATAVIZ.md).
3. **(e) when someone sees it**: the transparent-content-behind-buildings case is the first one likely to be reported.
   The fix belongs to the opaque-stage experiment of docs/RESEARCH-STRIDE.md item 4.
4. **(d) last, or never.** Revisit only for planet-wide GPU simulations (wind, ocean currents) that cannot live in one
   anchor's metres.

What VL.Globe should **not** do: rebuild particles, materials or model loading of its own. Stride and FUSE have them.
It should also not expose the eye to users as a pin. The 2026-11-21 cycle (docs/ARCHITECTURE.md) is why the TransformLink
exists.

## 6. Open questions for the maintainer

1. Is the anchor + local metres way (b) the right thing to teach first, before any new layer? It needs almost no code,
   but it asks users to think in a local frame.
2. Name and frame of the helper: `ToLocal`/`FromLocal`, or `ToMetres`? Should it output Stride's frame (+X east, +Y up,
   -Z north, as GlobePositionComponent's children) or deck.gl's (x east, y north, z up)? Stride's frame avoids a
   conversion in the patch.
3. Should children of an anchored entity optionally follow the terrain (a per-child ground clamp), or is per-item ground
   height a reason to use the model layer (c2)?
4. Model layer (c2): Stride instancing inside (Stride materials, shadows, but outside our layer order), or our own
   renderer (in our order and depth, but materials would be ours)? This document recommends the first.
5. Which real case comes first: models per feature (trees, wind turbines, vehicles), particles at one place (a fire, a
   launch), or planet-wide particles? The answer decides whether (d) is ever needed.
6. Should GlobeWindow's Scene accept FUSE content directly (it already does as entities), and should one FUSE example
   ship in VL.Globe's help? That would make VL.Fuse a help-only dependency.
