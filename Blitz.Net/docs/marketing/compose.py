"""Composes Blitz.Net marketing visuals from rodin key art + real product screenshots + brand fonts."""
import os, sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont

# This file lives in docs/marketing; the repository root is two levels up.
REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
OUT = os.path.join(REPO, 'docs', 'marketing', 'images')
ART = os.path.join(REPO, 'docs', 'marketing', 'art')
SHOTS = os.path.join(REPO, 'docs', 'images')
FONTS = os.path.join(REPO, 'samples', 'Blitz.Net.Gallery.Blazor', 'wwwroot', 'fonts')
os.makedirs(OUT, exist_ok=True)

INK = (22, 19, 46); PANEL = (34, 30, 68); LINE = (58, 52, 104)
AMBER = (255, 196, 0); CYAN = (94, 230, 208); TEXT = (236, 234, 247); MUTED = (156, 151, 196)

def font(name, size):
    return ImageFont.truetype(os.path.join(FONTS, name), size)

DISPLAY = lambda s: font('ChakraPetch-Bold.ttf', s)
DISPLAY_SB = lambda s: font('ChakraPetch-SemiBold.ttf', s)
MONO = lambda s: font('JetBrainsMono-Bold.ttf', s)
MONO_R = lambda s: font('JetBrainsMono-Regular.ttf', s)

def body(size, weight=500):
    f = font('Inter.ttf', size)
    try:
        f.set_variation_by_axes([weight])
    except Exception:
        pass
    return f

ICON = Image.open(os.path.join(REPO, 'assets', 'icon', 'icon-1024.png')).convert('RGBA')

def cover(img, w, h, anchor=(0.5, 0.5)):
    img = img.convert('RGBA')
    s = max(w / img.width, h / img.height)
    img = img.resize((round(img.width * s), round(img.height * s)), Image.LANCZOS)
    x = round((img.width - w) * anchor[0]); y = round((img.height - h) * anchor[1])
    return img.crop((x, y, x + w, y + h))

def gradient(w, h, stops, horizontal=True):
    """stops: list of (pos 0..1, (r,g,b,a))."""
    g = Image.new('RGBA', (w, h))
    px = g.load()
    n = w if horizontal else h
    cols = []
    for i in range(n):
        t = i / max(1, n - 1)
        for k in range(len(stops) - 1):
            p0, c0 = stops[k]; p1, c1 = stops[k + 1]
            if p0 <= t <= p1:
                u = 0 if p1 == p0 else (t - p0) / (p1 - p0)
                cols.append(tuple(round(c0[j] + (c1[j] - c0[j]) * u) for j in range(4)))
                break
        else:
            cols.append(stops[-1][1])
    d = ImageDraw.Draw(g)
    for i, c in enumerate(cols):
        if horizontal: d.line([(i, 0), (i, h)], fill=c)
        else: d.line([(0, i), (w, i)], fill=c)
    return g

def rounded(img, r):
    m = Image.new('L', img.size, 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, img.width - 1, img.height - 1], r, fill=255)
    out = img.convert('RGBA'); out.putalpha(m)
    return out

def paste_shot(base, shot_path, box, radius=14, border=LINE, glow=None):
    """Pastes a screenshot fitted into box (x,y,w,h) with a shadow, border and optional glow."""
    x, y, w, h = box
    shot = Image.open(shot_path).convert('RGBA')
    s = min(w / shot.width, h / shot.height)
    shot = shot.resize((round(shot.width * s), round(shot.height * s)), Image.LANCZOS)
    x += (w - shot.width) // 2; y += (h - shot.height) // 2
    sh = Image.new('RGBA', base.size, (0, 0, 0, 0))
    d = ImageDraw.Draw(sh)
    d.rounded_rectangle([x + 10, y + 18, x + shot.width + 10, y + shot.height + 18], radius, fill=(0, 0, 0, 150))
    if glow:
        d.rounded_rectangle([x - 6, y - 6, x + shot.width + 6, y + shot.height + 6], radius + 6, fill=glow + (90,))
    sh = sh.filter(ImageFilter.GaussianBlur(18))
    base.alpha_composite(sh)
    base.alpha_composite(rounded(shot, radius), (x, y))
    ImageDraw.Draw(base).rounded_rectangle([x, y, x + shot.width - 1, y + shot.height - 1], radius, outline=border, width=2)
    return (x, y, shot.width, shot.height)

