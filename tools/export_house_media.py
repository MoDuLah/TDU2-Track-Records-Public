"""Extract the house photos and area art from a local TDU2 installation."""

import argparse
import io
import json
import math
import re
import struct
from collections import defaultdict
from pathlib import Path

from PIL import Image, ImageDraw

from export_vehicle_paints import GameAssets, decode_database

ROOT = Path(__file__).resolve().parents[1]
DATABASE = "euro/bnk/database"
FRONTEND = "euro/bnk/frontend"
ISLANDS = {"Ibiza": ("ibiza", (0, 1)), "Hawaii": ("hawai", (2, 3, 4, 5))}
AREA_BOXES = {
    0: (1547, 1037, 1627, 1095),
    1: (1461, 1037, 1541, 1095),
    2: (1967, 1035, 2047, 1095),
    3: (1882, 1035, 1963, 1095),
    4: (1798, 1035, 1879, 1095),
    5: (1717, 1026, 1797, 1095),
}
HOUSE_NAMES = {
    "EPH_L2B_4214": "Kaikaka Paradise",
    "EPH_L1D_4275I": "Santa Eularia Residence",
    "EPH_L3E_4115I": "Sant Llorenc Hacienda",
}
PHOTOS = {"IMG_EXT": "exterior", "IMG_LVG": "living-room", "IMG_GAR": "garage"}
MAP_SIZE = (560, 336)


def read_asset(game, name):
    entry = game.locate(name)
    if entry is None:
        raise ValueError(f"Missing game asset: {name}")
    return game.read(entry)


def textures(bank):
    for item in re.finditer(rb"\.2DBBMAP", bank):
        start = item.start()
        name = bank[start + 20:start + 28].split(b"\0", 1)[0].decode("ascii", "replace")
        yield name, start


