//! blitz_gpu: the wgpu backend of Blitz.Net, exposed through a flat C ABI.
//!
//! Conventions:
//! * every function returning `i32` uses 0 = success, -1 = error (message from `bg_last_error`),
//!   -2 = Rust panic (also with a message). Panics never cross the FFI boundary.
//! * `*mut Gpu` is an opaque handle from `bg_create`; it is not thread-safe, use it from one thread.
//! * pixels are premultiplied RGBA packed as `R | G << 8 | B << 16 | A << 24` (Blitz.Net's layout).
//!
//! Made by Gravicode Studios, led by Kang Fadhil.

pub mod compressed;
pub mod gi;
pub mod gpu;
pub mod material;
pub mod post;
pub mod present;
pub mod window;

use std::cell::RefCell;
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};

use gpu::{Batch, Gpu, Instance, Options};
use post::{LightDesc, LightParams, PostEffect};

/// API version: major << 16 | minor. The managed bindings refuse another major.
pub const API_VERSION: u32 = 1 << 16;

thread_local! {
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
}

fn set_error(e: impl Into<String>) {
    LAST_ERROR.with(|l| *l.borrow_mut() = e.into());
}

fn guard<F: FnOnce() -> Result<i32, String>>(f: F) -> i32 {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(Ok(v)) => v,
        Ok(Err(e)) => {
            set_error(e);
            -1
        }
        Err(p) => {
            let msg = p
                .downcast_ref::<String>()
                .cloned()
                .or_else(|| p.downcast_ref::<&str>().map(|s| s.to_string()))
                .unwrap_or_else(|| "unknown panic".into());
            set_error(format!("panic in blitz_gpu: {msg}"));
            -2
        }
    }
}

unsafe fn gpu<'a>(p: *mut Gpu) -> Result<&'a mut Gpu, String> {
    unsafe { p.as_mut() }.ok_or_else(|| "null GPU handle".to_string())
}

unsafe fn slice<'a, T>(p: *const T, n: u32) -> &'a [T] {
    if p.is_null() || n == 0 { &[] } else { unsafe { std::slice::from_raw_parts(p, n as usize) } }
}

unsafe fn slice_mut<'a, T>(p: *mut T, n: u32) -> &'a mut [T] {
    if p.is_null() || n == 0 { &mut [] } else { unsafe { std::slice::from_raw_parts_mut(p, n as usize) } }
}

unsafe fn str_arg<'a>(p: *const u8, n: u32) -> Result<&'a str, String> {
    std::str::from_utf8(unsafe { slice(p, n) }).map_err(|_| "string argument is not UTF-8".to_string())
}

#[no_mangle]
pub extern "C" fn bg_version() -> u32 {
    API_VERSION
}

/// Copies the calling thread's last error (UTF-8) into `buf`; returns its full length in bytes.
#[no_mangle]
pub unsafe extern "C" fn bg_last_error(buf: *mut u8, cap: u32) -> u32 {
    LAST_ERROR.with(|l| {
        let s = l.borrow();
        let bytes = s.as_bytes();
        let n = bytes.len().min(cap as usize);
        if !buf.is_null() && n > 0 {
            unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), buf, n) };
        }
        bytes.len() as u32
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_create(options: *const Options, out: *mut *mut Gpu) -> i32 {
    guard(|| {
        let opts = unsafe { options.as_ref() }.copied().unwrap_or_default();
        if out.is_null() {
            return Err("null out pointer".into());
        }
        let g = Gpu::new(&opts, None, None)?;
        unsafe { *out = Box::into_raw(Box::new(g)) };
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_destroy(g: *mut Gpu) {
    if !g.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(g) })));
    }
}

/// Adapter description. backend: 0 noop, 1 Vulkan, 2 Metal, 3 DX12, 4 GL, 5 WebGPU.
/// device_type: 0 other, 1 integrated, 2 discrete, 3 virtual, 4 CPU (software).
#[repr(C)]
pub struct AdapterInfo {
    pub backend: u32,
    pub device_type: u32,
    pub vendor: u32,
    pub device: u32,
    pub hdr: u32,
}

#[no_mangle]
pub unsafe extern "C" fn bg_info(g: *mut Gpu, out: *mut AdapterInfo, name: *mut u8, cap: u32, name_len: *mut u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        let i = g.info();
        let backend = match i.backend {
            wgpu::Backend::Vulkan => 1,
            wgpu::Backend::Metal => 2,
            wgpu::Backend::Dx12 => 3,
            wgpu::Backend::Gl => 4,
            wgpu::Backend::BrowserWebGpu => 5,
            _ => 0,
        };
        let device_type = match i.device_type {
            wgpu::DeviceType::IntegratedGpu => 1,
            wgpu::DeviceType::DiscreteGpu => 2,
            wgpu::DeviceType::VirtualGpu => 3,
            wgpu::DeviceType::Cpu => 4,
            _ => 0,
        };
        if let Some(o) = unsafe { out.as_mut() } {
            *o = AdapterInfo { backend, device_type, vendor: i.vendor, device: i.device, hdr: g.hdr as u32 };
        }
        let bytes = i.name.as_bytes();
        let n = bytes.len().min(cap as usize);
        if !name.is_null() && n > 0 {
            unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), name, n) };
        }
        if let Some(l) = unsafe { name_len.as_mut() } {
            *l = bytes.len() as u32;
        }
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_set_time(g: *mut Gpu, seconds: f32) {
    if let Some(g) = unsafe { g.as_mut() } {
        g.time = seconds;
    }
}

