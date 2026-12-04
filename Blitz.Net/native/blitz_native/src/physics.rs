//! rapier2d physics world behind a C ABI.
//!
//! Design notes
//! * Bodies are addressed by a packed `u64` handle: `generation << 32 | slot`. Generations start
//!   at 1 so `0` is never a valid handle. Slots are dense and reused, which lets
//!   [`blitz_physics_read_transforms`] write every body's state into one caller-owned buffer
//!   indexed by slot — one FFI call per frame instead of one per body ("memory pool sharing").
//! * Each body owns exactly one collider (circle, box or convex polygon), mirroring the managed
//!   `IPhysicsWorld` model.
//! * Collision events are collected during the step and drained into a caller buffer.

use crate::{ffi_guard, ERR_ARG, ERR_HANDLE, ERR_NULL, ERR_PANIC};
use rapier2d::parry;
use rapier2d::parry::query::ShapeCastOptions;
use rapier2d::prelude::*;
use std::collections::HashMap;
use std::sync::Mutex;

// ------------------------------------------------------------------------------------------
// FFI structs (must match Blitz.Net.Native/Interop/NativeStructs.cs)
// ------------------------------------------------------------------------------------------

pub const SHAPE_CIRCLE: u32 = 0;
pub const SHAPE_BOX: u32 = 1;
pub const SHAPE_POLYGON: u32 = 2;
pub const MAX_POLYGON_VERTICES: usize = 8;

pub const BODY_STATIC: u32 = 0;
pub const BODY_DYNAMIC: u32 = 1;
pub const BODY_KINEMATIC: u32 = 2;

pub const FLAG_FIXED_ROTATION: u32 = 1;
pub const FLAG_SENSOR: u32 = 2;
pub const FLAG_BULLET: u32 = 4;
pub const FLAG_NO_SLEEP: u32 = 8;

pub const FILTER_INCLUDE_SENSORS: u32 = 1;
pub const FILTER_ONLY_SENSORS: u32 = 2;

