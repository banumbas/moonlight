// Namespace does not match folder structure: this extends the upstream manager.
#pragma warning disable IDE0130
namespace Content.Client.Parallax.Managers;

public sealed partial class ParallaxManager
{
    /// <summary>
    /// Let the original LQ unload loop release a shared HQ/LQ acquisition exactly once.
    /// Separately loaded quality layers remain in both dictionaries for the original loops.
    /// </summary>
    private void RemoveMoonlightSharedHighQualityLayers(string name)
    {
        if (_parallaxesLQ.TryGetValue(name, out var lowQualityLayers) &&
            _parallaxesHQ.TryGetValue(name, out var highQualityLayers) &&
            ReferenceEquals(lowQualityLayers, highQualityLayers))
        {
            _parallaxesHQ.Remove(name);
        }
    }
}