#[no_mangle]
pub unsafe extern "C" fn bg_set_tonemap(g: *mut Gpu, mode: u32, exposure: f32) {
    if let Some(g) = unsafe { g.as_mut() } {
        g.tonemap = mode;
        g.exposure = if exposure > 0.0 { exposure } else { 1.0 };
    }
}

/// Uploads `region` (x, y, w, h) of a `width` x `height` texture. A new or resized texture is uploaded whole.
#[no_mangle]
pub unsafe extern "C" fn bg_texture_upload(g: *mut Gpu, id: u32, width: u32, height: u32, pixels: *const u32, x: u32, y: u32, w: u32, h: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.texture_upload(id, width, height, unsafe { slice(pixels, width * height) }, [x, y, w, h])?;
        Ok(0)
    })
}

/// Frees a texture and/or render target with this id.
#[no_mangle]
pub unsafe extern "C" fn bg_texture_release(g: *mut Gpu, id: u32) {
    if let Some(g) = unsafe { g.as_mut() } {
        let _ = catch_unwind(AssertUnwindSafe(|| g.texture_release(id)));
    }
}

/// Copies CPU pixels into the GPU copy of render target `id` (created or resized as needed).
#[no_mangle]
pub unsafe extern "C" fn bg_target_upload(g: *mut Gpu, id: u32, width: u32, height: u32, pixels: *const u32, x: u32, y: u32, w: u32, h: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.target_upload(id, width, height, unsafe { slice(pixels, width * height) }, [x, y, w, h])?;
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_render(
    g: *mut Gpu,
    target: u32,
    sx: i32,
    sy: i32,
    sw: i32,
    sh: i32,
    instances: *const Instance,
    instance_count: u32,
    batches: *const Batch,
    batch_count: u32,
) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.render(target, [sx, sy, sw, sh], unsafe { slice(instances, instance_count) }, unsafe { slice(batches, batch_count) })?;
        Ok(0)
    })
}

/// Synchronous readback of a render target into `out` (width * height pixels).
#[no_mangle]
pub unsafe extern "C" fn bg_target_read(g: *mut Gpu, id: u32, out: *mut u32, len: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.target_read(id, unsafe { slice_mut(out, len) })?;
        Ok(0)
    })
}

/// Double-buffered readback. Returns 1 when `out` received the previous frame, 0 when nothing was ready yet.
#[no_mangle]
pub unsafe extern "C" fn bg_target_read_async(g: *mut Gpu, id: u32, out: *mut u32, len: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        Ok(g.target_read_async(id, unsafe { slice_mut(out, len) })? as i32)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_post_apply(g: *mut Gpu, target: u32, effects: *const PostEffect, count: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.post_apply(target, unsafe { slice(effects, count) })?;
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_lighting_apply(
    g: *mut Gpu,
    target: u32,
    params: *const LightParams,
    lights: *const LightDesc,
    light_count: u32,
    occluders: *const [f32; 4],
    occluder_count: u32,
) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        let p = unsafe { params.as_ref() }.ok_or("null lighting params")?;
        g.lighting_apply(target, p, unsafe { slice(lights, light_count) }, unsafe { slice(occluders, occluder_count) })?;
        Ok(0)
    })
}

