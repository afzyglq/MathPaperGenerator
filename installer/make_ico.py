# 从高清 PNG 生成多尺寸 ICO（256px 以 PNG 压缩保留完整分辨率）
from PIL import Image
import os

from pathlib import Path
from PIL import Image

root = Path(__file__).resolve().parent.parent
src = root / "数学试卷制作工具图标生成.png"
out = root / "installer" / "app_icon.ico"

img = Image.open(src).convert("RGBA")
print("源图:", img.size)

sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)]
img.save(out, format="ICO", sizes=sizes)
print("已生成:", out, os.path.getsize(out), "bytes")
