#!/usr/bin/env python3
"""PhoenixReady for Linux - one-click ELF64/x86-64 evaluator patch installer.

Single self-contained file: embeds the ELF engine ported from PhoenixEvalPatch.cs
(Vendicated/DiscordPhoenixPatcher, ISC; see LICENSE). No third-party packages.

Usage:
  python3 PhoenixReadyLinux.py [install|restore|check|help] [--dir <folder>]
      [--no-processes] [--no-shortcut] [--no-launch]
"""

import os
import re
import signal
import stat
import struct
import subprocess
import sys
import time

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
SHT_NOBITS = 8


# ---------------------------------------------------------------- ELF engine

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
            p_type, _flags, p_offset, p_vaddr, _paddr, p_filesz, p_memsz, _align = \
                struct.unpack_from("<IIQQQQQQ", data, off)
            if p_type == PT_LOAD and p_filesz > 0:
                self.loads.append((p_vaddr, p_offset, p_filesz, p_memsz))
        if not self.loads:
            raise ValueError("No PT_LOAD segments in ELF image.")
        self.sections = []
        if self.shnum == 0 or self.shoff == 0:
            raise ValueError("ELF image has no section headers.")
        if self.shstrndx >= self.shnum or self.shoff + self.shstrndx * self.shentsize + 64 > len(data):
            raise ValueError("Invalid ELF section header string table index.")
        str_off = struct.unpack_from("<Q", data, self.shoff + self.shstrndx * self.shentsize + 24)[0]
        str_size = struct.unpack_from("<Q", data, self.shoff + self.shstrndx * self.shentsize + 32)[0]
        if str_off + str_size > len(data):
            raise ValueError("ELF section name string table outside file.")
        strtab = data[str_off:str_off + str_size]
        for i in range(self.shnum):
            e = self.shoff + i * self.shentsize
            if e + 64 > len(data):
                raise ValueError("Invalid ELF section header table.")
            sh_name, sh_type, sh_flags, sh_addr, sh_offset, sh_size, _link, _info, \
                _align, _entsize = struct.unpack_from("<IIQQQQIIQQ", data, e)
            nul = strtab.find(b"\0", sh_name) if sh_name < len(strtab) else -1
            name = strtab[sh_name:nul if nul >= 0 else len(strtab)].decode("ascii", "replace")
            if sh_type != SHT_NOBITS and sh_offset + sh_size > len(data):
                raise ValueError("ELF section outside file: " + name)
            self.sections.append({
                "name": name,
                "type": sh_type,
                "addr": sh_addr,
                "size": sh_size,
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
        for vaddr, off, filesz, _memsz in self.loads:
            if vaddr <= addr and addr + size <= vaddr + filesz:
                return off + (addr - vaddr)
        raise ValueError("Virtual address 0x%x outside file mappings." % addr)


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
    if fmt in (0x01, 0x09):
        raw, pos = (sleb128 if fmt == 0x09 else uleb128)(b, pos)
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
    b = img.named(".eh_frame")["bytes"]
    base = img.named(".eh_frame")["addr"]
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
                _ca, p = uleb128(b, p)
                _da, p = sleb128(b, p)
                _rr, p = uleb128(b, p)
            elif ver in (3, 4, 6):
                p += 2
                _ca, p = uleb128(b, p)
                _da, p = sleb128(b, p)
                _rr, p = uleb128(b, p)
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
            addr = text["addr"] + ref_off
            found = False
            for begin, end in ranges:
                if begin <= addr and addr + 7 <= end:
                    if begin >= text["addr"] and end <= text["addr"] + text["size"] \
                            and begin + len(RETURN_TRUE) <= end:
                        evaluators.add(begin)
                        found = True
                    break
            if not found:
                raise ValueError("No .eh_frame function boundary for reference at 0x%x." % addr)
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


# ------------------------------------------------------------------ installer

def discord_config_root():
    xdg = os.environ.get("XDG_CONFIG_HOME")
    base = xdg if xdg else os.path.join(os.path.expanduser("~"), ".config")
    return os.path.join(base, "discord")


def version_key(name):
    m = re.search(r"(\d+)\.(\d+)\.(\d+)$", name)
    if not m:
        return 0
    a, b, c = (int(x) for x in m.groups())
    return (a << 40) | (b << 20) | c


def latest_folder(root, prefix):
    if not os.path.isdir(root):
        return None
    matches = [os.path.join(root, d) for d in os.listdir(root)
               if d.startswith(prefix + "-") and os.path.isdir(os.path.join(root, d))]
    if not matches:
        return None
    keyed = [(version_key(os.path.basename(p)), os.path.getmtime(p), p) for p in matches]
    keyed.sort()
    return keyed[-1][2]


def is_elf(path):
    try:
        with open(path, "rb") as f:
            return f.read(4) == b"\x7fELF"
    except OSError:
        return False


def find_binary(folder):
    for name in ("Discord", "discord", "Phoenix", "phoenix"):
        p = os.path.join(folder, name)
        if os.path.isfile(p) and not os.path.islink(p) and is_elf(p):
            return p
    return None


def discover():
    root = discord_config_root()
    for prefix in ("phoenix", "app"):
        folder = latest_folder(root, prefix)
        if folder:
            binary = find_binary(folder)
            if binary:
                return folder, binary
    home = os.path.expanduser("~")
    extras = ["/opt/discord", "/usr/share/discord", "/usr/lib/discord",
              os.path.join(home, ".local", "share", "discord"), root]
    for folder in extras:
        if os.path.isdir(folder):
            binary = find_binary(folder)
            if binary:
                return folder, binary
    sub = latest_folder(root, "phoenix") or latest_folder(root, "app")
    return (sub, None) if sub else (root, None)


def proc_exe(pid):
    try:
        return os.readlink("/proc/%d/exe" % pid)
    except OSError:
        return None


def stop_discord(root, target, self_pid):
    killed = 0
    target_real = os.path.realpath(target) if target else None
    for entry in os.listdir("/proc"):
        if not entry.isdigit():
            continue
        pid = int(entry)
        if pid == self_pid:
            continue
        exe = proc_exe(pid)
        if not exe:
            continue
        try:
            with open("/proc/%d/cmdline" % pid, "rb") as f:
                cmd = f.read().lower()
        except OSError:
            cmd = b""
        match = exe.startswith(root) or (target_real and os.path.realpath(exe) == target_real) \
            or (b"discord" in cmd and b"python" not in cmd.split(b"\0")[0].lower()) \
            or b"phoenix" in cmd
        if not match:
            continue
        try:
            os.kill(pid, signal.SIGTERM)
            killed += 1
        except OSError:
            pass
    if killed:
        for _ in range(20):
            alive = 0
            for entry in os.listdir("/proc"):
                if not entry.isdigit():
                    continue
                pid = int(entry)
                exe = proc_exe(pid)
                if exe and (exe.startswith(root) or (target_real and exe == target_real)):
                    alive += 1
            if alive == 0:
                break
            time.sleep(0.25)
        print("Closed %d Discord process(es)." % killed)
    return killed


def set_desktop_entry(target):
    app_dir = os.path.join(os.path.expanduser("~"), ".local", "share", "applications")
    if not os.path.isdir(app_dir):
        return
    for name in ("discord.desktop", "phoenix.desktop"):
        path = os.path.join(app_dir, name)
        if not os.path.isfile(path):
            continue
        with open(path, "r", encoding="utf-8", errors="replace") as f:
            text = f.read()
        line = 'Exec="%s" %%U' % target
        if re.search(r"(?m)^Exec=", text):
            text = re.sub(r"(?m)^Exec=.*$", lambda _m: line, text, count=1)
        else:
            text += line + "\n"
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        print("Desktop entry -> " + path)
        return


def atomic_write(path, data, mode):
    tmp = path + ".ready.tmp"
    with open(tmp, "wb") as f:
        f.write(data)
    os.chmod(tmp, mode)
    os.replace(tmp, path)


def install(binary, stop_procs, change_shortcut, launch):
    orig = binary + ".orig"
    mode = stat.S_IMODE(os.stat(binary).st_mode)
    with open(binary, "rb") as f:
        original = f.read()
    patched, count = patch_bytes(original, True)
    if count == 0:
        print("Evaluators already patched.")
    if stop_procs:
        stop_discord(os.path.dirname(os.path.dirname(binary)), binary, os.getpid())
    if not os.path.exists(orig):
        with open(orig, "wb") as f:
            f.write(original)
        os.chmod(orig, mode)
        print("Backup written: " + orig)
    else:
        print("Existing backup kept: " + orig)
    if count > 0:
        atomic_write(binary, patched, mode)
        print("Patched %d evaluator(s)." % count)
    with open(binary, "rb") as f:
        _verify, remaining = patch_bytes(f.read(), False)
    print("Verify: " + ("OK (all evaluators patched)" if remaining == 0
                        else "FAILED (%d unpatched)" % remaining))
    if remaining != 0:
        raise ValueError("Patch verification failed.")
    if change_shortcut:
        set_desktop_entry(binary)
    if launch:
        subprocess.Popen([binary], start_new_session=True)
        print("Launched " + binary)


def restore(binary, stop_procs, change_shortcut):
    orig = binary + ".orig"
    if not os.path.isfile(orig):
        raise ValueError("Backup not found: " + orig)
    mode = stat.S_IMODE(os.stat(binary).st_mode)
    if stop_procs:
        stop_discord(os.path.dirname(os.path.dirname(binary)), binary, os.getpid())
    with open(orig, "rb") as f:
        original = f.read()
    atomic_write(binary, original, mode)
    _data, unpatched = patch_bytes(original, False)
    print("Restored original binary (%d evaluator(s) unpatched)." % unpatched)
    if change_shortcut:
        set_desktop_entry(binary)


def check(binary):
    with open(binary, "rb") as f:
        _data, count = patch_bytes(f.read(), False)
    print("Status: " + ("patched" if count == 0 else "%d evaluator(s) unpatched" % count))


def print_help():
    print("PhoenixReady for Linux - one-click Phoenix evaluator patch installer")
    print()
    print("  python3 PhoenixReadyLinux.py [install|restore|check|help] [options]")
    print()
    print("  install   Patch the latest Discord/Phoenix ELF, close processes, back up,")
    print("            verify, update desktop entry, and launch it.")
    print("  restore   Restore <binary>.orig.")
    print("  check     Read-only evaluator status report.")
    print("  --dir <folder>      Target a specific version folder.")
    print("  --no-processes      Do not close Discord processes.")
    print("  --no-shortcut       Do not edit the desktop entry.")
    print("  --no-launch         Do not start the client after install.")


def main(argv):
    command = "install"
    explicit_dir = None
    stop_procs = True
    change_shortcut = True
    launch = True
    i = 0
    while i < len(argv):
        a = argv[i]
        if a == "--dir" and i + 1 < len(argv):
            i += 1
            explicit_dir = argv[i]
        elif a == "--no-processes":
            stop_procs = False
        elif a == "--no-shortcut":
            change_shortcut = False
        elif a == "--no-launch":
            launch = False
        elif a in ("install", "restore", "check", "help"):
            command = a
        else:
            print("Unknown argument: " + a, file=sys.stderr)
            return 1
        i += 1
    if command == "help":
        print_help()
        return 0
    result = 0
    try:
        folder, binary = (explicit_dir, None) if explicit_dir else discover()
        if explicit_dir:
            binary = find_binary(explicit_dir)
        print("Target folder: " + str(folder))
        if binary is None:
            raise ValueError("No Discord/Phoenix ELF found in " + str(folder))
        print("Image: " + binary)
        if command == "check":
            check(binary)
        elif command == "restore":
            restore(binary, stop_procs, change_shortcut)
        else:
            install(binary, stop_procs, change_shortcut, launch)
    except Exception as e:
        print("ERROR: %s" % e, file=sys.stderr)
        result = 2
    if not argv:
        print()
        print("Press Enter to close this window...")
        try:
            sys.stdin.readline()
        except (EOFError, KeyboardInterrupt):
            pass
    return result


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
