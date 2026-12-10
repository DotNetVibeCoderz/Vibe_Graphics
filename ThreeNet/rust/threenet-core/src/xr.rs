//! OpenXR: runtime discovery and headset sessions.
//!
//! The loader is opened dynamically, so machines without an OpenXR runtime
//! simply report "not available". [`probe`] creates a headless instance and
//! queries the head mounted system: runtime, headset name and the recommended
//! per-eye resolution.
//!
//! [`XrSession`] drives a real headset: it binds the renderer's wgpu device to
//! the runtime (D3D12 through `XR_KHR_D3D12_enable` on Windows, Vulkan through
//! `XR_KHR_vulkan_enable2` on Windows and Linux), creates one colour swapchain
//! per eye, follows the session lifecycle and renders each eye with the pose
//! and asymmetric field of view the runtime predicts for the display time.
//! Swapchain images are wrapped as wgpu textures with
//! `create_texture_from_hal`, so the frame goes straight from the renderer's
//! post chain into the image the compositor reads.
//!
//! Everything that does not need a runtime - the projection and pose maths,
//! the format, blend mode, graphics API and Vulkan version choices, and the
//! lifecycle decisions - lives in plain functions with unit tests. The session
//! itself can only be exercised with a headset (or a simulator such as the
//! Meta XR Simulator / Monado); on a machine with neither,
//! [`XrSession::create`] returns [`XrError::Unavailable`].

use crate::camera::Camera;
use crate::math::{Mat4, Quat, Vec3};
use crate::renderer::RendererConfig;

#[derive(Debug, Clone, Default, PartialEq)]
pub struct XrProbe {
    /// The OpenXR loader library could be opened.
    pub loader_found: bool,
    /// A runtime is installed and an instance could be created.
    pub runtime_found: bool,
    /// A head mounted display is connected.
    pub headset_found: bool,
    pub runtime_name: String,
    pub runtime_version: String,
    pub system_name: String,
    pub vendor_id: u32,
    pub recommended_width: u32,
    pub recommended_height: u32,
    pub view_count: u32,
    pub orientation_tracking: bool,
    pub position_tracking: bool,
    /// Why probing stopped, if it did.
    pub message: String,
}

#[cfg(not(feature = "xr"))]
pub fn probe() -> XrProbe {
    XrProbe { message: "OpenXR support is not included in this build".into(), ..Default::default() }
}

#[cfg(feature = "xr")]
pub fn probe() -> XrProbe {
    let mut result = XrProbe::default();
    // SAFETY: loading the system OpenXR loader; failure is reported, not fatal.
    let entry = match unsafe { openxr::Entry::load() } {
        Ok(entry) => entry,
        Err(error) => {
            result.message = format!("OpenXR loader not found: {error}");
            return result;
        }
    };
    result.loader_found = true;

    let app = openxr::ApplicationInfo {
        application_name: "Three.Net probe",
        application_version: 1,
        engine_name: "Three.Net",
        engine_version: 1,
        api_version: openxr::Version::new(1, 0, 0),
    };
    let instance = match entry.create_instance(&app, &openxr::ExtensionSet::default(), &[]) {
        Ok(instance) => instance,
        Err(error) => {
            result.message = format!("no OpenXR runtime: {error}");
            return result;
        }
    };
    result.runtime_found = true;
    if let Ok(properties) = instance.properties() {
        result.runtime_name = properties.runtime_name;
        let v = properties.runtime_version;
        result.runtime_version = format!("{}.{}.{}", v.major(), v.minor(), v.patch());
    }

    let system = match instance.system(openxr::FormFactor::HEAD_MOUNTED_DISPLAY) {
        Ok(system) => system,
        Err(error) => {
            result.message = format!("no headset: {error}");
            return result;
        }
    };
    result.headset_found = true;
    if let Ok(properties) = instance.system_properties(system) {
        result.system_name = properties.system_name;
        result.vendor_id = properties.vendor_id;
        result.orientation_tracking = properties.tracking_properties.orientation_tracking;
        result.position_tracking = properties.tracking_properties.position_tracking;
    }
    if let Ok(views) = instance.enumerate_view_configuration_views(system, openxr::ViewConfigurationType::PRIMARY_STEREO) {
        result.view_count = views.len() as u32;
        if let Some(first) = views.first() {
            result.recommended_width = first.recommended_image_rect_width;
            result.recommended_height = first.recommended_image_rect_height;
        }
    }
    result
}

