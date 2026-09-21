"""Generate DisplayCore's production icon assets from the transparent logo source."""

from __future__ import annotations

import argparse
from pathlib import Path

from PIL import Image, IcoImagePlugin


SIZES = (16, 24, 32, 48, 64, 128, 256)
MASTER_SIZE = 1024
MARK_COVERAGE = 0.90
ALPHA_CLEANUP_THRESHOLD = 8


def resize(source: Image.Image, size: int) -> Image.Image:
    return source.resize((size, size), Image.Resampling.LANCZOS)


def normalize_transparent_mark(source: Image.Image) -> Image.Image:
    """Remove near-transparent extraction noise and fill the canvas consistently."""
    alpha = source.getchannel("A")
    cleaned_alpha = alpha.point(
        lambda value: 0 if value < ALPHA_CLEANUP_THRESHOLD else value
    )
    source.putalpha(cleaned_alpha)

    bounds = cleaned_alpha.getbbox()
    if bounds is None:
        raise ValueError("The transparent icon source does not contain a visible mark.")

    mark = source.crop(bounds)
    target_extent = round(MASTER_SIZE * MARK_COVERAGE)
    scale = min(target_extent / mark.width, target_extent / mark.height)
    rendered_size = (
        max(1, round(mark.width * scale)),
        max(1, round(mark.height * scale)),
    )
    mark = mark.resize(rendered_size, Image.Resampling.LANCZOS)

    canvas = Image.new("RGBA", (MASTER_SIZE, MASTER_SIZE), (0, 0, 0, 0))
    position = (
        (MASTER_SIZE - mark.width) // 2,
        (MASTER_SIZE - mark.height) // 2,
    )
    canvas.alpha_composite(mark, position)
    return canvas


def generate(reference_path: Path, output_directory: Path) -> None:
    output_directory.mkdir(parents=True, exist_ok=True)
    with Image.open(reference_path) as image:
        image.load()
        if image.width != image.height:
            raise ValueError(f"The approved icon reference must be square, got {image.size}.")
        source = image.convert("RGBA")

    master = normalize_transparent_mark(source)
    master_path = output_directory / "displaycore-icon-master.png"
    master.save(master_path, format="PNG", optimize=True)

    for size in reversed(SIZES):
        resize(master, size).save(
            output_directory / f"displaycore-icon-{size}.png",
            format="PNG",
            optimize=True,
        )

    ico_path = output_directory / "displaycore.ico"
    master.save(ico_path, format="ICO", sizes=[(size, size) for size in SIZES])

    with Image.open(master_path) as generated_master:
        if generated_master.size != (MASTER_SIZE, MASTER_SIZE):
            raise RuntimeError("Generated master icon has an unexpected size.")
    with ico_path.open("rb") as ico_stream:
        embedded = IcoImagePlugin.IcoFile(ico_stream).sizes()
        expected = {(size, size) for size in SIZES}
        if embedded != expected:
            raise RuntimeError(f"ICO sizes differ: expected {sorted(expected)}, got {sorted(embedded)}.")


def main() -> None:
    repository = Path(__file__).resolve().parents[1]
    default_directory = repository / "src" / "DisplayCore.App" / "Assets" / "Icon"
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--reference",
        type=Path,
        default=default_directory / "displaycore-icon-transparent-source.png",
        help="Transparent square logo source PNG.",
    )
    parser.add_argument(
        "--output-directory",
        type=Path,
        default=default_directory,
        help="Directory for generated PNG and ICO assets.",
    )
    arguments = parser.parse_args()
    generate(arguments.reference.resolve(), arguments.output_directory.resolve())


if __name__ == "__main__":
    main()
