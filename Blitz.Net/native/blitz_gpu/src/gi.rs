//! 2D global illumination with radiance cascades (an optional lighting mode).
//!
//! Lights become small opaque emitter discs, occluder segments become thick opaque lines, an optional emissive
//! map adds emitting sprites and an optional mask adds occluders drawn from sprites. A jump-flood distance field
//! accelerates ray marching; cascades are traced and merged top-down and cascade 0 is averaged into a fluence
//! map that multiplies the target like the classic light map. See `shaders/gi.wgsl` for the passes.

use std::collections::HashMap;

use bytemuck::{Pod, Zeroable};

use crate::gpu::{grow_vertex_buffer, make_texture, Gpu, Result, Tex};

const SCENE_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Rgba16Float;
const JFA_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Rgba32Float;

/// GI settings from the managed side.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GiParams {
    /// Ambient + directional light (linear multipliers), w = GI intensity.
    pub ambient: [f32; 4],
    /// 0 = automatic (enough cascades to cross the screen diagonal).
    pub cascades: u32,
    /// Rays of cascade 0 per probe: 4 or 16.
    pub base_rays: u32,
    /// GI resolution divisor (1..4).
    pub downscale: u32,
    /// Emissive map target id (0 = none).
    pub emissive: u32,
    /// Occlusion mask target id (0 = none).
    pub mask: u32,
    /// Interval length of cascade 0, in GI pixels.
    pub interval: f32,
    /// Bounce strength (0 = off): last frame's light re-emitted by walls, tinted by the target color.
    pub bounce: f32,
    /// Radius of a light's emitter disc, in target pixels.
    pub source_radius: f32,
    /// Occluder line width, in target pixels.
    pub occluder_width: f32,
    /// Multiplier for emissive-map radiance.
    pub emissive_scale: f32,
    pub pad: [f32; 2],
}

/// A light in target pixels: (x, y, radius in target px, 0) and (r, g, b, 0) linear with intensity applied.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GiLight {
    pub pos: [f32; 4],
    pub color: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable, Default)]