/// Floats written per slot by `blitz_physics_read_transforms`.
pub const TRANSFORM_STRIDE: usize = 6;

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct BnShape {
    pub shape_type: u32,
    pub vertex_count: u32,
    pub radius: f32,
    pub half_width: f32,
    pub half_height: f32,
    /// Up to 8 local-space vertices as x,y pairs (polygon only).
    pub vertices: [f32; 16],
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct BnBodyDesc {
    pub body_type: u32,
    pub flags: u32,
    pub x: f32,
    pub y: f32,
    pub rotation: f32,
    pub vx: f32,
    pub vy: f32,
    pub angular_velocity: f32,
    pub density: f32,
    pub friction: f32,
    pub restitution: f32,
    pub gravity_scale: f32,
    pub linear_damping: f32,
    pub angular_damping: f32,
    pub category: u32,
    pub mask: u32,
    pub shape: BnShape,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct BnFilter {
    pub exclude: u64,
    pub mask: u32,
    pub flags: u32,
}

/// Ray and shape-cast hit. `fraction` is in [0,1] along the translation.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct BnHit {
    pub body: u64,
    pub x: f32,
    pub y: f32,
    pub nx: f32,
    pub ny: f32,
    pub fraction: f32,
    pub _pad: f32,
}

/// Penetration info: `normal` points from the other body toward the query shape, i.e. the
/// direction to push the query shape by `depth` to resolve the overlap.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct BnContact {
    pub body: u64,
    pub nx: f32,
    pub ny: f32,
    pub depth: f32,
    pub x: f32,
    pub y: f32,
    pub _pad: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct BnEvent {
    pub a: u64,
    pub b: u64,
    /// 1 = begin, 0 = end.
    pub kind: u32,
    /// 1 when either collider is a sensor.
    pub sensor: u32,
}

pub const PARAM_GRAVITY_SCALE: u32 = 0;
pub const PARAM_LINEAR_DAMPING: u32 = 1;
pub const PARAM_ANGULAR_DAMPING: u32 = 2;
pub const PARAM_FRICTION: u32 = 3;
pub const PARAM_RESTITUTION: u32 = 4;
pub const PARAM_DENSITY: u32 = 5;
pub const PARAM_FIXED_ROTATION: u32 = 6;
pub const PARAM_SENSOR: u32 = 7;
pub const PARAM_BODY_TYPE: u32 = 8;
pub const PARAM_BULLET: u32 = 9;

// ------------------------------------------------------------------------------------------
// World
// ------------------------------------------------------------------------------------------

#[derive(Clone, Copy)]
struct Slot {
    body: Option<RigidBodyHandle>,
    collider: Option<ColliderHandle>,
    generation: u32,
}

#[derive(Clone, Copy)]
struct JointSlot {
    joint: Option<ImpulseJointHandle>,
    generation: u32,
}

#[derive(Default)]
struct Collector {
    raw: Mutex<Vec<(ColliderHandle, ColliderHandle, bool, bool)>>,
}

impl EventHandler for Collector {
    fn handle_collision_event(
        &self,
        _bodies: &RigidBodySet,
        _colliders: &ColliderSet,
        event: CollisionEvent,
        _contact_pair: Option<&ContactPair>,
    ) {
        let (a, b, started, flags) = match event {
            CollisionEvent::Started(a, b, f) => (a, b, true, f),
            CollisionEvent::Stopped(a, b, f) => (a, b, false, f),
        };
        if let Ok(mut v) = self.raw.lock() {
            v.push((a, b, started, flags.contains(CollisionEventFlags::SENSOR)));
        }
    }

    fn handle_contact_force_event(&self, _: Real, _: &RigidBodySet, _: &ColliderSet, _: &ContactPair, _: Real) {}

    fn handle_soft_body_tear_event(&self, _: &SoftBodySet, _: &SoftBodyTearEvent) {}
}

pub struct World {
    pw: PhysicsWorld,
    slots: Vec<Slot>,
    free: Vec<u32>,
    joints: Vec<JointSlot>,
    joint_free: Vec<u32>,
    collider_owner: HashMap<ColliderHandle, u64>,
    removed_colliders: Vec<ColliderHandle>,
    collector: Collector,
    events: Vec<BnEvent>,
    events_read: usize,
    scratch_hits: Vec<BnHit>,
    alive: u32,
}

#[inline]
fn pack(slot: u32, generation: u32) -> u64 {
    ((generation as u64) << 32) | slot as u64
}
#[inline]
fn unpack(h: u64) -> (u32, u32) {
    (h as u32, (h >> 32) as u32)
}

impl World {
    fn new(gx: f32, gy: f32, length_unit: f32) -> Self {
        let mut pw = PhysicsWorld::default();
        pw.gravity = Vector::new(gx, gy);
        if length_unit.is_finite() && length_unit > 0.0 {
            pw.integration_parameters.length_unit = length_unit;
        }
        World {
            pw,
            slots: Vec::new(),
            free: Vec::new(),
            joints: Vec::new(),
            joint_free: Vec::new(),
            collider_owner: HashMap::new(),
            removed_colliders: Vec::new(),
            collector: Collector::default(),
            events: Vec::new(),
            events_read: 0,
            scratch_hits: Vec::new(),
            alive: 0,
        }
    }

    fn resolve(&self, h: u64) -> Option<(RigidBodyHandle, ColliderHandle)> {
        let (slot, gen) = unpack(h);
        let s = self.slots.get(slot as usize)?;
        if s.generation != gen {
            return None;
        }
        Some((s.body?, s.collider?))
    }

    fn body_mut(&mut self, h: u64) -> Option<&mut RigidBody> {
        let (b, _) = self.resolve(h)?;
        self.pw.bodies.get_mut(b)
    }

    fn collider_mut(&mut self, h: u64) -> Option<&mut Collider> {
        let (_, c) = self.resolve(h)?;
        self.pw.colliders.get_mut(c)
    }

    fn owner(&self, c: ColliderHandle) -> u64 {
        self.collider_owner.get(&c).copied().unwrap_or(0)
    }
}

fn build_shape(s: &BnShape) -> Option<SharedShape> {
    match s.shape_type {
        SHAPE_CIRCLE => (s.radius > 0.0 && s.radius.is_finite()).then(|| SharedShape::ball(s.radius)),
        SHAPE_BOX => (s.half_width > 0.0 && s.half_height > 0.0).then(|| SharedShape::cuboid(s.half_width, s.half_height)),
        SHAPE_POLYGON => {
            let n = s.vertex_count as usize;
            if !(3..=MAX_POLYGON_VERTICES).contains(&n) {
                return None;
            }
            let pts: Vec<Vector> = (0..n).map(|i| Vector::new(s.vertices[i * 2], s.vertices[i * 2 + 1])).collect();
            SharedShape::convex_hull(&pts)
        }
        _ => None,
    }
}

fn group(bits: u32) -> Group {
    Group::from_bits_truncate(bits)
}

fn collision_types_for(is_sensor: bool) -> ActiveCollisionTypes {
    if is_sensor {
        // Sensors must also notice kinematic bodies (character controllers) and other kinematics.
        ActiveCollisionTypes::default() | ActiveCollisionTypes::KINEMATIC_FIXED | ActiveCollisionTypes::KINEMATIC_KINEMATIC
    } else {
        ActiveCollisionTypes::default()
    }
}

macro_rules! world_mut {
    ($w:expr, $err:expr) => {
        match unsafe { $w.as_mut() } {
            Some(w) => w,
            None => return $err,
        }
    };
}
macro_rules! world_ref {
    ($w:expr, $err:expr) => {
        match unsafe { $w.as_ref() } {
            Some(w) => w,
            None => return $err,
        }
    };
}

// ------------------------------------------------------------------------------------------
// World lifetime and stepping
// ------------------------------------------------------------------------------------------

/// Creates a world. `length_unit` is the number of world units per "meter" (e.g. 100 for a
/// pixel world with gravity 980), used by rapier to scale its internal tolerances.
#[no_mangle]
pub extern "C" fn blitz_physics_world_create(gravity_x: f32, gravity_y: f32, length_unit: f32) -> *mut World {
    ffi_guard(std::ptr::null_mut(), || Box::into_raw(Box::new(World::new(gravity_x, gravity_y, length_unit))))
}

/// Destroys a world created by `blitz_physics_world_create`. Null is ignored.
///
/// # Safety
/// `world` must be null or a pointer returned by `blitz_physics_world_create` not yet destroyed.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_world_destroy(world: *mut World) {
    if world.is_null() {
        return;
    }
    let _ = ffi_guard((), || drop(Box::from_raw(world)));
}

