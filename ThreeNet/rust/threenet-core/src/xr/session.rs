//! The OpenXR session proper: graphics binding through wgpu-hal interop,
//! swapchains wrapped as wgpu textures, lifecycle and the per-frame loop.
//!
//! Verified to build and to degrade cleanly without a runtime; the frame loop
//! itself needs a headset (or simulator) to exercise.

use openxr as xr;

use super::{
    GraphicsApi, LifecycleAction, ReferenceSpace, SessionState, XrError, XrSessionInfo, XrSessionOptions,
    choose_blend_mode, choose_color_format, choose_graphics_api, eye_camera, lifecycle_action, swapchain_size,
};
use crate::math::{Quat, Transform, Vec3};
use crate::renderer::{Renderer, desired_features};
use crate::scene::{NodeId, Scene};

const VIEW_TYPE: xr::ViewConfigurationType = xr::ViewConfigurationType::PRIMARY_STEREO;
const EYE_NAMES: [&str; 2] = ["xr left eye", "xr right eye"];

fn failed(context: &str) -> impl Fn(xr::sys::Result) -> XrError + '_ {
    move |error| XrError::Failed(format!("{context}: {error}"))
}

/// What a graphics binding adds on top of [`xr::Graphics`].
pub(super) trait Backend: xr::Graphics + 'static {
    const API: GraphicsApi;

    /// Wraps one swapchain image as a wgpu texture that renders into it.
    ///
    /// # Safety
    /// `image` must be a live image of a swapchain created with `format`, `width` and `height`.
    unsafe fn wrap_image(
        device: &wgpu::Device,
        image: &Self::SwapchainImage,
        format: wgpu::TextureFormat,
        width: u32,
        height: u32,
    ) -> Result<wgpu::Texture, XrError>;
}

fn swapchain_texture_descriptor(format: wgpu::TextureFormat, width: u32, height: u32) -> wgpu::TextureDescriptor<'static> {
    wgpu::TextureDescriptor {
        label: Some("threenet.xr.swapchain"),
        size: wgpu::Extent3d { width, height, depth_or_array_layers: 1 },
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format,
        usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
        view_formats: &[],
    }
}

/// The session as seen through [`super::XrSession`], whatever the binding.
pub(super) trait Driver {
    fn poll_events(&mut self) -> Result<SessionState, XrError>;
    fn render_frame(&mut self, scene: &mut Scene, rig: NodeId) -> Result<bool, XrError>;
    fn request_exit(&mut self) -> Result<(), XrError>;
    fn state(&self) -> SessionState;
    fn is_running(&self) -> bool;
    fn info(&self) -> &XrSessionInfo;
}

pub(super) fn create(options: &XrSessionOptions) -> Result<Box<dyn Driver>, XrError> {
    // SAFETY: loads the system OpenXR loader; a missing one is an error, not UB.
    let entry = unsafe { xr::Entry::load() }
        .map_err(|error| XrError::Unavailable(format!("OpenXR loader not found: {error}")))?;
    let available = entry
        .enumerate_extensions()
        .map_err(|error| XrError::Unavailable(format!("no OpenXR runtime: {error}")))?;
    #[cfg(windows)]
    let d3d12 = available.khr_d3d12_enable;
    #[cfg(not(windows))]
    let d3d12 = false;
    let api = choose_graphics_api(options.graphics, d3d12, available.khr_vulkan_enable2).ok_or_else(|| {
        XrError::Unavailable(format!(
            "the OpenXR runtime offers no usable graphics binding for {:?} (D3D12: {d3d12}, Vulkan 2: {})",
            options.graphics, available.khr_vulkan_enable2
        ))
    })?;

    let mut extensions = xr::ExtensionSet::default();
    match api {
        #[cfg(windows)]
        GraphicsApi::D3D12 => extensions.khr_d3d12_enable = true,
        _ => extensions.khr_vulkan_enable2 = true,
    }
    let app = xr::ApplicationInfo {
        application_name: "Three.Net",
        application_version: 1,
        engine_name: "Three.Net",
        engine_version: 1,
        api_version: xr::Version::new(1, 0, 0),
    };
    let instance = entry
        .create_instance(&app, &extensions, &[])
        .map_err(|error| XrError::Unavailable(format!("no OpenXR runtime: {error}")))?;
    let system = instance
        .system(xr::FormFactor::HEAD_MOUNTED_DISPLAY)
        .map_err(|error| XrError::Unavailable(format!("no headset: {error}")))?;

    match api {
        #[cfg(windows)]
        GraphicsApi::D3D12 => d3d12::create(instance, system, options),
        _ => vulkan::create(instance, system, options),
    }
}

