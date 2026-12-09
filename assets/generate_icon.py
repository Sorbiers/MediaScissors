"""Generate the Windows icon for MediaScissors with Pillow."""
from pathlib import Path

from PIL import Image, ImageDraw

SIZE = 1024
image = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((24, 24, 1000, 1000), radius=215, fill="#151e27", outline="#2c4550", width=18)
draw.rounded_rectangle((170, 245, 854, 778), radius=42, fill="#163d3c", outline="#50d7ba", width=20)
draw.line((88, 512, 936, 512), fill="#314b55", width=10)
bars = [(130, 78), (202, 165), (274, 245), (346, 140), (418, 310),
        (490, 220), (562, 365), (634, 215), (706, 285), (778, 150), (850, 90)]
for x, height in bars:
    draw.rounded_rectangle((x - 17, 512 - height // 2, x + 17, 512 + height // 2), radius=17, fill="#8ee7d3")
for x in (170, 854):
    draw.rounded_rectangle((x - 14, 440, x + 14, 584), radius=14, fill="#f3f9f7")
draw.rounded_rectangle((471, 816, 553, 864), radius=24, fill="#ffcb70")
image = image.resize((256, 256), Image.Resampling.LANCZOS)
folder = Path(__file__).resolve().parent
image.save(folder / "app_icon.png")
image.save(folder / "app_icon.ico", format="ICO", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
