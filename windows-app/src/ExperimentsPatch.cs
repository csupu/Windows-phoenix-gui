using System;
using System.Collections.Generic;
using System.Text;

internal sealed class ExperimentsEntry {
    public int FileOffset;
    public byte[] Visible; // What the four bytes at FileOffset must hold for the page to show.
    public bool Patched;
}

// Shows Discord's hidden Experiments page in Phoenix settings, like Vencord's Experiments plugin does in regular
// Discord. Ported from Vendicated/DiscordPhoenixPatcher (ISC license), x64 Windows part only; see LICENSE.
//
// Phoenix decides which settings panels to show with a jump table. The entry for Experiments is pointed at the
// same "visible" branch that ordinary panels use. Anything ambiguous is refused rather than guessed.
internal static partial class PatchEngine {
    private static readonly string[] PanelTitles = { "DESKTOP_EXPERIMENTS", "Build Overrides", "Developer Options" };
    private const int MaxPanels = 256;

    private sealed class JumpTable {
        public uint Rva;
        public int End;  // File offset just after the dispatch code.
        public int Index, Table, Target;
    }

    private sealed class Visibility {
        public JumpTable Table;
        public int Start, FirstPanel, Count;
        public bool Split;
    }

    private struct Reference {
        public uint At, To;
    }

    internal static ExperimentsEntry FindExperiments(byte[] file) {
        Image img = Parse(file);
        Section text = img.Named(".text", true), rodata = img.Named(".rdata", false);
        int[] panels;
        JumpTable titles = FindTitleTable(img, text, rodata, out panels);

        // The visibility table follows the title table, whose own length is not stored.
        HashSet<ulong> nearby = new HashSet<ulong>();
        for (int n = Math.Max(panels[0], Math.Max(panels[1], panels[2])) + 1; n <= MaxPanels; n++)
            nearby.Add(img.ImageBase + titles.Rva + (ulong)(n * 4));

        List<ExperimentsEntry> found = new List<ExperimentsEntry>();
        foreach (Reference r in ReferencesTo(img, text, nearby)) {
            Visibility v = ReadVisibility(img, text, Offset(text, r.At));
            if (v == null || v.Table.Rva != r.To || v.Count > MaxPanels) continue;
            int experiments = panels[0] - v.FirstPanel, overrides = panels[1] - v.FirstPanel, developer = panels[2] - v.FirstPanel;
            if (Math.Min(experiments, Math.Min(overrides, developer)) < 0 ||
                Math.Max(experiments, Math.Max(overrides, developer)) >= v.Count) continue;

            uint start, end;
            if (!TryFunction(img, text, Rva(text, v.Start), Rva(text, v.Table.End), out start, out end)) {
                // Leaf functions may have no unwind record. Keep their branches close to the switch.
                start = Math.Max(text.Rva, Rva(text, v.Start) - 128);
                end = Math.Min(text.Rva + (uint)text.Size, Rva(text, v.Table.End) + 128);
            }
            List<uint> targets = Targets(img, rodata, v.Table, start, end, v.Count);
            if (targets.Count != v.Count) continue;
            Func<uint, bool> visible = t => ReturnsTrue(file, text, t, start, v.Split);

            List<uint> restricted = new List<uint>();
            foreach (int i in new[] { overrides, developer }) if (!visible(targets[i])) restricted.Add(targets[i]);
            int source = -1;
            for (int i = 0; i < targets.Count && source < 0; i++) if (i != experiments && visible(targets[i])) source = i;
            if (restricted.Count == 0 || source < 0) continue;
            bool patched = visible(targets[experiments]);
            if (!patched && !restricted.Contains(targets[experiments])) continue;

            int table = Offset(rodata, v.Table.Rva);
            byte[] bytes = new byte[4];
            Array.Copy(file, table + (patched ? experiments : source) * 4, bytes, 0, 4);
            found.Add(new ExperimentsEntry { FileOffset = table + experiments * 4, Visible = bytes, Patched = patched });
        }
        if (found.Count != 1) throw new PatchException("The Experiments page could not be identified in this Phoenix build.");
        Log.Write("  Experiments page: file 0x" + found[0].FileOffset.ToString("X") + (found[0].Patched ? " [shown]" : " [hidden]"));
        return found[0];
    }

    private static int Offset(Section s, uint rva) { return s.Offset + (int)(rva - s.Rva); }
    private static uint Rva(Section s, int offset) { return s.Rva + (uint)(offset - s.Offset); }

