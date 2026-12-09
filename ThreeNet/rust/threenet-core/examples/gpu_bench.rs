//! Fill-rate benchmark for weak mobile GPUs: a full screen of lit PBR surfaces
//! under several lights, rendered offscreen and read back, frame after frame.
//!
//! `cargo run --release --example gpu_bench -- [width] [height] [frames] [lights] [basic]`
//!
//! On Android build it with `cargo ndk -t arm64-v8a --platform 26 build --release --example gpu_bench`,
//! push it to `/data/local/tmp` and run it from `adb shell`.

use std::time::Instant;

use threenet_core::geometry::primitives;
use threenet_core::light::Light;
use threenet_core::material::Material;
use threenet_core::math::{Vec3, Vec4};
use threenet_core::renderer::{Renderer, RendererConfig};
use threenet_core::scene::Scene;

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let arg = |i: usize, default: u32| args.get(i).and_then(|s| s.parse().ok()).unwrap_or(default);
    let width = arg(1, 1440);
    let height = arg(2, 900);
    let frames = arg(3, 10);
    let lights = arg(4, 8);
    let basic = args.get(5).is_some_and(|s| s == "basic");

    let mut renderer = Renderer::new_offscreen(RendererConfig {
        width,
        height,
        msaa_samples: 1,
        bloom: false,
        shadows: false,
        ssao: false,
        bgra_output: true,
        ..Default::default()
    })
    .expect("renderer");
    println!(
        "adapter: {} {}x{} lights={lights} basic={basic}",
        renderer.adapter_name(),
        width,
        height
    );

    let mut scene = Scene::new();
    let geometry = scene.add_geometry(primitives::sphere(1.0, 32, 16));
    let floor = scene.add_geometry(primitives::plane(40.0, 40.0, 1, 1));
    let material = if basic {
        Material::basic(Vec4::new(0.8, 0.7, 0.6, 1.0))
    } else {
        Material::pbr(Vec4::new(0.8, 0.7, 0.6, 1.0), 0.0, 0.6)
    };
    let material = scene.add_material(material);
    let floor_node = scene.add_mesh(None, floor, material).unwrap();
    scene.node_mut(floor_node).unwrap().transform.rotation =
        threenet_core::math::Quat::from_rotation_x(-std::f32::consts::FRAC_PI_2);
    for i in 0..30 {
        let node = scene.add_mesh(None, geometry, material).unwrap();
        scene.node_mut(node).unwrap().transform.translation =
            Vec3::new((i % 6) as f32 * 2.5 - 6.0, 1.0, (i / 6) as f32 * 2.5 - 6.0);
    }

    let sun = scene.create_node(None).unwrap();
    {
        let node = scene.node_mut(sun).unwrap();
        node.light = Some(Light::directional(Vec3::ONE, 3.0));
        node.transform.look_at(Vec3::new(-1.0, -2.0, -1.0), Vec3::Y);
    }
    for i in 0..lights.saturating_sub(1) {
        let node = scene.create_node(None).unwrap();
        let node = scene.node_mut(node).unwrap();
        node.light = Some(Light::point(Vec3::new(1.0, 0.9, 0.7), 8.0, 10.0));
        node.transform.translation =
            Vec3::new((i % 4) as f32 * 4.0 - 6.0, 2.5, (i / 4) as f32 * 4.0 - 4.0);
    }

    let camera = scene.create_node(None).unwrap();
    {
        let node = scene.node_mut(camera).unwrap();
        node.camera = Some(threenet_core::camera::Camera::perspective(0.9, 0.1, 200.0));
        node.transform.translation = Vec3::new(0.0, 12.0, 14.0);
        node.transform.look_at(Vec3::ZERO, Vec3::Y);
    }
    scene.mark_dirty(scene.root());

    let mut times = Vec::new();
    for frame in 0..frames {
        let start = Instant::now();
        renderer.render(&mut scene, Some(camera)).expect("render");
        let submitted = start.elapsed();
        let _ = renderer.read_pixels().expect("read pixels");
        let total = start.elapsed();
        println!(
            "frame {frame}: submit {:.1} ms, total {:.1} ms",
            submitted.as_secs_f64() * 1000.0,
            total.as_secs_f64() * 1000.0
        );
        if frame > 0 {
            times.push(total.as_secs_f64() * 1000.0);
        }
    }
    // Throughput without a sync per frame: a batch of frames, then one readback.
    let batch = 10;
    let start = Instant::now();
    for _ in 0..batch {
        renderer.render(&mut scene, Some(camera)).expect("render");
    }
    let pixels = renderer.read_pixels().expect("read pixels");
    // Mean colour and the centre pixel, to see that something was drawn at all.
    let mut sum = [0u64; 4];
    for px in pixels.chunks_exact(4) {
        for c in 0..4 {
            sum[c] += px[c] as u64;
        }
    }
    let n = (pixels.len() / 4).max(1) as u64;
    let centre = ((height / 2 * width + width / 2) * 4) as usize;
    println!(
        "mean rgba {:?} centre {:?}",
        sum.map(|v| v / n),
        &pixels[centre..centre + 4]
    );
    println!(
        "batched: {:.1} ms per frame over {batch} frames",
        start.elapsed().as_secs_f64() * 1000.0 / batch as f64
    );
    if !times.is_empty() {
        times.sort_by(|a, b| a.partial_cmp(b).unwrap());
        println!(
            "median {:.1} ms  stats {:?}",
            times[times.len() / 2],
            renderer.stats()
        );
    }
}
