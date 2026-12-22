#!/usr/bin/env python3
"""
Regenerates the Boundless Black 2 resource files embedded in PKHeX.Core
(PKHeX.Core/Resources/byte/boundless/*) directly from a Boundless Black 2 ROM.

    python3 extract_rom_data.py --rom Boundless_Black_2_v1_0.nds --pkhex /path/to/PKHeX

Only the Python standard library is used. The ROM is read via mmap, so the 512 MB file is never loaded into memory.

What it reads from the ROM (standard Black 2 file layout):
    a/0/0/2   text archive; entry 90 = species names (used to map the hack's species IDs to National Dex numbers),
              entry 64 = item names, entry 109 = met locations, entry 374 = ability names, entry 403 = move names
    a/0/1/6   personal data   (76-byte entries, hack species order)
    a/0/6/5   the table of the Mega / Gigantamax / special forms: which item, move and ABILITY a form has (see Notes)
    a/0/1/8   level-up learnsets
    a/0/2/1   move data       (36-byte entries: type, category, power, accuracy, PP, priority, ...)
    a/0/2/4   item data       (36-byte entries; bits 7-10 of the u16 at +8 are the bag pocket)
    a/0/2/5   item icons      (NCGR/NCLR pairs; which pair belongs to which item is decided by tables in the ARM9 code:
              the original item table, the hack's list of extended icons, and in the Definitive Edition a short table
              with a fixed pair for TM120-TM125)
    arm9.bin  (BLZ-compressed) only for the item -> icon tables

What it writes:
    personal_boundless          PersonalInfo5B2W2 entries in National Dex order (+ alternate-form entries). Abilities are in the
                                game's own encoding, and the abilities of the Mega / Gigantamax / special forms are filled in.
    learnset_boundless.pkl      level-up learnsets with the same indexing.
    speciesmap_boundless.pkl    u16[1086]: hack species ID -> National Dex number.
    movepp_boundless.pkl        u8[920]: base PP of every move.
    movedata_boundless.pkl      'BM', u16 version, u16 count, u16 record size (8), then per move: type, category, power,
                                accuracy, PP, priority (signed), flags (bit 0 = the move exists in the game), 0.
                                A move "exists" when the ROM gives it a name; the hack blanks the names ('-----') and
                                zeroes the data of the moves it has not implemented yet, so new versions need no code change.
    itempocket_boundless.pkl    u8[1179]: bag pocket of every item (0 Items, 1 Medicine, 2 TMs/HMs, 3 Berries, 4 Key Items,
                                0xFF = not an item).
    itemicon_boundless.pkl      'BI', u16 version, u16 item count, u16 icon count; u16[item count] icon index of every item
                                (0xFFFF = none); then per icon the 16 RGB555 palette colours and 512 bytes of 32x32 4bpp tiles.
    text_ItemsBoundless_en.txt  item names (a/0/0/2 entry 64), one per line, indexed by item ID.
    text_AbilitiesBoundless_en.txt
                                ability names (a/0/0/2 entry 374), one per line, indexed by ability ID ('--' = not in the game).

Notes
  * Abilities. The retail format keeps an ability ID in one byte; the hack needs more than 256 of them. A personal entry that
    carries the tag 'B', '2', 1 in bytes 0x39-0x3B has a second byte per ability in bytes 0x35-0x37 (ability = low | high << 8);
    the game's code reads it exactly like that. Entries are copied unchanged, PKHeX decodes them (see PersonalInfo5B2W2).
  * The hack's ability numbering is the official one only up to ID 298. After that it has its own order (Hospitality is 301, not
    299), continues with abilities that are not in PKHeX's own list (308-314) and adds abilities of its own (400-413: Canopy,
    Molten Core, Soul Engine, ...). The names therefore come from the ROM.
  * Forms with their own ability (Mega Heatran, Mega Magearna, Gigantamax Venusaur, ...). The personal entry of such a form only
    repeats the base species' abilities; the real one is in a table of 18-byte records in a/0/6/5 (u16 species, item, weight,
    ability, form << 8 | form it is made from, required move, 0, 0, flags), one per form. The records are found by what they
    look like (the weight in each record equals the weight in the personal entry of the form it describes), so a different
    position in a newer ROM does not matter. The ability of the record replaces the three ability slots of that form's entry.
"""
import argparse
import mmap
import os
import re
import struct
import sys
import unicodedata
import zlib

MAX_NATIONAL = 1025
RAW_SPECIES_COUNT = 1086
FIRST_EXTENDED_RAW = 710        # hack species IDs 650-709 are unused; 710.. hold the species newer than Generation 5
LAST_ORIGINAL_RAW = 649         # species IDs 1-649 are Black 2's own


