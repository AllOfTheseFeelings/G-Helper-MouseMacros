using GHelper.Input;
using GHelper.UI;

namespace GHelper
{
    /// <summary>
    /// Record / edit keyboard macros played when F13–F24 is pressed (e.g. by a mouse button bound to that key).
    /// </summary>
    public class MacroEditor : RForm
    {
        const string Help =
            "Bind a mouse button to F13–F24 in Mouse settings → Bindings (Keyboard group), then record a macro for that key here.\r\n" +
            "Script: down <key> · up <key> · press <key> · wait <ms> · type <text> · # comment\r\n" +
            "Keys: a–z, 0–9, F1–F12, Ctrl/LCtrl/RCtrl, Shift, Alt, Win, Enter, Esc, Space, Tab, Up/Down/Left/Right, Mouse1–Mouse5 …";

        readonly ListBox listTriggers = new();
        readonly RTextBox textScript = new();
        readonly RComboBox comboMode = new();
        readonly RCheckBox checkDelays = new();
        readonly RButton buttonRecord = new();
        readonly RButton buttonSave = new();
        readonly RButton buttonClear = new();
        readonly Label labelStatus = new();
        readonly Label labelHelp = new();

        Keys current = MacroEngine.FirstTrigger;
        Font? boldFont;
        bool dirty;
        bool loading;

        public MacroEditor()
        {
            Text = "Mouse Macros";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = new Font("Segoe UI", 9F);
            ClientSize = new Size(760, 520);
            Padding = new Padding(10);

            BuildLayout();

            foreach (var trigger in MacroEngine.Triggers) listTriggers.Items.Add(trigger);
            listTriggers.SelectedIndex = 0;

            MacroEngine.RecordedLine += MacroEngine_RecordedLine;
            FormClosing += MacroEditor_FormClosing;

            InitTheme();
            textScript.ApplyTheme(darkTheme);
            listTriggers.BackColor = darkTheme ? RForm.buttonMain : SystemColors.Window;
            listTriggers.ForeColor = darkTheme ? RForm.foreMain : SystemColors.WindowText;
        }

        void BuildLayout()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // Left: trigger list
            listTriggers.Dock = DockStyle.Fill;
            listTriggers.BorderStyle = BorderStyle.FixedSingle;
            listTriggers.IntegralHeight = false;
            listTriggers.ItemHeight = 26;
            listTriggers.DrawMode = DrawMode.OwnerDrawFixed;
            listTriggers.DrawItem += ListTriggers_DrawItem;
            listTriggers.SelectedIndexChanged += ListTriggers_SelectedIndexChanged;
            root.Controls.Add(listTriggers, 0, 0);

            // Right: editor
            var right = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Margin = new Padding(8, 0, 0, 0),
            };
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(right, 1, 0);

            // Row 0: mode + delays
            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            top.Controls.Add(new Label { Text = "Play:", AutoSize = true, Margin = new Padding(0, 8, 4, 0) });
            comboMode.DropDownStyle = ComboBoxStyle.DropDownList;
            comboMode.FlatStyle = FlatStyle.Flat;
            comboMode.Width = 220;
            comboMode.Items.AddRange(new object[] { "Once per press", "Repeat while held", "Toggle repeat on/off" });
            comboMode.SelectedIndexChanged += (_, _) => { if (!loading) SetDirty(true); };
            top.Controls.Add(comboMode);
            checkDelays.Text = "Record delays";
            checkDelays.Checked = true;
            checkDelays.AutoSize = true;
            checkDelays.Margin = new Padding(16, 6, 0, 0);
            top.Controls.Add(checkDelays);
            right.Controls.Add(top, 0, 0);

            // Row 1: script
            textScript.Multiline = true;
            textScript.AcceptsReturn = true;
            textScript.AcceptsTab = false;
            textScript.ScrollBars = ScrollBars.Vertical;
            textScript.WordWrap = false;
            textScript.Font = new Font("Consolas", 10F);
            textScript.Dock = DockStyle.Fill;
            textScript.PlaceholderText = "No macro. Press Record, or type a script, e.g.\r\npress 1\r\nwait 50\r\npress 2";
            textScript.TextChanged += (_, _) => { if (!loading && !MacroEngine.IsRecording) SetDirty(true); };
            right.Controls.Add(textScript, 0, 1);

            // Row 2: buttons + status
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            foreach (var (btn, text) in new[] { (buttonRecord, "● Record"), (buttonSave, "Save"), (buttonClear, "Clear") })
            {
                btn.Text = text;
                btn.FlatStyle = FlatStyle.Flat;
                btn.Size = new Size(110, 34);
                btn.BorderRadius = 2;
                btn.Activated = false;
                btn.Secondary = false;
                btn.BackColor = SystemColors.ButtonHighlight;
                btn.BorderColor = Color.Transparent;
                btn.UseVisualStyleBackColor = false;
                btn.Margin = new Padding(0, 0, 8, 0);
                buttons.Controls.Add(btn);
            }
            buttonRecord.Click += ButtonRecord_Click;
            buttonSave.Click += (_, _) => SaveCurrent();
            buttonClear.Click += ButtonClear_Click;
            labelStatus.AutoSize = true;
            labelStatus.Margin = new Padding(6, 9, 0, 0);
            buttons.Controls.Add(labelStatus);
            right.Controls.Add(buttons, 0, 2);

