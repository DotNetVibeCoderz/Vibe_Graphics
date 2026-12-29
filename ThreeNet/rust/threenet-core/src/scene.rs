//! Scene graph: a flat arena of nodes with parent / child links, plus the
//! resource arenas (geometry, material, texture) shared by the renderer.

use crate::camera::Camera;
use crate::decal::Decal;
use crate::error::{Error, Result};
use crate::geometry::Geometry;
use crate::light::Light;
use crate::material::Material;
use crate::math::{Aabb, Mat4, Transform, Vec3};
use crate::planar_reflection::PlanarReflection;
use crate::reflection_probe::ReflectionProbe;
use crate::shader::CustomShader;
use crate::texture::Texture;

/// Generic slot arena. Identifiers are 1-based so that `0` is a null handle on
/// the C ABI, and they carry a generation counter to catch stale handles.
#[derive(Debug)]
pub struct Arena<T> {
    slots: Vec<Option<T>>,
    generations: Vec<u32>,
    free: Vec<u32>,
}

impl<T> Default for Arena<T> {
    fn default() -> Self {
        Self {
            slots: Vec::new(),
            generations: Vec::new(),
            free: Vec::new(),
        }
    }
}

impl<T> Arena<T> {
    pub fn insert(&mut self, value: T) -> u32 {
        if let Some(index) = self.free.pop() {
            self.slots[index as usize] = Some(value);
            index + 1
        } else {
            self.slots.push(Some(value));
            self.generations.push(0);
            self.slots.len() as u32
        }
    }

    pub fn remove(&mut self, id: u32) -> Option<T> {
        let index = id.checked_sub(1)? as usize;
        let value = self.slots.get_mut(index)?.take();
        if value.is_some() {
            self.generations[index] = self.generations[index].wrapping_add(1);
            self.free.push(index as u32);
        }
        value
    }

    #[inline]
    pub fn get(&self, id: u32) -> Option<&T> {
        self.slots.get(id.checked_sub(1)? as usize)?.as_ref()
    }

    #[inline]
    pub fn get_mut(&mut self, id: u32) -> Option<&mut T> {
        self.slots.get_mut(id.checked_sub(1)? as usize)?.as_mut()
    }

    #[inline]
    pub fn contains(&self, id: u32) -> bool {
        self.get(id).is_some()
    }

    #[inline]
    pub fn len(&self) -> usize {
        self.slots.iter().filter(|s| s.is_some()).count()
    }

    #[inline]
    pub fn is_empty(&self) -> bool {
        self.len() == 0
    }

    #[inline]
    pub fn capacity(&self) -> usize {
        self.slots.len()
    }

    pub fn iter(&self) -> impl Iterator<Item = (u32, &T)> {
        self.slots
            .iter()
            .enumerate()
            .filter_map(|(i, slot)| slot.as_ref().map(|v| (i as u32 + 1, v)))
    }

    pub fn iter_mut(&mut self) -> impl Iterator<Item = (u32, &mut T)> {
        self.slots
            .iter_mut()
            .enumerate()
            .filter_map(|(i, slot)| slot.as_mut().map(|v| (i as u32 + 1, v)))
    }
}

pub type NodeId = u32;
pub type GeometryId = u32;
pub type MaterialId = u32;
pub type TextureId = u32;
pub type ShaderId = u32;
pub type ComputeKernelId = u32;
pub type StorageBufferId = u32;

/// Geometry + material pair rendered at a node.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct MeshBinding {
    pub geometry: GeometryId,
    pub material: MaterialId,
    pub cast_shadow: bool,
    pub receive_shadow: bool,
    /// Skeleton deforming the geometry, if the mesh is skinned.
    pub skin: Option<crate::animation::SkinId>,
    /// Deform on the GPU instead of the CPU. Only the joint matrices travel
    /// each frame rather than a whole vertex buffer, at the cost of the CPU no
    /// longer knowing the pose: a raycast hits the bind pose, and bounds are
    /// the bind pose box grown by how far the joints moved.
    pub gpu_skin: bool,
}

