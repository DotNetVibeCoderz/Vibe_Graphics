using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>
/// A fixed-cell bitmap font: one texture holding glyphs for consecutive characters in a grid.
/// <see cref="Default"/> is DejaVu Sans Mono Bold rendered at 14 px (8×17 cells), embedded in the engine,
/// so every game and tool can draw text with no assets.
/// </summary>
public sealed class BitmapFont
{
    public Texture2D Texture { get; }
    public int CellWidth { get; }
    public int CellHeight { get; }
    public char FirstChar { get; }
    public int CharCount { get; }
    public int Columns { get; }

    /// <summary>Horizontal advance per character, in pixels at scale 1.</summary>
    public int Advance { get; init; }
    public int LineHeight { get; init; }

    public BitmapFont(Texture2D texture, int cellWidth, int cellHeight, char firstChar = ' ', int charCount = 95)
    {
        Texture = texture; CellWidth = cellWidth; CellHeight = cellHeight; FirstChar = firstChar; CharCount = charCount;
        Columns = texture.Width / cellWidth;
        Advance = cellWidth; LineHeight = cellHeight;
    }

    private static BitmapFont? _default;

    /// <summary>The built-in font.</summary>
    public static BitmapFont Default => _default ??= LoadDefault();

    private static BitmapFont LoadDefault()
    {
        using var s = typeof(BitmapFont).Assembly.GetManifestResourceStream("Blitz.Net.Resources.font-mono.png")
            ?? throw new InvalidOperationException("Embedded font missing.");
        var tex = PngCodec.Decode(s);
        tex.Name = "Blitz.Net default font";
        return new BitmapFont(tex, 8, 17);
    }

    /// <summary>Source rectangle of a character's glyph, or false if the font has no glyph for it.</summary>
    public bool TryGetGlyph(char c, out RectI source)
    {
        int i = c - FirstChar;
        if ((uint)i >= (uint)CharCount) { source = default; return false; }
        source = new RectI(i % Columns * CellWidth, i / Columns * CellHeight, CellWidth, CellHeight);
        return true;
    }

    /// <summary>Size of the text's bounding box at the given scale. Handles '\n'.</summary>
    public Vector2 MeasureString(ReadOnlySpan<char> text, float scale = 1f)
    {
        int lines = 1, longest = 0, current = 0;
        foreach (char c in text)
        {
            if (c == '\n') { lines++; longest = Math.Max(longest, current); current = 0; }
            else current++;
        }
        longest = Math.Max(longest, current);
        return new Vector2(longest * Advance, lines * LineHeight) * scale;
    }
}
