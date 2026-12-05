//! Optional native window host (winit), so a game can run on the GPU without Avalonia.
//!
//! The loop owns the thread it runs on. Each frame it calls back into the host with the device and the
//! presenter id; the host renders through the normal `bg_*` API and calls `bg_present`.

use std::ffi::c_void;

use crate::gpu::{Gpu, Options};

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct WindowConfig {
    pub width: u32,
    pub height: u32,
    pub fullscreen: u32,
    pub vsync: u32,
    pub resizable: u32,
    pub pad: u32,
    pub options: Options,
}

/// Event kinds: 1 key down, 2 key up, 3 mouse down, 4 mouse up, 5 mouse move, 6 wheel, 7 resized,
/// 8 close requested, 9 focus changed. Key codes are Blitz.Net `Keys` values; mouse buttons are
/// 0 left, 1 right, 2 middle. Positions are in window pixels.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct InputEvent {
    pub kind: u32,
    pub code: u32,
    pub x: f32,
    pub y: f32,
}

/// Returns 0 to close the window.
pub type FrameCallback = extern "C" fn(user: *mut c_void, gpu: *mut Gpu, presenter: u32, dt: f32, width: u32, height: u32) -> i32;
pub type EventCallback = extern "C" fn(user: *mut c_void, event: *const InputEvent);

#[cfg(not(any(target_os = "android", target_os = "ios", target_os = "emscripten")))]
mod imp {
    use super::*;
    use std::sync::Arc;
    use std::time::Instant;
    use winit::application::ApplicationHandler;
    use winit::event::{ElementState, MouseButton, MouseScrollDelta, WindowEvent};
    use winit::event_loop::{ActiveEventLoop, ControlFlow, EventLoop};
    use winit::keyboard::{KeyCode, PhysicalKey};
    use winit::window::{Fullscreen, Window, WindowId};

    /// Maps winit key codes to Blitz.Net `Keys` values (Blitz.Net/Input/Keys.cs; keep in sync).
    fn key(code: KeyCode) -> u32 {
        use KeyCode::*;
        match code {
            KeyA => 1, KeyB => 2, KeyC => 3, KeyD => 4, KeyE => 5, KeyF => 6, KeyG => 7, KeyH => 8, KeyI => 9,
            KeyJ => 10, KeyK => 11, KeyL => 12, KeyM => 13, KeyN => 14, KeyO => 15, KeyP => 16, KeyQ => 17,
            KeyR => 18, KeyS => 19, KeyT => 20, KeyU => 21, KeyV => 22, KeyW => 23, KeyX => 24, KeyY => 25, KeyZ => 26,
            Digit0 => 27, Digit1 => 28, Digit2 => 29, Digit3 => 30, Digit4 => 31,
            Digit5 => 32, Digit6 => 33, Digit7 => 34, Digit8 => 35, Digit9 => 36,
            F1 => 37, F2 => 38, F3 => 39, F4 => 40, F5 => 41, F6 => 42, F7 => 43, F8 => 44, F9 => 45, F10 => 46, F11 => 47, F12 => 48,
            Space => 49, Enter => 50, Escape => 51, Tab => 52, Backspace => 53, Delete => 54, Insert => 55,
            Home => 56, End => 57, PageUp => 58, PageDown => 59,
            ArrowLeft => 60, ArrowRight => 61, ArrowUp => 62, ArrowDown => 63,
            ShiftLeft => 64, ShiftRight => 65, ControlLeft => 66, ControlRight => 67, AltLeft => 68, AltRight => 69,
            Minus => 70, Equal => 71, Comma => 72, Period => 73, Slash => 74, Semicolon => 75, Quote => 76,
            BracketLeft => 77, BracketRight => 78, Backslash => 79, Backquote => 80,
            Numpad0 => 81, Numpad1 => 82, Numpad2 => 83, Numpad3 => 84, Numpad4 => 85,
            Numpad5 => 86, Numpad6 => 87, Numpad7 => 88, Numpad8 => 89, Numpad9 => 90,
            _ => 0,
        }
    }

    struct App {
        config: WindowConfig,
        title: String,
        frame: FrameCallback,
        event: EventCallback,
        user: *mut c_void,
        window: Option<Arc<Window>>,
        // Boxed: the host keeps the pointer it receives in the frame callback.
        gpu: Option<Box<Gpu>>,
        presenter: u32,
        last: Instant,
        error: Option<String>,
    }

    impl App {
        fn send(&self, kind: u32, code: u32, x: f32, y: f32) {
            let e = InputEvent { kind, code, x, y };
            (self.event)(self.user, &e);
        }
    }