#[no_mangle]
pub unsafe extern "C" fn blitz_physics_world_set_gravity(world: *mut World, gx: f32, gy: f32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        w.pw.gravity = Vector::new(gx, gy);
        0
    })
}

/// Sets the number of solver iterations (default 4 in rapier).
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_world_set_iterations(world: *mut World, iterations: i32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        if iterations < 1 {
            return ERR_ARG;
        }
        w.pw.integration_parameters.num_solver_iterations = iterations as usize;
        0
    })
}

/// Advances the simulation by `dt`, split into `substeps` equal steps. Collision events of all
/// sub-steps are appended to the event queue (see `blitz_physics_drain_events`).
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_world_step(world: *mut World, dt: f32, substeps: i32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        if !(dt.is_finite() && dt > 0.0) {
            return ERR_ARG;
        }
        let n = substeps.clamp(1, 64);
        w.pw.integration_parameters.dt = dt / n as f32;
        for _ in 0..n {
            w.pw.step_with_events(&(), &w.collector);
        }
        // Convert collider-level events into body handles.
        let raw: Vec<_> = match w.collector.raw.lock() {
            Ok(mut v) => std::mem::take(&mut *v),
            Err(_) => Vec::new(),
        };
        if w.events_read > 0 {
            w.events.drain(..w.events_read);
            w.events_read = 0;
        }
        for (a, b, started, sensor) in raw {
            let (ha, hb) = (w.owner(a), w.owner(b));
            if ha == 0 || hb == 0 {
                continue;
            }
            w.events.push(BnEvent { a: ha, b: hb, kind: started as u32, sensor: sensor as u32 });
        }
        for c in w.removed_colliders.drain(..) {
            w.collider_owner.remove(&c);
        }
        0
    })
}

/// Copies up to `capacity` pending collision events into `out` and returns how many were
/// written. Call repeatedly until it returns 0 to drain everything.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_drain_events(world: *mut World, out: *mut BnEvent, capacity: i32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        if out.is_null() || capacity < 0 {
            return ERR_ARG;
        }
        let avail = w.events.len() - w.events_read;
        let n = avail.min(capacity as usize);
        let dst = std::slice::from_raw_parts_mut(out, n);
        dst.copy_from_slice(&w.events[w.events_read..w.events_read + n]);
        w.events_read += n;
        if w.events_read == w.events.len() {
            w.events.clear();
            w.events_read = 0;
        }
        n as i32
    })
}

/// Number of slots (alive or free) — the size, in bodies, of the transform buffer.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_slot_count(world: *const World) -> i32 {
    ffi_guard(ERR_PANIC, || world_ref!(world, ERR_NULL).slots.len() as i32)
}

#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_count(world: *const World) -> i32 {
    ffi_guard(ERR_PANIC, || world_ref!(world, ERR_NULL).alive as i32)
}

