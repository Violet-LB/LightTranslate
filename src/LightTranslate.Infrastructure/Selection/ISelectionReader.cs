using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;

namespace LightTranslate.Infrastructure.Selection;

public interface ISelectionReader
{
    Task<SelectionReadResult> TryReadAsync(
        ScreenPoint releasePoint,
        CancellationToken cancellationToken);
}