#[derive(Debug, Clone)]
pub struct Node {
    pub name: String,
    pub transform: Transform,
    pub visible: bool,
    /// Layer bitmask; a camera only renders nodes whose mask overlaps its own.
    pub layers: u32,
    /// Opaque payload owned by the managed layer (usually a GCHandle).
    pub user_data: u64,
    pub mesh: Option<MeshBinding>,
    pub light: Option<Light>,
    pub camera: Option<Camera>,
    /// Optional projected decal attached to this node.
    pub decal: Option<Decal>,
    /// Optional local reflection probe attached to this node.
    pub reflection_probe: Option<ReflectionProbe>,
    /// Optional planar reflection surface (mirror / calm water) attached to this node.
    pub planar_reflection: Option<PlanarReflection>,
    /// Blend shape weights for the mesh on this node, one per morph target.
    ///
    /// Deformation happens on the CPU and writes into the geometry, so two nodes
    /// sharing one morphed geometry cannot hold different expressions - the same
    /// limitation skinning has.
    pub morph_weights: Vec<f32>,
    /// Levels of detail: the geometry to draw, and the distance it is used out
    /// to. Sorted near to far; an id of 0 draws nothing, which is how a level
    /// becomes a disappearance. Empty means the mesh binding is used as it is.
    pub lod: Vec<(GeometryId, f32)>,
    /// One transform per copy of the mesh, applied inside the node transform -
    /// so moving the node still moves every instance with it. Empty draws the
    /// mesh once, as an ordinary node.
    pub instances: Vec<Mat4>,
    /// Bumped whenever [Node::instances] changes, so the renderer knows to
    /// re-upload rather than comparing a thousand matrices.
    pub(crate) instance_version: u32,
    pub(crate) parent: Option<NodeId>,
    pub(crate) children: Vec<NodeId>,
    pub(crate) world: Mat4,
    pub(crate) world_dirty: bool,
}

impl Node {
    /// Replaces the instance transforms and marks them for re-upload.
    pub fn set_instances(&mut self, instances: Vec<Mat4>) {
        self.instances = instances;
        self.instance_version = self.instance_version.wrapping_add(1).max(1);
    }

    #[inline]
    pub fn instance_version(&self) -> u32 {
        self.instance_version
    }

    /// The geometry for a camera this far away, or None past the last level -
    /// which is how a node is allowed to disappear entirely in the distance.
    pub fn lod_geometry(&self, distance: f32) -> Option<GeometryId> {
        for (geometry, until) in &self.lod {
            if distance <= *until {
                return (*geometry != 0).then_some(*geometry);
            }
        }
        None
    }
}

impl Default for Node {
    fn default() -> Self {
        Self {
            name: String::new(),
            transform: Transform::IDENTITY,
            visible: true,
            layers: 1,
            user_data: 0,
            lod: Vec::new(),
            instances: Vec::new(),
            instance_version: 0,
            mesh: None,
            light: None,
            camera: None,
            decal: None,
            reflection_probe: None,
            planar_reflection: None,
            morph_weights: Vec::new(),
            parent: None,
            children: Vec::new(),
            world: Mat4::IDENTITY,
            world_dirty: true,
        }
    }
}

impl Node {
    #[inline]
    pub fn parent(&self) -> Option<NodeId> {
        self.parent
    }

    #[inline]
    pub fn children(&self) -> &[NodeId] {
        &self.children
    }

    /// Cached world matrix. Valid after [`Scene::update_world_transforms`].
    #[inline]
    pub fn world_matrix(&self) -> Mat4 {
        self.world
    }
}

/// What fills the pixels no geometry covers.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum SkyMode {
    /// The background colour, and nothing else.
    #[default]
    Color = 0,
    /// The equirectangular environment map, which also lights the scene.
    Texture = 1,
    /// A sky built from the sun direction: gradient, horizon haze, sun disc and
    /// a drifting cloud sheet. It costs no texture and lights nothing by itself.
    Procedural = 2,
}

impl SkyMode {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => SkyMode::Texture,
            2 => SkyMode::Procedural,
            _ => SkyMode::Color,
        }
    }
}