/// The GPU objects a binding produced, ready to become a renderer.
struct Gpu {
    instance: wgpu::Instance,
    adapter: wgpu::Adapter,
    device: wgpu::Device,
    queue: wgpu::Queue,
}

/// Everything after the session exists: swapchains, space and the renderer.
fn finish<G: Backend>(
    instance: xr::Instance,
    system: xr::SystemId,
    parts: (xr::Session<G>, xr::FrameWaiter, xr::FrameStream<G>),
    gpu: Gpu,
    options: &XrSessionOptions,
) -> Result<Box<dyn Driver>, XrError> {
    let (session, waiter, stream) = parts;
    let views = instance
        .enumerate_view_configuration_views(system, VIEW_TYPE)
        .map_err(failed("enumerating the stereo views"))?;
    if views.len() < 2 {
        return Err(XrError::Unavailable(format!("the headset reports {} views, stereo needs 2", views.len())));
    }
    let (width, height) = swapchain_size(
        [
            (views[0].recommended_image_rect_width, views[0].recommended_image_rect_height),
            (views[1].recommended_image_rect_width, views[1].recommended_image_rect_height),
        ],
        [
            (views[0].max_image_rect_width, views[0].max_image_rect_height),
            (views[1].max_image_rect_width, views[1].max_image_rect_height),
        ],
        options.resolution_scale,
    );

    let formats: Vec<i64> = session
        .enumerate_swapchain_formats()
        .map_err(failed("enumerating swapchain formats"))?
        .into_iter()
        .map(G::lower_format)
        .collect();
    let (format_code, color_format) = choose_color_format(G::API, &formats).ok_or_else(|| {
        XrError::Failed(format!("the runtime offers no 8 bit sRGB swapchain format (offered: {formats:?})"))
    })?;

    let blend_modes: Vec<u32> = instance
        .enumerate_environment_blend_modes(system, VIEW_TYPE)
        .map_err(failed("enumerating blend modes"))?
        .into_iter()
        .map(|mode| mode.into_raw() as u32)
        .collect();
    let blend_mode = choose_blend_mode(&blend_modes).ok_or_else(|| XrError::Failed("the runtime lists no blend mode".into()))?;

    let spaces = session.enumerate_reference_spaces().map_err(failed("enumerating reference spaces"))?;
    let reference_space = if options.reference_space == ReferenceSpace::Stage && spaces.contains(&xr::ReferenceSpaceType::STAGE) {
        ReferenceSpace::Stage
    } else {
        ReferenceSpace::Local
    };
    let space_type = match reference_space {
        ReferenceSpace::Stage => xr::ReferenceSpaceType::STAGE,
        ReferenceSpace::Local => xr::ReferenceSpaceType::LOCAL,
    };
    let space = session
        .create_reference_space(space_type, xr::Posef::IDENTITY)
        .map_err(failed("creating the reference space"))?;

    let mut config = options.renderer;
    config.width = width;
    config.height = height;
    config.motion_blur = false;
    let renderer = Renderer::from_device(gpu.instance, gpu.adapter, gpu.device, gpu.queue, config, color_format)
        .map_err(|error| XrError::Failed(format!("creating the renderer: {error}")))?;

    let mut eyes = Vec::with_capacity(2);
    for _ in 0..2 {
        let swapchain = session
            .create_swapchain(&xr::SwapchainCreateInfo {
                create_flags: xr::SwapchainCreateFlags::EMPTY,
                usage_flags: xr::SwapchainUsageFlags::COLOR_ATTACHMENT | xr::SwapchainUsageFlags::SAMPLED,
                format: G::raise_format(format_code),
                sample_count: 1,
                width,
                height,
                face_count: 1,
                array_size: 1,
                mip_count: 1,
            })
            .map_err(failed("creating an eye swapchain"))?;
        let images = swapchain.enumerate_images().map_err(failed("enumerating swapchain images"))?;
        let mut textures = Vec::with_capacity(images.len());
        for image in &images {
            // SAFETY: the image belongs to the swapchain just created with this format and size.
            textures.push(unsafe { G::wrap_image(renderer.device(), image, color_format, width, height) }?);
        }
        let views = textures.iter().map(|t| t.create_view(&wgpu::TextureViewDescriptor::default())).collect();
        eyes.push(Eye { views, textures, swapchain });
    }

    let runtime_name = instance.properties().map(|p| p.runtime_name).unwrap_or_default();
    let system_name = instance.system_properties(system).map(|p| p.system_name).unwrap_or_default();
    let info = XrSessionInfo {
        graphics: G::API,
        width,
        height,
        view_count: 2,
        color_format,
        blend_mode,
        reference_space,
        runtime_name,
        system_name,
    };

    Ok(Box::new(Session {
        eyes,
        space,
        stream,
        waiter,
        session,
        renderer,
        instance,
        info,
        blend: xr::EnvironmentBlendMode::from_raw(blend_mode as i32),
        state: SessionState::Unknown,
        running: false,
        near: options.near.max(1e-4),
        far: options.far.max(options.near.max(1e-4) * 2.0),
        eye_nodes: None,
        events: xr::EventDataBuffer::new(),
    }))
}

