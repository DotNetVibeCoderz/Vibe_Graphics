using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet;

/// <summary>
/// A screen-space projected decal attached to a scene <see cref="Node"/>.
/// Projects stickers, bullet holes, stains or road markings onto any opaque
/// surface intersecting the node's oriented box volume.
/// </summary>
public struct Decal
{
    /// <summary>Linear RGBA colour tint; alpha multiplies both texture alpha and <see cref="Opacity"/>.</summary>
    public Vector4 BaseColor;
    /// <summary>Optional colour / alpha texture projected onto receiving surfaces.</summary>
    public Texture? BaseColorMap;
    /// <summary>Optional tangent-space normal map blended onto receiving surfaces.</summary>
    public Texture? NormalMap;
    /// <summary>Linear emissive radiance added by the decal.</summary>
    public Vector3 Emissive;
    /// <summary>Overall opacity multiplier (0 to 1).</summary>
    public float Opacity;
    /// <summary>PBR surface roughness of the decal (0.04 to 1).</summary>
    public float Roughness;
    /// <summary>PBR metallic factor of the decal (0 to 1).</summary>
    public float Metallic;
    /// <summary>
    /// Cosine threshold of the angle between receiving surface normal and decal
    /// projection axis below which the decal fades out, preventing stretching
    /// on perpendicular edges.
    /// </summary>
    public float FadeAngle;
    /// <summary>Blend strength of <see cref="NormalMap"/> (0 to 2).</summary>
    public float NormalStrength;
    /// <summary>Local-space projection box dimensions (width, height, depth).</summary>
    public Vector3 Size;
    public bool Enabled;

    public static Decal Default => new();

    public Decal()
    {
        BaseColor = Vector4.One;
        BaseColorMap = null;
        NormalMap = null;
        Emissive = Vector3.Zero;
        Opacity = 1f;
        Roughness = 0.5f;
        Metallic = 0f;
        FadeAngle = 0.25f;
        NormalStrength = 1f;
        Size = Vector3.One;
        Enabled = true;
    }

    internal NativeDecalDesc ToNative() => new()
    {
        BaseColor = BaseColor,
        BaseColorTexture = BaseColorMap?.Id ?? 0,
        NormalTexture = NormalMap?.Id ?? 0,
        Emissive = Emissive,
        Opacity = Opacity,
        Roughness = Roughness,
        Metallic = Metallic,
        FadeAngle = FadeAngle,
        NormalStrength = NormalStrength,
        Size = Size,
        Enabled = Enabled ? 1 : 0,
    };

    internal static Decal FromNative(Scene scene, in NativeDecalDesc desc) => new()
    {
        BaseColor = desc.BaseColor,
        BaseColorMap = desc.BaseColorTexture == 0 ? null : new Texture(scene, desc.BaseColorTexture),
        NormalMap = desc.NormalTexture == 0 ? null : new Texture(scene, desc.NormalTexture),
        Emissive = desc.Emissive,
        Opacity = desc.Opacity,
        Roughness = desc.Roughness,
        Metallic = desc.Metallic,
        FadeAngle = desc.FadeAngle,
        NormalStrength = desc.NormalStrength,
        Size = desc.Size,
        Enabled = desc.Enabled != 0,
    };
}
