# -*- coding: utf-8 -*-
"""Ultra-low-latency Skydive voice & screen-assistant worker:
- Direct 1ms file IPC to OverlayDaemon (no Node.js spawn per call)
- Persistent resident UIA/Input PowerShell daemon (~30ms locate/context/act instead of 1.5s)
- Cached Whisper tiny model + 320ms fast VAD hangover
- Live streaming Harness output directly onto the overlay card
- Voice output (TTS) disabled for instant silent visual response."""
import sys, os, time, json, queue, threading, subprocess, shutil, re, collections, hashlib, tempfile, secrets
import numpy as np

if hasattr(sys.stdin, "reconfigure"): sys.stdin.reconfigure(encoding="utf-8")
if hasattr(sys.stdout, "reconfigure"): sys.stdout.reconfigure(encoding="utf-8")
APP_DIR = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(APP_DIR)
if APP_DIR not in sys.path: sys.path.insert(0, APP_DIR)
from voice_solver import solve as solve_locally
from voice_actions import parse_action

CREATE_NO_WINDOW = 0x08000000
SAMPLE_RATE = 16000; FRAME_SAMPLES = 320; FRAME_BYTES = 640
MODEL_NAME = os.environ.get("HARNESS_WHISPER_MODEL", "tiny")
RU_PROMPT = "Русская речь: вопросы, устный счёт и команды. Покажи кнопку Далее. Нажми Сохранить. Подсвети меню Файл. Прокрути вниз. Стоп. Скрой подсказки."
MIC_DEFAULT = "Набор микрофонов (Qualcomm(R) Aqstic(TM) ACX Static Endpoints Audio Device)"
FFMPEG_FALLBACK = r"C:\Users\Alexk\Apps\DSH-Portable\tools\ffmpeg\ffmpeg-master-latest-win64-gpl\bin\ffmpeg.exe"
_emit_lock = threading.Lock()

def emit(kind, **fields):
    payload = {"event": kind}; payload.update(fields)
    with _emit_lock:
        sys.stdout.write(json.dumps(payload, ensure_ascii=False) + "\n"); sys.stdout.flush()

def resolve_ffmpeg():
    found = shutil.which("ffmpeg") or shutil.which("ffmpeg.exe")
    if found: return found
    return FFMPEG_FALLBACK if os.path.isfile(FFMPEG_FALLBACK) else None

def resolve_powershell():
    return shutil.which("powershell.exe") or os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe")

def discover_microphones(ffmpeg):
    candidates = [MIC_DEFAULT]
    try:
        p = subprocess.run([ffmpeg, "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy"], stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=5, creationflags=CREATE_NO_WINDOW)
        raw = p.stderr or b""
        for enc in ("utf-8", "cp1251", "cp866"):
            try: text = raw.decode(enc)
            except Exception: continue
            for name in re.findall(r'"([^"]+)"\s*\(audio\)', text):
                if name not in candidates: candidates.append(name)
            if len(candidates) > 1: break
    except Exception: pass
    return candidates

def _runtime_dir():
    norm = os.path.abspath(ROOT).rstrip("\\").lower()
    key = hashlib.sha256(norm.encode("utf-8")).hexdigest()[:12]
    return os.path.join(tempfile.gettempdir(), "HarnessOverlay-" + key)

RUNTIME_DIR = _runtime_dir()

def _daemon_alive():
    pid_path = os.path.join(RUNTIME_DIR, "daemon.pid")
    if not os.path.isfile(pid_path): return False
    try:
        with open(pid_path, "r", encoding="ascii") as f:
            pid = int(f.read().strip())
        if pid <= 0: return False
        # Fast Windows process liveness check via kernel32 OpenProcess
        import ctypes
        h = ctypes.windll.kernel32.OpenProcess(0x1000, False, pid)
        if not h: return False
        code = ctypes.c_ulong(0)
        ok = ctypes.windll.kernel32.GetExitCodeProcess(h, ctypes.byref(code))
        ctypes.windll.kernel32.CloseHandle(h)
        return bool(ok and code.value == 259)  # STILL_ACTIVE
    except Exception:
        return False