# ----------------------------------------------------------------------------------------------------------------------
# NitroFS / NARC access
# ----------------------------------------------------------------------------------------------------------------------
class NitroRom:
    def __init__(self, path):
        self._f = open(path, 'rb')
        self.mm = mmap.mmap(self._f.fileno(), 0, access=mmap.ACCESS_READ)
        fnt_off, _fnt_size, fat_off, fat_size = struct.unpack_from('<IIII', self.mm, 0x40)
        self.fat = [struct.unpack_from('<II', self.mm, fat_off + 8 * i) for i in range(fat_size // 8)]
        self.files = {}
        self._read_dir(fnt_off, 0xF000, '')

    def _read_dir(self, fnt_off, dir_id, path):
        mm = self.mm
        base = struct.unpack_from('<I', mm, fnt_off + 8 * (dir_id & 0xFFF))[0]
        fid = struct.unpack_from('<H', mm, fnt_off + 8 * (dir_id & 0xFFF) + 4)[0]
        p = fnt_off + base
        while True:
            b = mm[p]
            p += 1
            if b == 0:
                break
            n = b & 0x7F
            name = bytes(mm[p:p + n]).decode('latin1')
            p += n
            if b & 0x80:
                sub = struct.unpack_from('<H', mm, p)[0]
                p += 2
                self._read_dir(fnt_off, sub, path + name + '/')
            else:
                self.files[path + name] = fid
                fid += 1

    def file(self, path):
        s, e = self.fat[self.files[path]]
        return bytes(self.mm[s:e])

    def narc(self, path):
        d = self.file(path)
        assert d[:4] == b'NARC'
        p = struct.unpack_from('<H', d, 0x0C)[0]
        assert d[p:p + 4] == b'BTAF'
        btaf_size, count = struct.unpack_from('<II', d, p + 4)
        ents = [struct.unpack_from('<II', d, p + 12 + 8 * i) for i in range(count)]
        p += btaf_size
        assert d[p:p + 4] == b'BTNF'
        p += struct.unpack_from('<I', d, p + 4)[0]
        assert d[p:p + 4] == b'GMIF'
        base = p + 8
        return [d[base + s:base + e] for s, e in ents]


# ----------------------------------------------------------------------------------------------------------------------
# Text (rolling-key 16-bit XOR, key 0x7C89 + 0x2983 per line)
# ----------------------------------------------------------------------------------------------------------------------
def decode_text_file(d):
    nsec, nlines, _total, _zero = struct.unpack_from('<HHII', d, 0)
    so = struct.unpack_from('<I', d, 12)[0]          # first section only
    out = []
    key = 0x7C89
    for k in range(nlines):
        off, ln, _flags = struct.unpack_from('<IHH', d, so + 4 + 8 * k)
        words = struct.unpack_from('<%dH' % ln, d, so + off)
        k2 = key
        chars = []
        for w in words:
            c = w ^ k2
            k2 = ((k2 << 3) | (k2 >> 13)) & 0xFFFF
            if c == 0xFFFF:
                break
            chars.append(chr(c))
        out.append(''.join(chars))
        key = (key + 0x2983) & 0xFFFF
    return out


# ----------------------------------------------------------------------------------------------------------------------
# Species ID mapping (hack ID -> National Dex number)
# ----------------------------------------------------------------------------------------------------------------------
def norm(s):
    s = unicodedata.normalize('NFKD', s)
    s = ''.join(c for c in s if not unicodedata.combining(c))
    return re.sub(r'[^a-z0-9]', '', s.lower())


def is_subsequence(small, big):
    it = iter(big)
    return all(c in it for c in small)


def build_species_map(rom_names, nat_names):
    """The hack keeps Gen 1-5 species at their National Dex number and re-numbers everything newer.
    Names are limited to 10 characters in the ROM (e.g. 'RoarngMoon'), so they are matched as subsequences."""
    mapping = {}
    # raw 1..649: identity (verified by name, apart from the Nidoran gender glyphs)
    for r in range(1, 650):
        if norm(rom_names[r]) != norm(nat_names[r]) and not rom_names[r].startswith('Nidoran'):
            raise SystemExit('Unexpected species at hack ID %d: %r vs %r' % (r, rom_names[r], nat_names[r]))
        mapping[r] = r

    free = {n for n in range(650, MAX_NATIONAL + 1)}
    by_norm = {}
    for n in free:
        by_norm.setdefault(norm(nat_names[n]), []).append(n)

    pending = []
    for r in range(FIRST_EXTENDED_RAW, RAW_SPECIES_COUNT):
        k = norm(rom_names[r])
        if not k:
            raise SystemExit('Blank species name at hack ID %d' % r)
        hits = [n for n in by_norm.get(k, []) if n in free]
        if len(hits) == 1:
            mapping[r] = hits[0]
            free.discard(hits[0])
        else:
            pending.append(r)

    for r in pending:
        k = norm(rom_names[r])
        cands = [n for n in free if norm(nat_names[n])[:3] == k[:3] and is_subsequence(k, norm(nat_names[n]))]
        if len(cands) != 1:
            raise SystemExit('Ambiguous species name %r (hack ID %d): %s' % (rom_names[r], r, [nat_names[c] for c in cands]))
        mapping[r] = cands[0]
        free.discard(cands[0])

    if free:
        raise SystemExit('National species without a hack ID: %s' % [nat_names[n] for n in sorted(free)])
    assert len(set(mapping.values())) == MAX_NATIONAL
    return mapping


# ----------------------------------------------------------------------------------------------------------------------
# Resource generation
# ----------------------------------------------------------------------------------------------------------------------
def parse_learnset(b):
    out = []
    for k in range(0, len(b) - 3, 4):
        mv, lv = struct.unpack_from('<HH', b, k)
        if mv == 0xFFFF and lv == 0xFFFF:
            break
        out.append((mv, lv))
    return out


# ----------------------------------------------------------------------------------------------------------------------
# Abilities
# ----------------------------------------------------------------------------------------------------------------------
ABILITY_NAME_BANK = 374
ABILITY_LOW = 0x18              # personal bytes 0x18-0x1A: low byte of the three abilities
ABILITY_HIGH = 0x35             # personal bytes 0x35-0x37: high byte of the three abilities (only used when the entry is tagged)
ABILITY_TAG_OFFSET = 0x39       # personal bytes 0x39-0x3B hold 'B', '2', 1 in an entry that has high bytes
ABILITY_TAG = b'B2\x01'
FORM_ABILITY_RECORD_SIZE = 18   # u16 x 9: species, item, weight, ability, form << 8 | made from, required move, 0, 0, flags
FORM_ABILITY_MIN_RUN = 5        # records come in one long run; shorter runs of look-alike data are not taken for the table


def get_abilities(p):
    """The three ability IDs of a personal entry, decoded the way the game decodes them."""
    tagged = bytes(p[ABILITY_TAG_OFFSET:ABILITY_TAG_OFFSET + 3]) == ABILITY_TAG
    return [p[ABILITY_LOW + s] | ((p[ABILITY_HIGH + s] << 8) if tagged else 0) for s in range(3)]


def set_abilities(p, value):
    """Gives all three ability slots of a personal entry the same ability (which is what a Mega form has)."""
    if value > 0xFF:
        p[ABILITY_TAG_OFFSET:ABILITY_TAG_OFFSET + 3] = ABILITY_TAG
    tagged = bytes(p[ABILITY_TAG_OFFSET:ABILITY_TAG_OFFSET + 3]) == ABILITY_TAG
    for slot in range(3):
        p[ABILITY_LOW + slot] = value & 0xFF
        if tagged:
            p[ABILITY_HIGH + slot] = value >> 8


def write_ability_names(names, pkhex_root):
    """Ability names (text bank 374), one per line, indexed by ability ID. Abilities the game does not have are named '--'."""
    text_dir = os.path.join(pkhex_root, 'PKHeX.Core', 'Resources', 'text', 'boundless')
    os.makedirs(text_dir, exist_ok=True)
    with open(os.path.join(text_dir, 'text_AbilitiesBoundless_en.txt'), 'w', encoding='utf-8', newline='\n') as f:
        f.write('\n'.join(names))


def find_form_abilities(rom, pers, species_map, ability_count):
    """Finds the hack's table of forms that have an ability of their own (Mega forms, Gigantamax forms, ...).

    The table is a run of 18-byte records inside one of the files of the narc a/0/6/5. It is found by what its records look like
    rather than by position: the species and form must exist, the ability must be one the game has, two reserved words are zero,
    and the weight in the record must equal the weight in the personal entry of that very form, which random data does not do.
    Returns a list of (raw species, form, made from form, ability, item, required move, weight).
    """
    records = []
    runs = []
    for number, member in enumerate(rom.narc('a/0/6/5')):
        count = len(member) // 2
        if count < 9 * FORM_ABILITY_MIN_RUN:
            continue
        w = struct.unpack('<%dH' % count, member[:count * 2])
        valid = [False] * count
        for i in range(count - 8):
            sp = w[i]
            if not (0 < sp < RAW_SPECIES_COUNT) or sp not in species_map or w[i + 6] or w[i + 7] or w[i + 3] >= ability_count:
                continue
            form = w[i + 4] >> 8
            p = pers[sp]
            fsi = struct.unpack_from('<H', p, 0x1C)[0]
            if form < 1 or form >= p[0x20] or fsi == 0:
                continue
            valid[i] = struct.unpack_from('<H', pers[fsi + form - 1], 0x26)[0] == w[i + 2]
        for i in range(count - 8):
            if not valid[i] or (i >= 9 and valid[i - 9]):
                continue
            length = 1
            while i + 9 * length < count - 8 and valid[i + 9 * length]:
                length += 1
            if length < FORM_ABILITY_MIN_RUN:
                continue
            runs.append((number, 2 * i, length))
            for k in range(length):
                j = i + 9 * k
                records.append((w[j], w[j + 4] >> 8, w[j + 4] & 0xFF, w[j + 3], w[j + 1], w[j + 5], w[j + 2]))
    if not records:
        raise SystemExit('The table of forms with their own ability was not found in a/0/6/5; this ROM is laid out differently.')
    return records, runs


def apply_form_abilities(table, records, species_map, nat_names, ability_names):
    """Writes the ability of every record into the personal entry of the form it describes. Returns {(national, form): ability}."""
    done = {}
    for sp, form, _from, ability, _item, _move, _weight in records:
        nat = species_map[sp]
        index = struct.unpack_from('<H', table[nat], 0x1C)[0] + form - 1
        key = (nat, form)
        if done.get(key, ability) != ability:
            raise SystemExit('%s form %d has two different abilities in the table (%s and %s)'
                             % (nat_names[nat], form, ability_names[done[key]], ability_names[ability]))
        done[key] = ability
        set_abilities(table[index], ability)
    return done


# ----------------------------------------------------------------------------------------------------------------------
# Items
# ----------------------------------------------------------------------------------------------------------------------
ITEM_POCKET_NONE = 0xFF


def write_item_resources(rom, pkhex_root, out_dir):
    """Item names and bag pockets, straight from the ROM.

    The hack keeps Black 2 / White 2's item IDs 0-638 (with the original Gen 5 names; a few slots are blanked to '???')
    and appends its own items (Mega Stones, Z-Crystals, Mints, TMs 96-125, ...). The game decides which bag pocket an item
    belongs to from bits 7-10 of the u16 at +8 of the item's 36-byte record, which is what is exported here.
    """
    names = decode_text_file(rom.narc('a/0/0/2')[64])
    records = rom.narc('a/0/2/4')
    if len(names) != len(records):
        raise SystemExit('Item name count (%d) != item record count (%d)' % (len(names), len(records)))

    pockets = bytearray()
    for i, rec in enumerate(records):
        if i == 0 or names[i] in ('???', ''):
            pockets.append(ITEM_POCKET_NONE)
            continue
        pocket = (struct.unpack_from('<H', rec, 8)[0] >> 7) & 0xF
        if pocket > 4:
            raise SystemExit('Item %d (%s) has an unknown pocket %d' % (i, names[i], pocket))
        pockets.append(pocket)

    with open(os.path.join(out_dir, 'itempocket_boundless.pkl'), 'wb') as f:
        f.write(bytes(pockets))

    text_dir = os.path.join(pkhex_root, 'PKHeX.Core', 'Resources', 'text', 'boundless')
    os.makedirs(text_dir, exist_ok=True)
    with open(os.path.join(text_dir, 'text_ItemsBoundless_en.txt'), 'w', encoding='utf-8', newline='\n') as f:
        f.write('\n'.join(names))
    write_item_sprite_map(names, pkhex_root, out_dir)
    return len(names)


def write_location_resources(rom, pkhex_root):
    """Met location names (text bank 0), straight from the ROM.

    Entries 0-153 are Black 2 / White 2's own list; the hack appends Mt. Silver, the Ultra Space areas and the whole Johto region
    (IDs 256-325, which is why PKHeX's byte-sized location tables cannot be reused).
    """
    names = decode_text_file(rom.narc('a/0/0/2')[109])
    with open(os.path.join(pkhex_root, 'PKHeX.Core', 'Resources', 'text', 'locations', 'gen5', 'text_bw2_00000_en.txt'), encoding='utf-8') as f:
        official = f.read().lstrip('\ufeff').split('\n')
    for i, name in enumerate(names):
        # The two "<trainer>'s <nickname>" placeholder entries hold raw control characters in the ROM; PKHeX writes them as text.
        if i < len(official) and '\uf000' in name:
            names[i] = official[i]
    text_dir = os.path.join(pkhex_root, 'PKHeX.Core', 'Resources', 'text', 'boundless')
    os.makedirs(text_dir, exist_ok=True)
    with open(os.path.join(text_dir, 'text_LocationsBoundless_en.txt'), 'w', encoding='utf-8', newline='\n') as f:
        f.write('\n'.join(names))
    return len(names)


def _item_key(name):
    """Name -> comparison key (case, accents and punctuation do not matter)."""
    name = unicodedata.normalize('NFKD', name)
    return re.sub(r'[^a-z0-9]', '', name.lower())


def write_item_sprite_map(names, pkhex_root, out_dir):
    """Which of PKHeX's item sprites (bitem_<id>) shows each of the hack's items.

    The hack's own items are numbered differently from the official games (the Mega Stones, for example, start at 639), so
    drawing bitem_<hack id> would show an unrelated item. IDs 0-638 are the original Black 2 / White 2 items and keep PKHeX's
    numbering; everything above is matched to the official item of the same name. 0 means "no sprite" (PKHeX then draws
    its generic item icon).
    """
    with open(os.path.join(pkhex_root, 'PKHeX.Core', 'Resources', 'text', 'items', 'text_Items_en.txt'), encoding='utf-8') as f:
        official = f.read().split('\n')
    with open(os.path.join(pkhex_root, 'PKHeX.Drawing.PokeSprite', 'Properties', 'Resources.resx'), encoding='utf-8') as f:
        sprites = {int(m) for m in re.findall(r'name="bitem_(\d+)"', f.read())}

    by_name = {}
    for i, n in enumerate(official):
        if n and n != '???' and i in sprites:
            by_name.setdefault(_item_key(n), []).append(i)

    table = []
    for i, n in enumerate(names):
        mapped = 0
        if i != 0 and n not in ('???', ''):
            if i <= 638:
                mapped = i if i in sprites else 0
            else:
                candidates = by_name.get(_item_key(n), [])
                mapped = candidates[0] if len(candidates) == 1 else 0
        table.append(mapped)

    with open(os.path.join(out_dir, 'itemsprite_boundless.pkl'), 'wb') as f:
        f.write(struct.pack('<%dH' % len(table), *table))
    shown = sum(1 for t in table if t)
    print('  item sprites: %d of %d named items map to an official sprite' % (shown, sum(1 for n in names if n not in ('???', ''))))


# ----------------------------------------------------------------------------------------------------------------------
# Moves
# ----------------------------------------------------------------------------------------------------------------------
MOVE_NAME_BANK = 403
MOVE_RECORD_SIZE = 36
MOVE_UNIMPLEMENTED_NAME = '-----'
MOVE_FILE_VERSION = 1
MOVE_TYPE_COUNT = 18          # Normal .. Fairy, in the modern order PKHeX uses (the hack renumbered the Gen 5 types too)


def write_move_resources(rom, out_dir):
    """Per-move type, category, power, accuracy, PP, priority and whether the move exists in the game.

    The hack ships the move table of the newest games (920 slots) but only implements some of the moves. Slots it has not
    implemented have a blank name ('-----') and all-zero data, so "exists" is derived from the ROM and nothing is hard-coded:
    when a later version of the hack implements more moves, running this script again is all that is needed.
    """
    records = rom.narc('a/0/2/1')
    names = decode_text_file(rom.narc('a/0/0/2')[MOVE_NAME_BANK])
    if len(names) != len(records):
        raise SystemExit('Move name count (%d) != move record count (%d)' % (len(names), len(records)))

    out = bytearray(b'BM' + struct.pack('<HHH', MOVE_FILE_VERSION, len(records), 8))
    implemented = 0
    for i, rec in enumerate(records):
        if len(rec) != MOVE_RECORD_SIZE:
            raise SystemExit('Move %d: unexpected record size %d' % (i, len(rec)))
        has_name = names[i] not in ('', MOVE_UNIMPLEMENTED_NAME)
        has_data = rec[5] != 0                      # base PP; every real move has some
        exists = i != 0 and has_name and has_data
        if i != 0 and has_name != has_data:
            print('  warning: move %d (%r) has %s but %s; treated as %s'
                  % (i, names[i], 'a name' if has_name else 'no name', 'data' if has_data else 'no data',
                     'implemented' if exists else 'not implemented'))
        mtype, category, power, accuracy, pp, priority = rec[0], rec[2], rec[3], rec[4], rec[5], rec[6]
        if exists:
            implemented += 1
            if mtype >= MOVE_TYPE_COUNT or category > 2:
                raise SystemExit('Move %d (%s): unexpected type %d / category %d' % (i, names[i], mtype, category))
        else:
            mtype = category = power = accuracy = pp = priority = 0
        out += bytes((mtype, category, power, accuracy, pp, priority, 1 if exists else 0, 0))

    with open(os.path.join(out_dir, 'movedata_boundless.pkl'), 'wb') as f:
        f.write(bytes(out))
    print('  move data: %d of %d moves exist in the game' % (implemented, len(records) - 1))
    return implemented


# ----------------------------------------------------------------------------------------------------------------------
# ARM9 (only needed to find out which icon belongs to which item)
# ----------------------------------------------------------------------------------------------------------------------
def blz_decompress(data):
    """Backward LZ ("BLZ"), the compression of Nintendo DS ARM9 binaries; `data` includes the 8-byte footer."""
    data = bytes(data)
    total = len(data)
    enc_hdr, extra = struct.unpack_from('<II', data, total - 8)
    comp_len = enc_hdr & 0xFFFFFF           # bytes (counted from the end) that are part of the compressed stream
    hdr_len = enc_hdr >> 24                 # footer length
    if not (8 <= hdr_len <= 0x40 and hdr_len <= comp_len <= total):
        return data                         # not compressed
    out = bytearray(data) + bytearray(extra)
    src = total - hdr_len
    dst = total + extra
    stop = total - comp_len
    while src > stop:
        src -= 1
        flags = out[src]
        for _ in range(8):
            if src <= stop:
                break
            if flags & 0x80:
                src -= 2
                b0, b1 = out[src], out[src + 1]
                length = (b1 >> 4) + 3
                disp = (((b1 & 0xF) << 8) | b0) + 3
                for _ in range(length):
                    dst -= 1
                    out[dst] = out[dst + disp]
            else:
                src -= 1
                dst -= 1
                out[dst] = out[src]
            flags = (flags << 1) & 0xFF
    return bytes(out)


def load_arm9(rom):
    off, _entry, _ram, size = struct.unpack_from('<IIII', rom.mm, 0x20)
    return blz_decompress(rom.mm[off:off + size])


# ----------------------------------------------------------------------------------------------------------------------
# Item icons
# ----------------------------------------------------------------------------------------------------------------------
ITEM_ICON_ARCHIVE = 'a/0/2/5'
ITEM_ICON_VERSION = 1
ICON_TILE_BYTES = 0x200                     # 32x32 pixels, 4 bits each
NO_ICON = 0xFFFF


def _icon_pair_is_valid(icons, char, pltt):
    return char < len(icons) and pltt < len(icons) and icons[char][:4] == b'RGCN' and icons[pltt][:4] == b'RLCN'


def _thumb_literal(arm9, func, index):
    """Value of the literal pool entry that the `ldr rd, [pc, #imm]` at halfword `index` of the Thumb function at file offset
    `func` loads (blocks of the binary are word aligned, so file offsets can stand in for addresses)."""
    pc = func + 2 * index
    hw = struct.unpack_from('<H', arm9, pc)[0]
    if hw & 0xF800 != 0x4800:
        raise ValueError('halfword %d of the function is not a literal load' % index)
    return struct.unpack_from('<I', arm9, ((pc + 4) & ~3) + (hw & 0xFF) * 4)[0]


def _signed32(v):
    return v - (1 << 32) if v & 0x80000000 else v


def _find_extended_item_function(arm9):
    """Finds the hack's "item ID -> extended icon index" function and reads its constants.

    The game keeps a table of icons for the original 639 items and the hack looks every later item up with a small function
    that skips the unused item IDs. Its code is position independent, so it is recognised by its instructions and its
    constants are read from its literal pool. Returns (file offset, special items, first extended item, last item) or None."""
    anchor = struct.pack('<4H', 0x0002, 0xB530, 0x2000, 0x429A)       # movs r2,r0 / push {r4,r5,lr} / movs r0,#0 / cmp r2,r3
    pos = arm9.find(anchor)
    while pos >= 0:
        func = pos - 2
        if func >= 0 and func + 2 * 22 <= len(arm9):
            hw = struct.unpack_from('<22H', arm9, func)
            literal_slots = (0, 6, 10, 11, 13)
            # older builds work out the address of the table of unused IDs (movs r4 / adds r4), newer ones load it (ldr r4)
            computed = hw[18] >> 8 == 0x24 and hw[20] >> 8 == 0x34 and hw[19] & 0xF800 == 0x4800
            loaded = hw[16] >> 8 == 0x4C
            if all(hw[k] & 0xF800 == 0x4800 for k in literal_slots) and hw[7] == 0x2001 and hw[14] == 0x2100 \
                    and (computed or loaded):
                specials = (_thumb_literal(arm9, func, 0), _thumb_literal(arm9, func, 6))
                skip = -_signed32(_thumb_literal(arm9, func, 10))           # first extended item - number of special items
                last_offset = _thumb_literal(arm9, func, 11)
                first = -_signed32(_thumb_literal(arm9, func, 13))
                if first - skip == len(specials):
                    return func, specials, first, first + last_offset
        pos = arm9.find(anchor, pos + 1)
    return None


def _bl_target(arm9, pos):
    """File offset that the Thumb `bl` at file offset `pos` calls, or None if the two halfwords are not a `bl`."""
    hi, lo = struct.unpack_from('<2H', arm9, pos)
    if hi & 0xF800 != 0xF000 or lo & 0xF800 not in (0xF800, 0xE800):
        return None
    offset = ((hi & 0x7FF) << 12) | ((lo & 0x7FF) << 1)
    if offset & 0x400000:
        offset -= 0x800000
    return pos + 4 + offset


def _icon_function_prologue_is_patched(code, start, index_func):
    """The Definitive Edition replaces the first 10 bytes of the icon function (the prologue and its `bl <index function>`) with a jump into new
    code that does something first and then replays them. This looks for that replay (push, two moves, `ldr r3,=index function` /
    `blx r3`, `ldr r3,=start` / `bx r3`) by the distance between the two addresses it loads, because the new code is in a block of its own."""
    wanted = start - index_func
    replay = struct.pack('<3H', 0xB570, 0x0005, 0x000C)               # push {r4,r5,r6,lr} / movs r5,r0 / movs r4,r1
    pos = code.find(replay)
    while pos >= 0:
        if pos + 14 <= len(code):
            hw = struct.unpack_from('<4H', code, pos + 6)
            if hw[0] >> 8 == 0x4B and hw[1] == 0x4798 and hw[2] >> 8 == 0x4B and hw[3] == 0x4718:     # ldr r3 / blx r3 / ldr r3 / bx r3
                first, second = _thumb_literal(code, pos, 3), _thumb_literal(code, pos, 5)
                if first & second & 1 and second - first == wanted:
                    return True
        pos = code.find(replay, pos + 1)
    return False


def _find_extended_icon_base(arm9, rom_image, index_func, first_ext):
    """Index (in the icon archive) of the first extended icon: the function that calls the index function adds it as a constant.

    The function is recognised by its tail (the lines after the call to the index function, which no version of the hack changes) and
    by what stands in front of it: the original prologue with the call, or the jump that the Definitive Edition put there."""
    tail = struct.pack('<4H', 0x0040, 0x18E4, 0x1900, 0xBD70)         # lsls r0,r0,#1 / adds r4,r4,r3 / adds r0,r0,r4 / pop {r4,r5,r6,pc}
    pos = arm9.find(tail)
    while pos >= 0:
        start = pos - 6                                               # cmp r0,#0 / blt <original icon table> / ldr r3,=base / <tail>
        if start >= 10 and start + 22 <= len(arm9):
            compare, branch, load = struct.unpack_from('<3H', arm9, start)
            limit = struct.unpack_from('<H', arm9, start + 14)[0]     # ldr r2,=last original item
            if compare == 0x2800 and branch >> 8 == 0xDB and load >> 8 == 0x4B and limit >> 8 == 0x4A:
                head = struct.unpack_from('<5H', arm9, start - 10)
                original = head[:3] == (0xB570, 0x0005, 0x000C) and _bl_target(arm9, start - 4) == index_func
                # ldr r3,[pc] / bx r3 / the address of the new code (Thumb) / a filler halfword that never runs
                jumped = head[:2] == (0x4B00, 0x4718) and (head[2] | head[3] << 16) & 1 \
                    and (_icon_function_prologue_is_patched(arm9, start, index_func)
                         # newer builds keep the new code in a block outside the ARM9 binary, so look through the whole ROM
                         or _icon_function_prologue_is_patched(rom_image, start, index_func))
                if (original or jumped) and _thumb_literal(arm9, start, 7) == first_ext - 1:
                    return _thumb_literal(arm9, start, 2)
        pos = arm9.find(tail, pos + 1)
    return None


def _find_explicit_icon_items(arm9):
    """Items that the hack gives a fixed icon instead of a slot of the extended icon list (the TMs 120-125 of the Definitive Edition).

    A small function takes the item ID and the icon part (0 tiles, 1 palette); for IDs in a range it returns an entry of a table that
    follows the code, 4 bytes per item (tiles, palette), and otherwise it leaves the job to the normal lookup. The range and the table
    are in its instructions. Returns {item ID: (tiles entry, palette entry)}, empty for versions without such a function."""
    found = {}
    pos = arm9.find(struct.pack('<H', 0x1A83))                        # subs r3,r0,r2
    while pos >= 0:
        k = pos - 2
        if k >= 0 and k + 20 <= len(arm9):
            hw = struct.unpack_from('<10H', arm9, k)
            # ldr r2,=first item / subs r3,r0,r2 / cmp r3,#last / bhi <normal lookup> / lsls r3,r3,#2 / adr r2,<table>
            # / adds r3,r3,r2 / lsls r1,r1,#1 / ldrh r0,[r3,r1] / bx lr
            if hw[0] >> 8 == 0x4A and hw[2] >> 8 == 0x2B and hw[3] >> 8 == 0xD8 and hw[4] == 0x009B and hw[5] >> 8 == 0xA2 \
                    and hw[6:10] == (0x189B, 0x0049, 0x5A58, 0x4770):
                first = _thumb_literal(arm9, k, 0)
                count = (hw[2] & 0xFF) + 1
                table = ((k + 2 * 5 + 4) & ~3) + (hw[5] & 0xFF) * 4
                if table + 4 * count <= len(arm9):
                    for i in range(count):
                        found[first + i] = struct.unpack_from('<HH', arm9, table + 4 * i)
        pos = arm9.find(struct.pack('<H', 0x1A83), pos + 1)
    return found


def build_item_icon_map(rom, names):
    """Returns ({item ID: (icon archive index of the tiles, index of the palette)} for every item that has an icon,
    the pair that is used for "no icon", log lines)."""
    icons = rom.narc(ITEM_ICON_ARCHIVE)
    arm9 = load_arm9(rom)
    item_count = len(names)
    log = []

    ext = _find_extended_item_function(arm9)
    if ext is None:
        raise SystemExit('the hack\'s extended-item icon function was not found in the ARM9 code')
    index_func, specials, first_ext, last_item = ext
    if last_item != item_count - 1:
        raise SystemExit('the extended items end at %d but the ROM has %d items' % (last_item, item_count))

    # 1) the original game's table: u16 (tiles, palette) per item ID, starting with the "no item" icon
    vanilla = None
    anchor = struct.pack('<8H', 2, 3, 4, 5, 6, 7, 8, 9)                # items 1-4 (Master Ball .. Poke Ball)
    pos = arm9.find(anchor)
    while pos >= 0 and vanilla is None:
        start = pos - 4
        if start >= 0 and start + 4 * first_ext <= len(arm9):
            pairs = [struct.unpack_from('<HH', arm9, start + 4 * i) for i in range(first_ext)]
            if all(_icon_pair_is_valid(icons, c, p) for c, p in pairs):
                vanilla = pairs
        pos = arm9.find(anchor, pos + 1)
    if vanilla is None:
        raise SystemExit('the original item icon table was not found in the ARM9 code')

    # 2) a few items have a fixed icon of their own (the TMs 120-125 of the Definitive Edition). The extended lookup leaves their IDs out
    explicit = {item: pair for item, pair in _find_explicit_icon_items(arm9).items()
                if first_ext <= item < item_count and names[item] not in ('???', '')}
    if explicit:
        log.append('%d items have an icon of their own (%s to %s)' % (len(explicit), names[min(explicit)], names[max(explicit)]))

    # 3) the IDs the extended lookup leaves out are the unused slots (a sorted u16 table in the code). It has to be the items named ???
    # plus the ones with an icon of their own, or the numbering of the icons that follow would be off
    unused = sorted({i for i in range(first_ext, item_count) if names[i] in ('???', '')} | set(explicit))
    packed = struct.pack('<%dH' % len(unused), *unused)              # newer builds keep it outside the ARM9 binary
    if arm9.find(packed) < 0 and rom.mm.find(packed) < 0:
        raise SystemExit('the code\'s table of unused item IDs is not the list of the items named ??? (%d)' % len(unused))

    # 4) the extended icons are consecutive (tiles, palette) pairs from `base`
    base = _find_extended_icon_base(arm9, rom.mm, index_func, first_ext)
    if base is None:
        raise SystemExit('the extended item icon offset was not found in the ARM9 code')

    mapping = {}
    for item in range(1, item_count):
        if names[item] in ('???', ''):
            continue
        if item in explicit:
            mapping[item] = explicit[item]
            continue
        if item in specials:
            idx = specials.index(item)
        elif item >= first_ext:
            idx = len(specials) + (item - first_ext) - sum(1 for u in unused if u < item)
        else:
            mapping[item] = vanilla[item]
            continue
        mapping[item] = (base + 2 * idx, base + 2 * idx + 1)
    for item, (c, p) in mapping.items():
        if not _icon_pair_is_valid(icons, c, p):
            raise SystemExit('item %d (%s) maps to an invalid icon (%d/%d)' % (item, names[item], c, p))
    return mapping, vanilla[0], log


def write_item_icon_resources(rom, names, out_dir):
    """Icons of every item, straight from the game: 32x32, 4 bits per pixel, 16 colours."""
    try:
        mapping, none_icon, log = build_item_icon_map(rom, names)
    except SystemExit as e:
        print('  item icons: SKIPPED (%s). itemicon_boundless.pkl is left as it was, so items whose icons moved in this ROM show the wrong picture' % e)
        return 0
    for line in log:
        print('  item icons: ' + line)

    icons = rom.narc(ITEM_ICON_ARCHIVE)
    blank_pair = tuple(none_icon)
    unique = {}                 # (palette, tiles) -> icon number
    order = []
    table = []
    for item in range(len(names)):
        pair = mapping.get(item)
        if pair is None or pair == blank_pair:
            table.append(NO_ICON)
            continue
        char, pltt = icons[pair[0]], icons[pair[1]]
        if char[0x10:0x14] != b'RAHC' or pltt[0x10:0x14] != b'TTLP':
            raise SystemExit('item %d: unexpected icon format' % item)
        _h, _w, depth, _unk, _tiled, size = struct.unpack_from('<HHIIII', char, 0x18)
        if depth != 3 or size != ICON_TILE_BYTES:
            raise SystemExit('item %d: icon is not 32x32 with 4 bits per pixel' % item)
        tiles = bytes(char[0x30:0x30 + ICON_TILE_BYTES])
        palette = struct.unpack_from('<16H', pltt, 0x28)       # the first of the palette's 16-colour banks is the icon's
        key = (palette, tiles)
        if key not in unique:
            unique[key] = len(order)
            order.append(key)
        table.append(unique[key])

    out = bytearray(b'BI' + struct.pack('<HHH', ITEM_ICON_VERSION, len(names), len(order)))
    out += struct.pack('<%dH' % len(table), *table)
    for palette, tiles in order:
        out += struct.pack('<16H', *palette) + tiles
    with open(os.path.join(out_dir, 'itemicon_boundless.pkl'), 'wb') as f:
        f.write(bytes(out))
    shown = sum(1 for t in table if t != NO_ICON)
    print('  item icons: %d items show one of %d distinct icons' % (shown, len(order)))
    return shown


# ----------------------------------------------------------------------------------------------------------------------
# Pokémon icons (the pictures the game shows in its boxes and party menus)
# ----------------------------------------------------------------------------------------------------------------------
POKE_ICON_ARCHIVE = 'a/0/0/7'
POKE_ICON_VERSION = 1
POKE_ICON_FIRST_ENTRY = 8       # entries 0-7: palettes, cells and animations; then a (male, female) pair of entries per icon
POKE_RECORD_SIZE = 14           # the hack's table of forms: u16 species, form, ?, icon entry, palette, ?, ?
POKE_NO_ICON = 0xFFFF
POKE_FEMALE = 1


def _poke_icon_tiles(icons, entry):
    """The 32x32 4bpp tiles of the first frame of an icon (the file holds a second frame for the bobbing animation), or None."""
    d = icons[entry]
    if len(d) < 0x30 + ICON_TILE_BYTES or d[:4] != b'RGCN' or d[0x10:0x14] != b'RAHC':
        return None
    _h, _w, depth, _unk, _tiled, size = struct.unpack_from('<HHIIII', d, 0x18)
    if depth != 3 or size < ICON_TILE_BYTES:
        return None
    return bytes(d[0x30:0x30 + ICON_TILE_BYTES])


def _poke_icon_banks(icons):
    """The 16-colour palettes the icons are drawn with (entry 0 of the archive)."""
    d = icons[0]
    if d[:4] != b'RLCN' or d[0x10:0x14] != b'TTLP':
        raise SystemExit('the icon archive does not start with a palette')
    depth, _ext, size, per = struct.unpack_from('<IIII', d, 0x18)
    if depth != 3 or per != 16 or size % 32:
        raise SystemExit('unexpected icon palette format')
    colours = struct.unpack_from('<%dH' % (size // 2), d, 0x28)
    return [colours[i:i + 16] for i in range(0, len(colours), 16)]


def _thumb_find(arm9, sig):
    """File offsets of Thumb code: `sig` lists halfwords (an int, None for any, or (mask, value) for a masked compare)."""
    first = next(i for i, s in enumerate(sig) if isinstance(s, int))
    needle = struct.pack('<H', sig[first])
    pos = arm9.find(needle)
    while pos >= 0:
        start = pos - 2 * first
        if start >= 0 and start % 2 == 0 and start + 2 * len(sig) <= len(arm9):
            hws = struct.unpack_from('<%dH' % len(sig), arm9, start)
            if all(s is None or (hw & s[0] == s[1] if isinstance(s, tuple) else hw == s) for s, hw in zip(sig, hws)):
                yield start
        pos = arm9.find(needle, pos + 1)


def _read_original_icon_code(arm9, ram):
    """Reads the numbers the original game's icon functions are built on. The hack keeps that code (it only redirects the two
    functions to its own code first), so they are the same in every version: the layout of the icon archive after the species
    (eggs, forms of the original species) and the game's palette table (one byte per icon: palette of the male in the low
    nibble, of the female in the high one)."""
    ldr = (0xF800, 0x4800)                                        # ldr rd, [pc, #imm]
    sigs = {
        'egg': [ldr, 0x2101, 0x4285, 0xD000, 0x2100, ldr, 0x1808, 0x0047, 0x3708],   # r1 = (species == Manaphy); (egg + r1) * 2 + 8
        'forms': [0x9801, 0x1980, 0x1E40, 0x0041, ldr, 0x180F],                        # (offset + form - 1) * 2 + literal
        'palette egg': [ldr, 0x2101, 0x4285, 0xD000, 0x2100, ldr, (0xF800, 0xE000)],
        'palette forms': [0x9800, 0x1901, ldr, 0x180D],
        'palette table': [ldr, 0x5D41, 0x20F0, 0x4008, 0x0500, 0x0E00, 0xBDF8],         # ldrb r1,[table, species]; high nibble
    }
    found = {}
    for name, sig in sigs.items():
        hits = list(_thumb_find(arm9, sig))
        if len(hits) != 1:
            raise SystemExit('the original game\'s icon code (%s) was not found in the ARM9' % name)
        found[name] = hits[0]
    code = {
        'manaphy': _thumb_literal(arm9, found['egg'], 0),
        'egg': _thumb_literal(arm9, found['egg'], 5),
        'forms_entry': _thumb_literal(arm9, found['forms'], 4),
        'palette_egg': _thumb_literal(arm9, found['palette egg'], 5),
        'palette_forms': _thumb_literal(arm9, found['palette forms'], 2),
        'palette_table': _thumb_literal(arm9, found['palette table'], 0) - ram,
    }
    if (code['forms_entry'] - POKE_ICON_FIRST_ENTRY) % 2 or not 0 < code['palette_table'] < len(arm9):
        raise SystemExit('the original game\'s icon constants look wrong: %s' % code)
    code['forms'] = (code['forms_entry'] - POKE_ICON_FIRST_ENTRY) // 2
    return code


def _find_icon_records(arm9, icons, banks):
    """The hack's table of forms (Mega Evolutions, regional forms, Gigantamax, ...): fourteen bytes per form -
    u16 species, form, ?, entry of the icon in the archive, palette, ?, ? - whose icons are the last ones of the archive, in the
    order of the table. Found by that structure; returns [(species, form, icon number, palette)]."""
    count = len(arm9) // 2
    v = struct.unpack_from('<%dH' % count, arm9, 0)
    step = POKE_RECORD_SIZE // 2

    def valid(i):
        return i + step <= count and 0 < v[i] < RAW_SPECIES_COUNT and 0 < v[i + 1] < 64 and v[i + 3] % 2 == 0 \
            and POKE_ICON_FIRST_ENTRY <= v[i + 3] < len(icons) and v[i + 4] < len(banks)

    best = (0, 0)
    i = 0
    while i < count - step:
        if valid(i):
            n = 1
            while valid(i + n * step) and v[i + n * step + 3] == v[i + (n - 1) * step + 3] + 2:
                n += 1
            if n > best[1]:
                best = (i, n)
            i += n * step if n > 1 else 1
        else:
            i += 1
    start, n = best
    if n < 16:
        raise SystemExit('the hack\'s table of icon forms was not found in the ARM9')
    records = [(v[start + k * step], v[start + k * step + 1], (v[start + k * step + 3] - POKE_ICON_FIRST_ENTRY) // 2,
                v[start + k * step + 4]) for k in range(n)]
    if len({(s, f) for s, f, _i, _p in records}) != n or records[-1][2] != (len(icons) - POKE_ICON_FIRST_ENTRY) // 2 - 1:
        raise SystemExit('the hack\'s table of icon forms is not the expected one (%d records)' % n)
    return records


def _find_extended_palettes(arm9, nat_of_raw, banks):
    """The hack's palette of every species newer than Generation 5: u16 per species ID from FIRST_EXTENDED_RAW on, the National
    Dex number in the low 14 bits and the palette in the top two. Found by the numbers (they are the species map)."""
    want = [nat_of_raw[r] for r in range(FIRST_EXTENDED_RAW, RAW_SPECIES_COUNT)]
    count = len(arm9) // 2
    v = struct.unpack_from('<%dH' % count, arm9, 0)
    n = len(want)
    for i in range(count - n):
        if v[i] & 0x3FFF == want[0] and v[i + 1] & 0x3FFF == want[1] \
                and all(v[i + k] & 0x3FFF == want[k] for k in range(n)):
            result = [x >> 14 for x in v[i:i + n]]
            if max(result) < len(banks):
                return result
    raise SystemExit('the hack\'s palette table of the newer species was not found in the ARM9')


def build_pokemon_icon_map(rom, species_map, pers):
    """Works out which icon and palette the game shows for every species, form and gender, by doing what the game's code does:
      * eggs have two icons (Manaphy's has its own);
      * a form listed in the hack's table of forms (every newer form, and the hack's additions to the original species) has the
        icon and palette of its record;
      * the species newer than Generation 5 have one icon each, in the order of their IDs, and a palette from the hack's table;
      * everything else works like the original game: the icon of the species, or - for a form whose sprites are not just
        recoloured - the next icon of the list of forms (offset and count are in the personal data), and the female's icon if
        the archive has one (the three Pokémon that look different as females).
    Returns a dict with the icon archive, the palettes, the default icon of every species, the variants (forms, females) that
    differ from it, and the eggs: icons are the archive's icon numbers (entry = 8 + 2 * number)."""
    icons = rom.narc(POKE_ICON_ARCHIVE)
    arm9 = load_arm9(rom)
    ram = struct.unpack_from('<I', rom.mm, 0x28)[0]
    banks = _poke_icon_banks(icons)
    code = _read_original_icon_code(arm9, ram)
    nat_of_raw = [species_map.get(r, 0) for r in range(RAW_SPECIES_COUNT)]
    records = _find_icon_records(arm9, icons, banks)
    ext_palette = _find_extended_palettes(arm9, nat_of_raw, banks)
    rec = {(s, f): (i, p) for s, f, i, p in records}
    count = RAW_SPECIES_COUNT - FIRST_EXTENDED_RAW

    def personal(raw):
        d = pers[raw]
        return struct.unpack_from('<H', d, 0x1E)[0], d[0x20], d[0x21] >> 7     # form sprite offset, form count, recoloured forms

    # the original species' forms use the icons that follow the eggs; the species newer than Generation 5 follow those
    original_forms = {r: personal(r) for r in range(1, LAST_ORIGINAL_RAW + 1) if personal(r)[1] > 1 and not personal(r)[2]}
    forms_end = max([fs + fc - 1 for fs, fc, _pf in original_forms.values()] + [0])
    ext_first = code['forms'] + forms_end
    # offset 0 of the list of forms belongs to the species with the most forms (Unown); the hack's additions to other species
    # also have offset 0 but get their icons from the table of forms - one that is in neither would show Unown's icons
    first_owner = max((r for r, (fs, _fc, _pf) in original_forms.items() if fs == 0), key=lambda r: original_forms[r][1], default=0)
    stray = set()
    if ext_first + count != records[0][2]:
        raise SystemExit('the icon archive is laid out differently than expected (newer species at %d, forms at %d)' % (ext_first, records[0][2]))

    table = arm9[code['palette_table']:code['palette_table'] + code['palette_forms'] + forms_end + 2]
    if len(table) < code['palette_forms'] + forms_end + 2:
        raise SystemExit('the game\'s palette table is truncated')

    def nibble(index, female):
        return (table[index] >> 4) if female else (table[index] & 15)

    def female_entry(icon):
        entry = POKE_ICON_FIRST_ENTRY + 2 * icon + 1
        return entry < len(icons) and len(icons[entry]) != 0

    def original(raw, form, female):
        icon, index = raw, raw
        if form:
            fs, fc, pf = personal(raw)
            if form >= fc:
                form = 0
            if not pf and form:
                if fs == 0 and raw != first_owner:
                    stray.add((raw, form))          # no icon of its own: keeps the species' icon instead of showing Unown's
                else:
                    icon, index = code['forms'] + fs + form - 1, code['palette_forms'] + fs + form
        # the female's icon is the next file; icon numbers cannot express that, so the archive entry decides
        entry_icon = (icon, female and female_entry(icon))
        return entry_icon, nibble(index, female)

    def icon_of(raw, form, female):
        """-> (icon entry pair, palette) like the game; entry pair = (icon number, uses the female's file)"""
        if (raw, form) in rec:
            i, p = rec[(raw, form)]
            return (i, False), p
        if raw >= FIRST_EXTENDED_RAW:
            return (ext_first + raw - FIRST_EXTENDED_RAW, False), ext_palette[raw - FIRST_EXTENDED_RAW]
        return original(raw, form, female)

    # icons are identified by their pixels, so the female's file and a recoloured form share one number
    pool, order = {}, []

    def number(pair):
        icon, fem = pair
        entry = POKE_ICON_FIRST_ENTRY + 2 * icon + (1 if fem else 0)
        tiles = _poke_icon_tiles(icons, entry)
        if tiles is None:
            raise SystemExit('icon entry %d is not a 32x32 4bpp icon' % entry)
        if tiles not in pool:
            pool[tiles] = len(order)
            order.append(tiles)
        return pool[tiles]

    species = [None] * RAW_SPECIES_COUNT
    variants = {}
    for raw in range(1, RAW_SPECIES_COUNT):
        if nat_of_raw[raw] == 0:
            continue
        max_form = max([personal(raw)[1] - 1] + [f for (s, f) in rec if s == raw] + [0])
        pair, palette = icon_of(raw, 0, False)
        species[raw] = (number(pair), palette)

        def chain(form, female):
            for f in ((form, 0) if form else (0,)):
                if female and (raw, f, True) in variants:
                    return variants[(raw, f, True)]
                if (raw, f, False) in variants:
                    return variants[(raw, f, False)]
            return species[raw]

        for form in range(0, max_form + 1):
            for female in (False, True):
                if form == 0 and not female:
                    continue
                pair, palette = icon_of(raw, form, female)
                want = (number(pair), palette)
                if chain(form, female) != want:
                    variants[(raw, form, female)] = want
        # forms beyond the last one the data names must behave like form 0 (what the game does)
        for form in range(max_form + 1, max_form + 4):
            for female in (False, True):
                pair, palette = icon_of(raw, form, female)
                if chain(form, female) != (number(pair), palette):
                    raise SystemExit('species %d form %d: the icon table cannot express the game\'s choice' % (raw, form))

    eggs = []                                       # the egg and Manaphy's egg follow each other
    for k in (0, 1):
        eggs.append((number((code['egg'] + k, False)), nibble(code['palette_egg'] + k, False)))
        if nibble(code['palette_egg'] + k, True) != eggs[-1][1]:
            raise SystemExit('the egg icons have different palettes for the genders')
    return {'banks': banks, 'tiles': order, 'species': species, 'variants': variants, 'eggs': eggs, 'records': len(records),
            'stray': len(stray), 'manaphy': code['manaphy']}


def _render_poke_icon(tiles, palette):
    """32x32 RGBA bytes of an icon (colour 0 is transparent)."""
    out = bytearray(32 * 32 * 4)
    for tile in range(16):
        tx, ty = (tile % 4) * 8, (tile // 4) * 8
        for y in range(8):
            for x in range(8):
                pair = tiles[tile * 32 + y * 4 + x // 2]
                c = pair & 15 if x % 2 == 0 else pair >> 4
                if c == 0:
                    continue
                rgb = palette[c]
                o = ((ty + y) * 32 + tx + x) * 4
                out[o:o + 4] = bytes(((rgb & 31) * 255 // 31, ((rgb >> 5) & 31) * 255 // 31, ((rgb >> 10) & 31) * 255 // 31, 255))
    return out


def _write_png(path, width, height, rgba):
    def chunk(tag, data):
        return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data) & 0xFFFFFFFF)
    rows = b''.join(b'\x00' + bytes(rgba[y * width * 4:(y + 1) * width * 4]) for y in range(height))
    with open(path, 'wb') as f:
        f.write(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 6, 0, 0, 0))
                + chunk(b'IDAT', zlib.compress(rows, 9)) + chunk(b'IEND', b''))


def write_icon_sheet(path, data, species_map):
    """A picture of every species' icon (National Dex order), then every form / female variant: for checking a new ROM by eye."""
    inverse = {n: r for r, n in species_map.items()}
    cells = [data['species'][inverse[nat]] for nat in range(1, MAX_NATIONAL + 1) if data['species'][inverse[nat]]]
    cells += [v for _k, v in sorted(data['variants'].items())]
    columns = 40
    rows = (len(cells) + columns - 1) // columns
    width, height = columns * 32, rows * 32
    sheet = bytearray(b'\xee\xee\xee\xff' * (width * height))
    for n, (icon, palette) in enumerate(cells):
        pixels = _render_poke_icon(data['tiles'][icon], data['banks'][palette])
        x0, y0 = (n % columns) * 32, (n // columns) * 32
        for y in range(32):
            for x in range(32):
                if pixels[(y * 32 + x) * 4 + 3]:
                    o = ((y0 + y) * width + x0 + x) * 4
                    sheet[o:o + 4] = pixels[(y * 32 + x) * 4:(y * 32 + x) * 4 + 4]
    _write_png(path, width, height, sheet)


def write_pokemon_icon_resources(rom, species_map, pers, out_dir, sheet_path=None):
    """pokeicon_boundless.pkl: the icons of every Pokémon, straight from the game (see build_pokemon_icon_map).

    Layout (little-endian): 'B' 'P', u16 version, u16 palette count, u16 icon count, u16 species count, u16 variant count,
    u16 egg icon, u16 Manaphy egg icon, u8 egg palette, u8 Manaphy egg palette, u16 0;
    16 x u16 RGB555 colours per palette; per species ID: u16 icon (0xFFFF = none), u8 palette, u8 0 (the male / genderless
    icon of form 0); per variant (sorted by species, form, gender): u16 species ID, u8 form, u8 flags (bit 0 = female), u16 icon,
    u8 palette, u8 0; then per icon 512 bytes of 32x32 4bpp tiles (4x4 tiles of 8x8 pixels)."""
    try:
        data = build_pokemon_icon_map(rom, species_map, pers)
    except SystemExit as e:
        # Icons left over from an older ROM would show the wrong pictures; without the file PKHeX draws its own sprites.
        stale = os.path.join(out_dir, 'pokeicon_boundless.pkl')
        removed = os.path.exists(stale)
        if removed:
            os.remove(stale)
        print('  Pokemon icons: SKIPPED (%s); PKHeX draws its own sprites%s'
              % (e, ' (the icon file of the previous ROM was removed)' if removed else ''))
        return 0
    banks, tiles, species, variants, eggs = data['banks'], data['tiles'], data['species'], data['variants'], data['eggs']
    out = bytearray(b'BP' + struct.pack('<HHHHH', POKE_ICON_VERSION, len(banks), len(tiles), len(species), len(variants)))
    out += struct.pack('<HHBBH', eggs[0][0], eggs[1][0], eggs[0][1], eggs[1][1], 0)
    for bank in banks:
        out += struct.pack('<16H', *bank)
    for entry in species:
        out += struct.pack('<HBB', POKE_NO_ICON, 0, 0) if entry is None else struct.pack('<HBB', entry[0], entry[1], 0)
    for (raw, form, female), (icon, palette) in sorted(variants.items()):
        out += struct.pack('<HBBHBB', raw, form, POKE_FEMALE if female else 0, icon, palette, 0)
    for t in tiles:
        out += t
    with open(os.path.join(out_dir, 'pokeicon_boundless.pkl'), 'wb') as f:
        f.write(bytes(out))
    shown = sum(1 for e in species if e is not None)
    print('  Pokemon icons: %d species, %d form / gender variants, %d distinct pictures (%d forms listed by the hack)'
          % (shown, len(variants), len(tiles), data['records']))
    if data['stray']:
        print('  Pokemon icons: warning: %d forms have no icon of their own (the species\' icon is used)' % data['stray'])
    if sheet_path:
        write_icon_sheet(sheet_path, data, species_map)
        print('  Pokemon icons: picture of all of them written to ' + sheet_path)
    return shown


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('--rom', required=True, help='Boundless Black 2 .nds (the two .partNNN files joined together)')
    ap.add_argument('--pkhex', required=True, help='path to the PKHeX repository root')
    ap.add_argument('--out', help='output directory (default: <pkhex>/PKHeX.Core/Resources/byte/boundless)')
    ap.add_argument('--icon-sheet', help='also write a PNG of all Pokemon icons, to check a new ROM by eye')
    args = ap.parse_args()

    out_dir = args.out or os.path.join(args.pkhex, 'PKHeX.Core', 'Resources', 'byte', 'boundless')
    os.makedirs(out_dir, exist_ok=True)
    res = os.path.join(args.pkhex, 'PKHeX.Core', 'Resources')

    rom = NitroRom(args.rom)
    rom_names = decode_text_file(rom.narc('a/0/0/2')[90])
    nat_names = open(os.path.join(res, 'text', 'other', 'en', 'text_Species_en.txt'), encoding='utf-8').read().split('\n')
    ability_names = decode_text_file(rom.narc('a/0/0/2')[ABILITY_NAME_BANK])

    species_map = build_species_map(rom_names, nat_names)
    inv = {n: r for r, n in species_map.items()}

    pers = rom.narc('a/0/1/6')
    learn = rom.narc('a/0/1/8')
    moves = rom.narc('a/0/2/1')

    table = [bytearray(76)]
    lsets = [[]]
    for n in range(1, MAX_NATIONAL + 1):
        r = inv[n]
        p = bytearray(pers[r])
        assert len(p) == 76
        table.append(p)
        lsets.append(parse_learnset(learn[r]))

    form_total = 0
    for n in range(1, MAX_NATIONAL + 1):
        r = inv[n]
        p = table[n]
        fc = p[0x20]
        fsi = struct.unpack_from('<H', p, 0x1C)[0]
        if fc > 1 and fsi > 0:
            struct.pack_into('<H', p, 0x1C, len(table))
            for f in range(1, fc):
                src = fsi + f - 1
                q = bytearray(pers[src])
                assert len(q) == 76
                struct.pack_into('<H', q, 0x1C, 0)
                table.append(q)
                lsets.append(parse_learnset(learn[src]))
                form_total += 1
        else:
            struct.pack_into('<H', p, 0x1C, 0)

    # Forms with an ability of their own (Mega Heatran, Gigantamax Venusaur, ...): the personal entry of such a form only repeats the
    # base species' abilities, the real one is in a table elsewhere.
    form_records, form_runs = find_form_abilities(rom, pers, species_map, len(ability_names))
    form_abilities = apply_form_abilities(table, form_records, species_map, nat_names, ability_names)

    # Every ability of every entry must be one the game has a name for, and the form abilities must read back unchanged.
    unnamed = set()
    for index, e in enumerate(table):
        for ability in get_abilities(e):
            if ability >= len(ability_names):
                raise SystemExit('Personal entry %d has the ability %d, but the game only has %d abilities' % (index, ability, len(ability_names)))
            if ability and not re.search(r'[A-Za-z0-9]', ability_names[ability]):
                unnamed.add(ability)
    for (nat, form), ability in form_abilities.items():
        entry = table[struct.unpack_from('<H', table[nat], 0x1C)[0] + form - 1]
        if get_abilities(entry) != [ability] * 3:
            raise SystemExit('The ability of %s form %d did not survive the encoding' % (nat_names[nat], form))
    if unnamed:
        print('  warning: personal data uses abilities the game has no name for: %s' % sorted(unnamed))

    with open(os.path.join(out_dir, 'personal_boundless'), 'wb') as f:
        for e in table:
            f.write(bytes(e))
    write_ability_names(ability_names, args.pkhex)
    print('  abilities: %d names; %d forms have an ability of their own (%d records in %s)'
          % (len(ability_names), len(form_abilities), len(form_records),
             ', '.join('a/0/6/5 file %d at 0x%X' % (n, o) for n, o, _ in form_runs)))

    with open(os.path.join(out_dir, 'learnset_boundless.pkl'), 'wb') as f:
        f.write(b'BL' + struct.pack('<HI', len(lsets), 0))
        for ls in lsets:
            f.write(struct.pack('<H', len(ls)))
            f.write(b''.join(struct.pack('<H', mv) for mv, _ in ls))
            f.write(bytes(lv for _, lv in ls))

    with open(os.path.join(out_dir, 'speciesmap_boundless.pkl'), 'wb') as f:
        arr = [0] * RAW_SPECIES_COUNT
        for r, n in species_map.items():
            arr[r] = n
        f.write(struct.pack('<%dH' % RAW_SPECIES_COUNT, *arr))

    with open(os.path.join(out_dir, 'movepp_boundless.pkl'), 'wb') as f:
        f.write(bytes(m[5] for m in moves))
    write_move_resources(rom, out_dir)

    write_item_resources(rom, args.pkhex, out_dir)
    write_item_icon_resources(rom, decode_text_file(rom.narc('a/0/0/2')[64]), out_dir)
    write_pokemon_icon_resources(rom, species_map, pers, out_dir, args.icon_sheet)
    print('  location names: %d' % write_location_resources(rom, args.pkhex))

    print('Wrote %d personal entries (%d species + %d form entries), %d learnsets, %d moves to %s'
          % (len(table), MAX_NATIONAL, form_total, len(lsets), len(moves), out_dir))


if __name__ == '__main__':
    sys.exit(main())
