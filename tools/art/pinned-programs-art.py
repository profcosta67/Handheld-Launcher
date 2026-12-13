"""Arte original dos programas fixos (Claude e Explorador de Arquivos) — sem logotipos nem nomes.
Gera grid 600x900, hero 1920x620, widegrid 920x430, logo 800x310 (transparente) e ícone 256x256.
"""
import math, os, sys
import cairocffi as cairo

OUT = sys.argv[1] if len(sys.argv) > 1 else "out"
os.makedirs(OUT, exist_ok=True)

def hexc(h, a=1.0):
    h = h.lstrip("#")
    return (int(h[0:2], 16) / 255, int(h[2:4], 16) / 255, int(h[4:6], 16) / 255, a)

def rrect(c, x, y, w, h, r):
    r = min(r, w / 2, h / 2)
    c.new_sub_path()
    c.arc(x + w - r, y + r, r, -math.pi / 2, 0)
    c.arc(x + w - r, y + h - r, r, 0, math.pi / 2)
    c.arc(x + r, y + h - r, r, math.pi / 2, math.pi)
    c.arc(x + r, y + r, r, math.pi, 3 * math.pi / 2)
    c.close_path()

def shadow(c, draw, dx, dy, blur_steps=6, alpha=0.10):
    for i in range(blur_steps, 0, -1):
        c.save(); c.translate(dx, dy + i * 1.5)
        draw(grow=i * 2.2, color=(0, 0, 0, alpha / blur_steps * 1.6))
        c.restore()

# ---------------------------------------------------------------- Claude: conversa
C_BG1, C_BG2 = "#1C1A36", "#3B2650"
C_GLOW = "#F3B26A"
C_CREAM = "#F6EEE2"
C_LILAC = "#B7A4EA"
C_INK = "#2A2342"

def claude_background(c, w, h):
    g = cairo.LinearGradient(0, 0, w * 0.3, h)
    g.add_color_stop_rgba(0, *hexc(C_BG1)); g.add_color_stop_rgba(1, *hexc(C_BG2))
    c.set_source(g); c.paint()
    r = max(w, h) * 0.75
    rg = cairo.RadialGradient(w * 0.18, h * 0.92, 0, w * 0.18, h * 0.92, r)
    rg.add_color_stop_rgba(0, *hexc(C_GLOW, 0.55)); rg.add_color_stop_rgba(0.45, *hexc(C_GLOW, 0.12)); rg.add_color_stop_rgba(1, *hexc(C_GLOW, 0))
    c.set_source(rg); c.paint()
    rg2 = cairo.RadialGradient(w * 0.9, h * 0.08, 0, w * 0.9, h * 0.08, r * 0.6)
    rg2.add_color_stop_rgba(0, *hexc(C_LILAC, 0.30)); rg2.add_color_stop_rgba(1, *hexc(C_LILAC, 0))
    c.set_source(rg2); c.paint()
    # pontinhos de luz
    import random
    rnd = random.Random(7)
    for _ in range(int(w * h / 9000)):
        x, y = rnd.random() * w, rnd.random() * h
        c.set_source_rgba(*hexc(C_CREAM, 0.10 + rnd.random() * 0.25))
        c.arc(x, y, 0.6 + rnd.random() * 1.6, 0, 2 * math.pi); c.fill()

def bubble(c, x, y, w, h, color, tail_left=True, grow=0, lines=3, line_color=None):
    r = h * 0.28
    c.save()
    rrect(c, x - grow, y - grow, w + 2 * grow, h + 2 * grow, r + grow)
    # rabinho
    if tail_left:
        c.move_to(x + w * 0.16, y + h - 1); c.line_to(x + w * 0.08 - grow, y + h + h * 0.30 + grow); c.line_to(x + w * 0.34, y + h - 1)
    else:
        c.move_to(x + w * 0.84, y + h - 1); c.line_to(x + w * 0.92 + grow, y + h + h * 0.30 + grow); c.line_to(x + w * 0.66, y + h - 1)
    c.close_path()
    c.set_source_rgba(*color); c.fill()
    if lines and line_color and grow == 0:
        lh = h * 0.11
        widths = [0.70, 0.52, 0.62][:lines]
        top = y + h / 2 - (lines * lh + (lines - 1) * lh * 1.1) / 2
        for i, f in enumerate(widths):
            rrect(c, x + w * 0.12, top + i * lh * 2.1, w * f, lh, lh / 2)
            c.set_source_rgba(*line_color); c.fill()
    c.restore()