def _ensure_overlay_daemon():
    if _daemon_alive(): return True
    try:
        os.makedirs(RUNTIME_DIR, exist_ok=True)
        node = shutil.which("node") or "node"
        cli = os.path.join(ROOT, "overlay-cli.mjs")
        subprocess.run([node, cli, "ambient", "--active", "false", "--mode", "idle"], cwd=ROOT, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=8, creationflags=CREATE_NO_WINDOW)
        return _daemon_alive()
    except Exception:
        return False

def fast_overlay_cmd(payload, wait_response=False, timeout_s=2.5):
    """Direct 1ms IPC into OverlayDaemon.ps1 without spawning Node.js."""
    if not _daemon_alive():
        if not _ensure_overlay_daemon():
            raise RuntimeError("overlay daemon unavailable")
    os.makedirs(RUNTIME_DIR, exist_ok=True)
    stem = f"{int(time.time()*1000):x}-{secrets.token_hex(4)}"
    cmd_path = os.path.join(RUNTIME_DIR, stem + ".cmd.json")
    tmp_path = cmd_path + ".tmp"
    rsp_path = os.path.join(RUNTIME_DIR, stem + ".rsp.json")
    with open(tmp_path, "w", encoding="utf-8") as f:
        json.dump(payload, f, ensure_ascii=False)
    os.replace(tmp_path, cmd_path)
    if not wait_response:
        # Clean up stale .rsp.json asynchronously in the background if daemon writes one
        def _reap(path):
            deadline = time.perf_counter() + 1.5
            while time.perf_counter() < deadline:
                if os.path.isfile(path):
                    try: os.remove(path)
                    except Exception: pass
                    return
                time.sleep(0.03)
        threading.Thread(target=_reap, args=(rsp_path,), daemon=True).start()
        return {"ok": True}
    deadline = time.perf_counter() + timeout_s
    while time.perf_counter() < deadline:
        if os.path.isfile(rsp_path):
            try:
                with open(rsp_path, "r", encoding="utf-8") as f:
                    resp = json.load(f)
                try: os.remove(rsp_path)
                except Exception: pass
                return resp
            except Exception:
                time.sleep(0.01)
                continue
        time.sleep(0.01)
    try: os.remove(cmd_path)
    except Exception: pass
    return {"ok": False, "error": "timeout"}

class UiaClient:
    """Persistent resident PowerShell UIA & Input worker (~30ms per call vs ~1500ms cold start)."""
    def __init__(self):
        self.proc = None
        self.lock = threading.Lock()
        self.ready = False

    def start(self):
        script = os.path.join(APP_DIR, "uia_daemon.ps1")
        if not os.path.isfile(script): return
        try:
            p = subprocess.Popen(
                [resolve_powershell(), "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", script],
                cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                creationflags=CREATE_NO_WINDOW
            )
            line = p.stdout.readline()
            if line and b'"ready":true' in line:
                self.proc = p
                self.ready = True
            else:
                try: p.kill()
                except Exception: pass
        except Exception:
            self.ready = False

    def call(self, payload):
        with self.lock:
            if not self.ready or self.proc is None or self.proc.poll() is not None:
                self.ready = False
                self.start()
            if not self.ready or self.proc is None:
                return None
            try:
                data = (json.dumps(payload, ensure_ascii=False) + "\n").encode("utf-8")
                self.proc.stdin.write(data)
                self.proc.stdin.flush()
                raw = self.proc.stdout.readline()
                if not raw:
                    self.ready = False
                    return None
                return json.loads(raw.decode("utf-8", "replace"))
            except Exception:
                self.ready = False
                return None

    def stop(self):
        with self.lock:
            p = self.proc; self.proc = None; self.ready = False
            if p is not None:
                try:
                    p.stdin.write(b'{"cmd":"quit"}\n'); p.stdin.flush()
                    p.wait(timeout=1)
                except Exception:
                    try: p.kill()
                    except Exception: pass