def wrap(draw, text, f, max_w):
    words, lines, cur = text.split(), [], ''
    for wd in words:
        t = (cur + ' ' + wd).strip()
        if draw.textlength(t, font=f) <= max_w: cur = t
        else: lines.append(cur); cur = wd
    if cur: lines.append(cur)
    return lines

def text_block(draw, xy, text, f, fill, max_w, spacing=1.18):
    x, y = xy
    for line in wrap(draw, text, f, max_w):
        draw.text((x, y), line, font=f, fill=fill)
        y += round(f.size * spacing)
    return y

def wordmark(base, x, y, size):
    """Icon + BLITZ.NET wordmark. Returns right edge."""
    ic = ICON.resize((size, size), Image.LANCZOS)
    base.alpha_composite(ic, (x, y))
    d = ImageDraw.Draw(base)
    f = DISPLAY(round(size * 0.62))
    ty = y + (size - f.size) // 2 - round(size * 0.06)
    d.text((x + size + round(size * 0.28), ty), 'BLITZ.NET', font=f, fill=TEXT)
    return x + size + round(size * 0.28) + d.textlength('BLITZ.NET', font=f)

def pill(draw, x, y, label, f, fg=INK, bg=AMBER, pad=(14, 7)):
    w = draw.textlength(label, font=f)
    draw.rounded_rectangle([x, y, x + w + pad[0] * 2, y + f.size + pad[1] * 2], (f.size + pad[1] * 2) // 2, fill=bg)
    draw.text((x + pad[0], y + pad[1] - 2), label, font=f, fill=fg)
    return x + w + pad[0] * 2

def chip(draw, x, y, label, f):
    w = draw.textlength(label, font=f)
    draw.rounded_rectangle([x, y, x + w + 28, y + f.size + 16], 10, outline=LINE, width=2, fill=(34, 30, 68, 200))
    draw.text((x + 14, y + 6), label, font=f, fill=TEXT)
    return x + w + 28

CREDIT = {
    'en': 'Made by Gravicode Studios, led by Kang Fadhil',
    'id': 'Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil',
}
TAGLINE = {
    'en': 'Modern 2D Game Engine for .NET, Supercharged by Rust',
    'id': 'Game engine 2D modern untuk .NET, ditenagai Rust',
}

# ---------------------------------------------------------------- launch banner 1600x900
def launch_banner(lang):
    W, H = 1600, 900
    base = cover(Image.open(os.path.join(ART, 'keyart-hero.jpg')), W, H, (0.5, 0.4))
    base.alpha_composite(gradient(W, H, [(0, (22, 19, 46, 245)), (0.38, (22, 19, 46, 200)), (0.62, (22, 19, 46, 40)), (1, (22, 19, 46, 0))]))
    base.alpha_composite(gradient(W, H, [(0, (0, 0, 0, 0)), (0.75, (0, 0, 0, 0)), (1, (22, 19, 46, 230))], horizontal=False))
    d = ImageDraw.Draw(base)
    wordmark(base, 90, 90, 84)
    pill(d, 92, 226, 'v1.0' if lang == 'en' else 'v1.0', MONO(24))
    d.text((190, 230), 'NOW ON NUGET' if lang == 'en' else 'SUDAH DI NUGET', font=MONO(22), fill=CYAN)
    y = text_block(d, (90, 300), TAGLINE[lang], DISPLAY(76), TEXT, 820, 1.08)
    sub = ('Full editor, CPU or wgpu GPU rendering, 2D global illumination, visual scripting, mods, AI tools and mobile, in one open-source engine.'
           if lang == 'en' else
           'Editor lengkap, rendering CPU atau GPU wgpu, global illumination 2D, visual scripting, mod, tool AI, dan mobile dalam satu engine open source.')
    y = text_block(d, (92, y + 24), sub, body(30, 450), MUTED, 760, 1.35)
    x = 92
    for c in ['.NET 10', 'Native AOT', 'Rust', 'MIT']:
        x = chip(d, x, y + 30, c, MONO(22)) + 12
    d.text((92, H - 70), CREDIT[lang], font=body(24, 500), fill=MUTED)
    d.text((W - 92 - d.textlength('github.com/DotNetVibeCoderz/Vibe_Graphics', font=MONO_R(22)), H - 68), 'github.com/DotNetVibeCoderz/Vibe_Graphics', font=MONO_R(22), fill=CYAN)
    base.convert('RGB').save(os.path.join(OUT, f'launch-banner-{lang}.jpg'), quality=92)

# ---------------------------------------------------------------- open-graph card 1200x630
def og_card(lang):
    W, H = 1200, 630
    base = cover(Image.open(os.path.join(ART, 'background-abstract.jpg')), W, H)
    d = ImageDraw.Draw(base)
    wordmark(base, 64, 58, 60)
    y = text_block(d, (64, 160), TAGLINE[lang], DISPLAY(50), TEXT, 470, 1.08)
    items = (['Avalonia editor + plugin SDK', 'CPU or wgpu GPU backend', 'Desktop, web, Android, iOS', 'Visual scripting, mods, AI']
             if lang == 'en' else
             ['Editor Avalonia + SDK plugin', 'Backend CPU atau GPU wgpu', 'Desktop, web, Android, iOS', 'Visual scripting, mod, AI'])
    y += 22
    for it in items:
        d.rectangle([66, y + 12, 74, y + 20], fill=AMBER)
        d.text((90, y), it, font=body(24, 500), fill=TEXT)
        y += 40
    d.text((64, H - 56), CREDIT[lang], font=body(18, 500), fill=MUTED)
    paste_shot(base, os.path.join(SHOTS, 'editor-main.png'), (560, 90, 590, 450), 12, LINE, CYAN)
    base.convert('RGB').save(os.path.join(OUT, f'og-card-{lang}.jpg'), quality=92)

# ---------------------------------------------------------------- square post 1080x1080
def square(lang):
    W = H = 1080
    base = cover(Image.open(os.path.join(ART, 'keyart-square.jpg')), W, H)
    base.alpha_composite(gradient(W, H, [(0, (0, 0, 0, 0)), (0.58, (0, 0, 0, 0)), (0.78, (22, 19, 46, 235)), (1, (22, 19, 46, 255))], horizontal=False))
    d = ImageDraw.Draw(base)
    wordmark(base, 70, 760, 70)
    text_block(d, (72, 860), TAGLINE[lang], DISPLAY_SB(44), TEXT, 940, 1.1)
    d.text((72, 990), CREDIT[lang], font=body(24, 500), fill=MUTED)
    pill(d, W - 70 - 110, 776, 'v1.0', MONO(30))
    base.convert('RGB').save(os.path.join(OUT, f'square-{lang}.jpg'), quality=92)

# ---------------------------------------------------------------- feature carousel cards 1080x1080
FEATURES = [
    ('editor', 'editor-main.png', 'EDITOR',
     ('A real editor, built on the engine', 'Docking panels, gizmos, undo/redo, prefabs, play mode, profiler and a frame debugger.'),
     ('Editor sungguhan, dibangun di atas engine', 'Panel docking, gizmo, undo/redo, prefab, play mode, profiler, dan frame debugger.')),
    ('gpu', 'gallery-gi.png', 'GPU + GI',
     ('CPU or GPU, same game code', 'Optional wgpu backend in Rust with HDR, GPU lighting, WGSL materials and radiance-cascades GI.'),
     ('CPU atau GPU, kode game sama', 'Backend wgpu opsional di Rust dengan HDR, pencahayaan GPU, material WGSL, dan GI radiance cascades.')),
    ('vscript', 'editor-visualscript.png', 'VISUAL SCRIPTING',
     ('Blueprints that compile to C#', 'Debug graphs live with breakpoints, then ship them interpreted or compiled for Native AOT.'),
     ('Blueprint yang dikompilasi ke C#', 'Debug graph langsung dengan breakpoint, lalu kirim sebagai interpreter atau hasil kompilasi untuk Native AOT.')),
    ('shadergraph', 'editor-shadergraph.png', 'SHADER GRAPH',
     ('Design shaders as node graphs', 'Sixty nodes, a live CPU preview and clean generated WGSL.'),
     ('Desain shader sebagai node graph', 'Enam puluh node, pratinjau CPU langsung, dan WGSL hasil generate yang rapi.')),
    ('mobile', 'mobile-android-platformer.png', 'MOBILE',
     ('From desktop to phone', 'Android and iOS hosts with virtual joysticks, buttons, gestures and a blitz-mobile template.'),
     ('Dari desktop ke ponsel', 'Host Android dan iOS dengan joystick virtual, tombol, gestur, dan template blitz-mobile.')),
    ('tilemap', 'editor-tilemap.png', 'WORLD BUILDING',
     ('Paint worlds, not tiles', 'Terrain brushes with automatic edges, plus Tiled, Aseprite, Spine and DragonBones importers.'),
     ('Lukis dunia, bukan tile satu per satu', 'Brush terrain dengan tepi otomatis, plus importer Tiled, Aseprite, Spine, dan DragonBones.')),
]

def feature_card(lang, idx, key, shot, eyebrow, en, idt):
    W = H = 1080
    base = cover(Image.open(os.path.join(ART, 'background-abstract.jpg')), W, H)
    d = ImageDraw.Draw(base)
    title, desc = en if lang == 'en' else idt
    d.text((72, 70), f'{idx:02d}/{len(FEATURES):02d}', font=MONO(24), fill=MUTED)
    d.text((72, 120), eyebrow, font=MONO(28), fill=AMBER)
    y = text_block(d, (72, 168), title, DISPLAY(60), TEXT, 936, 1.08)
    y = text_block(d, (74, y + 14), desc, body(30, 450), MUTED, 920, 1.35)
    base.alpha_composite(gradient(W, H, [(0, (0, 0, 0, 0)), (0.82, (0, 0, 0, 0)), (1, (22, 19, 46, 235))], horizontal=False))
    top = y + 40
    paste_shot(base, os.path.join(SHOTS, shot), (72, top, 936, H - 150 - top), 14, LINE, CYAN)
    d = ImageDraw.Draw(base)
    wordmark(base, 72, H - 92, 44)
    d.text((W - 72 - d.textlength(CREDIT[lang], font=body(20, 500)), H - 80), CREDIT[lang], font=body(20, 500), fill=MUTED)
    base.convert('RGB').save(os.path.join(OUT, f'feature-{idx:02d}-{key}-{lang}.jpg'), quality=92)

# ---------------------------------------------------------------- blog header 1600x700
def blog_header(lang):
    W, H = 1600, 700
    base = cover(Image.open(os.path.join(ART, 'keyart-workspace.jpg')), W, H, (0.5, 0.45))
    base.alpha_composite(gradient(W, H, [(0, (22, 19, 46, 0)), (0.55, (22, 19, 46, 60)), (1, (22, 19, 46, 235))], horizontal=False))
    d = ImageDraw.Draw(base)
    wordmark(base, 80, H - 200, 64)
    d.text((82, H - 112), 'Blitz.Net 1.0 is here' if lang == 'en' else 'Blitz.Net 1.0 telah hadir', font=DISPLAY(54), fill=TEXT)
    base.convert('RGB').save(os.path.join(OUT, f'blog-header-{lang}.jpg'), quality=92)

for lang in ('en', 'id'):
    launch_banner(lang); og_card(lang); square(lang); blog_header(lang)
    for i, f in enumerate(FEATURES, 1):
        feature_card(lang, i, *f)
print('ok', len(os.listdir(OUT)))
