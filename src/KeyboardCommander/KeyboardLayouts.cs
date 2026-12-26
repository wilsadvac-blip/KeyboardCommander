namespace KeyboardCommander;

public sealed record KeyCap(string Label, string Token, int VirtualKey, double Units = 1);
public static class KeyboardLayouts
{
    private static KeyCap K(string label, int scan, int vk, double units = 1, bool extended = false) => new(label, $"SC:{(extended ? "E0:" : "")}{scan:X4}", vk, units);
    private static KeyCap Gap(double units = .4) => new("", "", 0, units);
    public static List<List<KeyCap>> Rows(LayoutKind layout)
    {
        if (layout == LayoutKind.NumberPad) return NumberPad();
        var function = new List<KeyCap> { K("Esc", 1, 0x1B), Gap(.5) };
        for (var i = 0; i < 12; i++) { function.Add(K("F" + (i + 1), i < 10 ? 0x3B + i : 0x57 + i - 10, 0x70 + i)); if (i is 3 or 7) function.Add(Gap(.4)); }
        var numbers = new List<KeyCap> { K("~", 0x29, 0xC0) };
        for (var i = 0; i < 10; i++) numbers.Add(K(i == 9 ? "0" : (i + 1).ToString(), 2 + i, i == 9 ? 0x30 : 0x31 + i));
        numbers.AddRange([K("−", 0x0C, 0xBD), K("=", 0x0D, 0xBB), K("⌫", 0x0E, 8, 1.8)]);
        var q = new List<KeyCap> { K("Tab", 0x0F, 9, 1.5) };
        foreach (var (label, scan) in "QWERTYUIOP".Select((c, i) => (c, 0x10 + i))) q.Add(K(label.ToString(), scan, label));
        q.AddRange([K("[", 0x1A, 0xDB), K("]", 0x1B, 0xDD), K("\\", 0x2B, 0xDC, 1.3)]);
        var a = new List<KeyCap> { K("Caps", 0x3A, 0x14, 1.8) };
        foreach (var (label, scan) in "ASDFGHJKL".Select((c, i) => (c, 0x1E + i))) a.Add(K(label.ToString(), scan, label));
        a.AddRange([K(";", 0x27, 0xBA), K("'", 0x28, 0xDE), K("Enter", 0x1C, 0x0D, 2)]);
        var z = new List<KeyCap> { K("Shift", 0x2A, 0x10, 2.3) };
        foreach (var (label, scan) in "ZXCVBNM".Select((c, i) => (c, 0x2C + i))) z.Add(K(label.ToString(), scan, label));
        z.AddRange([K(",", 0x33, 0xBC), K(".", 0x34, 0xBE), K("/", 0x35, 0xBF), K("Shift", 0x36, 0x10, 2.5)]);
        var bottom = new List<KeyCap> { K("Ctrl",0x1D,0x11,1.3), K("Win",0x5B,0x5B,1.2,true), K("Alt",0x38,0x12,1.2), K("Пробел",0x39,0x20,5.6), K("Alt",0x38,0x12,1.2,true), K("Win",0x5C,0x5C,1.2,true), K("Меню",0x5D,0x5D,1.2,true), K("Ctrl",0x1D,0x11,1.3,true) };
        var rows = new List<List<KeyCap>>(); if (layout != LayoutKind.Compact) rows.Add(function); rows.AddRange([numbers, q, a, z, bottom]);
        if (layout != LayoutKind.Compact)
        {
            function.AddRange([Gap(.5), K("Prt",0x37,0x2C,1,true), K("Scr",0x46,0x91), new("Pause","SC:E1:0045",0x13)]);
            numbers.AddRange([Gap(.5), K("Ins",0x52,0x2D,1,true), K("Home",0x47,0x24,1,true), K("Pg↑",0x49,0x21,1,true)]);
            q.AddRange([Gap(.5), K("Del",0x53,0x2E,1,true), K("End",0x4F,0x23,1,true), K("Pg↓",0x51,0x22,1,true)]);
            a.AddRange([Gap(.5), Gap(3)]); z.AddRange([Gap(.5), Gap(1), K("↑",0x48,0x26,1,true), Gap(1)]);
            bottom.AddRange([Gap(.5), K("←",0x4B,0x25,1,true), K("↓",0x50,0x28,1,true), K("→",0x4D,0x27,1,true)]);
        }
        if (layout == LayoutKind.Full)
        {
            var pad = NumberPad();
            for (var i = 0; i < rows.Count; i++) { rows[i].Add(Gap(.5)); rows[i].AddRange(i == 0 ? [Gap(4)] : pad[i - 1]); }
        }
        return rows;
    }
    private static List<List<KeyCap>> NumberPad() => [
        [K("Num",0x45,0x90),K("/",0x35,0x6F,1,true),K("×",0x37,0x6A),K("−",0x4A,0x6D)],
        [K("7",0x47,0x67),K("8",0x48,0x68),K("9",0x49,0x69),K("+",0x4E,0x6B)],
        [K("4",0x4B,0x64),K("5",0x4C,0x65),K("6",0x4D,0x66),Gap(1)],
        [K("1",0x4F,0x61),K("2",0x50,0x62),K("3",0x51,0x63),K("Enter",0x1C,0x0D,1,true)],
        [K("0",0x52,0x60,2),K(",",0x53,0x6E),Gap(1)] ];
}