/// Environment settings applied to the whole scene.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Environment {
    /// Clear colour in linear RGB, `w` is the clear alpha.
    pub background: [f32; 4],
    /// Constant ambient term multiplied by its intensity.
    pub ambient_color: Vec3,
    pub ambient_intensity: f32,
    /// Exponential squared fog; disabled when `fog_density <= 0`.
    pub fog_color: Vec3,
    pub fog_density: f32,
    pub fog_start: f32,
    pub fog_end: f32,
    /// Equirectangular HDR environment map used for image based lighting.
    pub environment_map: Option<TextureId>,
    pub environment_intensity: f32,
    /// What the sky pass draws behind the scene.
    pub sky: SkyMode,
    /// Direction towards the sun, for the procedural sky.
    pub sun_direction: Vec3,
    /// Multiplies whatever the sky produces.
    pub sky_intensity: f32,
    /// 0 is a clear deep sky, 1 a thick hazy one.
    pub sky_haze: f32,
    /// Cloud sheet coverage, 0 to 1.
    pub sky_clouds: f32,
    /// Spins an equirectangular sky around the vertical axis, in radians.
    pub sky_rotation: f32,
    /// Directional ambient light, as spherical harmonics. Bake one with
    /// [`crate::renderer::Renderer::bake_light_probe`]. It adds to the constant
    /// ambient rather than replacing it, so a scene can have both.
    pub light_probe: crate::light_probe::LightProbe,
    /// Scales the probe; 0 turns it off without discarding it.
    pub light_probe_intensity: f32,
}

impl Default for Environment {
    fn default() -> Self {
        Self {
            background: [0.02, 0.02, 0.03, 1.0],
            ambient_color: Vec3::ONE,
            ambient_intensity: 0.03,
            fog_color: Vec3::new(0.5, 0.55, 0.6),
            fog_density: 0.0,
            fog_start: 10.0,
            fog_end: 100.0,
            environment_map: None,
            environment_intensity: 1.0,
            sky: SkyMode::Color,
            sun_direction: Vec3::new(0.3, 0.7, 0.55),
            sky_intensity: 1.0,
            sky_haze: 0.25,
            sky_clouds: 0.0,
            sky_rotation: 0.0,
            light_probe: crate::light_probe::LightProbe::DARK,
            light_probe_intensity: 1.0,
        }
    }
}

/// The scene graph plus every resource it references.
#[derive(Debug)]
pub struct Scene {
    pub environment: Environment,
    /// Screen space HUD drawn on top of the frame.
    pub overlay: crate::overlay::Overlay,
    /// Rigid body simulation attached to nodes.
    pub physics: crate::physics::PhysicsState,
    pub(crate) nodes: Arena<Node>,
    pub(crate) geometries: Arena<Geometry>,
    materials: Arena<Material>,
    textures: Arena<Texture>,
    shaders: Arena<CustomShader>,
    pub(crate) kernels: Arena<crate::compute::ComputeKernel>,
    pub(crate) buffers: Arena<crate::compute::StorageBuffer>,
    pub(crate) animations: Arena<crate::animation::AnimationClip>,
    pub(crate) skins: Arena<crate::animation::Skin>,
    pub(crate) players: Arena<crate::animation::AnimationPlayer>,
    pub(crate) assets: crate::assets::AssetManager,
    root: NodeId,
    /// Camera used when the caller does not pass one explicitly.
    active_camera: Option<NodeId>,
    /// Unique for the life of the process. Arena ids restart at 1 in every
    /// scene, so anything the renderer caches by id has to be told which scene
    /// the id belongs to or two scenes will share one entry.
    id: u64,
}

impl Default for Scene {
    fn default() -> Self {
        Self::new()
    }
}

impl Scene {
    pub fn new() -> Self {
        let mut nodes = Arena::default();
        let root = nodes.insert(Node {
            name: String::from("root"),
            ..Default::default()
        });
        Self {
            environment: Environment::default(),
            overlay: crate::overlay::Overlay::new(),
            physics: Default::default(),
            nodes,
            geometries: Arena::default(),
            materials: Arena::default(),
            textures: Arena::default(),
            shaders: Arena::default(),
            kernels: Arena::default(),
            buffers: Arena::default(),
            animations: Arena::default(),
            skins: Arena::default(),
            players: Arena::default(),
            assets: Default::default(),
            root,
            active_camera: None,
            id: {
                use std::sync::atomic::{AtomicU64, Ordering};
                static NEXT: AtomicU64 = AtomicU64::new(1);
                NEXT.fetch_add(1, Ordering::Relaxed)
            },
        }
    }

    #[inline]
    pub fn root(&self) -> NodeId {
        self.root
    }

    #[inline]
    pub fn active_camera(&self) -> Option<NodeId> {
        self.active_camera
    }