    private static bool Has(byte[] f, int at, params byte[] expected) {
        return at >= 0 && Matches(f, at, f.Length, expected);
    }

    private static List<Reference> ReferencesTo(Image img, Section text, HashSet<ulong> addresses) {
        List<Reference> result = new List<Reference>();
        foreach (uint at in References(img, text, addresses))
            result.Add(new Reference { At = at, To = unchecked(at + 7 + U32(img.File, Offset(text, at) + 3)) });
        return result;
    }

    // The switch that picks a panel's title, and the panel numbers of the three titles we know.
    private static JumpTable FindTitleTable(Image img, Section text, Section rodata, out int[] panels) {
        byte[] f = img.File;
        Dictionary<uint, int> labels = new Dictionary<uint, int>();
        HashSet<ulong> addresses = new HashSet<ulong>();
        for (int t = 0; t < PanelTitles.Length; t++) {
            byte[] title = Encoding.ASCII.GetBytes(PanelTitles[t]);
            int end = rodata.Offset + rodata.Size;
            for (int i = Array.IndexOf(f, title[0], rodata.Offset, rodata.Size); i >= 0; i = Array.IndexOf(f, title[0], i + 1, end - i - 1)) {
                if (!Matches(f, i, end, title)) continue;
                labels[Rva(rodata, i)] = t;
                addresses.Add(img.ImageBase + Rva(rodata, i));
            }
        }
        List<Reference> references = ReferencesTo(img, text, addresses);
        HashSet<uint> seen = new HashSet<uint>();
        JumpTable best = null;
        panels = null;
        int matches = 0;
        foreach (Reference r in references) {
            uint start, end;
            if (labels[r.To] != 0 || !TryFunction(img, text, r.At, r.At + 7, out start, out end) || !seen.Add(start)) continue;
            List<uint>[] branches = { new List<uint>(), new List<uint>(), new List<uint>() };
            uint first = uint.MaxValue;
            foreach (Reference inside in references) {
                if (inside.At < start || inside.At + 7 > end) continue;
                branches[labels[inside.To]].Add(inside.At);
                first = Math.Min(first, inside.At);
            }
            if (Array.Exists(branches, b => b.Count == 0)) continue;
            for (int offset = Offset(text, start); offset < Offset(text, first); offset++) {
                JumpTable table = ReadJumpTable(img, text, offset);
                if (table == null || table.End > Offset(text, first)) continue;
                List<uint> targets = Targets(img, rodata, table, Rva(text, table.End), end, MaxPanels);
                if (targets.Count == 0) continue;
                int[] numbers = Array.ConvertAll(branches, b => PanelOf(b, targets));
                if (Array.IndexOf(numbers, -1) >= 0 || new HashSet<int>(numbers).Count != numbers.Length) continue;
                matches++;
                best = table;
                panels = numbers;
            }
        }
        if (matches != 1) throw new PatchException("The settings panels could not be identified in this Phoenix build.");
        return best;
    }

    // The one table entry whose branch contains every reference, or -1.
    private static int PanelOf(List<uint> references, List<uint> targets) {
        int panel = -1;
        foreach (uint at in references) {
            int nearest = -1;
            for (int i = 0; i < targets.Count; i++)
                if (targets[i] <= at && (nearest < 0 || targets[i] > targets[nearest])) nearest = i;
            if (nearest < 0 || targets.IndexOf(targets[nearest]) != targets.LastIndexOf(targets[nearest])) return -1;
            if (panel >= 0 && panel != nearest) return -1;
            panel = nearest;
        }
        return panel;
    }

    private static List<uint> Targets(Image img, Section rodata, JumpTable table, uint start, uint end, int count) {
        List<uint> targets = new List<uint>();
        if (table.Rva < rodata.Rva || table.Rva >= rodata.Rva + (uint)rodata.Size) return targets;
        int at = Offset(rodata, table.Rva), limit = rodata.Offset + rodata.Size;
        for (int i = 0; i < count && at + 4 <= limit; i++, at += 4) {
            uint target = unchecked(table.Rva + U32(img.File, at));
            if (target < start || target >= end) break;
            targets.Add(target);
        }
        return targets;
    }

