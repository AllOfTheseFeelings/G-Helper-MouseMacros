using GHelper.Input;
using GHelper.UI;

namespace GHelper
{
    /// <summary>
    /// Macro pool editor: create, record, edit, rename, delete, import and export macros.
    /// Macros are put on buttons per profile from the mouse's Bindings dropdowns.
    /// </summary>
    public class MacroEditor : RForm
    {
        const string Help =
            "Assign a macro to a button in Mouse settings → Bindings (Macros group). Each mouse profile has its own assignments.\r\n" +
            "Script: down <key> · up <key> · press <key> · wait <ms> · type <text> · # comment\r\n" +
            "Keys: a–z, 0–9, F1–F12, Ctrl/LCtrl/RCtrl, Shift, Alt, Win, Enter, Esc, Space, Tab, Up/Down/Left/Right, Mouse1–Mouse5 …";

        readonly ListBox listMacros = new();
        readonly RTextBox textName = new();
        readonly RTextBox textScript = new();
        readonly RComboBox comboMode = new();
        readonly RCheckBox checkDelays = new();
        readonly RButton buttonNew = new(), buttonDuplicate = new(), buttonDelete = new();
        readonly RButton buttonImport = new(), buttonExport = new(), buttonExportAll = new();
        readonly RButton buttonRecord = new(), buttonSave = new(), buttonRevert = new();
        readonly Label labelUsage = new();
        readonly Label labelStatus = new();
        readonly Label labelHelp = new();
        readonly System.Windows.Forms.Timer flashTimer = new() { Interval = 350 };

        MacroDef? current;      // macro being edited (a copy; saved via MacroStore.Upsert)
        bool isNew;             // current not yet in the pool
        bool dirty;
        bool loading;
        string? flashId;
        Font? boldFont;

        public MacroEditor()
        {
            Text = "Mouse Macros";
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = new Font("Segoe UI", 9F);
            ClientSize = new Size(860, 560);
            MinimumSize = new Size(760, 480);
            Padding = new Padding(10);

            BuildLayout();

            MacroEngine.RecordedLine += MacroEngine_RecordedLine;
            MacroEngine.MacroTriggered += MacroEngine_MacroTriggered;
            MacroStore.Changed += MacroStore_Changed;
            flashTimer.Tick += (_, _) => { flashTimer.Stop(); flashId = null; listMacros.Invalidate(); };
            FormClosing += MacroEditor_FormClosing;

            InitTheme();
            foreach (var tb in new[] { textName, textScript }) tb.ApplyTheme(darkTheme);
            listMacros.BackColor = darkTheme ? RForm.buttonMain : SystemColors.Window;
            listMacros.ForeColor = darkTheme ? RForm.foreMain : SystemColors.WindowText;

            ReloadList(selectId: null);
        }

        // ───────────────────────── layout ─────────────────────────

        RButton MakeButton(RButton btn, string text, int width = 100)
        {
            btn.Text = text;
            btn.FlatStyle = FlatStyle.Flat;
            btn.Size = new Size(width, 32);
            btn.BorderRadius = 2;
            btn.Activated = false;
            btn.Secondary = false;
            btn.BackColor = SystemColors.ButtonHighlight;
            btn.BorderColor = Color.Transparent;
            btn.UseVisualStyleBackColor = false;
            btn.Margin = new Padding(0, 0, 6, 6);
            return btn;
        }