def claude_emblem(c, cx, cy, s):
    """Duas falas sobrepostas e uma faísca simples: o símbolo das peças (original)."""
    bw, bh = s * 1.15, s * 0.62
    cy -= bh * 0.12
    # fala de trás (lilás)
    x2, y2 = cx - bw * 0.30, cy - bh * 0.95
    shadow(c, lambda grow, color: bubble(c, x2, y2, bw, bh, color, True, grow, 0), 0, s * 0.02)
    bubble(c, x2, y2, bw, bh, hexc(C_LILAC), True, 0, 2, hexc(C_INK, 0.28))
    # fala da frente (creme)
    x1, y1 = cx - bw * 0.70, cy - bh * 0.05
    shadow(c, lambda grow, color: bubble(c, x1, y1, bw, bh, color, False, grow, 0), 0, s * 0.03)
    bubble(c, x1, y1, bw, bh, hexc(C_CREAM), False, 0, 3, hexc(C_INK, 0.22))
    # faísca de 4 pontas (curva), em âmbar
    sx, sy, sr = cx + bw * 0.62, cy - bh * 1.05, s * 0.16
    c.save(); c.translate(sx, sy)
    c.move_to(0, -sr)
    for k in range(4):
        a = -math.pi / 2 + k * math.pi / 2
        a2 = a + math.pi / 2
        c.curve_to(math.cos(a) * sr * 0.18, math.sin(a) * sr * 0.18,
                   math.cos(a2) * sr * 0.18, math.sin(a2) * sr * 0.18,
                   math.cos(a2) * sr, math.sin(a2) * sr)
    c.close_path(); c.set_source_rgba(*hexc(C_GLOW)); c.fill()
    c.arc(sr * 0.9, sr * 0.75, sr * 0.14, 0, 2 * math.pi); c.set_source_rgba(*hexc(C_GLOW, 0.8)); c.fill()
    c.restore()

# ---------------------------------------------------------------- Explorador: pastas
E_BG1, E_BG2 = "#0E3D4A", "#17707C"
E_MINT, E_CORAL, E_SAND, E_SKY = "#8ED8C3", "#EF8A6A", "#F3E3C4", "#6FB7E6"
E_PAPER, E_INK = "#FFFFFF", "#18434D"

def explorer_background(c, w, h):
    g = cairo.LinearGradient(0, 0, w, h)
    g.add_color_stop_rgba(0, *hexc(E_BG1)); g.add_color_stop_rgba(1, *hexc(E_BG2))
    c.set_source(g); c.paint()
    # grade suave de "arquivos" ao fundo
    step = max(w, h) / 14
    c.set_line_width(max(1, step * 0.02))
    for i in range(-2, int(w / step) + 3):
        for j in range(-2, int(h / step) + 3):
            x, y = i * step + (j % 2) * step / 2, j * step
            rrect(c, x, y, step * 0.42, step * 0.30, step * 0.06)
            c.set_source_rgba(1, 1, 1, 0.035); c.fill()
    rg = cairo.RadialGradient(w * 0.75, h * 0.25, 0, w * 0.75, h * 0.25, max(w, h) * 0.7)
    rg.add_color_stop_rgba(0, *hexc(E_MINT, 0.28)); rg.add_color_stop_rgba(1, *hexc(E_MINT, 0))
    c.set_source(rg); c.paint()

