using System.Runtime.InteropServices;

namespace RemoteControl;

/// <summary>模擬滑鼠鍵盤,並記住按住的按鍵,斷線時可全部放開。</summary>
sealed class InputSimulator
{
    readonly HashSet<string> _heldKeys = [];
    readonly HashSet<int> _heldButtons = [];

    /// <param name="x">0~1,相對於主螢幕寬度</param>
    /// <param name="y">0~1,相對於主螢幕高度</param>
    public void MoveMouse(double x, double y)
    {
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
        int px = Math.Clamp((int)(x * width), 0, width - 1);
        int py = Math.Clamp((int)(y * height), 0, height - 1);
        // 換算成 SendInput 的 0~65535 座標,取像素中央避免捨入誤差
        Send(Mouse(MOVE | ABSOLUTE, (int)((px + 0.5) * 65536 / width), (int)((py + 0.5) * 65536 / height)));
    }

    public void MouseButton(int button, bool down)
    {
        uint? flag = (button, down) switch
        {
            (0, true) => 0x0002, (0, false) => 0x0004, // 左鍵
            (2, true) => 0x0008, (2, false) => 0x0010, // 右鍵
            (1, true) => 0x0020, (1, false) => 0x0040, // 中鍵
            _ => null,
        };
        if (flag == null) return;
        if (down) _heldButtons.Add(button); else _heldButtons.Remove(button);
        Send(Mouse(flag.Value));
    }

    public void Wheel(int dx, int dy)
    {
        if (dy != 0) Send(Mouse(0x0800, data: dy));
        if (dx != 0) Send(Mouse(0x1000, data: dx));
    }

    /// <param name="code">瀏覽器的 KeyboardEvent.code</param>
    public void Key(string code, bool down)
    {
        if (!KeyCodes.TryGetValue(code, out ushort vk)) return;
        if (down) _heldKeys.Add(code); else _heldKeys.Remove(code);
        Send(Keyboard(vk, down, ExtendedKeys.Contains(code)));
    }

    public void TypeText(string text)
    {
        var inputs = new List<INPUT>();
        foreach (char c in text.ReplaceLineEndings("\n"))
        {
            if (c is '\n' or '\t')
            {
                ushort vk = KeyCodes[c == '\n' ? "Enter" : "Tab"];
                inputs.Add(Keyboard(vk, true, false));
                inputs.Add(Keyboard(vk, false, false));
            }
            else
            {
                inputs.Add(UnicodeKey(c, true));
                inputs.Add(UnicodeKey(c, false));
            }
        }
        Send([.. inputs]);
    }

    public void ReleaseAll()
    {
        foreach (var code in _heldKeys.ToArray()) Key(code, false);
        foreach (var button in _heldButtons.ToArray()) MouseButton(button, false);
    }

    static readonly Dictionary<string, ushort> KeyCodes = BuildKeyCodes();

    static Dictionary<string, ushort> BuildKeyCodes()
    {
        var map = new Dictionary<string, ushort>
        {
            ["Backspace"] = 0x08, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["NumpadEnter"] = 0x0D,
            ["Pause"] = 0x13, ["CapsLock"] = 0x14, ["Escape"] = 0x1B, ["Space"] = 0x20,
            ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["End"] = 0x23, ["Home"] = 0x24,
            ["ArrowLeft"] = 0x25, ["ArrowUp"] = 0x26, ["ArrowRight"] = 0x27, ["ArrowDown"] = 0x28,
            ["PrintScreen"] = 0x2C, ["Insert"] = 0x2D, ["Delete"] = 0x2E,
            ["MetaLeft"] = 0x5B, ["MetaRight"] = 0x5C, ["ContextMenu"] = 0x5D,
            ["NumpadMultiply"] = 0x6A, ["NumpadAdd"] = 0x6B, ["NumpadSubtract"] = 0x6D,
            ["NumpadDecimal"] = 0x6E, ["NumpadDivide"] = 0x6F, ["NumLock"] = 0x90, ["ScrollLock"] = 0x91,
            ["ShiftLeft"] = 0xA0, ["ShiftRight"] = 0xA1, ["ControlLeft"] = 0xA2, ["ControlRight"] = 0xA3,
            ["AltLeft"] = 0xA4, ["AltRight"] = 0xA5,
            ["Semicolon"] = 0xBA, ["Equal"] = 0xBB, ["Comma"] = 0xBC, ["Minus"] = 0xBD, ["Period"] = 0xBE,
            ["Slash"] = 0xBF, ["Backquote"] = 0xC0, ["BracketLeft"] = 0xDB, ["Backslash"] = 0xDC,
            ["BracketRight"] = 0xDD, ["Quote"] = 0xDE, ["IntlBackslash"] = 0xE2,
        };
        for (int i = 0; i < 26; i++) map["Key" + (char)('A' + i)] = (ushort)(0x41 + i);
        for (int i = 0; i < 10; i++) map["Digit" + i] = (ushort)(0x30 + i);
        for (int i = 0; i < 10; i++) map["Numpad" + i] = (ushort)(0x60 + i);
        for (int i = 1; i <= 12; i++) map["F" + i] = (ushort)(0x6F + i);
        return map;
    }

    static readonly HashSet<string> ExtendedKeys =
    [
        "NumpadEnter", "PageUp", "PageDown", "End", "Home", "ArrowLeft", "ArrowUp", "ArrowRight", "ArrowDown",
        "PrintScreen", "Insert", "Delete", "MetaLeft", "MetaRight", "ContextMenu", "NumpadDivide", "NumLock",
        "ControlRight", "AltRight",
    ];

    const uint MOVE = 0x0001, ABSOLUTE = 0x8000;

    static INPUT Mouse(uint flags, int x = 0, int y = 0, int data = 0) =>
        new() { type = 0, mouse = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags } };

    static INPUT Keyboard(ushort vk, bool down, bool extended) => new()
    {
        type = 1,
        keyboard = new KEYBDINPUT
        {
            wVk = vk,
            wScan = (ushort)MapVirtualKey(vk, 0),
            dwFlags = (extended ? 1u : 0) | (down ? 0 : 2u),
        },
    };

    static INPUT UnicodeKey(char c, bool down) =>
        new() { type = 1, keyboard = new KEYBDINPUT { wScan = c, dwFlags = 4u | (down ? 0 : 2u) } };

    static void Send(params INPUT[] inputs) =>
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

    [StructLayout(LayoutKind.Explicit)]
    struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mouse;
        [FieldOffset(8)] public KEYBDINPUT keyboard;
    }

#pragma warning disable CS0649 // time 與 dwExtraInfo 固定為 0
    struct MOUSEINPUT { public int dx, dy, mouseData; public uint dwFlags, time; public nint dwExtraInfo; }
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }
#pragma warning restore CS0649

    [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
}
