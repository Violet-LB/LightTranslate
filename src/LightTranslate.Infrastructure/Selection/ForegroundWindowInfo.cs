namespace LightTranslate.Infrastructure.Selection;

public sealed record ForegroundWindowInfo(nint Handle, uint ProcessId, string ProcessName);

