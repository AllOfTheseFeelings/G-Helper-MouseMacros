using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GHelper.Input
{
    /// <summary>A named macro in the pool. Not tied to any key.</summary>
    public sealed class MacroDef
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "New macro";
        public MacroMode Mode { get; set; } = MacroMode.Once;
        public string Script { get; set; } = "";

        [JsonIgnore] public IReadOnlyList<MacroStep> Steps { get; private set; } = Array.Empty<MacroStep>();

        /// <summary>Parses the script into cached steps. Returns parse errors (empty when OK).</summary>
        public List<string> Compile()
        {
            Steps = MacroEngine.Parse(Script, out var errors);
            return errors;
        }

        public MacroDef Clone() => new() { Name = Name, Mode = Mode, Script = Script };
    }

    /// <summary>
    /// Macro pool + per-profile assignments, persisted to macros.json next to G-Helper's config.json.
    ///
    /// Assignments: mouse profile index → F-key ("F13".."F24") → macro id.
    /// An empty macro id is a "tombstone": the mouse still sends that key but the macro was deleted,
    /// so the key is swallowed (instead of falling through to G-Helper's built-in F13–F24 shortcuts)
    /// until the button is rebound.
    /// </summary>
    public static class MacroStore
    {
        sealed class StoreFile
        {
            public int Version { get; set; } = 1;
            public List<MacroDef> Macros { get; set; } = new();
            public Dictionary<int, Dictionary<string, string>> Assignments { get; set; } = new();
            public int LastProfile { get; set; } = 0;
        }

        static readonly object storeLock = new();
        static StoreFile store = new();
        static readonly JsonSerializerOptions jsonOptions = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        public const int MaxProfiles = 8;

        /// <summary>Raised (on any thread) after the pool or assignments change.</summary>
        public static event Action? Changed;

        public static string FilePath { get; } = ResolvePath();

        static string ResolvePath()
        {
            // Same folder G-Helper uses for config.json (portable next to the exe, otherwise %AppData%\GHelper)
            string portable = Path.Combine(Application.StartupPath.Trim('\\'), "config.json");
            string dir = File.Exists(portable)
                ? Application.StartupPath.Trim('\\')
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GHelper");
            return Path.Combine(dir, "macros.json");
        }

        // ───────────────────────── load / save ─────────────────────────

        public static void Load()
        {
            lock (storeLock)
            {
                store = new StoreFile();
                try
                {
                    if (File.Exists(FilePath))
                        store = JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(FilePath), jsonOptions) ?? new StoreFile();
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("Macros: failed to read " + FilePath + ": " + ex.Message);
                    try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
                    store = new StoreFile();
                }

                store.Macros ??= new();
                store.Assignments ??= new();
                foreach (var m in store.Macros)
                {
                    if (string.IsNullOrEmpty(m.Id)) m.Id = Guid.NewGuid().ToString("N");
                    foreach (var err in m.Compile()) Logger.WriteLine($"Macro \"{m.Name}\": {err}");
                }

                if (MigrateLegacy()) SaveLocked();
            }
            Logger.WriteLine($"Macros: {store.Macros.Count} in pool, file {FilePath}");
            MacroEngine.Rebuild();
        }

        /// <summary>Moves v1 macros (config.json "mouse_macro_F13" …) into the pool, assigned on every profile.</summary>
        static bool MigrateLegacy()
        {
            bool migrated = false;
            foreach (var key in MacroEngine.Triggers)
            {
                string scriptKey = "mouse_macro_" + key, modeKey = "mouse_macro_mode_" + key;
                string? script = AppConfig.GetString(scriptKey);
                if (string.IsNullOrWhiteSpace(script)) continue;

                int mode = AppConfig.Get(modeKey, 0);
                var macro = new MacroDef
                {
                    Name = "Macro " + key,
                    Mode = Enum.IsDefined(typeof(MacroMode), mode) ? (MacroMode)mode : MacroMode.Once,
                    Script = script,
                };
                macro.Compile();
                store.Macros.Add(macro);
                // Unknown which profile it was used on: assign everywhere, sync removes it where the mouse doesn't send this key
                for (int p = 0; p < 5; p++) AssignmentsFor(p)[key.ToString()] = macro.Id;

                AppConfig.Remove(scriptKey);
                AppConfig.Remove(modeKey);
                migrated = true;
                Logger.WriteLine($"Macros: migrated {key} into pool as \"{macro.Name}\"");
            }
            return migrated;
        }

        static void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(store, jsonOptions));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("Macros: failed to save: " + ex.Message);
            }
        }

        static void Commit()
        {
            lock (storeLock) SaveLocked();
            MacroEngine.Rebuild();
            Changed?.Invoke();
        }

        static Dictionary<string, string> AssignmentsFor(int profile)
        {
            if (!store.Assignments.TryGetValue(profile, out var map))
                store.Assignments[profile] = map = new Dictionary<string, string>();
            return map;
        }

        // ───────────────────────── pool ─────────────────────────

        public static List<MacroDef> Macros
        {
            get { lock (storeLock) return store.Macros.ToList(); }
        }

        public static MacroDef? Get(string? id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (storeLock) return store.Macros.FirstOrDefault(m => m.Id == id);
        }

        public static string UniqueName(string name, string? exceptId = null)
        {
            lock (storeLock)
            {
                string candidate = name;
                for (int i = 2; store.Macros.Any(m => m.Id != exceptId && string.Equals(m.Name, candidate, StringComparison.OrdinalIgnoreCase)); i++)
                    candidate = $"{name} ({i})";
                return candidate;
            }
        }

        /// <summary>Adds or updates a macro (matched by Id). Returns parse errors; nothing is saved if there are any.</summary>
        public static List<string> Upsert(MacroDef macro)
        {
            var errors = macro.Compile();
            if (errors.Count > 0) return errors;

            lock (storeLock)
            {
                int i = store.Macros.FindIndex(m => m.Id == macro.Id);
                if (i >= 0) store.Macros[i] = macro;
                else store.Macros.Add(macro);
            }
            Commit();
            return errors;
        }

        /// <summary>
        /// Deletes a macro. Buttons using it on the current profile are reset to their default action
        /// (when the mouse is connected); on other profiles the key is blocked until rebound.
        /// </summary>
        public static void Delete(string id)
        {
            var mouse = MacroBindings.CurrentMouse();
            var resetSlots = new List<int>();

            lock (storeLock)
            {
                store.Macros.RemoveAll(m => m.Id == id);
                foreach (var (profile, map) in store.Assignments)
                {
                    foreach (var key in map.Where(kv => kv.Value == id).Select(kv => kv.Key).ToList())
                    {
                        if (mouse is not null && profile == mouse.Profile && Enum.TryParse(key, out Keys fkey))
                        {
                            resetSlots.AddRange(MacroBindings.SlotsSending(mouse, fkey));
                            map.Remove(key);
                        }
                        else map[key] = ""; // tombstone
                    }
                }
            }

            if (mouse is not null)
                foreach (int slot in resetSlots.Distinct())
                    if (mouse.ButtonSlots.TryGetValue(slot, out var def)) mouse.SetButtonBinding(slot, def.SourceCode);

            Commit();
            if (resetSlots.Count > 0) Program.inputDispatcher?.RegisterKeys();
        }

        // ───────────────────────── assignments ─────────────────────────

        public static int ActiveProfile
        {
            get { lock (storeLock) return store.LastProfile; }
        }

        /// <summary>Snapshot of F-key → macro id for one profile.</summary>
        public static Dictionary<Keys, string> Assignments(int profile)
        {
            lock (storeLock)
            {
                var result = new Dictionary<Keys, string>();
                if (store.Assignments.TryGetValue(profile, out var map))
                    foreach (var (key, id) in map)
                        if (Enum.TryParse(key, out Keys k) && MacroEngine.IsTrigger(k)) result[k] = id;
                return result;
            }
        }

        public static Keys? KeyFor(int profile, string macroId)
        {
            foreach (var (k, id) in Assignments(profile)) if (id == macroId) return k;
            return null;
        }

        public static void Assign(int profile, Keys key, string macroId)
        {
            lock (storeLock) AssignmentsFor(profile)[key.ToString()] = macroId;
            Commit();
        }

        /// <summary>Where a macro is used: (profile, F-key) pairs.</summary>
        public static List<(int Profile, Keys Key)> Usage(string macroId)
        {
            var result = new List<(int, Keys)>();
            lock (storeLock)
                foreach (var (profile, map) in store.Assignments.OrderBy(kv => kv.Key))
                    foreach (var (key, id) in map)
                        if (id == macroId && Enum.TryParse(key, out Keys k)) result.Add((profile, k));
            return result;
        }

        /// <summary>
        /// Called whenever G-Helper (re)reads the mouse: records the active profile and drops assignments
        /// for F-keys no button on that profile sends any more (rebinding, Reset, other software).
        /// </summary>
        public static void SyncWithMouse(int profile, IEnumerable<ushort> bindingCodes)
        {
            var sent = new HashSet<Keys>(bindingCodes.Select(MacroBindings.KeyForCode).Where(k => k != Keys.None));
            bool changed = false;

            lock (storeLock)
            {
                if (store.LastProfile != profile)
                {
                    store.LastProfile = profile;
                    changed = true;
                }
                if (store.Assignments.TryGetValue(profile, out var map))
                {
                    foreach (var key in map.Keys.ToList())
                        if (!Enum.TryParse(key, out Keys k) || !sent.Contains(k))
                        {
                            map.Remove(key);
                            changed = true;
                        }
                }
            }

            if (changed) Commit();
        }

        // ───────────────────────── export / import (.txt) ─────────────────────────

        public static string ModeName(MacroMode mode) => mode switch
        {
            MacroMode.Hold => "hold",
            MacroMode.Toggle => "toggle",
            _ => "once",
        };

        static MacroMode ParseMode(string text) => text.Trim().ToLowerInvariant() switch
        {
            "hold" => MacroMode.Hold,
            "toggle" => MacroMode.Toggle,
            _ => MacroMode.Once,
        };

        public static string ExportText(IEnumerable<MacroDef> macros)
        {
            var sb = new StringBuilder();
            foreach (var m in macros)
            {
                if (sb.Length > 0) sb.Append("\r\n");
                sb.Append("# name: ").Append(m.Name).Append("\r\n");
                sb.Append("# mode: ").Append(ModeName(m.Mode)).Append("\r\n");
                sb.Append(m.Script.Replace("\r\n", "\n").Trim().Replace("\n", "\r\n")).Append("\r\n");
            }
            return sb.ToString();
        }

        /// <summary>Parses an exported .txt (one or more macros, each starting with "# name:").</summary>
        public static List<MacroDef> ParseExport(string text, out List<string> errors)
        {
            var result = new List<MacroDef>();
            var errorList = new List<string>();
            errors = errorList;
            MacroDef? current = null;
            var script = new StringBuilder();

            void Flush()
            {
                if (current is null) return;
                current.Script = script.ToString().Trim();
                var errs = current.Compile();
                if (errs.Count > 0) errorList.AddRange(errs.Select(e => $"\"{current.Name}\" {e}"));
                else result.Add(current);
                script.Clear();
            }

            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.TrimEnd();
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("# name:", StringComparison.OrdinalIgnoreCase))
                {
                    Flush();
                    current = new MacroDef { Name = trimmed[7..].Trim() };
                    if (current.Name.Length == 0) current.Name = "Imported macro";
                    continue;
                }
                if (trimmed.StartsWith("# mode:", StringComparison.OrdinalIgnoreCase) && current is not null && script.Length == 0)
                {
                    current.Mode = ParseMode(trimmed[7..]);
                    continue;
                }
                if (current is null)
                {
                    if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
                    current = new MacroDef { Name = "Imported macro" }; // file without a header
                }
                script.Append(line).Append('\n');
            }
            Flush();
            return result;
        }

        public enum ImportClash { KeepBoth, Replace }

        /// <summary>Adds imported macros to the pool. Name clashes are renamed or replace the existing macro.</summary>
        public static int Import(IEnumerable<MacroDef> macros, ImportClash clash)
        {
            int count = 0;
            lock (storeLock)
            {
                foreach (var m in macros)
                {
                    var existing = store.Macros.FirstOrDefault(x => string.Equals(x.Name, m.Name, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null && clash == ImportClash.Replace)
                    {
                        existing.Mode = m.Mode;
                        existing.Script = m.Script;
                        existing.Compile();
                    }
                    else
                    {
                        if (existing is not null)
                        {
                            string name = m.Name;
                            for (int i = 2; store.Macros.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
                                name = $"{m.Name} ({i})";
                            m.Name = name;
                        }
                        m.Id = Guid.NewGuid().ToString("N");
                        m.Compile();
                        store.Macros.Add(m);
                    }
                    count++;
                }
            }
            Commit();
            return count;
        }
    }
}
