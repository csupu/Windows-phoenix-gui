#!/usr/bin/env python3
"""ELF64/x86-64 experiment evaluator patcher for Linux desktop builds.

Port of the PE/x64 engine in PhoenixEvalPatch.cs (Vendicated/DiscordPhoenixPatcher, ISC).
Rewrites matching evaluator functions to `mov al, 1; ret` (Rust Some(true)).
Function boundaries come from .eh_frame FDE records.
"""

import struct
import sys

TARGET_EXPERIMENTS = (
    "2026-11-phoenix-app-access",
    "2026-12-phoenix-app-access",
    "2026-12-phoenix-app-access-desktop",
    "2027-01-phoenix-app-access",
    "2027-01-phoenix-app-access-desktop",
    "2027-02-phoenix-app-access",
    "2027-02-phoenix-app-access-desktop",
    "2027-03-phoenix-app-access",
    "2027-03-phoenix-app-access-desktop",
)
RETURN_TRUE = b"\xb0\x01\xc3"

PT_LOAD = 1
PF_X = 1
SHT_STRTAB = 3
SHT_NOBITS = 8


class Image(object):
    def __init__(self, data):
        if len(data) < 64 or data[:4] != b"\x7fELF":
            raise ValueError("Expected an ELF image.")
        if data[4] != 2 or data[5] != 1:
            raise ValueError("Expected a little-endian 64-bit ELF image.")
        if struct.unpack_from("<H", data, 18)[0] != 0x3E:
            raise ValueError("Expected an x86-64 ELF image.")
        self.file = bytearray(data)
        (self.phoff, self.shoff) = struct.unpack_from("<QQ", data, 32)
        (self.phentsize, self.phnum, self.shentsize, self.shnum, self.shstrndx) = \
            struct.unpack_from("<HHHHH", data, 54)
        self.loads = []
        for i in range(self.phnum):
            off = self.phoff + i * self.phentsize
            if off + 56 > len(data):
                raise ValueError("Invalid ELF program header table.")
            p_type, p_flags, p_offset, p_vaddr, _p_paddr, p_filesz, p_memsz, _p_align = \
                struct.unpack_from("<IIQQQQQQ", data, off)
            if p_type == PT_LOAD and p_filesz > 0:
                self.loads.append((p_vaddr, p_offset, p_filesz, p_memsz, p_flags))
        if not self.loads:
            raise ValueError("No PT_LOAD segments in ELF image.")
        self.sections = []
        if self.shnum == 0 or self.shoff == 0:
            raise ValueError("ELF image has no section headers.")
        if self.shstrndx >= self.shnum or self.shoff + self.shstrndx * self.shentsize + 64 > len(data):
            raise ValueError("Invalid ELF section header string table index.")
        strtab_off = struct.unpack_from("<Q", data, self.shoff + self.shstrndx * self.shentsize + 24)[0]
        strtab_size = struct.unpack_from("<Q", data, self.shoff + self.shstrndx * self.shentsize + 32)[0]
        if strtab_off + strtab_size > len(data):
            raise ValueError("ELF section name string table outside file.")
        strtab = data[strtab_off:strtab_off + strtab_size]
        for i in range(self.shnum):
            e = self.shoff + i * self.shentsize
            if e + 64 > len(data):
                raise ValueError("Invalid ELF section header table.")
            sh_name, sh_type, sh_flags, sh_addr, sh_offset, sh_size, sh_link, sh_info, \
                sh_addralign, sh_entsize = struct.unpack_from("<IIQQQQIIQQ", data, e)
            nul = strtab.find(b"\0", sh_name) if sh_name < len(strtab) else -1
            name = strtab[sh_name:nul if nul >= 0 else len(strtab)].decode("ascii", "replace")
            if sh_type != SHT_NOBITS and sh_offset + sh_size > len(data):
                raise ValueError("ELF section outside file: " + name)
            self.sections.append({
                "name": name,
                "type": sh_type,
                "flags": sh_flags,
                "addr": sh_addr,
                "offset": sh_offset,
                "size": sh_size,
                "link": sh_link,
                "entsize": sh_entsize,
                "executable": (sh_flags & 4) != 0,
                "bytes": bytes(data[sh_offset:sh_offset + sh_size]) if sh_type != SHT_NOBITS else b"",
            })

    def named(self, prefix, executable=False):
        for exact in (True, False):
            for s in self.sections:
                match = s["name"] == prefix if exact else s["name"].startswith(prefix)
                if match and s["size"] > 0 and (not executable or s["executable"]):
                    return s
        raise ValueError("Missing ELF section " + prefix + ".")

    def vaddr_to_offset(self, addr, size=1):
        for vaddr, off, filesz, _memsz, _flags in self.loads:
            if vaddr <= addr and addr + size <= vaddr + filesz:
                return off + (addr - vaddr)
        raise ValueError("Virtual address 0x%x outside file mappings." % addr)

    def mapped(self, addr, size):
        off = self.vaddr_to_offset(addr, size)
        return bytes(self.file[off:off + size])


