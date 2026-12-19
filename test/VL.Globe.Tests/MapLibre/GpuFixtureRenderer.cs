using Stride.Core.IO;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Shaders;
using Stride.Shaders.Compiler;
using Matrix = Stride.Core.Mathematics.Matrix;
using Vector4 = Stride.Core.Mathematics.Vector4;
using Color4 = Stride.Core.Mathematics.Color4;
using Vector3 = Stride.Core.Mathematics.Vector3;

namespace VL.Globe.Tests.MapLibre;

// MapLibre's render tests drawn by the GPU path (ROADMAP 4d), offscreen in the test host: a D3D11
// device of its own, shaders\GlobeVector.sdsl compiled by Stride's EffectCompiler from the repo,
// the same buckets (VectorBucketBuilder) and draw list (VectorDrawList) and renderer
// (VectorRenderer.DrawFrame) the globe uses - only flat: the buckets on the Mercator plane, seen
// straight down by GL JS's own camera (a 0.6435 rad vertical field of view), and in sRGB, as GL JS
// blends.
internal static class GpuFixtureRenderer
{
    sealed class Gpu
    {
        public required GraphicsDevice Device;
        public required GraphicsContext Context;
        public required EffectInstance Effect, SymbolEffect, CircleEffect, FogEffect, DepthEffect, ShadowEffect, ShadowEffectMS;
        // fades off, as MapLibre's render tests run (fadeDuration 0): every label placed in its first frame
        public readonly VectorRenderer Renderer = new() { GlOutlines = true, FadeDuration = 0, Ao = 0 };
    }

    static readonly Lazy<Gpu> Shared = new(Create);
    static readonly object Lock = new();
    const double Fov = 0.6435011087932844;   // GL JS's transform: 2 atan(0.75 / ... ) - its default fov

