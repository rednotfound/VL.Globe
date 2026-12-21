using Stride.Engine;

namespace VL.Globe;

// The Environment pin (docs/DESIGN-NODES-3.md, 2026-12-21): the light's entity hangs under the globe's root, so it is in
// whatever scene the globe is in - Stride lights the user's models by it - and the renderer lights the buildings by it.
// With no light connected, or the one connected switched off, the globe hangs a DirectionalLight of its own at its
// defaults (the user, the same day: "不接灯的时候，不就是用我们的默认那个灯吗"): the buildings AND the models in Scene are
// lit as by that node unconnected - one rule for both, where before only the buildings had a default.
// A light already hung elsewhere (wired into two globes) stays where it is and lights only the first; said once in the log.
public sealed partial class GlobeNode
{
    GlobeLight? _environment;
    readonly DirectionalLightNode _defaultLightNode = new();
    GlobeLight? _defaultLight;

    void SetEnvironment(GlobeLight? light)
    {
        bool lit = light?.Entity.Get<LightComponent>() is { Enabled: true, Intensity: > 0 };
        var want = lit ? light! : DefaultLight();
        if (ReferenceEquals(want, _environment)) return;
        if (_environment is { } old && old.Entity.Transform.Parent == _root.Transform)
            _root.Transform.Children.Remove(old.Entity.Transform);
        _environment = want;
        if (want.Entity.Transform.Parent is null) _root.Transform.Children.Add(want.Entity.Transform);
        else if (want.Entity.Transform.Parent != _root.Transform)
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(_logger, "Globe: {Light} lights another globe already - wire it into one", want);
        _gpu.EnvironmentLight = want;
    }

    GlobeLight DefaultLight()
    {
        if (_defaultLight is null)
        {
            _defaultLight = _defaultLightNode.Update();
            _defaultLight.Entity.Name = "Default light";
        }
        return _defaultLight;
    }

    /// <summary>The light the globe is lit by: the Environment's, or its own DirectionalLight at its defaults.</summary>
    internal GlobeLight? LitBy => _environment;
}
