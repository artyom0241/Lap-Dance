"""Build the bundled track-map index from SVG layers served by iRacing.

Usage: python build-iracing-maps.py catalogue.json svg-cache iracing-maps.zip
The index supplies config IDs and paths. svg-cache/<ID>/ contains active.svg,
start-finish.svg and, when available, turns.svg from the official CDN.
Dependencies: numpy, scipy, opencv-python-headless, resvg-py, scikit-image.
"""

import argparse
from collections import Counter, deque
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import re
import struct
from xml.etree import ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile

import cv2
import numpy as np
from resvg_py import svg_to_bytes
from scipy.ndimage import gaussian_filter1d, map_coordinates
from scipy.spatial import cKDTree
from skimage.morphology import skeletonize


WIDTH = 2220
cv2.setNumThreads(1)
ET.register_namespace('', 'http://www.w3.org/2000/svg')
ET.register_namespace('xlink', 'http://www.w3.org/1999/xlink')


def raster(svg):
    png = svg_to_bytes(svg_string=svg, width=WIDTH, skip_system_fonts=True)
    return cv2.imdecode(np.frombuffer(png, np.uint8), cv2.IMREAD_UNCHANGED)[:, :, 3]


def cumulative(points):
    return np.r_[0, np.cumsum(np.linalg.norm(np.diff(points, axis=0), axis=1))]


def resample(points, step, closed):
    if closed:
        points = np.vstack((points, points[0]))
    distances = cumulative(points)
    along = np.linspace(0, distances[-1], max(3, int(np.ceil(distances[-1]/step))+1))
    if closed:
        along = along[:-1]
    return np.column_stack([np.interp(along, distances, points[:, d]) for d in range(2)])


def contour_center(outer, inner):
    edge = resample(outer, 0.85, True)
    inside = resample(inner, 0.85, True)
    nearest = cKDTree(inside).query(edge)[1]
    return (edge+inside[nearest])/2


def start_marker(file, mask):
    if not file.exists():
        return None
    tree = ET.parse(file)
    root = tree.getroot()
    for parent in root.iter():
        for child in list(parent):
            target = child.get('{http://www.w3.org/1999/xlink}href', child.get('href', ''))
            name = ' '.join((child.get('id', ''), target)).lower()
            if any(word in name for word in ('direction', 'arrow')):
                parent.remove(child)
    marker = raster(ET.tostring(root, encoding='unicode'))
    if marker.shape != mask.shape:
        return None
    count, components, stats, centers = cv2.connectedComponentsWithStats((marker > 100).astype(np.uint8))
    nearest = []
    for i in range(1, count):
        x, y, w, h, area = stats[i]
        if area < 4 or max(w, h) > WIDTH*.15:
            continue
        selection = components[y:y+h, x:x+w] == i
        overlap = np.count_nonzero(mask[y:y+h, x:x+w] & selection)
        if overlap:
            nearest.append((overlap/np.sqrt(area), centers[i]))
    return max(nearest, key=lambda item: item[0])[1] if nearest else None