struct Eye<G: xr::Graphics> {
    // Dropped in this order: the wgpu objects before the images they wrap.
    views: Vec<wgpu::TextureView>,
    textures: Vec<wgpu::Texture>,
    swapchain: xr::Swapchain<G>,
}

struct EyeNodes {
    scene: u64,
    rig: NodeId,
    nodes: [NodeId; 2],
}

/// Field order is drop order: swapchains, space and session go before the
/// renderer (which owns the device the runtime is using), the instance last.
struct Session<G: Backend> {
    eyes: Vec<Eye<G>>,
    space: xr::Space,
    stream: xr::FrameStream<G>,
    waiter: xr::FrameWaiter,
    session: xr::Session<G>,
    renderer: Renderer,
    #[allow(dead_code)]
    instance: xr::Instance,
    info: XrSessionInfo,
    blend: xr::EnvironmentBlendMode,
    state: SessionState,
    running: bool,
    near: f32,
    far: f32,
    eye_nodes: Option<EyeNodes>,
    events: xr::EventDataBuffer,
}

impl<G: Backend> Drop for Session<G> {
    fn drop(&mut self) {
        // Release the wgpu wrappers and let the GPU finish with them before
        // the runtime destroys the images underneath.
        for eye in &mut self.eyes {
            eye.views.clear();
            eye.textures.clear();
        }
        let _ = self.renderer.device().poll(wgpu::PollType::wait_indefinitely());
    }
}

impl<G: Backend> Session<G> {
    /// Eye nodes under the rig, created on first use and again when the scene
    /// or rig changes or somebody removed them.
    fn eye_nodes(&mut self, scene: &mut Scene, rig: NodeId) -> Result<[NodeId; 2], XrError> {
        if let Some(existing) = &self.eye_nodes {
            let alive = existing.nodes.iter().zip(EYE_NAMES).all(|(&id, name)| scene.node(id).is_some_and(|n| n.name == name));
            if existing.scene == scene.id() && existing.rig == rig && alive {
                return Ok(existing.nodes);
            }
        }
        if scene.node(rig).is_none() {
            return Err(XrError::Failed("the camera rig node does not exist".into()));
        }
        let mut nodes = [0; 2];
        for (slot, name) in nodes.iter_mut().zip(EYE_NAMES) {
            let id = scene
                .create_node(Some(rig))
                .map_err(|error| XrError::Failed(format!("creating an eye node: {error}")))?;
            if let Some(node) = scene.node_mut(id) {
                node.name = name.to_string();
            }
            *slot = id;
        }
        self.eye_nodes = Some(EyeNodes { scene: scene.id(), rig, nodes });
        Ok(nodes)
    }

