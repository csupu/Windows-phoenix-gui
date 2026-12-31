using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// PE/x64 experiment evaluator patcher.
// Ported from Vendicated/DiscordPhoenixPatcher (ISC license) by PhoenixEvalPatch contributors; see LICENSE.
// Rewrites target evaluators to `mov al, 1; ret` (Rust Some(true)).
//
// Discord.exe is well over 500 MB, so sections are views into one buffer and the image is patched in place.
internal sealed class PatchException : Exception {
    public PatchException(string message) : base(message) { }
}

internal sealed class Evaluator {
    public uint Rva;
    public int FileOffset;
    public bool Patched;
}

internal static partial class PatchEngine {
    // Add new identifiers here when a Discord build renames its access experiment.
    private static readonly string[] TargetExperiments = {
        "2026-11-phoenix-app-access",
        "2026-12-phoenix-app-access",
        "2026-12-phoenix-app-access-desktop",
        "2027-01-phoenix-app-access",
        "2027-01-phoenix-app-access-desktop",
        "2027-02-phoenix-app-access",
        "2027-02-phoenix-app-access-desktop",
        "2027-03-phoenix-app-access",
        "2027-03-phoenix-app-access-desktop"
    };
    internal static readonly byte[] ReturnTrue = { 0xB0, 0x01, 0xC3 };

    // Known builds have two. Many more means the scan matched unrelated code, and patching it would break Discord.
    private const int MaxEvaluators = 8;

    private sealed class Section {
        public string Name;
        public uint Rva;
        public int Offset;
        public int Size;
        public ulong Address;
        public bool Executable;
    }

    private sealed class Image {
        public byte[] File;
        public ulong ImageBase;
        public uint ExceptionRva;
        public uint ExceptionSize;
        public readonly List<Section> Sections = new List<Section>();

        public Section Named(string name, bool executable) {
            foreach (Section s in Sections)
                if (s.Name == name && s.Size > 0 && s.Executable == executable) return s;
            throw new PatchException("Missing PE section " + name + ".");
        }

        public int ToOffset(uint rva, uint size) {
            foreach (Section s in Sections)
                if (rva >= s.Rva && (ulong)rva + size <= (ulong)s.Rva + (ulong)s.Size)
                    return s.Offset + (int)(rva - s.Rva);
            throw new PatchException("PE data outside any section at RVA 0x" + rva.ToString("X") + ".");
        }
    }