/// Batch readback: writes `TRANSFORM_STRIDE` (6) floats per slot — x, y, rotation, vx, vy,
/// angular velocity — for slots `0..min(slot_count, capacity)` into `out`. Free slots are zeroed.
/// Returns the total slot count (which may exceed `capacity`; grow the buffer and retry).
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_read_transforms(world: *const World, out: *mut f32, capacity: i32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_ref!(world, ERR_NULL);
        if out.is_null() || capacity < 0 {
            return ERR_ARG;
        }
        let n = w.slots.len().min(capacity as usize);
        let dst = std::slice::from_raw_parts_mut(out, n * TRANSFORM_STRIDE);
        for (i, s) in w.slots.iter().take(n).enumerate() {
            let o = &mut dst[i * TRANSFORM_STRIDE..(i + 1) * TRANSFORM_STRIDE];
            match s.body.and_then(|b| w.pw.bodies.get(b)) {
                Some(rb) => {
                    let t = rb.translation();
                    let v = rb.linvel();
                    o[0] = t.x;
                    o[1] = t.y;
                    o[2] = rb.rotation().angle();
                    o[3] = v.x;
                    o[4] = v.y;
                    o[5] = rb.angvel();
                }
                None => o.fill(0.0),
            }
        }
        w.slots.len() as i32
    })
}

// ------------------------------------------------------------------------------------------
// Bodies
// ------------------------------------------------------------------------------------------

/// Creates a body with one collider. Returns its packed handle, or 0 on invalid input.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_create(world: *mut World, desc: *const BnBodyDesc) -> u64 {
    ffi_guard(0, || {
        let w = world_mut!(world, 0);
        let d = match desc.as_ref() {
            Some(d) => *d,
            None => return 0,
        };
        let shape = match build_shape(&d.shape) {
            Some(s) => s,
            None => return 0,
        };
        let mut rb = match d.body_type {
            BODY_STATIC => RigidBodyBuilder::fixed(),
            BODY_DYNAMIC => RigidBodyBuilder::dynamic(),
            BODY_KINEMATIC => RigidBodyBuilder::kinematic_position_based(),
            _ => return 0,
        }
        .translation(Vector::new(d.x, d.y))
        .rotation(d.rotation)
        .linvel(Vector::new(d.vx, d.vy))
        .angvel(d.angular_velocity)
        .gravity_scale(d.gravity_scale)
        .linear_damping(d.linear_damping.max(0.0))
        .angular_damping(d.angular_damping.max(0.0))
        .ccd_enabled(d.flags & FLAG_BULLET != 0)
        .can_sleep(d.flags & FLAG_NO_SLEEP == 0);
        if d.flags & FLAG_FIXED_ROTATION != 0 {
            rb = rb.lock_rotations();
        }
        let is_sensor = d.flags & FLAG_SENSOR != 0;
        let col = ColliderBuilder::new(shape)
            .density(d.density.max(0.0))
            .friction(d.friction.max(0.0))
            .restitution(d.restitution.max(0.0))
            // Same mixing rules as the managed (Box2D-style) backend.
            .friction_combine_rule(CoefficientCombineRule::GeometricMean)
            .restitution_combine_rule(CoefficientCombineRule::Max)
            .sensor(is_sensor)
            .collision_groups(InteractionGroups::new(group(d.category), group(d.mask), InteractionTestMode::And))
            .active_events(ActiveEvents::COLLISION_EVENTS)
            .active_collision_types(collision_types_for(is_sensor));

        let (bh, ch) = w.pw.insert(rb, col);
        let slot = match w.free.pop() {
            Some(s) => s,
            None => {
                w.slots.push(Slot { body: None, collider: None, generation: 0 });
                (w.slots.len() - 1) as u32
            }
        };
        let s = &mut w.slots[slot as usize];
        s.generation = s.generation.wrapping_add(1).max(1);
        s.body = Some(bh);
        s.collider = Some(ch);
        let handle = pack(slot, s.generation);
        w.collider_owner.insert(ch, handle);
        w.alive += 1;
        handle
    })
}

/// Destroys a body (and its collider and joints). Returns 0, or `ERR_HANDLE` if stale.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_destroy(world: *mut World, body: u64) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        let (bh, ch) = match w.resolve(body) {
            Some(x) => x,
            None => return ERR_HANDLE,
        };
        w.pw.remove_body_with_colliders(bh, true);
        // Keep the owner mapping until the next step so the "stopped" events emitted for the
        // removed collider can still be translated into a body handle.
        w.removed_colliders.push(ch);
        let (slot, _) = unpack(body);
        let s = &mut w.slots[slot as usize];
        s.body = None;
        s.collider = None;
        w.free.push(slot);
        w.alive -= 1;
        0
    })
}

