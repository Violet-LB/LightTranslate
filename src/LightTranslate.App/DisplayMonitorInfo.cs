using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

internal sealed record DisplayMonitorInfo(
    nint Handle,
    ScreenRect Bounds,
    double DpiX,
    double DpiY,
    bool IsPrimary);
