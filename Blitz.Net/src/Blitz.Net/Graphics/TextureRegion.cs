using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>A rectangle of a texture: an atlas frame, a tile, a glyph, or the whole texture.</summary>
public readonly record struct TextureRegion(Texture2D Texture, RectI Source)
{
    public TextureRegion(Texture2D texture) : this(texture, texture.Bounds) { }

    public int Width => Source.Width;
    public int Height => Source.Height;
    public Vector2 Size => new(Source.Width, Source.Height);
    public Vector2 Center => new(Source.Width * 0.5f, Source.Height * 0.5f);

    public static implicit operator TextureRegion(Texture2D texture) => new(texture);
}

/// <summary>Mirroring applied when drawing a sprite.</summary>
[Flags]
public enum SpriteEffects : byte
{
    None = 0,
    FlipHorizontally = 1,
    FlipVertically = 2,
}

/// <summary>Order in which a <see cref="SpriteBatch"/> submits its draws.</summary>
public enum SpriteSortMode : byte
{
    /// <summary>Draw in call order.</summary>
    Deferred,
    /// <summary>Lower depth first, so higher depth ends up on top. Ties keep call order.</summary>
    BackToFront,
    /// <summary>Higher depth first.</summary>
    FrontToBack,
}
