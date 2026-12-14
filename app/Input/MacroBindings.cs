using GHelper.Peripherals;
using GHelper.Peripherals.Mouse;
using GHelper.UI;

namespace GHelper.Input
{
    /// <summary>A pool macro shown in a mouse button's binding dropdown.</summary>
    public sealed class MacroBindingItem
    {
        public string MacroId { get; }
        public string Name { get; }
        public Keys? Key { get; }
        public MacroBindingItem(string id, string name, Keys? key) { MacroId = id; Name = name; Key = key; }
        public override string ToString() => Key is Keys k ? $"{Name}  ({k})" : Name;
    }

    /// <summary>
    /// Glue between the macro pool and G-Helper's mouse binding UI: builds the "Macros" dropdown group,
    /// assigns a free F13–F24 carrier key when a macro is picked, and keeps assignments in sync with
    /// what the mouse actually has bound.
    /// </summary>
    public static class MacroBindings
    {
        public static Keys KeyForCode(ushort code) =>
            code >= 0x0068 && code <= 0x0073 ? Keys.F13 + (code - 0x0068) : Keys.None;

        public static ushort CodeForKey(Keys key) => (ushort)(0x0068 + (key - Keys.F13));

        public static AsusMouse? CurrentMouse() =>
            PeripheralsProvider.SnapshotMice().FirstOrDefault(m => m.HasButtonBindings() && m.ButtonBindingsReady);

        public static IEnumerable<int> SlotsSending(AsusMouse mouse, Keys key)
        {
            ushort code = CodeForKey(key);
            foreach (var slot in mouse.ButtonSlots.Keys)
                if (slot < mouse.ButtonBindings.Length && mouse.ButtonBindings[slot] == code) yield return slot;
        }

        /// <summary>Called from InputDispatcher.RegisterKeys (runs after every binding read / profile change).</summary>
        public static void SyncMice()
        {
            try
            {
                var mouse = CurrentMouse();
                if (mouse is null) return;
                var codes = mouse.ButtonSlots.Keys.Where(s => s < mouse.ButtonBindings.Length).Select(s => mouse.ButtonBindings[s]);
                MacroStore.SyncWithMouse(mouse.Profile, codes.ToList());
            }
            catch (Exception ex)
            {
                Logger.WriteLine("Macros: sync failed: " + ex.Message);
            }
        }

        // ───────────────────────── dropdown ─────────────────────────

        /// <summary>Items for the top of a binding dropdown: a "Macros" separator plus one item per pool macro.</summary>
        public static object[] DropdownItems(AsusMouse mouse)
        {
            var macros = MacroStore.Macros.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (macros.Count == 0) return Array.Empty<object>();

            var list = new List<object> { new BindingSeparator("Macros") };
            foreach (var m in macros)
                list.Add(new MacroBindingItem(m.Id, m.Name, MacroStore.KeyFor(mouse.Profile, m.Id)));
            return list.ToArray();
        }

        /// <summary>Selects the macro item for a binding code, if that F-key runs a macro on the current profile.</summary>
        public static bool TrySelect(ComboBox cmb, AsusMouse mouse, ushort code)
        {
            Keys key = KeyForCode(code);
            if (key == Keys.None) return false;
            if (!MacroStore.Assignments(mouse.Profile).TryGetValue(key, out var id) || string.IsNullOrEmpty(id)) return false;

            for (int i = 0; i < cmb.Items.Count; i++)
                if (cmb.Items[i] is MacroBindingItem item && item.MacroId == id)
                {
                    cmb.SelectedIndex = i;
                    return true;
                }
            return false;
        }

        /// <summary>
        /// Binds a button to a macro: reuses the macro's F-key on this profile, or takes the first free one.
        /// Returns false (and explains why) when all twelve keys are in use.
        /// </summary>
        public static bool Assign(IWin32Window owner, AsusMouse mouse, int slot, string macroId)
        {
            int profile = mouse.Profile;
            var assigned = MacroStore.Assignments(profile);
            Keys? key = assigned.FirstOrDefault(kv => kv.Value == macroId).Key is Keys k && k != Keys.None ? k : null;

            if (key is null)
            {
                // Free = no macro (or tombstone) on this profile, and no other button already sends it
                var sentByOthers = new HashSet<Keys>(mouse.ButtonSlots.Keys
                    .Where(s => s != slot && s < mouse.ButtonBindings.Length)
                    .Select(s => KeyForCode(mouse.ButtonBindings[s])));

                key = MacroEngine.Triggers.Cast<Keys?>()
                    .FirstOrDefault(t => !assigned.ContainsKey(t!.Value) && !sentByOthers.Contains(t.Value));
            }

            if (key is null)
            {
                MessageBox.Show(owner, "All 12 macro keys (F13–F24) are already in use on this profile.\n" +
                    "Unbind a macro from another button first.", "Mouse Macros", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            mouse.SetButtonBinding(slot, CodeForKey(key.Value));
            MacroStore.Assign(profile, key.Value, macroId);
            Logger.WriteLine($"Macros: profile {profile + 1} slot {slot} → {key} → {MacroStore.Get(macroId)?.Name}");
            return true;
        }
    }
}
