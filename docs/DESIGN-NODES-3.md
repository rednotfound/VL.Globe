# What goes in where: Input, Scene, Environment (decided 2026-12-21)

Round 3 of the node design (round 1: DESIGN-NODES.md, round 2: DESIGN-NODES-2.md). It started with a light. The
buildings' default light was fixed inside the shader. The user stopped it there: "所有的逻辑...都得 follow 一个节点编辑器
VVVV 的这种思考方式". A light is a node in the patch: `DirectionalLight [Globe.Lights]`, DESIGN-LIGHT.md "Built 2026-12-21".

That raised the question this document answers, in the user's words. Where does a light go? Where do a plane, a rocket
or a particle emitter go? Where does GIS data go? "居然不是 light，但是是一个 scene，这个有点令人困惑". And with the
package's direction stated: a globe visualisation engine in the manner of deck.gl, where data comes in and is drawn,
much of it in 3D.

## 1. The survey (each library's own documentation, read 2026-12-21)

| library | content in map coordinates | environment | a 3D model / a vehicle |
|---|---|---|---|
| **deck.gl** | `layers`: "The array of Layer instances to be rendered". No other content input. Positions are `lnglat` by default in a geospatial view, altitude in metres; `meter-offsets` from a `coordinateOrigin` for local models | `effects`: LightingEffect (ambient, directional, point lights), PostProcessEffect. Lights are not layers | a layer: ScenegraphLayer "renders a number of instances of a complete glTF scenegraph", one per data item at `getPosition` |
| **CesiumJS** | `imageryLayers`, `terrainProvider`, `entities`, `dataSources`, `scene.primitives` | `scene.light` ("Defaults to a directional light from the Sun"), `skyAtmosphere`, `skyBox`, `atmosphere`, `fog`, `postProcessStages`, `shadows` | entities or primitives; a `ParticleSystem` is placed by its `modelMatrix`, built from a longitude and latitude |
| **MapLibre GL JS** | the style's `layers` | the style root's `light`, `sky`, `terrain`, `projection`: siblings of `layers`, not layers | a custom layer inside the layer order (the three.js plugin's example: `getEcefMatrix({ point: [lon, lat], height })`) |
| **ArcGIS JS** | layers and graphics | `SceneView.environment` (its contents not read) | in a layer: a point symbolised by an `ObjectSymbol3DLayer`, or a glTF mesh at a Point location in a Graphic |
| **Cesium for Unreal** | - | - | an ordinary actor in the Unreal level: "attaching a CesiumGlobeAnchor Component" with longitude, latitude and height |
| **vvvv's SceneWindow** | `Input`: one scene of entities (RootScene/Group) | lights are entities in that scene | an entity in that scene |

Two things every one of these engines does:

1. **The environment is apart from the content.** In none of them does a light enter through the same slot as a model.
   vvvv's own SceneWindow, a general 3D window, is the exception.
2. **Content has a position on the earth, and comes in two ways.** The web libraries do it data-driven: one layer draws
   thousands of items, and the conversion happens inside the layer (deck.gl, ArcGIS). The engine plugins attach a
   geographic anchor to one engine object (Cesium for Unreal; CesiumJS's entity and model matrix). vvvv is an engine,
   so VL.Globe has both.

## 2. Decided (the user, 2026-12-21: "方案2更加合理，明显更加合理很多")

| pin | what goes in | how it gets its place on the earth | example nodes |
|---|---|---|---|
| **Input** | data-driven content: everything that is a dataset in map coordinates, flat or 3D | inside the layer, from the data's longitude and latitude | OpenStreetMap, XyzTiles, VectorTiles, Geometry, FeatureLayer, Graticule, Hillshade; later 3D visualisation layers (section 4) |
| **Terrain** | the ground's shape | - | Mapterhorn, XyzTerrain |
| **Scene** | single Stride objects you patch yourself: a model, a plane, a rocket, a particle emitter | `GlobePositionComponent` on the entity (Cesium for Unreal's globe anchor); absolute scene coordinates for things not on the earth | Stride's Model, Sphere, particle systems, with GlobePositionComponent; several through Stride's `Group` |
| **Environment** | what lights and surrounds the content: lights now; sky, atmosphere, fog, effects later | - | SunLight, DirectionalLight [Globe.Lights] (a `GlobeLight`, section 2a) |

GlobeWindow's inputs, in vvvv's order: what is drawn, then where from, then the window.

`Input, Terrain, Scene, Environment, Camera, Title, Background, Enabled` (Create: `Bounds, Bound to Document`)

- `Scene` is no longer an optional pin: it is shown on every GlobeWindow, as is `Environment`.
- Moving a pin keeps saved links (they are by pin id); the help patches were migrated by
  `tools\migrations\environment-pin.py`: Scene shown, Environment added, the four lights moved from Scene to Environment.
- **A light is its own type, `GlobeLight`**, and fits Environment only (section 2a). Inside GlobeWindow, Environment goes
  to the Globe node's own `Environment` pin.
- **With nothing in Environment, or its light switched off, the globe hangs a `DirectionalLight` of its own at its
  defaults** (the user, the same day: "不接灯的时候，不就是用我们的默认那个灯吗"). The buildings and the models in Scene
  are lit as by that node unconnected: one rule for both. Before, only the buildings had a default; a model in Scene
  stood in no light. Seen in vvvv with a sphere in Stride's own lit material: centre 238 grey with no light wired, 20
  with a near-black DirectionalLight in Environment. A user's own vvvv light in Scene adds to the default; to light
  only by it, wire a GlobeLight into Environment.
- **Raster tiles and the hillshade are not lit by it, as in MapLibre**: in GL JS's shaders only fill-extrusion reads the
  style's light (`u_lightpos`), and the hillshade has its own `hillshade-illumination-*`, VL.Globe's Hillshade pins.
- Without GlobeWindow (Globe, GlobeCamera and SceneWindow wired by hand, `HowTo Build your own globe scene`), the light
  goes into the Globe node's `Environment`, models into the user's own RootScene.

### 2a. One way in: the light is a type (the user, the same day)

After the first cut, a light still fitted both Scene and Environment: it was a Stride `Entity`, and so is what Scene
takes. The user: "light 又可以放在 scene pin，又可以放在 environment pin，一般是不太有这样的设计". The engines surveyed
keep the two apart by TYPE. deck.gl's lights are effects, not layers. Cesium's `scene.light` takes a Light. vvvv does
the same itself: SceneWindow's `Post Effects` takes post effects only, and Skia's Renderer takes `ILayer`.

- `SunLight` and `DirectionalLight` output **`Light`, a `GlobeLight`**: a thin wrapper of the Stride light entity, so
  vvvv refuses the link into Scene.
- `Globe` and `GlobeWindow` take it on **`Environment`**. Globe hangs the entity under its own root, so it is in the
  scene: Stride lights the user's models in Scene by it, and its shadows cast as before.
- **The buildings are lit by the Environment's light and no other.** The scene's light collection is no longer searched
  for a first directional light (`VectorRenderer.FromEnvironment`; `ReadLight` is kept for probes only). vvvv's own
  DirectionalLight in Scene lights the user's models, not the map. One rule, no guess.
- Link-breaking: the lights' output changed from `Entity` to `Light`. The help patches were migrated by
  `tools\migrations\globe-light-type.py`. No sibling repository uses VL.Globe's lights (searched).
- Held by `DirectionalLightFacts.The_buildings_take_the_Environments_light_as_Stride_takes_it`, and seen in vvvv: the sun
  help logged "buildings lit by the Environment's light ... Sun, shadows on".

### Which pin? The question a user asks

- **Is it a dataset with longitudes and latitudes?** Use a layer in **Input**. This holds for roads, districts, points
  and flights, and later for columns, arcs and models placed per item.
- **Is it one thing you build in Stride yourself?** Use **Scene**, with GlobePositionComponent. A plane, a rocket, one
  particle emitter, a model of a building site.
- **Does it light or surround everything?** Use **Environment**. The sun, a directional light, and later sky and fog.

Particles, the user's own case: one emitter at a place goes into Scene with GlobePositionComponent (Cesium does the
same with a model matrix). An emitter per feature of a dataset is a layer, to build when asked. Particles at the scale
of space (a solar storm) go into Scene in absolute coordinates; that is not the package's core.

## 3. Where this differs, on purpose

- **From vvvv's SceneWindow**, which takes lights and models through one `Input`. A globe window has more to keep
  apart. Every geographic engine surveyed separates the environment, and the user found one slot confusing.
- **From deck.gl**, which has no slot for engine objects. In vvvv the user builds Stride scenes, and a single object
  wants a globe anchor (Cesium for Unreal), not a dataset.

## 4. The direction this sets (ROADMAP, not built)

- **3D visualisation layers, in Input.** Each is a data-driven layer in map coordinates, as deck.gl's are. Examples:
  columns, arcs, point clouds, extruded polygons.
- **A model layer** (deck.gl's ScenegraphLayer): a Stride model and a dataset (coordinates or features) become one layer
  in Input, the model stood at each item. With it, most 3D content goes in through Input. Scene stays for objects the
  user animates or builds by hand.
- **Environment nodes beyond lights.** Sky, atmosphere and fog, when asked. The fog was dropped on 2026-11-22 ("这么夸张得雾的话，我宁愿没有呢").
- The user's order still holds: GIS features before visual polish.
