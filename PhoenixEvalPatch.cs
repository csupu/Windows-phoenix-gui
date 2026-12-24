using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// PE/x64 experiment evaluator patcher for Windows desktop builds.
// Ported from Vendicated/DiscordPhoenixPatcher (ISC license); see LICENSE and README.md.
// Rewrites target evaluators to `mov al, 1; ret` (Rust Some(true)).
internal static class PhoenixEvalPatch {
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
    private static readonly byte[] ReturnTrue = { 0xB0, 0x01, 0xC3 };

    private sealed class Section {
        public string Name;
        public uint Rva;
        public uint Offset;
        public ulong Address;
        public bool Executable;
        public byte[] Bytes;
    }

    private sealed class Image {
        public byte[] File;
        public ulong ImageBase;
        public uint ExceptionRva;
        public uint ExceptionSize;
        public readonly List<Section> Sections = new List<Section>();

        public Section Named(string name, bool executable = false) {
            foreach (Section s in Sections)
                if (s.Name == name && s.Bytes.Length > 0 && (!executable || s.Executable)) return s;
            throw new InvalidDataException("Missing PE section " + name + ".");
        }

        public byte[] Mapped(uint rva, int size) {
            foreach (Section s in Sections) {
                if (rva >= s.Rva && (ulong)rva + (ulong)size <= (ulong)s.Rva + (ulong)s.Bytes.Length) {
                    byte[] b = new byte[size];
                    Array.Copy(s.Bytes, rva - s.Rva, b, 0, size);
                    return b;
                }
            }
            throw new InvalidDataException("PE data outside section at RVA 0x" + rva.ToString("X") + ".");
        }

        public int RvaToFileOffset(uint rva) {
            foreach (Section s in Sections)
                if (rva >= s.Rva && rva < s.Rva + s.Bytes.Length)
                    return (int)(s.Offset + (rva - s.Rva));
            throw new InvalidDataException("RVA outside file at 0x" + rva.ToString("X") + ".");
        }
    }