    pub fn set_active_camera(&mut self, node: Option<NodeId>) {
        self.active_camera = node.filter(|id| self.nodes.contains(*id));
    }

    // ---------------------------------------------------------------- nodes

    /// Creates a node parented to `parent` (the root when `None`).
    pub fn create_node(&mut self, parent: Option<NodeId>) -> Result<NodeId> {
        let parent = parent.unwrap_or(self.root);
        if !self.nodes.contains(parent) {
            return Err(Error::InvalidHandle("parent node"));
        }
        let id = self.nodes.insert(Node {
            parent: Some(parent),
            ..Default::default()
        });
        self.nodes
            .get_mut(parent)
            .expect("parent checked above")
            .children
            .push(id);
        Ok(id)
    }

    /// Duplicates `source` and its whole subtree under `parent` (the root when
    /// `None`). Clones share geometry, materials and textures with the
    /// original, so placing an imported model many times costs no GPU memory
    /// beyond the per-object transforms. Returns the id of the copied root.
    pub fn clone_subtree(&mut self, source: NodeId, parent: Option<NodeId>) -> Result<NodeId> {
        if source == self.root {
            return Err(Error::InvalidArgument("the root node cannot be cloned".into()));
        }
        if !self.nodes.contains(source) {
            return Err(Error::InvalidHandle("node"));
        }
        let parent = parent.unwrap_or(self.root);
        if !self.nodes.contains(parent) {
            return Err(Error::InvalidHandle("parent node"));
        }

        // Breadth first: (source node, parent of its copy).
        let mut queue = std::collections::VecDeque::from([(source, parent)]);
        let mut copied_root = None;
        while let Some((original, new_parent)) = queue.pop_front() {
            let Some(node) = self.nodes.get(original) else {
                continue;
            };
            let copy = Node {
                name: node.name.clone(),
                transform: node.transform,
                visible: node.visible,
                layers: node.layers,
                user_data: 0,
                mesh: node.mesh,
                light: node.light,
                camera: node.camera,
                decal: node.decal,
                reflection_probe: node.reflection_probe,
                planar_reflection: node.planar_reflection,
                // A clone starts from the same expression as the original.
                morph_weights: node.morph_weights.clone(),
                lod: node.lod.clone(),
                instances: node.instances.clone(),
                instance_version: 1,
                parent: Some(new_parent),
                children: Vec::new(),
                world: Mat4::IDENTITY,
                world_dirty: true,
            };
            let children = node.children.clone();
            let id = self.nodes.insert(copy);
            if let Some(parent_node) = self.nodes.get_mut(new_parent) {
                parent_node.children.push(id);
            }
            copied_root.get_or_insert(id);
            queue.extend(children.into_iter().map(|child| (child, id)));
        }

        copied_root.ok_or(Error::InvalidHandle("node"))
    }

    /// Removes a node and its whole subtree. The root cannot be removed.
    pub fn remove_node(&mut self, id: NodeId) -> Result<()> {
        if id == self.root {
            return Err(Error::InvalidArgument("the root node cannot be removed".into()));
        }
        if !self.nodes.contains(id) {
            return Err(Error::InvalidHandle("node"));
        }
        if let Some(parent) = self.nodes.get(id).and_then(|n| n.parent)
            && let Some(parent) = self.nodes.get_mut(parent)
        {
            parent.children.retain(|child| *child != id);
        }
        let mut stack = vec![id];
        while let Some(current) = stack.pop() {
            if let Some(node) = self.nodes.remove(current) {
                stack.extend_from_slice(&node.children);
            }
            if self.active_camera == Some(current) {
                self.active_camera = None;
            }
        }
        Ok(())
    }

