using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace HarnessOverlayApp
{
    public sealed class SkillStep
    {
        public string Tool;       // click | double_click | right_click | type_text | press_key | scroll
        public string Label;      // UIA control name if known
        public int NormX;         // 0..1000 fallback
        public int NormY;         // 0..1000 fallback
        public string Text;
        public bool PressEnter;
        public string Key;
        public string Direction;
        public int Amount;
    }

    public sealed class SkillEntry
    {
        public string Pattern;    // normalized phrase
        public string Process;    // "" = universal, or e.g. "Fusion360", "chrome"
        public string Source;     // "builtin" | "learned"
        public int Hits;
        public List<SkillStep> Steps = new List<SkillStep>();
    }

    /// <summary>Master Skydive Skill Library + Self-Learning Recorder. Instant 0ms-API replay of built-in and learned successful workflows.</summary>
    public sealed class SkydiveSkills
    {
        private readonly string storePath;
        private readonly object gate = new object();
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        private readonly List<SkillEntry> builtin = new List<SkillEntry>();
        private List<SkillEntry> learned = new List<SkillEntry>();

        public const string MasterPromptRules =
            "MASTER SKILL RULES:\n" +
            "1. ALWAYS think briefly in `reason`: what is on screen RIGHT NOW, what is already done, and what single next micro-action advances the goal.\n" +
            "2. ALWAYS prefer keyboard shortcuts when faster and unambiguous (Fusion 360: C=Circle, L=Line, R=Rectangle, E=Extrude, F=Fillet, H=Hole, D=Dimension, M=Move, Ctrl+S=Save; Browser: Ctrl+T/L/W, F5; Windows: Ctrl+C/V/Z/Y/F/A).\n" +
            "3. Fusion 360 CAD workflow:\n" +
            "   - Create Sketch is the FIRST leftmost icon under SOLID (~x=98, y=88). Extrude is the SECOND icon (~x=127, y=88).\n" +
            "   - IMPORTANT: Inside a Sketch, to draw a Circle (C): click center (500,500) THEN on the next step click a 2nd point away from center (e.g. 585,500) to COMPLETE the circle! Never type numbers while mouse is still on center.\n" +
            "   - IMPORTANT: To draw a 2-Point Rectangle (R): click first corner (475,475) THEN on the next step click opposite corner (525,525) to COMPLETE the square!\n" +
            "   - PRO TIP for a cylinder with a square hole: draw BOTH the outer circle (500,500 -> 585,500) AND the inner square (475,475 -> 525,525) in the SAME sketch, click Finish Sketch, press E (Extrude), click the ring between circle and square (~555,500), type 50 and press Enter!\n" +
            "   - NEVER click Finish Sketch while the sketch is still empty.\n" +
            "4. When clicking a visible button that has a yellow numbered badge [N], ALWAYS pass `mark: N`.\n" +
            "5. ALWAYS pass normalized 0..1000 coordinates for x,y. Never click the Skydive HUD capsule at the bottom. Call `done` ONLY when the requested 3D/UI result is visibly complete on screen.\n";

        public SkydiveSkills(string projectRoot)
        {
            storePath = Path.Combine(projectRoot, "app", "skydive_skills.json");
            SeedBuiltins();
            LoadLearned();
        }

        public static string Normalize(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            bool prevSpace = true;
            foreach (char raw in text.ToLowerInvariant())
            {
                char ch = raw == 'ё' ? 'е' : raw;
                if (char.IsLetterOrDigit(ch)) { sb.Append(ch); prevSpace = false; }
                else if (!prevSpace) { sb.Append(' '); prevSpace = true; }
            }
            return sb.ToString().Trim();
        }

        private void AddKeySkill(string process, string key, params string[] phrases)
        {
            foreach (string p in phrases)
            {
                var entry = new SkillEntry { Pattern = Normalize(p), Process = process ?? "", Source = "builtin", Hits = 0 };
                entry.Steps.Add(new SkillStep { Tool = "press_key", Key = key, Label = key.ToUpperInvariant() });
                builtin.Add(entry);
            }
        }

        private void SeedBuiltins()
        {
            // Universal editing & Windows instant skills
            AddKeySkill("", "ctrl+s", "сохрани", "сохранить", "сохрани файл", "save");
            AddKeySkill("", "ctrl+c", "скопируй", "копировать", "copy");
            AddKeySkill("", "ctrl+v", "вставь", "вставить", "paste");
            AddKeySkill("", "ctrl+x", "вырежи", "вырезать", "cut");
            AddKeySkill("", "ctrl+z", "отмени", "отменить", "назад действие", "undo");
            AddKeySkill("", "ctrl+y", "верни", "повтори действие", "redo");
            AddKeySkill("", "ctrl+a", "выдели все", "выделить все", "select all");
            AddKeySkill("", "ctrl+f", "найди на странице", "поиск на странице", "открой поиск", "find");
            AddKeySkill("", "ctrl+t", "новая вкладка", "открой новую вкладку", "new tab");
            AddKeySkill("", "ctrl+w", "закрой вкладку", "закрыть вкладку", "close tab");
            AddKeySkill("", "f5", "обнови страницу", "обновить страницу", "перезагрузи страницу", "refresh");
            AddKeySkill("", "alt+tab", "переключи окно", "следующее окно", "switch window");
            AddKeySkill("", "win+d", "сверни все окна", "рабочий стол", "покажи рабочий стол");
            AddKeySkill("", "win+shift+s", "сделай скриншот", "скриншот экрана");
            AddKeySkill("", "enter", "нажми enter", "подтверди");
            AddKeySkill("", "esc", "нажми esc", "закрой меню");

            // Fusion 360 / CAD instant skills (works instantaneously even without UIA!)
            AddKeySkill("fusion", "c", "окружность", "круг", "создай окружность", "нарисуй окружность", "нарисуй круг", "инструмент окружность", "circle");
            AddKeySkill("fusion", "l", "линия", "отрезок", "нарисуй линию", "создай линию", "line");
            AddKeySkill("fusion", "r", "прямоугольник", "нарисуй прямоугольник", "создай прямоугольник", "rectangle");
            AddKeySkill("fusion", "e", "выдавливание", "выдави", "выдавить", "экструд", "extrude");
            AddKeySkill("fusion", "f", "скругление", "скругли", "фаска скругление", "fillet");
            AddKeySkill("fusion", "h", "отверстие", "сделай отверстие", "создай отверстие", "hole");
            AddKeySkill("fusion", "d", "размер", "поставь размер", "проставь размер", "dimension");
            AddKeySkill("fusion", "m", "перемести", "переместить", "move");
            AddKeySkill("fusion", "i", "измерь", "измерить", "линейка", "measure");
            AddKeySkill("fusion", "x", "вспомогательная линия", "construction");
            AddKeySkill("fusion", "t", "обрежь", "обрезать", "trim");
            AddKeySkill("fusion", "o", "смещение", "offset");
            AddKeySkill("fusion", "p", "проекция", "проецировать", "project");
        }

        private void LoadLearned()
        {
            lock (gate)
            {
                try
                {
                    if (!File.Exists(storePath)) return;
                    string raw = File.ReadAllText(storePath, Encoding.UTF8);
                    var items = json.Deserialize<List<SkillEntry>>(raw);
                    if (items != null) learned = items;
                }
                catch { learned = new List<SkillEntry>(); }
            }
        }

        private void SaveLearnedLocked()
        {
            try
            {
                string dir = Path.GetDirectoryName(storePath);
                if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(storePath, json.Serialize(learned), new UTF8Encoding(false));
            }
            catch { }
        }

        private static bool ProcessMatches(string skillProc, string activeProc)
        {
            if (String.IsNullOrEmpty(skillProc)) return true;
            if (String.IsNullOrEmpty(activeProc)) return false;
            return activeProc.IndexOf(skillProc, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public SkillEntry Match(string task, string activeProcess)
        {
            string norm = Normalize(task);
            if (String.IsNullOrEmpty(norm)) return null;
            lock (gate)
            {
                // 1. Learned skills take highest priority (user's own proven successes!)
                foreach (var s in learned)
                {
                    if (s.Pattern == norm && ProcessMatches(s.Process, activeProcess) && s.Steps != null && s.Steps.Count > 0)
                    {
                        s.Hits++;
                        SaveLearnedLocked();
                        return s;
                    }
                }
                // 2. Built-in instant master skills (exact match, process-specific first)
                SkillEntry universalFallback = null;
                foreach (var s in builtin)
                {
                    if (s.Pattern == norm && s.Steps != null && s.Steps.Count > 0)
                    {
                        if (!String.IsNullOrEmpty(s.Process) && ProcessMatches(s.Process, activeProcess)) return s;
                        if (String.IsNullOrEmpty(s.Process)) universalFallback = s;
                    }
                }
                return universalFallback;
            }
        }

        public void RecordSuccess(string task, string activeProcess, List<SkillStep> steps)
        {
            string norm = Normalize(task);
            if (String.IsNullOrEmpty(norm) || steps == null || steps.Count == 0 || steps.Count > 8) return;
            string proc = (activeProcess ?? "").Trim();
            lock (gate)
            {
                for (int i = 0; i < learned.Count; i++)
                {
                    if (learned[i].Pattern == norm && String.Equals(learned[i].Process, proc, StringComparison.OrdinalIgnoreCase))
                    {
                        learned[i].Steps = new List<SkillStep>(steps);
                        learned[i].Hits++;
                        SaveLearnedLocked();
                        return;
                    }
                }
                learned.Add(new SkillEntry
                {
                    Pattern = norm,
                    Process = proc,
                    Source = "learned",
                    Hits = 1,
                    Steps = new List<SkillStep>(steps)
                });
                if (learned.Count > 200) learned.RemoveAt(0);
                SaveLearnedLocked();
            }
        }

        public int LearnedCount { get { lock (gate) { return learned.Count; } } }

        /// <summary>Universal natural-language cross-app switch parser (handles Russian declensions, slang, English, and compound "switch + action" tasks).</summary>
        public static bool TryParseSwitchCommand(string task, out string appProcessKeyword, out string launchExe, out string followUpAction)
        {
            appProcessKeyword = null;
            launchExe = null;
            followUpAction = null;
            string norm = Normalize(task);
            if (String.IsNullOrEmpty(norm)) return false;

            // Split compound tasks like "перейди в хром и обнови страницу" or "вернись во фьюжн, сохрани"
            string head = norm;
            string[] splitters = { " и затем ", " а потом ", " потом ", " затем ", " и " };
            foreach (string sp in splitters)
            {
                int idx = norm.IndexOf(sp, StringComparison.Ordinal);
                if (idx > 4)
                {
                    head = norm.Substring(0, idx).Trim();
                    followUpAction = norm.Substring(idx + sp.Length).Trim();
                    break;
                }
            }

            // Recognize diverse Russian & English switch verbs (handles any combination of "обратно / в / во / на / окно / программу")
            string[] verbs = {
                "переключись", "переключи", "перейди", "вернись", "верни", "зайди",
                "прыгни", "метнись", "заскочи", "открой", "покажи", "разверни",
                "активируй", "выведи", "фокус",
                "switch", "go", "focus", "jump", "open", "activate"
            };
            string[] tokens = head.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return false;
            bool matchedVerb = false;
            foreach (string v in verbs)
                if (tokens[0] == v) { matchedVerb = true; break; }
            if (!matchedVerb) return false;

            var skipWords = new HashSet<string>(StringComparer.Ordinal)
            {
                "обратно", "back", "to", "on", "in", "into", "на", "в", "во", "экран",
                "окно", "программу", "приложение", "пожалуйста", "срочно", "быстро", "моментально", "сразу", "сейчас"
            };
            var restParts = new List<string>();
            for (int i = 1; i < tokens.Length; i++)
            {
                if (!skipWords.Contains(tokens[i])) restParts.Add(tokens[i]);
            }
            if (restParts.Count == 0) return false;
            string rest = String.Join(" ", restParts.ToArray());

            return MapAppAlias(rest, out appProcessKeyword, out launchExe);
        }

        private static readonly string[][] AppAliases = new[]
        {
            // { processKeyword, launchExe, ...aliases (stem-matched) }
            new[] { "chrome", "chrome.exe", "хром", "хрома", "хроме", "хрому", "гугл хром", "google chrome", "chrome", "браузер", "браузера", "браузере", "браузеру", "browser" },
            new[] { "msedge", "msedge.exe", "эдж", "эджа", "эдже", "edge", "microsoft edge", "майкрософт эдж" },
            new[] { "firefox", "firefox.exe", "файрфокс", "фаерфокс", "лису", "мозилу", "firefox" },
            new[] { "browser", "browser.exe", "яндекс браузер", "яндекс", "yandex" },
            new[] { "fusion", "", "фьюжн", "фьюжна", "фьюжне", "фьюжну", "фьюжен", "фьюжена", "фьюжене", "фьюж", "fusion", "fusion 360", "fusion360", "autodesk fusion", "кад", "cad" },
            new[] { "blender", "blender.exe", "блендер", "блендера", "блендере", "blender" },
            new[] { "code", "code.exe", "вскод", "вс код", "vscode", "vs code", "visual studio code", "код", "редактор кода" },
            new[] { "devenv", "devenv.exe", "visual studio", "вижуал студио", "студию" },
            new[] { "notepad", "notepad.exe", "блокнот", "блокнота", "блокноте", "блокноту", "notepad", "заметки" },
            new[] { "explorer", "explorer.exe", "проводник", "проводника", "проводнике", "проводнику", "папки", "файлы", "explorer", "file explorer" },
            new[] { "telegram", "", "телеграм", "телеграма", "телеграме", "телеграму", "телега", "телегу", "телеге", "тг", "tg", "telegram" },
            new[] { "discord", "", "дискорд", "дискорда", "дискорде", "дискорду", "дс", "discord" },
            new[] { "whatsapp", "", "ватсап", "вотсап", "ватсапе", "whatsapp" },
            new[] { "winword", "winword.exe", "ворд", "ворда", "ворде", "ворду", "word", "microsoft word", "документ ворд" },
            new[] { "excel", "excel.exe", "эксель", "экселя", "экселе", "экселю", "ексель", "excel", "таблицы", "таблицу" },
            new[] { "powerpnt", "powerpnt.exe", "паверпоинт", "пауэрпоинт", "презентацию", "powerpoint" },
            new[] { "calc", "calc.exe", "калькулятор", "калькулятора", "калькуляторе", "кальк", "calc", "calculator" },
            new[] { "mspaint", "mspaint.exe", "пейнт", "пэйнт", "паинт", "paint", "рисовалку" },
            new[] { "windowsterminal", "wt.exe", "терминал", "терминала", "терминале", "консоль", "консоли", "командную строку", "powershell", "павершелл", "cmd", "terminal" },
            new[] { "taskmgr", "taskmgr.exe", "диспетчер задач", "диспетчер", "task manager", "taskmgr" },
            new[] { "systemsettings", "ms-settings:", "настройки", "настройки windows", "параметры", "параметры windows", "settings" },
            new[] { "spotify", "", "спотифай", "спотифае", "музыку", "spotify" },
            new[] { "steam", "", "стим", "стима", "стиме", "steam" },
            new[] { "figma", "", "фигма", "фигму", "фигме", "figma" },
            new[] { "photoshop", "", "фотошоп", "фотошопа", "фотошопе", "photoshop" },
            new[] { "obsidian", "", "обсидиан", "обсидиане", "obsidian" },
            new[] { "notion", "", "ноушен", "ноушене", "notion" },
            new[] { "cursor", "", "курсор", "cursor" },
            new[] { "antigravity", "", "антигравити", "antigravity" },
            new[] { "deepseek harness", "%LOCALAPPDATA%\\Programs\\DeepSeek Harness\\DeepSeek Harness.exe", "харнесс", "харнес", "дипсик харнесс", "дипсик харнес", "harness", "deepseek harness", "dsh" }
        };

        public static bool MapAppAlias(string phrase, out string processKeyword, out string launchExe)
        {
            processKeyword = null;
            launchExe = null;
            string p = Normalize(phrase);
            if (String.IsNullOrEmpty(p)) return false;

            // 1. Exact alias match
            foreach (var row in AppAliases)
            {
                for (int i = 2; i < row.Length; i++)
                {
                    if (p == row[i])
                    {
                        processKeyword = row[0];
                        launchExe = row[1];
                        return true;
                    }
                }
            }
            // 2. Contained multi-word or stem match (e.g. "окно телеграма", "программу fusion 360")
            foreach (var row in AppAliases)
            {
                for (int i = 2; i < row.Length; i++)
                {
                    if (row[i].Length >= 3 && (p.Contains(" " + row[i]) || p.StartsWith(row[i] + " ")))
                    {
                        processKeyword = row[0];
                        launchExe = row[1];
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
