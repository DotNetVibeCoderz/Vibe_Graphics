//! Presenting a render target straight into a window surface (no readback).

use crate::gpu::{Gpu, PostUniform, Result};

pub struct Presenter {
    pub surface: wgpu::Surface<'static>,
    pub config: wgpu::SurfaceConfiguration,
    pub srgb: bool,
}

/// Native handle kinds accepted by `bg_presenter_create`.
pub mod handle_kind {
    pub const WIN32: u32 = 1;
    pub const XLIB: u32 = 2;
    pub const WAYLAND: u32 = 3;
    pub const APPKIT: u32 = 4;
}

impl Gpu {
    pub fn presenter_from_surface(&mut self, surface: wgpu::Surface<'static>, width: u32, height: u32, vsync: bool) -> Result<u32> {
        if !self.adapter.is_surface_supported(&surface) {
            return Err("the GPU adapter cannot present to this window".into());
        }
        let caps = surface.get_capabilities(&self.adapter);
        if caps.formats.is_empty() {
            return Err("the surface reports no formats".into());
        }
        // Prefer a non-sRGB format: the engine's pixels are already display-encoded.
        let format = caps.formats.iter().copied().find(|f| !f.is_srgb()).unwrap_or(caps.formats[0]);
        let config = wgpu::SurfaceConfiguration {
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
            format,
            width: width.max(1),
            height: height.max(1),
            present_mode: if vsync { wgpu::PresentMode::AutoVsync } else { wgpu::PresentMode::AutoNoVsync },
            alpha_mode: caps.alpha_modes[0],
            view_formats: vec![],
            desired_maximum_frame_latency: 2,
            color_space: wgpu::SurfaceColorSpace::Auto,
        };
        surface.configure(&self.device, &config);
        self.check()?;
        let id = self.next_presenter;
        self.next_presenter += 1;
        self.presenters.insert(id, Presenter { surface, config, srgb: format.is_srgb() });
        Ok(id)
    }

    /// # Safety
    /// The handles must be valid and outlive the presenter.
    pub unsafe fn presenter_create(&mut self, kind: u32, a: u64, b: u64, width: u32, height: u32, vsync: bool) -> Result<u32> {
        use raw_window_handle as rwh;
        use std::num::NonZero;
        use std::ptr::NonNull;
        let (display, window): (Option<rwh::RawDisplayHandle>, rwh::RawWindowHandle) = match kind {
            handle_kind::WIN32 => {
                let hwnd = NonZero::new(a as isize).ok_or("null HWND")?;
                let mut h = rwh::Win32WindowHandle::new(hwnd);
                h.hinstance = NonZero::new(b as isize);
                (Some(rwh::RawDisplayHandle::Windows(rwh::WindowsDisplayHandle::new())), rwh::RawWindowHandle::Win32(h))
            }
            handle_kind::XLIB => {
                let w = rwh::XlibWindowHandle::new(a as std::ffi::c_ulong);
                let d = rwh::XlibDisplayHandle::new(NonNull::new(b as *mut std::ffi::c_void), 0);
                (Some(rwh::RawDisplayHandle::Xlib(d)), rwh::RawWindowHandle::Xlib(w))
            }
            handle_kind::WAYLAND => {
                let s = NonNull::new(a as *mut std::ffi::c_void).ok_or("null wl_surface")?;
                let d = NonNull::new(b as *mut std::ffi::c_void).ok_or("null wl_display")?;
                (Some(rwh::RawDisplayHandle::Wayland(rwh::WaylandDisplayHandle::new(d))), rwh::RawWindowHandle::Wayland(rwh::WaylandWindowHandle::new(s)))
            }
            handle_kind::APPKIT => {
                let v = NonNull::new(a as *mut std::ffi::c_void).ok_or("null NSView")?;
                (Some(rwh::RawDisplayHandle::AppKit(rwh::AppKitDisplayHandle::new())), rwh::RawWindowHandle::AppKit(rwh::AppKitWindowHandle::new(v)))
            }
            _ => return Err(format!("unknown window handle kind {kind}")),
        };
        let surface = unsafe {
            self.instance.create_surface_unsafe(wgpu::SurfaceTargetUnsafe::RawHandle { raw_display_handle: display, raw_window_handle: window })
        }
        .map_err(|e| format!("surface creation failed: {e}"))?;
        self.presenter_from_surface(surface, width, height, vsync)
    }

    pub fn presenter_resize(&mut self, id: u32, width: u32, height: u32) -> Result<()> {
        let p = self.presenters.get_mut(&id).ok_or("unknown presenter")?;
        if width == 0 || height == 0 {
            return Ok(());
        }
        p.config.width = width;
        p.config.height = height;
        p.surface.configure(&self.device, &p.config);
        self.check()
    }

    pub fn presenter_release(&mut self, id: u32) {
        self.presenters.remove(&id);
    }

    /// Draws target `target_id` letterboxed into the presenter's surface and presents it.
    /// Returns false when the frame was skipped (surface outdated or minimised).
    pub fn present(&mut self, presenter: u32, target_id: u32, integer_scale: bool) -> Result<bool> {
        let (tw, th, view) = {
            let t = self.targets.get(&target_id).ok_or("render target was not uploaded")?;
            (t.width, t.height, t.main.view.clone())
        };
        let (frame, format, sw, sh, srgb) = {
            let p = self.presenters.get(&presenter).ok_or("unknown presenter")?;
            let frame = match p.surface.get_current_texture() {
                wgpu::CurrentSurfaceTexture::Success(f) | wgpu::CurrentSurfaceTexture::Suboptimal(f) => f,
                wgpu::CurrentSurfaceTexture::Outdated | wgpu::CurrentSurfaceTexture::Lost => {
                    p.surface.configure(&self.device, &p.config);
                    return Ok(false);
                }
                _ => return Ok(false),
            };
            (frame, p.config.format, p.config.width, p.config.height, p.srgb)
        };
        let mut scale = (sw as f32 / tw as f32).min(sh as f32 / th as f32);
        if integer_scale && scale >= 1.0 {
            scale = scale.floor();
        }
        let dw = ((tw as f32 * scale).round() as u32).clamp(1, sw);
        let dh = ((th as f32 * scale).round() as u32).clamp(1, sh);
        let dx = (sw - dw) / 2;
        let dy = (sh - dh) / 2;
        let out = frame.texture.create_view(&Default::default());
        let u = PostUniform {
            size: [sw as f32, sh as f32, tw as f32, th as f32],
            p0: [dx as f32, dy as f32, dw as f32, dh as f32],
            p1: [if self.hdr { self.tonemap as f32 } else { 0.0 }, if self.hdr { self.exposure } else { 1.0 }, if srgb { 1.0 } else { 0.0 }, 0.0],
            ..Default::default()
        };
        let pipeline = self.pipeline(crate::gpu::PipeKind::Post("fs_present"), format, u32::MAX);
        let bind = self.post_bind(&view, None);
        let offset = self.arena.push(&u);
        let mut enc = self.encoder("blitz.present");
        {
            let mut pass = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("blitz.present"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &out,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations { load: wgpu::LoadOp::Clear(wgpu::Color::BLACK), store: wgpu::StoreOp::Store },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            pass.set_viewport(dx as f32, dy as f32, dw as f32, dh as f32, 0.0, 1.0);
            pass.set_pipeline(&pipeline);
            pass.set_bind_group(0, &self.arena.bind, &[offset]);
            pass.set_bind_group(1, &bind, &[]);
            pass.draw(0..3, 0..1);
        }
        self.submit(enc)?;
        self.queue.present(frame);
        Ok(true)
    }
}
