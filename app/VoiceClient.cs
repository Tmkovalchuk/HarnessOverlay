using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace HarnessOverlayApp
{
    /// <summary>Persistent NDJSON conversation with the local Python speech worker. Captions never appear in command-line arguments or logs.</summary>
    public sealed class VoiceClient : IDisposable
    {
        private readonly string root;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private Process process;
        private readonly object writeGate = new object();
        private volatile bool stopping;
        private string pythonPath;
        public event Action<Dictionary<string, object>> Message;

        public VoiceClient(string projectRoot) { root = projectRoot; }

        public bool Running { get { return process != null && !process.HasExited; } }

        private string ResolvePython()
        {
            string configured = Path.Combine(root, "app", "voice-python.path");
            try { if (File.Exists(configured)) { string value = File.ReadAllText(configured).Trim(); if (value.Length > 0 && File.Exists(value)) return value; } } catch { }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] versions = { "Python313", "Python312", "Python311" };
            foreach (string version in versions)
            {
                string candidate = Path.Combine(local, "Programs", "Python", version, "python.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return "python.exe";
        }

        public bool Start()
        {
            if (Running) return true;
            try
            {
                stopping = false; pythonPath = ResolvePython();
                var info = new ProcessStartInfo();
                info.FileName = pythonPath;
                info.Arguments = "-X utf8 -u \"" + Path.Combine(root, "app", "voice_worker.py") + "\" --root \"" + root + "\"";
                info.WorkingDirectory = root; info.UseShellExecute = false; info.CreateNoWindow = true;
                info.RedirectStandardInput = true; info.RedirectStandardOutput = true; info.RedirectStandardError = true;
                info.StandardOutputEncoding = new UTF8Encoding(false); info.StandardErrorEncoding = new UTF8Encoding(false);
                var p = new Process(); p.StartInfo = info; p.Start();
                p.StandardInput.AutoFlush = true;
                process = p;
                var reader = new Thread(delegate() { ReadLoop(p); }); reader.IsBackground = true; reader.Start();
                var errors = new Thread(delegate() { try { while (p.StandardError.ReadLine() != null) { } } catch { } }); errors.IsBackground = true; errors.Start();
                return true;
            }
            catch
            {
                Raise(new Dictionary<string, object> { { "event", "error" }, { "message", "Не удалось запустить голосового помощника. Проверьте Python и Whisper." } });
                return false;
            }
        }

        private void ReadLoop(Process p)
        {
            try
            {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    try { var data = json.Deserialize<Dictionary<string, object>>(line); if (data != null) Raise(data); } catch { }
                }
            }
            catch { }
            if (!stopping) Raise(new Dictionary<string, object> { { "event", "exited" }, { "message", "Голосовой помощник остановлен. Нажмите кнопку, чтобы запустить снова." } });
        }

        private void Raise(Dictionary<string, object> data)
        {
            var handler = Message;
            if (handler != null) { try { handler(data); } catch { } }
        }

        public void Send(string command)
        {
            SendPayload(new Dictionary<string, object> { { "command", command } });
        }

        public void SendPayload(Dictionary<string, object> payload)
        {
            lock (writeGate)
            {
                if (process == null || process.HasExited) return;
                try { process.StandardInput.WriteLine(json.Serialize(payload)); } catch { }
            }
        }

        public void Stop()
        {
            stopping = true;
            var p = process; if (p == null) return;
            try { Send("quit"); } catch { }
            try { if (!p.WaitForExit(4000)) { p.Kill(); p.WaitForExit(1000); } } catch { }
            process = null;
            try { p.Dispose(); } catch { }
        }

        public void Dispose() { Stop(); }
    }
}