    // LEA table, [RIP+disp32]; MOVSXD target, [table+index*4]; ADD target, table; JMP target
    private static JumpTable ReadJumpTable(Image img, Section text, int at) {
        byte[] f = img.File;
        if (at < text.Offset || at > text.Offset + text.Size - 17 || (f[at] & 0xFB) != 0x48 || f[at + 1] != 0x8D) return null;
        int lea = f[at + 2], rex = f[at + 7], operand = f[at + 9], sib = f[at + 10];
        int table = ((f[at] & 4) << 1) | ((lea >> 3) & 7);
        int target = ((rex & 4) << 1) | ((operand >> 3) & 7);
        int index = ((rex & 2) << 2) | ((sib >> 3) & 7);
        if ((lea & 0xC7) != 5 || (table & 7) == 5 || table == 4 || index == 4 || target == 4 || table == index || target == table) return null;
        if (!Has(f, at + 7, (byte)(0x48 | ((target >> 3) << 2) | ((index >> 3) << 1) | (table >> 3)), 0x63,
                 (byte)(4 | ((target & 7) << 3)), (byte)(0x80 | ((index & 7) << 3) | (table & 7)))) return null;
        int add = at + 11;
        byte opcode = f[add + 1];
        if (opcode != 0x01 && opcode != 0x03) return null;
        int reg = opcode == 0x01 ? table : target, rm = opcode == 0x01 ? target : table;
        if (!Has(f, add, (byte)(0x48 | ((reg >> 3) << 2) | (rm >> 3)), opcode, (byte)(0xC0 | ((reg & 7) << 3) | (rm & 7)))) return null;
        byte[] jump = target < 8 ? new byte[] { 0xFF, (byte)(0xE0 | target) } : new byte[] { 0x41, 0xFF, (byte)(0xE0 | (target & 7)) };
        if (!Has(f, add + 3, jump)) return null;
        return new JumpTable {
            Rva = unchecked(Rva(text, at) + 7 + U32(f, at + 3)), End = add + 3 + jump.Length,
            Index = index, Table = table, Target = target
        };
    }

    private static Visibility ReadVisibility(Image img, Section text, int at) {
        byte[] f = img.File;
        JumpTable t = ReadJumpTable(img, text, at);
        if (t == null || t.Index == 0 || t.Table == 0 || t.Target == 0 || at - 64 < text.Offset) return null;
        // MOV AL, 1; LEA index, [panel-first]; CMP index, limit; JA default
        // Newer builds zero-extend the panel number instead of loading AL first.
        int compare = at - 5, index = t.Index & 7, wide = t.Index >= 8 ? 1 : 0;
        int lea = compare - 3 - wide * 2, start = lea - 2;
        int operand = f[lea + wide + 1], first = -(sbyte)f[lea + wide + 2], limit = f[compare + 2];
        bool loaded = Has(f, start, 0xB0, 0x01) || Has(f, lea - 4, 0x40, 0x0F, 0xB6) || Has(f, lea - 4, 0x0F, 0xB6);
        if (loaded && (wide == 0 || f[lea] == 0x44 && f[compare - 1] == 0x41) && f[lea + wide] == 0x8D &&
            (operand & 0xF8) == (0x40 | (index << 3)) && (operand & 7) != 4 && first >= 0 && limit <= 0x7F &&
            Has(f, compare, 0x83, (byte)(0xF8 | index), (byte)limit, 0x77))
            return new Visibility { Table = t, Start = start, FirstPanel = first, Count = limit + 1 };

        // Some Windows builds choose between two adjacent tables with a flag in DL.
        int count = f[at - 3] + 1;
        first = -(sbyte)f[at - 6];
        if (t.Index != 1 || first <= 0 || count > 128 || !Has(f, at - 49, 0xF6, 0xC2, 0x01, 0x74, 0x1F) ||
            !Has(f, at - 13, 0x44, 0x0F, 0xB6, 0xC9, 0x41, 0x8D, 0x49) ||
            !Has(f, at - 5, 0x83, 0xF9, (byte)(count - 1), 0x77)) return null;
        JumpTable other = ReadJumpTable(img, text, at - 31);
        if (other == null || other.Rva != t.Rva + (uint)(count * 4)) return null;
        return new Visibility { Table = t, Start = at - 13, FirstPanel = first, Count = count, Split = true };
    }

    private static bool ReturnsTrue(byte[] f, Section text, uint target, uint function, bool split) {
        int at = Offset(text, target);
        if (Has(f, at, 0xB0, 0x01, 0xC3)) return true;
        return !split && (f[at] == 0xC3 || Has(f, Offset(text, function), 0x55, 0x48, 0x89, 0xE5) && Has(f, at, 0x5D, 0xC3));
    }
}