// ------------------------------------------------------------------ session types

/// Which graphics binding a session uses.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum GraphicsApi {
    /// D3D12 on Windows when the runtime offers it, Vulkan otherwise.
    #[default]
    Auto = 0,
    D3D12 = 1,
    Vulkan = 2,
}

impl GraphicsApi {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => Self::D3D12,
            2 => Self::Vulkan,
            _ => Self::Auto,
        }
    }
}

/// The space poses are reported in, and so what the camera rig node stands for.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum ReferenceSpace {
    /// Origin where the headset was when tracking started, seated scale.
    #[default]
    Local = 0,
    /// Origin on the floor at the centre of the play area. Falls back to
    /// `Local` when the runtime has no stage (HoloLens without a boundary).
    Stage = 1,
}

impl ReferenceSpace {
    pub fn from_u32(value: u32) -> Self {
        if value == 1 { Self::Stage } else { Self::Local }
    }
}

/// OpenXR session states, with the values of `XrSessionState`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(i32)]
pub enum SessionState {
    #[default]
    Unknown = 0,
    Idle = 1,
    Ready = 2,
    Synchronized = 3,
    Visible = 4,
    Focused = 5,
    Stopping = 6,
    LossPending = 7,
    Exiting = 8,
}

impl SessionState {
    pub fn from_raw(value: i32) -> Self {
        match value {
            1 => Self::Idle,
            2 => Self::Ready,
            3 => Self::Synchronized,
            4 => Self::Visible,
            5 => Self::Focused,
            6 => Self::Stopping,
            7 => Self::LossPending,
            8 => Self::Exiting,
            _ => Self::Unknown,
        }
    }
}

/// What the session does in response to entering a state.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LifecycleAction {
    None,
    /// `READY`: call `xrBeginSession`; frames may be submitted from now on.
    Begin,
    /// `STOPPING`: call `xrEndSession`; frames stop.
    End,
    /// `EXITING` / `LOSS_PENDING`: the session is over; dispose it.
    Exit,
}

/// The lifecycle rule the session follows, kept apart so it can be tested.
pub fn lifecycle_action(state: SessionState) -> LifecycleAction {
    match state {
        SessionState::Ready => LifecycleAction::Begin,
        SessionState::Stopping => LifecycleAction::End,
        SessionState::Exiting | SessionState::LossPending => LifecycleAction::Exit,
        _ => LifecycleAction::None,
    }
}

/// How a session is set up.
#[derive(Debug, Clone, Copy)]
pub struct XrSessionOptions {
    /// Renderer quality settings. The size is replaced by the swapchain size,
    /// and motion blur is forced off (two eyes a frame would blur into each other).
    pub renderer: RendererConfig,
    pub graphics: GraphicsApi,
    pub reference_space: ReferenceSpace,
    /// Multiplies the runtime's recommended eye resolution; `0` or `1` keeps it.
    pub resolution_scale: f32,
    pub near: f32,
    pub far: f32,
}

impl Default for XrSessionOptions {
    fn default() -> Self {
        Self {
            renderer: RendererConfig::default(),
            graphics: GraphicsApi::Auto,
            reference_space: ReferenceSpace::Local,
            resolution_scale: 1.0,
            near: 0.05,
            far: 1000.0,
        }
    }
}

/// What a session ended up with after negotiating with the runtime.
#[derive(Debug, Clone, PartialEq)]
pub struct XrSessionInfo {
    pub graphics: GraphicsApi,
    /// Size of each eye's swapchain image.
    pub width: u32,
    pub height: u32,
    pub view_count: u32,
    pub color_format: wgpu::TextureFormat,
    /// `XrEnvironmentBlendMode`: 1 opaque (VR), 2 additive (HoloLens), 3 alpha blend (passthrough).
    pub blend_mode: u32,
    pub reference_space: ReferenceSpace,
    pub runtime_name: String,
    pub system_name: String,
}

#[derive(Debug, Clone, PartialEq)]
pub enum XrError {
    /// No loader, no runtime, no headset, no usable graphics binding, or a
    /// build / platform without OpenXR sessions. Expected on most machines.
    Unavailable(String),
    /// Something failed that should have worked.
    Failed(String),
}

impl std::fmt::Display for XrError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            XrError::Unavailable(message) => write!(f, "OpenXR unavailable: {message}"),
            XrError::Failed(message) => write!(f, "OpenXR session failed: {message}"),
        }
    }
}

impl std::error::Error for XrError {}