        void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 280));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // ── Left: pool list + pool actions
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(left, 0, 0);

            listMacros.Dock = DockStyle.Fill;
            listMacros.BorderStyle = BorderStyle.FixedSingle;
            listMacros.IntegralHeight = false;
            listMacros.DrawMode = DrawMode.OwnerDrawFixed;
            listMacros.ItemHeight = 40;
            listMacros.DrawItem += ListMacros_DrawItem;
            listMacros.SelectedIndexChanged += ListMacros_SelectedIndexChanged;
            left.Controls.Add(listMacros, 0, 0);

            var poolButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            poolButtons.Controls.Add(MakeButton(buttonNew, "New", 86));
            poolButtons.Controls.Add(MakeButton(buttonDuplicate, "Duplicate", 86));
            poolButtons.Controls.Add(MakeButton(buttonDelete, "Delete", 86));
            poolButtons.Controls.Add(MakeButton(buttonImport, "Import…", 86));
            poolButtons.Controls.Add(MakeButton(buttonExport, "Export…", 86));
            poolButtons.Controls.Add(MakeButton(buttonExportAll, "Export all…", 86));
            buttonNew.Click += (_, _) => NewMacro();
            buttonDuplicate.Click += (_, _) => DuplicateMacro();
            buttonDelete.Click += (_, _) => DeleteMacro();
            buttonImport.Click += (_, _) => ImportMacros();
            buttonExport.Click += (_, _) => ExportMacros(all: false);
            buttonExportAll.Click += (_, _) => ExportMacros(all: true);
            left.Controls.Add(poolButtons, 0, 1);

            // ── Right: editor
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = new Padding(10, 0, 0, 0) };
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(right, 1, 0);

            // Row 0: name + mode
            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            top.Controls.Add(new Label { Text = "Name:", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
            textName.Width = 210;
            textName.Margin = new Padding(0, 2, 14, 0);
            textName.TextChanged += (_, _) => { if (!loading) SetDirty(true); };
            top.Controls.Add(textName);
            top.Controls.Add(new Label { Text = "Play:", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
            comboMode.DropDownStyle = ComboBoxStyle.DropDownList;
            comboMode.FlatStyle = FlatStyle.Flat;
            comboMode.Width = 190;
            comboMode.Items.AddRange(new object[] { "Once per press", "Repeat while held", "Toggle repeat on/off" });
            comboMode.SelectedIndexChanged += (_, _) => { if (!loading) SetDirty(true); };
            top.Controls.Add(comboMode);
            right.Controls.Add(top, 0, 0);

            // Row 1: usage
            labelUsage.AutoSize = true;
            labelUsage.ForeColor = Color.Gray;
            labelUsage.Margin = new Padding(0, 6, 0, 6);
            right.Controls.Add(labelUsage, 0, 1);

            // Row 2: script
            textScript.Multiline = true;
            textScript.AcceptsReturn = true;
            textScript.ScrollBars = ScrollBars.Vertical;
            textScript.WordWrap = false;
            textScript.Font = new Font("Consolas", 10F);
            textScript.Dock = DockStyle.Fill;
            textScript.PlaceholderText = "Press Record, or type a script, e.g.\r\ndown LCtrl\r\nwait 10\r\npress W\r\nup LCtrl";
            textScript.TextChanged += (_, _) => { if (!loading && !MacroEngine.IsRecording) SetDirty(true); };
            right.Controls.Add(textScript, 0, 2);

            // Row 3: editor buttons
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            buttons.Controls.Add(MakeButton(buttonRecord, "● Record"));
            buttons.Controls.Add(MakeButton(buttonSave, "Save"));
            buttons.Controls.Add(MakeButton(buttonRevert, "Revert"));
            checkDelays.Text = "Record delays";
            checkDelays.Checked = true;
            checkDelays.AutoSize = true;
            checkDelays.Margin = new Padding(8, 7, 0, 0);
            buttons.Controls.Add(checkDelays);
            buttonRecord.Click += (_, _) => { if (MacroEngine.IsRecording) StopRecording(); else StartRecording(); };
            buttonSave.Click += (_, _) => SaveCurrent();
            buttonRevert.Click += (_, _) => { if (current is not null) LoadMacro(isNew ? null : MacroStore.Get(current.Id)); };
            right.Controls.Add(buttons, 0, 3);

            // Row 4: status (own row so long messages never get clipped)
            labelStatus.AutoSize = true;
            labelStatus.MaximumSize = new Size(540, 0);
            labelStatus.Margin = new Padding(0, 2, 0, 0);
            right.Controls.Add(labelStatus, 0, 4);

            // Row 5: help
            labelHelp.Text = Help;
            labelHelp.AutoSize = true;
            labelHelp.MaximumSize = new Size(540, 0);
            labelHelp.ForeColor = Color.Gray;
            labelHelp.Margin = new Padding(0, 8, 0, 0);
            right.Controls.Add(labelHelp, 0, 5);
        }

        // ───────────────────────── list ─────────────────────────

        void ReloadList(string? selectId)
        {
            loading = true;
            listMacros.BeginUpdate();
            listMacros.Items.Clear();
            foreach (var m in MacroStore.Macros.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase))
                listMacros.Items.Add(m);
            listMacros.EndUpdate();
            loading = false;

            int index = -1;
            for (int i = 0; i < listMacros.Items.Count; i++)
                if (((MacroDef)listMacros.Items[i]).Id == selectId) index = i;

            if (index >= 0) { loading = true; listMacros.SelectedIndex = index; loading = false; }
            else if (!isNew)
            {
                if (listMacros.Items.Count > 0) listMacros.SelectedIndex = 0; // loads it via the handler
                else LoadMacro(null);
            }
            UpdateButtons();
        }

        static string UsageText(MacroDef macro, bool shortForm)
        {
            var usage = MacroStore.Usage(macro.Id);
            if (usage.Count == 0) return shortForm ? "not assigned" : "Not assigned to any button.";

            var mouse = MacroBindings.CurrentMouse();
            var parts = usage.Select(u =>
            {
                string where = $"Profile {u.Profile + 1}";
                if (mouse is not null && mouse.Profile == u.Profile)
                {
                    var slots = MacroBindings.SlotsSending(mouse, u.Key)
                        .Select(s => mouse.ButtonSlots.TryGetValue(s, out var d) ? d.Name : $"Slot {s}").ToList();
                    if (slots.Count > 0) where += " · " + string.Join(", ", slots);
                }
                return shortForm ? where : $"{where} ({u.Key})";
            });
            return (shortForm ? "" : "Used on: ") + string.Join(shortForm ? " | " : "  |  ", parts);
        }

        void ListMacros_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var macro = (MacroDef)listMacros.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool flashing = macro.Id == flashId;

            Color back = selected ? RForm.colorStandard : flashing ? RForm.colorEco : listMacros.BackColor;
            Color fore = selected || flashing ? Color.White : listMacros.ForeColor;
            using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);

            boldFont ??= new Font(Font, FontStyle.Bold);
            var top = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + 2, e.Bounds.Width - 12, e.Bounds.Height / 2);
            var bottom = new Rectangle(e.Bounds.X + 6, e.Bounds.Y + e.Bounds.Height / 2 - 2, e.Bounds.Width - 12, e.Bounds.Height / 2);
            TextRenderer.DrawText(e.Graphics, macro.Name, boldFont, top, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, MacroStore.ModeName(macro.Mode), Font, top, selected || flashing ? fore : Color.Gray,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, UsageText(macro, shortForm: true), Font, bottom, selected || flashing ? fore : Color.Gray,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        void ListMacros_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (loading || listMacros.SelectedItem is not MacroDef selected) return;
            if (current is not null && selected.Id == current.Id && !isNew) return;

            if (!ConfirmDiscard())
            {
                loading = true;
                listMacros.SelectedIndex = -1;
                if (current is not null)
                    for (int i = 0; i < listMacros.Items.Count; i++)
                        if (((MacroDef)listMacros.Items[i]).Id == current.Id) listMacros.SelectedIndex = i;
                loading = false;
                return;
            }
            LoadMacro(selected);
        }

        /// <summary>Asks to save unsaved edits. Returns false if the user cancels.</summary>
        bool ConfirmDiscard()
        {
            if (MacroEngine.IsRecording) StopRecording();
            if (!dirty || current is null) return true;

            var answer = MessageBox.Show(this, $"Save changes to \"{textName.Text.Trim()}\"?", "Mouse Macros",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes) return SaveCurrent();
            return true;
        }

        void LoadMacro(MacroDef? macro)
        {
            loading = true;
            isNew = false;
            current = macro?.Clone();
            if (current is not null && macro is not null) current.Id = macro.Id;
            textName.Text = current?.Name ?? "";
            textScript.Text = (current?.Script ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            comboMode.SelectedIndex = (int)(current?.Mode ?? MacroMode.Once);
            labelUsage.Text = current is null ? "" : UsageText(current, shortForm: false);
            loading = false;
            SetDirty(false);
            labelStatus.Text = "";
            UpdateButtons();
        }

        void SetDirty(bool value)
        {
            dirty = value;
            Text = "Mouse Macros" + (current is null ? "" : $" — {textName.Text.Trim()}{(value ? " *" : "")}");
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool recording = MacroEngine.IsRecording;
            bool hasCurrent = current is not null;
            textName.Enabled = textScript.Enabled = comboMode.Enabled = hasCurrent;
            buttonRecord.Enabled = hasCurrent;
            buttonSave.Enabled = hasCurrent && dirty && !recording;
            buttonRevert.Enabled = hasCurrent && dirty && !recording;
            buttonDuplicate.Enabled = buttonDelete.Enabled = buttonExport.Enabled = hasCurrent && !isNew && !recording;
            buttonNew.Enabled = buttonImport.Enabled = !recording;
            buttonExportAll.Enabled = listMacros.Items.Count > 0 && !recording;
            listMacros.Enabled = !recording;
        }

        void SetStatus(string text, Color color)
        {
            labelStatus.ForeColor = color;
            labelStatus.Text = text;
        }

        // ───────────────────────── pool actions ─────────────────────────

        void NewMacro()
        {
            if (!ConfirmDiscard()) return;
            loading = true;
            listMacros.SelectedIndex = -1;
            loading = false;
            LoadMacro(new MacroDef { Name = MacroStore.UniqueName("New macro") });
            isNew = true;
            SetDirty(true);
            textName.Focus();
            textName.SelectAll();
        }

        void DuplicateMacro()
        {
            if (current is null || !ConfirmDiscard()) return;
            var source = MacroStore.Get(current.Id);
            if (source is null) return;
            var copy = source.Clone();
            copy.Name = MacroStore.UniqueName(source.Name + " copy");
            MacroStore.Upsert(copy);
            ReloadList(copy.Id);
            LoadMacro(copy);
            SetStatus($"Duplicated as \"{copy.Name}\"", RForm.colorEco);
        }

        void DeleteMacro()
        {
            if (current is null || isNew) return;
            var usage = MacroStore.Usage(current.Id);
            string msg = $"Delete \"{current.Name}\"?";
            if (usage.Count > 0)
                msg += $"\n\n{UsageText(current, shortForm: false)}\n\nButtons using it on the current profile go back to their default action. " +
                       "On other profiles those buttons do nothing until you rebind them.";
            if (MessageBox.Show(this, msg, "Mouse Macros", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            MacroStore.Delete(current.Id);
            dirty = false;
            current = null;
            ReloadList(selectId: null);
            SetStatus("Deleted", RForm.foreMain);
        }

        bool SaveCurrent()
        {
            if (current is null) return true;
            string name = textName.Text.Trim();
            if (name.Length == 0)
            {
                SetStatus("Give the macro a name.", RForm.colorTurbo);
                return false;
            }

            var macro = new MacroDef
            {
                Id = current.Id,
                Name = MacroStore.UniqueName(name, current.Id),
                Mode = (MacroMode)Math.Max(0, comboMode.SelectedIndex),
                Script = textScript.Text.Replace("\r\n", "\n").Trim(),
            };
            if (macro.Script.Length == 0)
            {
                SetStatus("The script is empty. Record or type something first.", RForm.colorTurbo);
                return false;
            }

            var errors = MacroStore.Upsert(macro);
            if (errors.Count > 0)
            {
                SetStatus(errors[0], RForm.colorTurbo);
                return false;
            }

            isNew = false;
            ReloadList(macro.Id);
            LoadMacro(macro);
            SetStatus(name != macro.Name ? $"Saved as \"{macro.Name}\" (name was taken)" : "Saved", RForm.colorEco);
            return true;
        }

        // ───────────────────────── import / export ─────────────────────────

        /// <summary>
        /// G-Helper's main thread is MTA, and Windows file dialogs need an STA thread (calling them directly
        /// throws), so they run on their own STA thread — the same way G-Helper's profile Import/Export does.
        /// </summary>
        static string[]? ShowFileDialog(Func<FileDialog> create)
        {
            string[]? result = null;
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var dialog = create();
                    if (dialog.ShowDialog() == DialogResult.OK) result = dialog.FileNames;
                }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error is not null) throw error;
            return result;
        }

        static string ExportFolder
        {
            get
            {
                string? saved = AppConfig.GetString("mouse_macro_export_dir");
                return !string.IsNullOrEmpty(saved) && Directory.Exists(saved)
                    ? saved
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }
            set => AppConfig.Set("mouse_macro_export_dir", value);
        }

        static string SafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
            return name.Trim().Length > 0 ? name.Trim() : "macro";
        }

        void ExportMacros(bool all)
        {
            if (!all && (current is null || isNew)) return;
            if (dirty && !ConfirmDiscard()) return;

            var macros = all ? MacroStore.Macros : new List<MacroDef> { MacroStore.Get(current!.Id)! };
            string folder = ExportFolder;
            string fileName = all ? "G-Helper macros.txt" : SafeFileName(macros[0].Name) + ".txt";

            try
            {
                var picked = ShowFileDialog(() => new SaveFileDialog
                {
                    Filter = "Macro text file (*.txt)|*.txt|All files (*.*)|*.*",
                    InitialDirectory = folder,
                    FileName = fileName,
                    OverwritePrompt = true,
                });
                if (picked is null || picked.Length == 0) return;

                string path = picked[0];
                File.WriteAllText(path, MacroStore.ExportText(macros));
                ExportFolder = Path.GetDirectoryName(path) ?? folder;
                SetStatus($"Exported {macros.Count} macro{(macros.Count == 1 ? "" : "s")} to {path}", RForm.colorEco);
            }
            catch (Exception ex)
            {
                SetStatus("Export failed: " + ex.Message, RForm.colorTurbo);
            }
        }

        void ImportMacros()
        {
            if (!ConfirmDiscard()) return;
            string[]? files;
            try
            {
                files = ShowFileDialog(() => new OpenFileDialog
                {
                    Filter = "Macro text file (*.txt)|*.txt|All files (*.*)|*.*",
                    InitialDirectory = ExportFolder,
                    Multiselect = true,
                });
            }
            catch (Exception ex)
            {
                SetStatus("Couldn't open the file picker: " + ex.Message, RForm.colorTurbo);
                return;
            }
            if (files is null || files.Length == 0) return;
            ExportFolder = Path.GetDirectoryName(files[0]) ?? ExportFolder;

            var imported = new List<MacroDef>();
            var errors = new List<string>();
            foreach (var file in files)
            {
                try
                {
                    imported.AddRange(MacroStore.ParseExport(File.ReadAllText(file), out var errs));
                    errors.AddRange(errs.Select(e => $"{Path.GetFileName(file)}: {e}"));
                }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
            }

            if (imported.Count == 0)
            {
                SetStatus(errors.Count > 0 ? "Nothing imported. " + errors[0] : "No macros found in that file.", RForm.colorTurbo);
                return;
            }

            var existingNames = new HashSet<string>(MacroStore.Macros.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
            var clashes = imported.Where(m => existingNames.Contains(m.Name)).Select(m => m.Name).ToList();
            var mode = MacroStore.ImportClash.KeepBoth;
            if (clashes.Count > 0)
            {
                var answer = MessageBox.Show(this,
                    $"These macros already exist:\n\n{string.Join("\n", clashes)}\n\n" +
                    "Yes = replace them (keeps their button assignments)\nNo = keep both (imported copies get a new name)",
                    "Mouse Macros", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel) return;
                mode = answer == DialogResult.Yes ? MacroStore.ImportClash.Replace : MacroStore.ImportClash.KeepBoth;
            }

            int count = MacroStore.Import(imported, mode);
            ReloadList(current?.Id);
            string status = $"Imported {count} macro{(count == 1 ? "" : "s")}";
            if (errors.Count > 0) status += $" ({errors.Count} skipped: {errors[0]})";
            SetStatus(status, errors.Count > 0 ? RForm.colorCustom : RForm.colorEco);
        }

        // ───────────────────────── recording ─────────────────────────

        void StartRecording()
        {
            if (current is null) return;
            textScript.Text = "";
            textScript.ReadOnly = true;
            buttonRecord.Text = "■ Stop";
            SetStatus("Recording… the keyboard is captured until you click Stop.", RForm.colorTurbo);
            MacroEngine.StartRecording();
            UpdateButtons();
        }

        void StopRecording()
        {
            string script = MacroEngine.StopRecording(checkDelays.Checked);
            textScript.ReadOnly = false;
            buttonRecord.Text = "● Record";
            textScript.Text = script.Replace("\n", "\r\n");
            SetDirty(true);
            SetStatus(script.Length > 0 ? "Recorded. Edit the timing if needed, then Save." : "Nothing recorded.", RForm.foreMain);
        }

        void MacroEngine_RecordedLine(string line)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => { if (MacroEngine.IsRecording) textScript.AppendText(line + "\r\n"); });
        }

        // ───────────────────────── live updates ─────────────────────────

        void MacroEngine_MacroTriggered(string id)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                flashId = id;
                listMacros.Invalidate();
                flashTimer.Stop();
                flashTimer.Start();
            });
        }

        void MacroStore_Changed()
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                listMacros.Invalidate();
                if (current is not null && !isNew) labelUsage.Text = UsageText(current, shortForm: false);
            });
        }

        void MacroEditor_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if (!ConfirmDiscard())
            {
                e.Cancel = true;
                return;
            }
            MacroEngine.RecordedLine -= MacroEngine_RecordedLine;
            MacroEngine.MacroTriggered -= MacroEngine_MacroTriggered;
            MacroStore.Changed -= MacroStore_Changed;
            flashTimer.Dispose();
            boldFont?.Dispose();
        }
    }
}
