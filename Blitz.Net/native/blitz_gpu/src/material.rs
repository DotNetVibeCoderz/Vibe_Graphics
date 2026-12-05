//! Custom WGSL materials.
//!
//! A material is assembled from `sprite.wgsl` + `material_prelude.wgsl` + the uniform block declared by the
//! managed side + the user's `fn material(input: MaterialInput) -> vec4<f32>` + the `fs_material` entry point.
//! The whole module is validated with naga on the CPU before it ever reaches the device, so mistakes come
//! back as readable messages with line numbers relative to the user's own source.

use std::collections::HashMap;

use crate::gpu::{material_pipeline_raw, Gpu, Material, Result};

const SPRITE: &str = include_str!("shaders/sprite.wgsl");
const PRELUDE: &str = include_str!("shaders/material_prelude.wgsl");
const ENTRY: &str = include_str!("shaders/material_entry.wgsl");

/// Builds the complete material module. Returns (source, line where the user code starts, 1-based).
pub fn assemble(params_decl: &str, user: &str) -> (String, usize) {
    let mut s = String::with_capacity(SPRITE.len() + PRELUDE.len() + params_decl.len() + user.len() + ENTRY.len() + 64);
    s.push_str(SPRITE);
    s.push('\n');
    s.push_str(PRELUDE);
    s.push('\n');
    s.push_str(params_decl);
    s.push('\n');
    let user_line = s.lines().count() + 1;
    s.push_str(user);
    s.push('\n');
    s.push_str(ENTRY);
    (s, user_line)
}

/// Validates a material with naga. Errors name the material and point at lines in the user's source.
pub fn validate(name: &str, params_decl: &str, user: &str) -> Result<String> {
    if !user.contains("fn material") {
        return Err(format!(
            "material '{name}': the source must define `fn material(input: MaterialInput) -> vec4<f32>`"
        ));
    }
    let (source, user_line) = assemble(params_decl, user);
    let user_lines = user.lines().count().max(1);
    let describe = |line: u32| -> String {
        let line = line as usize;
        if line >= user_line && line < user_line + user_lines {
            format!("line {} of the material source", line - user_line + 1)
        } else {
            format!("line {line} of the generated module (uniform declarations or prelude)")
        }
    };
    let module = naga::front::wgsl::parse_str(&source).map_err(|e| {
        let at = e
            .labels()
            .find(|(span, _)| span.is_defined() && span.to_range().is_some_and(|r| r.start > 0))
            .map(|(span, _)| span.location(&source))
            .or_else(|| e.location(&source))
            .map(|l| describe(l.line_number))
            .unwrap_or_else(|| "unknown location".into());
        format!("material '{name}': WGSL parse error at {at}: {}\n{}", e.message(), e.emit_to_string(&source))
    })?;
    naga::valid::Validator::new(naga::valid::ValidationFlags::all(), naga::valid::Capabilities::empty())
        .validate(&module)
        .map_err(|e| {
            let at = e
                .spans()
                .filter(|(span, _)| span.is_defined())
                .last()
                .map(|(span, _)| span.location(&source))
                .or_else(|| e.location(&source))
                .map(|l| describe(l.line_number))
                .unwrap_or_else(|| "unknown location".into());
            // The outer error is generic ("Function 'material' is invalid"); the cause chain says what is wrong.
            let mut cause = e.as_inner().to_string();
            let mut next: Option<&dyn std::error::Error> = std::error::Error::source(e.as_inner());
            while let Some(c) = next {
                cause.push_str(": ");
                cause.push_str(&c.to_string());
                next = c.source();
            }
            format!("material '{name}': WGSL validation error at {at}: {cause}\n{}", e.emit_to_string(&source))
        })?;
    // The entry point needs `material` with the documented signature; naga already checked the call.
    Ok(source)
}