// ------------------------------------------------------------------ pure parts

/// Projection matrix for an OpenXR field of view (`XrFovf`: four half angles in
/// radians, left and down negative). The same off-axis maths the stereo cameras
/// use, mapping to wgpu clip space (depth `0..1`).
pub fn fov_projection(angle_left: f32, angle_right: f32, angle_up: f32, angle_down: f32, near: f32, far: f32) -> Mat4 {
    eye_camera(angle_left, angle_right, angle_up, angle_down, near, far).projection_matrix(1.0)
}

/// The camera component an eye node gets for a field of view.
pub fn eye_camera(angle_left: f32, angle_right: f32, angle_up: f32, angle_down: f32, near: f32, far: f32) -> Camera {
    Camera::off_axis(angle_left, angle_right, angle_up, angle_down, near, far)
}

/// Pose (`XrPosef`, in the reference space) as a matrix. OpenXR and the scene
/// share conventions - right handed, +Y up, -Z forward, metres - so the pose is
/// used as is. A degenerate quaternion (all zero, as an invalid pose reports)
/// becomes the identity instead of NaNs.
pub fn pose_matrix(position: Vec3, orientation: Quat) -> Mat4 {
    Mat4::from_rotation_translation(sanitize_rotation(orientation), position)
}

fn sanitize_rotation(orientation: Quat) -> Quat {
    if orientation.length_squared() > 1e-8 && orientation.is_finite() {
        orientation.normalize()
    } else {
        Quat::IDENTITY
    }
}

/// View matrix of an eye: the inverse of the rig's world matrix times the eye pose.
pub fn eye_view_matrix(rig_world: Mat4, position: Vec3, orientation: Quat) -> Mat4 {
    (rig_world * pose_matrix(position, orientation)).inverse()
}

/// DXGI and Vulkan codes of the swapchain formats the renderer can draw into.
pub mod format_codes {
    pub const DXGI_R8G8B8A8_UNORM_SRGB: i64 = 29;
    pub const DXGI_B8G8R8A8_UNORM_SRGB: i64 = 91;
    pub const VK_R8G8B8A8_SRGB: i64 = 43;
    pub const VK_B8G8R8A8_SRGB: i64 = 50;
}

/// The wgpu format for a runtime swapchain format code, if the renderer can
/// output it. Only 8 bit sRGB: the post chain writes linear values and relies
/// on the sRGB view to encode them, so a UNORM image would come out too dark.
pub fn wgpu_format_for(api: GraphicsApi, code: i64) -> Option<wgpu::TextureFormat> {
    use format_codes::*;
    match (api, code) {
        (GraphicsApi::D3D12, DXGI_R8G8B8A8_UNORM_SRGB) | (GraphicsApi::Vulkan, VK_R8G8B8A8_SRGB) => Some(wgpu::TextureFormat::Rgba8UnormSrgb),
        (GraphicsApi::D3D12, DXGI_B8G8R8A8_UNORM_SRGB) | (GraphicsApi::Vulkan, VK_B8G8R8A8_SRGB) => Some(wgpu::TextureFormat::Bgra8UnormSrgb),
        _ => None,
    }
}

/// Picks the swapchain colour format: the runtime lists formats in its order of
/// preference, so the first one the renderer can output wins.
pub fn choose_color_format(api: GraphicsApi, available: &[i64]) -> Option<(i64, wgpu::TextureFormat)> {
    available.iter().find_map(|&code| wgpu_format_for(api, code).map(|format| (code, format)))
}

/// Picks the environment blend mode: opaque when the device has it (VR
/// headsets), otherwise what the runtime lists first (additive on HoloLens).
pub fn choose_blend_mode(available: &[u32]) -> Option<u32> {
    const OPAQUE: u32 = 1;
    if available.contains(&OPAQUE) { Some(OPAQUE) } else { available.first().copied() }
}

/// Picks the graphics binding from what the runtime offers.
pub fn choose_graphics_api(preference: GraphicsApi, d3d12: bool, vulkan: bool) -> Option<GraphicsApi> {
    match preference {
        GraphicsApi::Auto if d3d12 => Some(GraphicsApi::D3D12),
        GraphicsApi::Auto if vulkan => Some(GraphicsApi::Vulkan),
        GraphicsApi::D3D12 if d3d12 => Some(GraphicsApi::D3D12),
        GraphicsApi::Vulkan if vulkan => Some(GraphicsApi::Vulkan),
        _ => None,
    }
}

