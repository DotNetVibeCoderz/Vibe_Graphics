//! Grid A* over a caller-provided row-major byte cost grid.
//!
//! Semantics (shared with the managed `IGridPathfinder` contract):
//! * cost byte 0 = blocked, otherwise the cost of *entering* that cell;
//! * a straight step costs `cost(dest)`, a diagonal step `sqrt(2) * cost(dest)`;
//! * diagonal steps may not cut corners: both orthogonal neighbours must be walkable.
//!
//! Scratch arrays live in a thread-local and are reused, so a query allocates nothing once warm.

use crate::{ffi_guard, ERR_ARG, ERR_NULL, ERR_PANIC};
use std::cell::RefCell;
use std::cmp::Ordering;
use std::collections::BinaryHeap;

const SQRT2: f32 = std::f32::consts::SQRT_2;

#[derive(Copy, Clone)]
struct OpenNode {
    f: f32,
    h: f32,
    idx: u32,
}
impl PartialEq for OpenNode {
    fn eq(&self, o: &Self) -> bool {
        self.cmp(o) == Ordering::Equal
    }
}
impl Eq for OpenNode {}
impl PartialOrd for OpenNode {
    fn partial_cmp(&self, o: &Self) -> Option<Ordering> {
        Some(self.cmp(o))
    }
}
impl Ord for OpenNode {
    // BinaryHeap is a max-heap: invert so the smallest f (then smallest h, then index) pops first.
    // The full tie-break keeps results deterministic across platforms.
    fn cmp(&self, o: &Self) -> Ordering {
        o.f.total_cmp(&self.f)
            .then_with(|| o.h.total_cmp(&self.h))
            .then_with(|| o.idx.cmp(&self.idx))
    }
}

#[derive(Default)]
struct Scratch {
    g: Vec<f32>,
    parent: Vec<u32>,
    stamp: Vec<u32>,  // == epoch => g/parent valid for this query
    closed: Vec<u32>, // == epoch => closed for this query
    epoch: u32,
    heap: BinaryHeap<OpenNode>,
    path: Vec<u32>,
}

thread_local! {
    static SCRATCH: RefCell<Scratch> = RefCell::new(Scratch::default());
}

#[inline]
fn octile(dx: i32, dy: i32) -> f32 {
    let (ax, ay) = (dx.abs() as f32, dy.abs() as f32);
    let (mn, mx) = if ax < ay { (ax, ay) } else { (ay, ax) };
    (mx - mn) + mn * SQRT2
}

