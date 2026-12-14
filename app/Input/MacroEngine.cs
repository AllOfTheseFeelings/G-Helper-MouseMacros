using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GHelper.Input
{
    public enum MacroMode
    {
        Once = 0,     // play one time per press
        Hold = 1,     // loop while the button is held
        Toggle = 2,   // first press starts looping, second press stops
    }

    public enum MacroStepKind { Down, Up, Wait, Text }

    public readonly record struct MacroStep(MacroStepKind Kind, Keys Key = Keys.None, int Ms = 0, string? Text = null);

    public sealed class Macro
    {
        public required Keys Trigger { get; init; }
        public required MacroMode Mode { get; init; }
        public required IReadOnlyList<MacroStep> Steps { get; init; }
    }

    /// <summary>
    /// Records and plays keyboard macros bound to F13–F24.
    ///
    /// Bind a mouse button to F13–F24 (Mouse settings → Bindings → Keyboard group); the
    /// mouse sends that key, a low-level keyboard hook swallows it and plays the macro.
    /// Macros are stored in config.json as plain text scripts ("mouse_macro_F13") so they
    /// can be edited by hand.
    ///
    /// Script syntax (one command per line, '#' starts a comment):
    ///   down &lt;key&gt;     press and hold a key
    ///   up &lt;key&gt;       release a key
    ///   press &lt;key&gt;    tap a key (down, 15 ms, up)
    ///   wait &lt;ms&gt;      pause
    ///   type &lt;text&gt;    type literal text (Unicode)
    /// Keys use System.Windows.Forms.Keys names plus friendly aliases (Ctrl, LShift, RAlt, Win,
    /// Enter, Esc, 0-9, a-z, LButton/RButton/MButton/XButton1/XButton2 for mouse buttons).
    /// </summary>
    public static class MacroEngine
    {
        public const Keys FirstTrigger = Keys.F13;
        public const Keys LastTrigger = Keys.F24;
        const int PressHoldMs = 15;
        const int MinLoopMs = 15;

        public static IEnumerable<Keys> Triggers =>
            Enumerable.Range((int)FirstTrigger, LastTrigger - FirstTrigger + 1).Select(k => (Keys)k);

        public static bool IsTrigger(Keys key) => key >= FirstTrigger && key <= LastTrigger;

        static string ScriptConfigKey(Keys trigger) => "mouse_macro_" + trigger;
        static string ModeConfigKey(Keys trigger) => "mouse_macro_mode_" + trigger;

        // ───────────────────────── storage ─────────────────────────

        public static string GetScript(Keys trigger) => AppConfig.GetString(ScriptConfigKey(trigger)) ?? "";

        public static MacroMode GetMode(Keys trigger)
        {
            int mode = AppConfig.Get(ModeConfigKey(trigger), 0);
            return Enum.IsDefined(typeof(MacroMode), mode) ? (MacroMode)mode : MacroMode.Once;
        }

        public static void Save(Keys trigger, string script, MacroMode mode)
        {
            if (string.IsNullOrWhiteSpace(script))
            {
                AppConfig.Remove(ScriptConfigKey(trigger));
                AppConfig.Remove(ModeConfigKey(trigger));
            }
            else
            {
                AppConfig.Set(ScriptConfigKey(trigger), script.Replace("\r\n", "\n").Trim());
                AppConfig.Set(ModeConfigKey(trigger), (int)mode);
            }
            Reload();
        }

        static volatile Dictionary<Keys, Macro> macros = new();

        public static bool HasMacro(Keys trigger) => macros.ContainsKey(trigger);

        public static int StepCount(Keys trigger) =>
            macros.TryGetValue(trigger, out var m) ? m.Steps.Count(s => s.Kind != MacroStepKind.Wait) : 0;

        public static void Reload()
        {
            var loaded = new Dictionary<Keys, Macro>();
            foreach (var trigger in Triggers)
            {
                string script = GetScript(trigger);
                if (string.IsNullOrWhiteSpace(script)) continue;
                var steps = Parse(script, out var errors);
                foreach (var err in errors) Logger.WriteLine($"Macro {trigger}: {err}");
                if (steps.Count == 0) continue;
                loaded[trigger] = new Macro { Trigger = trigger, Mode = GetMode(trigger), Steps = steps };
            }

            // Stop anything playing from the old definitions
            StopAll();
            macros = loaded;
            Logger.WriteLine($"Macros loaded: {string.Join(", ", loaded.Keys)}");
            UpdateHook();
        }

        // ───────────────────────── script parsing ─────────────────────────

        static readonly Dictionary<string, Keys> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Ctrl"] = Keys.LControlKey, ["Control"] = Keys.LControlKey, ["LCtrl"] = Keys.LControlKey, ["RCtrl"] = Keys.RControlKey,
            ["Shift"] = Keys.LShiftKey, ["LShift"] = Keys.LShiftKey, ["RShift"] = Keys.RShiftKey,
            ["Alt"] = Keys.LMenu, ["LAlt"] = Keys.LMenu, ["RAlt"] = Keys.RMenu,
            ["Win"] = Keys.LWin,
            ["Enter"] = Keys.Return, ["Esc"] = Keys.Escape, ["Del"] = Keys.Delete, ["Ins"] = Keys.Insert,
            ["PgUp"] = Keys.PageUp, ["PgDn"] = Keys.PageDown, ["CapsLock"] = Keys.CapsLock,
            ["Backspace"] = Keys.Back, ["PrintScreen"] = Keys.PrintScreen,
            ["Mouse1"] = Keys.LButton, ["Mouse2"] = Keys.RButton, ["Mouse3"] = Keys.MButton,
            ["Mouse4"] = Keys.XButton1, ["Mouse5"] = Keys.XButton2,
        };

        static readonly Dictionary<Keys, string> FriendlyNames = new()
        {
            [Keys.LControlKey] = "LCtrl", [Keys.RControlKey] = "RCtrl",
            [Keys.LShiftKey] = "LShift", [Keys.RShiftKey] = "RShift",
            [Keys.LMenu] = "LAlt", [Keys.RMenu] = "RAlt",
            [Keys.Return] = "Enter", [Keys.Escape] = "Esc", [Keys.Back] = "Backspace",
            [Keys.Capital] = "CapsLock",
        };

        public static string KeyName(Keys key)
        {
            if (FriendlyNames.TryGetValue(key, out var name)) return name;
            if (key >= Keys.D0 && key <= Keys.D9) return ((char)('0' + (key - Keys.D0))).ToString();
            return key.ToString();
        }

        public static bool TryParseKey(string text, out Keys key)
        {
            key = Keys.None;
            text = text.Trim();
            if (text.Length == 0) return false;

            if (Aliases.TryGetValue(text, out key)) return true;

            if (text.Length == 1)
            {
                char c = char.ToUpperInvariant(text[0]);
                if (c >= 'A' && c <= 'Z') { key = Keys.A + (c - 'A'); return true; }
                if (c >= '0' && c <= '9') { key = Keys.D0 + (c - '0'); return true; }
            }

            // Reject pure numbers (Enum.TryParse would accept them) and modifier flag values
            if (text.All(char.IsDigit)) return false;
            if (Enum.TryParse(text, true, out Keys parsed) && (int)parsed > 0 && (int)parsed <= 0xFF)
            {
                key = parsed;
                return true;
            }
            return false;
        }

        public static List<MacroStep> Parse(string script, out List<string> errors)
        {
            var steps = new List<MacroStep>();
            errors = new List<string>();
            var lines = script.Replace("\r\n", "\n").Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int hash = line.IndexOf('#');
                // keep '#' inside "type" text
                string trimmed = line.TrimStart();
                if (hash >= 0 && !trimmed.StartsWith("type ", StringComparison.OrdinalIgnoreCase)) line = line[..hash];
                line = line.Trim();
                if (line.Length == 0) continue;

                int space = line.IndexOf(' ');
                string cmd = (space < 0 ? line : line[..space]).ToLowerInvariant();
                string arg = space < 0 ? "" : line[(space + 1)..].Trim();

                switch (cmd)
                {
                    case "down":
                    case "up":
                    case "press":
                        if (!TryParseKey(arg, out var key))
                        {
                            errors.Add($"Line {i + 1}: unknown key \"{arg}\"");
                            break;
                        }
                        if (cmd == "down") steps.Add(new(MacroStepKind.Down, key));
                        else if (cmd == "up") steps.Add(new(MacroStepKind.Up, key));
                        else
                        {
                            steps.Add(new(MacroStepKind.Down, key));
                            steps.Add(new(MacroStepKind.Wait, Ms: PressHoldMs));
                            steps.Add(new(MacroStepKind.Up, key));
                        }
                        break;

                    case "wait":
                    case "delay":
                    case "sleep":
                        if (int.TryParse(arg.Replace("ms", "", StringComparison.OrdinalIgnoreCase).Trim(), out int ms) && ms >= 0 && ms <= 600_000)
                        {
                            if (ms > 0) steps.Add(new(MacroStepKind.Wait, Ms: ms));
                        }
                        else errors.Add($"Line {i + 1}: bad wait \"{arg}\" (use milliseconds, 0–600000)");
                        break;

                    case "type":
                        if (space < 0) errors.Add($"Line {i + 1}: nothing to type");
                        else steps.Add(new(MacroStepKind.Text, Text: lines[i].TrimStart()[5..]));
                        break;

                    default:
                        errors.Add($"Line {i + 1}: unknown command \"{cmd}\" (use down, up, press, wait, type)");
                        break;
                }
            }
            return steps;
        }

        // ───────────────────────── low-level hook ─────────────────────────

        static Thread? hookThread;
        static uint hookThreadId;
        static readonly object hookLock = new();
        static readonly NativeMethodsLL.LowLevelKeyboardProc hookProc = HookCallback; // keep delegate alive

        static bool HookNeeded => macros.Count > 0 || recording;

        static void UpdateHook()
        {
            lock (hookLock)
            {
                if (HookNeeded && hookThread is null) StartHook();
                else if (!HookNeeded && hookThread is not null) StopHook();
            }
        }

        static void StartHook()
        {
            var ready = new ManualResetEventSlim();
            hookThread = new Thread(() =>
            {
                hookThreadId = NativeMethodsLL.GetCurrentThreadId();
                IntPtr hook = NativeMethodsLL.SetWindowsHookEx(NativeMethodsLL.WH_KEYBOARD_LL, hookProc,
                    NativeMethodsLL.GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) Logger.WriteLine($"Macro hook failed: {Marshal.GetLastWin32Error()}");
                ready.Set();

                while (NativeMethodsLL.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    NativeMethodsLL.TranslateMessage(ref msg);
                    NativeMethodsLL.DispatchMessage(ref msg);
                }

                if (hook != IntPtr.Zero) NativeMethodsLL.UnhookWindowsHookEx(hook);
            })
            {
                IsBackground = true,
                Name = "MacroHook",
                Priority = ThreadPriority.Highest,
            };
            hookThread.Start();
            ready.Wait(2000);
            Logger.WriteLine("Macro hook started");
        }

        static void StopHook()
        {
            if (hookThreadId != 0) NativeMethodsLL.PostThreadMessage(hookThreadId, NativeMethodsLL.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            hookThread = null;
            hookThreadId = 0;
            Logger.WriteLine("Macro hook stopped");
        }

        public static void Shutdown()
        {
            StopAll();
            lock (hookLock) if (hookThread is not null) StopHook();
        }

        // Physical trigger keys currently held (hook thread only)
        static readonly HashSet<Keys> triggersDown = new();

        static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var kb = Marshal.PtrToStructure<NativeMethodsLL.KBDLLHOOKSTRUCT>(lParam);
                bool injected = (kb.flags & NativeMethodsLL.LLKHF_INJECTED) != 0;
                int msg = (int)wParam;
                bool down = msg == NativeMethodsLL.WM_KEYDOWN || msg == NativeMethodsLL.WM_SYSKEYDOWN;
                Keys key = (Keys)kb.vkCode;

                if (!injected)
                {
                    if (recording)
                    {
                        Record(key, down, kb.time);
                        return (IntPtr)1; // swallow while recording so shortcuts don't fire
                    }

                    if (IsTrigger(key) && macros.TryGetValue(key, out var macro))
                    {
                        OnTrigger(macro, down);
                        return (IntPtr)1; // swallow F13–F24 so nothing else sees it
                    }
                }
            }
            return NativeMethodsLL.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        static void OnTrigger(Macro macro, bool down)
        {
            Keys trigger = macro.Trigger;
            if (down)
            {
                if (!triggersDown.Add(trigger)) return; // auto-repeat

                switch (macro.Mode)
                {
                    case MacroMode.Once:
                        if (!IsPlaying(trigger)) Play(macro, loop: false);
                        break;
                    case MacroMode.Hold:
                        Play(macro, loop: true);
                        break;
                    case MacroMode.Toggle:
                        if (IsPlaying(trigger)) Stop(trigger);
                        else Play(macro, loop: true);
                        break;
                }
            }
            else
            {
                triggersDown.Remove(trigger);
                if (macro.Mode == MacroMode.Hold) Stop(trigger);
            }
        }

        // ───────────────────────── playback ─────────────────────────

        static readonly Dictionary<Keys, CancellationTokenSource> playing = new();
        static readonly object playLock = new();

        public static bool IsPlaying(Keys trigger)
        {
            lock (playLock) return playing.ContainsKey(trigger);
        }

        public static void Stop(Keys trigger)
        {
            lock (playLock)
                if (playing.TryGetValue(trigger, out var cts)) cts.Cancel();
        }

        public static void StopAll()
        {
            lock (playLock)
                foreach (var cts in playing.Values) cts.Cancel();
        }

        static void Play(Macro macro, bool loop)
        {
            var cts = new CancellationTokenSource();
            lock (playLock)
            {
                if (playing.TryGetValue(macro.Trigger, out var old)) old.Cancel();
                playing[macro.Trigger] = cts;
            }

            var thread = new Thread(() =>
            {
                try { Run(macro, loop, cts.Token); }
                catch (Exception ex) { Logger.WriteLine($"Macro {macro.Trigger} error: {ex.Message}"); }
                finally
                {
                    lock (playLock)
                        if (playing.TryGetValue(macro.Trigger, out var cur) && cur == cts) playing.Remove(macro.Trigger);
                    cts.Dispose();
                }
            })
            {
                IsBackground = true,
                Name = "Macro " + macro.Trigger,
                Priority = ThreadPriority.AboveNormal,
            };
            thread.Start();
        }

        static void Run(Macro macro, bool loop, CancellationToken ct)
        {
            var held = new HashSet<Keys>();
            int totalWait = macro.Steps.Where(s => s.Kind == MacroStepKind.Wait).Sum(s => s.Ms);

            NativeMethodsLL.timeBeginPeriod(1);
            try
            {
                do
                {
                    foreach (var step in macro.Steps)
                    {
                        if (ct.IsCancellationRequested) return;
                        switch (step.Kind)
                        {
                            case MacroStepKind.Wait:
                                if (ct.WaitHandle.WaitOne(step.Ms)) return;
                                break;
                            case MacroStepKind.Down:
                                SendKey(step.Key, true);
                                held.Add(step.Key);
                                break;
                            case MacroStepKind.Up:
                                SendKey(step.Key, false);
                                held.Remove(step.Key);
                                break;
                            case MacroStepKind.Text:
                                SendText(step.Text ?? "");
                                break;
                        }
                    }

                    ReleaseAll(held);

                    // Loops with no meaningful delay would flood the input queue
                    if (loop && totalWait < MinLoopMs && ct.WaitHandle.WaitOne(MinLoopMs - totalWait)) return;
                }
                while (loop && !ct.IsCancellationRequested);
            }
            finally
            {
                ReleaseAll(held);
                NativeMethodsLL.timeEndPeriod(1);
            }
        }

        static void ReleaseAll(HashSet<Keys> held)
        {
            foreach (var key in held) SendKey(key, false);
            held.Clear();
        }

        static bool IsMouseButton(Keys key) =>
            key is Keys.LButton or Keys.RButton or Keys.MButton or Keys.XButton1 or Keys.XButton2;

        static void SendKey(Keys key, bool down)
        {
            var input = new NativeMethodsLL.INPUT();

            if (IsMouseButton(key))
            {
                input.type = NativeMethodsLL.INPUT_MOUSE;
                input.U.mi.dwFlags = key switch
                {
                    Keys.LButton => down ? 0x0002u : 0x0004u,
                    Keys.RButton => down ? 0x0008u : 0x0010u,
                    Keys.MButton => down ? 0x0020u : 0x0040u,
                    _ => down ? 0x0080u : 0x0100u, // XBUTTONDOWN / XBUTTONUP
                };
                if (key == Keys.XButton1) input.U.mi.mouseData = 1;
                if (key == Keys.XButton2) input.U.mi.mouseData = 2;
            }
            else
            {
                // Scan codes make the input visible to games that read raw/DirectInput keyboards
                uint scan = NativeMethodsLL.MapVirtualKey((uint)key, NativeMethodsLL.MAPVK_VK_TO_VSC_EX);
                input.type = NativeMethodsLL.INPUT_KEYBOARD;
                input.U.ki.wVk = (ushort)key;
                uint flags = down ? 0 : NativeMethodsLL.KEYEVENTF_KEYUP;
                if (scan != 0)
                {
                    input.U.ki.wScan = (ushort)(scan & 0xFF);
                    flags |= NativeMethodsLL.KEYEVENTF_SCANCODE;
                    if ((scan & 0xFF00) == 0xE000 || (scan & 0xFF00) == 0xE100) flags |= NativeMethodsLL.KEYEVENTF_EXTENDEDKEY;
                }
                input.U.ki.dwFlags = flags;
            }

            NativeMethodsLL.SendInput(1, new[] { input }, Marshal.SizeOf<NativeMethodsLL.INPUT>());
        }

        static void SendText(string text)
        {
            foreach (char c in text)
            {
                var inputs = new NativeMethodsLL.INPUT[2];
                for (int i = 0; i < 2; i++)
                {
                    inputs[i].type = NativeMethodsLL.INPUT_KEYBOARD;
                    inputs[i].U.ki.wScan = c;
                    inputs[i].U.ki.dwFlags = NativeMethodsLL.KEYEVENTF_UNICODE | (i == 1 ? NativeMethodsLL.KEYEVENTF_KEYUP : 0);
                }
                NativeMethodsLL.SendInput(2, inputs, Marshal.SizeOf<NativeMethodsLL.INPUT>());
            }
        }

        // ───────────────────────── recording ─────────────────────────

        static volatile bool recording;
        static readonly List<(Keys Key, bool Down, uint Time)> recorded = new();
        static readonly HashSet<Keys> recordHeld = new();
        static readonly object recordLock = new();

        public static bool IsRecording => recording;

        /// <summary>Raised on the hook thread for every recorded event (for live preview).</summary>
        public static event Action<string>? RecordedLine;

        public static void StartRecording()
        {
            StopAll();
            lock (recordLock)
            {
                recorded.Clear();
                recordHeld.Clear();
            }
            recording = true;
            UpdateHook();
        }

        /// <summary>Stops recording and returns the script.</summary>
        public static string StopRecording(bool recordDelays = true)
        {
            recording = false;
            UpdateHook();

            lock (recordLock)
            {
                // Release anything still held when recording stopped
                foreach (var key in recordHeld) recorded.Add((key, false, recorded.Count > 0 ? recorded[^1].Time : 0));
                recordHeld.Clear();
                return BuildScript(recorded, recordDelays);
            }
        }

        static void Record(Keys key, bool down, uint time)
        {
            string? line = null;
            lock (recordLock)
            {
                if (down)
                {
                    if (!recordHeld.Add(key)) return; // auto-repeat
                }
                else if (!recordHeld.Remove(key)) return; // released a key pressed before recording

                recorded.Add((key, down, time));
                line = (down ? "down " : "up ") + KeyName(key);
            }
            RecordedLine?.Invoke(line);
        }

        static string BuildScript(List<(Keys Key, bool Down, uint Time)> events, bool recordDelays)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < events.Count; i++)
            {
                var (key, down, time) = events[i];
                if (i > 0)
                {
                    uint gap = recordDelays ? unchecked(time - events[i - 1].Time) : 20;
                    if (gap > 0) sb.Append("wait ").Append(Math.Min(gap, 600_000u)).Append('\n');
                }
                sb.Append(down ? "down " : "up ").Append(KeyName(key)).Append('\n');
            }
            return sb.ToString().TrimEnd();
        }
    }

    static class NativeMethodsLL
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const uint WM_QUIT = 0x0012;
        public const uint LLKHF_INJECTED = 0x10;

        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;
        public const uint KEYEVENTF_SCANCODE = 0x0008;
        public const uint MAPVK_VK_TO_VSC_EX = 4;

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        public static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint uPeriod);
    }
}
