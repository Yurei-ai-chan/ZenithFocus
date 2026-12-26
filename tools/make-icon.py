"""Draws the icon of the mod: make-icon.py. 40 x 40 dots, 2 pixels each in the game and 12 on the Workshop. Needs Pillow."""
import math, os
from PIL import Image
N = 40; C = 19.5
BAYER = [[0,8,2,10],[12,4,14,6],[3,11,1,9],[15,7,13,5]]
hx = lambda s: tuple(int(s[i:i+2],16) for i in (0,2,4))
R = lambda s: [hx(p) for p in s.split()]
BG   = R('120b22 1a1033 251646 33205c 452b75')
FLESH= R('2a0f1e 4a1628 742034 a2303c c94a45 e8745a')
BONE = R('4a3a4c 7d6670 b39c94 ddcbb0 f6ecd2 fffbe8')
IRIS = R('4a0610 8c0d18 d02a1c f2691f ffb03a ffe27a')
CYAN = R('0f5a6e 1aa3b8 5fe6ee d6ffff')
INK = hx('0a0614')
class Pic:
    def __init__(s): s.p = {}
    def set(s, x, y, c):
        if 0 <= x < N and 0 <= y < N: s.p[(x,y)] = c
    def get(s, x, y): return s.p.get((x,y))
def tone(ramp, v, x, y, d=0.8):
    i = v*(len(ramp)-1) + ((BAYER[y%4][x%4]+.5)/16-.5)*d + .5
    return ramp[max(0, min(len(ramp)-1, int(i)))]
def background(im, ramp, k=1.0):
    for y in range(N):
        for x in range(N):
            im.set(x, y, tone(ramp, max(0, 1-math.hypot(x-C, y-C)/25)*k, x, y))
def frame(im, light, dark=INK):
    for i in range(N):
        for a, b in ((i,0),(i,N-1),(0,i),(N-1,i)): im.set(a, b, dark)
        if 1 <= i <= N-2:
            for a, b in ((i,1),(1,i)): im.set(a, b, light[2])
            for a, b in ((i,N-2),(N-2,i)): im.set(a, b, light[1])
def paint(im, cells, outline=INK):
    if outline is not None:
        for (x, y) in cells:
            for dx, dy in ((1,0),(-1,0),(0,1),(0,-1)):
                if (x+dx, y+dy) not in cells: im.set(x+dx, y+dy, outline)
    for (x, y), c in cells.items(): im.set(x, y, c)
def sphere(cx, cy, r, ramp, power=1.0):
    out = {}
    for y in range(N):
        for x in range(N):
            dx, dy = (x-cx)/r, (y-cy)/r; q = dx*dx+dy*dy
            if q <= 1:
                l = max(0, (-dx*.5 - dy*.6 + math.sqrt(1-q)*.75))
                out[(x,y)] = tone(ramp, min(1, l**power), x, y)
    return out
def brackets(im, ramp, a=5, length=8, t=2):
    cells = {}
    for sx in (0,1):
        for sy in (0,1):
            for i in range(length):
                for j in range(t):
                    for (u, v) in ((a+i, a+j), (a+j, a+i)):
                        x = N-1-u if sx else u; y = N-1-v if sy else v
                        cells[(x,y)] = ramp[3] if j == 0 and i < length-2 else ramp[2]
    paint(im, cells)
def eye(cx, cy, r, iris, pr):
    c = {}
    for y in range(N):
        for x in range(N):
            d = math.hypot(x-cx, y-cy)
            if d <= r:
                v = 1-d/r*.75 + (y-cy)/r*.18
                c[(x,y)] = tone(iris, v, x, y, .7) if d < r-.6 else iris[0]
                if abs(x-cx) <= pr*(1-((y-cy)/(r*.86))**2 if abs(y-cy) < r*.86 else -1): c[(x,y)] = INK
    c[(int(cx-r*.45), int(cy-r*.5))] = hx('ffffff'); c[(int(cx-r*.45)+1, int(cy-r*.5))] = hx('ffffff')
    return c

def icon():  # a spiked eye between focus brackets
    im = Pic(); background(im, BG)
    cx = cy = C; sp = {}
    for k in range(10):
        a = math.radians(-90 + 36*k + 18)
        for s in range(0, 40):
            t = s/39; w = (1-t)*2.6
            for q in range(-6, 7):
                o = q/6*w; rr = 9 + t*6.2
                x = round(cx + math.cos(a)*rr - math.sin(a)*o); y = round(cy + math.sin(a)*rr + math.cos(a)*o)
                sp[(x,y)] = tone(BONE, .25+.65*t - (.25 if o*math.cos(a+.8) > 0 else 0), x, y, .4)
    paint(im, sp)
    ball = sphere(cx, cy, 11, FLESH); paint(im, ball)
    white = {}
    for (x,y) in ball:
        dx, dy = (x-cx), (y-cy-.5)
        top = -5.6 + max(0, 3.4-abs(dx)*.42); bot = 6.2 - (dx/8.6)**2*6
        if abs(dx) < 8.6 and top + (dx/8.6)**2*2.2 <= dy <= bot: white[(x,y)] = tone(BONE, .92-(abs(dx)/9)**2*.5, x, y, .5)
    paint(im, white)
    ir = {k:v for k, v in eye(cx, cy+.8, 5.2, IRIS, 1.4).items() if k in white}
    for k, v in ir.items(): im.set(*k, v)
    brackets(im, CYAN); frame(im, CYAN); return im

def image(im, scale):
    o = Image.new('RGB', (N, N))
    for (x,y), c in im.p.items(): o.putpixel((x,y), c)
    return o.resize((N*scale, N*scale), Image.NEAREST)
if __name__ == '__main__':
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'ZenithFocus')
    image(icon(), 2).save(os.path.join(out, 'icon.png')); image(icon(), 12).save(os.path.join(out, 'icon_workshop.png'))
