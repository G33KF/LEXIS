"""Writes LEXIS's list of countries for offline map downloads from Natural Earth admin-0 countries 50m (public domain):
ISO code, names in en/it/de/fr, and the box of the main land (min lon, min lat, max lon, max lat). The box is that of the
largest polygon and of those whose box lies within 5 degrees of it, padded by 0.1 degree: Italy keeps Sicily and
Sardinia, France leaves out French Guiana. Areas across the antimeridian are not handled.

Usage: python -I tools/maps/countries.py <ne_50m_admin_0_countries.geojson> src/AleappReader.Core/Resources/countries.json
"""
import json
import sys


def area(ring):
    return abs(sum(x0 * y1 - x1 * y0 for (x0, y0, *_), (x1, y1, *_) in zip(ring, ring[1:] + ring[:1]))) / 2


def box(ring):
    xs, ys = [p[0] for p in ring], [p[1] for p in ring]
    return [min(xs), min(ys), max(xs), max(ys)]


def main(src, out):
    rows = []
    for f in json.load(open(src, encoding='utf-8'))['features']:
        p, g = f['properties'], f['geometry']
        if not g:
            continue
        polys = [g['coordinates']] if g['type'] == 'Polygon' else g['coordinates']
        rings = [poly[0] for poly in polys]  # outer rings
        b = box(max(rings, key=area))
        keep = [x for x in map(box, rings) if x[0] >= b[0] - 5 and x[1] >= b[1] - 5 and x[2] <= b[2] + 5 and x[3] <= b[3] + 5]
        bb = [max(-180, min(x[0] for x in keep) - 0.1), max(-85.0511, min(x[1] for x in keep) - 0.1),
              min(180, max(x[2] for x in keep) + 0.1), min(85.0511, max(x[3] for x in keep) + 0.1)]
        iso = p.get('ISO_A2_EH') if p.get('ISO_A2_EH') not in (None, '', '-99') else p['ADM0_A3']
        en = p['NAME_EN']
        rows.append({'iso': iso, 'en': en, 'it': p.get('NAME_IT') or en, 'de': p.get('NAME_DE') or en,
                     'fr': p.get('NAME_FR') or en, 'bbox': [round(v, 4) for v in bb]})
    rows.sort(key=lambda r: r['en'])
    with open(out, 'w', encoding='utf-8', newline='\n') as o:
        json.dump(rows, o, ensure_ascii=False, separators=(',', ':'))
        o.write('\n')
    print(len(rows), 'countries')


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
