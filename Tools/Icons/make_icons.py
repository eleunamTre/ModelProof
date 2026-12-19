# Icone della barra di ModelProof, nello stile di quelle di PointDeviation (linee sottili grigio scuro, riempimenti
# chiari piatti, un solo accento blu). Genera SVG e PNG; con --install copia i PNG 16/32 in Resources.
# Serve rsvg-convert.   python3 make_icons.py [--install]
import os, subprocess, sys, math

HERE = os.path.dirname(os.path.abspath(__file__))
SVG = os.path.join(HERE, "svg"); PNG = os.path.join(HERE, "png")
RES = os.path.join(HERE, "..", "..", "Resources")

K = "#4D4D4D"        # linee
F = "#FFFFFF"        # riempimento chiaro
G = "#E3E3E3"        # riempimento grigio
G2 = "#C8C8C8"       # faccia in ombra
B = "#2E75B6"        # accento blu (Revit)
BL = "#BDD7EE"       # blu chiaro
O = "#E8833A"        # punti della nuvola
R_, G_, V_ = "#D9534F", "#5CB85C", "#2E75B6"   # assi
A = f'stroke="{K}" stroke-width="1" stroke-linejoin="round" stroke-linecap="round"'

def svg(body):
    return f'<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32" shape-rendering="geometricPrecision">{body}</svg>'

def P(pts): return " ".join(f"{x},{y}" for x, y in pts)

def poly(pts, fill=F, extra=""): return f'<polygon points="{P(pts)}" fill="{fill}" {A} {extra}/>'

def rect(x, y, w, h, fill=F, rx=0, extra=""): return f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="{rx}" fill="{fill}" {A} {extra}/>'

def ln(x1, y1, x2, y2, col=K, w=1, dash=None):
    d = f' stroke-dasharray="{dash}"' if dash else ""
    return f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{col}" stroke-width="{w}" stroke-linecap="round"{d}/>'

def box(cx, cy, w, h, top=F, left=G, right=G2):
    q = w / 2.0
    return (poly([(cx - w, cy - h - q), (cx, cy - h), (cx, cy), (cx - w, cy - q)], left)
            + poly([(cx + w, cy - h - q), (cx, cy - h), (cx, cy), (cx + w, cy - q)], right)
            + poly([(cx, cy - h - 2 * q), (cx + w, cy - h - q), (cx, cy - h), (cx - w, cy - h - q)], top))

def check(x, y): return f'<circle cx="{x}" cy="{y}" r="5" fill="{B}"/><polyline points="{x-2.5},{y} {x-0.7},{y+2} {x+2.6},{y-2}" fill="none" stroke="white" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/>'

def gear(cx, cy, r, teeth=8):
    pp = []
    for i in range(teeth * 2):
        a = math.pi * i / teeth; rr = r if i % 2 == 0 else r * 0.8
        for d in (-0.22, 0.22):
            pp.append(f"{cx + rr * math.cos(a + d * math.pi / teeth * 2):.2f},{cy + rr * math.sin(a + d * math.pi / teeth * 2):.2f}")
    return f'<polygon points="{" ".join(pp)}" fill="{G}" {A}/><circle cx="{cx}" cy="{cy}" r="{r*0.38}" fill="{F}" {A}/>'

ICONS = {}
RED, ORG, GRN, YEL, LB = "#D9534F", "#F0AD4E", "#5CB85C", "#F2CF4A", "#5B9BD5"
GR = "#9A9A9A"          # righe di testo

def sheet(x, y, w, h): return rect(x + 0.5, y + 0.5, w, h, F)
def rows(x1, x2, ys, col=GR): return "".join(ln(x1, y, x2, y, col, 1.6) for y in ys)
def fill(x, y, w, h, c): return rect(x + 0.5, y + 0.5, w, h, c)

# -------------------------------------------------------------- Verifica
ICONS["check"] = svg(box(14, 28, 11, 12, F, BL, "#9DC3E6") + check(25, 24))
ICONS["results"] = svg(sheet(5, 3, 21, 25)
    + "".join(f'<circle cx="10.5" cy="{y}" r="2.2" fill="{c}"/>' + ln(15, y, 22, y, GR, 1.6) for y, c in [(9, GRN), (16, RED), (23, ORG)]))
ICONS["config"] = svg(sheet(4, 3, 19, 25) + rows(8, 19, (9, 14, 19))
    + gear(23, 23, 7.5, 8))
# -------------------------------------------------------------- Strumenti
ICONS["checklistnotes"] = svg(sheet(4, 3, 20, 25)
    + "".join(rect(7.5, y, 4, 4, F) + ln(15, y + 2, 20, y + 2, GR, 1.6) for y in (7.5, 14.5, 21.5))
    + f'<polyline points="8.2,9.5 9.4,10.8 11.6,8" fill="none" stroke="{B}" stroke-width="1.4"/>'
    + poly([(17, 25), (26, 12), (30, 15), (21, 28), (16.5, 29.5)], ORG) + ln(17, 25, 21, 28))
ICONS["pick"] = svg(box(12, 24, 9, 10, F, G, G2)
    + ln(23.5, 23.5, 29, 29, K, 3) + f'<circle cx="19.5" cy="19.5" r="6.5" fill="{BL}" stroke="{K}" stroke-width="1.4"/>'
    + f'<circle cx="19.5" cy="19.5" r="2" fill="{B}"/>')