impl Gpu {
    pub fn material_create(&mut self, name: &str, params_decl: &str, user: &str, param_slots: u32) -> Result<u32> {
        let source = validate(name, params_decl, user)?;
        let module = self.device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some(name),
            source: wgpu::ShaderSource::Wgsl(source.into()),
        });
        let slots = param_slots.max(1) as usize;
        let params = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("blitz.material.params"),
            size: (slots * 16) as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        self.check()?;
        let id = self.next_material;
        self.next_material += 1;
        self.materials.insert(
            id,
            Material {
                name: name.to_string(),
                module,
                pipelines: HashMap::new(),
                params,
                param_data: vec![0.0; slots * 4],
                params_dirty: true,
                textures: [0; 4],
                bind: None,
                bind_key: [(u32::MAX, 0); 4],
            },
        );
        Ok(id)
    }

    pub fn material_release(&mut self, id: u32) {
        self.materials.remove(&id);
    }

    pub fn material_set_params(&mut self, id: u32, values: &[f32]) -> Result<()> {
        let m = self.materials.get_mut(&id).ok_or("unknown material")?;
        let n = values.len().min(m.param_data.len());
        m.param_data[..n].copy_from_slice(&values[..n]);
        m.params_dirty = true;
        Ok(())
    }

    pub fn material_set_texture(&mut self, id: u32, slot: u32, texture: u32) -> Result<()> {
        let m = self.materials.get_mut(&id).ok_or("unknown material")?;
        if slot >= 4 {
            return Err("material texture slot must be 0..3".into());
        }
        m.textures[slot as usize] = texture;
        Ok(())
    }

    pub(crate) fn upload_material_params(&mut self) {
        for m in self.materials.values_mut() {
            if m.params_dirty {
                self.queue.write_buffer(&m.params, 0, bytemuck::cast_slice(&m.param_data));
                m.params_dirty = false;
            }
        }
    }

    pub(crate) fn material_pipeline(&mut self, id: u32, format: wgpu::TextureFormat, blend: u32) -> Result<wgpu::RenderPipeline> {
        let m = self.materials.get(&id).ok_or("unknown material")?;
        if let Some(p) = m.pipelines.get(&blend) {
            return Ok(p.clone());
        }
        let p = material_pipeline_raw(&self.device, &self.layouts, &m.module, format, blend);
        self.check().map_err(|e| format!("material '{}' failed to build: {e}", m.name))?;
        self.materials.get_mut(&id).unwrap().pipelines.insert(blend, p.clone());
        Ok(p)
    }

    pub(crate) fn material_bind(&mut self, id: u32) -> wgpu::BindGroup {
        let textures = self.materials[&id].textures;
        let mut key = [(0u32, 0u32); 4];
        for (i, t) in textures.iter().enumerate() {
            key[i] = (*t, self.texture_view_and_gen(*t).1);
        }
        let m = &self.materials[&id];
        if let (Some(bind), true) = (&m.bind, m.bind_key == key) {
            return bind.clone();
        }
        let views: Vec<wgpu::TextureView> = textures.iter().map(|t| self.texture_view_and_gen(*t).0.clone()).collect();
        let bind = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("blitz.material"),
            layout: &self.layouts.material,
            entries: &[
                wgpu::BindGroupEntry { binding: 0, resource: m.params.as_entire_binding() },
                wgpu::BindGroupEntry { binding: 1, resource: wgpu::BindingResource::TextureView(&views[0]) },
                wgpu::BindGroupEntry { binding: 2, resource: wgpu::BindingResource::TextureView(&views[1]) },
                wgpu::BindGroupEntry { binding: 3, resource: wgpu::BindingResource::TextureView(&views[2]) },
                wgpu::BindGroupEntry { binding: 4, resource: wgpu::BindingResource::TextureView(&views[3]) },
                wgpu::BindGroupEntry { binding: 5, resource: wgpu::BindingResource::Sampler(&self.repeat_sampler) },
            ],
        });
        let m = self.materials.get_mut(&id).unwrap();
        m.bind = Some(bind.clone());
        m.bind_key = key;
        bind
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const PARAMS: &str = "struct MaterialParams { @align(16) speed: f32, }\n@group(2) @binding(0) var<uniform> params: MaterialParams;";

    #[test]
    fn valid_material_passes() {
        let src = "fn material(input: MaterialInput) -> vec4<f32> {\n    let w = sin(input.uv.x * 10.0 + input.time * params.speed);\n    return vec4<f32>(w, w, 1.0, 1.0) * input.color;\n}";
        validate("ok", PARAMS, src).expect("should validate");
    }

    #[test]
    fn errors_point_at_user_lines() {
        let src = "fn material(input: MaterialInput) -> vec4<f32> {\n    return 1.0;\n}";
        let e = validate("bad", PARAMS, src).unwrap_err();
        assert!(e.contains("material 'bad'"), "{e}");
        assert!(e.contains("line 2 of the material source") || e.contains("line 1 of the material source"), "{e}");
    }

    #[test]
    fn missing_function_is_reported() {
        let e = validate("none", PARAMS, "fn other() {}").unwrap_err();
        assert!(e.contains("fn material"), "{e}");
    }

    #[test]
    fn syntax_error_is_reported() {
        let src = "fn material(input: MaterialInput) -> vec4<f32> {\n    let x = ;\n    return input.color;\n}";
        let e = validate("syntax", PARAMS, src).unwrap_err();
        assert!(e.contains("parse error") && e.contains("line 2 of the material source"), "{e}");
    }
}
