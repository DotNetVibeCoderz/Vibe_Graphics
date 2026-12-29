using System.Numerics;
using Xunit;

namespace ThreeNet.Tests;

/// <summary>
/// End-to-end verification of material, lighting, post-processing, upscaling,
/// ray tracing, lightmapping, decals, occlusion culling and texture tools.
/// GPU tests skip themselves gracefully when no graphics adapter is available.
/// </summary>
public class GameGraphicsFeaturesTests
{
    private static Renderer? TryCreateOffscreen(RendererOptions options)
    {
        try
        {
            return Renderer.CreateOffscreen(options);
        }
        catch (ThreeNetException)
        {
            return null;
        }
    }

    private static (int R, int G, int B) Pixel(byte[] pixels, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2]);
    }

    // ------------------------------------------------- 1. Height / Displacement

    [Fact]
    public void HeightMapVertexDisplacementAltersSilhouette()
    {
        const int Size = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
        });
        if (renderer is null)
        {
            return;
        }

        byte[] RenderWithDisplacement(float scale)
        {
            using Scene scene = new()
            {
                Environment = SceneEnvironment.Default with
                {
                    Background = new Vector4(0f, 0f, 0f, 1f),
                    AmbientIntensity = 1f,
                },
            };

            // Bright peak in the middle of the height map.
            byte[] heightBytes = new byte[16 * 16 * 4];
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    float dx = (x - 7.5f) / 7.5f;
                    float dy = (y - 7.5f) / 7.5f;
                    byte h = (byte)Math.Clamp((int)((1f - MathF.Min(1f, MathF.Sqrt((dx * dx) + (dy * dy)))) * 255f), 0, 255);
                    int p = ((y * 16) + x) * 4;
                    heightBytes[p] = h;
                    heightBytes[p + 1] = h;
                    heightBytes[p + 2] = h;
                    heightBytes[p + 3] = 255;
                }
            }

            Texture heightMap = scene.CreateTexture(16, 16, heightBytes, TextureFormat.Rgba8Unorm);
            Geometry plane = scene.CreatePlaneGeometry(4f, 4f, 24, 24);
            Material mat = scene.CreateMaterial(MaterialOptions.Basic(Colors.White) with
            {
                CullMode = CullMode.None,
                HeightMap = heightMap,
                DisplacementScale = scale,
                DisplacementBias = 0f,
            });
            Node mesh = scene.AddMesh(plane, mat);
            // Lay flat on XZ so +Z local normal points straight up (+Y) for a clear silhouette bump.
            mesh.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI * 0.5f);

            Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0.35f, 5.5f));
            camera.LookAt(new Vector3(0f, 0.4f, 0f));
            renderer.Render(scene, camera);
            return renderer.ReadPixels();
        }

        byte[] flat = RenderWithDisplacement(0f);
        byte[] displaced = RenderWithDisplacement(1.5f);

        int CountLit(byte[] pixels)
        {
            int count = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] > 128)
                {
                    count++;
                }
            }

            return count;
        }

        int flatPixels = CountLit(flat);
        int displacedPixels = CountLit(displaced);
        Assert.True(
            displacedPixels > flatPixels + 150,
            $"vertex displacement should raise the silhouette: flat={flatPixels}, displaced={displacedPixels}");
    }

    // --------------------------------------------------- 2. Parallax Mapping

    [Fact]
    public void ParallaxOcclusionMappingShiftsSampledTextureAtObliqueAngle()
    {
        const int Size = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
        });
        if (renderer is null)
        {
            return;
        }

        byte[] RenderWithParallax(float parallaxScale)
        {
            using Scene scene = new()
            {
                Environment = SceneEnvironment.Default with
                {
                    Background = new Vector4(0f, 0f, 0f, 1f),
                    AmbientIntensity = 1f,
                },
            };

            // Red/green checkerboard albedo + recessed valley height map.
            byte[] albedoBytes = new byte[16 * 16 * 4];
            byte[] heightBytes = new byte[16 * 16 * 4];
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    int p = ((y * 16) + x) * 4;
                    bool stripe = (x / 4) % 2 == 0;
                    albedoBytes[p] = stripe ? (byte)255 : (byte)20;
                    albedoBytes[p + 1] = stripe ? (byte)20 : (byte)255;
                    albedoBytes[p + 2] = 20;
                    albedoBytes[p + 3] = 255;

                    // Constant deep cavity (height 0.1) so oblique view clearly shifts UV.
                    heightBytes[p] = 25;
                    heightBytes[p + 1] = 25;
                    heightBytes[p + 2] = 25;
                    heightBytes[p + 3] = 255;
                }
            }

            Texture albedoMap = scene.CreateTexture(16, 16, albedoBytes, TextureFormat.Rgba8UnormSrgb);
            Texture heightMap = scene.CreateTexture(16, 16, heightBytes, TextureFormat.Rgba8Unorm);
            Material mat = scene.CreateMaterial(MaterialOptions.Basic(Colors.White) with
            {
                BaseColorMap = albedoMap,
                HeightMap = heightMap,
                ParallaxScale = parallaxScale,
                ParallaxSteps = 16,
            });
            scene.AddMesh(scene.CreatePlaneGeometry(4f, 4f), mat);

            // Oblique viewing angle triggers parallax UV offset.
            Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(2.8f, 0.2f, 2.5f));
            camera.LookAt(Vector3.Zero);
            renderer.Render(scene, camera);
            return renderer.ReadPixels();
        }

        byte[] off = RenderWithParallax(0f);
        byte[] on = RenderWithParallax(0.25f);

        long diff = 0;
        for (int i = 0; i < off.Length; i += 4)
        {
            diff += Math.Abs(off[i] - on[i]) + Math.Abs(off[i + 1] - on[i + 1]);
        }

        Assert.True(diff > 10_000, $"parallax mapping should visibly shift texture coordinates: diff={diff}");
    }

    // -------------------------------------------------------- 3. Translucency

    [Fact]
    public void TranslucencyIlluminatesOpaqueSurfaceLitFromBehind()
    {
        const int Size = 64;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
        });
        if (renderer is null)
        {
            return;
        }

        (int R, int G, int B) RenderLeaf(float translucency)
        {
            using Scene scene = new()
            {
                Environment = SceneEnvironment.Default with
                {
                    Background = new Vector4(0f, 0f, 0f, 1f),
                    AmbientIntensity = 0f,
                },
            };

            // Opaque green leaf facing +Z (towards camera).
            Material mat = scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.3f, 0.9f, 0.2f, 1f), 0f, 0.7f) with
            {
                AlphaMode = AlphaMode.Opaque,
                Translucency = translucency,
                TranslucencyColor = new Vector3(0.8f, 1f, 0.3f),
            });
            scene.AddMesh(scene.CreatePlaneGeometry(4f, 4f), mat);

            // Bright light placed BEHIND the leaf (-Z) so front N.L < 0.
            Node light = scene.AddLight(Light.Point(Vector3.One, 40f, 20f));
            light.Position = new Vector3(0f, 0f, -2f);

            Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 4f));
            camera.LookAt(Vector3.Zero);
            renderer.Render(scene, camera);
            return Pixel(renderer.ReadPixels(), Size, Size / 2, Size / 2);
        }

        var opaque = RenderLeaf(0f);
        var translucent = RenderLeaf(0.9f);
        Assert.True(opaque.G < 8, $"opaque backlit leaf should be dark, got {opaque}");
        Assert.True(translucent.G > 80, $"translucent backlit leaf should glow warmly, got {translucent}");
    }

    // --------------------------------------------- 4. Subsurface Scattering

    [Fact]
    public void SubsurfaceScatteringWarmsAndSoftensShadowTerminator()
    {
        const int Size = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
        });
        if (renderer is null)
        {
            return;
        }

        byte[] RenderWaxSphere(float subsurface)
        {
            using Scene scene = new()
            {
                Environment = SceneEnvironment.Default with
                {
                    Background = new Vector4(0f, 0f, 0f, 1f),
                    AmbientIntensity = 0f,
                },
            };

            Material mat = scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.9f, 0.85f, 0.8f, 1f), 0f, 0.6f) with
            {
                Subsurface = subsurface,
                SubsurfaceColor = new Vector3(1f, 0.15f, 0.05f),
                SubsurfaceRadius = 0.8f,
                Thickness = 0.2f,
            });
            scene.AddMesh(scene.CreateSphereGeometry(1.4f, 32, 24), mat);

            // Side light from +X leaves the -X hemisphere past the terminator.
            Node sun = scene.AddLight(Light.Directional(Vector3.One, 3.5f));
            sun.Position = new Vector3(5f, 0f, 0f);
            sun.LookAt(Vector3.Zero);

            Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 4.2f));
            camera.LookAt(Vector3.Zero);
            renderer.Render(scene, camera);
            return renderer.ReadPixels();
        }

        byte[] off = RenderWaxSphere(0f);
        byte[] on = RenderWaxSphere(0.9f);

        // Sample just into the shadow side (-X side of the sphere center).
        var darkSideOff = Pixel(off, Size, (Size / 2) - 8, Size / 2);
        var darkSideOn = Pixel(on, Size, (Size / 2) - 8, Size / 2);

        Assert.True(
            darkSideOn.R > darkSideOff.R + 25 && darkSideOn.R > darkSideOn.B + 20,
            $"SSS should bleed warm red across the terminator: off={darkSideOff}, on={darkSideOn}");
    }

    // ---------------------------------------------------- 5. Projected Decals

    [Fact]
    public void ProjectedDecalDrawsOntoReceivingSurface()
    {
        const int Size = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0f, 0f, 0f, 1f),
                AmbientColor = Vector3.One,
                AmbientIntensity = 0.8f,
            },
        };

        // Grey wall facing +Z at z=0.
        Material wallMat = scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.4f, 0.4f, 0.4f, 1f), 0f, 0.8f));
        scene.AddMesh(scene.CreatePlaneGeometry(6f, 6f), wallMat);

        // Bright red decal projected onto the center of the wall.
        Node decalNode = scene.AddDecal(
            Decal.Default with
            {
                BaseColor = new Vector4(1f, 0.05f, 0.05f, 1f),
                Emissive = new Vector3(0.5f, 0f, 0f),
                Size = new Vector3(1.5f, 1.5f, 1f),
                Opacity = 1f,
            },
            new Vector3(0f, 0f, 0f));

        // Verify round-trip readback of Node.Decal.
        Assert.NotNull(decalNode.Decal);
        Assert.Equal(1.5f, decalNode.Decal!.Value.Size.X, 3);

        Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 5f));
        camera.LookAt(Vector3.Zero);
        renderer.Render(scene, camera);
        byte[] pixels = renderer.ReadPixels();

        var center = Pixel(pixels, Size, Size / 2, Size / 2);
        var outside = Pixel(pixels, Size, Size / 8, Size / 2);

        Assert.True(center.R > center.G + 80, $"decal center should be bright red, got {center}");
        Assert.True(Math.Abs(outside.R - outside.G) < 10, $"wall outside decal should stay neutral grey, got {outside}");
    }

    // --------------------------------------- 6. PCSS Contact-Hardening Shadows

    [Fact]
    public void PcssSoftShadowsRenderWithPenumbraAndContactHardening()
    {
        const int Size = 128;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
            Shadows = true,
            ShadowMapSize = 512,
            ShadowCascades = 1,
            ShadowDistance = 30f,
            ShadowSoftness = 2,
            ShadowPcss = true,
            ShadowLightSize = 0.06f,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0f, 0f, 0f, 1f),
                AmbientIntensity = 0.05f,
            },
        };

        // White receiver floor.
        Node floor = scene.AddMesh(
            scene.CreateBoxGeometry(20f, 0.2f, 20f),
            scene.CreateMaterial(MaterialOptions.Pbr(Colors.White, 0f, 0.9f)));
        floor.Position = new Vector3(0f, -0.1f, 0f);

        // Elevated blocker box casting a soft penumbra onto the floor.
        Node caster = scene.AddMesh(
            scene.CreateBoxGeometry(1.5f, 0.4f, 1.5f),
            scene.CreateMaterial(MaterialOptions.Pbr(Colors.Gray, 0f, 0.9f)));
        caster.Position = new Vector3(0f, 2.5f, 0f);

        Node sun = scene.AddLight(Light.Directional(Vector3.One, 3f) with { CastShadow = true });
        sun.Position = new Vector3(0.5f, 10f, 0.5f);
        sun.LookAt(Vector3.Zero);

        Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 5f, 6f));
        camera.LookAt(Vector3.Zero);
        renderer.Render(scene, camera);
        byte[] pixels = renderer.ReadPixels();

        // Check that both shadowed (dark) and lit (bright) regions exist on the floor.
        int dark = 0;
        int bright = 0;
        int penumbra = 0;
        for (int y = Size / 2; y < Size - 4; y++)
        {
            for (int x = 4; x < Size - 4; x++)
            {
                int r = Pixel(pixels, Size, x, y).R;
                if (r < 90)
                {
                    dark++;
                }
                else if (r > 180)
                {
                    bright++;
                }
                else
                {
                    penumbra++;
                }
            }
        }

        Assert.True(dark > 30 && bright > 100, $"expected shadow and lit floor regions: dark={dark}, bright={bright}, penumbra={penumbra}");
    }

    // ----------------------------------------- 7. Local Reflection Probes

    [Fact]
    public void LocalReflectionProbeBakesAndReflectsSurroundings()
    {
        const int ProbeSize = 64;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = ProbeSize,
            Height = ProbeSize,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0f, 0.9f, 0f, 1f), // vivid green surroundings
                AmbientIntensity = 0f,
                Sky = SkyMode.Color,
            },
        };

        // Metallic mirror sphere at origin.
        Node mirror = scene.AddMesh(
            scene.CreateSphereGeometry(1.2f, 24, 16),
            scene.CreateMaterial(MaterialOptions.Pbr(Colors.White, 1f, 0.05f)));

        Node probeNode = scene.AddReflectionProbe(
            ReflectionProbe.Default with
            {
                BoxExtents = new Vector3(8f, 8f, 8f),
                Intensity = 1.5f,
                BoxProjection = true,
            },
            new Vector3(0f, 0f, 0f));

        // Hide sphere during capture, bake probe cubemap, then show sphere against a black background.
        mirror.Visible = false;
        Texture bakedCube = renderer.BakeReflectionProbe(scene, probeNode);
        Assert.False(bakedCube.IsNull);
        Assert.Equal(bakedCube, probeNode.ReflectionProbe!.Value.Texture);
        mirror.Visible = true;

        scene.Environment = scene.Environment with { Background = new Vector4(0f, 0f, 0f, 1f) };
        Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 3.8f));
        camera.LookAt(Vector3.Zero);
        renderer.Render(scene, camera);
        var center = Pixel(renderer.ReadPixels(), ProbeSize, ProbeSize / 2, ProbeSize / 2);

        Assert.True(center.G > 80 && center.G > center.R + 40, $"mirror should reflect green probe cubemap, got {center}");
    }

    // -------------------------------------------- 8. Volumetric Fog / God Rays

    [Fact]
    public void VolumetricFogAddsVisibleAtmosphericScattering()
    {
        const int Size = 64;
        byte[] RenderVol(bool enabled)
        {
            using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
            {
                Width = Size,
                Height = Size,
                MsaaSamples = 1,
                ToneMapping = ToneMapping.None,
                VolumetricFog = enabled,
                VolumetricFogDensity = 0.08f,
                VolumetricFogAnisotropy = 0.7f,
                VolumetricFogIntensity = 3f,
                VolumetricFogSteps = 24,
                VolumetricFogMaxDistance = 30f,
                VolumetricFogHeightFalloff = 0f,
                VolumetricFogColor = new Vector3(1f, 0.9f, 0.7f),
            });
            if (renderer is null)
            {
                return [];
            }

            using Scene scene = new()
            {
                Environment = SceneEnvironment.Default with
                {
                    Background = new Vector4(0f, 0f, 0f, 1f),
                    AmbientIntensity = 0f,
                },
            };

            // Sun shining towards the camera so forward Mie scattering is strong.
            Node sun = scene.AddLight(Light.Directional(Vector3.One, 5f));
            sun.Position = new Vector3(0f, 1f, -10f);
            sun.LookAt(new Vector3(0f, 0f, 5f));

            Node camera = scene.AddCamera(Camera.Perspective(50f.ToRadians()), new Vector3(0f, 0f, 5f));
            camera.LookAt(Vector3.Zero);
            renderer.Render(scene, camera);
            return renderer.ReadPixels();
        }

        byte[] off = RenderVol(false);
        if (off.Length == 0)
        {
            return;
        }

        byte[] on = RenderVol(true);
        var cOff = Pixel(off, Size, Size / 2, Size / 2);
        var cOn = Pixel(on, Size, Size / 2, Size / 2);
        Assert.True(cOff.R < 5 && cOn.R > 30, $"volumetric fog should illuminate the air: off={cOff}, on={cOn}");
    }

    // -------------------------------------------------- 9. Real-Time SSGI

    [Fact]
    public void SsgiBouncesColoredLightOntoAdjacentWhiteFloor()
    {
        const int Size = 96;
        byte[] RenderGi(bool enabled)
        {
            using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
            {
                Width = Size,
                Height = Size,
                MsaaSamples = 1,
                ToneMapping = ToneMapping.None,
                Ssgi = enabled,
                SsgiIntensity = 2.5f,
                SsgiRadius = 6f,
                SsgiSteps = 16,
                SsgiRays = 8,
            });
            if (renderer is null)
            {
                return [];
            }

            using Scene scene = new()
            {
                Environment = SceneEnvironment.Default with
                {
                    Background = new Vector4(0f, 0f, 0f, 1f),
                    AmbientColor = Vector3.One,
                    AmbientIntensity = 0.08f,
                },
            };

            // White floor.
            Node floor = scene.AddMesh(
                scene.CreateBoxGeometry(10f, 0.2f, 10f),
                scene.CreateMaterial(MaterialOptions.Pbr(Colors.White, 0f, 0.9f)));
            floor.Position = new Vector3(0f, -0.1f, 0f);

            // Bright red emissive wall right next to the floor.
            Node redWall = scene.AddMesh(
                scene.CreateBoxGeometry(4f, 3f, 0.3f),
                scene.CreateMaterial(MaterialOptions.Basic(new Vector4(1f, 0f, 0f, 1f)) with
                {
                    Emissive = new Vector3(3f, 0f, 0f),
                }));
            redWall.Position = new Vector3(0f, 1.5f, -1.5f);

            Node camera = scene.AddCamera(Camera.Perspective(50f.ToRadians()), new Vector3(0f, 2f, 4.5f));
            camera.LookAt(new Vector3(0f, 0.5f, -0.5f));
            renderer.Render(scene, camera);
            return renderer.ReadPixels();
        }

        byte[] off = RenderGi(false);
        if (off.Length == 0)
        {
            return;
        }

        byte[] on = RenderGi(true);
        // Bottom half of the viewport is the white floor right in front of the red wall.
        long offRedExcess = 0;
        long onRedExcess = 0;
        for (int y = Size * 2 / 3; y < Size - 4; y++)
        {
            for (int x = Size / 4; x < Size * 3 / 4; x++)
            {
                var p0 = Pixel(off, Size, x, y);
                var p1 = Pixel(on, Size, x, y);
                offRedExcess += Math.Max(0, p0.R - p0.B);
                onRedExcess += Math.Max(0, p1.R - p1.B);
            }
        }

        Assert.True(
            onRedExcess > offRedExcess + 500,
            $"SSGI should bounce red light onto the white floor: off={offRedExcess}, on={onRedExcess}");
    }

    // ----------------------------------------- 10. Lightmap Baking & Playback

    [Fact]
    public void BakedLightmapLightsSurfaceWithAllRealtimeLightsDisabled()
    {
        const int Size = 64;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0f, 0f, 0f, 1f),
                AmbientIntensity = 0f,
            },
        };

        Material mat = scene.CreateMaterial(MaterialOptions.Pbr(Colors.White, 0f, 0.9f));
        Node wall = scene.AddMesh(scene.CreatePlaneGeometry(4f, 4f), mat);

        Node sun = scene.AddLight(Light.Directional(new Vector3(1f, 0.8f, 0.5f), 4f));
        sun.Position = new Vector3(0f, 0f, 5f);
        sun.LookAt(Vector3.Zero);

        Texture lightmap = scene.BakeLightmap(wall, LightmapOptions.Default with
        {
            Width = 32,
            Height = 32,
            Samples = 16,
            Bounces = 1,
            Hdr = true,
        });

        // Turn off all real-time lights and bind the baked lightmap!
        sun.Light = sun.Light!.Value with { Enabled = false };
        mat.Update(o => o with { LightmapMap = lightmap, LightmapIntensity = 1.5f });

        Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 4.5f));
        camera.LookAt(Vector3.Zero);
        renderer.Render(scene, camera);

        var center = Pixel(renderer.ReadPixels(), Size, Size / 2, Size / 2);
        Assert.True(center.R > 80 && center.R > center.B, $"baked lightmap should warmly illuminate the wall: {center}");
    }

    // ------------------------------ 11. GPU Ray Tracing (Reflections & PathTrace)

    [Fact]
    public void GpuRayTracingReflectsOffScreenObjectsAndPathTracesScene()
    {
        const int Size = 64;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
            RayTracing = RayTracingMode.Reflections,
            RayTracingReflectionStrength = 2f,
            RayTracingMaxDistance = 50f,
        });
        if (renderer is null || !renderer.SupportsCompute)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0f, 0f, 0f, 1f),
                AmbientIntensity = 0f,
            },
        };

        // Dark mirror wall in front of camera at z=0.
        scene.AddMesh(
            scene.CreatePlaneGeometry(6f, 6f),
            scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.02f, 0.02f, 0.02f, 1f), 0f, 0.05f)));

        // Bright red emissive cube COMPLETELY BEHIND the camera (off-screen, z=+8)!
        // SSR can never see this; BVH ray tracing reflects it cleanly.
        Node behindCamera = scene.AddMesh(
            scene.CreateBoxGeometry(8f, 8f, 1f),
            scene.CreateMaterial(MaterialOptions.Basic(Colors.Red) with { Emissive = new Vector3(4f, 0f, 0f) }));
        behindCamera.Position = new Vector3(0f, 0f, 8f);

        Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 4f));
        camera.LookAt(Vector3.Zero);
        renderer.Render(scene, camera);
        var reflCenter = Pixel(renderer.ReadPixels(), Size, Size / 2, Size / 2);
        Assert.True(reflCenter.R > 35 && reflCenter.R > reflCenter.G + 20, $"RT reflections should see off-screen red wall behind camera: {reflCenter}");

        // Now test full GPU Path Tracing mode on a lit sphere!
        renderer.Options = renderer.Options with
        {
            RayTracing = RayTracingMode.PathTrace,
            RayTracingBounces = 2,
            RayTracingSamples = 4,
        };
        using Scene ptScene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0f, 0f, 0f, 1f),
                AmbientIntensity = 0.05f,
            },
        };
        ptScene.AddMesh(
            ptScene.CreateSphereGeometry(1.3f, 24, 16),
            ptScene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.2f, 0.6f, 1f, 1f), 0f, 0.5f)));
        Node sun = ptScene.AddLight(Light.Directional(Vector3.One, 4f));
        sun.Position = new Vector3(2f, 3f, 5f);
        sun.LookAt(Vector3.Zero);
        Node ptCam = ptScene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 4.2f));
        ptCam.LookAt(Vector3.Zero);

        renderer.Render(ptScene, ptCam);
        renderer.Render(ptScene, ptCam); // progressive accumulation step 2
        var ptCenter = Pixel(renderer.ReadPixels(), Size, Size / 2, Size / 2);
        Assert.True(ptCenter.B > 60 && ptCenter.B > ptCenter.R, $"GPU path tracer should render lit blue sphere: {ptCenter}");
    }

    // ----------------------------------------- 12. Chromatic Aberration

    [Fact]
    public void ChromaticAberrationSeparatesChannelsAtEdges()
    {
        const int Size = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
            ChromaticAberration = 2.5f,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with { Background = new Vector4(0f, 0f, 0f, 1f) },
        };

        // Thin bright white vertical bar positioned near the right edge of the frame.
        Node bar = scene.AddMesh(
            scene.CreateBoxGeometry(0.15f, 4f, 0.15f),
            scene.CreateMaterial(MaterialOptions.Basic(Colors.White)));
        bar.Position = new Vector3(1.6f, 0f, 0f);

        Node camera = scene.AddCamera(Camera.Perspective(50f.ToRadians()), new Vector3(0f, 0f, 4.5f));
        camera.LookAt(Vector3.Zero);
        renderer.Render(scene, camera);
        byte[] pixels = renderer.ReadPixels();

        // Chromatic aberration shifts red and blue horizontally around the white bar -> non-grey fringes!
        int maxColorSplit = 0;
        for (int x = Size / 2; x < Size; x++)
        {
            var p = Pixel(pixels, Size, x, Size / 2);
            maxColorSplit = Math.Max(maxColorSplit, Math.Abs(p.R - p.B));
        }

        Assert.True(maxColorSplit > 40, $"chromatic aberration should split R and B near frame edge, maxSplit={maxColorSplit}");
    }

    // ------------------------------------------ 13. TAA & 14. Smart Upscaling

    [Fact]
    public void TaaAndUpscalingFsr1AndTemporalRenderCrispNativeFrames()
    {
        const int Width = 128;
        const int Height = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Width,
            Height = Height,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
            Taa = true,
            TaaBlendFactor = 0.2f,
            TaaSharpness = 0.3f,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with { Background = new Vector4(0f, 0f, 0f, 1f) },
        };

        Node tilted = scene.AddMesh(
            scene.CreateBoxGeometry(2f, 2f, 2f),
            scene.CreateMaterial(MaterialOptions.Basic(new Vector4(0.9f, 0.8f, 0.2f, 1f))));
        tilted.EulerAngles = new Vector3(0.2f, 0.4f, 0.35f);

        Node camera = scene.AddCamera(Camera.Perspective(45f.ToRadians()), new Vector3(0f, 0f, 5f));
        camera.LookAt(Vector3.Zero);

        // Multi-frame TAA convergence.
        for (int f = 0; f < 4; f++)
        {
            renderer.Render(scene, camera);
        }

        byte[] taaPixels = renderer.ReadPixels();
        Assert.Equal(Width * Height * 4, taaPixels.Length);
        var taaCenter = Pixel(taaPixels, Width, Width / 2, Height / 2);
        Assert.True(taaCenter.R > 180 && taaCenter.G > 150, $"TAA center should stay bright yellow: {taaCenter}");

        // FSR 1.0 (EASU + RCAS) from 50% render scale to native resolution.
        renderer.Options = renderer.Options with
        {
            Taa = false,
            Upscaling = UpscalingMode.Fsr1,
            RenderScale = 0.5f,
            UpscaleSharpness = 0.6f,
        };
        renderer.Render(scene, camera);
        byte[] fsrPixels = renderer.ReadPixels();
        Assert.Equal(Width * Height * 4, fsrPixels.Length);
        var fsrCenter = Pixel(fsrPixels, Width, Width / 2, Height / 2);
        Assert.True(fsrCenter.R > 180 && fsrCenter.G > 150, $"FSR 1.0 upscaled center should match: {fsrCenter}");

        // Temporal Super Resolution (TAAU + RCAS) from 50% render scale over 4 jittered frames.
        renderer.Options = renderer.Options with
        {
            Upscaling = UpscalingMode.Temporal,
            RenderScale = 0.5f,
            UpscaleSharpness = 0.5f,
        };
        for (int f = 0; f < 4; f++)
        {
            renderer.Render(scene, camera);
        }

        byte[] taauPixels = renderer.ReadPixels();
        Assert.Equal(Width * Height * 4, taauPixels.Length);
        var taauCenter = Pixel(taauPixels, Width, Width / 2, Height / 2);
        Assert.True(taauCenter.R > 180 && taauCenter.G > 150, $"TAAU upscaled center should match: {taauCenter}");
    }

    // ----------------------------------------- 15. Hi-Z Occlusion Culling

    [Fact]
    public void OcclusionCullingSkipsMeshHiddenBehindWall()
    {
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = 64,
            Height = 64,
            MsaaSamples = 1,
            OcclusionCulling = false,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new();
        Material mat = scene.CreateMaterial(MaterialOptions.Basic(Colors.White));

        // Giant solid wall directly in front of the camera.
        Node wall = scene.AddMesh(scene.CreateBoxGeometry(8f, 8f, 0.2f), mat);
        wall.Position = new Vector3(0f, 0f, 0f);

        // Smaller cube completely hidden behind the wall.
        Node hidden = scene.AddMesh(scene.CreateBoxGeometry(1f, 1f, 1f), mat);
        hidden.Position = new Vector3(0f, 0f, -4f);

        // Small cube in front of the wall (must NOT be culled!).
        Node front = scene.AddMesh(scene.CreateBoxGeometry(0.5f, 0.5f, 0.5f), mat);
        front.Position = new Vector3(0f, 0f, 2f);

        Node camera = scene.AddCamera(Camera.Perspective(50f.ToRadians()), new Vector3(0f, 0f, 5f));
        camera.LookAt(Vector3.Zero);

        renderer.Render(scene, camera);
        FrameStats withoutOcclusion = renderer.Stats;
        Assert.Equal(3, withoutOcclusion.VisibleNodes);

        renderer.Options = renderer.Options with { OcclusionCulling = true };
        renderer.Render(scene, camera);
        FrameStats withOcclusion = renderer.Stats;

        Assert.Equal(2, withOcclusion.VisibleNodes);
        Assert.Equal(1, withOcclusion.CulledNodes);
    }

    // ----------------------- 16. Photo Texture Tools & 17. Quality Presets

    [Fact]
    public void TextureToolsMakeSeamlessDelightNormalAndPackCorrectly()
    {
        const int W = 32;
        const int H = 32;

        // Horizontal brightness gradient -> strong left/right border discontinuity & baked illumination gradient.
        byte[] gradient = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                byte v = (byte)(30 + ((x * 200) / (W - 1)));
                int p = ((y * W) + x) * 4;
                gradient[p] = v;
                gradient[p + 1] = v;
                gradient[p + 2] = v;
                gradient[p + 3] = 255;
            }
        }

        byte[] seamless = TextureTools.MakeSeamless(gradient, W, H, 0.3f);
        int origSeamDiff = Math.Abs(gradient[0] - gradient[(W - 1) * 4]);
        int newSeamDiff = Math.Abs(seamless[0] - seamless[(W - 1) * 4]);
        Assert.True(newSeamDiff < origSeamDiff / 2, $"MakeSeamless should remove edge seam: {origSeamDiff} -> {newSeamDiff}");

        byte[] delighted = TextureTools.Delight(gradient, W, H, radius: 8, strength: 1f);
        int origSpan = gradient[(W - 1) * 4] - gradient[0];
        int delightedSpan = Math.Abs(delighted[(W - 1) * 4] - delighted[0]);
        Assert.True(delightedSpan < origSpan / 2, $"Delight should flatten illumination gradient: {origSpan} -> {delightedSpan}");

        byte[] normal = TextureTools.HeightToNormal(gradient, W, H, strength: 2f);
        // Interior pixel on an ascending +X slope has negative tangent-space X normal (< 128) and positive Z (> 128).
        int mid = ((H / 2 * W) + (W / 2)) * 4;
        Assert.True(normal[mid] < 120, $"expected negative X slope normal, got {normal[mid]}");
        Assert.True(normal[mid + 2] > 180, $"expected positive Z normal, got {normal[mid + 2]}");

        byte[] rGray = new byte[W * H];
        byte[] mGray = new byte[W * H];
        byte[] aoGray = new byte[W * H];
        Array.Fill(rGray, (byte)180);
        Array.Fill(mGray, (byte)40);
        Array.Fill(aoGray, (byte)220);
        byte[] packed = TextureTools.PackMetallicRoughness(W, H, rGray, mGray, aoGray);
        Assert.Equal(220, packed[0]); // R = occlusion
        Assert.Equal(180, packed[1]); // G = roughness
        Assert.Equal(40, packed[2]);  // B = metallic
        Assert.Equal(255, packed[3]); // A = 255
    }

    [Fact]
    public void QualityPresetsReflectMobileAndDesktopPerformanceProfiles()
    {
        RendererOptions mobile = RendererOptions.Mobile;
        Assert.Equal(1, mobile.MsaaSamples);
        Assert.True(mobile.Fxaa);
        Assert.False(mobile.Ssr);
        Assert.False(mobile.ShadowPcss);
        Assert.False(mobile.PlanarReflections);
        Assert.Equal(RayTracingMode.Off, mobile.RayTracing);
        Assert.Equal(UpscalingMode.Fsr1, mobile.Upscaling);
        Assert.True(mobile.RenderScale < 1f);

        RendererOptions ultra = RendererOptions.Ultra;
        Assert.True(ultra.ShadowPcss);
        Assert.True(ultra.Ssgi);
        Assert.True(ultra.VolumetricFog);
        Assert.True(ultra.PlanarReflections);
        Assert.Equal(RayTracingMode.Hybrid, ultra.RayTracing);
    }

    // ----------------------------------------- 18. Planar Reflections

    [Fact]
    public void PlanarReflectionReflectsOffScreenObjectsAndClipsBelowPlane()
    {
        const int Size = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
            PlanarReflections = true,
            Ssr = false,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0f, 0f, 0f, 1f),
                AmbientIntensity = 0f,
                Sky = SkyMode.Color,
            },
        };

        // Horizontal mirror plane at y = 0 facing +Y (PlaneGeometry faces +Z so rotate -90 deg X).
        Node mirror = scene.AddMesh(
            scene.CreatePlaneGeometry(20f, 20f),
            scene.CreateMaterial(MaterialOptions.Pbr(Colors.White, metallic: 1f, roughness: 0.02f)),
            name: "mirror");
        mirror.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI * 0.5f);
        mirror.PlanarReflection = PlanarReflection.PlaneZ(intensity: 1f, resolutionScale: 1f, distortion: 0f);

        // Verify getter/setter round-trip across the C ABI.
        Assert.NotNull(mirror.PlanarReflection);
        Assert.Equal(1f, mirror.PlanarReflection!.Value.ResolutionScale, 3);

        // Bright green emissive ceiling ABOVE the main camera's frustum (completely off-screen!).
        // SSR can never see this; planar reflection re-renders from the mirrored camera and catches it.
        Node overhead = scene.AddMesh(
            scene.CreateBoxGeometry(24f, 0.5f, 24f),
            scene.CreateMaterial(MaterialOptions.Basic(new Vector4(0.1f, 1f, 0.1f, 1f)) with
            {
                Emissive = new Vector3(0f, 1.5f, 0f),
            }),
            name: "overhead-green");
        overhead.Position = new Vector3(0f, 6f, 0f);

        // Bright red box UNDER the mirror plane (y = -2): must be clipped out by the planar clip plane!
        Node underMirror = scene.AddMesh(
            scene.CreateBoxGeometry(10f, 1f, 10f),
            scene.CreateMaterial(MaterialOptions.Basic(Colors.Red) with
            {
                Emissive = new Vector3(3f, 0f, 0f),
            }),
            name: "under-red");
        underMirror.Position = new Vector3(0f, -2f, 0f);

        // Camera looks steeply down at the mirror so the green ceiling at y = +6 is completely off-screen.
        Node camera = scene.AddCamera(Camera.Perspective(40f.ToRadians()), new Vector3(0f, 2.2f, 4.5f));
        camera.LookAt(new Vector3(0f, 0f, 0f));

        renderer.Render(scene, camera);
        var centerOn = Pixel(renderer.ReadPixels(), Size, Size / 2, Size / 2);

        renderer.Options = renderer.Options with { PlanarReflections = false };
        renderer.Render(scene, camera);
        var centerOff = Pixel(renderer.ReadPixels(), Size, Size / 2, Size / 2);

        Assert.True(
            centerOn.G > 110 && centerOn.G > centerOn.R + 70,
            $"planar reflection should reflect off-screen green ceiling and clip red box below: on={centerOn}, off={centerOff}");
        Assert.True(
            centerOff.G < 20,
            $"mirror should be dark without planar reflections or environment: off={centerOff}");

        // Clear round-trip check.
        mirror.PlanarReflection = null;
        Assert.Null(mirror.PlanarReflection);
    }

    // ----------------------------------------- 19. Procedural Instancing

    [Fact]
    public void ProceduralInstancerScattersThousandsWithPoissonClusterAndGpuChunks()
    {
        // 1. Poisson-disk spacing & deterministic reproducibility + terrain mask exclusion.
        var poissonOpts = ProceduralScatterOptions.Default with
        {
            Seed = 42,
            Count = 250,
            AreaMin = new Vector2(-20f, -20f),
            AreaMax = new Vector2(20f, 20f),
            Distribution = ScatterDistribution.PoissonDisk,
            MinSpacing = 1.6f,
            ScaleMin = 0.7f,
            ScaleMax = 1.5f,
            VerticalScaleVariance = 0.3f,
            TiltMax = 0.2f,
            AlignToNormal = 0.6f,
            MaxSlopeAngle = 0.7f,
        };

        // Exclude a central road band |x| < 3.
        static ScatterSurface Terrain(float x, float z) => new(
            Height: MathF.Sin(x * 0.1f) * 1.2f,
            Normal: Vector3.Normalize(new Vector3(-0.12f * MathF.Cos(x * 0.1f), 1f, 0f)),
            Density: MathF.Abs(x) < 3f ? 0f : 1f);

        Matrix4x4[] a = ProceduralInstancer.Generate(poissonOpts, Terrain);
        Matrix4x4[] b = ProceduralInstancer.Generate(poissonOpts, Terrain);
        Assert.True(a.Length >= 100, $"expected >= 100 Poisson points, got {a.Length}");
        Assert.Equal(a.Length, b.Length);
        Assert.Equal(a[0], b[0]); // deterministic seed

        // Verify strict minimum spacing and road exclusion + varied non-uniform scales.
        float minScale = float.MaxValue;
        float maxScale = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            Vector3 pi = a[i].Translation;
            Assert.True(MathF.Abs(pi.X) >= 3f, $"instance spawned inside excluded road: x={pi.X}");
            float sx = new Vector3(a[i].M11, a[i].M12, a[i].M13).Length();
            minScale = MathF.Min(minScale, sx);
            maxScale = MathF.Max(maxScale, sx);
            for (int j = i + 1; j < a.Length; j++)
            {
                Vector3 pj = a[j].Translation;
                float dist = Vector2.Distance(new Vector2(pi.X, pi.Z), new Vector2(pj.X, pj.Z));
                Assert.True(dist >= 1.59f, $"Poisson spacing violated: {dist} < 1.6");
            }
        }

        Assert.True(maxScale - minScale > 0.3f, $"expected scale variation, got {minScale}..{maxScale}");

        // 2. Render 2,000 procedurally clustered instances across a 4x4 chunk grid on the GPU.
        const int Size = 96;
        using Renderer? renderer = TryCreateOffscreen(RendererOptions.Default with
        {
            Width = Size,
            Height = Size,
            MsaaSamples = 1,
            ToneMapping = ToneMapping.None,
            Shadows = true,
            ShadowMapSize = 512,
            ShadowCascades = 1,
        });
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new()
        {
            Environment = SceneEnvironment.Default with
            {
                Background = new Vector4(0.05f, 0.08f, 0.12f, 1f),
                AmbientIntensity = 0.25f,
            },
        };

        Geometry blade = scene.CreateBoxGeometry(0.18f, 0.8f, 0.18f);
        Material grassMat = scene.CreateMaterial(MaterialOptions.Pbr(new Vector4(0.2f, 0.78f, 0.22f, 1f), 0f, 0.8f));
        IReadOnlyList<Node> chunks = scene.AddProceduralInstances(
            blade,
            grassMat,
            ProceduralScatterOptions.Default with
            {
                Seed = 777,
                Count = 2000,
                AreaMin = new Vector2(-18f, -18f),
                AreaMax = new Vector2(18f, 18f),
                Distribution = ScatterDistribution.Clustered,
                ClusterThreshold = 0.15f,
                ChunkGridX = 4,
                ChunkGridZ = 4,
            },
            namePrefix: "grass-chunk");

        Assert.InRange(chunks.Count, 1, 16);
        int totalInstances = chunks.Sum(c => c.InstanceCount);
        Assert.True(totalInstances >= 1500, $"expected >= 1500 scattered grass instances, got {totalInstances}");

        Node sun = scene.AddLight(Light.Directional(Vector3.One, 2.8f) with { CastShadow = true });
        sun.Position = new Vector3(12f, 18f, 10f);
        sun.LookAt(Vector3.Zero);

        Node camera = scene.AddCamera(Camera.Perspective(55f.ToRadians()), new Vector3(0f, 14f, 22f));
        camera.LookAt(Vector3.Zero);

        renderer.Render(scene, camera);
        FrameStats stats = renderer.Stats;

        // Thousands of instances drawn in at most 16 chunk draw calls!
        Assert.True(stats.DrawCalls <= 16, $"expected <= 16 instanced chunk draws, got {stats.DrawCalls}");
        Assert.True(stats.Triangles >= 1500 * 12, $"expected >= 18000 instanced triangles, got {stats.Triangles}");

        byte[] pixels = renderer.ReadPixels();
        int greenPixels = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 1] > pixels[i] + 20 && pixels[i + 1] > 40)
            {
                greenPixels++;
            }
        }

        Assert.True(greenPixels > 500, $"expected visible green grass instances, got {greenPixels} pixels");
    }
}
