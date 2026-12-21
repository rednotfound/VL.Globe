using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Rendering.Lights;
using VL.Globe.Engine.Camera;
using VL.Globe.Engine.Gpu;

namespace VL.Globe.Tests.Lighting;

// DirectionalLight [Globe.Lights] (docs/DESIGN-LIGHT.md, 2026-12-21): MapLibre's light position [r, azimuth, polar] with
// its anchor, in cycles; its direction set at draw time from GlobeCamera's frame; and the buildings' light without one
// in the scene is this node at its defaults (the user's choice A) - read the way Stride's LightProcessor reads a light.
public class DirectionalLightFacts
{
    // at longitude 0, latitude 0: up +Z, north +Y, east +X
    static GlobeView At(double heading, double tilt = 60) => new() { Longitude = 0, Latitude = 0, Height = 1000, Heading = heading, Tilt = tilt };

    static Vector3 Travels(Entity entity)
    {
        entity.Transform.UpdateWorldMatrix();
        return Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, entity.Transform.WorldMatrix));
    }

    static (Entity light, GlobeCameraFrame frame) InScene(DirectionalLightNode node, GlobeView view)
    {
        var scene = new Scene();
        var frame = new GlobeCameraFrame { View = view, Eye = view.Pose().eye };
        scene.Entities.Add(new Entity { frame });
        var light = node.Update().Entity;
        scene.Entities.Add(light);
        return (light, frame);
    }

    // the light is measured over the ground under the EYE: tilted 60 degrees from 1 km up it stands 1.7 km from the view's
    // centre at longitude 0, latitude 0 - 2.7e-4 rad of the earth's curve
    static void Near(Vector3 expected, Vector3 actual, string what, float within = 5e-4f) =>
        Assert.True((expected - actual).Length() < within, $"{what}: {actual}, expected {expected}");

    [Fact]
    public void ItsDefaultIsMapLibresLight_210_Around_From_The_Screens_Top_30_Down_From_Overhead()
    {
        // MapLibre's [1.15, 210, 30], anchor viewport: from behind the viewer, to the left, 30 degrees off the zenith
        var (light, _) = InScene(new DirectionalLightNode(), At(heading: 0));
        float s = 0.5f, c = MathF.Sqrt(3) / 2;
        var towards = new Vector3(s * -0.5f, s * -c, c);   // east -0.25, north -0.433, up 0.866
        Near(-towards, Travels(light), "heading 0");
    }

    [Fact]
    public void Viewport_turns_with_the_camera_Map_stays_over_the_map()
    {
        float s = 0.5f, c = MathF.Sqrt(3) / 2;
        var node = new DirectionalLightNode();
        var (light, frame) = InScene(node, At(heading: 90));
        // facing east: the screen's top is east, its right south
        Near(-new Vector3(s * -c, s * 0.5f, c), Travels(light), "Viewport, heading 90");
        node.Update(anchor: GlobeLightAnchor.Map);
        Near(-new Vector3(s * -0.5f, s * -c, c), Travels(light), "Map, heading 90");
        node.Update(azimuth: 0.25f, polarAngle: 0.25f, anchor: GlobeLightAnchor.Map);
        Near(-Vector3.UnitX, Travels(light), "Map, from due east at the horizon");
        frame.View = At(heading: 0);   // the camera turns: the map's light does not
        Near(-Vector3.UnitX, Travels(light), "Map after the camera turned");
    }

    [Fact]
    public void Without_a_light_in_the_scene_the_buildings_have_this_node_at_its_defaults()
    {
        foreach (var (heading, tilt) in new[] { (0.0, 0.0), (37.0, 50.0), (200.0, 60.0) })
        {
            var view = At(heading, tilt);
            var (light, frame) = InScene(new DirectionalLightNode(), view);
            var fallback = VectorRenderer.DefaultLight(view.ViewMatrix(), frame.Eye);
            Near(-fallback.TowardsLight, Travels(light), $"heading {heading}, tilt {tilt}", 1e-5f);
            Assert.Equal(Vector3.One, fallback.Color);
            Assert.Equal(0.5f, fallback.Intensity);   // Stride's 1 = GL JS's 0.5, as ReadLight maps the node's light
            Assert.False(fallback.Shadows);
            Assert.False(light.Get<LightComponent>().Type is LightDirectional { Shadow.Enabled: true });
        }
    }

    // The buildings are lit by the Environment's light and no other (docs/DESIGN-NODES-3.md): its direction as Stride's
    // LightProcessor reads the entity, its colour, GL JS's intensity; none, or switched off: the default light
    [Fact]
    public void The_buildings_take_the_Environments_light_as_Stride_takes_it()
    {
        var node = new DirectionalLightNode();
        var (entity, _) = InScene(node, At(heading: 37));
        var output = node.Update(azimuth: 0.1f, polarAngle: 0.2f, color: new Color4(1, 0.5f, 0.25f, 1), intensity: 1.5f, castShadows: true);
        var travels = Travels(entity);   // the world matrix, as TransformProcessor updates it before the draw
        var lit = VectorRenderer.FromEnvironment(output, out _);
        Assert.NotNull(lit);
        Near(-travels, lit!.Value.TowardsLight, "direction", 1e-5f);
        Assert.Equal(new Vector3(1, 0.5f, 0.25f), lit.Value.Color);
        Assert.Equal(0.75f, lit.Value.Intensity);
        Assert.True(lit.Value.Shadows);
        node.Update(enabled: false);
        Assert.Null(VectorRenderer.FromEnvironment(output, out _));
        Assert.Null(VectorRenderer.FromEnvironment(null, out _));
    }
}