            // Row 3: help
            labelHelp.Text = Help;
            labelHelp.AutoSize = true;
            labelHelp.MaximumSize = new Size(540, 0);
            labelHelp.ForeColor = Color.Gray;
            labelHelp.Margin = new Padding(0, 8, 0, 0);
            right.Controls.Add(labelHelp, 0, 3);
        }

        // ───────────────────────── list ─────────────────────────

        void ListTriggers_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var trigger = (Keys)listTriggers.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;

            Color back = selected ? RForm.colorStandard : listTriggers.BackColor;
            Color fore = selected ? Color.White : listTriggers.ForeColor;
            using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);

            string summary = MacroEngine.HasMacro(trigger)
                ? $"{MacroEngine.StepCount(trigger)} keys · {ModeShort(MacroEngine.GetMode(trigger))}"
                : "—";

            var bounds = Rectangle.Inflate(e.Bounds, -6, 0);
            boldFont ??= new Font(Font, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, trigger.ToString(), boldFont, bounds, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, summary, Font, bounds, selected ? fore : Color.Gray,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }

        static string ModeShort(MacroMode mode) => mode switch
        {
            MacroMode.Hold => "hold",
            MacroMode.Toggle => "toggle",
            _ => "once",
        };

        void ListTriggers_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (loading || listTriggers.SelectedItem is not Keys trigger) return;
            if (trigger == current && textScript.Tag is not null) return;

            if (dirty && textScript.Tag is not null)
            {
                var answer = MessageBox.Show(this, $"Save changes to {current}?", "Mouse Macros",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel)
                {
                    loading = true;
                    listTriggers.SelectedItem = current;
                    loading = false;
                    return;
                }
                if (answer == DialogResult.Yes && !SaveCurrent()) return;
            }

            if (MacroEngine.IsRecording) StopRecording();
            LoadTrigger(trigger);
        }

        void LoadTrigger(Keys trigger)
        {
            loading = true;
            current = trigger;
            textScript.Text = MacroEngine.GetScript(trigger).Replace("\n", "\r\n");
            textScript.Tag = trigger;
            comboMode.SelectedIndex = (int)MacroEngine.GetMode(trigger);
            loading = false;
            SetDirty(false);
            labelStatus.Text = "";
        }

        void SetDirty(bool value)
        {
            dirty = value;
            buttonSave.Enabled = value;
            Text = $"Mouse Macros — {current}{(value ? " *" : "")}";
        }

        // ───────────────────────── actions ─────────────────────────

        bool SaveCurrent()
        {
            string script = textScript.Text;
            MacroEngine.Parse(script, out var errors);
            if (errors.Count > 0)
            {
                labelStatus.ForeColor = RForm.colorTurbo;
                labelStatus.Text = errors[0];
                return false;
            }

            MacroEngine.Save(current, script, (MacroMode)Math.Max(0, comboMode.SelectedIndex));
            SetDirty(false);
            labelStatus.ForeColor = RForm.colorEco;
            labelStatus.Text = MacroEngine.HasMacro(current) ? $"Saved — press {current} to play" : "Cleared";
            listTriggers.Invalidate();
            return true;
        }

        void ButtonClear_Click(object? sender, EventArgs e)
        {
            if (MacroEngine.IsRecording) StopRecording();
            textScript.Text = "";
            SaveCurrent();
        }

        void ButtonRecord_Click(object? sender, EventArgs e)
        {
            if (MacroEngine.IsRecording) StopRecording();
            else StartRecording();
        }

        void StartRecording()
        {
            textScript.Text = "";
            textScript.ReadOnly = true;
            listTriggers.Enabled = false;
            buttonSave.Enabled = false;
            buttonClear.Enabled = false;
            buttonRecord.Text = "■ Stop";
            labelStatus.ForeColor = RForm.colorTurbo;
            labelStatus.Text = "Recording… keyboard is captured. Click Stop when done.";
            MacroEngine.StartRecording();
        }

        void StopRecording()
        {
            string script = MacroEngine.StopRecording(checkDelays.Checked);
            textScript.ReadOnly = false;
            listTriggers.Enabled = true;
            buttonClear.Enabled = true;
            buttonRecord.Text = "● Record";
            textScript.Text = script.Replace("\n", "\r\n");
            SetDirty(true);
            labelStatus.ForeColor = RForm.foreMain;
            labelStatus.Text = script.Length > 0 ? "Recorded — edit if needed, then Save" : "Nothing recorded";
        }

        void MacroEngine_RecordedLine(string line)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (!MacroEngine.IsRecording) return;
                textScript.AppendText(line + "\r\n");
            });
        }

        void MacroEditor_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if (MacroEngine.IsRecording) StopRecording();

            if (dirty)
            {
                var answer = MessageBox.Show(this, $"Save changes to {current}?", "Mouse Macros",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel || (answer == DialogResult.Yes && !SaveCurrent()))
                {
                    e.Cancel = true;
                    return;
                }
            }

            MacroEngine.RecordedLine -= MacroEngine_RecordedLine;
            boldFont?.Dispose();
        }
    }
}
