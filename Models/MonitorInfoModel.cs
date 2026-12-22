namespace AuraEdge.Models;

public sealed record MonitorInfoModel(
    int Index,
    string DeviceName,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;

    public string DisplayLabel => IsPrimary
        ? $"Display {Index + 1} (Primary · {Width}×{Height})"
        : $"Display {Index + 1} ({Width}×{Height})";
}
