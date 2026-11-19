using Xunit;

namespace SnapFusion.Tests.Integration;

/// <summary>Desktop fixtures (windows/pins/sliders) that must not run concurrently with the pixel- or
/// timing-sensitive capture, frozen-window and recording tests.</summary>
[CollectionDefinition("desktop-fixtures", DisableParallelization = true)]
public sealed class DesktopFixtureCollection;