def u32(b, i):
    return struct.unpack_from("<I", b, i)[0]


def u64(b, i):
    return struct.unpack_from("<Q", b, i)[0]


def find_all(hay, needle):
    out = []
    start = 0
    while True:
        idx = hay.find(needle, start)
        if idx < 0:
            return out
        out.append(idx)
        start = idx + 1


def experiment_slots(img, rodata, name):
    need = name.encode("ascii")
    strings = set(rodata["addr"] + o for o in find_all(rodata["bytes"], need))
    if not strings:
        raise ValueError("Missing experiment string: " + name)
    slots = set()
    for seg in img.sections:
        if seg["executable"] or seg["size"] == 0:
            continue
        b = seg["bytes"]
        align = (-seg["addr"]) % 8
        for off in range(align, len(b) - 15, 8):
            if u32(b, off + 8) != len(need) or u32(b, off + 12) != 0:
                continue
            if u64(b, off) in strings:
                slots.add(seg["addr"] + off)
    if not slots:
        raise ValueError("Missing experiment slots for " + name)

    image_end = max(rodata["addr"] + rodata["size"],
                    max((s["addr"] + s["size"] for s in img.sections if s["size"] > 0), default=0))

    def is_data_pointer(p):
        return rodata["addr"] <= p < image_end

    precursors = []
    for seg in img.sections:
        if seg["executable"] or seg["size"] == 0:
            continue
        b = seg["bytes"]
        for slot in slots:
            if not (seg["addr"] <= slot < seg["addr"] + seg["size"]):
                continue
            offset = slot - seg["addr"]
            for step in (1, 2):
                prev = offset - step * 16
                if prev < 0 or prev > len(b) - 16:
                    break
                length = u32(b, prev + 8)
                if length == 0 or length > 256 or u32(b, prev + 12) != 0:
                    break
                if not is_data_pointer(u64(b, prev)):
                    break
                precursors.append(seg["addr"] + prev)
    slots.update(precursors)

    definitions = set(slots)
    for seg in img.sections:
        if seg["executable"] or seg["size"] == 0:
            continue
        b = seg["bytes"]
        align = (-seg["addr"]) % 8
        for off in range(align, len(b) - 7, 8):
            if u64(b, off) in definitions:
                slots.add(seg["addr"] + off)
    return slots


def x64_references(text, slots):
    out = []
    b = text["bytes"]
    for opcode in (0x8B, 0x8D):
        for i in range(1, len(b) - 6):
            if b[i] != opcode or b[i - 1] not in (0x48, 0x4C):
                continue
            if (b[i + 1] & 0xC7) != 5:
                continue
            pc = text["addr"] + (i - 1)
            target = pc + 7 + struct.unpack_from("<i", b, i + 2)[0]
            if target in slots:
                out.append(i - 1)
    return out


def uleb128(b, pos):
    val = 0
    shift = 0
    while True:
        if pos >= len(b):
            raise ValueError("Truncated ULEB128 in .eh_frame.")
        byte = b[pos]
        pos += 1
        val |= (byte & 0x7F) << shift
        if not (byte & 0x80):
            return val, pos
        shift += 7


def sleb128(b, pos):
    val = 0
    shift = 0
    while True:
        if pos >= len(b):
            raise ValueError("Truncated SLEB128 in .eh_frame.")
        byte = b[pos]
        pos += 1
        val |= (byte & 0x7F) << shift
        shift += 7
        if not (byte & 0x80):
            if byte & 0x40:
                val -= 1 << shift
            return val, pos


def decode_encoded_pointer(b, pos, enc, pc):
    fmt = enc & 0x0F
    app = enc & 0x70
    if enc == 0xFF:
        return None, pos
    if fmt in (0x01, 0x09):
        reader = sleb128 if fmt == 0x09 else uleb128
        raw, pos = reader(b, pos)
    elif fmt in (0x02, 0x0A):
        raw = struct.unpack_from("<h" if fmt == 0x0A else "<H", b, pos)[0]
        pos += 2
    elif fmt in (0x03, 0x0B):
        raw = struct.unpack_from("<i" if fmt == 0x0B else "<I", b, pos)[0]
        pos += 4
    elif fmt in (0x04, 0x0C):
        raw = struct.unpack_from("<q" if fmt == 0x0C else "<Q", b, pos)[0]
        pos += 8
    else:
        raise ValueError("Unsupported .eh_frame pointer format 0x%x." % fmt)
    if app == 0x10:
        return pc + raw, pos
    if app == 0x00:
        return raw, pos
    raise ValueError("Unsupported .eh_frame pointer application 0x%x." % app)


