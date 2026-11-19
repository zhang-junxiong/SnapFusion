namespace SnapFusion.Pin.Windows;

public static class PinNames
{
    public static string Normalize(string? value, bool allowEmpty = true)
    {
        if (value is null || value.Length > 48 || value.Any(char.IsControl))
            throw new ArgumentException("名称最多48个字符，不能包含控制字符。");
        string result = value.Trim().Normalize();
        if ((!allowEmpty && result.Length == 0) || result.Length > 48)
            throw new ArgumentException("请输入1到48个字符的名称。");
        return result;
    }
}

public sealed record PinLayoutSlot(int X, int Y, double Zoom, double Opacity, bool Topmost, bool Visible, bool Locked)
{
    public void Validate()
    {
        if (X is < -1_000_000 or > 1_000_000 || Y is < -1_000_000 or > 1_000_000 ||
            !double.IsFinite(Zoom) || Zoom is <= 0 or > 16 || !double.IsFinite(Opacity) || Opacity is < .1 or > 1)
            throw new ArgumentException("布局的位置、缩放或透明度无效。");
    }
    public static PinLayoutSlot From(PinSnapshot state) => new(state.Bounds.X, state.Bounds.Y, state.Zoom, state.Opacity, state.Topmost, state.Visible, state.Locked);
}

public sealed record PinLayoutPreset(string Name, IReadOnlyList<PinLayoutSlot> Slots)
{
    public void Validate()
    {
        if (PinNames.Normalize(Name, false) != Name || Slots is null || Slots.Count is < 1 or > 50)
            throw new ArgumentException("布局预设名称或贴图数量无效。");
        foreach (var slot in Slots) { if (slot is null) throw new ArgumentException("布局预设含空项目。"); slot.Validate(); }
    }
}
