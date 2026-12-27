using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HarnessOverlayApp
{
    public sealed class MainForm : Form
    {
        private readonly OverlayBridge bridge;
        private readonly string projectRoot;
        private readonly ToolTip tips = new ToolTip();

        private TextBox textBox;
        private Label counter;
        private Label feedbackLabel;
        private Label widthValue;
        private Label fontValue;
        private Label targetStatus;
        private RoundedPanel editorPanel;
        private RoundedPanel arrowPanel;
        private readonly Dictionary<string, PillButton> anchorButtons = new Dictionary<string, PillButton>();
        private readonly string[] anchorKeys = { "top-left", "top-center", "top-right", "center", "bottom-left", "bottom-center", "bottom-right" };
        private readonly string[] anchorLabels = { "Слева сверху", "По центру сверху", "Справа сверху", "По центру", "Слева снизу", "По центру снизу", "Справа снизу" };
        private string selectedAnchor = "bottom-right";
        private AccentSlider widthSlider;
        private AccentSlider fontSlider;
        private ToggleSwitch arrowToggle;
        private PillButton pickButton;
        private PillButton showButton;
        private PillButton clearButton;
        private StatusBadge badge;
        private PreviewCanvas preview;

        private NotifyIcon tray;
        private ContextMenuStrip trayMenu;
        private Icon ownedIcon;
        private IntPtr mouseHook = IntPtr.Zero;
        private NativeMethods.LowLevelMouseProc hookProc;
        private Timer pickTimer;
        private Timer statusTimer;
        private bool picking;
        private bool pickHandled;
        private bool pickLeftWasDown;
        private bool suppressArrowPrompt;
        private bool mutating;
        private bool closing;
        private bool hotkeysRegistered;
        private bool layoutScaled;
        private Point? targetPoint;
        private string activeId;
        private const int HotkeyToggle = 0x484F;
        private const int HotkeyClear = 0x484C;
        private const string DefaultText = "Нажмите «Далее», чтобы перейти к следующему шагу.";

        public MainForm()
        {
            projectRoot = Application.StartupPath;
            bridge = new OverlayBridge(Path.Combine(projectRoot, "app"));
            Text = "Harness Overlay";
            ClientSize = new Size(1100, 842);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Palette.Window;
            ForeColor = Palette.Text;
            Font = new Font("Segoe UI", 10F, FontStyle.Regular, GraphicsUnit.Point);
            // Layout is authored at 96 DPI and scaled once in OnLoad. Fonts stay in points.
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            DoubleBuffered = true;
            try
            {
                ownedIcon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ownedIcon != null) Icon = ownedIcon;
            }
            catch { }

            BuildHeader();
            BuildEditor();
            BuildPlacement();
            BuildAppearance();
            BuildArrow();
            BuildFooter();
            BuildSidebar();
            BuildTrayAndTimers();

            textBox.Text = DefaultText;
            textBox.Select(0, 0);
            UpdateCounter();
            ApplyAnchorStyles();
            UpdateTargetUi();
            preview.Anchor = selectedAnchor;
            preview.CardWidth = widthSlider.Value;
            preview.LastCardHeight = 108;
            preview.RefreshPreview();
            SetFeedback("Готово к работе", Palette.Muted);
        }

        // ---------- layout ----------
        private Label Caption(string text, int x, int y)
        {
            var l = new Label();
            l.Text = text; l.AutoSize = true; l.Location = new Point(x, y);
            l.Font = new Font("Segoe UI Semibold", 8.25F, FontStyle.Regular, GraphicsUnit.Point);
            l.ForeColor = Palette.CyanSoft; l.BackColor = Color.Transparent;
            return l;
        }

        private void BuildHeader()
        {
            var mark = new BrandMark();
            mark.Bounds = new Rectangle(38, 25, 58, 58);
            Controls.Add(mark);
            var title = new Label();
            title.Text = "Harness Overlay"; title.AutoSize = true; title.Location = new Point(112, 21);
            title.Font = new Font("Segoe UI Semibold", 25F, FontStyle.Regular, GraphicsUnit.Point);
            title.ForeColor = Palette.Text; title.BackColor = Color.Transparent;
            Controls.Add(title);
            var sub = new Label();
            sub.Text = "Подсказки поверх любых окон — заметные, но ненавязчивые.";
            sub.AutoSize = true; sub.Location = new Point(116, 66);
            sub.Font = new Font("Segoe UI", 10.25F, FontStyle.Regular, GraphicsUnit.Point);
            sub.ForeColor = Palette.Muted; sub.BackColor = Color.Transparent;
            Controls.Add(sub);
            badge = new StatusBadge();
            badge.Bounds = new Rectangle(798, 38, 264, 36);
            badge.AccentColor = Palette.Muted;
            badge.Text = "Ожидание запуска";
            Controls.Add(badge);
            var divider = new Panel();
            divider.Bounds = new Rectangle(38, 106, 1024, 1);
            divider.BackColor = Palette.BorderSoft;
            Controls.Add(divider);
        }

        private void BuildEditor()
        {
            Controls.Add(Caption("ТЕКСТ ПОДСКАЗКИ", 38, 129));
            counter = new Label();
            counter.AutoSize = false; counter.Bounds = new Rectangle(418, 127, 232, 22);
            counter.TextAlign = ContentAlignment.MiddleRight;
            counter.Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            counter.ForeColor = Palette.Muted; counter.BackColor = Color.Transparent;
            counter.Text = "0 / 1 500";
            Controls.Add(counter);

            editorPanel = new RoundedPanel();
            editorPanel.Bounds = new Rectangle(38, 154, 612, 154);
            editorPanel.FillColor = Palette.Input; editorPanel.BorderColor = Palette.Border; editorPanel.Radius = 15;
            Controls.Add(editorPanel);
            textBox = new TextBox();
            textBox.BorderStyle = BorderStyle.None;
            // Multiline edits still scroll with the caret and wheel without a bright legacy scrollbar.
            textBox.Multiline = true; textBox.AcceptsReturn = true; textBox.ScrollBars = ScrollBars.None;
            textBox.MaxLength = 1500;
            textBox.BackColor = Palette.Input; textBox.ForeColor = Palette.Text;
            textBox.Font = new Font("Segoe UI", 12.5F, FontStyle.Regular, GraphicsUnit.Point);
            textBox.Location = new Point(18, 17); textBox.Size = new Size(574, 120);
            textBox.AccessibleName = "Текст подсказки";
            textBox.TextChanged += delegate { UpdateCounter(); };
            textBox.Enter += delegate { editorPanel.BorderColor = Palette.Cyan; editorPanel.Invalidate(); };
            textBox.Leave += delegate { editorPanel.BorderColor = Palette.Border; editorPanel.Invalidate(); };
            editorPanel.Controls.Add(textBox);
            tips.SetToolTip(editorPanel, "Текст будущей подсказки. Переносы строк сохраняются.");

            var helper = new Label();
            helper.Text = "До 1 500 символов. Чем короче фраза, тем легче её прочитать.";
            helper.AutoSize = true; helper.Location = new Point(40, 315);
            helper.Font = new Font("Segoe UI", 8.75F, FontStyle.Regular, GraphicsUnit.Point);
            helper.ForeColor = Palette.Muted; helper.BackColor = Color.Transparent;
            Controls.Add(helper);
        }

        private void BuildPlacement()
        {
            Controls.Add(Caption("РАЗМЕЩЕНИЕ ПОДСКАЗКИ", 38, 345));
            for (int i = 0; i < anchorKeys.Length; i++)
            {
                int col = i % 3; int row = i / 3;
                string key = anchorKeys[i];
                var b = new PillButton();
                b.Bounds = new Rectangle(38 + col * 208, 371 + row * 48, 196, 40);
                b.Text = anchorLabels[i]; b.Radius = 11;
                b.Font = new Font("Segoe UI Semibold", 9.25F, FontStyle.Regular, GraphicsUnit.Point);
                b.Cursor = Cursors.Hand;
                b.EnabledChanged += delegate { ApplyAnchorStyles(); };
                b.Activated += delegate
                {
                    selectedAnchor = key;
                    preview.Anchor = key;
                    preview.RefreshPreview();
                    ApplyAnchorStyles();
                    SetFeedback("Размещение: " + b.Text.ToLowerInvariant(), Palette.TextSoft);
                };
                anchorButtons[key] = b;
                Controls.Add(b);
            }
        }

        private void ApplyAnchorStyles()
        {
            foreach (var kv in anchorButtons)
            {
                var b = kv.Value; bool selected = kv.Key == selectedAnchor;
                b.FillColor = selected ? Color.FromArgb(21, 72, 94) : Palette.Surface;
                b.GradientTo = selected ? Color.FromArgb(23, 86, 109) : Palette.Surface;
                b.HoverColor = selected ? Color.FromArgb(26, 90, 114) : Palette.SurfaceRaised;
                b.PressColor = selected ? Color.FromArgb(17, 59, 78) : Palette.Border;
                b.BorderColor = selected ? Palette.Cyan : Palette.Border;
                b.BorderWidth = selected ? 1.5f : 1.1f;
                b.TextColor = selected ? Color.FromArgb(236, 251, 255) : Palette.TextSoft;
                b.Invalidate();
            }
        }

        private void BuildAppearance()
        {
            Controls.Add(Caption("ОФОРМЛЕНИЕ КАРТОЧКИ", 38, 535));
            var wl = new Label();
            wl.Text = "Ширина карточки"; wl.AutoSize = true; wl.Location = new Point(40, 558);
            wl.Font = new Font("Segoe UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            wl.ForeColor = Palette.TextSoft; wl.BackColor = Color.Transparent;
            Controls.Add(wl);
            widthValue = new Label();
            widthValue.AutoSize = false; widthValue.Bounds = new Rectangle(210, 557, 118, 24);
            widthValue.TextAlign = ContentAlignment.MiddleRight;
            widthValue.Font = new Font("Segoe UI Semibold", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            widthValue.ForeColor = Palette.Cyan; widthValue.BackColor = Color.Transparent;
            Controls.Add(widthValue);
            widthSlider = new AccentSlider();
            widthSlider.Bounds = new Rectangle(38, 585, 290, 28);
            widthSlider.Minimum = 260; widthSlider.Maximum = 900; widthSlider.Step = 10; widthSlider.Value = 440;
            widthSlider.AccessibleName = "Ширина карточки в пикселях";
            widthSlider.ValueChanged += delegate
            {
                widthValue.Text = widthSlider.Value + " px";
                preview.CardWidth = widthSlider.Value; preview.RefreshPreview();
            };
            Controls.Add(widthSlider);
            tips.SetToolTip(widthSlider, "Ширина карточки: от 260 до 900 px. Стрелки на клавиатуре меняют значение.");

            var fl = new Label();
            fl.Text = "Размер текста"; fl.AutoSize = true; fl.Location = new Point(354, 558);
            fl.Font = new Font("Segoe UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            fl.ForeColor = Palette.TextSoft; fl.BackColor = Color.Transparent;
            Controls.Add(fl);
            fontValue = new Label();
            fontValue.AutoSize = false; fontValue.Bounds = new Rectangle(536, 557, 113, 24);
            fontValue.TextAlign = ContentAlignment.MiddleRight;
            fontValue.Font = new Font("Segoe UI Semibold", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            fontValue.ForeColor = Palette.Gold; fontValue.BackColor = Color.Transparent;
            Controls.Add(fontValue);
            fontSlider = new AccentSlider();
            fontSlider.Bounds = new Rectangle(352, 585, 298, 28);
            fontSlider.Minimum = 14; fontSlider.Maximum = 40; fontSlider.Step = 1; fontSlider.Value = 21;
            fontSlider.AccessibleName = "Размер текста подсказки в пикселях";
            fontSlider.ValueChanged += delegate
            {
                fontValue.Text = fontSlider.Value + " px";
                preview.LastCardHeight = EstimateCardHeight(textBox.Text, widthSlider.Value, fontSlider.Value);
                preview.RefreshPreview();
            };
            Controls.Add(fontSlider);
            tips.SetToolTip(fontSlider, "Кегль текста подсказки: от 14 до 40 px.");
            widthValue.Text = widthSlider.Value + " px";
            fontValue.Text = fontSlider.Value + " px";
            textBox.TextChanged += delegate
            {
                preview.LastCardHeight = EstimateCardHeight(textBox.Text, widthSlider.Value, fontSlider.Value);
                preview.RefreshPreview();
            };
        }

        private static int EstimateCardHeight(string text, int width, int fontSize)
        {
            if (String.IsNullOrEmpty(text)) return 108;
            int charsPerLine = Math.Max(8, (int)((width - 42) / (fontSize * 0.53)));
            int lines = 0;
            string[] paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string paragraph in paragraphs)
            {
                lines += Math.Max(1, (int)Math.Ceiling(paragraph.Length / (double)charsPerLine));
            }
            lines = Math.Min(lines, 16);
            int h = (int)(lines * fontSize * 1.42 + (fontSize >= 24 ? 44 : 36));
            return Math.Max(80, Math.Min(760, h));
        }

        private void BuildArrow()
        {
            arrowPanel = new RoundedPanel();
            arrowPanel.Bounds = new Rectangle(38, 632, 612, 86);
            arrowPanel.FillColor = Palette.Surface; arrowPanel.BorderColor = Palette.Border; arrowPanel.Radius = 15;
            Controls.Add(arrowPanel);
            arrowToggle = new ToggleSwitch();
            arrowToggle.Bounds = new Rectangle(18, 29, 46, 28);
            arrowToggle.AccessibleName = "Стрелка к элементу";
            arrowPanel.Controls.Add(arrowToggle);
            var title = new Label();
            title.Text = "Стрелка к элементу"; title.AutoSize = true; title.Location = new Point(82, 15);
            title.Font = new Font("Segoe UI Semibold", 10.25F, FontStyle.Regular, GraphicsUnit.Point);
            title.ForeColor = Palette.Text; title.BackColor = Color.Transparent;
            arrowPanel.Controls.Add(title);
            targetStatus = new Label();
            targetStatus.AutoSize = false; targetStatus.Bounds = new Rectangle(82, 41, 342, 25);
            targetStatus.Font = new Font("Segoe UI", 8.75F, FontStyle.Regular, GraphicsUnit.Point);
            targetStatus.ForeColor = Palette.Muted; targetStatus.BackColor = Color.Transparent;
            targetStatus.AutoEllipsis = true;
            arrowPanel.Controls.Add(targetStatus);
            pickButton = new PillButton();
            pickButton.Bounds = new Rectangle(432, 24, 162, 38);
            pickButton.Text = "Выбрать цель…"; pickButton.Radius = 10;
            pickButton.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Regular, GraphicsUnit.Point);
            pickButton.FillColor = Palette.SurfaceRaised; pickButton.GradientTo = Palette.SurfaceRaised;
            pickButton.HoverColor = Color.FromArgb(26, 49, 76); pickButton.PressColor = Palette.Input;
            pickButton.BorderColor = Color.FromArgb(50, 78, 108); pickButton.BorderWidth = 1.1f;
            pickButton.TextColor = Palette.TextSoft; pickButton.Cursor = Cursors.Hand;
            pickButton.Activated += delegate { EnableArrowAndPick(); };
            arrowPanel.Controls.Add(pickButton);
            tips.SetToolTip(pickButton, "Скрыть панель и указать элемент на экране. Клик по цели не нажмёт её.");
            tips.SetToolTip(arrowToggle, "Добавить жёлтую стрелку к выбранному элементу.");
            arrowToggle.CheckedChanged += delegate
            {
                if (suppressArrowPrompt) { UpdateTargetUi(); return; }
                UpdateTargetUi();
                if (arrowToggle.Checked && !targetPoint.HasValue && !picking && !mutating) BeginPickTarget(false);
            };
        }

        private void BuildFooter()
        {
            showButton = new PillButton();
            showButton.Bounds = new Rectangle(38, 744, 354, 54);
            showButton.Text = "Показать подсказку"; showButton.Radius = 15;
            showButton.Font = new Font("Segoe UI Semibold", 11.5F, FontStyle.Regular, GraphicsUnit.Point);
            showButton.FillColor = Palette.Cyan; showButton.GradientTo = Color.FromArgb(143, 233, 255);
            showButton.HoverColor = Color.FromArgb(132, 229, 255); showButton.PressColor = Color.FromArgb(68, 191, 229);
            showButton.BorderColor = Palette.Cyan; showButton.BorderWidth = 0f;
            showButton.TextColor = Palette.Navy; showButton.Cursor = Cursors.Hand;
            showButton.Activated += async delegate { await ShowOverlayAsync(); };
            Controls.Add(showButton);
            tips.SetToolTip(showButton, "Показать подсказку. Повторное нажатие обновит ту же карточку (Ctrl + Enter).");

            clearButton = new PillButton();
            clearButton.Bounds = new Rectangle(404, 744, 210, 54);
            clearButton.Text = "Скрыть все"; clearButton.Radius = 15;
            clearButton.Font = new Font("Segoe UI Semibold", 10.5F, FontStyle.Regular, GraphicsUnit.Point);
            clearButton.FillColor = Palette.Surface; clearButton.GradientTo = Palette.Surface;
            clearButton.HoverColor = Palette.SurfaceRaised; clearButton.PressColor = Palette.Border;
            clearButton.BorderColor = Palette.Border; clearButton.BorderWidth = 1.15f;
            clearButton.TextColor = Palette.Text; clearButton.Cursor = Cursors.Hand;
            clearButton.Activated += async delegate { await ClearOverlayAsync(); };
            Controls.Add(clearButton);
            tips.SetToolTip(clearButton, "Убрать все подсказки с экрана (Ctrl + Alt + L).");

            feedbackLabel = new Label();
            feedbackLabel.AutoSize = false; feedbackLabel.Bounds = new Rectangle(630, 749, 432, 44);
            feedbackLabel.TextAlign = ContentAlignment.MiddleRight; feedbackLabel.AutoEllipsis = true;
            feedbackLabel.Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            feedbackLabel.ForeColor = Palette.Muted; feedbackLabel.BackColor = Color.Transparent;
            Controls.Add(feedbackLabel);
        }

        private void BuildSidebar()
        {
            Controls.Add(Caption("ПРЕДПРОСМОТР", 684, 129));
            var hint = new Label();
            hint.Text = "в реальном времени"; hint.AutoSize = false;
            hint.Bounds = new Rectangle(864, 128, 198, 20); hint.TextAlign = ContentAlignment.MiddleRight;
            hint.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular, GraphicsUnit.Point);
            hint.ForeColor = Palette.Muted; hint.BackColor = Color.Transparent;
            Controls.Add(hint);
            preview = new PreviewCanvas();
            preview.Bounds = new Rectangle(684, 154, 378, 236);
            Controls.Add(preview);

            Controls.Add(Caption("ГОРЯЧИЕ КЛАВИШИ", 684, 407));
            var shortcuts = new ShortcutCard();
            shortcuts.Bounds = new Rectangle(684, 431, 378, 174);
            Controls.Add(shortcuts);

            var note = new RoundedPanel();
            note.Bounds = new Rectangle(684, 621, 378, 97);
            note.FillColor = Color.FromArgb(17, 31, 48); note.BorderColor = Color.FromArgb(44, 67, 92); note.Radius = 15;
            Controls.Add(note);
            var noteTitle = new Label();
            noteTitle.Text = "ПОВЕРХ ВСЕХ ОКОН"; noteTitle.AutoSize = true; noteTitle.Location = new Point(20, 15);
            noteTitle.Font = new Font("Segoe UI Semibold", 8.25F, FontStyle.Regular, GraphicsUnit.Point);
            noteTitle.ForeColor = Palette.Gold; noteTitle.BackColor = Color.Transparent;
            note.Controls.Add(noteTitle);
            var noteBody = new Label();
            noteBody.Text = "Клики и ввод проходят сквозь подсказку.\nВаш текст остаётся на этом компьютере."; noteBody.AutoSize = false;
            noteBody.Bounds = new Rectangle(20, 38, 340, 48);
            noteBody.Font = new Font("Segoe UI", 9.25F, FontStyle.Regular, GraphicsUnit.Point);
            noteBody.ForeColor = Palette.TextSoft; noteBody.BackColor = Color.Transparent;
            note.Controls.Add(noteBody);
        }

        private void BuildTrayAndTimers()
        {
            trayMenu = new ContextMenuStrip();
            trayMenu.BackColor = Palette.Surface; trayMenu.ForeColor = Palette.Text;
            trayMenu.Font = new Font("Segoe UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            trayMenu.ShowImageMargin = false;
            trayMenu.Items.Add("Открыть панель").Click += delegate { ShowPanel(); };
            trayMenu.Items.Add("Скрыть все подсказки").Click += async delegate { await ClearOverlayAsync(); };
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Выход").Click += delegate { Close(); };
            tray = new NotifyIcon();
            tray.Icon = Icon ?? SystemIcons.Application; tray.Text = "Harness Overlay"; tray.ContextMenuStrip = trayMenu;
            tray.MouseDoubleClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowPanel(); };
            tray.Visible = true;
            statusTimer = new Timer(); statusTimer.Interval = 3000;
            statusTimer.Tick += async delegate { await RefreshStatus(true); };
            pickTimer = new Timer(); pickTimer.Interval = 40;
            pickTimer.Tick += delegate
            {
                if (!picking || pickHandled) return;
                if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0) { pickHandled = true; FinishPick(null, true); return; }
                // Belt-and-braces: also watch the physical left button in case a low-level hook is removed
                // by Windows (for example after a desktop switch or an input timeout).
                bool down = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
                if (down && !pickLeftWasDown)
                {
                    NativeMethods.POINT cursor;
                    if (NativeMethods.GetCursorPos(out cursor))
                    {
                        pickHandled = true;
                        FinishPick(new Point(cursor.X, cursor.Y), false);
                    }
                }
                pickLeftWasDown = down;
            };
        }

        // ---------- state / status ----------
        private void UpdateCounter()
        {
            int n = textBox.TextLength;
            counter.Text = String.Format("{0} / 1 500", n.ToString("N0").Replace('\u00A0', ' ').Replace(",", " "));
            counter.ForeColor = n >= 1400 ? Palette.Gold : Palette.Muted;
        }

        private void SetFeedback(string message, Color color)
        {
            feedbackLabel.ForeColor = color;
            feedbackLabel.Text = message ?? String.Empty;
            tips.SetToolTip(feedbackLabel, feedbackLabel.Text);
        }

        private static string GetString(Dictionary<string, object> data, string key)
        {
            if (data == null || !data.ContainsKey(key) || data[key] == null) return null;
            return Convert.ToString(data[key]);
        }

        private void ApplyStatus(Dictionary<string, object> data)
        {
            int count = 0; bool running = false; bool visible = false;
            if (data != null)
            {
                if (data.ContainsKey("count")) { try { count = Convert.ToInt32(data["count"]); } catch { } }
                if (data.ContainsKey("running")) { try { running = Convert.ToBoolean(data["running"]); } catch { } }
                if (data.ContainsKey("visible")) { try { visible = Convert.ToBoolean(data["visible"]); } catch { } }
                var ids = data.ContainsKey("ids") ? data["ids"] as System.Collections.IEnumerable : null;
                if (activeId != null)
                {
                    bool found = false;
                    if (ids != null && !(ids is string)) { foreach (object id in ids) { if (Convert.ToString(id) == activeId) { found = true; break; } } }
                    if (!found && activeId != null)
                    {
                        activeId = null;
                        showButton.Text = "Показать подсказку";
                    }
                }
            }
            if (count > 0) { badge.Text = "На экране подсказок: " + count; badge.AccentColor = Palette.Green; }
            else if (running) { badge.Text = "Движок готов к работе"; badge.AccentColor = Palette.Cyan; }
            else { badge.Text = "Ожидание запуска"; badge.AccentColor = Palette.Muted; }
            badge.Invalidate();
        }

        private async Task RefreshStatus(bool quiet)
        {
            if (statusBusy || mutating || picking || closing || IsDisposed) return;
            statusBusy = true;
            try
            {
                var r = await Task.Run(() => bridge.Call("status", null));
                if (closing || IsDisposed) return;
                if (r.Ok) ApplyStatus(r.Data);
                else if (!quiet) SetFeedback(FriendlyError(r.Error), Palette.Red);
            }
            finally { statusBusy = false; }
        }
        private bool statusBusy;

        private static string FriendlyError(string raw)
        {
            string s = raw ?? "Неизвестная ошибка.";
            string low = s.ToLowerInvariant();
            if (low.Contains("text must not be empty")) return "Введите текст подсказки.";
            if (low.Contains("arrow target must lie outside")) return "Цель попала внутрь карточки. Выберите точку вне подсказки или сдвиньте её.";
            if (low.Contains("provide x and y together")) return "Недостаточно координат для размещения.";
            if (low.Contains("text must not exceed") || low.Contains("text length") || low.Contains("1500")) return "Текст длиннее 1 500 символов.";
            if (low.Contains("width must be")) return "Ширина должна быть от 260 до 900 px.";
            if (low.Contains("font")) return "Размер текста должен быть от 14 до 40 px.";
            if (low.Contains("node.js") || low.Contains("не найден node")) return s;
            return "Не удалось выполнить: " + s;
        }

        // ---------- actions ----------
        private Dictionary<string, object> BuildShowInput()
        {
            var input = new Dictionary<string, object>();
            input["id"] = activeId ?? ("panel-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            input["text"] = textBox.Text.Trim();
            input["anchor"] = selectedAnchor;
            input["width"] = widthSlider.Value;
            input["font_size"] = fontSlider.Value;
            if (arrowToggle.Checked && targetPoint.HasValue)
            {
                input["arrow_to_x"] = targetPoint.Value.X;
                input["arrow_to_y"] = targetPoint.Value.Y;
            }
            return input;
        }

        private async Task ShowOverlayAsync()
        {
            if (mutating || picking || closing) return;
            if (String.IsNullOrWhiteSpace(textBox.Text))
            {
                SetFeedback("Введите текст подсказки.", Palette.Gold);
                textBox.Focus();
                return;
            }
            if (arrowToggle.Checked && !targetPoint.HasValue)
            {
                SetFeedback("Укажите цель стрелки на экране.", Palette.Gold);
                BeginPickTarget(false);
                return;
            }
            mutating = true;
            string previousText = showButton.Text;
            showButton.Enabled = false; clearButton.Enabled = false; pickButton.Enabled = false;
            showButton.Text = "Показываю…";
            SetFeedback("Передаю подсказку…", Palette.Muted);
            string newId = activeId ?? ("panel-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                var input = BuildShowInput(); input["id"] = newId;
                var r = await Task.Run(() => bridge.Call("show", input));
                if (closing || IsDisposed) return;
                if (r.Ok)
                {
                    activeId = newId;
                    int h = 108; if (r.Data.ContainsKey("height")) { try { h = Convert.ToInt32(r.Data["height"]); } catch { } }
                    preview.LastCardHeight = h; preview.RefreshPreview();
                    showButton.Text = "Обновить подсказку";
                    SetFeedback("Подсказка на экране", Palette.Green);
                    ApplyStatus(r.Data);
                }
                else
                {
                    showButton.Text = previousText;
                    SetFeedback(FriendlyError(r.Error), Palette.Red);
                }
            }
            finally
            {
                mutating = false;
                if (!IsDisposed)
                {
                    showButton.Enabled = true; clearButton.Enabled = true; pickButton.Enabled = true;
                    if (activeId != null) showButton.Text = "Обновить подсказку";
                }
            }
            if (!closing && !IsDisposed) await RefreshStatus(true);
        }

        private async Task ClearOverlayAsync()
        {
            if (mutating || picking || closing) return;
            mutating = true;
            clearButton.Enabled = false; showButton.Enabled = false; pickButton.Enabled = false;
            SetFeedback("Скрываю подсказки…", Palette.Muted);
            try
            {
                var r = await Task.Run(() => bridge.Call("clear", null));
                if (closing || IsDisposed) return;
                if (r.Ok)
                {
                    activeId = null;
                    showButton.Text = "Показать подсказку";
                    SetFeedback("Все подсказки скрыты", Palette.TextSoft);
                    ApplyStatus(r.Data);
                }
                else SetFeedback(FriendlyError(r.Error), Palette.Red);
            }
            finally
            {
                mutating = false;
                if (!IsDisposed) { clearButton.Enabled = true; showButton.Enabled = true; pickButton.Enabled = true; }
            }
            if (!closing && !IsDisposed) await RefreshStatus(true);
        }

        // ---------- arrow target picker ----------
        private void UpdateTargetUi()
        {
            bool has = targetPoint.HasValue;
            if (has)
            {
                targetStatus.Text = String.Format("Цель: X {0}, Y {1} · выбрана на экране", targetPoint.Value.X, targetPoint.Value.Y);
                targetStatus.ForeColor = arrowToggle.Checked ? Palette.CyanSoft : Palette.Muted;
                pickButton.Text = "Изменить цель";
            }
            else
            {
                targetStatus.Text = "Укажите элемент на экране — это необязательно";
                targetStatus.ForeColor = Palette.Muted;
                pickButton.Text = "Выбрать цель…";
            }
            preview.ArrowEnabled = arrowToggle.Checked && has;
            preview.Target = targetPoint;
            preview.RefreshPreview();
        }

        private void EnableArrowAndPick()
        {
            if (picking || mutating || closing) return;
            suppressArrowPrompt = true; arrowToggle.Checked = true; suppressArrowPrompt = false;
            UpdateTargetUi();
            BeginPickTarget(false);
        }

        private async void BeginPickTarget(bool toggleAlreadyOn)
        {
            if (picking || mutating || closing) return;
            mutating = true;
            string previousFeedback = feedbackLabel.Text; Color previousColor = feedbackLabel.ForeColor;
            arrowToggle.Enabled = false; pickButton.Enabled = false; showButton.Enabled = false; clearButton.Enabled = false;
            showButton.Text = "Выбор цели…";
            SetFeedback("Панель скрыта: укажите элемент на экране", Palette.Muted);
            bool instructionShown = false;
            try
            {
                var cleared = await Task.Run(() => bridge.Call("clear", null));
                if (!cleared.Ok) { SetFeedback(FriendlyError(cleared.Error), Palette.Red); return; }
                activeId = null;
                if (closing || IsDisposed) return;
                var input = new Dictionary<string, object>();
                input["id"] = "panel-picker";
                input["text"] = "Кликните по элементу, который нужно объяснить.\nEsc — отменить выбор.";
                input["anchor"] = "top-center"; input["width"] = 500; input["font_size"] = 19;
                var r = await Task.Run(() => bridge.Call("show", input));
                if (closing || IsDisposed) return;
                if (!r.Ok) { SetFeedback(FriendlyError(r.Error), Palette.Red); return; }
                instructionShown = true;
                picking = true;
                pickHandled = false; pickLeftWasDown = false;
                Hide();
                hookProc = new NativeMethods.LowLevelMouseProc(MouseHookProc);
                mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, hookProc, NativeMethods.GetModuleHandle(null), 0);
                if (mouseHook == IntPtr.Zero)
                {
                    picking = false;
                    try { var ign = await Task.Run(() => bridge.Call("clear", null)); } catch { }
                    ShowPanel();
                    SetFeedback("Не удалось начать выбор цели. Попробуйте ещё раз.", Palette.Red);
                    return;
                }
                pickTimer.Start();
            }
            catch (Exception ex) { if (!closing) SetFeedback(FriendlyError(ex.Message), Palette.Red); }
            finally
            {
                if (!picking)
                {
                    mutating = false;
                    if (!IsDisposed)
                    {
                        arrowToggle.Enabled = true; pickButton.Enabled = true; showButton.Enabled = true; clearButton.Enabled = true;
                        showButton.Text = activeId != null ? "Обновить подсказку" : "Показать подсказку";
                        if (!instructionShown && String.IsNullOrEmpty(feedbackLabel.Text) == false && feedbackLabel.ForeColor != Palette.Red) SetFeedback(previousFeedback, previousColor);
                    }
                }
            }
        }

        private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_LBUTTONDOWN && picking && !pickHandled)
            {
                var info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                Point pt = new Point(info.pt.X, info.pt.Y);
                pickHandled = true;
                if (!IsDisposed) BeginInvoke((Action)delegate { FinishPick(pt, false); });
                return (IntPtr)1;
            }
            return NativeMethods.CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        private void UnhookMouse()
        {
            if (mouseHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(mouseHook);
                mouseHook = IntPtr.Zero;
            }
        }

        private async void FinishPick(Point? chosen, bool cancelled)
        {
            if (!picking) return;
            picking = false;
            pickTimer.Stop(); UnhookMouse();
            if (!cancelled && chosen.HasValue)
            {
                targetPoint = chosen;
                suppressArrowPrompt = true; arrowToggle.Checked = true; suppressArrowPrompt = false;
            }
            else if (targetPoint == null)
            {
                suppressArrowPrompt = true; arrowToggle.Checked = false; suppressArrowPrompt = false;
            }
            UpdateTargetUi();
            try { await Task.Run(() => bridge.Call("clear", null)); } catch { }
            if (closing || IsDisposed) return;
            arrowToggle.Enabled = true; pickButton.Enabled = true; showButton.Enabled = true; clearButton.Enabled = true;
            mutating = false;
            activeId = null; showButton.Text = "Показать подсказку";
            ShowPanel();
            if (!cancelled && chosen.HasValue) SetFeedback("Цель выбрана. Нажмите «Показать подсказку».", Palette.Gold);
            else if (cancelled && targetPoint.HasValue) SetFeedback("Выбор отменён. Прежняя цель сохранена.", Palette.TextSoft);
            else SetFeedback("Выбор цели отменён.", Palette.TextSoft);
            await RefreshStatus(true);
        }

        // ---------- window, hotkeys, tray ----------
        private void ShowPanel()
        {
            if (closing || IsDisposed) return;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate(); BringToFront();
        }

        private void TogglePanel()
        {
            if (picking || closing) return;
            if (Visible && WindowState != FormWindowState.Minimized && ContainsFocus) Hide();
            else ShowPanel();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int dark = 1; NativeMethods.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); } catch { }
            if (!hotkeysRegistered)
            {
                bool h = NativeMethods.RegisterHotKey(Handle, HotkeyToggle, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.H);
                bool l = NativeMethods.RegisterHotKey(Handle, HotkeyClear, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.L);
                hotkeysRegistered = true;
                if (!h || !l) { /* The buttons remain available if another application owns a shortcut. */ }
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (hotkeysRegistered)
            {
                NativeMethods.UnregisterHotKey(Handle, HotkeyToggle);
                NativeMethods.UnregisterHotKey(Handle, HotkeyClear);
                hotkeysRegistered = false;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312)
            {
                int id = m.WParam.ToInt32();
                if (id == HotkeyToggle) { TogglePanel(); return; }
                if (id == HotkeyClear) { if (!picking && !mutating) { var ignored = ClearOverlayAsync(); } return; }
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter))
            {
                if (!picking && !mutating) { var ignored = ShowOverlayAsync(); }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private static void ScaleLayoutTree(Control parent, float factor)
        {
            foreach (Control c in parent.Controls)
            {
                c.Bounds = new Rectangle(
                    (int)Math.Round(c.Left * factor), (int)Math.Round(c.Top * factor),
                    (int)Math.Round(c.Width * factor), (int)Math.Round(c.Height * factor));
                ScaleLayoutTree(c, factor);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (layoutScaled) return;
            float dpi;
            using (var g = CreateGraphics()) dpi = g.DpiX;
            float factor = dpi / 96f;
            if (factor < 0.9f) factor = 1f;
            Draw.Scale = factor;
            if (Math.Abs(factor - 1f) > 0.001f)
            {
                SuspendLayout();
                ScaleLayoutTree(this, factor);
                ClientSize = new Size((int)Math.Round(ClientSize.Width * factor), (int)Math.Round(ClientSize.Height * factor));
                ResumeLayout(true);
            }
            var workArea = Screen.FromHandle(Handle).WorkingArea;
            int left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
            int top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(left, top);
            layoutScaled = true;
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            statusTimer.Start();
            await RefreshStatus(true);
            textBox.Focus();
            textBox.Select(textBox.TextLength, 0);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            statusTimer.Stop(); pickTimer.Stop();
            picking = false; UnhookMouse();
            if (tray != null) tray.Visible = false;
            try { bridge.Call("close", null); } catch { }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (statusTimer != null) statusTimer.Dispose();
            if (pickTimer != null) pickTimer.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (trayMenu != null) trayMenu.Dispose();
            if (ownedIcon != null) ownedIcon.Dispose();
            tips.Dispose();
            base.OnFormClosed(e);
        }

        private static void EnableDoubleBuffering(Control c) { typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(c, true, null); }

        [STAThread]
        public static void Main()
        {
            try { NativeMethods.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                MessageBox.Show("Непредвиденная ошибка: " + e.Exception.Message, "Harness Overlay", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            Application.Run(new MainForm());
        }
    }
}