struct GiUniform {
    size: [f32; 4],
    cascade: [f32; 4],
    probes: [f32; 4],
    ray: [f32; 4],
    misc: [f32; 4],
    ambient: [f32; 4],
    flags: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct GeoInstance {
    a: [f32; 4],
    b: [f32; 4],
    c: [f32; 4],
}

struct GiTextures {
    w: u32,
    h: u32,
    cw: u32,
    ch: u32,
    geo: Tex,
    scene: Tex,
    jfa: [Tex; 2],
    cascade: [Tex; 2],
    gi: Tex,
    prev: Tex,
    has_prev: bool,
}

pub(crate) struct GiState {
    module: wgpu::ShaderModule,
    layout: wgpu::BindGroupLayout,
    pipelines: HashMap<(&'static str, wgpu::TextureFormat), wgpu::RenderPipeline>,
    targets: HashMap<u32, GiTextures>,
    geo_buffer: wgpu::Buffer,
}

/// Cascade geometry for a GI resolution: (count, per-cascade (side, spacing, probes_x, probes_y), texture size).
pub fn plan(w: u32, h: u32, base_rays: u32, interval: f32, requested: u32) -> (u32, Vec<(u32, u32, u32, u32)>, u32, u32) {
    let base_side = if base_rays >= 16 { 4 } else { 2 };
    let diag = ((w * w + h * h) as f32).sqrt();
    let mut count = requested;
    if count == 0 {
        count = 1;
        while interval * ((4f32.powi(count as i32) - 1.0) / 3.0) < diag && count < 8 {
            count += 1;
        }
    }
    let count = count.clamp(1, 8);
    let mut levels = Vec::new();
    let (mut cw, mut ch) = (1, 1);
    for n in 0..count {
        let spacing = 1u32 << n;
        let side = base_side << n;
        let px = w.div_ceil(spacing);
        let py = h.div_ceil(spacing);
        cw = cw.max(px * side);
        ch = ch.max(py * side);
        levels.push((side, spacing, px, py));
    }
    (count, levels, cw, ch)
}

impl Gpu {
    fn gi_state(&mut self) -> &mut GiState {
        if self.gi.is_none() {
            let module = self.device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some("blitz.gi"),
                source: wgpu::ShaderSource::Wgsl(include_str!("shaders/gi.wgsl").into()),
            });
            let tex = |binding: u32| wgpu::BindGroupLayoutEntry {
                binding,
                visibility: wgpu::ShaderStages::FRAGMENT,
                ty: wgpu::BindingType::Texture {
                    sample_type: wgpu::TextureSampleType::Float { filterable: false },
                    view_dimension: wgpu::TextureViewDimension::D2,
                    multisampled: false,
                },
                count: None,
            };
            let layout = self.device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("blitz.gi.textures"),
                entries: &[tex(0), tex(1), tex(2), tex(3), tex(4)],
            });
            let geo_buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("blitz.gi.geo"),
                size: 48 * 256,
                usage: wgpu::BufferUsages::VERTEX | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            self.gi = Some(Box::new(GiState { module, layout, pipelines: HashMap::new(), targets: HashMap::new(), geo_buffer }));
        }
        self.gi.as_mut().unwrap()
    }

    fn gi_pipeline(&mut self, entry: &'static str, format: wgpu::TextureFormat) -> wgpu::RenderPipeline {
        let uniform_layout = self.layouts.uniform.clone();
        let device = self.device.clone();
        let st = self.gi_state();
        if let Some(p) = st.pipelines.get(&(entry, format)) {
            return p.clone();
        }
        let geo = entry == "fs_geo";
        let layout = if geo {
            device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("blitz.gi.geo"),
                bind_group_layouts: &[Some(&uniform_layout)],
                immediate_size: 0,
            })
        } else {
            device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("blitz.gi"),
                bind_group_layouts: &[Some(&uniform_layout), Some(&st.layout)],
                immediate_size: 0,
            })
        };
        let attrs = wgpu::vertex_attr_array![0 => Float32x4, 1 => Float32x4, 2 => Float32x4];
        let buffers = [Some(wgpu::VertexBufferLayout { array_stride: 48, step_mode: wgpu::VertexStepMode::Instance, attributes: &attrs })];
        let p = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some(entry),
            layout: Some(&layout),
            vertex: wgpu::VertexState {
                module: &st.module,
                entry_point: Some(if geo { "vs_geo" } else { "vs_full" }),
                buffers: if geo { &buffers } else { &[] },
                compilation_options: Default::default(),
            },
            fragment: Some(wgpu::FragmentState {
                module: &st.module,
                entry_point: Some(entry),
                targets: &[Some(wgpu::ColorTargetState { format, blend: None, write_mask: wgpu::ColorWrites::ALL })],
                compilation_options: Default::default(),
            }),
            primitive: wgpu::PrimitiveState { cull_mode: None, ..Default::default() },
            depth_stencil: None,
            multisample: wgpu::MultisampleState::default(),
            multiview_mask: None,
            cache: None,
        });
        st.pipelines.insert((entry, format), p.clone());
        p
    }

    /// One full-screen GI pass into `dst` reading up to five textures.
    fn gi_pass(&mut self, enc: &mut wgpu::CommandEncoder, entry: &'static str, dst: &wgpu::TextureView, format: wgpu::TextureFormat, srcs: [&wgpu::TextureView; 5], u: &GiUniform) {
        let pipeline = self.gi_pipeline(entry, format);
        let offset = self.arena.push(u);
        let st = self.gi.as_ref().unwrap();
        let bind = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some(entry),
            layout: &st.layout,
            entries: &[
                wgpu::BindGroupEntry { binding: 0, resource: wgpu::BindingResource::TextureView(srcs[0]) },
                wgpu::BindGroupEntry { binding: 1, resource: wgpu::BindingResource::TextureView(srcs[1]) },
                wgpu::BindGroupEntry { binding: 2, resource: wgpu::BindingResource::TextureView(srcs[2]) },
                wgpu::BindGroupEntry { binding: 3, resource: wgpu::BindingResource::TextureView(srcs[3]) },
                wgpu::BindGroupEntry { binding: 4, resource: wgpu::BindingResource::TextureView(srcs[4]) },
            ],
        });
        let mut pass = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some(entry),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view: dst,
                depth_slice: None,
                resolve_target: None,
                ops: wgpu::Operations { load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT), store: wgpu::StoreOp::Store },
            })],
            depth_stencil_attachment: None,
            timestamp_writes: None,
            occlusion_query_set: None,
            multiview_mask: None,
        });
        pass.set_pipeline(&pipeline);
        pass.set_bind_group(0, &self.arena.bind, &[offset]);
        pass.set_bind_group(1, &bind, &[]);
        pass.draw(0..3, 0..1);
    }

    /// The view of a managed texture or render target (white 1x1 when unknown).
    fn gi_view(&self, id: u32) -> wgpu::TextureView {
        if let Some(t) = self.targets.get(&id) {
            return t.main.view.clone();
        }
        self.texture_view_and_gen(id).0.clone()
    }

    /// Lights render target `id` with radiance cascades. `occluders` are segments in target pixels.
    pub fn gi_apply(&mut self, id: u32, p: &GiParams, lights: &[GiLight], occluders: &[[f32; 4]]) -> Result<()> {
        let (tw, th) = {
            let t = self.targets.get(&id).ok_or("render target was not uploaded")?;
            (t.width, t.height)
        };
        let ds = p.downscale.clamp(1, 4);
        let (w, h) = (tw.div_ceil(ds), th.div_ceil(ds));
        let interval = if p.interval > 0.0 { p.interval } else { 1.0 };
        let (count, levels, cw, ch) = plan(w, h, p.base_rays, interval, p.cascades);
        let dsf = ds as f32;

        // Textures (per target, recreated on resize).
        {
            let device = self.device.clone();
            let live: Vec<u32> = self.targets.keys().copied().collect();
            let st = self.gi_state();
            st.targets.retain(|k, _| live.contains(k));
            let ok = st.targets.get(&id).is_some_and(|t| t.w == w && t.h == h && t.cw == cw && t.ch == ch);
            if !ok {
                let usage = wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::TEXTURE_BINDING;
                let mk = |label: &str, w: u32, h: u32, f: wgpu::TextureFormat| make_texture(&device, label, w, h, f, usage);
                st.targets.insert(
                    id,
                    GiTextures {
                        w,
                        h,
                        cw,
                        ch,
                        geo: mk("blitz.gi.geo", w, h, SCENE_FORMAT),
                        scene: mk("blitz.gi.scene", w, h, SCENE_FORMAT),
                        jfa: [mk("blitz.gi.jfa0", w, h, JFA_FORMAT), mk("blitz.gi.jfa1", w, h, JFA_FORMAT)],
                        cascade: [mk("blitz.gi.c0", cw, ch, SCENE_FORMAT), mk("blitz.gi.c1", cw, ch, SCENE_FORMAT)],
                        gi: mk("blitz.gi.fluence", w, h, SCENE_FORMAT),
                        prev: mk("blitz.gi.prev", w, h, SCENE_FORMAT),
                        has_prev: false,
                    },
                );
            }
        }

        // Geometry instances in GI pixels: walls first, then light discs on top.
        let half = (p.occluder_width.max(1.0) / dsf) * 0.5;
        let src_r = (p.source_radius.max(1.0) / dsf).max(1.0);
        let mut geo: Vec<GeoInstance> = Vec::with_capacity(occluders.len() + lights.len());
        for o in occluders {
            geo.push(GeoInstance { a: [o[0] / dsf, o[1] / dsf, o[2] / dsf, o[3] / dsf], b: [0.0, 0.0, 0.0, 0.0], c: [half.max(0.75), 0.0, 0.0, 0.0] });
        }
        for l in lights {
            // Radiance chosen so the 2D fluence (~ radiance * r / (pi d)) is about `color` at half the light's
            // radius: the classic Radius stays meaningful as "reach".
            let reach = (l.pos[2] / dsf * 0.5).max(src_r * 2.0);
            let k = std::f32::consts::PI * reach / src_r;
            geo.push(GeoInstance {
                a: [l.pos[0] / dsf, l.pos[1] / dsf, 0.0, 0.0],
                b: [l.color[0] * k, l.color[1] * k, l.color[2] * k, 1.0],
                c: [src_r, 0.0, 0.0, 0.0],
            });
        }
        if !geo.is_empty() {
            let bytes: &[u8] = bytemuck::cast_slice(&geo);
            let st = self.gi.as_mut().unwrap();
            grow_vertex_buffer(&self.device, &mut st.geo_buffer, bytes.len() as u64);
            self.queue.write_buffer(&self.gi.as_ref().unwrap().geo_buffer, 0, bytes);
        }

        let (geo_v, scene_v, jfa_v, cas_v, gi_v, prev_v, has_prev) = {
            let t = &self.gi.as_ref().unwrap().targets[&id];
            (
                t.geo.view.clone(),
                t.scene.view.clone(),
                [t.jfa[0].view.clone(), t.jfa[1].view.clone()],
                [t.cascade[0].view.clone(), t.cascade[1].view.clone()],
                t.gi.view.clone(),
                t.prev.view.clone(),
                t.has_prev,
            )
        };
        let target_v = self.targets[&id].main.view.clone();
        let white = self.texture_view_and_gen(0).0.clone();
        let emissive_v = if p.emissive != 0 { self.gi_view(p.emissive) } else { white.clone() };
        let mask_v = if p.mask != 0 { self.gi_view(p.mask) } else { white.clone() };

        let base = GiUniform {
            size: [w as f32, h as f32, tw as f32, th as f32],
            misc: [0.0, p.bounce.max(0.0), dsf, if self.hdr { 0.0 } else { 1.0 }],
            ambient: p.ambient,
            flags: [
                (p.emissive != 0) as u32 as f32,
                (p.mask != 0) as u32 as f32,
                if p.emissive_scale > 0.0 { p.emissive_scale } else { 1.0 },
                has_prev as u32 as f32,
            ],
            ..Default::default()
        };
        let mut enc = self.encoder("blitz.gi");

        // 1. Geometry.
        {
            let pipeline = self.gi_pipeline("fs_geo", SCENE_FORMAT);
            let offset = self.arena.push(&base);
            let mut pass = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("blitz.gi.geo"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &geo_v,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations { load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT), store: wgpu::StoreOp::Store },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            if !geo.is_empty() {
                pass.set_pipeline(&pipeline);
                pass.set_bind_group(0, &self.arena.bind, &[offset]);
                pass.set_vertex_buffer(0, self.gi.as_ref().unwrap().geo_buffer.slice(..));
                pass.draw(0..6, 0..geo.len() as u32);
            }
        }

        // 2. Scene compose.
        self.gi_pass(&mut enc, "fs_compose", &scene_v, SCENE_FORMAT, [&geo_v, &emissive_v, &mask_v, &prev_v, &target_v], &base);

        // 3. Jump flood.
        self.gi_pass(&mut enc, "fs_seed", &jfa_v[0], JFA_FORMAT, [&scene_v, &white, &white, &white, &white], &base);
        let mut cur = 0;
        let mut step = (w.max(h).next_power_of_two() / 2).max(1);
        loop {
            let mut u = base;
            u.misc[0] = step as f32;
            let (src, dst) = (jfa_v[cur].clone(), jfa_v[cur ^ 1].clone());
            self.gi_pass(&mut enc, "fs_jfa", &dst, JFA_FORMAT, [&src, &white, &white, &white, &white], &u);
            cur ^= 1;
            if step == 1 {
                break;
            }
            step /= 2;
        }
        let jfa = jfa_v[cur].clone();

        // 4. Cascades, top to bottom.
        let mut c = 0usize;
        for n in (0..count as usize).rev() {
            let (side, spacing, px, py) = levels[n];
            let (up_side, up_spacing, upx, upy) = if n + 1 < count as usize { levels[n + 1] } else { (side, spacing, px, py) };
            let start = interval * ((4f32.powi(n as i32) - 1.0) / 3.0);
            let end = interval * ((4f32.powi(n as i32 + 1) - 1.0) / 3.0);
            let mut u = base;
            u.cascade = [n as f32, count as f32, side as f32, spacing as f32];
            u.probes = [px as f32, py as f32, upx as f32, upy as f32];
            u.ray = [start, end, up_side as f32, up_spacing as f32];
            let (upper, dst) = (cas_v[c ^ 1].clone(), cas_v[c].clone());
            self.gi_pass(&mut enc, "fs_cascade", &dst, SCENE_FORMAT, [&scene_v, &jfa, &upper, &white, &white], &u);
            c ^= 1;
        }
        let c0 = cas_v[c ^ 1].clone();

        // 5. Fluence.
        {
            let (side, spacing, px, py) = levels[0];
            let mut u = base;
            u.cascade = [0.0, count as f32, side as f32, spacing as f32];
            u.probes = [px as f32, py as f32, 0.0, 0.0];
            self.gi_pass(&mut enc, "fs_fluence", &gi_v, SCENE_FORMAT, [&c0, &white, &white, &white, &white], &u);
        }

        // 6. Composite into the target (main -> scratch, then swap).
        let format = self.main_format();
        let scratch = self.targets[&id].scratch.view.clone();
        self.gi_pass(&mut enc, "fs_gi_composite", &scratch, format, [&target_v, &gi_v, &white, &white, &white], &base);
        {
            let t = self.targets.get_mut(&id).unwrap();
            std::mem::swap(&mut t.main, &mut t.scratch);
        }
        // Keep this frame's fluence for the next frame's bounce.
        {
            let t = self.gi.as_mut().unwrap().targets.get_mut(&id).unwrap();
            std::mem::swap(&mut t.gi, &mut t.prev);
            t.has_prev = true;
        }
        self.submit(enc).map(|_| ())
    }

    /// Reads back the last fluence map (GI resolution, RGBA16F as f32 RGBA), for tests and tools.
    pub fn gi_read_fluence(&mut self, id: u32, out: &mut [f32]) -> Result<(u32, u32)> {
        let (w, h, tex) = {
            let st = self.gi.as_ref().ok_or("GI has not run")?;
            let t = st.targets.get(&id).ok_or("GI has not run on this target")?;
            (t.w, t.h, t.prev.texture.clone())
        };
        if out.len() < (w * h * 4) as usize {
            return Ok((w, h));
        }
        // Convert to RGBA32F through a pass so the copy is plain f32.
        let usage = wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC;
        let tmp = make_texture(&self.device, "blitz.gi.readback", w, h, JFA_FORMAT, usage);
        let view = tex.create_view(&Default::default());
        let white = self.texture_view_and_gen(0).0.clone();
        let mut enc = self.encoder("blitz.gi.read");
        let u = GiUniform { size: [w as f32, h as f32, w as f32, h as f32], misc: [0.0, 0.0, 1.0, 0.0], ambient: [0.0, 0.0, 0.0, 1.0], ..Default::default() };
        // fs_gi_composite with an all-ones target would multiply; use fs_seed-free copy: composite of (1,1,1) * gi.
        self.gi_pass(&mut enc, "fs_copy_f32", &tmp.view, JFA_FORMAT, [&view, &white, &white, &white, &white], &u);
        let row = (w * 16).div_ceil(256) * 256;
        let buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("blitz.gi.readback"),
            size: row as u64 * h as u64,
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        enc.copy_texture_to_buffer(
            wgpu::TexelCopyTextureInfo { texture: &tmp.texture, mip_level: 0, origin: wgpu::Origin3d::ZERO, aspect: wgpu::TextureAspect::All },
            wgpu::TexelCopyBufferInfo { buffer: &buffer, layout: wgpu::TexelCopyBufferLayout { offset: 0, bytes_per_row: Some(row), rows_per_image: Some(h) } },
            wgpu::Extent3d { width: w, height: h, depth_or_array_layers: 1 },
        );
        let index = self.submit(enc)?;
        let slice = buffer.slice(..);
        let (tx, rx) = std::sync::mpsc::channel();
        slice.map_async(wgpu::MapMode::Read, move |r| {
            let _ = tx.send(r);
        });
        self.device
            .poll(wgpu::PollType::Wait { submission_index: Some(index), timeout: None })
            .map_err(|e| format!("poll failed: {e}"))?;
        rx.recv().map_err(|e| e.to_string())?.map_err(|e| format!("map failed: {e}"))?;
        {
            let data = slice.get_mapped_range().map_err(|e| e.to_string())?;
            for y in 0..h as usize {
                let src: &[f32] = bytemuck::cast_slice(&data[y * row as usize..y * row as usize + (w * 16) as usize]);
                out[y * (w * 4) as usize..(y + 1) * (w * 4) as usize].copy_from_slice(src);
            }
        }
        buffer.unmap();
        Ok((w, h))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn shader_validates() {
        let src = include_str!("shaders/gi.wgsl");
        let module = naga::front::wgsl::parse_str(src).map_err(|e| e.emit_to_string(src)).unwrap();
        naga::valid::Validator::new(naga::valid::ValidationFlags::all(), naga::valid::Capabilities::empty())
            .validate(&module)
            .map_err(|e| e.emit_to_string(src))
            .unwrap();
    }

    #[test]
    fn plan_covers_the_diagonal() {
        let (count, levels, cw, ch) = plan(320, 180, 4, 1.0, 0);
        let reach = (4f32.powi(count as i32) - 1.0) / 3.0;
        assert!(reach >= (320f32 * 320.0 + 180.0 * 180.0).sqrt(), "{count} cascades reach {reach}");
        assert_eq!(levels[0], (2, 1, 320, 180));
        assert!(cw >= 640 && ch >= 360);
    }
}