/// Validates WGSL without creating anything (used by tooling such as a shader graph editor).
#[no_mangle]
pub unsafe extern "C" fn bg_material_validate(name: *const u8, name_len: u32, params: *const u8, params_len: u32, source: *const u8, source_len: u32) -> i32 {
    guard(|| {
        let name = unsafe { str_arg(name, name_len) }?;
        let params = unsafe { str_arg(params, params_len) }?;
        let source = unsafe { str_arg(source, source_len) }?;
        material::validate(name, params, source)?;
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_material_create(
    g: *mut Gpu,
    name: *const u8,
    name_len: u32,
    params: *const u8,
    params_len: u32,
    source: *const u8,
    source_len: u32,
    param_slots: u32,
    out_id: *mut u32,
) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        let name = unsafe { str_arg(name, name_len) }?;
        let params = unsafe { str_arg(params, params_len) }?;
        let source = unsafe { str_arg(source, source_len) }?;
        let id = g.material_create(name, params, source, param_slots)?;
        if let Some(o) = unsafe { out_id.as_mut() } {
            *o = id;
        }
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_material_set_params(g: *mut Gpu, id: u32, values: *const f32, count: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.material_set_params(id, unsafe { slice(values, count) })?;
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_material_set_texture(g: *mut Gpu, id: u32, slot: u32, texture: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.material_set_texture(id, slot, texture)?;
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_material_release(g: *mut Gpu, id: u32) {
    if let Some(g) = unsafe { g.as_mut() } {
        g.material_release(id);
    }
}

/// Creates a presenter for a native window. kind: 1 Win32 (a = HWND, b = HINSTANCE), 2 Xlib (a = Window,
/// b = Display*), 3 Wayland (a = wl_surface*, b = wl_display*), 4 AppKit (a = NSView*).
#[no_mangle]
pub unsafe extern "C" fn bg_presenter_create(g: *mut Gpu, kind: u32, a: u64, b: u64, width: u32, height: u32, vsync: u32, out_id: *mut u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        let id = unsafe { g.presenter_create(kind, a, b, width, height, vsync != 0) }?;
        if let Some(o) = unsafe { out_id.as_mut() } {
            *o = id;
        }
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_presenter_resize(g: *mut Gpu, id: u32, width: u32, height: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        g.presenter_resize(id, width, height)?;
        Ok(0)
    })
}

#[no_mangle]
pub unsafe extern "C" fn bg_presenter_release(g: *mut Gpu, id: u32) {
    if let Some(g) = unsafe { g.as_mut() } {
        g.presenter_release(id);
    }
}

/// Presents render target `target`. Returns 1 when presented, 0 when the frame was skipped.
#[no_mangle]
pub unsafe extern "C" fn bg_present(g: *mut Gpu, presenter: u32, target: u32, integer_scale: u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        Ok(g.present(presenter, target, integer_scale != 0)? as i32)
    })
}

/// Opens a native window and runs its loop on the calling thread until the frame callback returns 0
/// or the window is closed.
#[no_mangle]
pub unsafe extern "C" fn bg_window_run(
    config: *const window::WindowConfig,
    title: *const u8,
    title_len: u32,
    frame: window::FrameCallback,
    event: window::EventCallback,
    user: *mut c_void,
) -> i32 {
    guard(|| {
        let cfg = *unsafe { config.as_ref() }.ok_or("null window config")?;
        let title = unsafe { str_arg(title, title_len) }?.to_string();
        window::run(cfg, title, frame, event, user)?;
        Ok(0)
    })
}

/// Lights render target `target` with 2D global illumination (radiance cascades). `lights` and `occluders` are
/// in target pixels. See gi.rs.
#[no_mangle]
pub unsafe extern "C" fn bg_gi_apply(
    g: *mut Gpu,
    target: u32,
    params: *const gi::GiParams,
    lights: *const gi::GiLight,
    light_count: u32,
    occluders: *const [f32; 4],
    occluder_count: u32,
) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        let p = unsafe { params.as_ref() }.ok_or("null GI params")?;
        g.gi_apply(target, p, unsafe { slice(lights, light_count) }, unsafe { slice(occluders, occluder_count) })?;
        Ok(0)
    })
}

/// Copies the last GI fluence map of `target` (RGBA f32, GI resolution) into `out` when it holds
/// width * height * 4 floats; always writes the size. Used by tests and tools.
#[no_mangle]
pub unsafe extern "C" fn bg_gi_read_fluence(g: *mut Gpu, target: u32, out: *mut f32, len: u32, width: *mut u32, height: *mut u32) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        let (w, h) = g.gi_read_fluence(target, unsafe { slice_mut(out, len) })?;
        unsafe {
            if let Some(o) = width.as_mut() {
                *o = w;
            }
            if let Some(o) = height.as_mut() {
                *o = h;
            }
        }
        Ok(0)
    })
}

/// 1 when the device can sample BC1/BC3/BC7 textures directly.
#[no_mangle]
pub unsafe extern "C" fn bg_bc_supported(g: *mut Gpu) -> i32 {
    guard(|| Ok(unsafe { gpu(g) }?.bc_supported() as i32))
}

/// Uploads a block-compressed texture (format 1 = BC1, 3 = BC3, 7 = BC7) under texture id `id`. Returns 1 when
/// it stays compressed on the GPU, 0 when it was decompressed to RGBA8 because the adapter lacks BC support.
#[no_mangle]
pub unsafe extern "C" fn bg_texture_upload_bc(g: *mut Gpu, id: u32, width: u32, height: u32, format: u32, data: *const u8, len: u64) -> i32 {
    guard(|| {
        let g = unsafe { gpu(g) }?;
        let bytes = if data.is_null() || len == 0 { &[][..] } else { unsafe { std::slice::from_raw_parts(data, len as usize) } };
        Ok(g.texture_upload_bc(id, width, height, format, bytes)? as i32)
    })
}
