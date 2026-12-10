using System.Numerics;
using Xunit;

namespace ThreeNet.Tests;

/// <summary>
/// The OpenXR session's no-headset path. Rendering to a real headset cannot be
/// tested here; on a machine with one these tests step aside.
/// </summary>
public class XrSessionTests
{
    [Fact]
    public void CreatingWithoutAHeadsetReportsUnavailable()
    {
        if (XrRuntime.Probe().HeadsetFound)
        {
            return; // a real headset: the session would start
        }

        using Scene scene = new();
        ThreeNetException error = Assert.Throws<ThreeNetException>(() => XrSession.Create(scene));
        Assert.Equal(XrSession.UnavailableStatus, error.Status);
        Assert.Contains("OpenXR", error.Message);
    }

    [Fact]
    public void TryCreateReturnsTheReasonInsteadOfThrowing()
    {
        if (XrRuntime.Probe().HeadsetFound)
        {
            return;
        }

        using Scene scene = new();
        XrSessionOptions options = new()
        {
            Graphics = XrGraphicsApi.Vulkan,
            ReferenceSpace = XrReferenceSpace.Stage,
            ResolutionScale = 0.75f,
            Renderer = RendererOptions.Default with { MsaaSamples = 1 },
        };
        bool created = XrSession.TryCreate(scene, options, out XrSession? session, out string message);
        Assert.False(created);
        Assert.Null(session);
        Assert.False(string.IsNullOrWhiteSpace(message));

        // The scene is untouched and still usable.
        Node rig = scene.CreateNode(name: "rig");
        rig.Position = new Vector3(0f, 1.6f, 0f);
        Assert.Equal(1.6f, rig.Position.Y, 4);
    }

    [Fact]
    public void OptionsHaveSensibleDefaults()
    {
        XrSessionOptions options = new();
        Assert.Equal(XrGraphicsApi.Auto, options.Graphics);
        Assert.Equal(XrReferenceSpace.Local, options.ReferenceSpace);
        Assert.Equal(1f, options.ResolutionScale);
        Assert.True(options.Near > 0f && options.Far > options.Near);
        Assert.Equal(8, (int)XrSessionState.Exiting);
        Assert.Equal(2, (int)XrBlendMode.Additive);
    }
}
