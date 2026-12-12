# Build ground truth locally. No sprites or model weights are checked in.
from pathlib import Path
from urllib.request import urlopen
from concurrent.futures import ThreadPoolExecutor
import hashlib

from PIL import Image
import numpy as np

ROOT = "https://raw.githubusercontent.com/wesnoth/wesnoth/1.18/data/core/images/units/"
FILES = {
    "drakes/burner": "76fcf2a11057d8a8fb5b1aae9d952452c94d683db41a711b43636db9e7bda105",
    "drakes/flare": "4aa9f75f9c67e3f6ee53d6764b39cc647753f48022dfc1c51f83e72aeefec8b3",
    "drakes/glider": "99d79dc00c49872d05a07c54f98231a95695eeabff199c750c3d0e9f0e83774c",
    "dwarves/gryphon-rider": "cccca43de79f6eb782ebaa814280922f3547746e7488f5fcf4d2643227cdea49",
    "dwarves/lord": "fdc502a8892939d3a84cfd78cf6b50f522734cfd8fd2838d0df0363f65b7a976",
    "elves-wood/archer": "9911a87311f764357165c7fddf72bec219ccc244664b8c68a7dfe450939a1aef",
    "elves-wood/druid": "88be6e19daa3d46368773d366defbc2a71c2a459218fd57dd5870c97893898a2",
    "elves-wood/high-lord": "6acc093a511822bff1f5bbe88c1a3d9afd43ae3e431ce8646fa555022217ca11",
    "elves-wood/shyde": "eb738e982c917fd6bf72ddac5efe5d02588e8ff67de9ea57982b44f7daddd728",
    "human-loyalists/royalguard": "5bea2d32c2fca61ff6bf525514d4e5bc4a98eb939eaa03ccd7de5b3d359fb744",
    "human-magi/arch-mage": "18e9c03768e635bffa6b5f9b3f19de6834913a04e91935e5ee51f2a90fb852e1",
    "human-magi/white-mage": "c2262a79333b8d01fb003ded02e64491c45cccb67e5b6399547f392ac4da2b13",
    "merfolk/triton": "82e9779b74fc5b9c57b95d56d015dbabd9f7df9d8545445143cec09a117ab054",
    "monsters/fire-dragon": "4c2faa45d94055f1619d74ccbca28138529e2e9c45fba83a9ba766f2bd9d7a6a",
    "monsters/yeti": "f14deeb232c11b5d75fbfb599420db6f03700f93dca8b1dfbfce75cc2f56f2a7",
    "orcs/grunt": "729d99a4338827c6223c27e62cc3f7567b8d6dfbfa7358756fd945e085d262ad",
    "orcs/warlord": "875e31836ad0a7b8a70dcfa4cbfc6ddd1b9372be6341eb05243da3f535e1918d",
    "trolls/warrior": "cd5bab36db37516674a5f36a92c7080f0bad4f37fbb789027ebdc8b09266e3c1",
    "undead-skeletal/deathknight": "24d0dd00161c4e3f75aa977cbb7a06fa959f8744175c8c5d8571db79c210e37e",
}


def fetch(name):
    path = Path("raw") / (name.replace("/", "_") + ".png")
    if path.exists():
        data = path.read_bytes()
    else:
        with urlopen(ROOT + name + ".png", timeout=45) as response:
            data = response.read()
    if hashlib.sha256(data).hexdigest() != FILES[name]:
        raise ValueError("Sprite checksum mismatch: " + name)
    path.write_bytes(data)
    return path


def make(im, name):
    w, h = im.size
    y, x = np.indices((h, w))
    t = x / w + y / h
    rng = np.random.default_rng(23)
    gradient = np.stack([80 + t * 65, 50 + t * 30, 220 - t * 45], 2)
    texture = 115 + 45 * np.sin(x * .13 + y * .15)[:, :, None] + rng.normal(0, 18, (h, w, 3))
    for kind, bg in [("plain", [35, 195, 130]), ("gradient", gradient),
                     ("texture", np.clip(texture, 0, 255)), ("alpha", None)]:
        result = im
        if bg is not None:
            rgb = np.broadcast_to(bg, (h, w, 3)).astype("uint8")
            result = Image.alpha_composite(Image.fromarray(rgb).convert("RGBA"), im)
        result.save(out / f"{name}-{kind}.png")
    (out / f"{name}.mask").write_bytes(im.getchannel("A").tobytes())


out = Path("cases")
out.mkdir(exist_ok=True)
Path("raw").mkdir(exist_ok=True)
units = []
with ThreadPoolExecutor(4) as pool:
    for i, path in enumerate(pool.map(fetch, FILES)):
        im = Image.open(path).convert("RGBA")
        im = im.crop(im.getbbox())
        im.thumbnail((80, 80), Image.Resampling.NEAREST)
        cell = Image.new("RGBA", (96, 96))
        cell.paste(im, ((96 - im.width) // 2, (96 - im.height) // 2))
        units.append(cell)
        make(cell, f"single{i:02d}")
for i in range(6):
    sheet = Image.new("RGBA", (384, 192))
    for j in range(8):
        sheet.paste(units[(i * 3 + j) % len(units)], (j % 4 * 96, j // 4 * 96))
    make(sheet, f"sheet{i}")
