// Blitz.Net Blazor host — canvas presentation, frame loop, input and Web Audio.
// Made by Gravicode Studios, led by Kang Fadhil.
const views = new Map();

// Called from .NET through [JSImport] with a MemoryView over the framebuffer (no serialization).
export function blit(id, pixels, width, height) {
    const v = views.get(id);
    if (!v) return;
    if (!v.image || v.image.width !== width || v.image.height !== height) {
        v.canvas.width = width;
        v.canvas.height = height;
        v.image = v.ctx.createImageData(width, height);
        v.bytes = new Uint8Array(v.image.data.buffer); // MemoryView.copyTo needs a Uint8Array, not Uint8ClampedArray
    }
    pixels.copyTo(v.bytes);
    v.ctx.putImageData(v.image, 0, 0);
}

export function start(id, canvas, dotnet, fitMode, autofocus) {
    const ctx = canvas.getContext('2d', { alpha: false, desynchronized: true });
    const v = { canvas, ctx, dotnet, image: null, running: true, last: 0, raf: 0, audio: null, cleanup: [] };
    views.set(id, v);

    const frame = (t) => {
        if (!v.running) return;
        const dt = v.last ? (t - v.last) : 16.67;
        v.last = t;
        try { dotnet.invokeMethod('OnFrame', dt); } catch (e) { console.error(e); v.running = false; return; }
        v.raf = requestAnimationFrame(frame);
    };
    v.raf = requestAnimationFrame(frame);

    const toFb = (e) => {
        const r = canvas.getBoundingClientRect();
        const fit = fitMode;
        let x = (e.clientX - r.left) / r.width, y = (e.clientY - r.top) / r.height;
        if (fit) {
            // object-fit: contain letterboxing
            const s = Math.min(r.width / canvas.width, r.height / canvas.height);
            const w = canvas.width * s, h = canvas.height * s;
            x = (e.clientX - r.left - (r.width - w) / 2) / w;
            y = (e.clientY - r.top - (r.height - h) / 2) / h;
        }
        return [x * canvas.width, y * canvas.height];
    };
    const on = (target, type, fn, opts) => { target.addEventListener(type, fn, opts); v.cleanup.push(() => target.removeEventListener(type, fn, opts)); };

    on(canvas, 'keydown', e => { dotnet.invokeMethod('OnKey', e.code, true); if (!e.ctrlKey && !e.metaKey) e.preventDefault(); if (e.key.length === 1) dotnet.invokeMethod('OnText', e.key); });
    on(canvas, 'keyup', e => { dotnet.invokeMethod('OnKey', e.code, false); e.preventDefault(); });
    on(canvas, 'pointermove', e => { const [x, y] = toFb(e); dotnet.invokeMethod('OnPointer', x, y, -1, false); });
    on(canvas, 'pointerdown', e => { canvas.focus(); canvas.setPointerCapture(e.pointerId); const [x, y] = toFb(e); dotnet.invokeMethod('OnPointer', x, y, e.button, true); e.preventDefault(); resumeAudio(v); });
    on(canvas, 'pointerup', e => { const [x, y] = toFb(e); dotnet.invokeMethod('OnPointer', x, y, e.button, false); });
    on(canvas, 'wheel', e => { dotnet.invokeMethod('OnWheel', -Math.sign(e.deltaY)); e.preventDefault(); }, { passive: false });
    on(canvas, 'blur', () => dotnet.invokeMethod('OnBlur'));
    on(canvas, 'contextmenu', e => e.preventDefault());
    if (autofocus) canvas.focus();
}

export function stop(id) {
    const v = views.get(id);
    if (!v) return;
    v.running = false;
    cancelAnimationFrame(v.raf);
    v.cleanup.forEach(f => f());
    if (v.audio) { try { v.audio.node.disconnect(); v.audio.ctx.close(); } catch { } }
    views.delete(id);
}

export function setRunning(id, running) {
    const v = views.get(id);
    if (!v || v.running === running) return;
    v.running = running;
    v.last = 0;
    if (running) {
        const frame = (t) => {
            if (!v.running) return;
            const dt = v.last ? (t - v.last) : 16.67; v.last = t;
            v.dotnet.invokeMethod('OnFrame', dt);
            v.raf = requestAnimationFrame(frame);
        };
        v.raf = requestAnimationFrame(frame);
    }
}

// ---------------------------------------------------------------- Web Audio
// A ScriptProcessor pulls interleaved stereo float samples from the .NET mixer.
export function startAudio(id, sampleRate, bufferFrames) {
    const v = views.get(id);
    if (!v || v.audio) return;
    const ctx = new AudioContext({ sampleRate });
    const node = ctx.createScriptProcessor(bufferFrames, 0, 2);
    node.onaudioprocess = (e) => {
        const l = e.outputBuffer.getChannelData(0), r = e.outputBuffer.getChannelData(1);
        v.audio.pending = { l, r };
        v.dotnet.invokeMethod('OnAudio', l.length);
        v.audio.pending = null;
    };
    node.connect(ctx.destination);
    v.audio = { ctx, node, pending: null };
}

// Called from .NET during OnAudio with interleaved samples.
export function writeAudio(id, samples) {
    const v = views.get(id);
    const p = v?.audio?.pending;
    if (!p) return;
    const bytes = samples.slice();
    const data = new Float32Array(bytes.buffer, bytes.byteOffset, bytes.byteLength >> 2);
    const n = p.l.length;
    for (let i = 0; i < n; i++) { p.l[i] = data[i * 2]; p.r[i] = data[i * 2 + 1]; }
}

function resumeAudio(v) { if (v.audio && v.audio.ctx.state !== 'running') v.audio.ctx.resume(); }
