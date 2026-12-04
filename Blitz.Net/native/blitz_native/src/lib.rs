//! Blitz.Net native hot-path modules exposed through a C ABI.
//!
//! * `physics`     — a rapier2d world (bodies, colliders, joints, queries, contact events,
//!                   batch transform readback into a caller-owned buffer).
//! * `pathfinding` — grid A* over a caller-provided byte cost grid.
//! * `particles`   — an in-place particle integration kernel over pinned SoA arrays.
//!
//! FFI rules followed by every exported function:
//! * no panic ever crosses the boundary (`ffi_guard` wraps the body in `catch_unwind`);
//! * every pointer is null-checked and every length is validated;
//! * failures are reported through return values (negative codes, 0 handles, null pointers).
//!
//! Made by Gravicode Studios, led by Kang Fadhil.

use std::panic::{catch_unwind, AssertUnwindSafe};

pub mod particles;
pub mod pathfinding;
pub mod physics;

/// API version: `major << 16 | minor`. The major number changes on any breaking change to an
/// exported signature or `#[repr(C)]` struct; the managed side refuses to load a different major.
pub const API_VERSION_MAJOR: u32 = 1;
pub const API_VERSION_MINOR: u32 = 0;

/// Generic error codes shared by every module.
pub const ERR_NULL: i32 = -1;
pub const ERR_ARG: i32 = -2;
pub const ERR_HANDLE: i32 = -3;
pub const ERR_PANIC: i32 = -100;

/// Runs `f`, converting a panic into `on_panic`. Keeps unwinding from ever reaching the caller,
/// which would be undefined behaviour across an `extern "C"` boundary.
#[inline]
pub(crate) fn ffi_guard<T>(on_panic: T, f: impl FnOnce() -> T) -> T {
    catch_unwind(AssertUnwindSafe(f)).unwrap_or(on_panic)
}

/// Returns the packed API version (`major << 16 | minor`).
#[no_mangle]
pub extern "C" fn blitz_native_version() -> u32 {
    (API_VERSION_MAJOR << 16) | API_VERSION_MINOR
}

/// Returns a bit set of compiled-in features: 1 = physics, 2 = pathfinding, 4 = particles,
/// 8 = rayon multithreading available.
#[no_mangle]
pub extern "C" fn blitz_native_features() -> u32 {
    1 | 2 | 4 | 8
}