def bitmap(bank, start):
    width, height = struct.unpack_from("<HH", bank, start + 28)
    codec = {51: b"DXT1", 55: b"DXT5"}.get(struct.unpack_from("<I", bank, start + 48)[0])
    if not codec or not 0 < width <= 4096 or not 0 < height <= 4096:
        raise ValueError("Unsupported game texture format")
    block_size = 8 if codec == b"DXT1" else 16
    size = ((width + 3) // 4) * ((height + 3) // 4) * block_size
    pixels = bank[start + 68:start + 68 + size]
    if len(pixels) != size:
        raise ValueError("Truncated game texture")
    header = struct.pack("<7I44xII4s20x5I", 124, 0x81007, height, width, size,
                         0, 1, 32, 4, codec, 0x1000, 0, 0, 0, 0)
    with Image.open(io.BytesIO(b"DDS " + header + pixels)) as image:
        return image.copy()


def read_zones(bank, expected):
    if bank[12:20] != b"CRZODATA" or struct.unpack_from("<I", bank, 32)[0] != len(expected):
        raise ValueError("Unsupported cruising zone format")
    cursor = 48
    zones = {}
    for _ in expected:
        area, count = struct.unpack_from("<2I", bank, cursor)
        polygon = [struct.unpack_from("<2f", bank, cursor + 16 + 8 * i) for i in range(count)]
        if len(polygon) < 4 or polygon[0] != polygon[-1]:
            raise ValueError("Invalid cruising zone outline")
        zones[area] = polygon
        cursor = (cursor + 16 + 8 * count + 15) & ~15
    if set(zones) != set(expected):
        raise ValueError("Unexpected cruising zone IDs")
    return zones


def find_area(point, zones):
    x, z = point
    for area, polygon in zones.items():
        crossings = sum((z1 > z) != (z2 > z) and x < x1 + (x2 - x1) * (z - z1) / (z2 - z1)
                        for (x1, z1), (x2, z2) in zip(polygon, polygon[1:]))
        if crossings % 2:
            return area
    return None


def read_roads(bank):
    if bank[8:12] != b"KNAB":
        raise ValueError("Invalid island bank")
    count, _names, table = struct.unpack_from("<3I", bank, 40)
    for index in range(count):
        start, size = struct.unpack_from("<2I", bank, table + 8 + 20 * index)
        if bank[start:start + 8] == b"DI41DAEH":
            detail = bank[start:start + size]
            break
    else:
        raise ValueError("Road segments missing from island bank")
    count = struct.unpack_from("<I", detail, 8)[0]
    roads = {}
    for entry in re.finditer(b"ATED", detail):
        start = entry.start()
        road, segments = struct.unpack_from("<2I", detail, start + 4)
        if not (1 <= road <= count and 1 <= segments <= 64):
            continue
        offsets = struct.unpack_from(f"<{segments}I", detail, start + 12)
        if offsets[0] != 12 + 4 * segments or offsets != tuple(sorted(set(offsets))):
            continue
        points = [struct.unpack_from("<3f", detail, start + offset + 20) for offset in offsets]
        roads[road] = [(x, z) for x, _, z in points]
    if len(roads) != count:
        raise ValueError("Incomplete island road data")
    return list(roads.values())


def property_position(spots, house_hash):
    marker = struct.pack("<Q", house_hash)
    offset = spots.find(marker)
    if offset < 0 or spots[offset + 8:offset + 12] != b"EPH_" or spots.find(marker, offset + 1) >= 0:
        raise ValueError(f"Could not match property spot {house_hash}")
    x, _, z = struct.unpack_from("<3f", spots, offset + 16)
    if not math.isfinite(x) or not math.isfinite(z):
        raise ValueError(f"Invalid map position for {house_hash}")
    return x, z


def map_projection(points):
    width, height = MAP_SIZE
    x, z = zip(*points)
    left, right = min(x), max(x)
    top, bottom = min(z), max(z)
    scale = min((width - 60) / (right - left), (height - 44) / (bottom - top))
    middle_x, middle_z = (left + right) / 2, (top + bottom) / 2
    return lambda point: (width / 2 + (point[0] - middle_x) * scale,
                          height / 2 + (point[1] - middle_z) * scale)


def save_maps(output, roads, zones, projection):
    size = tuple(n * 2 for n in MAP_SIZE)
    for area in zones:
        image = Image.new("RGB", size, "#111820")
        draw = ImageDraw.Draw(image)
        for y in range(0, size[1], 48):
            draw.line((0, y, size[0], y), fill="#19232d")
        for x in range(0, size[0], 48):
            draw.line((x, 0, x, size[1]), fill="#19232d")
        for highlighted, color, width in ((False, "#496071", 2), (True, "#7eb9d2", 3)):
            for points in roads:
                if (find_area(points[len(points) // 2], zones) == area) != highlighted:
                    continue
                transformed = [(x * 2, z * 2) for x, z in map(projection, points)]
                if len(points) > 1:
                    draw.line(transformed, fill=color, width=width)
                else:
                    draw.point(transformed[0], fill=color)
        image.resize(MAP_SIZE, Image.Resampling.LANCZOS).save(output / f"map-{area}.png")


def extract(game, output):
    data = decode_database(read_asset(game, f"{DATABASE}/db_data.cpr"))
    localized = decode_database(read_asset(game, f"{DATABASE}/db_us.cpr"))["db_data"]
    names = {row["HashCode"]: row["Text"] for row in localized}
    houses = json.loads((ROOT / "Decoder/data/house_reference.json").read_text(encoding="utf-8"))["houses"]
    index = {(island, name.casefold()): (house_hash, name) for house_hash, island, name in houses}
    output.mkdir(parents=True, exist_ok=True)
    shop = read_asset(game, f"{FRONTEND}/hires/shopsavatar.bnk")
    atlas = bitmap(shop, dict(textures(shop))["PAGE_001"]).convert("RGBA")
    if atlas.size != (2048, 2048):
        raise ValueError("Unexpected real-estate texture atlas size")
    atlas.crop((1589, 832, 1665, 891)).save(output / "icon-garage.png")
    atlas.crop((773, 1316, 821, 1353)).save(output / "icon-furniture.png")
    matched = set()
    entries = defaultdict(list)
    for house in data["DBHouse"]:
        spot = house["_spotname"]
        if not spot.startswith("EPH_"):
            continue
        island = "Ibiza" if spot.endswith("I") else "Hawaii"
        title = HOUSE_NAMES.get(spot) or names.get(house["_housename_hc"], "")
        if (island, title.casefold()) not in index:
            continue
        house_hash, title = index[island, title.casefold()]
        matched.add((island, title.casefold()))
        entries[island].append((house, house_hash, title))
    if matched != set(index):
        raise ValueError(f"Unmapped houses in the local catalogue: {sorted(set(index) - matched)}")

    metadata = []
    for island, (folder, areas) in ISLANDS.items():
        prefix = f"euro/bnk/islands/{folder}/level"
        spots = read_asset(game, f"{prefix}/spots.bin")
        zones = read_zones(read_asset(game, f"{prefix}/cruisingzones.bin"), areas)
        roads = read_roads(read_asset(game, f"{prefix}/{folder}.bnk"))
        positions = {house_hash: property_position(spots, house_hash) for _, house_hash, _ in entries[island]}
        projection = map_projection([point for road in roads for point in road] + list(positions.values()))
        save_maps(output, roads, zones, projection)
        for area in areas:
            atlas.crop(AREA_BOXES[area]).save(output / f"area-{area}.png")
        for house, house_hash, title in entries[island]:
            spot = house["_spotname"].lower()
            position = positions[house_hash]
            area = find_area(position, zones)
            if area not in areas:
                raise ValueError(f"No cruising area at {title} ({island})")
            x, y = projection(position)
            level = house["_level"]
            camera_bank = read_asset(game, f"{FRONTEND}/allres/realtorscr/{spot}.bnk")
            available = dict(textures(camera_bank))
            target = output / spot
            target.mkdir(exist_ok=True)
            for source, filename in PHOTOS.items():
                bitmap(camera_bank, available[source]).convert("RGB").save(
                    target / f"{filename}.jpg", quality=92)
            metadata.append({
                "Island": island, "Name": title, "Spot": spot, "Area": area,
                "AreaLabel": f"{island} {areas.index(area) + 1}",
                "Furniture": sum(item["_isvalid"] and item["_level"] <= level for item in data["DBFurniture"]),
                "X": round(x / MAP_SIZE[0], 6), "Y": round(y / MAP_SIZE[1], 6),
            })
    (output / "houses.json").write_text(json.dumps(metadata, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"Extracted {len(metadata)} houses and {len(AREA_BOXES)} cruising areas.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", type=Path, help="installed Test Drive Unlimited 2 folder")
    parser.add_argument("output", type=Path, help="HouseMedia directory beside Track Records")
    args = parser.parse_args()
    extract(GameAssets(args.game), args.output)


if __name__ == "__main__":
    main()

