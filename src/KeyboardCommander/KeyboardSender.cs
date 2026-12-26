using System.Runtime.InteropServices;

namespace KeyboardCommander;

public static class KeyboardSender
{
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct Input { public uint Type; public InputUnion Data; }
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public Keyboard Keyboard; [FieldOffset(0)] public Mouse Mouse; }
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct Mouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] data, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private static Input Key(int vk, bool up = false) => new() { Type = 1, Data = new() { Keyboard = new() { Key = (ushort)vk, Flags = up ? 2u : 0u, Extra = RawInputService.SyntheticMarker } } };
    private static void Send(Input[] inputs)
    {
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
        {
            var releases = new[] { Key(0x11, true), Key(0x12, true), Key(0x10, true) }; SendInput(3, releases, Marshal.SizeOf<Input>());
            throw new InvalidOperationException("Windows отклонила искусственный ввод. Повышение прав автоматически не выполняется.");
        }
    }
    private static async Task WaitForModifiers(CancellationToken token)
    {
        for (var i = 0; i < 60; i++)
        {
            if (new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.All(k => (GetAsyncKeyState(k) & 0x8000) == 0)) return;
            await Task.Delay(25, token).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Отпустите Ctrl, Alt, Shift и Win перед отправкой сочетания или текста.");
    }
    public static async Task Combination(int vk, Modifiers modifiers, CancellationToken token)
    {
        if (!Gesture.AllowedGlobal(vk, modifiers)) throw new InvalidOperationException("Защищённое или недопустимое сочетание не отправляется.");
        await WaitForModifiers(token).ConfigureAwait(false); token.ThrowIfCancellationRequested();
        var keys = new List<int>(); if (modifiers.HasFlag(Modifiers.Control)) keys.Add(0x11); if (modifiers.HasFlag(Modifiers.Alt)) keys.Add(0x12); if (modifiers.HasFlag(Modifiers.Shift)) keys.Add(0x10);
        Send(keys.Select(k => Key(k)).Concat([Key(vk), Key(vk, true)]).Concat(keys.AsEnumerable().Reverse().Select(k => Key(k, true))).ToArray());
    }
    public static async Task Text(string text, CancellationToken token)
    {
        if (text.Length > 4000) throw new InvalidOperationException("Слишком длинный текст назначения.");
        await WaitForModifiers(token).ConfigureAwait(false); token.ThrowIfCancellationRequested();
        var input = new List<Input>();
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c == '\n') { input.Add(Key(0x0D)); input.Add(Key(0x0D, true)); continue; }
            input.Add(new() { Type = 1, Data = new() { Keyboard = new() { Scan = c, Flags = 4, Extra = RawInputService.SyntheticMarker } } });
            input.Add(new() { Type = 1, Data = new() { Keyboard = new() { Scan = c, Flags = 6, Extra = RawInputService.SyntheticMarker } } });
        }
        if (input.Count > 0) Send(input.ToArray());
    }
    public static void Media(int vk) => Send([Key(vk), Key(vk, true)]);
}
