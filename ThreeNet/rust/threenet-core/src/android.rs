//! What the core has to know about the Android application that hosts it.
//!
//! Audio output needs the Java VM and a `Context`. A native activity gets them from
//! its glue code; a .NET application has to hand them over. Asking for them before
//! that aborts the process, so [`has_context`] is checked first.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, Ordering};

static READY: AtomicBool = AtomicBool::new(false);

/// True once the host has handed over its context.
pub fn has_context() -> bool {
    READY.load(Ordering::Acquire)
}

/// Takes the Java VM and a global reference to the application context. Only the
/// first call counts; returns false when the pointers are null or this is not Android.
///
/// # Safety
///
/// `java_vm` must be the process' `JavaVM*` and `context` a global reference to an
/// `android.content.Context`. Both must stay valid as long as the process lives.
pub unsafe fn set_context(java_vm: *mut c_void, context: *mut c_void) -> bool {
    if java_vm.is_null() || context.is_null() {
        return false;
    }
    #[cfg(target_os = "android")]
    {
        static ONCE: std::sync::Once = std::sync::Once::new();
        ONCE.call_once(|| {
            unsafe { ndk_context::initialize_android_context(java_vm, context) };
            READY.store(true, Ordering::Release);
        });
        true
    }
    #[cfg(not(target_os = "android"))]
    false
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn null_pointers_are_refused() {
        assert!(!unsafe { set_context(std::ptr::null_mut(), std::ptr::null_mut()) });
        assert!(!has_context());
    }
}