#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_set_transform(world: *mut World, body: u64, x: f32, y: f32, rotation: f32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        match w.body_mut(body) {
            Some(rb) => {
                rb.set_position(Pose::new(Vector::new(x, y), rotation), true);
                0
            }
            None => ERR_HANDLE,
        }
    })
}

#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_set_velocity(world: *mut World, body: u64, vx: f32, vy: f32, angular: f32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        match w.body_mut(body) {
            Some(rb) => {
                rb.set_linvel(Vector::new(vx, vy), true);
                rb.set_angvel(angular, true);
                0
            }
            None => ERR_HANDLE,
        }
    })
}

/// kind: 0 = force (accumulated until next step), 1 = impulse. When `at_point` is non-zero the
/// force/impulse is applied at world point (px,py), producing torque.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_apply(world: *mut World, body: u64, kind: i32, fx: f32, fy: f32, px: f32, py: f32, at_point: i32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        let rb = match w.body_mut(body) {
            Some(rb) => rb,
            None => return ERR_HANDLE,
        };
        let v = Vector::new(fx, fy);
        let p = Vector::new(px, py);
        match (kind, at_point != 0) {
            (0, false) => rb.add_force(v, true),
            (0, true) => rb.add_force_at_point(v, p, true),
            (1, false) => rb.apply_impulse(v, true),
            (1, true) => rb.apply_impulse_at_point(v, p, true),
            _ => return ERR_ARG,
        }
        0
    })
}

/// kind: 0 = torque, 1 = angular impulse.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_apply_torque(world: *mut World, body: u64, kind: i32, value: f32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        let rb = match w.body_mut(body) {
            Some(rb) => rb,
            None => return ERR_HANDLE,
        };
        match kind {
            0 => rb.add_torque(value, true),
            1 => rb.apply_torque_impulse(value, true),
            _ => return ERR_ARG,
        }
        0
    })
}

/// Sets one scalar body/collider parameter (see `PARAM_*`).
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_set_param(world: *mut World, body: u64, param: u32, value: f32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        if w.resolve(body).is_none() {
            return ERR_HANDLE;
        }
        match param {
            PARAM_GRAVITY_SCALE => w.body_mut(body).map(|b| b.set_gravity_scale(value, true)),
            PARAM_LINEAR_DAMPING => w.body_mut(body).map(|b| b.set_linear_damping(value.max(0.0))),
            PARAM_ANGULAR_DAMPING => w.body_mut(body).map(|b| b.set_angular_damping(value.max(0.0))),
            PARAM_FIXED_ROTATION => w.body_mut(body).map(|b| b.lock_rotations(value != 0.0, true)),
            PARAM_BULLET => w.body_mut(body).map(|b| b.enable_ccd(value != 0.0)),
            PARAM_BODY_TYPE => {
                let t = match value as u32 {
                    BODY_STATIC => RigidBodyType::Fixed,
                    BODY_DYNAMIC => RigidBodyType::Dynamic,
                    BODY_KINEMATIC => RigidBodyType::KinematicPositionBased,
                    _ => return ERR_ARG,
                };
                w.body_mut(body).map(|b| b.set_body_type(t, true))
            }
            PARAM_FRICTION => w.collider_mut(body).map(|c| c.set_friction(value.max(0.0))),
            PARAM_RESTITUTION => w.collider_mut(body).map(|c| c.set_restitution(value.max(0.0))),
            PARAM_DENSITY => w.collider_mut(body).map(|c| c.set_density(value.max(0.0))),
            PARAM_SENSOR => w.collider_mut(body).map(|c| {
                c.set_sensor(value != 0.0);
                c.set_active_collision_types(collision_types_for(value != 0.0));
            }),
            _ => return ERR_ARG,
        };
        0
    })
}

#[no_mangle]
pub unsafe extern "C" fn blitz_physics_body_set_filter(world: *mut World, body: u64, category: u32, mask: u32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        match w.collider_mut(body) {
            Some(c) => {
                c.set_collision_groups(InteractionGroups::new(group(category), group(mask), InteractionTestMode::And));
                0
            }
            None => ERR_HANDLE,
        }
    })
}

// ------------------------------------------------------------------------------------------
// Joints
// ------------------------------------------------------------------------------------------