    fn render_eyes(&mut self, scene: &mut Scene, rig: NodeId, views: &[xr::View]) -> Result<(), XrError> {
        let nodes = self.eye_nodes(scene, rig)?;
        for (index, view) in views.iter().take(2).enumerate() {
            if let Some(node) = scene.node_mut(nodes[index]) {
                let p = view.pose.position;
                let o = view.pose.orientation;
                let rotation = Quat::from_xyzw(o.x, o.y, o.z, o.w);
                node.transform = Transform {
                    translation: Vec3::new(p.x, p.y, p.z),
                    rotation: if rotation.length_squared() > 1e-8 { rotation.normalize() } else { Quat::IDENTITY },
                    scale: Vec3::ONE,
                };
                let f = view.fov;
                node.camera = Some(eye_camera(f.angle_left, f.angle_right, f.angle_up, f.angle_down, self.near, self.far));
            }

            let eye = &mut self.eyes[index];
            let image = eye.swapchain.acquire_image().map_err(failed("acquiring a swapchain image"))? as usize;
            if let Err(error) = eye.swapchain.wait_image(xr::Duration::INFINITE) {
                let _ = eye.swapchain.release_image();
                return Err(failed("waiting for a swapchain image")(error));
            }
            let result = match eye.views.get(image) {
                Some(target) => self
                    .renderer
                    .render_to_view(scene, Some(nodes[index]), target)
                    .map_err(|error| XrError::Failed(format!("rendering an eye: {error}"))),
                None => Err(XrError::Failed(format!("the runtime returned image {image} of {}", eye.views.len()))),
            };
            // Released whatever happened: an acquired image must go back.
            eye.swapchain.release_image().map_err(failed("releasing a swapchain image"))?;
            result?;
        }
        Ok(())
    }
}

impl<G: Backend> Driver for Session<G> {
    fn poll_events(&mut self) -> Result<SessionState, XrError> {
        loop {
            let event = self.instance.poll_event(&mut self.events).map_err(failed("polling events"))?;
            let Some(event) = event else { break };
            let state = match event {
                xr::Event::SessionStateChanged(change) => SessionState::from_raw(change.state().into_raw()),
                xr::Event::InstanceLossPending(_) => SessionState::LossPending,
                _ => continue,
            };
            self.state = state;
            match lifecycle_action(state) {
                LifecycleAction::Begin => {
                    self.session.begin(VIEW_TYPE).map_err(failed("beginning the session"))?;
                    self.running = true;
                }
                LifecycleAction::End => {
                    self.running = false;
                    self.session.end().map_err(failed("ending the session"))?;
                }
                LifecycleAction::Exit => self.running = false,
                LifecycleAction::None => {}
            }
        }
        Ok(self.state)
    }

    fn render_frame(&mut self, scene: &mut Scene, rig: NodeId) -> Result<bool, XrError> {
        if !self.running {
            return Ok(false);
        }
        let frame = self.waiter.wait().map_err(failed("waiting for a frame"))?;
        self.stream.begin().map_err(failed("beginning a frame"))?;
        let time = frame.predicted_display_time;

        let located = if frame.should_render {
            self.session.locate_views(VIEW_TYPE, time, &self.space).map_err(failed("locating the eyes"))
        } else {
            Ok((xr::ViewStateFlags::EMPTY, Vec::new()))
        };
        let views = match located {
            Ok((flags, views)) if views.len() >= 2 && flags.contains(xr::ViewStateFlags::ORIENTATION_VALID) => views,
            other => {
                // Nothing to show: still end the frame, or the runtime stalls.
                self.stream.end(time, self.blend, &[]).map_err(failed("ending an empty frame"))?;
                return other.map(|_| false);
            }
        };

        if let Err(error) = self.render_eyes(scene, rig, &views) {
            let _ = self.stream.end(time, self.blend, &[]);
            return Err(error);
        }

        let rect = xr::Rect2Di {
            offset: xr::Offset2Di { x: 0, y: 0 },
            extent: xr::Extent2Di { width: self.info.width as i32, height: self.info.height as i32 },
        };
        let projection_views = [
            xr::CompositionLayerProjectionView::new().pose(views[0].pose).fov(views[0].fov).sub_image(
                xr::SwapchainSubImage::new().swapchain(&self.eyes[0].swapchain).image_array_index(0).image_rect(rect),
            ),
            xr::CompositionLayerProjectionView::new().pose(views[1].pose).fov(views[1].fov).sub_image(
                xr::SwapchainSubImage::new().swapchain(&self.eyes[1].swapchain).image_array_index(0).image_rect(rect),
            ),
        ];
        let layer = xr::CompositionLayerProjection::new().space(&self.space).views(&projection_views);
        self.stream.end(time, self.blend, &[&layer]).map_err(failed("submitting the frame"))?;
        Ok(true)
    }

    fn request_exit(&mut self) -> Result<(), XrError> {
        match self.session.request_exit() {
            Ok(()) | Err(xr::sys::Result::ERROR_SESSION_NOT_RUNNING) => Ok(()),
            Err(error) => Err(failed("requesting exit")(error)),
        }
    }

