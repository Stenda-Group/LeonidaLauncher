# The README banner, in the launcher's own design (its home backdrop): sky, striped sun, neon grid, palms.
# Texts are outlines: GitHub shows the SVG as an image, without any font of ours.
#   py docs/banner.py <folder holding Manrope.ttf> docs/banner.svg
import sys
from fontTools.ttLib import TTFont
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.transformPen import TransformPen
from fontTools.varLib.instancer import instantiateVariableFont

fonts, out = sys.argv[1], sys.argv[2]
W, H = 1280, 400


def outline(font, text, size, spacing=0.0):
    """SVG path of the text, origin at the left end of the baseline; returns (d, width)."""
    glyphs, cmap = font.getGlyphSet(), font.getBestCmap()
    k = size / font['head'].unitsPerEm
    pen = SVGPathPen(glyphs)
    x = 0.0
    for i, c in enumerate(text):
        name = cmap[ord(c)]
        glyphs[name].draw(TransformPen(pen, (k, 0, 0, -k, x, 0)))
        x += glyphs[name].width * k + (spacing * size if i < len(text) - 1 else 0)
    return pen.getCommands(), x


bold = instantiateVariableFont(TTFont(fonts + '/Manrope.ttf'), {'wght': 800})
d_title, w_title = outline(bold, 'LEONIDA', 118, -0.02)
d_sub, w_sub = outline(bold, 'LAUNCHER', 25, 0.62)
d_kick, _ = outline(bold, 'GTA VI · PC PORTS', 13, 0.28)
d_ports, _ = outline(bold, 'LARPCITY   ·   VODKA   ·   CNF', 12, 0.2)

left, base = 84, 214          # the title's left edge and baseline
horizon, vx = 300, 775        # where the grid starts, and its vanishing point (under the sun)
sun_x, sun_y, sun_r = 775, 230, 150

# Sun stripes, wider towards the horizon as in the app (.sun's mask).
stripes = ''.join(f'<rect x="0" y="{sun_y - sun_r + 2 * sun_r * a:.0f}" width="{W}" height="{2 * sun_r * (b - a):.1f}"/>'
                  for a, b in [(.52, .55), (.63, .675), (.74, .80), (.85, .93)])

# The grid: lines fanning out from the vanishing point, and cross lines that slide towards the viewer, each one
# ending where the next one starts so the loop has no seam.
fan = ''.join(f'<path d="M{vx} {horizon} L{vx + i * 150} {H + 40}"/>' for i in range(-12, 13))
ys = [horizon + (H + 30 - horizon) * (i / 9) ** 2.2 for i in range(10)]
cross = ''.join(f'<path class="g g{i}" d="M0 {ys[i]:.1f} H{W}"/>' for i in range(9))
slide = ''.join(f'.g{i} {{ animation-name: g{i}; }} @keyframes g{i} {{ to {{ transform: translateY({ys[i + 1] - ys[i]:.1f}px); }} }}\n    '
                for i in range(9))

stars = ''.join(f'<circle cx="{x * W / 100:.0f}" cy="{y * H / 100:.0f}" r="{r}"/>' for x, y, r in
                [(8, 12, 1.2), (17, 30, 1), (27, 9, 1), (38, 22, 1.4), (47, 8, 1), (55, 33, 1), (66, 10, 1.3), (74, 26, 1),
                 (83, 8, 1), (90, 20, 1.4), (96, 36, 1), (4, 40, 1), (33, 42, 1), (60, 46, 1)])

# The app's palm (index.html), as a silhouette.
palm = ('<path d="M0 420 C6 330 10 250 30 170 L38 172 C24 252 22 332 22 420 Z"/>'
        '<path d="M32 172 C-10 130 -70 128 -112 158 C-66 146 -22 152 30 180 Z"/><path d="M32 172 C0 110 -46 84 -98 84 C-50 96 -14 126 28 178 Z"/>'
        '<path d="M34 172 C30 104 54 58 98 34 C64 72 50 118 40 178 Z"/><path d="M34 172 C76 120 128 110 172 132 C124 130 84 146 38 180 Z"/>'
        '<path d="M34 174 C84 158 130 172 158 208 C122 184 84 178 36 182 Z"/><path d="M32 174 C-14 166 -56 186 -78 226 C-46 196 -10 186 30 182 Z"/>')

svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" width="{W}" height="{H}" role="img" aria-label="Leonida Launcher">
  <!-- README banner: the backdrop of the launcher's home screen. Redrawn by docs/banner.py. -->
  <style>
    .stars {{ animation: twinkle 6s ease-in-out infinite alternate; }}
    @keyframes twinkle {{ from {{ opacity: .4; }} to {{ opacity: .95; }} }}
    .sun {{ transform-box: fill-box; transform-origin: 50% 100%; animation: sun 9s ease-in-out infinite alternate; }}
    @keyframes sun {{ to {{ transform: translateY(-5px) scale(1.03); }} }}
    .glow {{ animation: glow 7s ease-in-out infinite alternate; }}
    @keyframes glow {{ from {{ opacity: .55; }} to {{ opacity: 1; }} }}
    .g {{ animation: 1.6s linear infinite; }}
    {slide}.palm {{ transform-box: fill-box; transform-origin: 50% 100%; animation: sway 8s ease-in-out infinite alternate; }}
    .palm2 {{ animation-duration: 10s; animation-delay: -3s; }} .palm3 {{ animation-duration: 9s; animation-delay: -5s; }}
    @keyframes sway {{ from {{ transform: rotate(-1.2deg); }} to {{ transform: rotate(1.4deg); }} }}
    .shine {{ animation: shine 6s ease-in-out infinite; }}
    @keyframes shine {{ 0%, 55% {{ transform: translateX(-260px); }} 85%, 100% {{ transform: translateX({w_title + 260:.0f}px); }} }}
  </style>
  <defs>
    <linearGradient id="sky" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#0b0618"/><stop offset=".34" stop-color="#1c0b3a"/><stop offset=".58" stop-color="#5a1668"/>
      <stop offset=".76" stop-color="#c3355f"/><stop offset=".92" stop-color="#ff8a4c"/>
    </linearGradient>
    <linearGradient id="disc" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#ffe27a"/><stop offset=".38" stop-color="#ffa24d"/><stop offset=".78" stop-color="#ff4f93"/><stop offset="1" stop-color="#c02bd0"/>
    </linearGradient>
    <linearGradient id="sunset" x1="0" y1="0" x2="1" y2="0">
      <stop offset="0" stop-color="#ffb347"/><stop offset=".52" stop-color="#ff5f8f"/><stop offset="1" stop-color="#a24bff"/>
    </linearGradient>
    <linearGradient id="veil" x1="0" y1="0" x2="1" y2="0">
      <stop offset="0" stop-color="#0b0816" stop-opacity=".92"/><stop offset=".36" stop-color="#0b0816" stop-opacity=".5"/><stop offset=".56" stop-color="#0b0816" stop-opacity="0"/>
    </linearGradient>
    <linearGradient id="floor" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#fff" stop-opacity="0"/><stop offset=".3" stop-color="#fff"/></linearGradient>
    <linearGradient id="streak" x1="0" y1="0" x2="1" y2="0">
      <stop offset="0" stop-color="#fff" stop-opacity="0"/><stop offset=".5" stop-color="#fff" stop-opacity=".75"/><stop offset="1" stop-color="#fff" stop-opacity="0"/>
    </linearGradient>
    <radialGradient id="halo"><stop offset="0" stop-color="#ff6e8c" stop-opacity=".55"/><stop offset="1" stop-color="#ff6e8c" stop-opacity="0"/></radialGradient>
    <mask id="cut"><rect width="{W}" height="{H}" fill="#fff"/><g fill="#000">{stripes}</g></mask>
    <mask id="fade"><rect y="{horizon}" width="{W}" height="{H - horizon}" fill="url(#floor)"/></mask>
    <clipPath id="title"><path d="{d_title}"/></clipPath>
    <clipPath id="frame"><rect width="{W}" height="{H}" rx="18"/></clipPath>
    <g id="palm">{palm}</g>
  </defs>
  <g clip-path="url(#frame)">
    <rect width="{W}" height="{H}" fill="url(#sky)"/>
    <g class="stars" fill="#fff">{stars}</g>
    <circle class="glow" cx="{sun_x}" cy="{sun_y}" r="{sun_r * 1.7:.0f}" fill="url(#halo)"/>
    <g mask="url(#cut)"><circle class="sun" cx="{sun_x}" cy="{sun_y}" r="{sun_r}" fill="url(#disc)"/></g>
    <rect y="{horizon}" width="{W}" height="{H - horizon}" fill="#12061f"/>
    <g mask="url(#fade)" stroke="#ff4f93" stroke-opacity=".75" stroke-width="1.6" fill="none">{fan}{cross}</g>
    <g fill="#07040f">
      <g transform="translate(1080 -8) scale(1.02)"><use class="palm" href="#palm"/></g>
      <g transform="translate(1236 96) scale(-.74 .74)"><use class="palm palm2" href="#palm"/></g>
      <g transform="translate(1010 160) scale(.58)"><use class="palm palm3" href="#palm"/></g>
    </g>
    <rect width="{W}" height="{H}" fill="url(#veil)"/>
    <path d="{d_kick}" transform="translate({left + 4} {base - 118})" fill="#ffd166"/>
    <g transform="translate({left} {base}) skewX(-9)">
      <path d="{d_title}" fill="url(#sunset)"/>
      <g clip-path="url(#title)"><rect class="shine" x="0" y="-110" width="170" height="130" fill="url(#streak)" transform="skewX(-18)"/></g>
    </g>
    <path d="{d_sub}" transform="translate({left + 6} {base + 50})" fill="#f4effc"/>
    <rect x="{left + 6 + w_sub + 22:.0f}" y="{base + 39}" width="{w_title - w_sub - 40:.0f}" height="3" rx="1.5" fill="url(#sunset)"/>
    <path d="{d_ports}" transform="translate({left + 6} {base + 92})" fill="#a99fc0"/>
  </g>
</svg>
'''
open(out, 'w', encoding='utf-8', newline='\n').write(svg)
print(out, len(svg))