    private static uint U32(byte[] b, int i) {
        return (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));
    }

    private static ulong U64(byte[] b, int i) {
        return U32(b, i) | ((ulong)U32(b, i + 4) << 32);
    }

    private static Image Parse(byte[] file) {
        if (file.Length < 64 || file[0] != 'M' || file[1] != 'Z') throw new PatchException("Not a Windows program (no MZ header).");
        uint peOffset = U32(file, 0x3C);
        if ((ulong)peOffset + 24 + 112 + 16 * 8 > (ulong)file.Length) throw new PatchException("Truncated PE header.");
        int pe = (int)peOffset;
        int opt = pe + 24;
        if (U32(file, pe) != 0x4550 || (U32(file, opt) & 0xFFFF) != 0x20B || (U32(file, pe + 4) & 0xFFFF) != 0x8664)
            throw new PatchException("Only the 64-bit (x64) Discord build is supported.");
        Image img = new Image { File = file, ImageBase = U64(file, opt + 24) };
        int count = (ushort)U32(file, pe + 6);
        int table = opt + (ushort)U32(file, pe + 20);
        if (table + count * 40 > file.Length) throw new PatchException("Invalid PE section table.");
        img.ExceptionRva = U32(file, opt + 112 + 3 * 8);
        img.ExceptionSize = U32(file, opt + 112 + 3 * 8 + 4);
        for (int i = 0; i < count; i++) {
            int e = table + i * 40;
            int nul = Array.IndexOf(file, (byte)0, e, 8);
            uint size = Math.Min(U32(file, e + 8), U32(file, e + 16));
            uint offset = U32(file, e + 20);
            if ((ulong)offset + size > (ulong)file.Length)
                throw new PatchException("PE section outside the file. Discord may still be updating.");
            img.Sections.Add(new Section {
                Name = Encoding.ASCII.GetString(file, e, nul < 0 ? 8 : nul - e),
                Rva = U32(file, e + 12),
                Offset = (int)offset,
                Size = (int)size,
                Address = img.ImageBase + U32(file, e + 12),
                Executable = (U32(file, e + 36) & 0x20000000) != 0
            });
        }
        return img;
    }

    private static bool Matches(byte[] b, int at, int end, byte[] needle) {
        if (at + needle.Length > end) return false;
        for (int i = 0; i < needle.Length; i++) if (b[at + i] != needle[i]) return false;
        return true;
    }

    // Every {pointer, length} slice in non-executable data that names a target experiment.
    private static HashSet<ulong> ExperimentSlots(Image img, Section rodata) {
        byte[] f = img.File;
        Dictionary<ulong, List<string>> strings = new Dictionary<ulong, List<string>>();
        byte[][] names = new byte[TargetExperiments.Length][];
        for (int i = 0; i < names.Length; i++) names[i] = Encoding.ASCII.GetBytes(TargetExperiments[i]);
        int rodataEnd = rodata.Offset + rodata.Size;
        for (int i = rodata.Offset; i < rodataEnd - 4; i++) {
            if (f[i] != '2' || f[i + 1] != '0' || f[i + 2] != '2') continue;
            for (int n = 0; n < names.Length; n++) {
                if (!Matches(f, i, rodataEnd, names[n])) continue;
                ulong address = rodata.Address + (ulong)(i - rodata.Offset);
                List<string> at;
                if (!strings.TryGetValue(address, out at)) strings[address] = at = new List<string>();
                at.Add(TargetExperiments[n]);
            }
        }

        HashSet<ulong> slots = new HashSet<ulong>();
        SortedDictionary<string, int> found = new SortedDictionary<string, int>(StringComparer.Ordinal);
        ulong dataEnd = 0;
        foreach (Section s in img.Sections) {
            if (s.Executable || s.Size == 0) continue;
            dataEnd = Math.Max(dataEnd, s.Address + (ulong)s.Size);
            int end = s.Offset + s.Size;
            for (int o = s.Offset + Align(s); o <= end - 16; o += 8) {
                uint length = U32(f, o + 8);
                if (length == 0 || length > 256 || U32(f, o + 12) != 0) continue;
                List<string> at;
                if (!strings.TryGetValue(U64(f, o), out at)) continue;
                foreach (string name in at) {
                    if (name.Length != length) continue;
                    slots.Add(s.Address + (ulong)(o - s.Offset));
                    int c;
                    found.TryGetValue(name, out c);
                    found[name] = c + 1;
                }
            }
        }
        if (slots.Count == 0)
            throw new PatchException("No known Phoenix access check was found in this Discord build. " +
                                     "Discord may have renamed or removed it, so PhoenixReady needs an update.");
        foreach (KeyValuePair<string, int> kv in found) Log.Write("  " + kv.Key + ": " + kv.Value + " descriptor(s)");

        // Descriptors may place inline slice fields before the name field.
        List<ulong> precursors = new List<ulong>();
        foreach (ulong slot in slots) {
            foreach (Section s in img.Sections) {
                if (s.Executable || slot < s.Address || slot >= s.Address + (ulong)s.Size) continue;
                int at = s.Offset + (int)(slot - s.Address);
                for (int step = 1; step <= 2; step++) {
                    int prev = at - step * 16;
                    if (prev < s.Offset) break;
                    uint length = U32(f, prev + 8);
                    ulong pointer = U64(f, prev);
                    if (length == 0 || length > 256 || U32(f, prev + 12) != 0) break;
                    if (pointer < rodata.Address || pointer >= dataEnd) break;
                    precursors.Add(slot - (ulong)(step * 16));
                }
            }
        }
        slots.UnionWith(precursors);

        // Follow one level of pointer-table indirection.
        HashSet<ulong> definitions = new HashSet<ulong>(slots);
        foreach (Section s in img.Sections) {
            if (s.Executable || s.Size == 0) continue;
            int end = s.Offset + s.Size;
            for (int o = s.Offset + Align(s); o <= end - 8; o += 8)
                if (definitions.Contains(U64(f, o))) slots.Add(s.Address + (ulong)(o - s.Offset));
        }
        return slots;
    }

    private static int Align(Section s) {
        return (int)((8 - (s.Address % 8)) % 8);
    }

    // RVAs of `mov/lea r64, [rip+disp32]` instructions that point at a slot.
    private static List<uint> References(Image img, Section text, HashSet<ulong> slots) {
        List<uint> refs = new List<uint>();
        byte[] f = img.File;
        ulong min = ulong.MaxValue, max = 0;
        foreach (ulong s in slots) { min = Math.Min(min, s); max = Math.Max(max, s); }
        int end = text.Offset + text.Size;
        for (int i = text.Offset; i <= end - 7; i++) {
            byte rex = f[i];
            if (rex != 0x48 && rex != 0x4C) continue;
            byte opcode = f[i + 1];
            if ((opcode != 0x8B && opcode != 0x8D) || (f[i + 2] & 0xC7) != 5) continue;
            ulong target = text.Address + (ulong)(i - text.Offset) + 7 + (ulong)(long)(int)U32(f, i + 3);
            if (target >= min && target <= max && slots.Contains(target)) refs.Add(text.Rva + (uint)(i - text.Offset));
        }
        return refs;
    }

    private static uint FunctionStart(Image img, Section text, uint refRva) {
        uint begin, end;
        if (!TryFunction(img, text, refRva, refRva + 7, out begin, out end) || begin + ReturnTrue.Length > end)
            throw new PatchException("No patchable function around the reference at RVA 0x" + refRva.ToString("X") + ".");
        return begin;
    }

    // Bounds of the function that contains [from, to), following chained unwind records to its real start.
    private static bool TryFunction(Image img, Section text, uint from, uint to, out uint begin, out uint end) {
        begin = end = 0;
        byte[] f = img.File;
        int pdata = img.ToOffset(img.ExceptionRva, img.ExceptionSize);
        int lo = 0, hi = (int)(img.ExceptionSize / 12);
        while (lo < hi) {
            int mid = (lo + hi) / 2;
            if (U32(f, pdata + mid * 12) <= from) lo = mid + 1; else hi = mid;
        }
        if (lo == 0) return false;
        int entry = pdata + (lo - 1) * 12;
        begin = U32(f, entry);
        end = U32(f, entry + 4);
        uint unwind = U32(f, entry + 8);
        if (to > end) return false;
        HashSet<uint> seen = new HashSet<uint>();
        while (seen.Add(unwind)) {
            int info = img.ToOffset(unwind, 4);
            if ((f[info] >> 3) != 4) break; // UNW_FLAG_CHAININFO
            int chained = img.ToOffset(unwind + 4 + (uint)(((f[info + 2] + 1) & ~1) * 2), 12);
            begin = U32(f, chained);
            end = U32(f, chained + 4);
            unwind = U32(f, chained + 8);
        }
        return begin >= text.Rva && (ulong)end <= (ulong)text.Rva + (ulong)text.Size;
    }

    internal static List<Evaluator> Scan(byte[] file) {
        Image img = Parse(file);
        Section text = img.Named(".text", true);
        HashSet<ulong> slots = ExperimentSlots(img, img.Named(".rdata", false));
        SortedSet<uint> starts = new SortedSet<uint>();
        foreach (uint r in References(img, text, slots)) starts.Add(FunctionStart(img, text, r));
        if (starts.Count == 0) throw new PatchException("The Phoenix access check was found, but no code uses it.");
        if (starts.Count > MaxEvaluators)
            throw new PatchException("Found " + starts.Count + " candidate functions, expected at most " + MaxEvaluators +
                                     ". Refusing to patch this Discord build.");
        List<Evaluator> result = new List<Evaluator>();
        foreach (uint rva in starts) {
            int off = img.ToOffset(rva, (uint)ReturnTrue.Length);
            Evaluator ev = new Evaluator { Rva = rva, FileOffset = off, Patched = Matches(file, off, file.Length, ReturnTrue) };
            Log.Write("  evaluator RVA 0x" + rva.ToString("X") + " file 0x" + off.ToString("X") +
                      (ev.Patched ? " [patched]" : " [unpatched]"));
            result.Add(ev);
        }
        return result;
    }

    // Patches `file` in place and returns how many evaluators changed.
    internal static int Apply(byte[] file, List<Evaluator> evaluators) {
        int count = 0;
        foreach (Evaluator ev in evaluators) {
            if (ev.Patched) continue;
            Array.Copy(ReturnTrue, 0, file, ev.FileOffset, ReturnTrue.Length);
            count++;
        }
        return count;
    }
}