    fn state(&self) -> SessionState {
        self.state
    }

    fn is_running(&self) -> bool {
        self.running
    }

    fn info(&self) -> &XrSessionInfo {
        &self.info
    }
}

// ------------------------------------------------------------------ D3D12

#[cfg(windows)]
mod d3d12 {
    use super::*;
    use windows::Win32::Graphics::Direct3D12::ID3D12Resource;
    use windows::core::Interface;

    type Dx12 = wgpu::hal::api::Dx12;

    impl Backend for xr::D3D12 {
        const API: GraphicsApi = GraphicsApi::D3D12;

        unsafe fn wrap_image(
            device: &wgpu::Device,
            image: &Self::SwapchainImage,
            format: wgpu::TextureFormat,
            width: u32,
            height: u32,
        ) -> Result<wgpu::Texture, XrError> {
            // Borrow, then clone: AddRef, since the runtime keeps its own reference.
            let resource = unsafe { ID3D12Resource::from_raw_borrowed(image) }
                .cloned()
                .ok_or_else(|| XrError::Failed("the runtime returned a null swapchain image".into()))?;
            let hal_texture = unsafe {
                wgpu::hal::dx12::Device::texture_from_raw(
                    resource,
                    format,
                    wgpu::TextureDimension::D2,
                    wgpu::Extent3d { width, height, depth_or_array_layers: 1 },
                    1,
                    1,
                )
            };
            // XR_KHR_D3D12_enable hands colour images over in RENDER_TARGET state.
            Ok(unsafe {
                device.create_texture_from_hal::<Dx12>(
                    hal_texture,
                    &swapchain_texture_descriptor(format, width, height),
                    wgpu::TextureUses::COLOR_TARGET,
                )
            })
        }
    }

    fn adapter_luid(adapter: &wgpu::Adapter) -> Option<(u32, i32)> {
        let hal = unsafe { adapter.as_hal::<Dx12>() }?;
        let desc = unsafe { hal.raw_adapter().GetDesc1() }.ok()?;
        Some((desc.AdapterLuid.LowPart, desc.AdapterLuid.HighPart))
    }

    pub(super) fn create(instance: xr::Instance, system: xr::SystemId, options: &XrSessionOptions) -> Result<Box<dyn Driver>, XrError> {
        let requirements = instance
            .graphics_requirements::<xr::D3D12>(system)
            .map_err(failed("reading the D3D12 requirements"))?;
        let wanted = (requirements.adapter_luid.LowPart, requirements.adapter_luid.HighPart);

        let mut descriptor = wgpu::InstanceDescriptor::new_without_display_handle();
        descriptor.backends = wgpu::Backends::DX12;
        let wgpu_instance = wgpu::Instance::new(descriptor);
        let adapter = pollster::block_on(wgpu_instance.enumerate_adapters(wgpu::Backends::DX12))
            .into_iter()
            .find(|adapter| adapter_luid(adapter) == Some(wanted))
            .ok_or_else(|| {
                XrError::Failed(format!("the GPU the OpenXR runtime requires (LUID {:08x}:{:08x}) is not a D3D12 adapter wgpu can use", wanted.1, wanted.0))
            })?;

        let features = desired_features(adapter.features());
        let (device, queue) = pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
            label: Some("threenet.xr.device"),
            required_features: features,
            required_limits: adapter.limits(),
            experimental_features: wgpu::ExperimentalFeatures::disabled(),
            memory_hints: wgpu::MemoryHints::Performance,
            trace: wgpu::Trace::Off,
        }))
        .map_err(|error| XrError::Failed(format!("creating the D3D12 device: {error}")))?;

        let (raw_device, raw_queue) = {
            let hal = unsafe { device.as_hal::<Dx12>() }
                .ok_or_else(|| XrError::Failed("the device is not a D3D12 device".into()))?;
            (hal.raw_device().as_raw(), hal.raw_queue().as_raw())
        };
        // SAFETY: device and queue are live and stay alive in the renderer,
        // which the session struct drops after the OpenXR session.
        let parts = unsafe {
            instance.create_session::<xr::D3D12>(system, &xr::d3d::SessionCreateInfoD3D12 { device: raw_device, queue: raw_queue })
        }
        .map_err(failed("creating the D3D12 session"))?;

        finish(instance, system, parts, Gpu { instance: wgpu_instance, adapter, device, queue }, options)
    }
}