/// Picks the Vulkan API version (major, minor) within the runtime's range:
/// the newest of 1.3 / 1.2 / 1.1 the runtime has tested, or failing that one
/// it accepts (same major as its maximum).
pub fn choose_vulkan_version(min: (u16, u16), max: (u16, u16)) -> Option<(u16, u16)> {
    const CANDIDATES: [(u16, u16); 3] = [(1, 3), (1, 2), (1, 1)];
    CANDIDATES
        .iter()
        .copied()
        .find(|&v| v >= min && v <= max)
        .or_else(|| CANDIDATES.iter().rev().copied().find(|&v| v >= min && v.0 <= max.0))
}

/// Eye swapchain size: the runtime's recommendation scaled, within its maximum.
/// Both eyes share one renderer, so the larger of the two recommendations is used.
pub fn swapchain_size(recommended: [(u32, u32); 2], maximum: [(u32, u32); 2], scale: f32) -> (u32, u32) {
    let scale = if scale.is_finite() && scale > 0.0 { scale } else { 1.0 };
    let width = recommended[0].0.max(recommended[1].0);
    let height = recommended[0].1.max(recommended[1].1);
    let max_width = maximum[0].0.min(maximum[1].0).max(1);
    let max_height = maximum[0].1.min(maximum[1].1).max(1);
    let scaled = |value: u32, limit: u32| ((value as f32 * scale).round() as u32).clamp(1, limit);
    (scaled(width, max_width), scaled(height, max_height))
}

// ------------------------------------------------------------------ session

#[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
mod session;

/// A running OpenXR session that renders a scene to a headset.
///
/// Call [`XrSession::poll_events`] every frame (it begins and ends the session
/// as the runtime asks), then [`XrSession::render_frame`] while
/// [`XrSession::is_running`]. Both must be called from one thread.
/// `render_frame` blocks in `xrWaitFrame`, which is how the runtime paces the
/// application to the display.
pub struct XrSession {
    #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
    inner: Box<dyn session::Driver>,
    #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
    inner: std::convert::Infallible,
}

impl std::fmt::Debug for XrSession {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("XrSession").field("info", self.info()).finish()
    }
}

impl XrSession {
    /// Connects to the runtime, binds a GPU device it accepts, creates the eye
    /// swapchains and the renderer. Returns [`XrError::Unavailable`] when there
    /// is no loader, runtime, headset or usable graphics binding.
    pub fn create(options: &XrSessionOptions) -> Result<Self, XrError> {
        #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
        {
            session::create(options).map(|inner| Self { inner })
        }
        #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
        {
            let _ = options;
            Err(XrError::Unavailable(if cfg!(feature = "xr") {
                "OpenXR sessions are supported on Windows and Linux only".into()
            } else {
                "OpenXR support is not included in this build".into()
            }))
        }
    }

    /// Handles pending runtime events and returns the session state.
    pub fn poll_events(&mut self) -> Result<SessionState, XrError> {
        #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
        {
            self.inner.poll_events()
        }
        #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
        match self.inner {}
    }

    /// Waits for the next frame, renders both eyes of `scene` from the
    /// `camera_rig` node (the reference space origin in the world) and submits
    /// them. Returns `false` when nothing was shown: the session is not
    /// running, the runtime said not to render, or tracking is lost.
    pub fn render_frame(&mut self, scene: &mut crate::Scene, camera_rig: crate::NodeId) -> Result<bool, XrError> {
        #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
        {
            self.inner.render_frame(scene, camera_rig)
        }
        #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
        {
            let _ = (scene, camera_rig);
            match self.inner {}
        }
    }

    /// Asks the runtime to end the session; it goes through STOPPING and EXITING.
    pub fn request_exit(&mut self) -> Result<(), XrError> {
        #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
        {
            self.inner.request_exit()
        }
        #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
        match self.inner {}
    }

    pub fn state(&self) -> SessionState {
        #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
        {
            self.inner.state()
        }
        #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
        match self.inner {}
    }

    /// Between READY and STOPPING: frames are being submitted.
    pub fn is_running(&self) -> bool {
        #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
        {
            self.inner.is_running()
        }
        #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
        match self.inner {}
    }

