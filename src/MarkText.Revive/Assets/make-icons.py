"""Draws the icons of the application and of its documents, and packs them into .ico files.

Needs Pillow, Node.js and Playwright with Chromium. Run it only after a change of the drawings: the results are in the repository.
"""
import base64, io, json, os, struct, subprocess, sys
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
PAINT = '<linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#3ddc97"/><stop offset="1" stop-color="#0a8a66"/></linearGradient>'


def letter(second):
    """An M whose middle strokes are two young leaves."""
    return ('<g fill="#fff"><rect x="56" y="74" width="28" height="124" rx="14"/><rect x="172" y="74" width="28" height="124" rx="14"/><path d="M56 58C108 58 136 94 128 156C80 152 50 116 56 58Z"/></g>'
            f'<path d="M200 58C148 58 120 94 128 156C176 152 206 116 200 58Z" fill="{second}"/>')


def svg(body):
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256"><defs>{PAINT}</defs>{body}</svg>'


def app(is_small):
    # Small ones need a larger letter, and no edge around the ground.
    edge = 0 if is_small else 8
    ground = f'<rect x="{edge}" y="{edge}" width="{256 - 2 * edge}" height="{256 - 2 * edge}" rx="{56 if is_small else 58}" fill="url(#g)"/>'
    scale = 1.12 if is_small else 0.98
    return svg(f'{ground}<g transform="translate(128 124) scale({scale}) translate(-128 -124)">{letter("#fff" if is_small else "#c5f6de")}</g>')


def document(is_small):
    page = '<path d="M60 6H160L220 66V234a16 16 0 0 1 -16 16H52a16 16 0 0 1 -16 -16V22A16 16 0 0 1 52 6Z" fill="#fff" stroke="#b9c4c0" stroke-width="{}"/><path d="M160 6V50a16 16 0 0 0 16 16H220Z" fill="#dfe7e4" stroke="#b9c4c0" stroke-width="{}" stroke-linejoin="round"/>'.replace('{}', '12' if is_small else '5')
    lines = '' if is_small else '<g fill="#cfd8d5"><rect x="62" y="52" width="66" height="11" rx="5.5"/><rect x="62" y="78" width="88" height="11" rx="5.5"/></g>'
    x, y, size = (44, 88, 150) if is_small else (66, 106, 124)
    mark = f'<g transform="translate({x} {y}) scale({size / 256})"><rect width="256" height="256" rx="56" fill="url(#g)"/><g transform="translate(128 124) scale(1.08) translate(-128 -124)">{letter("#fff" if is_small else "#c5f6de")}</g></g>'
    return svg(page + lines + mark)


def draw(pictures):
    script = """const {chromium}=require('playwright');(async()=>{const all=JSON.parse(require('fs').readFileSync(0));const b=await chromium.launch();const p=await b.newPage();const out=[];
for(const [svg,size] of all){await p.setViewportSize({width:size,height:size});await p.setContent('<body style="margin:0">'+svg.replace('<svg','<svg style="display:block" width='+size+' height='+size));out.push((await p.screenshot({omitBackground:true})).toString('base64'))}
console.log(JSON.stringify(out));await b.close()})()"""
    result = subprocess.run(['node', '-e', script], input=json.dumps(pictures), capture_output=True, text=True, check=True).stdout
    return [Image.open(io.BytesIO(base64.b64decode(p))).convert('RGBA') for p in json.loads(result)]


def pack(frames):
    """Bitmaps for the small sizes, which every program reads, and PNG for the largest one."""
    entries, data = b'', b''
    for frame in frames:
        size = frame.width
        if size == 256:
            stream = io.BytesIO()
            frame.save(stream, 'PNG', optimize=True)
            image = stream.getvalue()
        else:
            row = (size + 31) // 32 * 4
            image = struct.pack('<IiiHHIIiiII', 40, size, 2 * size, 1, 32, 0, 0, 0, 0, 0, 0) + frame.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes('raw', 'BGRA') + bytes(row * size)
        entries += struct.pack('<BBBBHHII', size % 256, size % 256, 0, 0, 1, 32, len(image), 6 + 16 * len(frames) + len(data))
        data += image
    return struct.pack('<HHH', 0, 1, len(frames)) + entries + data


for name, make in (('icon', app), ('markdown', document)):
    frames = draw([(make(size < 32), size) for size in SIZES])
    with open(os.path.join(HERE, name + '.ico'), 'wb') as file:
        file.write(pack(frames))
    with open(os.path.join(HERE, name + '.svg'), 'w', newline='\n') as file:
        file.write(make(False) + '\n')
    if len(sys.argv) > 1:
        sheet = Image.new('RGBA', (sum(SIZES) + 12 * len(SIZES), 280), '#f3f3f3')
        x = 6
        for frame in frames:
            sheet.paste(frame, (x, 12), frame)
            x += frame.width + 12
        sheet.save(os.path.join(sys.argv[1], name + '.png'))