ICONS["schedule"] = svg(sheet(3, 5, 25, 21) + fill(3, 5, 25, 5, BL)
    + "".join(ln(3.5, y, 28.5, y) for y in (15.5, 20.5)) + ln(12.5, 10.5, 12.5, 26.5) + ln(20.5, 10.5, 20.5, 26.5))
# -------------------------------------------------------------- Geometria
ICONS["levels"] = svg("".join(poly([(3, y), (16, y - 5), (29, y), (16, y + 5)], c) for y, c in [(24, RED), (19, YEL), (14, GRN), (9, LB)]))
ICONS["levelresults"] = svg("".join(fill(3, y, 10, 5, c) for y, c in [(4, LB), (11, GRN), (18, YEL), (25, RED)][:3]) + fill(3, 25, 10, 4, RED)
    + sheet(16, 4, 13, 25) + rows(19, 26, (10, 16, 22)))
ICONS["wallcontact"] = svg(fill(3, 3, 25, 5, G) + fill(3, 24, 25, 5, G) + fill(12, 12, 7, 12, BL)
    + ln(15.5, 9, 15.5, 11.5, RED, 3))
ICONS["walljoins"] = svg(fill(4, 3, 7, 25, G) + fill(15, 13, 14, 7, BL)
    + ln(12.5, 16.5, 14.5, 16.5, RED, 3))
# muro con un'apertura tagliata da un vuoto (contorno tratteggiato rosso)
ICONS["voids"] = svg(fill(3, 5, 26, 22, G) + rect(10.5, 10.5, 11, 12, F, extra='stroke-dasharray="2.2,1.6"')
    + f'<rect x="10.5" y="10.5" width="11" height="12" fill="none" stroke="{RED}" stroke-width="1.6" stroke-dasharray="2.4,1.8"/>')
ICONS["perimeter"] = svg(rect(4.5, 4.5, 23, 23, G) + rect(8.5, 8.5, 15, 15, F)
    + f'<polyline points="27.5,16 27.5,27.5 16,27.5" fill="none" stroke="{RED}" stroke-width="3" stroke-linejoin="round"/>')
ICONS["geooptions"] = svg(fill(3, 4, 21, 21, G)
    + "".join(ln(3.5, y, 24.5, y) for y in (9.5, 14.5, 19.5))
    + "".join(ln(x, y, x, y + 5) for y, xs in [(4.5, (13.5,)), (9.5, (8.5, 18.5)), (14.5, (13.5,)), (19.5, (8.5,))] for x in xs)
    + gear(23, 23, 7.5, 8))
# -------------------------------------------------------------- Colori
# cubo con la ruota dei colori
def wheel(cx, cy, r, n=8):
    # ruota dei colori classica: spicchi dal rosso al viola
    cols = ["#E53935", "#FB8C00", "#FDD835", "#7CB342", "#26A69A", "#1E88E5", "#5E35B1", "#C2185B"][:n]
    out = ""
    for k in range(n):
        a1 = -math.pi / 2 + 2 * math.pi * k / n; a2 = a1 + 2 * math.pi / n
        out += (f'<path d="M{cx},{cy} L{cx + r * math.cos(a1):.2f},{cy + r * math.sin(a1):.2f} '
                f'A{r},{r} 0 0,1 {cx + r * math.cos(a2):.2f},{cy + r * math.sin(a2):.2f} Z" fill="{cols[k]}"/>')
    return out + f'<circle cx="{cx}" cy="{cy}" r="{r}" fill="none" stroke="{K}" stroke-width="1"/>'

ICONS["colors"] = svg(box(13, 27, 10, 11, F, G, G2) + f'<circle cx="23.5" cy="22.5" r="8" fill="{F}"/>' + wheel(23.5, 22.5, 7))
# interruttore dei colori: acceso = cubo nel colore, spento = cubo grigio con il pallino del colore
ICONS["colorson"] = svg(box(16, 28, 11, 12, "#F2A7A4", "#E62828", "#AD1E1E"))
ICONS["colorsoff"] = svg(box(16, 28, 11, 12, F, G, G2) + '<circle cx="25" cy="24" r="5.5" fill="#E62828" stroke="white" stroke-width="1.5"/>')
# -------------------------------------------------------------- Impostazioni
ICONS["settings"] = svg(gear(16, 16, 13, 9))
ICONS["log"] = svg(poly([(6.5, 3.5), (19.5, 3.5), (25.5, 9.5), (25.5, 28.5), (6.5, 28.5)], F)
    + poly([(19.5, 3.5), (19.5, 9.5), (25.5, 9.5)], G) + rows(10, 22, (14, 19, 24)))

def main():
    os.makedirs(SVG, exist_ok=True); os.makedirs(PNG, exist_ok=True)
    for name, s in ICONS.items():
        p = os.path.join(SVG, name + ".svg")
        open(p, "w", encoding="utf-8").write(s)
        for size in (16, 32, 96):
            subprocess.run(["rsvg-convert", "-w", str(size), "-h", str(size), "-o", os.path.join(PNG, f"{name}{size}.png"), p], check=True)
    if "--install" in sys.argv:
        import shutil
        for name in ICONS:
            for size in (16, 32):
                shutil.copy(os.path.join(PNG, f"{name}{size}.png"), os.path.join(RES, f"{name}{size}.png"))
    print(len(ICONS), "icone")

if __name__ == "__main__":
    main()
