# -*- coding: utf-8 -*-
"""Local persistent voice worker: microphone -> Whisper base (ru) -> instant answer or Harness."""
import sys, os, time, json, queue, threading, subprocess, shutil, re, collections, math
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
MODEL_NAME = "base"
RU_PROMPT = "Русская речь: вопросы, устный счёт, числа словами и команды подсказок. Сколько будет семью восемь? Сколько будет семь плюс восемь? Объясни, почему небо синее, коротко. Покажи подсказку и укажи стрелкой на кнопку Далее. Скрой все подсказки."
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

def overlay_call(args):
    node = shutil.which("node") or "node"
    cli = os.path.join(ROOT, "overlay-cli.mjs")
    p = subprocess.run([node, cli] + args, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=10, creationflags=CREATE_NO_WINDOW)
    if p.returncode != 0: raise RuntimeError("overlay command failed")

class VoiceEngine:
    def __init__(self):
        self.model = None; self.ffmpeg = resolve_ffmpeg(); self.mics = []; self.mic_index = 0
        self.frames = queue.Queue(); self.stop_event = threading.Event(); self.closing = threading.Event()
        self.reader = None; self.processor = None; self.ffmpeg_proc = None; self.stderr_tail = collections.deque(maxlen=16)
        self.listening = False; self.answer_lock = threading.Lock(); self.answer_proc = None; self.capture_ready = threading.Event()
        self.generation = 0; self.last_dsh_ms = None
        self.overlay_lock = threading.Lock()

    def load(self):
        emit("loading", model=MODEL_NAME)
        try:
            import whisper
            t = time.perf_counter(); self.model = whisper.load_model(MODEL_NAME)
            emit("ready", model=MODEL_NAME, load_ms=round((time.perf_counter()-t)*1000))
        except Exception as exc:
            emit("error", message="Не удалось загрузить модель распознавания речи Whisper base.", detail=type(exc).__name__)
            raise

    def mic_args(self, name):
        return [self.ffmpeg, "-hide_banner", "-loglevel", "error", "-f", "dshow", "-audio_buffer_size", "40", "-i", "audio=" + name, "-ac", "1", "-ar", str(SAMPLE_RATE), "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1"]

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
        # Do not invite speech until ffmpeg has actually opened the microphone and produced samples.
        self.capture_ready.wait(timeout=2.5)
        if self.listening and proc.poll() is None: emit("listening")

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
        if self.processor is not None and self.processor.is_alive() and threading.current_thread() is not self.processor: self.processor.join(timeout=2.5)
        if was: emit("stopped")

    def _process_audio(self, proc):
        pre = collections.deque(maxlen=12); audio = []; speaking = False
        noise = 0.0008; loud_run = 0; silence_run = 0; loud_end = 0; voiced_frames = 0; failed_reported = False
        HANGOVER_FRAMES = 36; MAX_FRAMES = 950; frame_index = 0; last_meter = 0
        while not self.stop_event.is_set():
            try: frame = self.frames.get(timeout=0.05)
            except queue.Empty:
                if not failed_reported and proc.poll() is not None and not self.stop_event.is_set():
                    failed_reported = True; self.listening = False
                    emit("error", message="Микрофон недоступен. Проверьте подключение и попробуйте снова.", detail=" | ".join(self.stderr_tail)[-600:])
                    emit("stopped"); break
                continue
            x = frame.astype(np.float32) / 32768.0
            rms = float(np.sqrt(np.mean(x*x)))
            frame_index += 1
            if frame_index - last_meter >= 4:
                last_meter = frame_index
                emit("level", value=min(1.0, rms * 8.0))
            start_threshold = max(0.0065, noise * 3.2)
            release_threshold = max(0.0038, noise * 1.8)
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
                    end = min(len(audio), loud_end + 4); segment = audio[:end]
                    speaking = False; audio = []; pre.clear(); loud_run = 0; silence_run = 0
                    if len(segment) >= 8 and voiced_frames >= 3 and not self.stop_event.is_set():
                        self._handle_utterance(segment)
                    voiced_frames = 0

    def _handle_utterance(self, audio):
        pcm = np.concatenate(audio).astype(np.float32) / 32768.0
        audio_ms = round(len(pcm) * 1000.0 / SAMPLE_RATE)
        emit("transcribing", audio_ms=audio_ms)
        t = time.perf_counter()
        try:
            result = self.model.transcribe(pcm, language="ru", fp16=False, beam_size=1, best_of=1, condition_on_previous_text=False, without_timestamps=True, initial_prompt=RU_PROMPT)
            text = " ".join(s.get("text", "").strip() for s in result.get("segments", [])).strip()
        except Exception as exc:
            emit("error", message="Не удалось распознать речь. Попробуйте сказать ещё раз.", detail=type(exc).__name__); return
        stt_ms = round((time.perf_counter()-t)*1000)
        if not text:
            emit("idle"); return
        if self.closing.is_set(): return
        emit("speech", text=text, stt_ms=stt_ms, audio_ms=audio_ms)
        self.generation += 1; generation = self.generation; self._cancel_answer()
        intent = parse_action(text)
        if intent is not None:
            total_ms = round((time.perf_counter() - t) * 1000)
            try:
                if intent["action"] == "clear":
                    with self.overlay_lock: overlay_call(["clear"])
                    emit("answer", text="Подсказка скрыта.", source="command", stt_ms=stt_ms, total_ms=total_ms)
                    return
                target = None
                if intent["target"]:
                    target = self._locate_target(intent["target"])
                shown = self._show(intent["caption"], target=target)
                if not shown: return
                if target is not None:
                    message = "Рамка и стрелка указывают на «" + target["name"].strip() + "»."
                elif intent["target"]:
                    message = "Подсказка показана. Цель «" + intent["target"] + "» не найдена среди видимых кнопок."
                else:
                    message = "Подсказка показана."
                emit("answer", text=message, source="command", stt_ms=stt_ms, total_ms=round((time.perf_counter() - t) * 1000), target=target)
            except Exception:
                emit("error", message="Не удалось выполнить голосовую команду для подсказки.")
            return
        local = solve_locally(text)
        if local is not None:
            answer = local["answer"]
            final = "Вы сказали: «" + text + "»\n\nОтвет: " + answer
            ok = self._show(final)
            total_ms = round((time.perf_counter()-t)*1000)
            emit("answer", text=answer, final_text=final.strip(), source="local", expression=local["expression"], stt_ms=stt_ms, total_ms=total_ms)
            return
        interim = "Вы сказали: «" + text + "»\n\nДумаю над ответом…"
        self._show(interim)
        emit("thinking", text=text)
        threading.Thread(target=self._ask_harness, args=(text, generation, t), daemon=True).start()

    def _locate_target(self, label):
        """Find the centre of a visible, named UI control without sending any input."""
        script = os.path.join(APP_DIR, "voice_targets.ps1")
        if not os.path.isfile(script): return None
        shell = shutil.which("powershell.exe") or os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
        try:
            p = subprocess.run([shell, "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", script, "-Label", label, "-ExcludeProcess", str(os.getppid())], cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=6, creationflags=CREATE_NO_WINDOW)
            for line in reversed(p.stdout.decode("utf-8", "replace").splitlines()):
                try: result = json.loads(line)
                except Exception: continue
                if result.get("found") and isinstance(result.get("x"), (int, float)) and isinstance(result.get("y"), (int, float)):
                    return result
                break
        except Exception:
            pass
        return None

    def _show(self, text, target=None):
        try:
            args = ["show", "--id", "voice-answer", "--text", text[:1480], "--anchor", "bottom-right", "--width", "540", "--font-size", "21"]
            if target is not None and target.get("width", 0) > 0 and target.get("height", 0) > 0:
                # UIA gave us the real control bounds (centre + size). Outline that
                # region and let the engine choose a clear caption spot beside it.
                left = int(round(target["x"] - target["width"] / 2.0)); top = int(round(target["y"] - target["height"] / 2.0))
                args[5:7] = ["--target-rect", "%d,%d,%d,%d" % (left, top, int(round(target["width"])), int(round(target["height"])))]
            elif target is not None:
                if target["x"] >= 1780 and target["y"] >= 1320: args[6] = "top-left"
                args += ["--arrow-to-x", str(int(target["x"])), "--arrow-to-y", str(int(target["y"]))]
            with self.overlay_lock:
                overlay_call(args)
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
            if generation == self.generation: emit("error", message="DeepSeek Harness не найден в PATH. Локальный расчёт продолжает работать.")
            return
        prompt = "Ты — голосовой помощник. Ответь на реплику пользователя по-русски: коротко, по существу, без вводных фраз, без Markdown и без вызова инструментов. Если это вопрос, дай сразу ответ; обычно достаточно одного–трёх предложений. Можно использовать произношение и числа словами. Реплика: " + text
        proc = None
        try:
            proc = subprocess.Popen([dsh, "headless", "--json", "-"], cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, creationflags=CREATE_NO_WINDOW)
            with self.answer_lock: self.answer_proc = proc
            out, _ = proc.communicate(input=(prompt + "\n").encode("utf-8"), timeout=45)
            if self.closing.is_set() or generation != self.generation: return
            final_text = ""
            for raw in out.decode("utf-8", "replace").splitlines():
                try: event = json.loads(raw)
                except Exception: continue
                if event.get("type") == "final" and isinstance(event.get("text"), str): final_text = event["text"]
                elif event.get("type") == "text" and isinstance(event.get("text"), str): final_text = event["text"]
            answer = re.sub(r"[\x2a\x60]+", "", final_text).strip()
            if not answer:
                emit("error", message="Harness не вернул ответ. Попробуйте повторить вопрос."); return
            if len(answer) > 1150: answer = answer[:1147].rstrip() + "…"
            final = "Вы сказали: «" + text + "»\n\n" + answer
            self._show(final)
            emit("answer", text=answer, final_text=final.strip(), source="harness", total_ms=round((time.perf_counter()-started)*1000))
        except subprocess.TimeoutExpired:
            self._kill_tree(proc)
            if generation == self.generation and not self.closing.is_set(): emit("error", message="Harness не ответил вовремя. Попробуйте ещё раз.")
        except Exception as exc:
            if generation == self.generation and not self.closing.is_set(): emit("error", message="Не удалось получить ответ от Harness.", detail=type(exc).__name__)
        finally:
            with self.answer_lock:
                if self.answer_proc is proc: self.answer_proc = None

    def shutdown(self):
        self.closing.set(); self.stop_listening(); self._cancel_answer()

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
        elif action == "quit": break
    engine.shutdown(); emit("closed")

if __name__ == "__main__":
    try: main()
    except Exception as exc:
        emit("error", message="Голосовой помощник неожиданно завершил работу.", detail=type(exc).__name__)
        raise
