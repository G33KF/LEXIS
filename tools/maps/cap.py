"""Writes LEXIS's table of Italian postcodes (CAP) from GeoNames IT.zip (download.geonames.org/export/zip, CC BY 4.0):
one row per GeoNames line, [CAP, place, province, province code, lat, lon], with lat and lon rounded to 4 decimals,
sorted and without repeats. The comune column (admin3) is empty in most rows, so CapIt keys on place and province.
A row with other columns, another country or a CAP that is not 5 digits stops the script.

Usage: python -I tools/maps/cap.py <IT.zip> src/AleappReader.Core/Resources/cap_it.json
"""
import json
import sys
import zipfile


def main(src, out):
    rows = set()
    for line in zipfile.ZipFile(src).read('IT.txt').decode('utf-8').splitlines():
        if not line:
            continue
        cc, cap, place, _, _, province, sigla, _, _, lat, lon, _ = line.split('\t')
        if cc != 'IT' or len(cap) != 5 or not cap.isdigit() or not place or not province:
            raise ValueError('unexpected row: ' + line)
        rows.add((cap, place, province, sigla, round(float(lat), 4), round(float(lon), 4)))
    with open(out, 'w', encoding='utf-8', newline='\n') as o:
        json.dump([list(r) for r in sorted(rows)], o, ensure_ascii=False, separators=(',', ':'))
        o.write('\n')
    print(len(rows), 'rows')


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