def skeleton_center(mask, marker, point_to_point):
    pixels = {tuple(p) for p in np.column_stack(np.where(skeletonize(mask > 0)))}
    graph = {}
    for y, x in pixels:
        neighbors = []
        for dy, dx in ((0, 1), (0, -1), (1, 0), (-1, 0), (1, 1), (1, -1), (-1, 1), (-1, -1)):
            other = y+dy, x+dx
            if other not in pixels or (dy and dx and ((y+dy, x) in pixels or (y, x+dx) in pixels)):
                continue
            neighbors.append(other)
        graph[y, x] = neighbors

    for tip in [p for p, edges in graph.items() if len(edges) == 1]:
        if tip not in graph:
            continue
        stalk, pos = [], tip
        while len(graph[pos]) < 3:
            choices = [q for q in graph[pos] if not stalk or q != stalk[-1]]
            stalk.append(pos)
            if not choices:
                break
            pos = choices[0]
            if len(stalk) == 33:
                break
        if len(stalk) < 33 and len(graph[pos]) > 2:
            graph[pos].remove(stalk[-1])
            for p in stalk:
                graph.pop(p)

    ends = [p for p, edges in graph.items() if len(edges) == 1]
    marker_yx = None if marker is None else marker[::-1]
    origin = min(graph, key=lambda q: np.linalg.norm(q-marker_yx)) if marker_yx is not None else min(graph)

    def walk(start, after):
        route = [start, after]
        used = {frozenset(route)}
        while True:
            node = route[-1]
            if node == start and len(used) > 20:
                break
            choices = [q for q in graph[node] if frozenset((node, q)) not in used]
            if not choices:
                break
            incoming = np.subtract(node, route[max(0, len(route)-11)])
            def bearing(candidate):
                end, previous = candidate, node
                for _ in range(9):
                    outgoing = [q for q in graph[end] if q != previous]
                    if len(outgoing) != 1:
                        break
                    previous, end = end, outgoing[0]
                out = np.subtract(end, node)
                return np.dot(incoming, out)/max(1, np.linalg.norm(out))
            selected = choices[0] if len(choices) == 1 else max(choices, key=bearing)
            used.add(frozenset((node, selected)))
            route.append(selected)
        return np.asarray(route)[:, ::-1]

    starts = [origin] + ends
    choices = [walk(p, next_point) for p in starts for next_point in graph[p]]
    if not choices:
        raise ValueError('no continuous centerline')
    path = max(choices, key=len)
    closed = np.array_equal(path[0], path[-1])
    if closed:
        return path[:-1], True
    if point_to_point:
        return path, False
    gap = np.linalg.norm(path[0]-path[-1])
    if gap <= min(225, cumulative(path)[-1]*.10):
        return path, True
    if not ends:
        # At a shared paved junction two runners can merge into one skeleton
        # edge. Close the traversal on that pavement without adding a chord.
        first, second, penultimate, last = (tuple(p[::-1]) for p in (path[0], path[1], path[-2], path[-1]))
        back = {last: None}
        queue = deque([last])
        while queue and first not in back:
            node = queue.popleft()
            for adjacent in graph[node]:
                if adjacent in back or node == last and adjacent == penultimate or adjacent == first and node == second:
                    continue
                back[adjacent] = node
                queue.append(adjacent)
        if first in back:
            return_path = [first]
            while back[return_path[-1]] is not None:
                return_path.append(back[return_path[-1]])
            if len(return_path) <= len(path)*.22:
                return np.vstack((path, np.asarray(return_path[-2:0:-1])[:, ::-1])), True
    # Some layouts share a paved junction with another part of the same
    # course. Try the outgoing arms when the longest walk ends at a spur.
    closed_choices = []
    for start in sorted(graph):
        if len(graph[start]) > 2:
            for next_point in graph[start]:
                route = walk(start, next_point)
                if np.array_equal(route[0], route[-1]):
                    closed_choices.append(route)
    if closed_choices:
        route = max(closed_choices, key=len)
        if len(route) >= len(path)*.65:
            return route[:-1], True
    raise ValueError('could not close the active course')


def read_turns(file, svg_view, width):
    if not file.exists():
        return []
    root = ET.parse(file).getroot()
    if root.get('viewBox') != svg_view:
        return []
    labels = {}
    for node in root.iter('{http://www.w3.org/2000/svg}text'):
        number = ''.join(''.join(node.itertext()).split())
        transform = re.fullmatch(r'translate\(([-\d.]+)[ ,]+([-\d.]+)\)', node.get('transform', ''))
        if transform and number.isascii() and number.isdigit():
            x, y = (float(v) for v in transform.groups())
            if int(number) in labels:
                return []
            labels[int(number)] = [x+5*len(number), y-8]
    ox, oy, size, _ = map(float, re.split(r'\s+', svg_view.strip()))
    return [(np.array(labels[i])-[ox, oy])*width/size for i in range(1, len(labels)+1)] \
        if len(labels) <= 200 and sorted(labels) == list(range(1, len(labels)+1)) else []