    /// Re-parents `id` under `parent`, keeping the local transform.
    pub fn set_parent(&mut self, id: NodeId, parent: Option<NodeId>) -> Result<()> {
        if id == self.root {
            return Err(Error::InvalidArgument("the root node cannot be re-parented".into()));
        }
        let new_parent = parent.unwrap_or(self.root);
        if !self.nodes.contains(id) || !self.nodes.contains(new_parent) {
            return Err(Error::InvalidHandle("node"));
        }
        // Walking up from the new parent must not reach `id`, or the graph
        // would contain a cycle.
        let mut cursor = Some(new_parent);
        while let Some(current) = cursor {
            if current == id {
                return Err(Error::InvalidArgument(
                    "re-parenting would create a cycle".into(),
                ));
            }
            cursor = self.nodes.get(current).and_then(|n| n.parent);
        }
        if let Some(old) = self.nodes.get(id).and_then(|n| n.parent)
            && let Some(old) = self.nodes.get_mut(old)
        {
            old.children.retain(|child| *child != id);
        }
        self.nodes.get_mut(new_parent).unwrap().children.push(id);
        let node = self.nodes.get_mut(id).unwrap();
        node.parent = Some(new_parent);
        node.world_dirty = true;
        self.mark_subtree_dirty(id);
        Ok(())
    }

    #[inline]
    pub fn node(&self, id: NodeId) -> Option<&Node> {
        self.nodes.get(id)
    }

    /// Mutable node access. Any transform change must be followed by
    /// [`Scene::mark_dirty`] so the cached world matrices are refreshed.
    #[inline]
    pub fn node_mut(&mut self, id: NodeId) -> Option<&mut Node> {
        self.nodes.get_mut(id)
    }

    #[inline]
    pub fn nodes(&self) -> impl Iterator<Item = (NodeId, &Node)> {
        self.nodes.iter()
    }

    #[inline]
    pub fn node_count(&self) -> usize {
        self.nodes.len()
    }

    /// Flags `id` and its descendants for a world matrix refresh.
    pub fn mark_dirty(&mut self, id: NodeId) {
        if let Some(node) = self.nodes.get_mut(id) {
            node.world_dirty = true;
        }
        self.mark_subtree_dirty(id);
    }

    fn mark_subtree_dirty(&mut self, id: NodeId) {
        let mut stack = vec![id];
        while let Some(current) = stack.pop() {
            let Some(node) = self.nodes.get_mut(current) else {
                continue;
            };
            node.world_dirty = true;
            stack.extend_from_slice(&node.children.clone());
        }
    }

    /// Recomputes every dirty world matrix, depth first from the root.
    pub fn update_world_transforms(&mut self) {
        let mut stack: Vec<(NodeId, Mat4, bool)> = vec![(self.root, Mat4::IDENTITY, false)];
        while let Some((id, parent_world, parent_dirty)) = stack.pop() {
            let Some(node) = self.nodes.get_mut(id) else {
                continue;
            };
            let dirty = parent_dirty || node.world_dirty;
            if dirty {
                node.world = parent_world * node.transform.matrix();
                node.world_dirty = false;
            }
            let world = node.world;
            let children = node.children.clone();
            for child in children {
                stack.push((child, world, dirty));
            }
        }
    }

    /// World space matrix, recomputed on demand if the cache is stale.
    pub fn world_matrix(&mut self, id: NodeId) -> Option<Mat4> {
        self.update_world_transforms();
        self.nodes.get(id).map(|n| n.world)
    }

    /// True when the node and all of its ancestors are visible.
    pub fn is_visible_in_hierarchy(&self, id: NodeId) -> bool {
        let mut cursor = Some(id);
        while let Some(current) = cursor {
            let Some(node) = self.nodes.get(current) else {
                return false;
            };
            if !node.visible {
                return false;
            }
            cursor = node.parent;
        }
        true
    }

    /// World space bounds of a node subtree.
    pub fn compute_bounds(&mut self, id: NodeId) -> Aabb {
        self.update_world_transforms();
        let mut bounds = Aabb::EMPTY;
        let mut stack = vec![id];
        while let Some(current) = stack.pop() {
            let Some(node) = self.nodes.get(current) else {
                continue;
            };
            if let Some(mesh) = node.mesh
                && let Some(geometry) = self.geometries.get(mesh.geometry)
            {
                bounds = bounds.union(&geometry.bounds.transformed(&node.world));
            }
            stack.extend_from_slice(&node.children);
        }
        bounds
    }

    // ------------------------------------------------------------ resources

    pub fn add_geometry(&mut self, geometry: Geometry) -> GeometryId {
        self.geometries.insert(geometry)
    }

    pub fn remove_geometry(&mut self, id: GeometryId) -> bool {
        self.geometries.remove(id).is_some()
    }

    #[inline]
    pub fn geometry(&self, id: GeometryId) -> Option<&Geometry> {
        self.geometries.get(id)
    }

