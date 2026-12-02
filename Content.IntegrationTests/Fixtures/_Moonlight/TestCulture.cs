#nullable enable
using System.Globalization;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Fixtures;

internal sealed class TestCulture : IDisposable
{
    private readonly ILocalizationManager _localization;
    private readonly CultureInfo _previous;

    // Use on the client or server thread that owns this localization manager.
    public TestCulture(ILocalizationManager localization, string culture)
    {
        _localization = localization;
        _previous = localization.DefaultCulture ?? throw new InvalidOperationException("No default test culture.");
        localization.SetCulture(CultureInfo.GetCultureInfo(culture));
    }

    public void Dispose() => _localization.DefaultCulture = _previous;
}