// ------------------------------------------------------------------ Vulkan

mod vulkan {
    use super::*;
    use ash::vk::{self, Handle};

    type Vulkan = wgpu::hal::api::Vulkan;

    impl Backend for xr::Vulkan {
        const API: GraphicsApi = GraphicsApi::Vulkan;

        unsafe fn wrap_image(
            device: &wgpu::Device,
            image: &Self::SwapchainImage,
            format: wgpu::TextureFormat,
            width: u32,
            height: u32,
        ) -> Result<wgpu::Texture, XrError> {
            let hal_texture = {
                let hal_device = unsafe { device.as_hal::<Vulkan>() }
                    .ok_or_else(|| XrError::Failed("the device is not a Vulkan device".into()))?;
                let desc = wgpu::hal::TextureDescriptor {
                    label: Some("threenet.xr.swapchain"),
                    size: wgpu::Extent3d { width, height, depth_or_array_layers: 1 },
                    mip_level_count: 1,
                    sample_count: 1,
                    dimension: wgpu::TextureDimension::D2,
                    format,
                    usage: wgpu::TextureUses::COLOR_TARGET,
                    memory_flags: wgpu::hal::MemoryFlags::empty(),
                    view_formats: vec![],
                };
                // The runtime owns the image and its memory: a no-op drop callback
                // keeps wgpu from destroying either.
                unsafe {
                    hal_device.texture_from_raw(
                        vk::Image::from_raw(*image),
                        &desc,
                        Some(Box::new(|| {})),
                        wgpu::hal::vulkan::TextureMemory::External,
                    )
                }
            };
            // XR_KHR_vulkan_enable2 hands colour images over in COLOR_ATTACHMENT_OPTIMAL.
            Ok(unsafe {
                device.create_texture_from_hal::<Vulkan>(
                    hal_texture,
                    &swapchain_texture_descriptor(format, width, height),
                    wgpu::TextureUses::COLOR_TARGET,
                )
            })
        }
    }