fn add_joint(w: &mut World, a: u64, b: u64, data: GenericJoint) -> u64 {
    let (ba, bb) = match (w.resolve(a), w.resolve(b)) {
        (Some((ba, _)), Some((bb, _))) => (ba, bb),
        _ => return 0,
    };
    let jh = w.pw.insert_impulse_joint(ba, bb, data);
    let slot = match w.joint_free.pop() {
        Some(s) => s,
        None => {
            w.joints.push(JointSlot { joint: None, generation: 0 });
            (w.joints.len() - 1) as u32
        }
    };
    let s = &mut w.joints[slot as usize];
    s.generation = s.generation.wrapping_add(1).max(1);
    s.joint = Some(jh);
    pack(slot, s.generation)
}

fn local_anchor(w: &World, body: u64, world_point: Vector) -> Option<Vector> {
    let (bh, _) = w.resolve(body)?;
    Some(w.pw.bodies.get(bh)?.position().inverse_transform_point(world_point))
}

/// Distance joint between world anchor points. `length <= 0` uses the current distance.
/// `frequency_hz <= 0` makes it rigid; otherwise it is a spring oscillating at that frequency with
/// the given damping ratio (1 = critical). Rapier's acceleration-based motor model makes this
/// independent of mass, matching the managed backend. Connected bodies do not collide.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_joint_create_distance(
    world: *mut World, a: u64, b: u64, ax: f32, ay: f32, bx: f32, by: f32, length: f32, frequency_hz: f32, damping_ratio: f32,
) -> u64 {
    ffi_guard(0, || {
        let w = world_mut!(world, 0);
        let (pa, pb) = (Vector::new(ax, ay), Vector::new(bx, by));
        let (la, lb) = match (local_anchor(w, a, pa), local_anchor(w, b, pb)) {
            (Some(la), Some(lb)) => (la, lb),
            _ => return 0,
        };
        let len = if length > 0.0 { length } else { (pb - pa).length().max(1e-4) };
        let data: GenericJoint = if frequency_hz > 0.0 {
            let omega = 2.0 * std::f32::consts::PI * frequency_hz;
            let stiffness = omega * omega;
            let damping = 2.0 * damping_ratio.max(0.0) * omega;
            SpringJointBuilder::new(len, stiffness, damping).local_anchor1(la).local_anchor2(lb).contacts_enabled(false).build().into()
        } else {
            let mut j = RopeJointBuilder::new(len).local_anchor1(la).local_anchor2(lb).contacts_enabled(false).build();
            j.data.set_limits(JointAxis::LinX, [len, len]);
            j.into()
        };
        add_joint(w, a, b, data)
    })
}

/// Revolute (pin) joint at a world anchor point. Connected bodies do not collide.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_joint_create_revolute(world: *mut World, a: u64, b: u64, x: f32, y: f32) -> u64 {
    ffi_guard(0, || {
        let w = world_mut!(world, 0);
        let p = Vector::new(x, y);
        let (la, lb) = match (local_anchor(w, a, p), local_anchor(w, b, p)) {
            (Some(la), Some(lb)) => (la, lb),
            _ => return 0,
        };
        let data: GenericJoint = RevoluteJointBuilder::new().local_anchor1(la).local_anchor2(lb).contacts_enabled(false).build().into();
        add_joint(w, a, b, data)
    })
}

#[no_mangle]
pub unsafe extern "C" fn blitz_physics_joint_destroy(world: *mut World, joint: u64) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        let (slot, gen) = unpack(joint);
        let s = match w.joints.get_mut(slot as usize) {
            Some(s) if s.generation == gen && s.joint.is_some() => s,
            _ => return ERR_HANDLE,
        };
        let jh = s.joint.take().unwrap();
        w.joint_free.push(slot);
        w.pw.remove_impulse_joint(jh);
        0
    })
}

// ------------------------------------------------------------------------------------------
// Queries
// ------------------------------------------------------------------------------------------

/// Builds a rapier query filter and runs `f` with it. The mask is tested one-way against the
/// collider's category bits (like Box2D query filters).
fn with_filter<R>(w: &World, filter: Option<&BnFilter>, f: impl FnOnce(QueryFilter) -> R) -> R {
    let flt = filter.copied().unwrap_or(BnFilter { exclude: 0, mask: u32::MAX, flags: 0 });
    let mask = flt.mask;
    let pred = move |_h: ColliderHandle, c: &Collider| (c.collision_groups().memberships.bits() & mask) != 0;
    let mut q = QueryFilter::default().predicate(&pred);
    if flt.flags & FILTER_ONLY_SENSORS != 0 {
        q = q.exclude_solids();
    } else if flt.flags & FILTER_INCLUDE_SENSORS == 0 {
        q = q.exclude_sensors();
    }
    if let Some((bh, _)) = w.resolve(flt.exclude) {
        q = q.exclude_rigid_body(bh);
    }
    f(q)
}