    impl ApplicationHandler for App {
        fn resumed(&mut self, event_loop: &ActiveEventLoop) {
            if self.window.is_some() {
                return;
            }
            let mut attrs = Window::default_attributes()
                .with_title(self.title.clone())
                .with_resizable(self.config.resizable != 0)
                .with_inner_size(winit::dpi::PhysicalSize::new(self.config.width.max(1), self.config.height.max(1)));
            if self.config.fullscreen != 0 {
                attrs = attrs.with_fullscreen(Some(Fullscreen::Borderless(None)));
            }
            let window = match event_loop.create_window(attrs) {
                Ok(w) => Arc::new(w),
                Err(e) => {
                    self.error = Some(format!("window creation failed: {e}"));
                    event_loop.exit();
                    return;
                }
            };
            let instance = crate::gpu::create_instance(self.config.options.backends);
            let surface = match instance.create_surface(window.clone()) {
                Ok(s) => s,
                Err(e) => {
                    self.error = Some(format!("surface creation failed: {e}"));
                    event_loop.exit();
                    return;
                }
            };
            let size = window.inner_size();
            let result = Gpu::new(&self.config.options, Some(instance), Some(&surface)).and_then(|g| {
                let mut g = Box::new(g);
                let p = g.presenter_from_surface(surface, size.width, size.height, self.config.vsync != 0)?;
                Ok((g, p))
            });
            match result {
                Ok((g, p)) => {
                    self.gpu = Some(g);
                    self.presenter = p;
                    self.window = Some(window);
                    self.last = Instant::now();
                }
                Err(e) => {
                    self.error = Some(e);
                    event_loop.exit();
                }
            }
        }

        fn window_event(&mut self, event_loop: &ActiveEventLoop, _id: WindowId, event: WindowEvent) {
            match event {
                WindowEvent::CloseRequested => {
                    self.send(8, 0, 0.0, 0.0);
                    event_loop.exit();
                }
                WindowEvent::Resized(size) => {
                    if let Some(g) = self.gpu.as_mut() {
                        let _ = g.presenter_resize(self.presenter, size.width, size.height);
                    }
                    self.send(7, 0, size.width as f32, size.height as f32);
                }
                WindowEvent::Focused(f) => self.send(9, f as u32, 0.0, 0.0),
                WindowEvent::KeyboardInput { event, .. } => {
                    if let PhysicalKey::Code(code) = event.physical_key {
                        let k = key(code);
                        if k != 0 && !event.repeat {
                            self.send(if event.state == ElementState::Pressed { 1 } else { 2 }, k, 0.0, 0.0);
                        }
                    }
                }
                WindowEvent::MouseInput { state, button, .. } => {
                    let b = match button {
                        MouseButton::Left => 0,
                        MouseButton::Right => 1,
                        MouseButton::Middle => 2,
                        _ => return,
                    };
                    self.send(if state == ElementState::Pressed { 3 } else { 4 }, b, 0.0, 0.0);
                }
                WindowEvent::CursorMoved { position, .. } => self.send(5, 0, position.x as f32, position.y as f32),
                WindowEvent::MouseWheel { delta, .. } => {
                    let d = match delta {
                        MouseScrollDelta::LineDelta(_, y) => y,
                        MouseScrollDelta::PixelDelta(p) => p.y as f32 / 120.0,
                    };
                    self.send(6, 0, 0.0, d);
                }
                WindowEvent::RedrawRequested => {
                    let now = Instant::now();
                    let dt = (now - self.last).as_secs_f32();
                    self.last = now;
                    let (Some(window), Some(gpu)) = (self.window.as_ref(), self.gpu.as_mut()) else { return };
                    let size = window.inner_size();
                    let keep = (self.frame)(self.user, gpu.as_mut() as *mut Gpu, self.presenter, dt, size.width, size.height);
                    if keep == 0 {
                        event_loop.exit();
                    }
                }
                _ => {}
            }
        }

        fn about_to_wait(&mut self, _event_loop: &ActiveEventLoop) {
            if let Some(w) = &self.window {
                w.request_redraw();
            }
        }
    }

    pub fn run(config: WindowConfig, title: String, frame: FrameCallback, event: EventCallback, user: *mut c_void) -> Result<(), String> {
        let mut builder = EventLoop::builder();
        // .NET cannot make its main thread STA reliably; the managed side runs the loop on a dedicated thread.
        #[cfg(target_os = "windows")]
        {
            use winit::platform::windows::EventLoopBuilderExtWindows;
            builder.with_any_thread(true);
        }
        let event_loop = builder.build().map_err(|e| format!("event loop: {e}"))?;
        event_loop.set_control_flow(ControlFlow::Poll);
        let mut app = App { config, title, frame, event, user, window: None, gpu: None, presenter: 0, last: Instant::now(), error: None };
        event_loop.run_app(&mut app).map_err(|e| format!("event loop: {e}"))?;
        // Release GPU objects before the window goes away.
        app.gpu = None;
        app.window = None;
        match app.error {
            Some(e) => Err(e),
            None => Ok(()),
        }
    }
}

#[cfg(not(any(target_os = "android", target_os = "ios", target_os = "emscripten")))]
pub use imp::run;

#[cfg(any(target_os = "android", target_os = "ios", target_os = "emscripten"))]
pub fn run(_: WindowConfig, _: String, _: FrameCallback, _: EventCallback, _: *mut c_void) -> Result<(), String> {
    Err("native windows are not supported on this platform".into())
}
