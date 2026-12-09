"""Builds the font tests' own fonts, whose names no installed font carries.

The outlines are original: each font has three glyphs, .notdef, space and a plain box for 'A'. Each also has
Windows Unicode names and every table GDI and DirectWrite need. The TrueType fonts draw the box with glyf
outlines, the collection wraps one such face, and the OpenType font draws it with CFF outlines. The output is
reproducible, so running this again rebuilds the committed files byte for byte.

Usage: python -I make_fonts.py <output directory>
"""
import struct
import sys

OUT = sys.argv[1]
UPEM = 1000
TRUETYPE = 0x00010000
CFF = 0x4F54544F  # 'OTTO'


def checksum(data):
    data = data + b'\0' * (-len(data) % 4)
    return sum(struct.unpack(f'>{len(data) // 4}L', data)) & 0xFFFFFFFF


def name_table(family, subfamily, full, postscript, unique):
    records = [(1, family), (2, subfamily), (3, unique), (4, full), (5, 'Version 1.000'), (6, postscript)]
    strings = b''
    entries = []
    for name_id, value in records:
        encoded = value.encode('utf-16-be')
        entries.append(struct.pack('>6H', 3, 1, 0x0409, name_id, len(encoded), len(strings)))
        strings += encoded
    header = struct.pack('>3H', 0, len(entries), 6 + 12 * len(entries))
    return header + b''.join(entries) + strings


def cmap_table():
    # Format 4 maps space to glyph 1 and 'A' to glyph 2.
    segments = [(0x20, 0x20, 1), (0x41, 0x41, 2), (0xFFFF, 0xFFFF, None)]
    seg_count = len(segments)
    end_codes = b''.join(struct.pack('>H', end) for _, end, _ in segments)
    start_codes = b''.join(struct.pack('>H', start) for start, _, _ in segments)
    deltas = b''
    for start, _, glyph in segments:
        delta = 1 if glyph is None else (glyph - start) & 0xFFFF
        deltas += struct.pack('>H', delta)
    range_offsets = b'\0\0' * seg_count
    search_range = 2 * (2 ** (seg_count.bit_length() - 1))
    entry_selector = seg_count.bit_length() - 1
    range_shift = 2 * seg_count - search_range
    body = struct.pack('>4H', 2 * seg_count, search_range, entry_selector, range_shift) + end_codes + b'\0\0' + start_codes + deltas + range_offsets
    subtable = struct.pack('>3H', 4, 6 + len(body), 0) + body
    return struct.pack('>2H', 0, 1) + struct.pack('>2HL', 3, 1, 12) + subtable


def box_glyph():
    # A 500 by 700 box of four on-curve points, without instructions.
    points = [(100, 0), (100, 700), (600, 700), (600, 0)]
    header = struct.pack('>h4h', 1, 100, 0, 600, 700)
    end_pts = struct.pack('>H', len(points) - 1)
    instructions = struct.pack('>H', 0)
    flags = bytes([0x01] * len(points))
    xs = b''
    ys = b''
    last_x = last_y = 0
    for x, y in points:
        xs += struct.pack('>h', x - last_x)
        ys += struct.pack('>h', y - last_y)
        last_x, last_y = x, y
    glyph = header + end_pts + instructions + flags + xs + ys
    return glyph + b'\0' * (-len(glyph) % 2)


def cff_number(value):
    # Integers in the encodings CFF dicts and Type 2 charstrings share.
    if -107 <= value <= 107:
        return bytes([value + 139])
    if 108 <= value <= 1131:
        value -= 108
        return bytes([(value >> 8) + 247, value & 0xFF])
    if -1131 <= value <= -108:
        value = -value - 108
        return bytes([(value >> 8) + 251, value & 0xFF])
    return bytes([28]) + struct.pack('>h', value)


def cff_offset(value):
    # Always five bytes, giving a dict the same size whatever its offsets.
    return bytes([29]) + struct.pack('>l', value)


def cff_index(items):
    if not items:
        return struct.pack('>H', 0)
    offsets = [1]
    for item in items:
        offsets.append(offsets[-1] + len(item))
    off_size = (offsets[-1].bit_length() + 7) // 8
    return struct.pack('>HB', len(items), off_size) + b''.join(offset.to_bytes(off_size, 'big') for offset in offsets) + b''.join(items)


def cff_table(postscript):
    # Each charstring starts with its advance, matching hmtx.
    notdef = cff_number(500) + bytes([14])
    space = cff_number(250) + bytes([14])
    box = (cff_number(700) + cff_number(100) + cff_number(0) + bytes([21])
           + cff_number(0) + cff_number(700) + cff_number(500) + cff_number(0) + cff_number(0) + cff_number(-700) + bytes([5])
           + bytes([14]))
    charstrings = cff_index([notdef, space, box])

    # The glyphs after .notdef are named space and A, standard strings 1 and 34.
    charset = struct.pack('>BHH', 0, 1, 34)

    # Both width defaults are zero, with each charstring giving its full width.
    private = cff_number(0) + bytes([20]) + cff_number(0) + bytes([21])

    header = struct.pack('>4B', 1, 0, 4, 4)
    names = cff_index([postscript.encode('ascii')])
    strings = cff_index([])
    global_subrs = cff_index([])

    def top_dict(charset_offset, charstrings_offset, private_offset):
        return (cff_number(100) + cff_number(0) + cff_number(600) + cff_number(700) + bytes([5])
                + cff_offset(charset_offset) + bytes([15])
                + cff_offset(charstrings_offset) + bytes([17])
                + cff_offset(len(private)) + cff_offset(private_offset) + bytes([18]))

    # Measure the top dict with zero offsets, then work out the real ones.
    top_length = len(cff_index([top_dict(0, 0, 0)]))
    charset_offset = len(header) + len(names) + top_length + len(strings) + len(global_subrs)
    charstrings_offset = charset_offset + len(charset)
    private_offset = charstrings_offset + len(charstrings)
    top = cff_index([top_dict(charset_offset, charstrings_offset, private_offset)])
    return header + names + top + strings + global_subrs + charset + charstrings + private


