using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace HarnessOverlayApp
{
    public sealed class BridgeResponse
    {
        public bool Ok;
        public string Error;
        public Dictionary<string, object> Data;
    }

    /// <summary>Runs the small Node bridge hidden. Hint text goes only through the stdin/stdout pipe, never through a log file.</summary>
    public sealed class OverlayBridge
    {
        private readonly string bridgePath;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private readonly object callGate = new object();
        public OverlayBridge(string appDirectory)
        {
            bridgePath = Path.Combine(appDirectory, "bridge.mjs");
        }

        private static string Quote(string value) { return "\"" + value.Replace("\"", "\\\"") + "\""; }

        public BridgeResponse Call(string command, Dictionary<string, object> input)
        {
            // One helper conversation at a time. In particular, exit must not overtake
            // an in-flight show/clear and leave a freshly started helper behind.
            lock (callGate) { return CallCore(command, input); }
        }

        private BridgeResponse CallCore(string command, Dictionary<string, object> input)
        {
            Process process = null;
            try
            {
                if (!File.Exists(bridgePath)) return new BridgeResponse { Ok = false, Error = "Не найден компонент bridge.mjs. Запустите приложение из папки проекта." };
                var psi = new ProcessStartInfo();
                psi.FileName = "node.exe";
                psi.Arguments = Quote(bridgePath);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                process = Process.Start(psi);
                var request = new Dictionary<string, object>();
                request["command"] = command;
                if (input != null) request["input"] = input;
                string payload = json.Serialize(request);
                byte[] bytes = new UTF8Encoding(false).GetBytes(payload);
                process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                process.StandardInput.BaseStream.Flush();
                process.StandardInput.Close();
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(22000))
                {
                    try { process.Kill(); } catch { }
                    return new BridgeResponse { Ok = false, Error = "Движок не ответил вовремя. Попробуйте ещё раз." };
                }
                if (String.IsNullOrWhiteSpace(stdout)) return new BridgeResponse { Ok = false, Error = String.IsNullOrWhiteSpace(stderr) ? "Нет ответа от движка подсказок." : stderr.Trim() };
                var envelope = json.Deserialize<Dictionary<string, object>>(stdout);
                bool ok = envelope.ContainsKey("ok") && Convert.ToBoolean(envelope["ok"]);
                if (!ok) return new BridgeResponse { Ok = false, Error = envelope.ContainsKey("error") ? Convert.ToString(envelope["error"]) : "Операция не выполнена." };
                var data = envelope.ContainsKey("data") ? envelope["data"] as Dictionary<string, object> : null;
                return new BridgeResponse { Ok = true, Data = data ?? new Dictionary<string, object>() };
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return new BridgeResponse { Ok = false, Error = "Не найден Node.js. Установите Node.js 18+ или запустите приложение в окружении DeepSeek Harness." };
            }
            catch (Exception ex) { return new BridgeResponse { Ok = false, Error = ex.Message }; }
            finally { if (process != null) process.Dispose(); }
        }
    }
}