def convert(entry, folder):
    files = folder / str(entry['track_id'])
    document = files / 'active.svg'
    svg = document.read_text(encoding='utf-8-sig')
    mask = (raster(svg) >= 128).astype(np.uint8)
    if not mask.any():
        # One official PEC layer has a closed ribbon path with a transparent
        # fill. Make that path visible for geometry extraction.
        root = ET.fromstring(svg)
        shapes = list(root.iter('{http://www.w3.org/2000/svg}path'))
        if len(shapes) == 1 and shapes[0].get('d', '').strip().lower().endswith('z'):
            shapes[0].set('style', 'fill:white')
            mask = (raster(ET.tostring(root, encoding='unicode')) >= 128).astype(np.uint8)
    contours, hierarchy = cv2.findContours(mask, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_NONE)
    if hierarchy is None:
        raise ValueError('active SVG has no visible pavement')
    hierarchy = hierarchy[0]
    areas = [cv2.contourArea(c) for c in contours]
    parents = [i for i, h in enumerate(hierarchy) if h[3] == -1]
    outer = max(parents, key=areas.__getitem__)
    holes = [i for i, h in enumerate(hierarchy) if h[3] == outer and areas[i] > 260]
    marker = start_marker(files / 'start-finish.svg', mask)
    closed = True
    if len(holes) == 1 or len(parents) > 3 and holes:
        inner = max(holes, key=areas.__getitem__)
        center = contour_center(contours[outer][:, 0, :], contours[inner][:, 0, :])
    else:
        key = entry['track_dirpath'].lower().replace('\\', '/')
        center, closed = skeleton_center(mask, marker, key.startswith('mtwashington/'))

    center = resample(center, 1.25, closed)
    center = gaussian_filter1d(center, 6., axis=0, mode='wrap' if closed else 'nearest')
    center = resample(center, 5., closed)
    dt = cv2.distanceTransform(mask, cv2.DIST_L2, cv2.DIST_MASK_PRECISE)
    radii = map_coordinates(dt, center[:, ::-1].T, order=1)
    typical = np.median(radii)
    if typical < 1 or len(center) < 20:
        raise ValueError('could not resolve course width')
    radii = np.clip(radii, typical*.75, typical*1.3)
    radii = gaussian_filter1d(radii, 5, mode='wrap' if closed else 'nearest')

    phase = -1.
    if marker is not None and closed:
        segments = np.roll(center, -1, axis=0) - center
        fractions = np.clip(np.sum((marker-center)*segments, axis=1)/np.sum(segments**2, axis=1), 0, 1)
        closest = np.linalg.norm(center+segments*fractions[:, None]-marker, axis=1)
        a = np.argmin(closest)
        if closest[a] < 45:
            phase = float((a+fractions[a])/len(center) % 1)
    length = float(entry.get('track_config_length') or 0)*1609.344
    if not 0 <= length < 50000:
        raise ValueError('invalid official configuration length')
    base = center.mean(axis=0)
    labels = np.asarray(read_turns(
        files/'turns.svg', ET.fromstring(svg).get('viewBox'), mask.shape[1])).reshape(-1, 2)-base
    track_name = entry.get('track_name_and_config', '').encode('utf-8')
    return (struct.pack('<4siiiffi', b'IRM1', len(center), len(labels), int(closed), length, phase, len(track_name)) +
            track_name + np.column_stack((center-base, radii)).astype('<f4').tobytes() +
            labels.astype('<f4').tobytes()), phase, closed


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('catalogue', type=Path)
    parser.add_argument('svg_cache', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    index = json.loads(args.catalogue.read_text(encoding='utf-8-sig'))
    configs = [config for track in index['tracks'] for config in track['configurations']]
    def attempt(config):
        try:
            return config, convert(config, args.svg_cache), None
        except (OSError, ValueError, IndexError, KeyError, ET.ParseError) as error:
            return config, None, str(error)

    stats = Counter()
    with ThreadPoolExecutor(max_workers=7) as pool, ZipFile(args.output, 'w', ZIP_DEFLATED, compresslevel=8) as archive:
        for config, result, error in pool.map(attempt, configs):
            key = config['track_dirpath'].replace('\\', '/').lower()
            if error is not None:
                print(f'{config["track_id"]} {key}: {error}')
                stats['unavailable'] += 1
                continue
            data, phase, closed = result
            if not re.fullmatch(r'[\w-]+(?:/[\w-]+)*', key, re.ASCII):
                raise ValueError(f'Invalid configuration key {key!r}')
            archive.writestr(key + '.map', data)
            stats['closed with start' if phase >= 0 else 'closed with inferred start' if closed else 'point-to-point'] += 1
    print(dict(stats))


if __name__ == '__main__':
    main()