    private static uint U32(byte[] b, int i) {
        return (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));
    }

    private static ulong U64(byte[] b, int i) {
        return U32(b, i) | ((ulong)U32(b, i + 4) << 32);
    }

    private static Image Parse(byte[] file) {
        if (file.Length < 64 || file[0] != 'M' || file[1] != 'Z')
            throw new InvalidDataException("Expected a PE image.");
        int pe = (int)U32(file, 0x3C);
        if (pe + 24 + 112 + 16 * 8 > file.Length || U32(file, pe) != 0x4550 ||
            (U32(file, pe + 24) & 0xFFFF) != 0x20B || (U32(file, pe + 4) & 0xFFFF) != 0x8664)
            throw new InvalidDataException("Expected a 64-bit x64 PE image.");
        Image img = new Image { File = file };
        int opt = pe + 24;
        img.ImageBase = U64(file, opt + 24);
        int count = (ushort)U32(file, pe + 6);
        int table = opt + (ushort)U32(file, pe + 20);
        if (table + count * 40 > file.Length) throw new InvalidDataException("Invalid PE section table.");
        img.ExceptionRva = U32(file, opt + 112 + 3 * 8);
        img.ExceptionSize = U32(file, opt + 112 + 3 * 8 + 4);
        for (int i = 0; i < count; i++) {
            int e = table + i * 40;
            int nul = Array.IndexOf(file, (byte)0, e, 8);
            uint rawSize = U32(file, e + 16);
            uint offset = U32(file, e + 20);
            uint size = Math.Min(U32(file, e + 8), rawSize);
            if ((ulong)offset + size > (ulong)file.Length)
                throw new InvalidDataException("PE section outside file.");
            Section s = new Section {
                Name = Encoding.ASCII.GetString(file, e, nul < 0 ? 8 : nul - e),
                Rva = U32(file, e + 12),
                Offset = offset,
                Address = img.ImageBase + U32(file, e + 12),
                Executable = (U32(file, e + 36) & 0x20000000) != 0,
                Bytes = new byte[size]
            };
            Array.Copy(file, offset, s.Bytes, 0, (int)size);
            img.Sections.Add(s);
        }
        return img;
    }

    private static List<int> FindAll(byte[] hay, byte[] needle) {
        List<int> res = new List<int>();
        for (int i = 0; i <= hay.Length - needle.Length; i++) {
            if (hay[i] != needle[0] || hay[i + 1] != needle[1]) continue;
            bool ok = true;
            for (int j = 2; j < needle.Length; j++)
                if (hay[i + j] != needle[j]) { ok = false; break; }
            if (ok) res.Add(i);
        }
        return res;
    }

    private static HashSet<ulong> ExperimentSlots(Image img, Section rodata, string name) {
        byte[] need = Encoding.ASCII.GetBytes(name);
        HashSet<ulong> strings = new HashSet<ulong>();
        foreach (int o in FindAll(rodata.Bytes, need)) strings.Add(rodata.Address + (ulong)o);
        if (strings.Count == 0) throw new InvalidDataException("Missing experiment string: " + name);

        HashSet<ulong> slots = new HashSet<ulong>();
        foreach (Section seg in img.Sections) {
            if (seg.Executable || seg.Bytes.Length == 0) continue;
            int align = (int)((8 - (seg.Address % 8)) % 8);
            for (int off = align; off <= seg.Bytes.Length - 16; off += 8) {
                if (U32(seg.Bytes, off + 8) != (uint)need.Length) continue;
                if (U32(seg.Bytes, off + 12) != 0) continue;
                if (strings.Contains(U64(seg.Bytes, off))) slots.Add(seg.Address + (ulong)off);
            }
        }
        if (slots.Count == 0) throw new InvalidDataException("Missing experiment slots for " + name);

        // Descriptors may place inline slice fields before the name field.
        ulong imageEnd = rodata.Address + (ulong)rodata.Bytes.Length;
        foreach (Section seg in img.Sections)
            if (!seg.Executable && seg.Bytes.Length > 0)
                imageEnd = Math.Max(imageEnd, seg.Address + (ulong)seg.Bytes.Length);
        Func<ulong, bool> isDataPointer = p => p >= rodata.Address && p < imageEnd;
        List<ulong> precursors = new List<ulong>();
        foreach (Section seg in img.Sections) {
            if (seg.Executable || seg.Bytes.Length == 0) continue;
            foreach (ulong slot in slots) {
                if (slot < seg.Address || slot >= seg.Address + (ulong)seg.Bytes.Length) continue;
                int offset = (int)(slot - seg.Address);
                for (int step = 1; step <= 2; step++) {
                    int prev = offset - step * 16;
                    if (prev < 0 || prev > seg.Bytes.Length - 16) break;
                    uint len = U32(seg.Bytes, prev + 8);
                    if (len == 0 || len > 256 || U32(seg.Bytes, prev + 12) != 0) break;
                    if (!isDataPointer(U64(seg.Bytes, prev))) break;
                    precursors.Add(seg.Address + (ulong)prev);
                }
            }
        }
        foreach (ulong p in precursors) slots.Add(p);

        // Follow one level of pointer-table indirection.
        HashSet<ulong> definitions = new HashSet<ulong>(slots);
        foreach (Section seg in img.Sections) {
            if (seg.Executable || seg.Bytes.Length == 0) continue;
            int align = (int)((8 - (seg.Address % 8)) % 8);
            for (int off = align; off <= seg.Bytes.Length - 8; off += 8)
                if (definitions.Contains(U64(seg.Bytes, off))) slots.Add(seg.Address + (ulong)off);
        }
        return slots;
    }

    private static List<int> X64References(Section text, HashSet<ulong> slots) {
        List<int> ranges = new List<int>();
        byte[] b = text.Bytes;
        foreach (byte opcode in new byte[] { 0x8B, 0x8D }) {
            for (int i = 1; i <= b.Length - 6; i++) {
                if (b[i] != opcode) continue;
                byte prefix = b[i - 1];
                if (prefix != 0x48 && prefix != 0x4C) continue;
                if ((b[i + 1] & 0xC7) != 5) continue;
                ulong pc = text.Address + (ulong)(i - 1);
                ulong target = pc + 7 + U32(b, i + 2);
                if (slots.Contains(target)) ranges.Add(i - 1);
            }
        }
        return ranges;
    }

    private static uint FunctionStart(Image img, Section text, int refOffset, int refSize) {
        byte[] pdata = img.Mapped(img.ExceptionRva, (int)img.ExceptionSize);
        int count = (int)(img.ExceptionSize / 12);
        uint refRva = (uint)((text.Address + (ulong)refOffset) - img.ImageBase);
        uint refEnd = refRva + (uint)refSize;
        int lo = 0, hi = count;
        while (lo < hi) {
            int mid = (lo + hi) / 2;
            if (U32(pdata, mid * 12) <= refRva) lo = mid + 1; else hi = mid;
        }
        int idx = lo - 1;
        if (idx < 0) throw new InvalidDataException("No function boundary for reference at RVA 0x" + refRva.ToString("X"));
        uint begin = U32(pdata, idx * 12);
        uint end = U32(pdata, idx * 12 + 4);
        uint unwind = U32(pdata, idx * 12 + 8);
        if (refEnd > end) throw new InvalidDataException("Reference crosses function boundary.");

        HashSet<uint> seen = new HashSet<uint>();
        while (seen.Add(unwind)) {
            byte[] info = img.Mapped(unwind, 4);
            if ((info[0] >> 3) != 4) break;
            uint slotRva = unwind + 4 + (uint)(((info[2] + 1) & ~1) * 2);
            byte[] chained = img.Mapped(slotRva, 12);
            begin = U32(chained, 0);
            end = U32(chained, 4);
            unwind = U32(chained, 8);
        }
        ulong start = img.ImageBase + begin;
        if (start < text.Address || img.ImageBase + end > text.Address + (ulong)text.Bytes.Length ||
            begin + ReturnTrue.Length > end)
            throw new InvalidDataException("Function outside patchable .text range.");
        return begin;
    }

    private static SortedSet<uint> FindEvaluators(Image img) {
        Section code = img.Named(".text", true);
        Section rodata = img.Named(".rdata");
        SortedSet<uint> evaluators = new SortedSet<uint>();
        bool present = false;
        foreach (string name in TargetExperiments) {
            HashSet<ulong> slots;
            try { slots = ExperimentSlots(img, rodata, name); }
            catch (InvalidDataException e) {
                if (e.Message.StartsWith("Missing experiment", StringComparison.Ordinal)) continue;
                throw;
            }
            present = true;
            Console.WriteLine("  " + name + ": " + slots.Count + " slot(s)");
            foreach (int refOff in X64References(code, slots))
                evaluators.Add(FunctionStart(img, code, refOff, 7));
        }
        if (!present) throw new InvalidDataException("No target experiment descriptor found in this binary.");
        if (evaluators.Count == 0) throw new InvalidDataException("No evaluator functions found.");
        return evaluators;
    }

    internal static byte[] PatchBytes(byte[] input, bool writePatches, out int count) {
        Image img = Parse((byte[])input.Clone());
        SortedSet<uint> evaluators = FindEvaluators(img);
        count = 0;
        foreach (uint rva in evaluators) {
            int off = img.RvaToFileOffset(rva);
            bool patched = img.File[off] == ReturnTrue[0] && img.File[off + 1] == ReturnTrue[1] &&
                           img.File[off + 2] == ReturnTrue[2];
            Console.WriteLine("  evaluator RVA 0x" + rva.ToString("X") + " file 0x" + off.ToString("X") +
                              (patched ? " [already patched]" : " [unpatched]"));
            if (!patched) {
                count++;
                if (writePatches) Array.Copy(ReturnTrue, 0, img.File, off, ReturnTrue.Length);
            }
        }
        return img.File;
    }

    private static int Main(string[] args) {
        if (args.Length < 2 || args[0] != "--check" && args.Length != 2) {
            Console.WriteLine("PhoenixEvalPatch - PE/x64 experiment evaluator patcher");
            Console.WriteLine();
            Console.WriteLine("  PhoenixEvalPatch.exe <input.exe> <output.exe>");
            Console.WriteLine("  PhoenixEvalPatch.exe --check <input.exe>");
            return 1;
        }
        try {
            bool check = args[0] == "--check";
            string inPath = check ? args[1] : args[0];
            int count;
            byte[] result = PatchBytes(File.ReadAllBytes(inPath), !check, out count);
            if (check) return 0;
            string outPath = args[1];
            if (string.Equals(Path.GetFullPath(inPath), Path.GetFullPath(outPath), StringComparison.OrdinalIgnoreCase)) {
                Console.Error.WriteLine("Input and output must be different paths.");
                return 1;
            }
            File.WriteAllBytes(outPath, result);
            Console.WriteLine("Wrote patched image (" + count + " patch(es)): " + outPath);
            return 0;
        } catch (Exception e) {
            Console.Error.WriteLine("ERROR: " + e.Message);
            return 2;
        }
    }
}
