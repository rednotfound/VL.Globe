using Stride.Engine;

namespace VL.Globe;

// The Environment pin (docs/DESIGN-NODES-3.md, 2026-12-21): the light's entity hangs under the globe's root, so it is in
// whatever scene the globe is in - Stride lights the user's models by it - and the renderer lights the buildings by it.
// A light already hung elsewhere (wired into two globes) stays where it is and lights only the first; said once in the log.
public sealed partial class GlobeNode
{
    GlobeLight? _environment;

    void SetEnvironment(GlobeLight? light)
    {
        if (ReferenceEquals(light, _environment)) return;
        if (_environment is { } old && old.Entity.Transform.Parent == _root.Transform)
            _root.Transform.Children.Remove(old.Entity.Transform);
        _environment = light;
        if (light is not null)
        {
            if (light.Entity.Transform.Parent is null) _root.Transform.Children.Add(light.Entity.Transform);
            else if (light.Entity.Transform.Parent != _root.Transform)
                Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(_logger, "Globe: {Light} lights another globe already - wire it into one", light);
        }
        _gpu.EnvironmentLight = light;
    }
}
