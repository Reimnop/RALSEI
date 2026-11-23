namespace Tmpx.Common;

/// <summary>The keys a font's sprite map holds a sprite under. A sprite has one for its name and one for its index in its sprite asset, with the asset's name in front,
/// and the font's default asset also has them without the asset.</summary>
public static class SpriteKeys
{
    public static string ByName(string? asset, string name)
        => asset is null ? name : $"{asset}/{name}";

    public static string ByIndex(string? asset, int index)
        => asset is null ? $"#{index}" : $"{asset}#{index}";
}