def font_tables(family, full, postscript, outlines):
    num_glyphs = 3
    advances = [(500, 0), (250, 0), (700, 100)]
    hmtx = b''.join(struct.pack('>Hh', advance, lsb) for advance, lsb in advances)
    head = struct.pack('>2L2LHH2q4h2H3h', 0x00010000, 0x00010000, 0, 0x5F0F3CF5, 0x000B, UPEM, 0, 0, 100, 0, 600, 700, 0, 8, 2, 0, 0)
    hhea = struct.pack('>L3hH3h3h4hhH', 0x00010000, 800, -200, 0, 700, 100, 100, 600, 1, 0, 0, 0, 0, 0, 0, 0, num_glyphs)
    panose = bytes(10)
    os2 = (struct.pack('>HhHHH', 4, 483, 400, 5, 0)
           + struct.pack('>10h', 650, 700, 0, 140, 650, 700, 0, 480, 50, 250)
           + struct.pack('>h', 0) + panose
           + struct.pack('>4L', 1, 0, 0, 0)
           + b'PSAD'
           + struct.pack('>3H', 0x0040, 0x20, 0x41)
           + struct.pack('>3h2H', 800, -200, 0, 800, 200)
           + struct.pack('>2L', 1, 0)
           + struct.pack('>2h3H', 500, 700, 0, 0x20, 1))
    post = struct.pack('>2L2hL4L', 0x00030000, 0, -100, 50, 0, 0, 0, 0, 0)
    name = name_table(family, 'Regular', full, postscript, f'PSADT:{postscript}:1.000')
    tables = {
        b'OS/2': os2, b'cmap': cmap_table(), b'head': head, b'hhea': hhea,
        b'hmtx': hmtx, b'name': name, b'post': post,
    }
    if outlines == CFF:
        # CFF outlines take a version 0.5 maxp holding only the glyph count.
        tables[b'CFF '] = cff_table(postscript)
        tables[b'maxp'] = struct.pack('>LH', 0x00005000, num_glyphs)
        return tables
    glyphs = [b'', b'', box_glyph()]
    offsets = [0]
    for glyph in glyphs:
        offsets.append(offsets[-1] + len(glyph))
    tables[b'glyf'] = b''.join(glyphs)
    tables[b'loca'] = b''.join(struct.pack('>H', offset // 2) for offset in offsets)
    tables[b'maxp'] = struct.pack('>L14H', 0x00010000, num_glyphs, 4, 1, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0)
    return tables


def directory_header(num_tables, outlines):
    entry_selector = num_tables.bit_length() - 1
    search_range = 16 * (2 ** entry_selector)
    return struct.pack('>L4H', outlines, num_tables, search_range, entry_selector, num_tables * 16 - search_range)


def layout(tables, base):
    """Lays the tables out from the given file offset, returning the directory entries and the table data."""
    tags = sorted(tables)
    data = b''
    entries = []
    offset = base
    for tag in tags:
        body = tables[tag]
        entries.append((tag, checksum(body), offset, len(body)))
        padded = body + b'\0' * (-len(body) % 4)
        data += padded
        offset += len(padded)
    return entries, data


def single_font(tables, outlines):
    header_length = 12 + 16 * len(tables)
    entries, data = layout(tables, header_length)
    directory = directory_header(len(tables), outlines) + b''.join(struct.pack('>4sLLL', *entry) for entry in entries)
    font = bytearray(directory + data)
    adjust = (0xB1B0AFBA - checksum(bytes(font))) & 0xFFFFFFFF
    head_offset = next(offset for tag, _, offset, _ in entries if tag == b'head')
    font[head_offset + 8:head_offset + 12] = struct.pack('>L', adjust)
    return bytes(font)


def collection(tables, outlines):
    ttc_header_length = 12 + 4
    directory_length = 12 + 16 * len(tables)
    entries, data = layout(tables, ttc_header_length + directory_length)
    directory = directory_header(len(tables), outlines) + b''.join(struct.pack('>4sLLL', *entry) for entry in entries)
    ttc = bytearray(b'ttcf' + struct.pack('>LL', 0x00010000, 1) + struct.pack('>L', ttc_header_length) + directory + data)
    adjust = (0xB1B0AFBA - checksum(bytes(ttc))) & 0xFFFFFFFF
    head_offset = next(offset for tag, _, offset, _ in entries if tag == b'head')
    ttc[head_offset + 8:head_offset + 12] = struct.pack('>L', adjust)
    return bytes(ttc)


fonts = [
    ('PSADT Test Font One.ttf', 'PSADT Test Font One', 'PSADTTestFontOne', TRUETYPE, single_font),
    ('PSADT Test Font Two.ttf', 'PSADT Test Font Two', 'PSADTTestFontTwo', TRUETYPE, single_font),
    ('PSADT Test Font OpenType.otf', 'PSADT Test Font OpenType', 'PSADTTestFontOpenType', CFF, single_font),
    ('PSADT Test Font Collection.ttc', 'PSADT Test Font Collection', 'PSADTTestFontCollection', TRUETYPE, collection),
]
for file_name, family, postscript, outlines, build in fonts:
    with open(f'{OUT}/{file_name}', 'wb') as handle:
        handle.write(build(font_tables(family, family, postscript, outlines), outlines))
    print(file_name)
