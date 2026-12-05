//! GPU post effects and 2D lighting, operating on a resident render target.

use bytemuck::{Pod, Zeroable};

use crate::gpu::{grow_vertex_buffer, make_texture, Gpu, PipeKind, PostUniform, Result, HDR_FORMAT, SHADOW_FORMAT};

/// One post effect. kind: 1 bloom (threshold, intensity, radius, passes), 2 vignette (strength, radius),
/// 3 color grade (brightness, contrast, saturation, tint r, g, b in 0..1), 4 scanlines (strength).
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct PostEffect {
    pub kind: u32,
    pub p: [f32; 7],
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct LightParams {
    /// Ambient + directional light, linear multipliers (1 = unchanged).
    pub ambient: [f32; 4],
    pub downscale: i32,
    pub bins: i32,
    pub softness: i32,
    pub pad0: i32,
    pub camera_rotation: f32,
    pub zoom: f32,
    pub pad1: [f32; 2],
}

/// A light already resolved by LightingSystem.GatherLights (screen space, flicker applied).
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct LightDesc {
    /// (screen x, screen y, screen radius, kind: 0 point, 1 spot)
    pub screen: [f32; 4],
    /// (r, g, b, falloff)
    pub color: [f32; 4],
    /// (spot direction, half cone, edge softness, casts shadows 0/1)
    pub spot: [f32; 4],
    /// (world x, world y, world radius, 0)
    pub world: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct LightGlobals {
    map: [f32; 4],
    view: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct ShadowInstance {
    seg: [f32; 4],
    range: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct LightInstance {
    l0: [f32; 4],
    l1: [f32; 4],
    l2: [f32; 4],
    l3: [f32; 4],
}

const PI: f32 = std::f32::consts::PI;
const TAU: f32 = std::f32::consts::TAU;

fn wrap_angle(a: f32) -> f32 {
    let mut x = (a + PI) % TAU;
    if x < 0.0 {
        x += TAU;
    }
    x - PI
}

fn distance_to_segment(a: [f32; 2], b: [f32; 2]) -> f32 {
    let ab = [b[0] - a[0], b[1] - a[1]];
    let len2 = (ab[0] * ab[0] + ab[1] * ab[1]).max(1e-8);
    let t = (-(a[0] * ab[0] + a[1] * ab[1]) / len2).clamp(0.0, 1.0);
    let p = [a[0] + ab[0] * t, a[1] + ab[1] * t];
    (p[0] * p[0] + p[1] * p[1]).sqrt()
}

impl Gpu {
    fn swap_pass(&mut self, enc: &mut wgpu::CommandEncoder, id: u32, entry: &'static str, src_b: Option<&wgpu::TextureView>, u: &PostUniform) -> Result<()> {
        let format = self.main_format();
        let t = self.targets.get(&id).ok_or("unknown render target")?;
        let (main, scratch) = (t.main.view.clone(), t.scratch.view.clone());
        self.fullscreen(enc, entry, &scratch, format, &main, src_b, u, None, false);
        let t = self.targets.get_mut(&id).unwrap();
        std::mem::swap(&mut t.main, &mut t.scratch);
        Ok(())
    }

    pub fn post_apply(&mut self, id: u32, effects: &[PostEffect]) -> Result<()> {
        let (w, h) = {
            let t = self.targets.get(&id).ok_or("render target was not uploaded")?;
            (t.width as f32, t.height as f32)
        };
        let ldr = if self.hdr { 0.0 } else { 1.0 };
        let mut enc = self.encoder("blitz.post");
        for e in effects {
            let mut u = PostUniform { size: [w, h, w, h], ..Default::default() };
            match e.kind {
                1 => self.bloom(&mut enc, id, e, ldr)?,
                2 => {
                    u.p0 = [e.p[0], e.p[1], 0.0, 0.0];
                    self.swap_pass(&mut enc, id, "fs_vignette", None, &u)?;
                }
                3 => {
                    u.p0 = [e.p[0], e.p[1], e.p[2], 0.0];
                    u.p1 = [e.p[3], e.p[4], e.p[5], 0.0];
                    self.swap_pass(&mut enc, id, "fs_grade", None, &u)?;
                }
                4 => {
                    u.p0 = [e.p[0], 0.0, 0.0, 0.0];
                    self.swap_pass(&mut enc, id, "fs_scanlines", None, &u)?;
                }
                _ => return Err(format!("unknown post effect kind {}", e.kind)),
            }
        }
        self.submit(enc).map(|_| ())
    }

    /// Dual-filter bloom: bright pass at half resolution, `levels` Kawase downsamples, the same number of
    /// upsamples, then an additive composite.
    fn bloom(&mut self, enc: &mut wgpu::CommandEncoder, id: u32, e: &PostEffect, ldr: f32) -> Result<()> {
        let (w, h) = {
            let t = &self.targets[&id];
            (t.width, t.height)
        };
        // Spread comparable to the CPU's box blur (radius x passes at quarter resolution).
        let mut levels = (1 + (e.p[2] as i32 * e.p[3] as i32) / 4).clamp(1, 6) as u32;
        while levels > 1 && ((w >> levels) < 2 || (h >> levels) < 2) {
            levels -= 1;
        }
        if (w >> 1) < 2 || (h >> 1) < 2 {
            return Ok(());
        }
        {
            let device = self.device.clone();
            let t = self.targets.get_mut(&id).unwrap();
            let ok = t.bloom_down.len() == levels as usize && t.bloom_down[0].width == (w >> 1).max(1) && t.bloom_down[0].height == (h >> 1).max(1);
            if !ok {
                let usage = wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::TEXTURE_BINDING;
                t.bloom_down = (0..levels).map(|i| make_texture(&device, "blitz.bloom.down", (w >> (i + 1)).max(1), (h >> (i + 1)).max(1), HDR_FORMAT, usage)).collect();
                t.bloom_up = (0..levels).map(|i| make_texture(&device, "blitz.bloom.up", (w >> (i + 1)).max(1), (h >> (i + 1)).max(1), HDR_FORMAT, usage)).collect();
            }
        }
        let (down, up, main): (Vec<(wgpu::TextureView, u32, u32)>, Vec<wgpu::TextureView>, wgpu::TextureView) = {
            let t = &self.targets[&id];
            (
                t.bloom_down.iter().map(|x| (x.view.clone(), x.width, x.height)).collect(),
                t.bloom_up.iter().map(|x| x.view.clone()).collect(),
                t.main.view.clone(),
            )
        };
        let size = |d: (u32, u32), s: (u32, u32)| [d.0 as f32, d.1 as f32, s.0 as f32, s.1 as f32];
        let u = PostUniform { size: size((down[0].1, down[0].2), (w, h)), p0: [e.p[0], 0.0, 0.0, 0.0], ..Default::default() };
        self.fullscreen(enc, "fs_bright", &down[0].0, HDR_FORMAT, &main, None, &u, None, false);
        for i in 1..levels as usize {
            let u = PostUniform { size: size((down[i].1, down[i].2), (down[i - 1].1, down[i - 1].2)), ..Default::default() };
            let (dst, src) = (down[i].0.clone(), down[i - 1].0.clone());
            self.fullscreen(enc, "fs_down", &dst, HDR_FORMAT, &src, None, &u, None, false);
        }
        let mut cur = (down[levels as usize - 1].0.clone(), down[levels as usize - 1].1, down[levels as usize - 1].2);
        for i in (0..levels as usize - 1).rev() {
            let u = PostUniform { size: size((down[i].1, down[i].2), (cur.1, cur.2)), ..Default::default() };
            self.fullscreen(enc, "fs_up", &up[i], HDR_FORMAT, &cur.0, None, &u, None, false);
            cur = (up[i].clone(), down[i].1, down[i].2);
        }
        let u = PostUniform { size: size((w, h), (cur.1, cur.2)), p0: [e.p[1], ldr, 0.0, 0.0], ..Default::default() };
        self.swap_pass(enc, id, "fs_bloom_add", Some(&cur.0), &u)
    }

    /// Renders the light map from resolved lights and occluder segments, then multiplies the target by it.
    pub fn lighting_apply(&mut self, id: u32, params: &LightParams, lights: &[LightDesc], occluders: &[[f32; 4]]) -> Result<()> {
        let (w, h) = {
            let t = self.targets.get(&id).ok_or("render target was not uploaded")?;
            (t.width, t.height)
        };
        let ds = params.downscale.max(1) as u32;
        let mw = w.div_ceil(ds) + 1;
        let mh = h.div_ceil(ds) + 1;
        let bins = params.bins.max(8) as u32;
        let bin_size = TAU / bins as f32;

        // Shadow instances: the same segment/bin ranges BuildShadowMap walks on the CPU.
        let mut shadows: Vec<ShadowInstance> = Vec::new();
        let mut light_instances: Vec<LightInstance> = Vec::with_capacity(lights.len());
        let mut rows = 0u32;
        for l in lights {
            let mut row = -1.0f32;
            let world_radius = l.world[2];
            if l.spot[3] != 0.0 && !occluders.is_empty() {
                row = rows as f32;
                rows += 1;
                let max_dist = world_radius * 2.0;
                for o in occluders {
                    let a = [o[0] - l.world[0], o[1] - l.world[1]];
                    let b = [o[2] - l.world[0], o[3] - l.world[1]];
                    if distance_to_segment(a, b) > world_radius {
                        continue;
                    }
                    let ang_a = a[1].atan2(a[0]);
                    let ang_b = b[1].atan2(b[0]);
                    let span = wrap_angle(ang_b - ang_a);
                    let start = if span >= 0.0 { ang_a } else { ang_b };
                    let bin_start = ((start + PI) / bin_size).floor() as i64;
                    let count = (span.abs() / bin_size).ceil() as i64 + 1;
                    let mut s = bin_start;
                    let e = bin_start + count.min(bins as i64 - 1);
                    while s <= e {
                        let sm = s.rem_euclid(bins as i64);
                        let len = (e - s).min(bins as i64 - 1 - sm);
                        shadows.push(ShadowInstance { seg: [a[0], a[1], b[0], b[1]], range: [sm as f32, (sm + len) as f32, row, max_dist] });
                        s += len + 1;
                    }
                }
            }
            light_instances.push(LightInstance {
                l0: l.screen,
                l1: l.color,
                l2: [l.spot[0], l.spot[1], l.spot[2], row],
                l3: [world_radius * 2.0, 0.0, 0.0, 0.0],
            });
        }

        // Resources.
        {
            let device = self.device.clone();
            let t = self.targets.get_mut(&id).unwrap();
            if t.light_map.as_ref().is_none_or(|m| m.width != mw || m.height != mh) {
                let usage = wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::TEXTURE_BINDING;
                t.light_map = Some(make_texture(&device, "blitz.lightmap", mw, mh, HDR_FORMAT, usage));
            }
            let need_rows = rows.max(1);
            if t.shadow.as_ref().is_none_or(|s| s.width != bins || s.height < need_rows) {
                let usage = wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::TEXTURE_BINDING;
                t.shadow = Some(make_texture(&device, "blitz.shadowmap", bins, need_rows.next_power_of_two(), SHADOW_FORMAT, usage));
            }
        }
        let (light_view, shadow_view, shadow_rows) = {
            let t = &self.targets[&id];
            let s = t.shadow.as_ref().unwrap();
            (t.light_map.as_ref().unwrap().view.clone(), s.view.clone(), s.height)
        };

        let globals = LightGlobals {
            map: [mw as f32, mh as f32, ds as f32, bins as f32],
            view: [params.camera_rotation, params.zoom, params.softness.max(0) as f32, shadow_rows as f32],
        };
        let mut enc = self.encoder("blitz.lighting");
        let goff = self.arena.push(&globals);

        if !shadows.is_empty() {
            let bytes: &[u8] = bytemuck::cast_slice(&shadows);
            grow_vertex_buffer(&self.device, &mut self.aux_buffers[0], bytes.len() as u64);
            self.queue.write_buffer(&self.aux_buffers[0], 0, bytes);
        }
        if !light_instances.is_empty() {
            let bytes: &[u8] = bytemuck::cast_slice(&light_instances);
            grow_vertex_buffer(&self.device, &mut self.aux_buffers[1], bytes.len() as u64);
            self.queue.write_buffer(&self.aux_buffers[1], 0, bytes);
        }

        // 1. Shadow map atlas (always cleared, so unused rows read "no occluder").
        {
            let pipeline = self.pipeline(PipeKind::Shadow, SHADOW_FORMAT, 0);
            let mut pass = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("blitz.shadow"),
                color_attachments: &[],
                depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                    view: &shadow_view,
                    depth_ops: Some(wgpu::Operations { load: wgpu::LoadOp::Clear(1.0), store: wgpu::StoreOp::Store }),
                    stencil_ops: None,
                }),
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            if !shadows.is_empty() {
                pass.set_pipeline(&pipeline);
                pass.set_bind_group(0, &self.arena.bind, &[goff]);
                pass.set_vertex_buffer(0, self.aux_buffers[0].slice(..));
                pass.draw(0..6, 0..shadows.len() as u32);
            }
        }

        // 2. Light map: ambient clear + additive lights.
        {
            let pipeline = self.pipeline(PipeKind::Light, HDR_FORMAT, 1);
            let shadow_bind = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("blitz.shadow"),
                layout: &self.layouts.shadow,
                entries: &[wgpu::BindGroupEntry { binding: 0, resource: wgpu::BindingResource::TextureView(&shadow_view) }],
            });
            let a = params.ambient;
            let mut pass = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("blitz.lightmap"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &light_view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color { r: a[0] as f64, g: a[1] as f64, b: a[2] as f64, a: 0.0 }),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            if !light_instances.is_empty() {
                pass.set_pipeline(&pipeline);
                pass.set_bind_group(0, &self.arena.bind, &[goff]);
                pass.set_bind_group(1, &shadow_bind, &[]);
                pass.set_vertex_buffer(0, self.aux_buffers[1].slice(..));
                pass.draw(0..6, 0..light_instances.len() as u32);
            }
        }

        // 3. Composite.
        let ldr = if self.hdr { 0.0 } else { 1.0 };
        let u = PostUniform {
            size: [w as f32, h as f32, w as f32, h as f32],
            p0: [ds as f32, mw as f32, mh as f32, ldr],
            ..Default::default()
        };
        self.swap_pass(&mut enc, id, "fs_light_composite", Some(&light_view), &u)?;
        self.submit(enc).map(|_| ())
    }
}
