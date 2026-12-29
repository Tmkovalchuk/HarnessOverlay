using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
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
        private Timer pickTimer;
        private Timer statusTimer;
        private PickSurface pickSurface;
        private readonly VoiceClient voice;
        private readonly SkydiveAgent skydiveAgent;
        private SkydivePill skydivePill;
        private Timer killSwitchTimer;
        private bool escWasDown;
        private DateTime lastEscPress = DateTime.MinValue;
        private PillButton voiceButton;
        private VoiceMeter voiceMeter;
        private Label voiceStatus;
        private bool voiceReady;
        private bool voiceListening;
        private bool voiceErrorPending;
        private SkydiveRunMode skydiveMode = SkydiveRunMode.Guide;
        private bool picking;
        private bool suppressArrowPrompt;
        private bool mutating;
        private bool closing;
        private bool hotkeysRegistered;
        private bool layoutScaled;
        private Point? targetPoint;
        private Rectangle? targetRegion;
        private string activeId;
        private const int HotkeyToggle = 0x484F;
        private const int HotkeyClear = 0x484C;
        private const int HotkeyVoice = 0x4856;
        private const int HotkeySkydive = 0x4853;
        private const string DefaultText = "Нажмите «Далее», чтобы перейти к следующему шагу.";

        public MainForm()
        {
            projectRoot = Application.StartupPath;
            bridge = new OverlayBridge(Path.Combine(projectRoot, "app"));
            skydiveAgent = new SkydiveAgent(projectRoot, bridge);
            skydiveAgent.StatusChanged += OnAgentStatusChanged;
            skydiveAgent.SelfHudBoundsProvider = delegate { return (skydivePill != null && !skydivePill.IsDisposed && skydivePill.Visible) ? skydivePill.Bounds : Rectangle.Empty; };
            voice = new VoiceClient(projectRoot); voice.Message += OnVoiceMessage;
            BuildSkydivePill();
            Text = "Harness Overlay";
            ClientSize = new Size(1100, 924);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            // Skydive: at login only the floating HUD capsule + tray icon appear. The full panel is opened on demand (≡, Ctrl+Alt+H, or the tray).
            ShowInTaskbar = false;
            Opacity = 0;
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
            BuildVoicePanel();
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
            title.Text = "Стрелка и рамка"; title.AutoSize = true; title.Location = new Point(82, 15);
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
            tips.SetToolTip(pickButton, "Скрыть панель и выбрать элемент: обведите его мышью для золотой рамки или кликните для стрелки к точке. Цель не получит лишний клик.");
            tips.SetToolTip(arrowToggle, "Показать золотую рамку вокруг выбранной области и стрелку к ней.");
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

        private void BuildVoicePanel()
        {
            var panel = new RoundedPanel();
            panel.Bounds = new Rectangle(38, 818, 1024, 88);
            panel.FillColor = Color.FromArgb(15, 29, 46); panel.BorderColor = Color.FromArgb(39, 74, 93); panel.Radius = 17;
            Controls.Add(panel);
            var caption = new Label();
            caption.Text = "ГОЛОСОВОЙ ПОМОЩНИК  ·  РУССКАЯ РЕЧЬ"; caption.AutoSize = true; caption.Location = new Point(22, 11);
            caption.Font = new Font("Segoe UI Semibold", 8.25F, FontStyle.Regular, GraphicsUnit.Point);
            caption.ForeColor = Palette.Gold; caption.BackColor = Color.Transparent;
            panel.Controls.Add(caption);
            voiceStatus = new Label();
            voiceStatus.Text = "Подготовка локального распознавания…"; voiceStatus.AutoSize = false;
            voiceStatus.Bounds = new Rectangle(22, 36, 636, 34); voiceStatus.AutoEllipsis = true; voiceStatus.TextAlign = ContentAlignment.MiddleLeft;
            voiceStatus.Font = new Font("Segoe UI Semibold", 10F, FontStyle.Regular, GraphicsUnit.Point);
            voiceStatus.ForeColor = Palette.TextSoft; voiceStatus.BackColor = Color.Transparent;
            panel.Controls.Add(voiceStatus);
            voiceMeter = new VoiceMeter(); voiceMeter.Bounds = new Rectangle(674, 32, 96, 32); panel.Controls.Add(voiceMeter);
            voiceButton = new PillButton();
            voiceButton.Bounds = new Rectangle(788, 21, 214, 46); voiceButton.Text = "Подготовка голоса…"; voiceButton.Radius = 12;
            voiceButton.Font = new Font("Segoe UI Semibold", 10.5F, FontStyle.Regular, GraphicsUnit.Point);
            voiceButton.Activated += delegate { ToggleVoice(); };
            panel.Controls.Add(voiceButton); StyleVoiceButton(false, false, false);
            tips.SetToolTip(voiceButton, "Включить или выключить микрофон (Ctrl + Alt + V). Речь распознаётся локально, на этом компьютере.");
        }

        private void SetVoiceStatus(string text, Color color)
        {
            if (voiceStatus == null || voiceStatus.IsDisposed) return;
            voiceStatus.Text = text; voiceStatus.ForeColor = color; voiceStatus.Invalidate();
        }

        private void StyleVoiceButton(bool enabled, bool active, bool error)
        {
            if (voiceButton == null || voiceButton.IsDisposed) return;
            voiceButton.Enabled = enabled;
            if (!enabled)
            {
                voiceButton.FillColor = Palette.SurfaceRaised; voiceButton.GradientTo = Palette.SurfaceRaised;
                voiceButton.HoverColor = Palette.SurfaceRaised; voiceButton.PressColor = Palette.SurfaceRaised;
                voiceButton.BorderColor = Palette.Border; voiceButton.TextColor = Palette.Muted;
            }
            else if (active)
            {
                voiceButton.FillColor = Color.FromArgb(24, 61, 66); voiceButton.GradientTo = Color.FromArgb(24, 61, 66);
                voiceButton.HoverColor = Color.FromArgb(31, 79, 83); voiceButton.PressColor = Color.FromArgb(20, 52, 58);
                voiceButton.BorderColor = Palette.Gold; voiceButton.TextColor = Palette.Gold;
            }
            else
            {
                voiceButton.FillColor = Palette.SurfaceRaised; voiceButton.GradientTo = Palette.SurfaceRaised;
                voiceButton.HoverColor = Palette.Border; voiceButton.PressColor = Palette.BorderSoft;
                voiceButton.BorderColor = error ? Palette.Red : Palette.CyanSoft; voiceButton.TextColor = error ? Palette.Red : Palette.CyanBright;
            }
            voiceButton.BorderWidth = 1.15f; voiceButton.Invalidate();
        }

        private void StartVoiceWorker()
        {
            if (closing) return;
            voiceReady = false; voiceListening = false; voiceErrorPending = false;
            if (voiceMeter != null) voiceMeter.SetInput(0f, false);
            voiceButton.Text = "Запускаю голос…"; StyleVoiceButton(false, false, false);
            SetVoiceStatus("Запускаю локальный голосовой помощник…", Palette.Gold);
            if (!voice.Start())
            {
                voiceButton.Text = "Повторить запуск"; StyleVoiceButton(true, false, true);
            }
        }

        private void ToggleVoice()
        {
            if (closing || voiceButton == null || !voiceButton.Enabled) return;
            if (!voice.Running) { StartVoiceWorker(); return; }
            if (!voiceReady) return;
            voiceErrorPending = false;
            if (voiceListening)
            {
                voiceButton.Text = "Выключаю…"; StyleVoiceButton(false, false, false);
                SetVoiceStatus("Выключаю микрофон…", Palette.TextSoft); voice.Send("stop");
            }
            else
            {
                voiceButton.Text = "Включаю…"; StyleVoiceButton(false, false, false);
                SetVoiceStatus("Открываю микрофон…", Palette.Gold); voice.Send("start");
            }
        }

        private static string VoiceText(Dictionary<string, object> data, string key)
        {
            object value; return data.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : "";
        }

        private static double VoiceNumber(Dictionary<string, object> data, string key)
        {
            object value; double number;
            if (data.TryGetValue(key, out value) && value != null && double.TryParse(Convert.ToString(value), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number)) return number;
            return 0;
        }

        private void BuildSkydivePill()
        {
            skydivePill = new SkydivePill();
            skydivePill.MicToggled += delegate { ToggleVoice(); };
            skydivePill.ModeChanged += delegate(SkydiveRunMode mode)
            {
                // Switching mode must never leave a stale pencil card on screen or a hidden old loop (e.g. Watch) running.
                if (skydiveAgent != null) { try { skydiveAgent.Cancel(); } catch { } }
                if (!closing && !picking && !mutating)
                {
                    try { SkydiveNative.FastOverlayFire(Application.StartupPath, new Dictionary<string, object> { { "action", "clear" } }, null); } catch { }
                }
                skydiveMode = mode;
                bool isAct = (mode == SkydiveRunMode.Act);
                if (voice != null && voice.Running)
                {
                    voice.SendPayload(new Dictionary<string, object> { { "command", "set_mode" }, { "mode", isAct ? "act" : "guide" } });
                }
                if (mode == SkydiveRunMode.Watch)
                {
                    SetVoiceStatus("Режим «Проверяй» · DeepSeek Harness проверяет ваши действия", Palette.CyanBright);
                    if (skydivePill != null && !skydivePill.IsDisposed)
                        skydivePill.SetVoiceState(SkydiveVisualState.Thinking, "Проверяй · введите цель, я проверю каждый шаг", voiceReady, voiceListening);
                }
                else
                {
                    SetVoiceStatus(isAct ? "Режим «Сделай» · быстрый Computer-Use (сам нажимает)" : "Режим «Покажи» · только карандашная обводка", isAct ? Palette.Green : Palette.CyanSoft);
                    if (skydivePill != null && !skydivePill.IsDisposed)
                        skydivePill.SetVoiceState(isAct ? SkydiveVisualState.Acting : (voiceListening ? SkydiveVisualState.Listening : SkydiveVisualState.Idle), isAct ? "Сделай · быстрый Computer-Use" : "Покажи · только обводка", voiceReady, voiceListening);
                }
            };
            skydivePill.StopRequested += delegate { TriggerKillSwitch(); };
            skydivePill.StudioRequested += delegate { TogglePanel(); };
            skydivePill.PromptSubmitted += delegate(string text)
            {
                if (skydiveAgent != null && skydiveAgent.HasApiKey)
                {
                    skydiveAgent.StartTask(text, skydiveMode);
                }
                else if (voice != null && voice.Running)
                {
                    voice.SendPayload(new Dictionary<string, object> { { "command", "ask" }, { "text", text } });
                }
                else
                {
                    SetVoiceStatus("Задайте DEEPSEEK_API_KEY или дождитесь запуска голоса…", Palette.Gold);
                }
            };
        }

        private void OnAgentStatusChanged(SkydiveVisualState state, string message)
        {
            if (closing || IsDisposed) return;
            try
            {
                Action apply = delegate
                {
                    if (closing || IsDisposed) return;
                    Color c = Palette.CyanSoft;
                    if (state == SkydiveVisualState.Error) c = Palette.Red;
                    else if (state == SkydiveVisualState.Acting) c = Palette.Green;
                    else if (state == SkydiveVisualState.Thinking) c = Palette.Gold;
                    SetVoiceStatus(message, c);
                    if (skydivePill != null && !skydivePill.IsDisposed)
                        skydivePill.SetVoiceState(state, message, voiceReady, voiceListening);
                };
                if (IsHandleCreated && InvokeRequired) BeginInvoke(apply);
                else apply();
            }
            catch { }
        }

        private void ToggleSkydivePill()
        {
            if (closing || skydivePill == null || skydivePill.IsDisposed) return;
            if (skydivePill.Visible) skydivePill.Hide();
            else { skydivePill.Show(); skydivePill.TopMost = true; }
        }

        private void TriggerKillSwitch()
        {
            if (closing) return;
            if (skydiveAgent != null) skydiveAgent.Cancel();
            if (voice != null && voice.Running) voice.Send("abort");
            if (!picking && !mutating) { var ignored = ClearOverlayAsync(); }
            SetVoiceStatus("Остановлено (Kill Switch · двойной Esc)", Palette.Red);
            if (skydivePill != null && !skydivePill.IsDisposed)
                skydivePill.SetVoiceState(voiceListening ? SkydiveVisualState.Listening : SkydiveVisualState.Idle, "Остановлено", voiceReady, voiceListening);
        }

        private void OnVoiceMessage(Dictionary<string, object> data)
        {
            if (closing || data == null) return;
            string kind = VoiceText(data, "event");
            if (kind == "level")
            {
                if (!voiceListening) return;
                float energy = (float)VoiceNumber(data, "value");
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(delegate
                        {
                            try
                            {
                                if (!closing && voiceMeter != null) voiceMeter.SetInput(energy, voiceListening);
                                if (!closing && skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetEnergy(energy);
                            }
                            catch { }
                        }));
                }
                catch { }
                return;
            }
            try
            {
                if (IsHandleCreated && InvokeRequired) BeginInvoke(new Action(delegate { ApplyVoiceEvent(kind, data); }));
                else ApplyVoiceEvent(kind, data);
            }
            catch { }
        }

        private void ApplyVoiceEvent(string kind, Dictionary<string, object> data)
        {
            if (closing || voiceButton == null || voiceButton.IsDisposed) return;
            if (kind == "loading")
            {
                voiceReady = false; voiceListening = false; voiceErrorPending = false; voiceMeter.SetInput(0f, false);
                voiceButton.Text = "Подготовка голоса…"; StyleVoiceButton(false, false, false);
                SetVoiceStatus("Загружаю русскую модель Whisper…", Palette.Gold);
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Loading, "Skydive · Загружаю Whisper…", false, false);
            }
            else if (kind == "ready")
            {
                voiceReady = true; voiceListening = false; voiceErrorPending = false; voiceMeter.SetInput(0f, false);
                voiceButton.Text = "Включить голос"; StyleVoiceButton(true, false, false);
                SetVoiceStatus("Готова слушать · Whisper · русский язык · локально", Palette.CyanSoft);
                if (voice != null && voice.Running)
                    voice.SendPayload(new Dictionary<string, object> { { "command", "set_mode" }, { "mode", skydiveMode == SkydiveRunMode.Act ? "act" : "guide" } });
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Idle, "Skydive готов", true, false);
            }
            else if (kind == "listening")
            {
                voiceReady = true; voiceListening = true; voiceErrorPending = false;
                voiceButton.Text = "Выключить голос"; StyleVoiceButton(true, true, false);
                SetVoiceStatus("Слушаю… задайте вопрос вслух", Palette.Green); voiceMeter.SetInput(0.04f, true);
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Listening, "Слушаю… говорите свободно", true, true);
            }
            else if (kind == "speech_start")
            {
                voiceErrorPending = false; SetVoiceStatus("Слышу речь…", Palette.CyanBright);
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Hearing, "Слышу вас…", voiceReady, voiceListening);
            }
            else if (kind == "transcribing")
            {
                SetVoiceStatus("Распознаю русскую речь…", Palette.CyanSoft);
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Thinking, "Распознаю речь…", voiceReady, voiceListening);
            }
            else if (kind == "speech")
            {
                voiceErrorPending = false;
                string text = VoiceText(data, "text"); long ms = (long)Math.Round(VoiceNumber(data, "stt_ms"));
                SetVoiceStatus("«" + text + "»  ·  " + ms.ToString() + " мс", Palette.TextSoft);
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Thinking, "«" + text + "»", voiceReady, voiceListening);
            }
            else if (kind == "thinking")
            {
                SetVoiceStatus("Смотрю на экран и думаю через DeepSeek Harness…", Palette.Gold);
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Thinking, "Смотрю на экран и думаю…", voiceReady, voiceListening);
            }
            else if (kind == "answer")
            {
                voiceErrorPending = false; string source = VoiceText(data, "source"); string answer = VoiceText(data, "text");
                if (source == "local")
                {
                    string expression = VoiceText(data, "expression"); long ms = (long)Math.Round(VoiceNumber(data, "total_ms"));
                    SetVoiceStatus("Готово за " + ms.ToString() + " мс · локально: " + expression + " = " + answer, Palette.Green);
                }
                else if (source == "command") SetVoiceStatus("Команда выполнена · " + answer, Palette.Green);
                else
                {
                    double ms = VoiceNumber(data, "total_ms"); string time = (ms / 1000.0).ToString("0.0");
                    SetVoiceStatus("Ответ DeepSeek Harness готов за " + time + " с · " + answer, Palette.Green);
                }
                string hud = VoiceText(data, "hud_status");
                if (skydivePill != null && !skydivePill.IsDisposed)
                    skydivePill.SetVoiceState(voiceListening ? SkydiveVisualState.Listening : SkydiveVisualState.Idle, hud.Length > 0 ? hud : "Готово", voiceReady, voiceListening);
            }
            else if (kind == "aborted")
            {
                SetVoiceStatus("Остановлено.", Palette.Gold);
                if (skydivePill != null && !skydivePill.IsDisposed)
                    skydivePill.SetVoiceState(voiceListening ? SkydiveVisualState.Listening : SkydiveVisualState.Idle, "Остановлено", voiceReady, voiceListening);
            }
            else if (kind == "idle")
            {
                if (voiceListening)
                {
                    SetVoiceStatus("Слушаю… задайте вопрос вслух", Palette.Green);
                    if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Listening, "Слушаю… говорите свободно", voiceReady, true);
                }
            }
            else if (kind == "error")
            {
                voiceErrorPending = true; string message = VoiceText(data, "message");
                SetVoiceStatus(message.Length > 0 ? message : "Голосовой помощник сообщил об ошибке.", Palette.Red);
                if (!voiceReady) { voiceButton.Text = "Повторить запуск"; StyleVoiceButton(true, false, true); }
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Error, message, voiceReady, voiceListening);
            }
            else if (kind == "stopped")
            {
                voiceListening = false; voiceMeter.SetInput(0f, false);
                if (voiceReady)
                {
                    voiceButton.Text = "Включить голос"; StyleVoiceButton(true, false, voiceErrorPending);
                    if (!voiceErrorPending) SetVoiceStatus("Микрофон выключен · нажмите «Включить голос»", Palette.TextSoft);
                }
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Idle, "Skydive · Микрофон выключен", voiceReady, false);
            }
            else if (kind == "exited")
            {
                voiceReady = false; voiceListening = false; voiceMeter.SetInput(0f, false);
                voiceButton.Text = "Запустить голос"; StyleVoiceButton(true, false, voiceErrorPending);
                if (!voiceErrorPending) SetVoiceStatus(VoiceText(data, "message"), Palette.Gold);
                if (skydivePill != null && !skydivePill.IsDisposed) skydivePill.SetVoiceState(SkydiveVisualState.Error, "Голосовой модуль остановлен", false, false);
            }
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
            shortcuts.Bounds = new Rectangle(684, 431, 378, 209);
            Controls.Add(shortcuts);

            var note = new RoundedPanel();
            note.Bounds = new Rectangle(684, 656, 378, 97);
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
            trayMenu.Items.Add("Показать / скрыть Skydive HUD").Click += delegate { ToggleSkydivePill(); };
            trayMenu.Items.Add("Вечный присмотр (Проверяй мои действия)").Click += delegate
            {
                skydiveMode = SkydiveRunMode.Watch;
                if (skydivePill != null && !skydivePill.IsDisposed) { skydivePill.SetMode(SkydiveRunMode.Watch); skydivePill.Show(); skydivePill.TopMost = true; }
                if (skydiveAgent != null) skydiveAgent.StartTask("Присматривай за моими действиями, предупреждай об ошибках и подсказывай лучший следующий шаг", SkydiveRunMode.Watch);
            };
            trayMenu.Items.Add("Запустить DeepSeek Harness (Computer-Use)").Click += delegate { if (skydiveAgent != null) skydiveAgent.LaunchDeepSeekHarness(); };
            var autoStartItem = new ToolStripMenuItem("Автозапуск с Windows");
            autoStartItem.Checked = IsAutoStartEnabled();
            autoStartItem.Click += delegate
            {
                bool next = !IsAutoStartEnabled();
                SetAutoStart(next);
                autoStartItem.Checked = IsAutoStartEnabled();
            };
            trayMenu.Items.Add(autoStartItem);
            trayMenu.Items.Add("Скрыть все подсказки").Click += async delegate { await ClearOverlayAsync(); };
            trayMenu.Items.Add("Стоп (Kill Switch)").Click += delegate { TriggerKillSwitch(); };
            trayMenu.Items.Add("Открыть лог (skydive.log)").Click += delegate
            {
                try
                {
                    string lp = Path.Combine(projectRoot, "skydive.log");
                    if (!File.Exists(lp)) File.WriteAllText(lp, "Лог пока пуст.\r\n");
                    System.Diagnostics.Process.Start("notepad.exe", lp);
                }
                catch { }
            };
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Выход").Click += delegate { Close(); };
            tray = new NotifyIcon();
            tray.Icon = Icon ?? SystemIcons.Application; tray.Text = "Harness Overlay · Skydive"; tray.ContextMenuStrip = trayMenu;
            tray.MouseDoubleClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowPanel(); };
            // Register with the notification area once the message loop is running (OnShown).
            statusTimer = new Timer(); statusTimer.Interval = 3000;
            statusTimer.Tick += async delegate { await RefreshStatus(true); };
            pickTimer = new Timer(); pickTimer.Interval = 40;
            pickTimer.Tick += delegate
            {
                // Esc works through normal keyboard focus on PickSurface; this polling
                // fallback also lets the user cancel if focus is taken by another window.
                if (picking && !closing && (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0)
                    FinishPick(null, Point.Empty, true);
            };
            killSwitchTimer = new Timer(); killSwitchTimer.Interval = 45;
            killSwitchTimer.Tick += delegate
            {
                if (closing || picking) { escWasDown = false; return; }
                bool down = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;
                if (down && !escWasDown)
                {
                    DateTime now = DateTime.UtcNow;
                    if ((now - lastEscPress).TotalMilliseconds <= 550)
                    {
                        lastEscPress = DateTime.MinValue;
                        TriggerKillSwitch();
                    }
                    else
                    {
                        lastEscPress = now;
                    }
                }
                escWasDown = down;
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
                if (ids != null && !(ids is string))
                {
                    bool found = false;
                    string firstId = null;
                    foreach (object id in ids)
                    {
                        string value = Convert.ToString(id);
                        if (firstId == null) firstId = value;
                        if (activeId != null && value == activeId) { found = true; break; }
                    }
                    if (!found)
                    {
                        // Adopt a hint created by Harness so the panel can update or clear it in place.
                        activeId = firstId;
                        showButton.Text = activeId != null ? "Обновить подсказку" : "Показать подсказку";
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
            input["width"] = widthSlider.Value;
            input["font_size"] = fontSlider.Value;
            if (arrowToggle.Checked && targetRegion.HasValue && targetRegion.Value.Width > 0 && targetRegion.Value.Height > 0)
            {
                // The engine positions a framed target automatically, beside the element.
                var rr = targetRegion.Value;
                input["target_rect"] = new Dictionary<string, object> { { "x", rr.X }, { "y", rr.Y }, { "width", rr.Width }, { "height", rr.Height } };
            }
            else input["anchor"] = selectedAnchor;
            if (arrowToggle.Checked && !targetRegion.HasValue && targetPoint.HasValue)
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
                    preview.PlacementSide = (r.Data.ContainsKey("auto_side") && r.Data["auto_side"] != null) ? Convert.ToString(r.Data["auto_side"]) : null;
                    preview.RefreshPreview();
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
            if (has && targetRegion.HasValue)
            {
                targetStatus.Text = String.Format("Область {0} × {1} px · рамка и умное размещение", targetRegion.Value.Width, targetRegion.Value.Height);
                targetStatus.ForeColor = arrowToggle.Checked ? Palette.Gold : Palette.Muted;
                pickButton.Text = "Изменить область";
            }
            else if (has)
            {
                targetStatus.Text = String.Format("Точка X {0}, Y {1} · стрелка к курсору", targetPoint.Value.X, targetPoint.Value.Y);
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
            preview.TargetRect = targetRegion;
            preview.AutoPlacement = arrowToggle.Checked && targetRegion.HasValue;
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
                input["text"] = "Обведите элемент мышью — появится золотая рамка.\nКороткий клик — только стрелка к точке.\nEsc — отменить выбор.";
                input["anchor"] = "top-center"; input["width"] = 500; input["font_size"] = 19;
                var r = await Task.Run(() => bridge.Call("show", input));
                if (closing || IsDisposed) return;
                if (!r.Ok) { SetFeedback(FriendlyError(r.Error), Palette.Red); return; }
                instructionShown = true;
                picking = true;
                Hide();
                pickSurface = new PickSurface(SystemInformation.VirtualScreen, OnPickSurfaceCompleted);
                pickSurface.Show();
                pickSurface.Activate();
                pickSurface.Focus();
                pickTimer.Start();
            }
            catch
            {
                picking = false;
                ClosePickSurface();
                if (!closing)
                {
                    try { bridge.Call("clear", null); } catch { }
                    ShowPanel();
                    SetFeedback("Не удалось начать выбор цели. Попробуйте ещё раз.", Palette.Red);
                }
            }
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

        private void OnPickSurfaceCompleted(Rectangle? area, Point point, bool cancelled)
        {
            if (picking && !closing) FinishPick(area, point, cancelled);
        }

        private void ClosePickSurface()
        {
            var surface = pickSurface;
            pickSurface = null;
            if (surface == null) return;
            try { if (!surface.IsDisposed) { surface.Hide(); surface.Dispose(); } } catch { }
        }

        private async void FinishPick(Rectangle? chosenArea, Point chosen, bool cancelled)
        {
            if (!picking) return;
            picking = false;
            pickTimer.Stop();
            if (pickSurface != null) pickSurface.Hide();
            if (!cancelled && chosenArea.HasValue)
            {
                targetRegion = chosenArea;
                targetPoint = new Point(chosenArea.Value.X + chosenArea.Value.Width / 2, chosenArea.Value.Y + chosenArea.Value.Height / 2);
                preview.PlacementSide = null;
                suppressArrowPrompt = true; arrowToggle.Checked = true; suppressArrowPrompt = false;
            }
            else if (!cancelled)
            {
                targetRegion = null;
                targetPoint = chosen;
                preview.PlacementSide = null;
                suppressArrowPrompt = true; arrowToggle.Checked = true; suppressArrowPrompt = false;
            }
            else if (targetPoint == null)
            {
                suppressArrowPrompt = true; arrowToggle.Checked = false; suppressArrowPrompt = false;
            }
            UpdateTargetUi();
            try { await Task.Run(() => bridge.Call("clear", null)); } catch { }
            if (closing || IsDisposed) return;
            ClosePickSurface();
            arrowToggle.Enabled = true; pickButton.Enabled = true; showButton.Enabled = true; clearButton.Enabled = true;
            mutating = false;
            activeId = null; showButton.Text = "Показать подсказку";
            ShowPanel();
            if (!cancelled && chosenArea.HasValue) SetFeedback("Область выделена. Нажмите «Показать подсказку».", Palette.Gold);
            else if (!cancelled) SetFeedback("Точка выбрана. Нажмите «Показать подсказку».", Palette.Gold);
            else if (cancelled && targetPoint.HasValue) SetFeedback("Выбор отменён. Прежняя цель сохранена.", Palette.TextSoft);
            else SetFeedback("Выбор цели отменён.", Palette.TextSoft);
            await RefreshStatus(true);
        }

        // ---------- window, hotkeys, tray ----------
        private const string AutoStartRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "HarnessOverlaySkydive";

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutoStartRegKey, false))
                    return key != null && key.GetValue(AutoStartValueName) != null;
            }
            catch { return false; }
        }

        private static void SetAutoStart(bool enable)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutoStartRegKey, true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue(AutoStartValueName, "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue(AutoStartValueName, false);
                }
            }
            catch { }
        }

        private void ShowPanel()
        {
            if (closing || IsDisposed) return;
            Opacity = 1;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate(); BringToFront();
        }

        private void TogglePanel()
        {
            if (picking || closing) return;
            if (Visible && WindowState != FormWindowState.Minimized) Hide();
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
                bool v = NativeMethods.RegisterHotKey(Handle, HotkeyVoice, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.V);
                bool s = NativeMethods.RegisterHotKey(Handle, HotkeySkydive, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.S);
                hotkeysRegistered = true;
                if (!h || !l || !v || !s) { /* The buttons remain available if another application owns a shortcut. */ }
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (hotkeysRegistered)
            {
                NativeMethods.UnregisterHotKey(Handle, HotkeyToggle);
                NativeMethods.UnregisterHotKey(Handle, HotkeyClear);
                NativeMethods.UnregisterHotKey(Handle, HotkeyVoice);
                NativeMethods.UnregisterHotKey(Handle, HotkeySkydive);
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
                if (id == HotkeyVoice) { ToggleVoice(); return; }
                if (id == HotkeySkydive) { ToggleSkydivePill(); return; }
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
            // Register with the notification area once the window and message loop are live.
            if (tray != null) tray.Visible = true;
            if (skydivePill != null && !skydivePill.IsDisposed) { skydivePill.Show(); skydivePill.TopMost = true; }
            if (killSwitchTimer != null) killSwitchTimer.Start();
            if (skydiveAgent != null) { var ignored = Task.Run(delegate { skydiveAgent.EnsureDeepSeekHarnessRunning(false); }); }
            StartVoiceWorker();
            statusTimer.Start();
            await RefreshStatus(true);
            // Keep the studio panel hidden at startup: the Skydive HUD capsule is the whole interface until the user asks for the full panel.
            Hide();
            Opacity = 1;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            statusTimer.Stop(); pickTimer.Stop();
            if (killSwitchTimer != null) killSwitchTimer.Stop();
            picking = false; ClosePickSurface();
            if (skydivePill != null && !skydivePill.IsDisposed) { try { skydivePill.Hide(); skydivePill.Close(); } catch { } }
            if (tray != null) tray.Visible = false;
            try { if (skydiveAgent != null) skydiveAgent.Cancel(); } catch { }
            try { if (voice != null) voice.Stop(); } catch { }
            try { bridge.Call("close", null); } catch { }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (statusTimer != null) statusTimer.Dispose();
            if (pickTimer != null) pickTimer.Dispose();
            if (killSwitchTimer != null) killSwitchTimer.Dispose();
            ClosePickSurface();
            if (skydivePill != null) { try { skydivePill.Dispose(); } catch { } }
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (trayMenu != null) trayMenu.Dispose();
            if (ownedIcon != null) ownedIcon.Dispose();
            try { if (skydiveAgent != null) skydiveAgent.Dispose(); } catch { }
            try { if (voice != null) voice.Dispose(); } catch { }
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
