//! Three.Net native core engine.
//!
//! A cross platform 3D engine (wgpu based) exposing a stable C ABI so that the
//! managed `ThreeNet` .NET library can drive rendering, scene graph and asset
//! loading with zero copy interop wherever possible.
//!
//! Made by Gravicode Studios - led by Kang Fadhil.

pub mod android;
pub mod animation;
pub mod audio;
pub mod archives;
pub mod assets;
pub mod bvh;
pub mod camera;
pub mod collada;
pub mod compute;
pub mod compressed;
pub mod decal;
pub mod draco;
pub mod error;
pub mod fbx;
pub mod gamepad;
pub mod ffi;
pub mod geometry;
pub mod ifc;
pub mod light;
pub mod light_probe;
pub mod lightmap;
pub mod loaders;
pub mod material;
#[cfg(feature = "mesh-tools")]
pub mod meshopt_tools;
pub mod overlay;
pub mod physics;
pub mod planar_reflection;
pub mod ply;
pub mod math;
pub mod raycast;
pub mod reflection_probe;
pub mod renderer;
pub mod scene;
pub mod shader;
pub mod stl;
pub mod svg;
pub mod tds;
pub mod texture;
pub mod usd;
pub mod vox;
pub mod vrml;
pub mod window;
pub mod xr;

pub use camera::{Camera, Projection};
pub use decal::Decal;
pub use error::{Error, Result};
pub use geometry::{Geometry, Vertex, primitives};
pub use light::{Light, LightKind};
pub use lightmap::LightmapOptions;
pub use material::{AlphaMode, Material, ShadingModel};
pub use math::Transform;
pub use planar_reflection::PlanarReflection;
pub use reflection_probe::ReflectionProbe;
pub use renderer::{
    Capabilities, DebugView, RayTracingMode, RenderPath, Renderer, RendererConfig, ToneMapping,
    UpscalingMode,
};
pub use scene::{NodeId, Scene, SkyMode};

/// Semantic version of the native core, exposed to the managed layer so it can
/// verify that the shipped native binary matches the binding surface.
pub const VERSION: &str = env!("CARGO_PKG_VERSION");

/// ABI revision of the exported C surface. Bumped whenever an exported symbol
/// changes shape; the managed side refuses to load a mismatching binary.
pub const ABI_VERSION: u32 = 39;

/// Returns a process wide unique, non zero version stamp for geometry, material and texture data.
///
/// The renderer caches GPU resources by arena id and re-uploads when the version differs. Arena ids are
/// recycled after a destroy, so per object counters starting at 1 let a new object match the stale cache
/// entry of the one it replaced and draw with the old buffers. One global counter makes that impossible.
pub(crate) fn next_resource_version() -> u32 {
    use std::sync::atomic::{AtomicU32, Ordering};
    static NEXT: AtomicU32 = AtomicU32::new(1);
    loop {
        let v = NEXT.fetch_add(1, Ordering::Relaxed);
        if v != 0 {
            return v;
        }
    }
}
