
// ---- Blitz.Net material entry point ----
@fragment
fn fs_material(in: VsOut) -> @location(0) vec4<f32> {
    var m: MaterialInput;
    m.size = max(in.src.zw, vec2<f32>(1.0));
    m.local = in.local;
    m.uv = in.local / m.size;
    m.origin = in.src.xy;
    m.screen = in.pos.xy;
    m.color = in.color;
    m.texel = load_texel(in.local, in.src);
    m.time = globals.time;
    return finish(material(m), in.flags);
}