def eh_frame_ranges(img):
    """Return sorted (begin, end) function ranges decoded from .eh_frame."""
    try:
        eh = img.named(".eh_frame")
    except ValueError:
        return []
    b = eh["bytes"]
    base = eh["addr"]
    cies = {}
    ranges = []
    pos = 0
    while pos + 4 <= len(b):
        length = u32(b, pos)
        if length == 0:
            break
        if length == 0xFFFFFFFF:
            raise ValueError("64-bit .eh_frame lengths are not supported.")
        end_rec = pos + 4 + length
        if end_rec > len(b) or length < 4:
            break
        id_pos = pos + 4
        cie_id = u32(b, id_pos)
        if cie_id == 0:
            ver = b[id_pos + 4]
            aug_start = id_pos + 5
            nul = b.find(b"\0", aug_start, end_rec)
            if nul < 0:
                break
            aug = b[aug_start:nul].decode("ascii", "replace")
            p = nul + 1
            if ver == 1:
                _code_align, p = uleb128(b, p)
                _data_align, p = sleb128(b, p)
                _ret_reg, p = uleb128(b, p)
            elif ver in (3, 4, 6):
                p += 1  # address_size
                p += 1  # segment_selector_size
                _code_align, p = uleb128(b, p)
                _data_align, p = sleb128(b, p)
                _ret_reg, p = uleb128(b, p)
            else:
                raise ValueError("Unsupported CIE version %d." % ver)
            fde_enc = 0x00
            if aug.startswith("z"):
                aug_len, p = uleb128(b, p)
                aug_end = p + aug_len
                for ch in aug[1:]:
                    if ch == "R":
                        fde_enc = b[p]
                        p += 1
                    elif ch == "L":
                        p += 1
                    elif ch == "P":
                        p_enc = b[p]
                        p += 1
                        _, p = decode_encoded_pointer(b, p, p_enc, base + p)
                    elif ch == "S":
                        pass
                p = aug_end
            cies[pos] = fde_enc
        else:
            cie_pos = id_pos - cie_id
            if cie_pos not in cies:
                raise ValueError("FDE references unknown CIE at 0x%x." % cie_pos)
            enc = cies[cie_pos]
            p = id_pos + 4
            begin, p = decode_encoded_pointer(b, p, enc, base + p)
            size, p = decode_encoded_pointer(b, p, enc & 0x0F, base + p)
            if begin is not None and size is not None and size > 0:
                ranges.append((begin, begin + size))
        pos = end_rec
    ranges.sort()
    return ranges


def function_start(img, text, addr, ranges, ref_size=7):
    for begin, end in ranges:
        if begin <= addr and addr + ref_size <= end:
            if begin < text["addr"] or end > text["addr"] + text["size"]:
                break
            if begin + len(RETURN_TRUE) > end:
                break
            return begin
    raise ValueError("No .eh_frame function boundary for reference at 0x%x." % addr)


def find_evaluators(img):
    text = img.named(".text", True)
    rodata = img.named(".rodata")
    ranges = eh_frame_ranges(img)
    evaluators = set()
    present = False
    for name in TARGET_EXPERIMENTS:
        try:
            slots = experiment_slots(img, rodata, name)
        except ValueError as e:
            if str(e).startswith("Missing experiment"):
                continue
            raise
        present = True
        print("  %s: %d slot(s)" % (name, len(slots)))
        for ref_off in x64_references(text, slots):
            evaluators.add(function_start(img, text, text["addr"] + ref_off, ranges))
    if not present:
        raise ValueError("No target experiment descriptor found in this binary.")
    if not evaluators:
        raise ValueError("No evaluator functions found.")
    return sorted(evaluators)


def patch_bytes(data, write_patches):
    img = Image(data)
    evaluators = find_evaluators(img)
    count = 0
    for addr in evaluators:
        off = img.vaddr_to_offset(addr, len(RETURN_TRUE))
        patched = bytes(img.file[off:off + len(RETURN_TRUE)]) == RETURN_TRUE
        print("  evaluator vaddr 0x%X file 0x%X [%s]" %
              (addr, off, "already patched" if patched else "unpatched"))
        if not patched:
            count += 1
            if write_patches:
                img.file[off:off + len(RETURN_TRUE)] = RETURN_TRUE
    return bytes(img.file), count


def main(argv):
    if len(argv) < 2 or (argv[0] == "--check" and len(argv) != 2) or \
            (argv[0] != "--check" and len(argv) != 2):
        print("PhoenixEvalPatchLinux - ELF64/x86-64 experiment evaluator patcher")
        print()
        print("  python3 PhoenixEvalPatchLinux.py --check <input>")
        print("  python3 PhoenixEvalPatchLinux.py <input> <output>")
        return 1
    check = argv[0] == "--check"
    in_path = argv[1] if check else argv[0]
    try:
        with open(in_path, "rb") as f:
            data = f.read()
        result, count = patch_bytes(data, not check)
        if check:
            return 0
        out_path = argv[1]
        if os.path.realpath(in_path) == os.path.realpath(out_path):
            print("ERROR: Input and output must be different paths.", file=sys.stderr)
            return 1
        with open(out_path, "wb") as f:
            f.write(result)
        print("Wrote patched image (%d patch(es)): %s" % (count, out_path))
        return 0
    except Exception as e:
        print("ERROR: %s" % e, file=sys.stderr)
        return 2


import os

if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
