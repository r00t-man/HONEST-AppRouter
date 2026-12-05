"""Готовит ресурсы брендинга для HONEST AppRouter.

Источник: оригинальный логотип HONEST VPN (пчела + планета + неоновые кольца).
Ничего не перерисовывает в логотипе: только кадрирование и масштабирование.
Для малых размеров (16-64 px) рисуется упрощённый бейдж, т.к. полный логотип
в 16 px нечитаем.

Результат:
  assets/branding/honest-logo-full.png  - полный логотип для «О программе»
  assets/branding/honest-logo-mark.png  - компактный знак без текста
  assets/icons/app.ico                  - иконка приложения
  assets/icons/tray-<state>.ico         - иконки трея (5 состояний)
"""

from pathlib import Path
import io

from PIL import Image, ImageDraw

ROOT = Path(r"C:\Users\William\honest-approuter")
SRC = Path(
    r"C:\Users\William\AppData\Roaming\local-development-cache\harness\attachments\v1\objects\97"
    r"\974755408b20f00a2fe5a0c7f5c9857a5821cb7b1515931e71f227f200dec74a"
)

BRANDING = ROOT / "assets" / "branding"
ICONS = ROOT / "assets" / "icons"
BRANDING.mkdir(parents=True, exist_ok=True)
ICONS.mkdir(parents=True, exist_ok=True)

logo = Image.open(SRC).convert("RGBA")
print("source:", logo.size)

bbox = logo.getbbox()
if bbox:
    logo = logo.crop(bbox)
print("cropped:", logo.size)

full = logo.copy()
full.thumbnail((1024, 1024), Image.LANCZOS)
full.save(BRANDING / "honest-logo-full.png")
print("full:", full.size)

w, h = logo.size
mark = logo.crop((0, 0, int(w * 0.58), h))
mb = mark.getbbox()
if mb:
    mark = mark.crop(mb)
mark.thumbnail((512, 512), Image.LANCZOS)
mark.save(BRANDING / "honest-logo-mark.png")
print("mark:", mark.size)

STATES = {
    "stopped": (154, 147, 168),
    "ready": (139, 108, 255),
    "active": (69, 203, 232),
    "warning": (255, 162, 76),
    "error": (255, 107, 122),
}
DOTS = {"stopped": "none", "ready": "none", "active": "solid", "warning": "ring", "error": "solid"}
PLATE = (22, 18, 31)
SIZES = [16, 20, 24, 32, 48, 64, 128, 256]
SUPERSAMPLE = 8


def draw_badge(size: int, color, dot: str = "none") -> Image.Image:
    """Упрощённый знак: пчела (тело с полосками + крылья + голова) на тёмной плашке."""
    s = size * SUPERSAMPLE
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    d.rounded_rectangle(
        [0, 0, s - 1, s - 1],
        radius=int(s * 0.25),
        fill=PLATE,
        outline=(255, 255, 255, 40),
        width=max(1, SUPERSAMPLE),
    )

    # --- Крылья (за телом) ---
    for box in (
        (0.44, 0.20, 0.68, 0.44),
        (0.60, 0.16, 0.80, 0.38),
    ):
        d.ellipse(
            [int(box[0] * s), int(box[1] * s), int(box[2] * s), int(box[3] * s)],
            fill=(*color, 105),
        )

    # --- Тело пчелы с полосками ---
    body_box = (int(0.16 * s), int(0.40 * s), int(0.84 * s), int(0.74 * s))
    body = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    bd = ImageDraw.Draw(body)
    bd.ellipse(body_box, fill=(*color, 255))

    for cx in (0.44, 0.57, 0.70):
        x = int(cx * s)
        bd.rectangle(
            [x, body_box[1] - 2, x + int(0.048 * s), body_box[3] + 2],
            fill=PLATE,
        )

    body_mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(body_mask).ellipse(body_box, fill=255)
    img.paste(body, (0, 0), body_mask)

    # --- Жало ---
    d.polygon(
        [
            (int(0.83 * s), int(0.555 * s)),
            (int(0.92 * s), int(0.585 * s)),
            (int(0.83 * s), int(0.615 * s)),
        ],
        fill=(*color, 255),
    )

    # --- Голова и усики ---
    head = (int(0.09 * s), int(0.455 * s), int(0.235 * s), int(0.625 * s))
    d.ellipse(head, fill=(*color, 255))

    antenna_w = max(SUPERSAMPLE, int(s * 0.018))
    d.line(
        [(int(0.14 * s), int(0.46 * s)), (int(0.19 * s), int(0.35 * s))],
        fill=(*color, 255),
        width=antenna_w,
    )
    d.line(
        [(int(0.20 * s), int(0.455 * s)), (int(0.29 * s), int(0.36 * s))],
        fill=(*color, 255),
        width=antenna_w,
    )
    d.ellipse(
        [int(0.17 * s), int(0.325 * s), int(0.21 * s), int(0.365 * s)],
        fill=(*color, 255),
    )
    d.ellipse(
        [int(0.27 * s), int(0.335 * s), int(0.31 * s), int(0.375 * s)],
        fill=(*color, 255),
    )

    # --- Индикатор состояния ---
    if dot in ("solid", "ring"):
        r = int(s * 0.115)
        cx, cy = int(s * 0.795), int(s * 0.205)
        if dot == "solid":
            d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=color)
        else:
            d.ellipse(
                [cx - r, cy - r, cx + r, cy + r],
                outline=color,
                width=max(SUPERSAMPLE, int(s * 0.035)),
            )

    return img.resize((size, size), Image.LANCZOS)


def save_ico(frames, path: Path) -> None:
    """Пишет .ico вручную: каждая сторона — отдельный PNG-кадр.

    Pillow умеет только масштабировать один кадр, а нам нужны разные отрисовки
    для 16 и 256 px, поэтому контейнер собирается напрямую.
    """
    import struct

    payloads = []
    for frame in frames:
        buffer = io.BytesIO()
        frame.save(buffer, format="PNG", optimize=True)
        payloads.append((frame.size[0], frame.size[1], buffer.getvalue()))

    header = struct.pack("<HHH", 0, 1, len(payloads))
    offset = 6 + 16 * len(payloads)
    entries = b""
    blobs = b""

    for width, height, data in payloads:
        entries += struct.pack(
            "<BBBBHHII",
            0 if width >= 256 else width,
            0 if height >= 256 else height,
            0,
            0,
            1,
            32,
            len(data),
            offset,
        )
        offset += len(data)
        blobs += data

    path.write_bytes(header + entries + blobs)


for state, color in STATES.items():
    frames = [draw_badge(size, color, DOTS[state]) for size in SIZES]
    save_ico(frames, ICONS / f"tray-{state}.ico")
    draw_badge(64, color, DOTS[state]).save(ICONS / f"tray-{state}.png")
    print("tray:", state)

app_frames = [draw_badge(size, STATES["ready"], "none") for size in SIZES[:-1]]
app_frames.append(full.resize((256, 256), Image.LANCZOS))
save_ico(app_frames, ICONS / "app.ico")
print("app.ico:", (ICONS / "app.ico").stat().st_size, "bytes")
print("done")