    static Gpu Create()
    {
        var device = GraphicsDevice.New(DeviceCreationFlags.None, GraphicsProfile.Level_11_0);
        // GlobeVector and the two Stride shaders it inherits, from the repo and the Stride package
        string repo = RenderHarness.RepoRoot();
        var dir = Path.Combine(Path.GetTempPath(), "vlglobe-shaders-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        foreach (var f in new[] { "GlobeVector.sdsl", "GlobeSymbol.sdsl", "GlobeCircle.sdsl", "GlobeFog.sdsl", "GlobeShadowBase.sdsl", "GlobeShadow.sdsl", "GlobeShadowMS.sdsl" }) File.Copy(Path.Combine(repo, "shaders", f), Path.Combine(dir, f), overwrite: true);
        var nuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var assets = Path.Combine(nuget, "stride.graphics", "4.2.1.2487", "stride", "Assets");
        foreach (var f in new[] { "ShaderBase.sdsl", "ShaderBaseStream.sdsl" }) File.Copy(Path.Combine(assets, f), Path.Combine(dir, f), overwrite: true);
        File.WriteAllText(Path.Combine(dir, "GlobeTileDepth.sdsl"), GlobeTileDepthShader);
        var compiler = new EffectCompiler(new FileSystemProvider(null, dir)) { UseFileSystem = true };
        compiler.SourceDirectories.Add(dir);
        var parameters = new CompilerParameters();
        parameters.EffectParameters.Platform = GraphicsPlatform.Direct3D11;
        parameters.EffectParameters.Profile = GraphicsProfile.Level_11_0;
        EffectInstance Compile(string name)
        {
            var result = compiler.Compile(new ShaderMixinSource { Name = name, Mixins = { new ShaderClassSource(name) } },
                parameters.EffectParameters, parameters).WaitForResult();
            if (result.CompilationLog.HasErrors)
                throw new InvalidOperationException($"{name} does not compile: " + string.Join("; ", result.CompilationLog.Messages.Select(m => m.Text)));
            var effect = new EffectInstance(new Effect(device, result.Bytecode));
            effect.UpdateEffect(device);
            return effect;
        }
        return new Gpu { Device = device, Context = new GraphicsContext(device), Effect = Compile("GlobeVector"), SymbolEffect = Compile("GlobeSymbol"), CircleEffect = Compile("GlobeCircle"), FogEffect = Compile("GlobeFog"), DepthEffect = Compile("GlobeTileDepth"),
            // compiled here so a shadow shader that does not compile fails the tests, not vvvv (2026-11-24: an SDSL "override" did)
            ShadowEffect = Compile("GlobeShadow"), ShadowEffectMS = Compile("GlobeShadowMS") };
    }

    /// <summary>The fog alone over a transparent target, read back (RGBA, premultiplied).</summary>
    public static byte[] RenderFog(Matrix view, Matrix projection, Vector3 globeCentre, float radius, Fog fog, int width, int height)
    {
        lock (Lock)
        {
            var gpu = Shared.Value;
            using var target = Texture.New2D(gpu.Device, width, height, PixelFormat.R8G8B8A8_UNorm, TextureFlags.RenderTarget | TextureFlags.ShaderResource);
            var cl = gpu.Context.CommandList;
            cl.SetRenderTargetAndViewport(null, target);
            cl.Clear(target, new Color4(0, 0, 0, 0));
            using var pass = new FogPass();
            pass.Draw(cl, gpu.Context, gpu.FogEffect, view, projection, globeCentre, radius, fog);
            return target.GetData<byte>(cl);
        }
    }

    /// <summary>The test's own device, for GpuVectorTiles' uploads; use it under <see cref="Locked"/>.</summary>
    public static GraphicsDevice Device => Shared.Value.Device;
    public static T Locked<T>(Func<T> work) { lock (Lock) return work(); }

    // The globe's own tiles, depth only: in vvvv they are in the scene's depth before the vector frame is
    // drawn, and hide whatever lies under them (ROADMAP 4h - without them no probe could show the sinking)
    const string GlobeTileDepthShader = """
        shader GlobeTileDepth : ShaderBase
        {
            cbuffer PerDraw { stage float4x4 GtWorldViewProjection; }
            stage stream float3 GtPosition : POSITION;
            stage override void VSMain() { streams.ShadingPosition = mul(float4(streams.GtPosition, 1), GtWorldViewProjection); }
            stage override void PSMain() { streams.ColorTarget = float4(0, 0, 0, 0); }
        };
        """;

    static void DrawGlobeTileDepth(Gpu gpu, CommandList cl, IEnumerable<TileKey> tiles, D3 eye, float radius, Matrix view, Matrix projection, TerrainTiles? terrain = null)
    {
        var effect = gpu.DepthEffect;
        ParameterKey? key = null;
        foreach (var cb in effect.Effect.Bytecode.Reflection.ConstantBuffers)
            foreach (var m in cb.Members)
                if (m.KeyInfo.KeyName == "GlobeTileDepth.GtWorldViewProjection") key = m.KeyInfo.Key;
        var wvpKey = (ValueParameterKey<Matrix>)(key ?? throw new InvalidOperationException("GtWorldViewProjection not found"));
        var pipeline = new MutablePipelineState(gpu.Device);
        var s = pipeline.State;
        s.SetDefaults();
        s.InputElements = new[] { new InputElementDescription { SemanticName = "POSITION", SemanticIndex = 0, Format = PixelFormat.R32G32B32_Float, InputSlot = 0, AlignedByteOffset = 0, InputSlotClass = InputClassification.Vertex } };
        s.BlendState = BlendStates.ColorDisabled;
        s.DepthStencilState = DepthStencilStates.Default;
        s.RasterizerState = RasterizerStates.CullNone;
        s.PrimitiveType = PrimitiveType.TriangleList;
        s.RootSignature = effect.RootSignature;
        s.EffectBytecode = effect.Effect.Bytecode;
        s.Output.CaptureState(cl);
        pipeline.Update();
        foreach (var tile in tiles)
        {
            // under terrain as GlobeNode builds them: the same heights the GPU's layers are raised by
            var height = terrain is null ? null : terrain.HeightOf(tile, terrain.For(tile));
            var (centre, offsets, _, _) = TileGeometry.RelativeVertices(tile, height, GpuVectorTiles.SkirtMetres(tile));
            var positions = offsets.Select(o => o * radius).ToArray();
            var indices = TileGeometry.IndicesFor(tile, terrain is not null);
            using var vb = global::Stride.Graphics.Buffer.Vertex.New(gpu.Device, positions);
            using var ib = global::Stride.Graphics.Buffer.Index.New(gpu.Device, indices);
            var world = Matrix.Translation(TileGeometry.Translation(centre, radius, eye));
            effect.Parameters.Set(wvpKey, world * view * projection);
            cl.SetPipelineState(pipeline.CurrentState);
            cl.SetVertexBuffer(0, vb, 0, 12);
            cl.SetIndexBuffer(ib, 0, false);
            effect.Apply(gpu.Context);
            cl.DrawIndexed(indices.Length);
        }
    }

    /// <summary>A globe frame as vvvv draws it (on the sphere, linearised, lifted, fogged) over an opaque ground, read back RGBA.
    /// With <paramref name="globeTiles"/>, those tiles' depth first, as the globe's own tiles are in vvvv's scene.</summary>
    public static byte[] RenderGlobe(VectorRenderer.Frame frame, Matrix view, Matrix projection, int width, int height, bool fog, IEnumerable<TileKey>? globeTiles = null,
        MultisampleCount samples = MultisampleCount.None, VectorRenderer.SceneLight? light = null, TerrainTiles? terrain = null)
    {
        lock (Lock)
        {
            var gpu = Shared.Value;
            // vvvv's SceneWindow draws multisampled: a discard at a clip edge behaves differently there. VLGLOBE_SRGB=1: an
            // sRGB target and linear colours, as vvvv's linear pipeline blends (2026-12-19: thin text paler there)
            bool srgb = Environment.GetEnvironmentVariable("VLGLOBE_SRGB") == "1";
            var format = srgb ? PixelFormat.R8G8B8A8_UNorm_SRgb : PixelFormat.R8G8B8A8_UNorm;
            var targetDesc = TextureDescription.New2D(width, height, format, TextureFlags.RenderTarget | TextureFlags.ShaderResource); targetDesc.MultisampleCount = samples;
            using var target = Texture.New(gpu.Device, targetDesc);
            var depthDesc = TextureDescription.New2D(width, height, PixelFormat.D24_UNorm_S8_UInt, TextureFlags.DepthStencil); depthDesc.MultisampleCount = samples;
            using var depth = Texture.New(gpu.Device, depthDesc);
            var cl = gpu.Context.CommandList;
            cl.SetRenderTargetAndViewport(depth, target);
            cl.Clear(target, new Color4(0.2f, 0.2f, 0.2f, 1));
            cl.Clear(depth, DepthStencilClearOptions.DepthBuffer | DepthStencilClearOptions.Stencil, 1, 0);
            if (globeTiles != null) DrawGlobeTileDepth(gpu, cl, globeTiles, frame.Eye!.Value, frame.Radius, view, projection, terrain);
            // one frame: every label placed in it; with a light, its shadows as vvvv draws them
            var renderer = new VectorRenderer { FadeDuration = 0, Light = light };
            renderer.DrawFrame(cl, gpu.Context, gpu.Effect, gpu.SymbolEffect, gpu.CircleEffect, view, projection, height, frame, renderer.Lift, linearize: srgb, flat: false,
                shadowEffect: gpu.ShadowEffect, shadowEffectMS: gpu.ShadowEffectMS);
            if (fog && VectorRenderer.FogOf(frame) is { } f)
            {
                using var pass = new FogPass();
                pass.Draw(cl, gpu.Context, gpu.FogEffect, view, projection, (-frame.Eye!.Value).ToVector3(), frame.Radius, f);
            }
            if (samples == MultisampleCount.None) return target.GetData<byte>(cl);
            using var resolved = Texture.New2D(gpu.Device, width, height, format, TextureFlags.ShaderResource);
            cl.CopyMultisample(target, 0, resolved, 0);
            return resolved.GetData<byte>(cl);
        }
    }

    public static byte[] Render(MapStyleDocument style, int width, int height, double pixelRatio) => Render(style, width, height, pixelRatio, null);

    public static byte[] Render(MapStyleDocument style, int width, int height, double pixelRatio, VectorRenderer.SceneLight? light, float ao = 0)
    {
        lock (Lock)
        {
            // the buildings' light, as vvvv's Draw reads it from the scene (ROADMAP 6b); none in MapLibre's fixtures
            var renderer = Shared.Value.Renderer;
            renderer.Light = light;
            renderer.Ao = ao;
            try { return RenderCore(style, width, height, pixelRatio); }
            finally { renderer.Light = null; renderer.Ao = 0; }
        }
    }

    static byte[] RenderCore(MapStyleDocument style, int width, int height, double pixelRatio)
    {
        var gpu = Shared.Value;
        style.PixelRatio = pixelRatio;   // the sprite's @2x
        int w = (int)Math.Floor(width * pixelRatio), h = (int)Math.Floor(height * pixelRatio);
        double zoom = style.Zoom;
        double worldSize = 512 * Math.Pow(2, zoom) * pixelRatio;                // device px per world (1 wide)
        double cx = (style.CenterLon + 180) / 360, cy = TileGeometry.MercatorY(style.CenterLat);
        double distance = h / 2.0 / Math.Tan(Fov / 2) / worldSize;                // the eye above the plane, in world units
        // GL JS's bearing turns the map under the camera: the view turned about the vertical through the
        // centre (the eye is above it); the tiles cover the turned screen's bounding box
        double bearing = style.Bearing * Math.PI / 180;
        double screenHalfW = w / 2.0 / worldSize, screenHalfH = h / 2.0 / worldSize;
        double halfW = Math.Abs(screenHalfW * Math.Cos(bearing)) + Math.Abs(screenHalfH * Math.Sin(bearing));
        double halfH = Math.Abs(screenHalfW * Math.Sin(bearing)) + Math.Abs(screenHalfH * Math.Cos(bearing));

        var layers = Enumerable.Range(0, style.Layers.Count).Select(i => GpuStyleLayer.Of(style, i)).Where(l => l != null).Select(l => l!).ToList();
        var ctx = new StyleContext { Zoom = zoom, GlobalState = style.GlobalState };
        var tiles = new List<GpuTile>();
        // per source: the tiles GL JS would pick (the floored zoom for the source's tile size, clamped,
        // overscaled past maxzoom), wrapped copies shifted by whole worlds
        var bySource = new Dictionary<string, List<(GpuTile tile, double shift)>>();
        List<(GpuTile tile, double shift)> Cover(StyleSource source, IReadOnlyList<GpuStyleLayer> sourceLayers, bool background)
        {
            var (minZoom, maxZoom, tileSize) = source switch
            {
                VectorSource v => (v.MinZoom, v.MaxZoom, v.TileSize),
                _ => (0, 18, 512),
            };
            var list = new List<(GpuTile, double)>();
            int ideal = Math.Max(0, (int)Math.Floor(zoom + Math.Log2(512.0 / tileSize)));
            if (ideal < minZoom) return list;
            int z = Math.Min(ideal, maxZoom), n = 1 << z;
            int y0 = Math.Max(0, (int)Math.Floor((cy - halfH) * n)), y1 = Math.Min(n - 1, (int)Math.Floor((cy + halfH) * n - 1e-9));
            int x0 = (int)Math.Floor((cx - halfW) * n), x1 = (int)Math.Floor((cx + halfW) * n - 1e-9);
            for (int ty = y0; ty <= y1; ty++)
                for (int tx = x0; tx <= x1; tx++)
                {
                    var key = new TileKey(z, ((tx % n) + n) % n, ty);
                    var bucket = background
                        ? VectorBucketBuilder.BackgroundBucket(key, VectorProjection.Mercator)
                        : VectorBucketBuilder.Build(style, source, sourceLayers, false, key, true, null, out _, VectorProjection.Mercator,
                            overscale: 1 << (ideal - z));   // GL JS's overscaling past the source's maxzoom
                    if (bucket is null) continue;
                    var tile = GpuTile.Upload(gpu.Device, bucket);
                    tiles.Add(tile);
                    list.Add((tile, Math.Floor((double)tx / n)));
                }
            return list;
        }
        foreach (var group in layers.Where(l => l.Type != "background").GroupBy(l => l.Layer.Source!))
            bySource[group.Key] = Cover(style.Sources[group.Key], group.ToList(), false);
        List<(GpuTile tile, double shift)>? backgrounds = null;

        var frame = new VectorRenderer.Frame { Radius = 1, CameraToCenter = (float)distance, PixelRatio = (float)pixelRatio };
        // the glyphs the labels placed and the icons, one atlas each for the style, made as the globe makes them
        Texture? atlas = layers.Any(l => l.IsSymbol)
            ? AtlasTexture.Refresh(gpu.Device, null, style.GlyphStore.Atlas, GlyphAtlas.Width, PixelFormat.R8_UNorm, frame) : null;
        Texture? images = layers.Any(l => l.IconImage != null)
            ? AtlasTexture.Refresh(gpu.Device, null, style.SpriteStore.Atlas, ImageAtlas.Width, PixelFormat.R8G8B8A8_UNorm, frame) : null;
        foreach (var layer in layers)
        {
            if (layer.IsCircle)
            {
                if (layer.CircleUniforms(ctx) is not { } circlePaint || !bySource.TryGetValue(layer.Layer.Source!, out var circled)) continue;
                foreach (var (tile, shift) in circled)
                {
                    var at = Matrix.Translation((float)(tile.Bucket.Centre.X + shift - cx), (float)(tile.Bucket.Centre.Y + cy), (float)(tile.Bucket.Centre.Z - distance));
                    VectorDrawList.AddCircleLayer(frame.Items, layer, circlePaint, new[] { (tile, new Vector4(0, 0, 1, 1)) }, _ => at,
                        linearize: false, distance, pixelRatio);
                }
                continue;
            }
            if (layer.IsSymbol)
            {
                if (!layer.SymbolUniforms(ctx, out var paint) || !bySource.TryGetValue(layer.Layer.Source!, out var labelled)) continue;
                var iconPaint = layer.IconUniforms(ctx);
                var placing = new List<(GpuTile, Matrix)>();
                foreach (var (tile, shift) in labelled)
                {
                    var at = Matrix.Translation((float)(tile.Bucket.Centre.X + shift - cx), (float)(tile.Bucket.Centre.Y + cy), (float)(tile.Bucket.Centre.Z - distance));
                    VectorDrawList.AddSymbolLayer(frame.Items, layer, paint, new[] { (tile, new Vector4(0, 0, 1, 1)) }, _ => at,
                        linearize: false, atlas, distance, pixelRatio, iconPaint, images, allowNearest: true);
                    placing.Add((tile, at));
                }
                // placed from the top of the style down
                frame.Labels.Insert(0, new LabelPlacement.Layer(layer.Index, placing, (float)paint.Size));
                continue;
            }
            if (!layer.Uniforms(ctx, out var color, out var lineWidth, out var outline)) continue;
            List<(GpuTile tile, double shift)> list;
            if (layer.Type == "background")
                list = backgrounds ??= Cover(new GeoJsonSource(), Array.Empty<GpuStyleLayer>(), true);
            else if (!bySource.TryGetValue(layer.Layer.Source!, out list!)) continue;
            // one tile at a time: a wrapped copy is the same buffers with another translation
            foreach (var (tile, shift) in list)
            {
                var world = Matrix.Translation((float)(tile.Bucket.Centre.X + shift - cx), (float)(tile.Bucket.Centre.Y + cy), (float)(tile.Bucket.Centre.Z - distance));
                VectorDrawList.AddLayer(frame.Items, layer, color, lineWidth * pixelRatio, outline,
                    new[] { (tile, new Vector4(0, 0, 1, 1)) }, _ => world, linearize: false);
            }
        }

        var target = Texture.New2D(gpu.Device, w, h, PixelFormat.R8G8B8A8_UNorm, TextureFlags.RenderTarget | TextureFlags.ShaderResource);
        var depth = Texture.New2D(gpu.Device, w, h, PixelFormat.D24_UNorm_S8_UInt, TextureFlags.DepthStencil);
        try
        {
            var cl = gpu.Context.CommandList;
            cl.SetRenderTargetAndViewport(depth, target);
            cl.Clear(target, new Color4(0, 0, 0, 0));
            cl.Clear(depth, DepthStencilClearOptions.DepthBuffer | DepthStencilClearOptions.Stencil, 1, 0);
            // the eye at the origin looking down -z, north up: the view is the identity, as the globe's
            // camera-relative view is a rotation only
            var projection = Matrix.PerspectiveFovRH((float)Fov, (float)w / h, (float)(distance * 0.01), (float)(distance * 100));
            // GL's framebuffer is y up, D3D's y down: an edge exactly through a row of pixel centres goes
            // to the other side (the top-left rule, read back flipped). A bevel's flat edges came out a
            // row off, the top one row higher, the bottom one lower (line-miter-limit/default). Moved
            // down 1/256 px - more than this chain's float error, which hid 1/1024 - ties fall as in GL.
            projection.M32 += 2f / 256 / h;
            gpu.Renderer.DrawFrame(cl, gpu.Context, gpu.Effect, gpu.SymbolEffect, gpu.CircleEffect, Matrix.RotationZ((float)bearing), projection, h, frame, lift: 0, linearize: false, flat: true);
            var px = target.GetData<byte>(cl);
            // render.test.ts un-premultiplies by division into a Uint8Array, which truncates
            for (int i = 0; i < px.Length; i += 4)
            {
                double a = px[i + 3] / 255.0;
                if (a == 0) continue;
                for (int k = 0; k < 3; k++) px[i + k] = (byte)((int)(px[i + k] / a) & 0xFF);
            }
            return px;
        }
        finally
        {
            target.Dispose();
            depth.Dispose();
            atlas?.Dispose();
            images?.Dispose();
            foreach (var t in tiles) t.Dispose();
        }
    }
}