fn shape_pose(s: &BnShape, x: f32, y: f32, rot: f32) -> Option<(SharedShape, Pose)> {
    Some((build_shape(s)?, Pose::new(Vector::new(x, y), rot)))
}

/// Closest ray hit along `origin + t * translation`, t in [0,1]. Returns 1 on hit, 0 otherwise.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_raycast(
    world: *const World, ox: f32, oy: f32, tx: f32, ty: f32, filter: *const BnFilter, out: *mut BnHit,
) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_ref!(world, ERR_NULL);
        if out.is_null() {
            return ERR_NULL;
        }
        let ray = Ray::new(Vector::new(ox, oy), Vector::new(tx, ty));
        let hit = with_filter(w, filter.as_ref(), |q| w.pw.cast_ray_and_get_normal(&ray, 1.0, true, q));
        match hit {
            Some((ch, ri)) => {
                let p = ray.point_at(ri.time_of_impact);
                *out = BnHit { body: w.owner(ch), x: p.x, y: p.y, nx: ri.normal.x, ny: ri.normal.y, fraction: ri.time_of_impact, _pad: 0.0 };
                1
            }
            None => 0,
        }
    })
}

/// All ray hits sorted by fraction. Writes up to `capacity` hits; returns the number written.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_raycast_all(
    world: *mut World, ox: f32, oy: f32, tx: f32, ty: f32, filter: *const BnFilter, out: *mut BnHit, capacity: i32,
) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_mut!(world, ERR_NULL);
        if out.is_null() || capacity < 0 {
            return ERR_ARG;
        }
        let ray = Ray::new(Vector::new(ox, oy), Vector::new(tx, ty));
        let mut hits = std::mem::take(&mut w.scratch_hits);
        hits.clear();
        {
            let wr: &World = w;
            with_filter(wr, filter.as_ref(), |q| {
                for (ch, _co, ri) in wr.pw.intersect_ray(ray, 1.0, true, q) {
                    let p = ray.point_at(ri.time_of_impact);
                    hits.push(BnHit { body: wr.owner(ch), x: p.x, y: p.y, nx: ri.normal.x, ny: ri.normal.y, fraction: ri.time_of_impact, _pad: 0.0 });
                }
            });
        }
        hits.sort_by(|a, b| a.fraction.total_cmp(&b.fraction).then(a.body.cmp(&b.body)));
        let n = hits.len().min(capacity as usize);
        std::slice::from_raw_parts_mut(out, n).copy_from_slice(&hits[..n]);
        w.scratch_hits = hits;
        n as i32
    })
}

/// Sweeps `shape` from (x,y,rot) along `translation`. Initial overlaps are ignored when the
/// motion separates the shapes (so a character resting on the floor can move sideways).
/// Returns 1 on hit (fraction in [0,1]), 0 otherwise.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_shapecast(
    world: *const World, shape: *const BnShape, x: f32, y: f32, rot: f32, tx: f32, ty: f32, filter: *const BnFilter, out: *mut BnHit,
) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_ref!(world, ERR_NULL);
        if out.is_null() {
            return ERR_NULL;
        }
        let (sh, pose) = match shape.as_ref().and_then(|s| shape_pose(s, x, y, rot)) {
            Some(v) => v,
            None => return ERR_ARG,
        };
        let opts = ShapeCastOptions {
            max_time_of_impact: 1.0,
            target_distance: 0.0,
            stop_at_penetration: false,
            compute_impact_geometry_on_penetration: true,
        };
        let hit = with_filter(w, filter.as_ref(), |q| w.pw.cast_shape(&pose, Vector::new(tx, ty), sh.as_ref(), opts, q));
        match hit {
            Some((ch, h)) => {
                *out = BnHit { body: w.owner(ch), x: h.witness1.x, y: h.witness1.y, nx: h.normal1.x, ny: h.normal1.y, fraction: h.time_of_impact, _pad: 0.0 };
                1
            }
            None => 0,
        }
    })
}