/// Finds a path from (sx,sy) to (gx,gy). `connectivity` is 4 or 8.
///
/// Writes the path, start and goal inclusive, as interleaved `x, y` int pairs into `out_xy`
/// (capacity `out_capacity` *cells*, i.e. `2 * out_capacity` ints) and the total path cost into
/// `out_cost` (may be null).
///
/// Returns the number of cells (> 0) on success, 0 when the goal is unreachable, `-(needed)`
/// when the buffer is too small (call again with at least `needed` cells), or an error. Errors
/// are `-1_000_000_000 + code` (code = `ERR_NULL`, `ERR_ARG`, `ERR_PANIC`) so they can never be
/// confused with a "buffer too small" answer.
///
/// # Safety
/// `costs` must point to `width * height` bytes; `out_xy` to `2 * out_capacity` ints.
#[no_mangle]
pub unsafe extern "C" fn blitz_astar_find_path(
    costs: *const u8,
    width: i32,
    height: i32,
    sx: i32,
    sy: i32,
    gx: i32,
    gy: i32,
    connectivity: i32,
    out_xy: *mut i32,
    out_capacity: i32,
    out_cost: *mut f32,
) -> i32 {
    const E_BASE: i32 = -1_000_000_000;
    ffi_guard(E_BASE + ERR_PANIC, || {
        if costs.is_null() {
            return E_BASE + ERR_NULL;
        }
        if width <= 0 || height <= 0 || out_capacity < 0 || (connectivity != 4 && connectivity != 8) {
            return E_BASE + ERR_ARG;
        }
        let (w, h) = (width as usize, height as usize);
        let n = match w.checked_mul(h) {
            Some(n) if n <= u32::MAX as usize - 1 => n,
            _ => return E_BASE + ERR_ARG,
        };
        let grid = std::slice::from_raw_parts(costs, n);
        let inb = |x: i32, y: i32| x >= 0 && y >= 0 && x < width && y < height;
        if !out_cost.is_null() {
            *out_cost = 0.0;
        }
        if !inb(sx, sy) || !inb(gx, gy) {
            return 0;
        }
        let start = sy as usize * w + sx as usize;
        let goal = gy as usize * w + gx as usize;
        if grid[start] == 0 || grid[goal] == 0 {
            return 0;
        }

        SCRATCH.with(|cell| {
            let mut s = cell.borrow_mut();
            let s = &mut *s;
            if s.g.len() < n {
                s.g.resize(n, 0.0);
                s.parent.resize(n, u32::MAX);
                s.stamp.resize(n, 0);
                s.closed.resize(n, 0);
            }
            s.epoch = s.epoch.wrapping_add(1);
            if s.epoch == 0 {
                // Wrapped: reset stamps so stale entries can never match.
                s.stamp.iter_mut().for_each(|v| *v = 0);
                s.closed.iter_mut().for_each(|v| *v = 0);
                s.epoch = 1;
            }
            let epoch = s.epoch;
            s.heap.clear();

            s.g[start] = 0.0;
            s.parent[start] = u32::MAX;
            s.stamp[start] = epoch;
            let h0 = if connectivity == 8 { octile(gx - sx, gy - sy) } else { ((gx - sx).abs() + (gy - sy).abs()) as f32 };
            s.heap.push(OpenNode { f: h0, h: h0, idx: start as u32 });

            const DIRS: [(i32, i32); 8] = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1)];
            let ndirs = if connectivity == 8 { 8 } else { 4 };
            let mut found = false;

            while let Some(cur) = s.heap.pop() {
                let ci = cur.idx as usize;
                if s.closed[ci] == epoch {
                    continue; // stale duplicate
                }
                s.closed[ci] = epoch;
                if ci == goal {
                    found = true;
                    break;
                }
                let cx = (ci % w) as i32;
                let cy = (ci / w) as i32;
                let cg = s.g[ci];
                for &(dx, dy) in DIRS.iter().take(ndirs) {
                    let nx = cx + dx;
                    let ny = cy + dy;
                    if !inb(nx, ny) {
                        continue;
                    }
                    let ni = ny as usize * w + nx as usize;
                    let c = grid[ni];
                    if c == 0 || s.closed[ni] == epoch {
                        continue;
                    }
                    let diagonal = dx != 0 && dy != 0;
                    if diagonal {
                        // No corner cutting.
                        if grid[cy as usize * w + nx as usize] == 0 || grid[ny as usize * w + cx as usize] == 0 {
                            continue;
                        }
                    }
                    let step = if diagonal { SQRT2 * c as f32 } else { c as f32 };
                    let ng = cg + step;
                    if s.stamp[ni] != epoch || ng < s.g[ni] {
                        s.stamp[ni] = epoch;
                        s.g[ni] = ng;
                        s.parent[ni] = ci as u32;
                        let hh = if connectivity == 8 { octile(gx - nx, gy - ny) } else { ((gx - nx).abs() + (gy - ny).abs()) as f32 };
                        s.heap.push(OpenNode { f: ng + hh, h: hh, idx: ni as u32 });
                    }
                }
            }

            if !found {
                return 0;
            }
            s.path.clear();
            let mut at = goal as u32;
            loop {
                s.path.push(at);
                if at as usize == start {
                    break;
                }
                at = s.parent[at as usize];
            }
            let len = s.path.len();
            if !out_cost.is_null() {
                *out_cost = s.g[goal];
            }
            if len > out_capacity as usize {
                return -(len as i32);
            }
            if out_xy.is_null() {
                return E_BASE + ERR_NULL;
            }
            let out = std::slice::from_raw_parts_mut(out_xy, len * 2);
            for (k, &idx) in s.path.iter().rev().enumerate() {
                out[k * 2] = (idx as usize % w) as i32;
                out[k * 2 + 1] = (idx as usize / w) as i32;
            }
            len as i32
        })
    })
}