    #[inline]
    pub fn geometry_mut(&mut self, id: GeometryId) -> Option<&mut Geometry> {
        self.geometries.get_mut(id)
    }

    pub fn add_material(&mut self, material: Material) -> MaterialId {
        self.materials.insert(material)
    }

    pub fn remove_material(&mut self, id: MaterialId) -> bool {
        self.materials.remove(id).is_some()
    }

    #[inline]
    pub fn material(&self, id: MaterialId) -> Option<&Material> {
        self.materials.get(id)
    }

    #[inline]
    pub fn material_mut(&mut self, id: MaterialId) -> Option<&mut Material> {
        self.materials.get_mut(id)
    }

    pub fn add_texture(&mut self, texture: Texture) -> TextureId {
        self.textures.insert(texture)
    }

    pub fn remove_texture(&mut self, id: TextureId) -> bool {
        self.assets.forget_texture(id);
        self.textures.remove(id).is_some()
    }

    #[inline]
    pub fn texture(&self, id: TextureId) -> Option<&Texture> {
        self.textures.get(id)
    }

    #[inline]
    pub fn texture_mut(&mut self, id: TextureId) -> Option<&mut Texture> {
        self.textures.get_mut(id)
    }

    /// Walks every live node with its id, for passes that need to find a
    /// handful of nodes without cloning the arena.
    pub fn nodes_iter(&self) -> impl Iterator<Item = (NodeId, &Node)> {
        self.nodes.iter()
    }

    /// The joint matrices a skinned mesh on `node` needs this frame, in the
    /// space the mesh is drawn in.
    ///
    /// The same expression the CPU skinning path uses, pulled out so both can
    /// share it: a pose that disagreed between the two would show up only as a
    /// mesh that jumps when GPU skinning is switched on.
    pub fn joint_matrices(
        &self,
        node: NodeId,
        skin: crate::animation::SkinId,
    ) -> Option<Vec<crate::math::Mat4>> {
        let skin = self.skins.get(skin)?;
        let inverse_node = self.nodes.get(node)?.world.inverse();
        Some(
            skin.joints
                .iter()
                .enumerate()
                .map(|(index, joint)| {
                    let joint_world = self
                        .nodes
                        .get(*joint)
                        .map(|n| n.world)
                        .unwrap_or(crate::math::Mat4::IDENTITY);
                    let inverse_bind = skin
                        .inverse_bind_matrices
                        .get(index)
                        .copied()
                        .unwrap_or(crate::math::Mat4::IDENTITY);
                    inverse_node * joint_world * inverse_bind
                })
                .collect(),
        )
    }

    /// Identifies this scene among all the scenes in the process.
    #[inline]
    pub fn id(&self) -> u64 {
        self.id
    }

    // -------------------------------------------------------------- compute

    pub fn add_compute_kernel(&mut self, kernel: crate::compute::ComputeKernel) -> ComputeKernelId {
        self.kernels.insert(kernel)
    }

    pub fn compute_kernel(&self, id: ComputeKernelId) -> Option<&crate::compute::ComputeKernel> {
        self.kernels.get(id)
    }

    pub fn remove_compute_kernel(&mut self, id: ComputeKernelId) -> bool {
        self.kernels.remove(id).is_some()
    }

    pub fn add_storage_buffer(&mut self, size: u64) -> StorageBufferId {
        self.buffers.insert(crate::compute::StorageBuffer::new(size))
    }

    pub fn storage_buffer(&self, id: StorageBufferId) -> Option<&crate::compute::StorageBuffer> {
        self.buffers.get(id)
    }

    pub fn storage_buffer_mut(&mut self, id: StorageBufferId) -> Option<&mut crate::compute::StorageBuffer> {
        self.buffers.get_mut(id)
    }

    pub fn remove_storage_buffer(&mut self, id: StorageBufferId) -> bool {
        self.buffers.remove(id).is_some()
    }

    // -------------------------------------------------------------- shaders

    pub fn add_shader(&mut self, shader: CustomShader) -> ShaderId {
        self.shaders.insert(shader)
    }

    /// Replaces the source of an existing shader; materials using it pick the
    /// new version up on the next frame.
    pub fn replace_shader(&mut self, id: ShaderId, mut shader: CustomShader) -> bool {
        let Some(existing) = self.shaders.get_mut(id) else {
            return false;
        };
        shader.version = crate::next_resource_version();
        *existing = shader;
        true
    }