class VoiceEngine:
    def __init__(self):
        self.model = None; self.ffmpeg = resolve_ffmpeg(); self.mics = []; self.mic_index = 0
        self.frames = queue.Queue(); self.stop_event = threading.Event(); self.closing = threading.Event()
        self.reader = None; self.processor = None; self.ffmpeg_proc = None; self.stderr_tail = collections.deque(maxlen=16)
        self.listening = False; self.answer_lock = threading.Lock(); self.answer_proc = None; self.capture_ready = threading.Event()
        self.generation = 0
        self.overlay_lock = threading.Lock()
        self.uia = UiaClient()
        self.mode = "guide"  # "guide" (Покажи) | "act" (Сделай)

    def load(self):
        emit("loading", model=MODEL_NAME)
        # Warm up persistent UIA daemon and Overlay daemon in parallel with Whisper load
        threading.Thread(target=self.uia.start, daemon=True).start()
        threading.Thread(target=_ensure_overlay_daemon, daemon=True).start()
        try:
            try:
                import torch
                torch.set_num_threads(min(6, os.cpu_count() or 4))
            except Exception:
                pass
            import whisper
            t = time.perf_counter(); self.model = whisper.load_model(MODEL_NAME)
            emit("ready", model=MODEL_NAME, load_ms=round((time.perf_counter()-t)*1000))
        except Exception as exc:
            emit("error", message=f"Не удалось загрузить модель распознавания речи Whisper {MODEL_NAME}.", detail=type(exc).__name__)
            raise

    def set_mode(self, mode):
        self.mode = "act" if str(mode).lower() == "act" else "guide"
        emit("mode", mode=self.mode)

    def _set_ambient(self, active, mode="listening"):
        try:
            with self.overlay_lock:
                fast_overlay_cmd({"action": "ambient", "active": bool(active), "mode": mode}, wait_response=False)
        except Exception:
            pass

    def _set_cursor(self, visible, x=0, y=0, label="Sky", mode="guide", ripple=False):
        try:
            cmd = {"action": "cursor", "visible": bool(visible)}
            if visible:
                cmd.update({"x": int(round(x)), "y": int(round(y)), "label": label, "mode": mode, "ripple": bool(ripple)})
            with self.overlay_lock:
                fast_overlay_cmd(cmd, wait_response=False)
        except Exception:
            pass

    def abort_all(self):
        self.generation += 1
        self._cancel_answer()
        try:
            with self.overlay_lock:
                fast_overlay_cmd({"action": "clear"}, wait_response=False)
        except Exception:
            pass
        if self.listening:
            self._set_ambient(True, "listening")
        emit("aborted", message="Остановлено.")

    def mic_args(self, name):
        return [self.ffmpeg, "-hide_banner", "-loglevel", "error", "-f", "dshow", "-audio_buffer_size", "30", "-i", "audio=" + name, "-ac", "1", "-ar", str(SAMPLE_RATE), "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1"]

    def start(self):
        if self.listening: return
        if not self.ffmpeg:
            emit("error", message="Не найден ffmpeg для захвата микрофона."); emit("stopped"); return
        if not self.mics: self.mics = discover_microphones(self.ffmpeg)
        self.stop_event.clear(); self.frames = queue.Queue(); self.stderr_tail.clear(); self.capture_ready = threading.Event()
        proc = None; last_exc = None
        for offset in range(len(self.mics)):
            index = (self.mic_index + offset) % len(self.mics)
            try:
                proc = subprocess.Popen(self.mic_args(self.mics[index]), cwd=ROOT, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=CREATE_NO_WINDOW)
                self.mic_index = index; break
            except Exception as exc: last_exc = exc; proc = None
        if proc is None:
            emit("error", message="Не удалось открыть микрофон для захвата звука.", detail=type(last_exc).__name__ if last_exc else ""); emit("stopped"); return
        self.ffmpeg_proc = proc; self.listening = True
        self.reader = threading.Thread(target=self._read_audio, args=(proc,), daemon=True); self.reader.start()
        threading.Thread(target=self._drain_errors, args=(proc,), daemon=True).start()
        self.processor = threading.Thread(target=self._process_audio, args=(proc,), daemon=True); self.processor.start()
        self.capture_ready.wait(timeout=2.0)
        if self.listening and proc.poll() is None:
            self._set_ambient(True, "listening")
            emit("listening")

    def _drain_errors(self, proc):
        try:
            while True:
                line = proc.stderr.readline()
                if not line: break
                text = line.decode("utf-8", "replace").strip()
                if text: self.stderr_tail.append(text)
        except Exception: pass

    def _read_audio(self, proc):
        try:
            while not self.stop_event.is_set():
                data = proc.stdout.read(FRAME_BYTES)
                if not data or len(data) < FRAME_BYTES: break
                self.capture_ready.set()
                self.frames.put(np.frombuffer(data, dtype=np.int16))
        except Exception: pass

    def stop_listening(self):
        was = self.listening; self.listening = False; self.stop_event.set()
        proc = self.ffmpeg_proc
        if proc is not None:
            try:
                if proc.poll() is None: proc.terminate()
            except Exception: pass
            try: proc.wait(timeout=1)
            except Exception:
                try: proc.kill()
                except Exception: pass
            try: proc.stdout.close()
            except Exception: pass
        if self.reader is not None and self.reader.is_alive(): self.reader.join(timeout=0.5)
        if self.processor is not None and self.processor.is_alive() and threading.current_thread() is not self.processor: self.processor.join(timeout=2.0)
        if was:
            self._set_ambient(False, "idle")
            emit("stopped")

    def _process_audio(self, proc):
        # Fast VAD: 160ms pre-roll, 320ms end-of-speech hangover for snappy turn-taking
        pre = collections.deque(maxlen=8); audio = []; speaking = False
        noise = 0.0008; loud_run = 0; silence_run = 0; loud_end = 0; voiced_frames = 0; failed_reported = False
        HANGOVER_FRAMES = 16; MAX_FRAMES = 750; frame_index = 0; last_meter = 0
        while not self.stop_event.is_set():
            try: frame = self.frames.get(timeout=0.04)
            except queue.Empty:
                if not failed_reported and proc.poll() is not None and not self.stop_event.is_set():
                    failed_reported = True; self.listening = False
                    self._set_ambient(False, "idle")
                    emit("error", message="Микрофон недоступен. Проверьте подключение и попробуйте снова.", detail=" | ".join(self.stderr_tail)[-600:])
                    emit("stopped"); break
                continue
            x = frame.astype(np.float32) / 32768.0
            rms = float(np.sqrt(np.mean(x*x)))
            frame_index += 1
            if frame_index - last_meter >= 3:
                last_meter = frame_index
                emit("level", value=min(1.0, rms * 8.0))
            start_threshold = max(0.0065, noise * 3.1)
            release_threshold = max(0.0038, noise * 1.75)
            if not speaking:
                pre.append(frame)
                if rms < start_threshold * 0.8:
                    noise = noise * 0.984 + rms * 0.016
                if rms > start_threshold:
                    loud_run += 1
                    if loud_run >= 2:
                        speaking = True; audio = list(pre); loud_end = len(audio)-1
                        silence_run = 0; voiced_frames = loud_run; loud_run = 0
                        emit("speech_start")
                else: loud_run = 0
            else:
                audio.append(frame)
                if rms > release_threshold:
                    loud_end = len(audio)-1; silence_run = 0; voiced_frames += 1
                else: silence_run += 1
                if silence_run >= HANGOVER_FRAMES or len(audio) >= MAX_FRAMES:
                    end = min(len(audio), loud_end + 3); segment = audio[:end]
                    speaking = False; audio = []; pre.clear(); loud_run = 0; silence_run = 0
                    if len(segment) >= 7 and voiced_frames >= 3 and not self.stop_event.is_set():
                        self._handle_utterance(segment)
                    voiced_frames = 0

    def _handle_utterance(self, audio):
        pcm = np.concatenate(audio).astype(np.float32) / 32768.0
        audio_ms = round(len(pcm) * 1000.0 / SAMPLE_RATE)
        emit("transcribing", audio_ms=audio_ms)
        t = time.perf_counter()
        try:
            result = self.model.transcribe(pcm, language="ru", fp16=False, beam_size=1, best_of=1, temperature=0.0, condition_on_previous_text=False, without_timestamps=True, initial_prompt=RU_PROMPT)
            text = " ".join(s.get("text", "").strip() for s in result.get("segments", [])).strip()
        except Exception as exc:
            emit("error", message="Не удалось распознать речь. Попробуйте сказать ещё раз.", detail=type(exc).__name__); return
        stt_ms = round((time.perf_counter()-t)*1000)
        if not text:
            emit("idle"); return
        if self.closing.is_set(): return
        emit("speech", text=text, stt_ms=stt_ms, audio_ms=audio_ms)
        self.process_text(text, stt_ms=stt_ms, started=t)

    def process_text(self, text, stt_ms=0, started=None):
        t = started if started is not None else time.perf_counter()
        self.generation += 1; generation = self.generation; self._cancel_answer()
        intent = parse_action(text)
        if intent is not None:
            self._handle_intent(intent, stt_ms, t)
            return
        local = solve_locally(text)
        if local is not None:
            answer = local["answer"]
            final = "«" + text + "»\n\n" + answer
            self._show(final)
            total_ms = round((time.perf_counter()-t)*1000)
            emit("answer", text=answer, final_text=final.strip(), source="local", expression=local["expression"], stt_ms=stt_ms, total_ms=total_ms)
            return
        interim = "«" + text + "»\n\nДумаю…"
        self._set_ambient(True, "thinking")
        self._show(interim)
        emit("thinking", text=text)
        threading.Thread(target=self._ask_harness, args=(text, generation, t), daemon=True).start()

    def _handle_intent(self, intent, stt_ms, t):
        act = intent["action"]
        try:
            if act == "stop":
                self.abort_all()
                emit("answer", text="Остановлено.", source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                return
            if act == "clear":
                with self.overlay_lock: fast_overlay_cmd({"action": "clear"}, wait_response=False)
                emit("answer", text="Подсказка скрыта.", source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                return
            if act == "show":
                target = self._locate_target(intent["target"]) if intent.get("target") else None
                if target is not None:
                    self._set_cursor(True, target["x"], target["y"], label="Sky", mode="guide", ripple=True)
                shown = self._show(intent["caption"], target=target)
                if not shown: return
                if target is not None:
                    msg = "Рамка и стрелка указывают на «" + target["name"].strip() + "»."
                elif intent.get("target"):
                    msg = "Подсказка показана. Цель «" + intent["target"] + "» не найдена."
                else:
                    msg = "Подсказка показана."
                emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000), target=target)
                return
            if act == "click":
                target = self._locate_target(intent["target"])
                if target is None:
                    msg = "Элемент «" + intent["target"] + "» не найден на экране."
                    self._show(msg)
                    emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                    return
                name = target["name"].strip()
                if self.mode != "act":
                    self._set_cursor(True, target["x"], target["y"], label="Показываю", mode="guide", ripple=True)
                    caption = "Режим «Покажи»: «" + name + "» подсвечен.\nПереключите в «Сделай» для автоклика."
                    self._show(caption, target=target)
                    emit("answer", text="Показала «" + name + "» (режим «Покажи»).", source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000), target=target)
                    return
                self._set_ambient(True, "acting")
                self._set_cursor(True, target["x"], target["y"], label="Нажимаю", mode="act", ripple=True)
                self._show("Нажимаю «" + name + "»…", target=target)
                res = self._run_act({"action": "click", "x": int(target["x"]), "y": int(target["y"])})
                self._set_ambient(self.listening, "listening" if self.listening else "idle")
                if res.get("handover"):
                    msg = "Вы перехватили управление мышью — клик отменён."
                    self._show(msg)
                    emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                elif res.get("ok"):
                    msg = "Нажала «" + name + "»."
                    self._show(msg, target=target)
                    emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                else:
                    emit("error", message="Не удалось выполнить клик по «" + name + "».")
                return
            if act == "type":
                if self.mode != "act":
                    msg = "Режим «Покажи»: переключите в «Сделай», чтобы печатать."
                    self._show(msg)
                    emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                    return
                self._set_ambient(True, "acting")
                res = self._run_act({"action": "type", "text": intent["text"], "enter": False})
                self._set_ambient(self.listening, "listening" if self.listening else "idle")
                msg = "Ввела текст." if res.get("ok") else "Не удалось ввести текст."
                emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                return
            if act == "scroll":
                if self.mode != "act":
                    msg = "Режим «Покажи»: переключите в «Сделай» для прокрутки."
                    self._show(msg)
                    emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                    return
                delta = 420 if intent["direction"] == "up" else -420
                self._run_act({"action": "scroll", "delta": delta})
                msg = "Прокрутила вверх." if delta > 0 else "Прокрутила вниз."
                emit("answer", text=msg, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter()-t)*1000))
                return
        except Exception:
            emit("error", message="Не удалось выполнить голосовую команду.")

    def _run_act(self, params):
        req = {"cmd": "act"}; req.update(params)
        res = self.uia.call(req)
        return res if isinstance(res, dict) else {"ok": False}

    def _capture_screen_context(self):
        res = self.uia.call({"cmd": "context", "exclude_pid": os.getppid(), "max_controls": 24})
        if isinstance(res, dict) and res.get("ok"):
            return res
        return None

    def _locate_target(self, label):
        res = self.uia.call({"cmd": "locate", "label": label, "exclude_pid": os.getppid()})
        if isinstance(res, dict) and res.get("found") and isinstance(res.get("x"), (int, float)) and isinstance(res.get("y"), (int, float)):
            return res
        return None

    def _show(self, text, target=None):
        try:
            cmd = {"action": "show", "id": "voice-answer", "text": text[:1480], "width": 520, "font_size": 20}
            if target is not None and target.get("width", 0) > 0 and target.get("height", 0) > 0:
                left = int(round(target["x"] - target["width"] / 2.0))
                top = int(round(target["y"] - target["height"] / 2.0))
                cmd["target_rect"] = {"x": left, "y": top, "width": int(round(target["width"])), "height": int(round(target["height"]))}
                cmd["placement"] = "auto"
            elif target is not None:
                cmd["anchor"] = "top-left" if (target["x"] >= 1780 and target["y"] >= 1320) else "bottom-right"
                cmd["arrow_to_x"] = int(target["x"]); cmd["arrow_to_y"] = int(target["y"])
            else:
                cmd["anchor"] = "bottom-right"
            with self.overlay_lock:
                fast_overlay_cmd(cmd, wait_response=False)
            return True
        except Exception:
            emit("error", message="Ответ готов, но не удалось показать его поверх окон."); return False

    def _cancel_answer(self):
        with self.answer_lock:
            p = self.answer_proc; self.answer_proc = None
        if p is not None and p.poll() is None: self._kill_tree(p)

    @staticmethod
    def _kill_tree(proc):
        try:
            subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=3, creationflags=CREATE_NO_WINDOW)
        except Exception:
            try: proc.kill()
            except Exception: pass

    def _ask_harness(self, text, generation, started):
        dsh = shutil.which("dsh")
        if not dsh:
            if generation == self.generation:
                self._set_ambient(self.listening, "listening" if self.listening else "idle")
                emit("error", message="DeepSeek Harness не найден в PATH. Локальные команды и счёт работают.")
            return
        ctx = self._capture_screen_context()
        ctx_block = ""
        if ctx and ctx.get("title"):
            names = [c["name"] + " (" + c["type"] + ")" for c in (ctx.get("controls") or [])[:20]]
            ctx_block = "\nАктивное окно: «" + ctx["title"] + "» (" + (ctx.get("process") or "?") + ")."
            if names:
                ctx_block += "\nЭлементы: " + ", ".join(names) + "."
        prompt = (
            "Ты — визуальный экранный помощник Skydive. Отвечай по-русски коротко (1–2 предложения), без Markdown и без инструментов. "
            "ОБЯЗАТЕЛЬНО выбери из списка видимых элементов выше кнопку/меню, на которую нужно нажать, и добавь в конце тег "
            + ("[[CLICK: точное_имя_из_списка]] (если есть горячая клавиша, можно добавить [[KEY: клавиша]], например [[KEY: c]])." if self.mode == "act" else "[[HIGHLIGHT: точное_имя_из_списка]].")
            + ctx_block + "\nЗапрос: " + text
        )
        proc = None
        try:
            proc = subprocess.Popen([dsh, "headless", "--json", "-"], cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, creationflags=CREATE_NO_WINDOW)
            with self.answer_lock: self.answer_proc = proc
            try:
                proc.stdin.write((prompt + "\n").encode("utf-8"))
                proc.stdin.flush()
                proc.stdin.close()
            except Exception:
                pass

            # Stream stdout line-by-line so text appears on screen immediately as Harness generates it
            final_text = ""
            accumulated = ""
            last_push = 0.0
            for raw_bytes in iter(proc.stdout.readline, b""):
                if self.closing.is_set() or generation != self.generation:
                    self._kill_tree(proc); return
                line = raw_bytes.decode("utf-8", "replace").strip()
                if not line: continue
                try: event = json.loads(line)
                except Exception: continue
                etype = event.get("type")
                chunk = event.get("text") if isinstance(event.get("text"), str) else (event.get("delta") if isinstance(event.get("delta"), str) else "")
                if etype == "final" and chunk:
                    final_text = chunk
                elif etype in ("text", "assistant") and chunk:
                    final_text = chunk
                elif etype in ("delta", "text_delta", "content_delta") and chunk:
                    accumulated += chunk
                    final_text = accumulated
                now = time.perf_counter()
                if final_text and (now - last_push) >= 0.12:
                    preview_txt = re.sub(r"\[\[(?:HIGHLIGHT|CLICK)\s*:[^\]]*\]?\]?", "", re.sub(r"[\x2a\x60]+", "", final_text)).strip()
                    if preview_txt:
                        self._show("«" + text + "»\n\n" + preview_txt[:1150])
                        last_push = now
            try: proc.wait(timeout=5)
            except Exception: self._kill_tree(proc)
            if self.closing.is_set() or generation != self.generation: return

            answer = re.sub(r"[\x2a\x60]+", "", final_text).strip()
            if not answer:
                emit("error", message="Harness не вернул ответ. Попробуйте повторить."); return

            directive_kind = None; directive_target = None; key_combo = None
            m_key = re.search(r"\[\[KEY\s*:\s*([^\]]+)\]\]", answer, flags=re.IGNORECASE)
            if m_key:
                key_combo = m_key.group(1).strip()
                answer = re.sub(r"\[\[KEY\s*:\s*[^\]]+\]\]", "", answer, flags=re.IGNORECASE).strip()
            m_dir = re.search(r"\[\[(HIGHLIGHT|CLICK)\s*:\s*([^\]]+)\]\]", answer, flags=re.IGNORECASE)
            if m_dir:
                directive_kind = m_dir.group(1).upper()
                directive_target = m_dir.group(2).strip()
                answer = re.sub(r"\[\[(HIGHLIGHT|CLICK)\s*:\s*[^\]]+\]\]", "", answer, flags=re.IGNORECASE).strip()

            if len(answer) > 1150: answer = answer[:1147].rstrip() + "…"
            target = self._locate_target(directive_target) if directive_target else None
            # Auto-fallback: if Harness mentioned UI elements in quotes («Создать», "Create") without a tag, find and circle them on screen!
            if target is None:
                for q in re.findall(r"[«\"]([^«»\"]{2,36})[»\"]", answer):
                    cand = self._locate_target(q.strip())
                    if cand is not None:
                        target = cand
                        break
            # Fallback shortcut extraction if in Act mode and answer mentions "клавишу C" / "Ctrl+S"
            if key_combo is None and self.mode == "act":
                m_hk = re.search(r"(?:клавиш[уаеи]|кнопк[уаеи]|нажмите)\s+([A-Za-z](?:\+[A-Za-z])?|(?:Ctrl|Alt|Shift)\+[A-Za-z0-9]+)", answer, flags=re.IGNORECASE)
                if m_hk:
                    key_combo = m_hk.group(1).strip()

            should_click = (self.mode == "act" and target is not None)
            if target is not None:
                self._set_cursor(True, target["x"], target["y"], label=("Нажимаю" if should_click else "Sky"), mode=("act" if should_click else "guide"), ripple=True)
            final = answer if target is not None else ("«" + text + "»\n\n" + answer)
            self._show(final, target=target)
            clicked_ok = False; handover = False
            if should_click:
                self._set_ambient(True, "acting")
                res = self._run_act({"action": "click", "x": int(target["x"]), "y": int(target["y"])})
                clicked_ok = bool(res.get("ok"))
                handover = bool(res.get("handover"))
            elif self.mode == "act" and key_combo:
                self._set_ambient(True, "acting")
                res = self._run_act({"action": "key", "key": key_combo})
                clicked_ok = bool(res.get("ok"))
            self._set_ambient(self.listening, "listening" if self.listening else "idle")
            if handover:
                hud_status = "Управление передано вам"
            elif clicked_ok and target is not None:
                hud_status = "Нажала «" + target["name"].strip() + "»"
            elif clicked_ok and key_combo:
                hud_status = "Нажала клавишу " + key_combo.upper()
            elif target is not None:
                hud_status = "Обвела «" + target["name"].strip() + "»"
            else:
                hud_status = "Показала на экране"
            emit("answer", text=answer, hud_status=hud_status, final_text=final.strip(), source="harness", total_ms=round((time.perf_counter()-started)*1000))
        except Exception as exc:
            if generation == self.generation and not self.closing.is_set():
                emit("error", message="Не удалось получить ответ от Harness.", detail=type(exc).__name__)
        finally:
            with self.answer_lock:
                if self.answer_proc is proc: self.answer_proc = None

    def shutdown(self):
        self.closing.set(); self.stop_listening(); self._cancel_answer()
        self.uia.stop()
        self._set_ambient(False, "idle")
        self._set_cursor(False)

def main():
    engine = VoiceEngine()
    try: engine.load()
    except Exception:
        emit("closed"); return
    for raw in sys.stdin:
        if engine.closing.is_set(): break
        try: command = json.loads(raw)
        except Exception: continue
        action = command.get("command")
        if action == "start": engine.start()
        elif action == "stop": engine.stop_listening()
        elif action == "set_mode": engine.set_mode(command.get("mode", "guide"))
        elif action == "abort": engine.abort_all()
        elif action == "ask":
            q = (command.get("text") or "").strip()
            if q:
                emit("speech", text=q, stt_ms=0, audio_ms=0)
                threading.Thread(target=engine.process_text, args=(q, 0, time.perf_counter()), daemon=True).start()
        elif action == "quit": break
    engine.shutdown(); emit("closed")

if __name__ == "__main__":
    try: main()
    except Exception as exc:
        emit("error", message="Голосовой помощник неожиданно завершил работу.", detail=type(exc).__name__)
        raise
