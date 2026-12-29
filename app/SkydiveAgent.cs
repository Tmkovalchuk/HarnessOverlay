using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace HarnessOverlayApp
{
    /// <summary>Native in-process Skydive agent powered by DeepSeek Flash (Vision + Tool Calling, thinking disabled) in a multi-step See-Think-Act loop.</summary>
    public sealed class SkydiveAgent : IDisposable
    {
        private const string Endpoint = "https://api.deepseek.com/chat/completions";
        private const string ModelId = "deepseek-flash";
        private const int MaxSteps = 30; // Auto-continuous execution until done or user stop

        private readonly string projectRoot;
        private readonly string logPath;
        private readonly string debugShotPath;
        private readonly object logGate = new object();
        private readonly OverlayBridge bridge;
        private readonly SkydiveSkills skills;
        private readonly int selfPid;
        private readonly HttpClient http;
        private readonly object runGate = new object();
        private CancellationTokenSource activeCts;
        private int hintClearGen;

        private void CancelHintClear() { Interlocked.Increment(ref hintClearGen); }

        // Hints are meant to be quick: after a few seconds the card, pencil ring and AI cursor vanish by themselves.
        private void ScheduleHintClear(int delayMs)
        {
            int gen = Interlocked.Increment(ref hintClearGen);
            Task.Delay(delayMs).ContinueWith(delegate
            {
                if (Volatile.Read(ref hintClearGen) != gen) return;
                try
                {
                    SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "clear" } }, null);
                    SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "cursor" }, { "visible", false } }, null);
                }
                catch { }
            });
        }

        public event Action<SkydiveVisualState, string> StatusChanged;
        public Func<System.Drawing.Rectangle> SelfHudBoundsProvider;

        public SkydiveAgent(string root, OverlayBridge overlayBridge)
        {
            projectRoot = root;
            logPath = Path.Combine(root, "skydive.log");
            debugShotPath = Path.Combine(root, "skydive-last-step.jpg");
            bridge = overlayBridge;
            skills = new SkydiveSkills(root);
            selfPid = Process.GetCurrentProcess().Id;
            Log("=== SkydiveAgent started pid=" + selfPid + " model=" + ModelId + " learnedSkills=" + skills.LearnedCount + " ===");
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
                ServicePointManager.DefaultConnectionLimit = 8;
                ServicePointManager.Expect100Continue = false;
            }
            catch { }
            http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(30);
            // Pre-warm TLS connection to api.deepseek.com in background so the first task skips handshake (~250ms saved)
            Task.Run(async delegate
            {
                try
                {
                    string k = ResolveApiKey();
                    if (!String.IsNullOrEmpty(k))
                    {
                        using (var req = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/models"))
                        {
                            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", k);
                            using (await http.SendAsync(req)) { }
                        }
                    }
                }
                catch { }
            });
        }

        private string ResolveApiKey()
        {
            try
            {
                string f = Path.Combine(projectRoot, "app", "deepseek.key");
                if (File.Exists(f))
                {
                    string v = File.ReadAllText(f).Trim();
                    if (v.Length > 0) return v;
                }
            }
            catch { }
            string key = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
            if (!String.IsNullOrWhiteSpace(key)) return key.Trim();
            return null;
        }

        public bool HasApiKey { get { return !String.IsNullOrEmpty(ResolveApiKey()); } }

        public void Cancel()
        {
            CancelHintClear();
            lock (runGate)
            {
                if (activeCts != null)
                {
                    try { activeCts.Cancel(); } catch { }
                    try { activeCts.Dispose(); } catch { }
                    activeCts = null;
                }
            }
            SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "ambient" }, { "active", false }, { "mode", "idle" } }, null);
            SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "cursor" }, { "visible", false } }, null);
        }

        public void StartTask(string task, SkydiveRunMode mode)
        {
            if (String.IsNullOrWhiteSpace(task)) return;
            CancelHintClear();
            CancellationTokenSource cts;
            lock (runGate)
            {
                if (activeCts != null)
                {
                    try { activeCts.Cancel(); } catch { }
                    try { activeCts.Dispose(); } catch { }
                }
                cts = new CancellationTokenSource();
                activeCts = cts;
            }
            // Every new task starts from a clean glass surface: remove any leftover guide card / pencil sketch.
            SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "clear" } }, null);
            if (mode == SkydiveRunMode.Watch)
                Task.Run(async delegate { await RunWatchLoopAsync(task.Trim(), cts.Token); });
            else
                Task.Run(async delegate { await RunLoopAsync(task.Trim(), mode == SkydiveRunMode.Act, cts.Token); });
        }

        /// <summary>Ensures DeepSeek Harness Desktop is running (starts it silently if not yet running).</summary>
        public bool EnsureDeepSeekHarnessRunning(bool focusIfRunning)
        {
            try
            {
                bool running = false;
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.Id == selfPid) continue;
                        string pn = (p.ProcessName ?? "").ToLowerInvariant();
                        if (pn.Contains("deepseek harness")) { running = true; break; }
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
                if (running)
                {
                    if (focusIfRunning) SkydiveNative.SwitchToAppWindow("deepseek harness", selfPid);
                    return true;
                }
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string exe = Path.Combine(localApp, "Programs", "DeepSeek Harness", "DeepSeek Harness.exe");
                if (File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo { FileName = exe, WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
                    Log("HARNESS auto-launched " + exe);
                    return true;
                }
            }
            catch (Exception ex) { Log("HARNESS ensure error: " + ex.Message); }
            return false;
        }

        /// <summary>Launches or focuses DeepSeek Harness desktop app for fast computer-use collaboration.</summary>
        public bool LaunchDeepSeekHarness()
        {
            return EnsureDeepSeekHarnessRunning(true);
        }

        private async Task RunWatchLoopAsync(string goal, CancellationToken ct)
        {
            Log("WATCH-FOREVER start goal=\"" + goal.Replace("\"", "'") + "\"");
            EnsureDeepSeekHarnessRunning(false);
            string apiKey = ResolveApiKey();
            if (String.IsNullOrEmpty(apiKey))
            {
                Emit(SkydiveVisualState.Error, "Не задан DEEPSEEK_API_KEY");
                return;
            }

            var watchHistory = new List<string>();
            int checkNum = 0;
            int consecutiveMistakes = 0;
            try
            {
                SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "ambient" }, { "active", true }, { "mode", "listening" } }, bridge);
                var screenRect = System.Windows.Forms.SystemInformation.VirtualScreen;
                byte[] lastFp = null;
                using (var inputWatch = new InputActivityWatcher())
                {
                Log("WATCH input watcher hooks=" + InputActivityWatcher.HooksInstalled);

                // Runs forever under DeepSeek Harness Computer-Use supervision until user hits Stop or double-Esc
                while (!ct.IsCancellationRequested)
                {
                    checkNum++;
                    Emit(SkydiveVisualState.Thinking, checkNum == 1 ? "Проверяю экран…" : ("Присмотр · проверка #" + checkNum + "…"));

                    if (checkNum > 1)
                    {
                        SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "clear" } }, null);
                        await Task.Delay(30, ct);
                    }

                    ScreenSnapshot snap = SkydiveNative.CaptureScreenWithMarks(selfPid, 36);
                    var sw = Stopwatch.StartNew();
                    ToolCallResult call = null;
                    bool transientErr = false;
                    try
                    {
                        call = await CallDeepSeekWatchAsync(apiKey, goal, snap, watchHistory, checkNum, ct);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception netEx)
                    {
                        Log("WATCH transient net error: " + netEx.Message + " -> retrying in 2s");
                        transientErr = true;
                    }
                    if (transientErr)
                    {
                        Emit(SkydiveVisualState.Listening, "Связь восстанавливается · продолжаю присмотр…");
                        await Task.Delay(2000, ct);
                        continue;
                    }
                    long apiMs = sw.ElapsedMilliseconds;
                    if (ct.IsCancellationRequested) break;

                    if (call == null || !String.IsNullOrEmpty(call.Error))
                    {
                        Log("WATCH check " + checkNum + " transient error=" + (call != null ? call.Error : "null") + " -> continuing");
                        await Task.Delay(1800, ct);
                        continue;
                    }

                    var args = call.Args ?? new Dictionary<string, object>();
                    string status = GetStr(args, "status").ToLowerInvariant();
                    string feedback = GetStr(args, "feedback");
                    string nextLabel = GetStr(args, "next_label");
                    Log("WATCH check=" + checkNum + " API=" + apiMs + "ms status=" + status + " args=" + (call.RawArgs ?? "{}"));

                    int tx, ty, rx, ry, rw, rh; string resolvedLabel;
                    bool hasTarget = ResolveTarget(snap, args, out tx, out ty, out rx, out ry, out rw, out rh, out resolvedLabel);
                    SaveDebugShot(snap, tx, ty, hasTarget);

                    if (status == "done")
                    {
                        consecutiveMistakes = 0;
                        string doneMsg = String.IsNullOrEmpty(feedback) ? "✓ Готово! Продолжаю присматривать." : ("✓ " + feedback + "\nПродолжаю присматривать…");
                        ShowPlainCard(doneMsg);
                        Emit(SkydiveVisualState.Listening, "✓ Готово · вечный присмотр активен (" + apiMs + " мс)");
                        Log("WATCH milestone done (staying alive forever): " + feedback);
                    }
                    else
                    {
                        if (status == "mistake") consecutiveMistakes++; else consecutiveMistakes = 0;

                        // Escalate to DeepSeek Harness CLI advisor if user hits 2 mistakes in a row
                        string harnessTip = "";
                        if (consecutiveMistakes >= 2)
                        {
                            harnessTip = QueryHarnessSupervisorQuick(goal, snap.WindowTitle, feedback);
                            if (!String.IsNullOrEmpty(harnessTip))
                            {
                                Log("WATCH HARNESS-SUPERVISOR tip: " + harnessTip);
                                consecutiveMistakes = 0;
                            }
                        }

                        string prefix = (status == "mistake") ? "⚠ " : "✓ ";
                        string cardText = prefix + (String.IsNullOrEmpty(feedback) ? "Продолжайте" : feedback);
                        if (!String.IsNullOrEmpty(nextLabel)) cardText += "\n→ " + nextLabel;
                        if (!String.IsNullOrEmpty(harnessTip)) cardText += "\n[Harness] " + harnessTip;

                        if (hasTarget)
                            ShowPencilTarget(cardText, rx, ry, rw, rh, tx, ty, status == "mistake" ? "Ошибка" : "Сюда", status == "mistake" ? "act" : "guide");
                        else
                            ShowPlainCard(cardText);

                        watchHistory.Add("Check " + checkNum + " (" + status + "): " + feedback + (String.IsNullOrEmpty(nextLabel) ? "" : " | Next: " + nextLabel));
                        if (watchHistory.Count > 12) watchHistory.RemoveAt(0);
                        Emit(SkydiveVisualState.Listening, (status == "mistake" ? "⚠ Поправьте · " : "✓ Верно · присматриваю (") + apiMs + " мс)");
                    }

                    // Silently wait for the user's NEXT REAL ACTION. The old pixel-diff poll self-triggered on our own
                    // overlay animations (ambient glow pulse, card fade-in, pencil breathing) and burned API calls forever.
                    // Low-level input hooks ignore mouse moves and never fire for our animations, so idle = ZERO requests.
                    lastFp = SkydiveNative.CaptureTinyFingerprint(screenRect);
                    inputWatch.Arm();
                    if (!inputWatch.WaitForActivity(ct)) break;
                    Log("WATCH real user input detected (hooks=" + InputActivityWatcher.HooksInstalled + ")");
                    // Let the screen settle (~0.45 s) after the user's click/keypress, then evaluate with a fresh capture.
                    await Task.Delay(450, ct);
                    byte[] afterFp = SkydiveNative.CaptureTinyFingerprint(screenRect);
                    double settleDiff = SkydiveNative.ComputeDiffPercent(lastFp, afterFp);
                    Log(String.Format("WATCH user action detected diff={0:0.00}%", settleDiff));
                }
                }
            }
            catch (OperationCanceledException)
            {
                Log("WATCH cancelled");
                Emit(SkydiveVisualState.Idle, "Присмотр остановлен");
            }
            catch (Exception ex)
            {
                Log("WATCH EXCEPTION " + ex.Message);
                Emit(SkydiveVisualState.Error, "Ошибка присмотра: " + ex.Message);
            }
            finally
            {
                SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "ambient" }, { "active", false }, { "mode", "idle" } }, null);
            }
        }

        private string QueryHarnessSupervisorQuick(string goal, string windowTitle, string lastIssue)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/d /s /c dsh headless --approval-policy never --json -",
                    WorkingDirectory = projectRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    string prompt = "Ты супервизор DeepSeek Harness Computer-Use. Пользователь делает: «" + goal + "» в окне «" + (windowTitle ?? "") + "». Возникла ошибка: «" + lastIssue + "». Дай 1 короткий совет (до 15 слов, без Markdown), как исправить.\n";
                    byte[] bytes = new UTF8Encoding(false).GetBytes(prompt);
                    p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                    p.StandardInput.BaseStream.Flush();
                    p.StandardInput.Close();
                    if (!p.WaitForExit(9000)) { try { p.Kill(); } catch { } return ""; }
                    string outText = p.StandardOutput.ReadToEnd();
                    var ser = new JavaScriptSerializer();
                    string best = "";
                    foreach (string raw in outText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        try
                        {
                            var ev = ser.Deserialize<Dictionary<string, object>>(raw);
                            if (ev != null && ev.ContainsKey("type") && ev.ContainsKey("text"))
                            {
                                string tp = Convert.ToString(ev["type"]);
                                if (tp == "final" || tp == "text") best = Convert.ToString(ev["text"]);
                            }
                        }
                        catch { }
                    }
                    best = (best ?? "").Replace("*", "").Replace("`", "").Trim();
                    return best.Length > 140 ? best.Substring(0, 137) + "…" : best;
                }
            }
            catch { return ""; }
        }

        private async Task<ToolCallResult> CallDeepSeekWatchAsync(string apiKey, string goal, ScreenSnapshot snap, List<string> history, int checkNum, CancellationToken ct)
        {
            var sbMarks = new StringBuilder();
            if (snap.Marks != null && snap.Marks.Count > 0)
            {
                sbMarks.Append("Yellow numbered UI marks: ");
                for (int i = 0; i < snap.Marks.Count; i++)
                {
                    var m = snap.Marks[i];
                    if (i > 0) sbMarks.Append(", ");
                    sbMarks.Append("[").Append(m.Id).Append("] ").Append(m.Name);
                }
                sbMarks.Append(".");
            }

            string sysPrompt =
                "You are DeepSeek Harness Fast Computer-Use Coach watching the USER work in real time. " +
                "The screenshot has a cyan 0..1000 coordinate grid (major 100..900, minor 50) + optional yellow numbered UI marks [1]..[N]. " +
                "Evaluate the user's latest progress toward the goal and call `verify_step`: " +
                "- status='ok' if they are on track (circle the NEXT button/area they should click using `mark` or exact `x,y` 0..1000), " +
                "- status='mistake' if they clicked the wrong thing (explain briefly in Russian and circle the right button or Undo), " +
                "- status='done' if the goal is visibly complete on screen. Keep Russian feedback super concise (1 sentence).";

            var userText = new StringBuilder();
            userText.Append("User's Goal: ").Append(goal).Append("\n");
            if (!String.IsNullOrEmpty(snap.WindowTitle))
                userText.Append("Active window: ").Append(snap.WindowTitle).Append(" (").Append(snap.ProcessName).Append(")\n");
            if (sbMarks.Length > 0) userText.Append(sbMarks.ToString()).Append("\n");
            if (history.Count > 0)
            {
                userText.Append("Previous checks:\n");
                foreach (string h in history) userText.Append("- ").Append(h).Append("\n");
            }
            userText.Append("Check #").Append(checkNum).Append(": verify the user's current screen state and point to the next action.");

            var tool = ToolDef("verify_step", "Verify the user's action and point to the next step on screen.",
                new Dictionary<string, object>
                {
                    { "status", Prop("string", "ok, mistake, or done") },
                    { "feedback", Prop("string", "Short 1-sentence Russian feedback on what the user did") },
                    { "next_label", Prop("string", "Short Russian instruction for the next click/key (empty if done)") },
                    { "mark", Prop("integer", "Yellow mark number to circle if available") },
                    { "x", Prop("integer", "Normalized X (0-1000) to circle") },
                    { "y", Prop("integer", "Normalized Y (0-1000) to circle") }
                }, new[] { "status", "feedback" });

            var payload = new Dictionary<string, object>
            {
                { "model", ModelId },
                { "thinking", new Dictionary<string, object> { { "type", "disabled" } } },
                { "tool_choice", "required" },
                { "max_tokens", 240 },
                { "temperature", 0.1 },
                { "messages", new object[]
                    {
                        new Dictionary<string, object> { { "role", "system" }, { "content", sysPrompt } },
                        new Dictionary<string, object>
                        {
                            { "role", "user" },
                            { "content", new object[]
                                {
                                    new Dictionary<string, object> { { "type", "text" }, { "text", userText.ToString() } },
                                    new Dictionary<string, object> { { "type", "image_url" }, { "image_url", new Dictionary<string, object> { { "url", "data:image/jpeg;base64," + snap.JpegBase64 } } } }
                                }
                            }
                        }
                    }
                },
                { "tools", new object[] { tool } }
            };

            var ser = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            string jsonBody = ser.Serialize(payload);
            using (var req = new HttpRequestMessage(HttpMethod.Post, Endpoint))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                using (var resp = await http.SendAsync(req, ct))
                {
                    string raw = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode) return new ToolCallResult { Error = "DeepSeek HTTP " + (int)resp.StatusCode };
                    var root = ser.Deserialize<Dictionary<string, object>>(raw);
                    var choices = root != null && root.ContainsKey("choices") ? root["choices"] as System.Collections.ArrayList : null;
                    if (choices == null || choices.Count == 0) return new ToolCallResult { Error = "Пустой ответ API" };
                    var first = choices[0] as Dictionary<string, object>;
                    var msg = first != null && first.ContainsKey("message") ? first["message"] as Dictionary<string, object> : null;
                    var calls = msg != null && msg.ContainsKey("tool_calls") ? msg["tool_calls"] as System.Collections.ArrayList : null;
                    if (calls == null || calls.Count == 0) return new ToolCallResult { Error = "Нет вызова verify_step" };
                    var tc = calls[0] as Dictionary<string, object>;
                    var fn = tc != null && tc.ContainsKey("function") ? tc["function"] as Dictionary<string, object> : null;
                    string fnArgsRaw = fn != null && fn.ContainsKey("arguments") ? Convert.ToString(fn["arguments"]) : "{}";
                    Dictionary<string, object> parsedArgs = null;
                    try { parsedArgs = ser.Deserialize<Dictionary<string, object>>(fnArgsRaw); } catch { parsedArgs = new Dictionary<string, object>(); }
                    return new ToolCallResult { Name = "verify_step", Args = parsedArgs ?? new Dictionary<string, object>(), RawArgs = fnArgsRaw };
                }
            }
        }

        private void Log(string line)
        {
            lock (logGate)
            {
                try
                {
                    if (File.Exists(logPath) && new FileInfo(logPath).Length > 512 * 1024)
                        File.WriteAllText(logPath, "", new UTF8Encoding(false));
                    string stamped = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + line + Environment.NewLine;
                    File.AppendAllText(logPath, stamped, new UTF8Encoding(false));
                }
                catch { }
            }
        }

        private void SaveDebugShot(ScreenSnapshot snap, int tx, int ty, bool hasTarget)
        {
            try
            {
                if (snap == null || String.IsNullOrEmpty(snap.JpegBase64)) return;
                byte[] bytes = Convert.FromBase64String(snap.JpegBase64);
                using (var ms = new MemoryStream(bytes))
                using (var bmp = new System.Drawing.Bitmap(ms))
                {
                    if (hasTarget && snap.ScreenWidth > 0 && snap.ScreenHeight > 0)
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                        {
                            float cx = (float)((tx - snap.ScreenLeft) * (bmp.Width / (double)snap.ScreenWidth));
                            float cy = (float)((ty - snap.ScreenTop) * (bmp.Height / (double)snap.ScreenHeight));
                            using (var pen = new System.Drawing.Pen(System.Drawing.Color.Red, 3f))
                            {
                                g.DrawEllipse(pen, cx - 14, cy - 14, 28, 28);
                                g.DrawLine(pen, cx - 22, cy, cx + 22, cy);
                                g.DrawLine(pen, cx, cy - 22, cx, cy + 22);
                            }
                        }
                    }
                    bmp.Save(debugShotPath, System.Drawing.Imaging.ImageFormat.Jpeg);
                }
            }
            catch { }
        }

        private void Emit(SkydiveVisualState state, string msg)
        {
            var h = StatusChanged;
            if (h != null) { try { h(state, msg); } catch { } }
        }

        private bool TryFastLocalPath(string task, bool actMode, CancellationToken ct)
        {
            // OpenSky-style 0ms-API fast path: direct local UIA click/highlight/type/scroll in ~40-100ms!
            var sw = Stopwatch.StartNew();
            string low = task.Trim().ToLowerInvariant();
            if (low == "стоп" || low == "отмена" || low == "убери" || low == "скрой")
            {
                SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "clear" } }, null);
                Emit(SkydiveVisualState.Idle, "Очищено · " + sw.ElapsedMilliseconds + " мс");
                return true;
            }
            // Instant universal cross-app switcher + compound "switch & act" (<15ms, 0 API calls!)
            string appKw, launchExe, followUp;
            if (actMode && SkydiveSkills.TryParseSwitchCommand(task, out appKw, out launchExe, out followUp))
            {
                bool switched = SkydiveNative.SwitchToAppWindow(appKw, selfPid);
                if (!switched && !String.IsNullOrEmpty(launchExe))
                {
                    try
                    {
                        string expanded = Environment.ExpandEnvironmentVariables(launchExe);
                        Process.Start(new ProcessStartInfo { FileName = expanded, UseShellExecute = true });
                        switched = true;
                        Thread.Sleep(220);
                    }
                    catch { }
                }
                if (switched)
                {
                    Log("SWITCH instant app=" + appKw + " ms=" + sw.ElapsedMilliseconds + (String.IsNullOrEmpty(followUp) ? "" : " followUp=\"" + followUp + "\""));
                    if (!String.IsNullOrEmpty(followUp))
                    {
                        // Immediately chain the follow-up action in the newly focused app!
                        if (TryReplaySkill(followUp, actMode, ct) || TryFastLocalPath(followUp, actMode, ct))
                        {
                            Emit(SkydiveVisualState.Idle, appKw + " → " + followUp + " · " + sw.ElapsedMilliseconds + " мс");
                            return true;
                        }
                        // If followUp needs Vision, let RunLoopAsync handle the follow-up on the newly focused app!
                        return false;
                    }
                    Emit(SkydiveVisualState.Idle, "Переключила на " + appKw + " · " + sw.ElapsedMilliseconds + " мс");
                    return true;
                }
            }
            if (actMode && (low.StartsWith("напечатай ") || low.StartsWith("введи ")))
            {
                string payload = task.Substring(task.IndexOf(' ') + 1).Trim().Trim('"', '«', '»');
                if (payload.Length > 0)
                {
                    // The HUD refocuses its prompt box right after Enter. Wait for that to settle, then hand
                    // focus back to the external app and only type once the HUD no longer owns the foreground.
                    Thread.Sleep(30);
                    if (!SkydiveNative.EnsureExternalForeground(selfPid) || !SkydiveNative.EnsureExternalForeground(selfPid))
                    {
                        Log("TYPE aborted: focus stayed on HUD");
                        Emit(SkydiveVisualState.Error, "Фокус остался на HUD — печать отменена");
                        return true;
                    }
                    SkydiveNative.TypeText(payload, false);
                    Emit(SkydiveVisualState.Idle, "Введено · " + sw.ElapsedMilliseconds + " мс");
                    return true;
                }
            }
            if (actMode && (low == "прокрути вниз" || low == "листай вниз"))
            {
                SkydiveNative.FocusExternalWindow(selfPid);
                Thread.Sleep(10);
                SkydiveNative.ScrollWheel(-420);
                Emit(SkydiveVisualState.Idle, "Прокрутка вниз · " + sw.ElapsedMilliseconds + " мс");
                return true;
            }
            if (actMode && (low == "прокрути вверх" || low == "листай вверх"))
            {
                SkydiveNative.FocusExternalWindow(selfPid);
                Thread.Sleep(10);
                SkydiveNative.ScrollWheel(420);
                Emit(SkydiveVisualState.Idle, "Прокрутка вверх · " + sw.ElapsedMilliseconds + " мс");
                return true;
            }

            string targetLabel = null;
            bool wantsClick = false;
            string[] clickVerbs = { "нажми кнопку ", "нажми на ", "нажми ", "кликни на ", "кликни ", "открой ", "выбери " };
            string[] showVerbs = { "покажи кнопку ", "покажи ", "подсвети кнопку ", "подсвети ", "где кнопка ", "где " };
            foreach (string v in clickVerbs)
            {
                if (low.StartsWith(v) && low.Length > v.Length + 1 && low.Length < 48)
                {
                    targetLabel = task.Substring(v.Length).Trim().Trim('"', '«', '»', '.', '!', '?');
                    wantsClick = true; break;
                }
            }
            if (targetLabel == null)
            {
                foreach (string v in showVerbs)
                {
                    if (low.StartsWith(v) && low.Length > v.Length + 1 && low.Length < 48)
                    {
                        targetLabel = task.Substring(v.Length).Trim().Trim('"', '«', '»', '.', '!', '?');
                        wantsClick = false; break;
                    }
                }
            }
            if (String.IsNullOrEmpty(targetLabel)) return false;

            UiMark found = SkydiveNative.FindControlFast(targetLabel, selfPid);
            if (found == null) return false; // Fall through to DeepSeek Flash Vision!

            if (actMode && wantsClick)
            {
                ShowPencilTarget("Нажимаю: " + found.Name, found.X, found.Y, found.Width, found.Height, found.CenterX, found.CenterY, "Нажимаю", "act");
                bool mouseWins;
                SkydiveNative.GlideAndClick(found.CenterX, found.CenterY, false, false, ct, out mouseWins);
                Emit(SkydiveVisualState.Idle, mouseWins ? "Вы перехватили управление" : ("Нажала «" + found.Name + "» · " + sw.ElapsedMilliseconds + " мс"));
            }
            else
            {
                ShowPencilTarget("Нажмите «" + found.Name + "»", found.X, found.Y, found.Width, found.Height, found.CenterX, found.CenterY, "Sky", "guide");
                Emit(SkydiveVisualState.Idle, "Показала «" + found.Name + "» · " + sw.ElapsedMilliseconds + " мс");
            }
            return true;
        }

        private bool TryReplaySkill(string task, bool actMode, CancellationToken ct)
        {
            if (!actMode) return false;
            var sw = Stopwatch.StartNew();
            IntPtr topHwnd;
            string activeProc = SkydiveNative.GetTopExternalProcess(selfPid, out topHwnd);
            SkillEntry skill = skills.Match(task, activeProc);
            if (skill == null || skill.Steps == null || skill.Steps.Count == 0) return false;

            Log("SKILL HIT source=" + skill.Source + " proc=" + activeProc + " pattern=\"" + skill.Pattern + "\" steps=" + skill.Steps.Count);
            SkydiveNative.FocusExternalWindow(selfPid);

            var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            foreach (var st in skill.Steps)
            {
                if (ct.IsCancellationRequested) return true;
                if (st.Tool == "press_key" && !String.IsNullOrEmpty(st.Key))
                {
                    SkydiveNative.PressKeyCombo(st.Key);
                }
                else if (st.Tool == "type_text" && !String.IsNullOrEmpty(st.Text))
                {
                    SkydiveNative.TypeText(st.Text, st.PressEnter);
                }
                else if (st.Tool == "scroll")
                {
                    int delta = (st.Direction == "up" ? 1 : -1) * Math.Max(1, st.Amount) * 140;
                    SkydiveNative.ScrollWheel(delta);
                }
                else if (st.Tool == "click" || st.Tool == "double_click" || st.Tool == "right_click")
                {
                    // Learned skills were recorded from verified successful steps: replay at the recorded normalized point instantly (no UIA scan, no glide).
                    int tx = bounds.Left + (int)Math.Round(st.NormX * bounds.Width / 1000.0);
                    int ty = bounds.Top + (int)Math.Round(st.NormY * bounds.Height / 1000.0);
                    int rw = 76, rh = 44, rx = tx - 38, ry = ty - 22;
                    ShowPencilTarget("Скил: " + (st.Label ?? "клик"), rx, ry, rw, rh, tx, ty, "Скил", "act");
                    SkydiveNative.FastClick(tx, ty, st.Tool == "double_click", st.Tool == "right_click");
                }
                if (skill.Steps.Count > 1) Thread.Sleep(22);
            }
            Emit(SkydiveVisualState.Idle, "Скил выполнен · " + sw.ElapsedMilliseconds + " мс");
            Log("SKILL DONE ms=" + sw.ElapsedMilliseconds);
            return true;
        }

        private async Task RunLoopAsync(string task, bool actMode, CancellationToken ct)
        {
            Log("TASK start mode=" + (actMode ? "ACT" : "GUIDE") + " text=\"" + task.Replace("\"", "'") + "\"");
            // 0. Instant Learned & Master Skill replay (~15-90ms, 0 API calls!)
            if (TryReplaySkill(task, actMode, ct)) return;
            // 1. OpenSky-style instant UIA fast-path (~40-100ms, 0 API calls)
            if (TryFastLocalPath(task, actMode, ct))
            {
                Log("TASK handled by local UIA fast-path");
                return;
            }

            string apiKey = ResolveApiKey();
            if (String.IsNullOrEmpty(apiKey))
            {
                Log("ERROR missing API key");
                Emit(SkydiveVisualState.Error, "Не задан DEEPSEEK_API_KEY");
                return;
            }

            var history = new List<string>();
            var recordedSteps = new List<SkillStep>();
            int verifiedChanges = 0;
            int consecutiveStagnant = 0;
            string lastActionSig = "";
            bool useDeepThinkingNext = false;
            string primaryProcess = "";
            int maxSteps = actMode ? MaxSteps : 1;

            try
            {
                SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "ambient" }, { "active", true }, { "mode", "thinking" } }, bridge);

                for (int step = 1; step <= maxSteps; step++)
                {
                    if (ct.IsCancellationRequested) break;

                    Emit(SkydiveVisualState.Thinking, actMode ? ("Шаг " + step + " · Смотрю экран…") : "Смотрю экран…");

                    if (step > 1)
                    {
                        SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "clear" } }, null);
                        await Task.Delay(25, ct);
                    }

                    ScreenSnapshot snap = SkydiveNative.CaptureScreenWithMarks(selfPid, 36);
                    if (String.IsNullOrEmpty(primaryProcess) && !String.IsNullOrEmpty(snap.ProcessName)) primaryProcess = snap.ProcessName;
                    Log(String.Format("STEP {0} capture={1}ms screen={2}x{3}@{4},{5} win=\"{6}\" proc={7} marks={8} jpegKB={9:0.0}",
                        step, snap.CaptureMs, snap.ScreenWidth, snap.ScreenHeight, snap.ScreenLeft, snap.ScreenTop,
                        (snap.WindowTitle ?? "").Replace("\"", "'"), snap.ProcessName ?? "", snap.Marks.Count,
                        (snap.JpegBase64 != null ? snap.JpegBase64.Length / 1024.0 : 0)));
                    if (ct.IsCancellationRequested) break;

                    var sw = Stopwatch.StartNew();
                    bool deepNow = useDeepThinkingNext;
                    useDeepThinkingNext = false;
                    ToolCallResult call = await CallDeepSeekAsync(apiKey, task, actMode, snap, history, step, deepNow, ct);
                    long apiMs = sw.ElapsedMilliseconds;
                    if (ct.IsCancellationRequested) break;

                    if (call == null)
                    {
                        Log("STEP " + step + " ERROR null call after " + apiMs + "ms");
                        Emit(SkydiveVisualState.Error, "Нет ответа от DeepSeek Flash");
                        break;
                    }
                    if (!String.IsNullOrEmpty(call.Error))
                    {
                        Log("STEP " + step + " ERROR " + call.Error + " (" + apiMs + "ms)");
                        Emit(SkydiveVisualState.Error, call.Error);
                        break;
                    }

                    string name = call.Name ?? "";
                    var args = call.Args ?? new Dictionary<string, object>();
                    Log("STEP " + step + " API=" + apiMs + "ms tool=" + name + " args=" + (call.RawArgs ?? "{}"));

                    if (name == "done")
                    {
                        string summary = GetStr(args, "summary");
                        // Reject empty/accidental done calls with no summary when goal isn't confirmed
                        if (String.IsNullOrWhiteSpace(summary) && step < maxSteps && recordedSteps.Count < 3)
                        {
                            Log("STEP " + step + " REJECTED empty done -> forcing recovery thinking");
                            history.Add("Step " + step + ": REJECTED empty done — the task is NOT finished yet! Inspect the screen carefully and execute the next real step.");
                            useDeepThinkingNext = true;
                            continue;
                        }
                        if (String.IsNullOrEmpty(summary)) summary = "Готово";
                        bool hasDistinctSteps = recordedSteps.Count >= 1 && !AllSameClick(recordedSteps);
                        if (actMode && hasDistinctSteps && verifiedChanges > 0 && !String.IsNullOrWhiteSpace(GetStr(args, "summary")))
                        {
                            skills.RecordSuccess(task, primaryProcess, recordedSteps);
                            Log("SKILL LEARNED proc=" + primaryProcess + " steps=" + recordedSteps.Count + " verified=" + verifiedChanges + " totalLearned=" + skills.LearnedCount);
                            Emit(SkydiveVisualState.Idle, summary + " · проверено и в скил (" + apiMs + " мс)");
                        }
                        else
                        {
                            Emit(SkydiveVisualState.Idle, summary + " (" + apiMs + " мс)");
                        }
                        Log("TASK done: " + summary);
                        ScheduleHintClear(3000);
                        break;
                    }

                    int tx, ty, rx, ry, rw, rh;
                    string resolvedLabel;
                    bool hasTarget = ResolveTarget(snap, args, out tx, out ty, out rx, out ry, out rw, out rh, out resolvedLabel);
                    Log(String.Format("STEP {0} resolved hasTarget={1} pt=({2},{3}) rect=({4},{5},{6}x{7}) label=\"{8}\"",
                        step, hasTarget, tx, ty, rx, ry, rw, rh, resolvedLabel));
                    SaveDebugShot(snap, tx, ty, hasTarget);

                    if (!actMode || name == "highlight")
                    {
                        string caption = GetStr(args, "label");
                        if (String.IsNullOrEmpty(caption)) caption = resolvedLabel.Length > 0 ? ("Нажмите «" + resolvedLabel + "»") : "Нажмите сюда";
                        if (hasTarget)
                        {
                            ShowPencilTarget(caption, rx, ry, rw, rh, tx, ty, "Sky", "guide");
                            Emit(SkydiveVisualState.Idle, "Показала · " + (snap.CaptureMs + apiMs) + " мс");
                        }
                        else
                        {
                            ShowPlainCard(caption);
                            Emit(SkydiveVisualState.Idle, caption);
                        }
                        break;
                    }

                    // ---------- ACT MODE ("Сделай") ----------
                    SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "ambient" }, { "active", true }, { "mode", "acting" } }, null);

                    if (name == "click" || name == "double_click" || name == "right_click")
                    {
                        if (!hasTarget)
                        {
                            history.Add("Step " + step + ": click failed (no coordinates)");
                            consecutiveStagnant++;
                            useDeepThinkingNext = true;
                            continue;
                        }
                        // Self-HUD guard: never click our own Skydive capsule!
                        if (SelfHudBoundsProvider != null)
                        {
                            try
                            {
                                var hudRect = SelfHudBoundsProvider();
                                if (!hudRect.IsEmpty && hudRect.Contains(tx, ty))
                                {
                                    Log("STEP " + step + " BLOCKED self-HUD click at (" + tx + "," + ty + ")");
                                    history.Add("Step " + step + ": BLOCKED (coordinates hit Skydive HUD bar at bottom — pick target inside the app window above it!)");
                                    useDeepThinkingNext = true;
                                    continue;
                                }
                            }
                            catch { }
                        }
                        string lbl = GetStr(args, "label");
                        if (String.IsNullOrEmpty(lbl)) lbl = resolvedLabel.Length > 0 ? resolvedLabel : "элемент";
                        ShowPencilTarget("Нажимаю: " + lbl, rx, ry, rw, rh, tx, ty, "Нажимаю", "act");
                        Emit(SkydiveVisualState.Acting, "Шаг " + step + " · «" + lbl + "» (" + apiMs + " мс)");

                        await Task.Delay(25, ct);
                        var vBounds = new System.Drawing.Rectangle(snap.ScreenLeft, snap.ScreenTop, snap.ScreenWidth, snap.ScreenHeight);
                        byte[] beforeClickFp = SkydiveNative.CaptureTinyFingerprint(vBounds);
                        bool mouseWins;
                        bool ok = SkydiveNative.GlideAndClick(tx, ty, name == "double_click", name == "right_click", ct, out mouseWins);
                        if (mouseWins)
                        {
                            Log("STEP " + step + " ABORT mouseWins=true");
                            Emit(SkydiveVisualState.Idle, "Вы перехватили управление мышью");
                            break;
                        }
                        // Fast 5ms visual self-verification comparing screen right before click vs right after click
                        await Task.Delay(70, ct);
                        double diff = SkydiveNative.ComputeDiffPercent(beforeClickFp, SkydiveNative.CaptureTinyFingerprint(vBounds));
                        if (ok && diff >= 0.0 && diff < 0.25)
                        {
                            Log(String.Format("STEP {0} VERIFY MISS diff={1:0.00}% -> fast retry click", step, diff));
                            Emit(SkydiveVisualState.Acting, "Шаг " + step + " · Перепроверяю клик…");
                            SkydiveNative.FocusExternalWindow(selfPid);
                            ok = SkydiveNative.GlideAndClick(tx, ty, name == "double_click", name == "right_click", ct, out mouseWins);
                            if (mouseWins) { Emit(SkydiveVisualState.Idle, "Вы перехватили управление мышью"); break; }
                            await Task.Delay(70, ct);
                            diff = SkydiveNative.ComputeDiffPercent(beforeClickFp, SkydiveNative.CaptureTinyFingerprint(vBounds));
                        }
                        bool verified = diff < 0.0 || diff >= 0.25;
                        if (ok && verified) verifiedChanges++;
                        Log(String.Format("STEP {0} EXEC {1} ok={2} verified={3} diff={4:0.00}%", step, name, ok, verified, diff));
                        int nrx = snap.ScreenWidth > 0 ? (int)Math.Round((tx - snap.ScreenLeft) * 1000.0 / snap.ScreenWidth) : 500;
                        int nry = snap.ScreenHeight > 0 ? (int)Math.Round((ty - snap.ScreenTop) * 1000.0 / snap.ScreenHeight) : 500;
                        if (ok && verified)
                        {
                            recordedSteps.Add(new SkillStep { Tool = name, Label = resolvedLabel, NormX = nrx, NormY = nry });
                            consecutiveStagnant = 0;
                        }
                        else
                        {
                            consecutiveStagnant++;
                            useDeepThinkingNext = true;
                        }
                        string sig = name + ":" + (nrx / 20) + ":" + (nry / 20);
                        if (sig == lastActionSig)
                        {
                            consecutiveStagnant++;
                            useDeepThinkingNext = true;
                            history.Add("STUCK ALERT: You just repeated the exact same click at norm(" + nrx + "," + nry + "). Do NOT click the same spot again — choose a different control, menu, or shortcut!");
                        }
                        lastActionSig = sig;
                        history.Add("Step " + step + ": " + name + " '" + lbl + "' at norm(" + nrx + "," + nry + ") -> " + (ok ? (verified ? "verified changed" : "WARNING NO SCREEN CHANGE (click missed — adjust coordinates or try shortcut)") : "cancelled"));
                        if (!ok) break;
                        if (consecutiveStagnant >= 4)
                        {
                            Log("ABORT stagnation limit reached (" + consecutiveStagnant + ")");
                            Emit(SkydiveVisualState.Error, "Застрял — проверьте окно");
                            break;
                        }
                    }
                    else if (name == "drag")
                    {
                        int nx1 = GetInt(args, "x1", -1), ny1 = GetInt(args, "y1", -1);
                        int nx2 = GetInt(args, "x2", -1), ny2 = GetInt(args, "y2", -1);
                        if (nx1 >= 0 && ny1 >= 0 && nx2 >= 0 && ny2 >= 0)
                        {
                            int px1 = snap.ScreenLeft + (int)Math.Round(nx1 * snap.ScreenWidth / 1000.0);
                            int py1 = snap.ScreenTop + (int)Math.Round(ny1 * snap.ScreenHeight / 1000.0);
                            int px2 = snap.ScreenLeft + (int)Math.Round(nx2 * snap.ScreenWidth / 1000.0);
                            int py2 = snap.ScreenTop + (int)Math.Round(ny2 * snap.ScreenHeight / 1000.0);
                            string lbl = GetStr(args, "label");
                            Emit(SkydiveVisualState.Acting, "Шаг " + step + " · Веду мышью (" + apiMs + " мс)");
                            bool mouseWins;
                            bool ok = SkydiveNative.GlideAndDrag(px1, py1, px2, py2, ct, out mouseWins);
                            if (mouseWins) { Emit(SkydiveVisualState.Idle, "Вы перехватили управление мышью"); break; }
                            if (ok) verifiedChanges++;
                            Log("STEP " + step + " EXEC drag (" + px1 + "," + py1 + ")->(" + px2 + "," + py2 + ") ok=" + ok);
                            history.Add("Step " + step + ": drag '" + lbl + "' (" + nx1 + "," + ny1 + ")->(" + nx2 + "," + ny2 + ") -> " + (ok ? "ok" : "fail"));
                        }
                    }
                    else if (name == "type_text")
                    {
                        string text = GetStr(args, "text");
                        bool enter = GetBool(args, "press_enter", false);
                        SkydiveNative.FocusExternalWindow(selfPid);
                        Emit(SkydiveVisualState.Acting, "Шаг " + step + " · Печатаю (" + apiMs + " мс)");
                        bool ok = SkydiveNative.TypeText(text, enter);
                        if (ok) { verifiedChanges++; recordedSteps.Add(new SkillStep { Tool = "type_text", Text = text, PressEnter = enter }); }
                        history.Add("Step " + step + ": type_text len=" + text.Length + " enter=" + enter + " -> " + (ok ? "ok" : "fail"));
                    }
                    else if (name == "press_key")
                    {
                        string key = GetStr(args, "key");
                        SkydiveNative.FocusExternalWindow(selfPid);
                        Emit(SkydiveVisualState.Acting, "Шаг " + step + " · " + key.ToUpperInvariant() + " (" + apiMs + " мс)");
                        bool ok = SkydiveNative.PressKeyCombo(key);
                        await Task.Delay(90, ct);
                        var vBounds = new System.Drawing.Rectangle(snap.ScreenLeft, snap.ScreenTop, snap.ScreenWidth, snap.ScreenHeight);
                        double diff = SkydiveNative.ComputeDiffPercent(snap.Fingerprint, SkydiveNative.CaptureTinyFingerprint(vBounds));
                        bool verified = diff < 0.0 || diff >= 0.25;
                        Log(String.Format("STEP {0} EXEC key={1} ok={2} verified={3} diff={4:0.00}%", step, key, ok, verified, diff));
                        if (ok && verified) { verifiedChanges++; recordedSteps.Add(new SkillStep { Tool = "press_key", Key = key, Label = key.ToUpperInvariant() }); }
                        history.Add("Step " + step + ": press_key '" + key + "' -> " + (ok ? (verified ? "verified" : "no visible screen change") : "fail"));
                    }
                    else if (name == "scroll")
                    {
                        string dir = GetStr(args, "direction").ToLowerInvariant();
                        int amt = GetInt(args, "amount", 3);
                        int delta = (dir == "up" ? 1 : -1) * Math.Max(1, Math.Min(10, amt)) * 140;
                        SkydiveNative.FocusExternalWindow(selfPid);
                        Emit(SkydiveVisualState.Acting, "Шаг " + step + " · Прокрутка (" + apiMs + " мс)");
                        SkydiveNative.ScrollWheel(delta);
                        verifiedChanges++;
                        recordedSteps.Add(new SkillStep { Tool = "scroll", Direction = dir, Amount = amt });
                        history.Add("Step " + step + ": scroll " + dir + " " + amt);
                    }
                    else
                    {
                        history.Add("Step " + step + ": unknown tool " + name);
                    }

                    await Task.Delay(85, ct);
                }
            }
            catch (OperationCanceledException)
            {
                Log("TASK cancelled");
                Emit(SkydiveVisualState.Idle, "Остановлено");
            }
            catch (Exception ex)
            {
                Log("TASK EXCEPTION " + ex.GetType().Name + ": " + ex.Message);
                Emit(SkydiveVisualState.Error, "Ошибка: " + ex.Message);
            }
            finally
            {
                SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object> { { "action", "ambient" }, { "active", false }, { "mode", "idle" } }, null);
            }
        }

        private void ShowPencilTarget(string caption, int rx, int ry, int rw, int rh, int tx, int ty, string cursorLabel, string cursorMode)
        {
            ScheduleHintClear(5500);
            SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object>
            {
                { "action", "cursor" }, { "visible", true }, { "x", tx }, { "y", ty },
                { "label", cursorLabel }, { "mode", cursorMode }, { "ripple", true }
            }, null);

            SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object>
            {
                { "action", "show" }, { "id", "skydive-step" }, { "text", caption },
                { "width", 560 }, { "font_size", 26 }, { "placement", "auto" },
                { "target_rect", new Dictionary<string, object> { { "x", rx }, { "y", ry }, { "width", rw }, { "height", rh } } }
            }, bridge);
        }

        private void ShowPlainCard(string caption)
        {
            ScheduleHintClear(5500);
            SkydiveNative.FastOverlayFire(projectRoot, new Dictionary<string, object>
            {
                { "action", "show" }, { "id", "skydive-step" }, { "text", caption },
                { "width", 600 }, { "font_size", 27 }, { "anchor", "top-center" }
            }, bridge);
        }

        private static bool ResolveTarget(ScreenSnapshot snap, Dictionary<string, object> args, out int tx, out int ty, out int rx, out int ry, out int rw, out int rh, out string label)
        {
            tx = ty = rx = ry = rw = rh = 0;
            label = "";

            int markId = GetInt(args, "mark", -1);
            if (markId > 0 && snap.Marks != null)
            {
                foreach (var m in snap.Marks)
                {
                    if (m.Id == markId)
                    {
                        rx = m.X; ry = m.Y; rw = Math.Max(16, m.Width); rh = Math.Max(16, m.Height);
                        tx = m.CenterX; ty = m.CenterY;
                        label = m.Name;
                        return true;
                    }
                }
            }

            int nx = GetInt(args, "x", -1);
            int ny = GetInt(args, "y", -1);
            if (nx >= 0 && ny >= 0)
            {
                if (nx <= 1000 && ny <= 1000)
                {
                    tx = snap.ScreenLeft + (int)Math.Round(nx * snap.ScreenWidth / 1000.0);
                    ty = snap.ScreenTop + (int)Math.Round(ny * snap.ScreenHeight / 1000.0);
                }
                else if (nx <= snap.ScreenWidth && ny <= snap.ScreenHeight)
                {
                    // Fallback if model passed physical desktop pixels directly
                    tx = snap.ScreenLeft + nx;
                    ty = snap.ScreenTop + ny;
                }
                else return false;

                // Precision UIA Center-Snap: if raw visual (tx, ty) lands inside or within 16px of a real UIA control, snap to its exact center!
                if (snap.Marks != null && snap.Marks.Count > 0)
                {
                    UiMark snapped = null;
                    int bestDist = int.MaxValue;
                    foreach (var m in snap.Marks)
                    {
                        if (tx >= m.X - 16 && tx <= m.X + m.Width + 16 && ty >= m.Y - 16 && ty <= m.Y + m.Height + 16)
                        {
                            int dist = Math.Abs(tx - m.CenterX) + Math.Abs(ty - m.CenterY);
                            if (dist < bestDist) { bestDist = dist; snapped = m; }
                        }
                    }
                    if (snapped != null)
                    {
                        rx = snapped.X; ry = snapped.Y; rw = Math.Max(16, snapped.Width); rh = Math.Max(16, snapped.Height);
                        tx = snapped.CenterX; ty = snapped.CenterY;
                        label = snapped.Name;
                        return true;
                    }
                }

                int nw = GetInt(args, "width", 0);
                int nh = GetInt(args, "height", 0);
                rw = nw > 5 ? (int)Math.Round(nw * snap.ScreenWidth / 1000.0) : 76;
                rh = nh > 5 ? (int)Math.Round(nh * snap.ScreenHeight / 1000.0) : 44;
                rw = Math.Max(26, Math.Min(500, rw));
                rh = Math.Max(22, Math.Min(300, rh));
                rx = tx - rw / 2;
                ry = ty - rh / 2;
                label = GetStr(args, "label");
                return true;
            }
            return false;
        }

        private sealed class ToolCallResult
        {
            public string Name;
            public Dictionary<string, object> Args;
            public string RawArgs;
            public string Error;
        }

        private async Task<ToolCallResult> CallDeepSeekAsync(string apiKey, string task, bool actMode, ScreenSnapshot snap, List<string> history, int step, bool deepThinking, CancellationToken ct)
        {
            var sbMarks = new StringBuilder();
            if (snap.Marks != null && snap.Marks.Count > 0)
            {
                sbMarks.Append("Numbered UI marks (yellow badges on screenshot): ");
                for (int i = 0; i < snap.Marks.Count; i++)
                {
                    var m = snap.Marks[i];
                    if (i > 0) sbMarks.Append(", ");
                    sbMarks.Append("[").Append(m.Id).Append("] ").Append(m.Name).Append(" (").Append(m.Type).Append(")");
                }
                sbMarks.Append(".");
            }

            string sysPrompt = actMode
                ? "You are Skydive, a universal high-precision Windows desktop autonomous agent. The screenshot has a faint cyan dotted 0..1000 coordinate grid labeled 100..900 along the top and left edges (0,0 top-left, 1000,1000 bottom-right) plus optional yellow numbered UI marks [1]..[N]. Use the cyan ruler grid to read EXACT x,y coordinates to within ±5 units! Perform ONE crisp tool call per step.\n" + SkydiveSkills.MasterPromptRules
                : "You are Skydive in GUIDE mode ('Покажи'). Do NOT click. Use the cyan 0..1000 coordinate grid or yellow numbered marks [1]..[N] and call `highlight` with exact `mark` or `x,y` (0..1000) and a short Russian `label`.\n" + SkydiveSkills.MasterPromptRules;

            var userText = new StringBuilder();
            userText.Append("Task: ").Append(task).Append("\n");
            if (!String.IsNullOrEmpty(snap.WindowTitle))
                userText.Append("Active window: ").Append(snap.WindowTitle).Append(" (").Append(snap.ProcessName).Append(")\n");
            if (sbMarks.Length > 0) userText.Append(sbMarks.ToString()).Append("\n");
            if (history.Count > 0)
            {
                userText.Append("Previous steps:\n");
                foreach (string h in history) userText.Append("- ").Append(h).Append("\n");
            }
            userText.Append("Step ").Append(step).Append(deepThinking ? " (RECOVERY MODE — think carefully about why the previous step stalled and pick a better action):" : ": choose the next tool call.");

            var payload = new Dictionary<string, object>
            {
                { "model", ModelId },
                { "thinking", new Dictionary<string, object> { { "type", deepThinking ? "enabled" : "disabled" } } },
                { "tool_choice", "required" },
                { "max_tokens", deepThinking ? 650 : 280 },
                { "temperature", 0.1 },
                { "messages", new object[]
                    {
                        new Dictionary<string, object> { { "role", "system" }, { "content", sysPrompt } },
                        new Dictionary<string, object>
                        {
                            { "role", "user" },
                            { "content", new object[]
                                {
                                    new Dictionary<string, object> { { "type", "text" }, { "text", userText.ToString() } },
                                    new Dictionary<string, object> { { "type", "image_url" }, { "image_url", new Dictionary<string, object> { { "url", "data:image/jpeg;base64," + snap.JpegBase64 } } } }
                                }
                            }
                        }
                    }
                },
                { "tools", BuildTools(actMode) }
            };

            var ser = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            string jsonBody = ser.Serialize(payload);

            using (var req = new HttpRequestMessage(HttpMethod.Post, Endpoint))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                using (var resp = await http.SendAsync(req, ct))
                {
                    string raw = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode)
                    {
                        return new ToolCallResult { Error = "DeepSeek HTTP " + (int)resp.StatusCode };
                    }
                    var root = ser.Deserialize<Dictionary<string, object>>(raw);
                    var choices = root != null && root.ContainsKey("choices") ? root["choices"] as System.Collections.ArrayList : null;
                    if (choices == null || choices.Count == 0) return new ToolCallResult { Error = "Пустой ответ API" };
                    var first = choices[0] as Dictionary<string, object>;
                    var msg = first != null && first.ContainsKey("message") ? first["message"] as Dictionary<string, object> : null;
                    var calls = msg != null && msg.ContainsKey("tool_calls") ? msg["tool_calls"] as System.Collections.ArrayList : null;
                    if (calls == null || calls.Count == 0)
                    {
                        string txt = msg != null && msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : "";
                        return new ToolCallResult { Name = "done", Args = new Dictionary<string, object> { { "summary", String.IsNullOrWhiteSpace(txt) ? "Готово" : txt.Trim() } } };
                    }
                    var tc = calls[0] as Dictionary<string, object>;
                    var fn = tc != null && tc.ContainsKey("function") ? tc["function"] as Dictionary<string, object> : null;
                    string fnName = fn != null && fn.ContainsKey("name") ? Convert.ToString(fn["name"]) : "";
                    string fnArgsRaw = fn != null && fn.ContainsKey("arguments") ? Convert.ToString(fn["arguments"]) : "{}";
                    Dictionary<string, object> parsedArgs = null;
                    try { parsedArgs = ser.Deserialize<Dictionary<string, object>>(fnArgsRaw); } catch { parsedArgs = new Dictionary<string, object>(); }
                    return new ToolCallResult { Name = fnName, Args = parsedArgs ?? new Dictionary<string, object>(), RawArgs = fnArgsRaw };
                }
            }
        }

        private static object[] BuildTools(bool actMode)
        {
            var list = new List<object>();
            list.Add(ToolDef("highlight", "Draw a hand-drawn pencil circle and arrow on a UI element to guide the user.",
                new Dictionary<string, object>
                {
                    { "mark", Prop("integer", "Yellow mark number if available") },
                    { "x", Prop("integer", "Normalized center X (0-1000)") },
                    { "y", Prop("integer", "Normalized center Y (0-1000)") },
                    { "width", Prop("integer", "Optional normalized width (0-1000)") },
                    { "height", Prop("integer", "Optional normalized height (0-1000)") },
                    { "label", Prop("string", "Short Russian instruction") }
                }, new[] { "label" }));

            if (actMode)
            {
                list.Add(ToolDef("click", "Left-click a UI element by mark number or normalized x,y (0-1000).",
                    new Dictionary<string, object>
                    {
                        { "reason", Prop("string", "1 short sentence: what is on screen right now and why this exact click is next") },
                        { "mark", Prop("integer", "Yellow mark number if available") },
                        { "x", Prop("integer", "Normalized X (0-1000)") },
                        { "y", Prop("integer", "Normalized Y (0-1000)") },
                        { "label", Prop("string", "Short Russian name of element") }
                    }, new[] { "reason" }));

                list.Add(ToolDef("drag", "Click-and-drag from (x1,y1) to (x2,y2) in normalized 0-1000 coords (for drawing, sliders, selection).",
                    new Dictionary<string, object>
                    {
                        { "reason", Prop("string", "1 short sentence why dragging here") },
                        { "x1", Prop("integer", "Start normalized X (0-1000)") },
                        { "y1", Prop("integer", "Start normalized Y (0-1000)") },
                        { "x2", Prop("integer", "End normalized X (0-1000)") },
                        { "y2", Prop("integer", "End normalized Y (0-1000)") },
                        { "label", Prop("string", "Short Russian description") }
                    }, new[] { "reason", "x1", "y1", "x2", "y2" }));

                list.Add(ToolDef("double_click", "Double-click a UI element.",
                    new Dictionary<string, object>
                    {
                        { "reason", Prop("string", "Why double-clicking") },
                        { "mark", Prop("integer", "Yellow mark number") },
                        { "x", Prop("integer", "Normalized X (0-1000)") },
                        { "y", Prop("integer", "Normalized Y (0-1000)") },
                        { "label", Prop("string", "Element name") }
                    }, new[] { "reason" }));

                list.Add(ToolDef("right_click", "Right-click a UI element.",
                    new Dictionary<string, object>
                    {
                        { "reason", Prop("string", "Why right-clicking") },
                        { "mark", Prop("integer", "Yellow mark number") },
                        { "x", Prop("integer", "Normalized X (0-1000)") },
                        { "y", Prop("integer", "Normalized Y (0-1000)") },
                        { "label", Prop("string", "Element name") }
                    }, new[] { "reason" }));

                list.Add(ToolDef("type_text", "Type text into the currently focused field.",
                    new Dictionary<string, object>
                    {
                        { "reason", Prop("string", "Why typing this text") },
                        { "text", Prop("string", "Text to type") },
                        { "press_enter", Prop("boolean", "Press Enter after typing") }
                    }, new[] { "reason", "text" }));

                list.Add(ToolDef("press_key", "Press a keyboard key or shortcut (e.g. 'c', 'r', 'e', 'enter', 'ctrl+s', 'esc').",
                    new Dictionary<string, object>
                    {
                        { "reason", Prop("string", "Why pressing this key") },
                        { "key", Prop("string", "Key or combo") }
                    }, new[] { "reason", "key" }));

                list.Add(ToolDef("scroll", "Scroll the mouse wheel up or down.",
                    new Dictionary<string, object>
                    {
                        { "reason", Prop("string", "Why scrolling") },
                        { "direction", Prop("string", "up or down") },
                        { "amount", Prop("integer", "Notches 1-10") }
                    }, new[] { "reason", "direction" }));

                list.Add(ToolDef("done", "Finish the task ONLY when the user's goal is visibly complete on screen.",
                    new Dictionary<string, object>
                    {
                        { "summary", Prop("string", "Short Russian summary of what was done") }
                    }, new[] { "summary" }));
            }
            return list.ToArray();
        }

        private static Dictionary<string, object> Prop(string type, string desc)
        {
            return new Dictionary<string, object> { { "type", type }, { "description", desc } };
        }

        private static Dictionary<string, object> ToolDef(string name, string desc, Dictionary<string, object> props, string[] req)
        {
            return new Dictionary<string, object>
            {
                { "type", "function" },
                { "function", new Dictionary<string, object>
                    {
                        { "name", name },
                        { "description", desc },
                        { "parameters", new Dictionary<string, object>
                            {
                                { "type", "object" },
                                { "properties", props },
                                { "required", req }
                            }
                        }
                    }
                }
            };
        }

        private static bool AllSameClick(List<SkillStep> steps)
        {
            if (steps == null || steps.Count < 2) return false;
            var first = steps[0];
            if (first.Tool != "click") return false;
            for (int i = 1; i < steps.Count; i++)
            {
                if (steps[i].Tool != "click" || Math.Abs(steps[i].NormX - first.NormX) > 25 || Math.Abs(steps[i].NormY - first.NormY) > 25)
                    return false;
            }
            return true;
        }

        private static string GetStr(Dictionary<string, object> d, string k)
        {
            object v; return (d != null && d.TryGetValue(k, out v) && v != null) ? Convert.ToString(v).Trim() : "";
        }

        private static int GetInt(Dictionary<string, object> d, string k, int fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return fallback;
            try { return Convert.ToInt32(Math.Round(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture))); } catch { return fallback; }
        }

        private static bool GetBool(Dictionary<string, object> d, string k, bool fallback)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return fallback;
            try { return Convert.ToBoolean(v); } catch { return fallback; }
        }

        public void Dispose()
        {
            Cancel();
            try { http.Dispose(); } catch { }
        }
    }
}