    pub(super) fn create(instance: xr::Instance, system: xr::SystemId, options: &XrSessionOptions) -> Result<Box<dyn Driver>, XrError> {
        let requirements = instance
            .graphics_requirements::<xr::Vulkan>(system)
            .map_err(failed("reading the Vulkan requirements"))?;
        let min = requirements.min_api_version_supported;
        let max = requirements.max_api_version_supported;
        let (major, minor) = super::super::choose_vulkan_version((min.major(), min.minor()), (max.major(), max.minor()))
            .ok_or_else(|| XrError::Unavailable(format!("the runtime needs Vulkan {min}..{max}, which wgpu cannot provide")))?;
        let api_version = vk::make_api_version(0, major as u32, minor as u32, 0);

        // SAFETY: loads the system Vulkan loader; failure is an error.
        let entry = unsafe { ash::Entry::load() }
            .map_err(|error| XrError::Unavailable(format!("Vulkan loader not found: {error}")))?;
        let flags = wgpu::InstanceFlags::empty();
        let extensions = wgpu::hal::vulkan::Instance::desired_extensions(&entry, api_version, flags)
            .map_err(|error| XrError::Failed(format!("listing Vulkan instance extensions: {error}")))?;
        let extension_names: Vec<*const std::ffi::c_char> = extensions.iter().map(|e| e.as_ptr()).collect();
        let app = vk::ApplicationInfo::default()
            .application_name(c"Three.Net")
            .engine_name(c"Three.Net")
            .api_version(api_version);
        let instance_info = vk::InstanceCreateInfo::default()
            .application_info(&app)
            .enabled_extension_names(&extension_names);
        // SAFETY: same function signature; openxr declares it with its own types.
        #[allow(clippy::missing_transmute_annotations)]
        let get_instance_proc_addr = unsafe { std::mem::transmute(entry.static_fn().get_instance_proc_addr) };

        let raw_instance = unsafe {
            instance.create_vulkan_instance(system, get_instance_proc_addr, &instance_info as *const _ as *const _)
        }
        .map_err(failed("creating the Vulkan instance"))?
        .map_err(|code| XrError::Failed(format!("vkCreateInstance through OpenXR: {:?}", vk::Result::from_raw(code))))?;
        let ash_instance = unsafe { ash::Instance::load(entry.static_fn(), vk::Instance::from_raw(raw_instance as usize as u64)) };

        // From here on wgpu-hal owns the VkInstance.
        let hal_instance = match unsafe {
            wgpu::hal::vulkan::Instance::from_raw(
                entry.clone(),
                ash_instance.clone(),
                api_version,
                0,
                None,
                extensions,
                flags,
                wgpu::MemoryBudgetThresholds::default(),
                false,
                None,
            )
        } {
            Ok(hal_instance) => hal_instance,
            Err(error) => {
                unsafe { ash_instance.destroy_instance(None) };
                return Err(XrError::Failed(format!("wrapping the Vulkan instance: {error}")));
            }
        };

        let physical = unsafe { instance.vulkan_graphics_device(system, raw_instance) }
            .map_err(failed("asking for the runtime's Vulkan device"))?;
        let physical = vk::PhysicalDevice::from_raw(physical as usize as u64);
        let exposed = hal_instance
            .expose_adapter(physical)
            .ok_or_else(|| XrError::Failed("wgpu cannot use the Vulkan device the OpenXR runtime picked".into()))?;

        let features = desired_features(exposed.features);
        let device_extensions = exposed.adapter.required_device_extensions(features);
        let mut physical_features = exposed.adapter.physical_device_features(&device_extensions, features);
        let family = unsafe { ash_instance.get_physical_device_queue_family_properties(physical) }
            .iter()
            .position(|family| family.queue_flags.contains(vk::QueueFlags::GRAPHICS))
            .ok_or_else(|| XrError::Failed("the runtime's Vulkan device has no graphics queue".into()))? as u32;
        let priorities = [1.0f32];
        let queues = [vk::DeviceQueueCreateInfo::default().queue_family_index(family).queue_priorities(&priorities)];
        let device_extension_names: Vec<*const std::ffi::c_char> = device_extensions.iter().map(|e| e.as_ptr()).collect();
        let device_info = vk::DeviceCreateInfo::default()
            .queue_create_infos(&queues)
            .enabled_extension_names(&device_extension_names);
        let device_info = physical_features.add_to_device_create(device_info);

        let raw_device = unsafe {
            instance.create_vulkan_device(
                system,
                get_instance_proc_addr,
                physical.as_raw() as usize as *const std::ffi::c_void,
                &device_info as *const _ as *const _,
            )
        }
        .map_err(failed("creating the Vulkan device"))?
        .map_err(|code| XrError::Failed(format!("vkCreateDevice through OpenXR: {:?}", vk::Result::from_raw(code))))?;
        let ash_device = unsafe { ash::Device::load(ash_instance.fp_v1_0(), vk::Device::from_raw(raw_device as usize as u64)) };

        let limits = exposed.capabilities.limits.clone();
        // wgpu-hal owns the VkDevice from here on.
        let open = unsafe {
            exposed.adapter.device_from_raw(
                ash_device,
                None,
                &device_extensions,
                features,
                &limits,
                &wgpu::MemoryHints::Performance,
                family,
                0,
            )
        }
        .map_err(|error| XrError::Failed(format!("wrapping the Vulkan device: {error}")))?;

        let wgpu_instance = unsafe { wgpu::Instance::from_hal::<Vulkan>(hal_instance) };
        let adapter = unsafe { wgpu_instance.create_adapter_from_hal(exposed) };
        let (device, queue) = unsafe {
            adapter.create_device_from_hal(
                open,
                &wgpu::DeviceDescriptor {
                    label: Some("threenet.xr.device"),
                    required_features: features,
                    required_limits: limits,
                    experimental_features: wgpu::ExperimentalFeatures::disabled(),
                    memory_hints: wgpu::MemoryHints::Performance,
                    trace: wgpu::Trace::Off,
                },
            )
        }
        .map_err(|error| XrError::Failed(format!("creating the wgpu device: {error}")))?;

        let session_info = xr::vulkan::SessionCreateInfo {
            instance: raw_instance,
            physical_device: physical.as_raw() as usize as *const std::ffi::c_void,
            device: raw_device,
            queue_family_index: family,
            queue_index: 0,
        };
        // SAFETY: the Vulkan objects were created through this OpenXR instance
        // and live in the renderer, which outlives the session.
        let parts = unsafe { instance.create_session::<xr::Vulkan>(system, &session_info) }
            .map_err(failed("creating the Vulkan session"))?;

        finish(instance, system, parts, Gpu { instance: wgpu_instance, adapter, device, queue }, options)
    }
}