/// Bodies whose shape overlaps `shape` at (x,y,rot). Writes up to `capacity` handles.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_overlap_shape(
    world: *const World, shape: *const BnShape, x: f32, y: f32, rot: f32, filter: *const BnFilter, out: *mut u64, capacity: i32,
) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_ref!(world, ERR_NULL);
        if out.is_null() || capacity < 0 {
            return ERR_ARG;
        }
        let (sh, pose) = match shape.as_ref().and_then(|s| shape_pose(s, x, y, rot)) {
            Some(v) => v,
            None => return ERR_ARG,
        };
        let dst = std::slice::from_raw_parts_mut(out, capacity as usize);
        let mut n = 0usize;
        with_filter(w, filter.as_ref(), |q| {
            for (ch, _) in w.pw.intersect_shape(pose, sh.as_ref(), q) {
                if n >= dst.len() {
                    break;
                }
                dst[n] = w.owner(ch);
                n += 1;
            }
        });
        n as i32
    })
}

/// Bodies whose (tight) AABB overlaps [min,max].
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_overlap_aabb(
    world: *const World, min_x: f32, min_y: f32, max_x: f32, max_y: f32, filter: *const BnFilter, out: *mut u64, capacity: i32,
) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_ref!(world, ERR_NULL);
        if out.is_null() || capacity < 0 {
            return ERR_ARG;
        }
        let q_aabb = parry::bounding_volume::Aabb::new(Vector::new(min_x, min_y), Vector::new(max_x, max_y));
        let dst = std::slice::from_raw_parts_mut(out, capacity as usize);
        let mut n = 0usize;
        with_filter(w, filter.as_ref(), |q| {
            for (ch, co) in w.pw.intersect_aabb_conservative(q_aabb, q) {
                if n >= dst.len() {
                    break;
                }
                if co.compute_aabb().intersects(&q_aabb) {
                    dst[n] = w.owner(ch);
                    n += 1;
                }
            }
        });
        n as i32
    })
}

/// Penetration query: for every body overlapping `shape` at (x,y,rot) writes the push-out
/// normal and depth. Used by kinematic character controllers to depenetrate.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_collide_shape(
    world: *const World, shape: *const BnShape, x: f32, y: f32, rot: f32, filter: *const BnFilter, out: *mut BnContact, capacity: i32,
) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_ref!(world, ERR_NULL);
        if out.is_null() || capacity < 0 {
            return ERR_ARG;
        }
        let (sh, pose) = match shape.as_ref().and_then(|s| shape_pose(s, x, y, rot)) {
            Some(v) => v,
            None => return ERR_ARG,
        };
        let dst = std::slice::from_raw_parts_mut(out, capacity as usize);
        let mut n = 0usize;
        with_filter(w, filter.as_ref(), |q| {
            for (ch, co) in w.pw.intersect_shape(pose, sh.as_ref(), q) {
                if n >= dst.len() {
                    break;
                }
                if let Ok(Some(c)) = parry::query::contact(co.position(), co.shape(), &pose, sh.as_ref(), 0.0) {
                    if c.dist < 0.0 {
                        dst[n] = BnContact { body: w.owner(ch), nx: c.normal1.x, ny: c.normal1.y, depth: -c.dist, x: c.point1.x, y: c.point1.y, _pad: 0.0 };
                        n += 1;
                    }
                }
            }
        });
        n as i32
    })
}

/// Debug helper: writes active contact points as (x, y, nx, ny) quadruples. Returns the count.
#[no_mangle]
pub unsafe extern "C" fn blitz_physics_read_contact_points(world: *const World, out: *mut f32, capacity: i32) -> i32 {
    ffi_guard(ERR_PANIC, || {
        let w = world_ref!(world, ERR_NULL);
        if out.is_null() || capacity < 0 {
            return ERR_ARG;
        }
        let dst = std::slice::from_raw_parts_mut(out, capacity as usize * 4);
        let mut n = 0usize;
        'outer: for pair in w.pw.narrow_phase.contact_pairs() {
            if !pair.has_any_active_contact() {
                continue;
            }
            let c1 = match w.pw.colliders.get(pair.collider1) {
                Some(c) => c,
                None => continue,
            };
            for m in pair.manifolds() {
                let normal = m.data.normal;
                for p in &m.points {
                    if p.dist > 0.0 {
                        continue;
                    }
                    if n >= capacity as usize {
                        break 'outer;
                    }
                    let wp = c1.position().transform_point(p.local_p1);
                    dst[n * 4] = wp.x;
                    dst[n * 4 + 1] = wp.y;
                    dst[n * 4 + 2] = normal.x;
                    dst[n * 4 + 3] = normal.y;
                    n += 1;
                }
            }
        }
        n as i32
    })
}