    pub fn info(&self) -> &XrSessionInfo {
        #[cfg(all(feature = "xr", any(windows, target_os = "linux")))]
        {
            self.inner.info()
        }
        #[cfg(not(all(feature = "xr", any(windows, target_os = "linux"))))]
        match self.inner {}
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::Vec4;

    #[test]
    fn probing_never_panics() {
        let probe = super::probe();
        // Without a runtime the message explains why; with one, the name is set.
        assert!(probe.runtime_found || !probe.message.is_empty());
        if probe.headset_found {
            assert!(probe.view_count >= 1);
        }
    }

    #[test]
    fn creating_a_session_without_a_headset_reports_unavailable() {
        if super::probe().headset_found {
            return; // a real headset: the session test belongs on that machine
        }
        match XrSession::create(&XrSessionOptions::default()) {
            Err(XrError::Unavailable(message)) => assert!(!message.is_empty()),
            other => panic!("expected Unavailable, got {other:?}"),
        }
    }

    fn project(m: Mat4, p: Vec3) -> Vec3 {
        let clip = m * Vec4::new(p.x, p.y, p.z, 1.0);
        clip.truncate() / clip.w
    }

    #[test]
    fn fov_projection_puts_the_frustum_edges_on_the_clip_edges() {
        // A typical asymmetric eye: wider towards the temple.
        let (l, r, u, d) = (-0.9f32, 0.7f32, 0.8f32, -0.85f32);
        let m = fov_projection(l, r, u, d, 0.1, 100.0);
        let z: f32 = -2.0;
        let left = project(m, Vec3::new(z.abs() * l.tan(), 0.0, z));
        let right = project(m, Vec3::new(z.abs() * r.tan(), 0.0, z));
        let up = project(m, Vec3::new(0.0, z.abs() * u.tan(), z));
        let down = project(m, Vec3::new(0.0, z.abs() * d.tan(), z));
        assert!((left.x + 1.0).abs() < 1e-4, "{left:?}");
        assert!((right.x - 1.0).abs() < 1e-4, "{right:?}");
        assert!((up.y - 1.0).abs() < 1e-4, "{up:?}");
        assert!((down.y + 1.0).abs() < 1e-4, "{down:?}");
        // wgpu depth range: near maps to 0, far to 1.
        assert!(project(m, Vec3::new(0.0, 0.0, -0.1)).z.abs() < 1e-4);
        assert!((project(m, Vec3::new(0.0, 0.0, -100.0)).z - 1.0).abs() < 1e-3);
    }

    #[test]
    fn symmetric_fov_matches_the_perspective_camera() {
        let half = 0.6f32;
        let m = fov_projection(-half, half, half, -half, 0.1, 50.0);
        let p = Camera::perspective(2.0 * half, 0.1, 50.0).projection_matrix(1.0);
        assert!(m.abs_diff_eq(p, 1e-4), "{m:?} vs {p:?}");
    }

    #[test]
    fn pose_becomes_the_eye_world_and_view_matrices() {
        let rotation = Quat::from_rotation_y(std::f32::consts::FRAC_PI_2);
        let position = Vec3::new(0.03, 1.6, -0.2);
        let pose = pose_matrix(position, rotation);
        assert!(pose.transform_point3(Vec3::ZERO).abs_diff_eq(position, 1e-6));
        // Turned 90 degrees left: the eye looks down -X.
        assert!(pose.transform_vector3(Vec3::NEG_Z).abs_diff_eq(Vec3::NEG_X, 1e-5));

        // The rig moves the whole tracking space.
        let rig = Mat4::from_translation(Vec3::new(10.0, 0.0, 5.0));
        let view = eye_view_matrix(rig, position, rotation);
        let eye_world = Vec3::new(10.03, 1.6, 4.8);
        assert!(view.transform_point3(eye_world).abs_diff_eq(Vec3::ZERO, 1e-5));
        // A point in front of the eye lands on the view's -Z axis.
        let ahead = view.transform_point3(eye_world + Vec3::NEG_X);
        assert!(ahead.abs_diff_eq(Vec3::NEG_Z, 1e-5), "{ahead:?}");
    }

    #[test]
    fn a_degenerate_orientation_is_the_identity() {
        let m = pose_matrix(Vec3::ONE, Quat::from_xyzw(0.0, 0.0, 0.0, 0.0));
        assert!(m.is_finite());
        assert!(m.abs_diff_eq(Mat4::from_translation(Vec3::ONE), 1e-6));
        // Unnormalised quaternions are normalised.
        let m = pose_matrix(Vec3::ZERO, Quat::from_xyzw(0.0, 0.0, 0.0, 2.0));
        assert!(m.abs_diff_eq(Mat4::IDENTITY, 1e-6));
    }

    #[test]
    fn color_format_follows_the_runtime_order_and_wants_srgb() {
        use format_codes::*;
        // DXGI_FORMAT_R8G8B8A8_UNORM (28) and R16G16B16A16_FLOAT (10) are skipped.
        assert_eq!(
            choose_color_format(GraphicsApi::D3D12, &[10, 28, DXGI_B8G8R8A8_UNORM_SRGB, DXGI_R8G8B8A8_UNORM_SRGB]),
            Some((DXGI_B8G8R8A8_UNORM_SRGB, wgpu::TextureFormat::Bgra8UnormSrgb))
        );
        assert_eq!(
            choose_color_format(GraphicsApi::Vulkan, &[VK_R8G8B8A8_SRGB, VK_B8G8R8A8_SRGB]),
            Some((VK_R8G8B8A8_SRGB, wgpu::TextureFormat::Rgba8UnormSrgb))
        );
        // Codes mean different things per API: 43 is not a DXGI sRGB format.
        assert_eq!(choose_color_format(GraphicsApi::D3D12, &[VK_R8G8B8A8_SRGB]), None);
        assert_eq!(choose_color_format(GraphicsApi::Vulkan, &[37, 44]), None);
        assert_eq!(choose_color_format(GraphicsApi::Vulkan, &[]), None);
    }

    #[test]
    fn blend_mode_prefers_opaque() {
        assert_eq!(choose_blend_mode(&[2, 1]), Some(1));
        assert_eq!(choose_blend_mode(&[2]), Some(2)); // HoloLens
        assert_eq!(choose_blend_mode(&[3, 2]), Some(3));
        assert_eq!(choose_blend_mode(&[]), None);
    }

    #[test]
    fn graphics_api_choice() {
        assert_eq!(choose_graphics_api(GraphicsApi::Auto, true, true), Some(GraphicsApi::D3D12));
        assert_eq!(choose_graphics_api(GraphicsApi::Auto, false, true), Some(GraphicsApi::Vulkan));
        assert_eq!(choose_graphics_api(GraphicsApi::Vulkan, true, true), Some(GraphicsApi::Vulkan));
        assert_eq!(choose_graphics_api(GraphicsApi::D3D12, false, true), None);
        assert_eq!(choose_graphics_api(GraphicsApi::Auto, false, false), None);
    }

    #[test]
    fn vulkan_version_stays_in_the_runtime_range() {
        assert_eq!(choose_vulkan_version((1, 0), (1, 3)), Some((1, 3)));
        assert_eq!(choose_vulkan_version((1, 0), (1, 1)), Some((1, 1)));
        // The runtime tested up to 1.0 only but accepts any 1.x.
        assert_eq!(choose_vulkan_version((1, 0), (1, 0)), Some((1, 1)));
        assert_eq!(choose_vulkan_version((1, 2), (1, 4)), Some((1, 3)));
        assert_eq!(choose_vulkan_version((2, 0), (2, 0)), None);
    }

    #[test]
    fn swapchain_size_scales_and_clamps() {
        let rec = [(1440, 1584), (1440, 1584)];
        let max = [(4096, 4096), (4096, 4096)];
        assert_eq!(swapchain_size(rec, max, 1.0), (1440, 1584));
        assert_eq!(swapchain_size(rec, max, 0.0), (1440, 1584));
        assert_eq!(swapchain_size(rec, max, 0.5), (720, 792));
        assert_eq!(swapchain_size(rec, [(2000, 2000), (2000, 2000)], 2.0), (2000, 2000));
        // Eyes that differ share the larger size.
        assert_eq!(swapchain_size([(100, 80), (90, 100)], max, 1.0), (100, 100));
    }

    #[test]
    fn lifecycle_follows_the_spec() {
        assert_eq!(lifecycle_action(SessionState::Ready), LifecycleAction::Begin);
        assert_eq!(lifecycle_action(SessionState::Stopping), LifecycleAction::End);
        assert_eq!(lifecycle_action(SessionState::Exiting), LifecycleAction::Exit);
        assert_eq!(lifecycle_action(SessionState::LossPending), LifecycleAction::Exit);
        assert_eq!(lifecycle_action(SessionState::Focused), LifecycleAction::None);
        assert_eq!(SessionState::from_raw(5), SessionState::Focused);
        assert_eq!(SessionState::from_raw(42), SessionState::Unknown);
    }
}