def folder(c, x, y, w, h, color, tab_color, grow=0, papers=0):
    tab_w, tab_h, r = w * 0.38, h * 0.16, h * 0.10
    c.save()
    # aba
    rrect(c, x - grow, y - grow, tab_w + 2 * grow, tab_h * 2 + 2 * grow, r)
    c.set_source_rgba(*tab_color); c.fill()
    # papéis saindo
    if papers and grow == 0:
        for k in range(papers):
            px = x + w * (0.10 + k * 0.07); py = y + tab_h * (0.2 - k * 0.55)
            rrect(c, px, py, w * 0.78, h * 0.62, r * 0.6)
            c.set_source_rgba(*hexc(E_PAPER, 0.96 - k * 0.06)); c.fill()
            for li in range(3):
                rrect(c, px + w * 0.08, py + h * (0.10 + li * 0.09), w * (0.50 - li * 0.08), h * 0.035, h * 0.02)
                c.set_source_rgba(*hexc(E_INK, 0.22)); c.fill()
    # corpo
    rrect(c, x - grow, y + tab_h - grow, w + 2 * grow, h - tab_h + 2 * grow, r)
    c.set_source_rgba(*color); c.fill()
    if grow == 0:
        # dobra clara no topo do corpo
        c.rectangle(x + r * 0.6, y + tab_h + h * 0.06, w - r * 1.2, h * 0.025)
        c.set_source_rgba(1, 1, 1, 0.25); c.fill()
    c.restore()

def explorer_emblem(c, cx, cy, s):
    w, h = s * 1.25, s * 0.92
    specs = [(-0.42, -0.40, E_SKY, "#4F98C9", 0), (-0.24, -0.20, E_MINT, "#5DB69E", 0), (-0.06, 0.0, E_CORAL, "#D2694B", 2)]
    for ox, oy, col, tab, papers in specs:
        x, y = cx + ox * w - w * 0.36, cy + oy * h - h * 0.36
        shadow(c, lambda grow, color: folder(c, x, y, w, h, color, color, grow), 0, s * 0.02)
        folder(c, x, y, w, h, hexc(col), hexc(tab), 0, papers)
    # lupa pequena (procurar) — genérica
    lx, ly, lr = cx + w * 0.50, cy + h * 0.42, s * 0.17
    c.set_line_width(s * 0.055); c.set_line_cap(cairo.LINE_CAP_ROUND)
    c.arc(lx, ly, lr, 0, 2 * math.pi); c.set_source_rgba(*hexc(E_SAND)); c.stroke()
    c.move_to(lx + lr * 0.72, ly + lr * 0.72); c.line_to(lx + lr * 1.55, ly + lr * 1.55); c.stroke()

# ---------------------------------------------------------------- composição
SIZES = {"grid": (600, 900), "hero": (1920, 620), "widegrid": (920, 430), "logo": (800, 310), "icon": (256, 256)}

def render(name, bg, emblem, kind):
    w, h = SIZES[kind]
    surf = cairo.ImageSurface(cairo.FORMAT_ARGB32, w, h)
    c = cairo.Context(surf)
    c.set_antialias(cairo.ANTIALIAS_BEST)
    if kind == "logo":
        emblem(c, w * 0.5, h * 0.5, h * 0.44)
    elif kind == "icon":
        rrect(c, 0, 0, w, h, w * 0.22); c.clip()
        bg(c, w, h)
        emblem(c, w * 0.5, h * 0.52, w * 0.36)
    elif kind == "grid":
        bg(c, w, h)
        emblem(c, w * 0.5, h * 0.5, w * 0.44)
    elif kind == "hero":
        bg(c, w, h)
        emblem(c, w * 0.76, h * 0.52, h * 0.44)   # à direita: a esquerda fica livre para o título
    else:  # widegrid
        bg(c, w, h)
        emblem(c, w * 0.5, h * 0.52, h * 0.44)
    surf.write_to_png(os.path.join(OUT, f"{name}_{kind}.png"))

for kind in SIZES:
    render("claude", claude_background, claude_emblem, kind)
    render("explorer", explorer_background, explorer_emblem, kind)
print("ok")
