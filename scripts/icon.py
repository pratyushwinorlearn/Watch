from pathlib import Path
from PIL import Image, ImageDraw

root = Path(__file__).resolve().parents[1]
target = root / "src" / "Watch.Desktop" / "Assets" / "Watch.ico"
target.parent.mkdir(parents=True, exist_ok=True)
canvas = Image.new("RGBA", (256, 256))
draw = ImageDraw.Draw(canvas)
draw.rounded_rectangle((5, 5, 251, 251), radius=55, fill="#101010")
upper = [(48, 128), (72, 104), (104, 85), (128, 80), (153, 86), (184, 105), (208, 128)]
lower = [(208, 128), (184, 152), (153, 171), (128, 176), (104, 170), (72, 152), (48, 128)]
draw.polygon(upper + lower, fill="#FFFFFF")
draw.polygon([(66, 128), (87, 110), (110, 97), (128, 94), (146, 98), (170, 110),
              (190, 128), (170, 145), (146, 159), (128, 162), (110, 158), (87, 145)], fill="#101010")
draw.ellipse((112, 112, 144, 144), fill="#FFFFFF")
canvas.save(target, sizes=[(16,16), (24,24), (32,32), (48,48), (64,64), (128,128), (256,256)])