    pub fn remove_shader(&mut self, id: ShaderId) -> bool {
        self.shaders.remove(id).is_some()
    }

    #[inline]
    pub fn shader(&self, id: ShaderId) -> Option<&CustomShader> {
        self.shaders.get(id)
    }

    #[inline]
    pub fn stats(&self) -> SceneStats {
        SceneStats {
            nodes: self.nodes.len(),
            geometries: self.geometries.len(),
            materials: self.materials.len(),
            textures: self.textures.len(),
        }
    }

    /// Convenience helper: node + geometry + material in one call.
    pub fn add_mesh(
        &mut self,
        parent: Option<NodeId>,
        geometry: GeometryId,
        material: MaterialId,
    ) -> Result<NodeId> {
        if !self.geometries.contains(geometry) {
            return Err(Error::InvalidHandle("geometry"));
        }
        if !self.materials.contains(material) {
            return Err(Error::InvalidHandle("material"));
        }
        let id = self.create_node(parent)?;
        self.nodes.get_mut(id).unwrap().mesh = Some(MeshBinding {
            geometry,
            material,
            cast_shadow: true,
            receive_shadow: true,
            skin: None,
            gpu_skin: false,
        });
        Ok(id)
    }

    /// Finds the first node with the given name (depth first from the root).
    pub fn find_by_name(&self, name: &str) -> Option<NodeId> {
        let mut stack = vec![self.root];
        while let Some(current) = stack.pop() {
            let node = self.nodes.get(current)?;
            if node.name == name {
                return Some(current);
            }
            stack.extend_from_slice(&node.children);
        }
        None
    }
}

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct SceneStats {
    pub nodes: usize,
    pub geometries: usize,
    pub materials: usize,
    pub textures: usize,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn child_inherits_parent_transform() {
        let mut scene = Scene::new();
        let parent = scene.create_node(None).unwrap();
        let child = scene.create_node(Some(parent)).unwrap();
        scene.node_mut(parent).unwrap().transform.translation = Vec3::new(1.0, 0.0, 0.0);
        scene.node_mut(child).unwrap().transform.translation = Vec3::new(0.0, 2.0, 0.0);
        scene.mark_dirty(parent);
        scene.update_world_transforms();
        let world = scene.node(child).unwrap().world_matrix();
        assert_eq!(world.w_axis.truncate(), Vec3::new(1.0, 2.0, 0.0));
    }

    #[test]
    fn cloning_copies_the_subtree_and_shares_meshes() {
        let mut scene = Scene::new();
        let geometry = scene.add_geometry(crate::geometry::primitives::cuboid(1.0, 1.0, 1.0, 1));
        let material = scene.add_material(crate::material::Material::default());
        let parent = scene.create_node(None).unwrap();
        let child = scene.add_mesh(Some(parent), geometry, material).unwrap();
        scene.node_mut(child).unwrap().transform.translation = Vec3::new(1.0, 2.0, 3.0);

        let copy = scene.clone_subtree(parent, None).unwrap();
        assert_ne!(copy, parent);
        let copied_child = scene.node(copy).unwrap().children()[0];
        assert_ne!(copied_child, child);
        let node = scene.node(copied_child).unwrap();
        assert_eq!(node.transform.translation, Vec3::new(1.0, 2.0, 3.0));
        assert_eq!(node.mesh.unwrap().geometry, geometry);
        assert_eq!(node.parent(), Some(copy));
        assert!(scene.clone_subtree(scene.root(), None).is_err());
    }

    #[test]
    fn removing_a_node_removes_its_subtree() {
        let mut scene = Scene::new();
        let parent = scene.create_node(None).unwrap();
        let child = scene.create_node(Some(parent)).unwrap();
        scene.remove_node(parent).unwrap();
        assert!(scene.node(parent).is_none());
        assert!(scene.node(child).is_none());
    }

    #[test]
    fn reparenting_into_own_subtree_is_rejected() {
        let mut scene = Scene::new();
        let parent = scene.create_node(None).unwrap();
        let child = scene.create_node(Some(parent)).unwrap();
        assert!(scene.set_parent(parent, Some(child)).is_err());
    }
}
