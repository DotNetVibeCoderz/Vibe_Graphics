//! Particle integration kernel. Operates in place on the structure-of-arrays buffers of the
//! managed `ParticleBuffers` (pinned by the caller), so there is no copy in either direction.
//!
//! The math mirrors `ManagedParticleKernel` operation by operation (same order, no fused
//! multiply-add) so the two kernels produce identical results up to float rounding.

use crate::{ffi_guard, ERR_ARG, ERR_NULL, ERR_PANIC};
use rayon::prelude::*;

/// Mirrors `Blitz.Net.Particles.ParticleForces` (six floats, sequential layout).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct ParticleForces {
    pub gravity_x: f32,
    pub gravity_y: f32,
    pub drag: f32,
    pub attractor_x: f32,
    pub attractor_y: f32,
    pub attractor_strength: f32,
}

/// Raw SoA pointers. Each worker only touches its own disjoint index range.
#[derive(Clone, Copy)]
struct Soa {
    px: *mut f32,
    py: *mut f32,
    vx: *mut f32,
    vy: *mut f32,
    life: *mut f32,
    rot: *mut f32,
    av: *mut f32,
}
unsafe impl Send for Soa {}
unsafe impl Sync for Soa {}

/// Below this many particles the work is done on the calling thread: spinning up rayon tasks
/// costs more than it saves for small emitters.
const PARALLEL_THRESHOLD: usize = 32 * 1024;
const CHUNK: usize = 8 * 1024;

#[inline(always)]
unsafe fn update_range(s: Soa, start: usize, end: usize, f: &ParticleForces, dt: f32) {
    let len = end - start;
    let px = std::slice::from_raw_parts_mut(s.px.add(start), len);
    let py = std::slice::from_raw_parts_mut(s.py.add(start), len);
    let vx = std::slice::from_raw_parts_mut(s.vx.add(start), len);
    let vy = std::slice::from_raw_parts_mut(s.vy.add(start), len);
    let life = std::slice::from_raw_parts_mut(s.life.add(start), len);
    let rot = std::slice::from_raw_parts_mut(s.rot.add(start), len);
    let av = std::slice::from_raw_parts_mut(s.av.add(start), len);

    let damp = (1.0f32 - f.drag * dt).max(0.0);
    let gx = f.gravity_x * dt;
    let gy = f.gravity_y * dt;

    if f.attractor_strength != 0.0 {
        let k = f.attractor_strength * dt;
        for i in 0..len {
            let dx = f.attractor_x - px[i];
            let dy = f.attractor_y - py[i];
            let inv = k / (dx * dx + dy * dy).sqrt().max(16.0);
            vx[i] += dx * inv;
            vy[i] += dy * inv;
        }
    }

    // Straight-line loop over equal-length slices: LLVM vectorises this.
    for i in 0..len {
        let nvx = (vx[i] + gx) * damp;
        let nvy = (vy[i] + gy) * damp;
        vx[i] = nvx;
        vy[i] = nvy;
        px[i] += nvx * dt;
        py[i] += nvy * dt;
        rot[i] += av[i] * dt;
        life[i] -= dt;
    }
}

/// Integrates `count` particles in place. Pointers must each reference at least `count` floats.
/// `parallel`: 0 = never, 1 = automatic (rayon above a size threshold), 2 = always.
/// Returns 0 on success or a negative error code.
///
/// # Safety
/// All pointers must be valid, non-overlapping, writable arrays of at least `count` floats for
/// the duration of the call.
#[no_mangle]
pub unsafe extern "C" fn blitz_particles_update(
    px: *mut f32,
    py: *mut f32,
    vx: *mut f32,
    vy: *mut f32,
    life: *mut f32,
    rotation: *mut f32,
    angular_velocity: *mut f32,
    count: i32,
    forces: *const ParticleForces,
    dt: f32,
    parallel: i32,
) -> i32 {
    ffi_guard(ERR_PANIC, || {
        if count < 0 || !dt.is_finite() {
            return ERR_ARG;
        }
        if count == 0 {
            return 0;
        }
        if px.is_null() || py.is_null() || vx.is_null() || vy.is_null() || life.is_null()
            || rotation.is_null() || angular_velocity.is_null() || forces.is_null()
        {
            return ERR_NULL;
        }
        let f = *forces;
        let n = count as usize;
        let s = Soa { px, py, vx, vy, life, rot: rotation, av: angular_velocity };
        let go_parallel = match parallel {
            0 => false,
            2 => true,
            _ => n >= PARALLEL_THRESHOLD,
        };
        if go_parallel {
            let chunks = n.div_ceil(CHUNK);
            (0..chunks).into_par_iter().for_each(|c| {
                let start = c * CHUNK;
                let end = (start + CHUNK).min(n);
                update_range(s, start, end, &f, dt);
            });
        } else {
            update_range(s, 0, n, &f, dt);
        }
        0
    })
}
