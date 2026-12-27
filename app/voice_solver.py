# -*- coding: utf-8 -*-
"""Instant local answers for clearly spoken arithmetic. No network or model is used here."""
import ast, math, re, sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

UNITS = {
    0: "ноль нуля нолю нулем нулём", 1: "один одна одно одни одного одной одному одним одном одну одних",
    2: "два две двух двум двумя", 3: "три трех трёх трем трём тремя", 4: "четыре четырех четырёх четырем четырём четырьмя",
    5: "пять пяти пятью", 6: "шесть шести шестью", 7: "семь семи семью", 8: "восемь восьми восемью", 9: "девять девяти девятью", 10: "десять десяти десятью",
    11: "одиннадцать одиннадцати одиннадцатью", 12: "двенадцать двенадцати двенадцатью", 13: "тринадцать тринадцати тринадцатью",
    14: "четырнадцать четырнадцати четырнадцатью", 15: "пятнадцать пятнадцати пятнадцатью", 16: "шестнадцать шестнадцати шестнадцатью",
    17: "семнадцать семнадцати семнадцатью", 18: "восемнадцать восемнадцати восемнадцатью", 19: "девятнадцать девятнадцати девятнадцатью",
    20: "двадцать двадцати двадцатью", 30: "тридцать тридцати тридцатью", 40: "сорок сорока",
    50: "пятьдесят пятидесяти пятьюдесятью", 60: "шестьдесят шестидесяти шестьюдесятью", 70: "семьдесят семидесяти семьюдесятью",
    80: "восемьдесят восьмидесяти восемьюдесятью", 90: "девяносто девяноста",
    100: "сто ста", 200: "двести двухсот двумстам двумястами", 300: "триста трехсот трёхсот тремстам трёмстам тремястами",
    400: "четыреста четырехсот четырёхсот четыремстам четырёмстам четырьмястами", 500: "пятьсот пятисот пятистам пятьюстами",
    600: "шестьсот шестисот шестистам шестьюстами", 700: "семьсот семисот семистам семьюстами",
    800: "восемьсот восьмисот восьмистам восемьюстами", 900: "девятьсот девятисот девятистам девятьюстами",
}
SCALES = {
    1000: "тысяча тысячи тысяч тысячу тысячей тысяче тысячам тысячами тысячах",
    1000000: "миллион миллиона миллионов миллионом миллионе миллиону миллионам миллионами миллионах",
}
VALUES = {}
for value, forms in UNITS.items():
    for form in forms.split(): VALUES[form] = (value, False)
for value, forms in SCALES.items():
    for form in forms.split(): VALUES[form] = (value, True)
INSTRUMENTAL = set("двумя тремя четырьмя пятью шестью семью восемью девятью десятью двадцатью тридцатью пятьюдесятью шестьюдесятью семьюдесятью восемьюдесятью девяноста".split())
TENS = set(range(20, 100, 10))
CUES = ("сколько будет", "сколько получится", "чему равно", "чему равен", "посчитай", "вычисли", "реши", "ответь сколько", "сколько же будет")

def tokens(text):
    return re.findall(r"[a-zа-яё0-9]+", (text or "").lower().replace("ё", "е"))

def number_at(words, i):
    """Read one spoken cardinal, including compound forms such as две тысячи триста."""
    total = 0; current = 0; saw = False; last = None
    j = i
    while j < len(words):
        original = words[j]
        item = VALUES.get(original)
        if item is None: break
        value, is_scale = item
        # An instrumental numeral (семью, пятью) ends the multiplicand: "семью восемь" = 7 and 8.
        if original in INSTRUMENTAL:
            if not saw and current == 0 and value >= 1: current = value
            elif current == 0: current = value
            else: current += value
            saw = True; last = original; j += 1; break
        if is_scale:
            if current == 0: current = 1
            total += current * value; current = 0; saw = True
        elif value >= 100:
            current += value; saw = True
        elif value >= 20 and value % 10 == 0:
            current += value; saw = True
        else:
            # Units/teens simply add to an existing tens/hundreds value.
            current += value; saw = True
        last = original; j += 1
    if not saw: return None, i
    return total + current, j

def normalize_words(text):
    """Convert spoken Russian number words to digits; retain which tokens came from speech numbers."""
    raw = (text or "").lower().replace("ё", "е")
    # Frequent orthographic variants produced by Russian speech recognition.
    raw = re.sub(r"семь\s*[ью]+", " семью ", raw); raw = re.sub(r"восьмью", " восемью ", raw)
    # Whisper may write spoken "семью восемь" as a digit pair: 7-8, 7.8 or 7,8.
    raw = re.sub(r"(?<![0-9])([0-9])[.,\-–—]([0-9])(?![0-9])", r" \1 умножить на \2 ", raw)
    raw = re.sub(r"дважды", " 2 * ", raw); raw = re.sub(r"трижды", " 3 * ", raw)
    words = tokens(raw); out = []; i = 0
    while i < len(words):
        value, end = number_at(words, i)
        if value is not None:
            out.append((str(value), True, words[end - 1] in INSTRUMENTAL)); i = end
        else:
            out.append((words[i], False, False)); i += 1
    return out

def format_number(value):
    if isinstance(value, bool): return str(value)
    if isinstance(value, int): return str(value)
    if isinstance(value, float):
        if not math.isfinite(value): return None
        if abs(value - round(value)) < 1e-10: return str(int(round(value)))
        raw = format(value, ".10g")
        if "e" in raw or "E" in raw: raw = format(value, ".6f").rstrip("0").rstrip(".")
        return raw.replace(".", ",")
    return None

def evaluate(node):
    if isinstance(node, ast.Expression): return evaluate(node.body)
    if isinstance(node, ast.Constant) and isinstance(node.value, (int, float)) and not isinstance(node.value, bool): return node.value
    if isinstance(node, ast.UnaryOp) and isinstance(node.op, (ast.UAdd, ast.USub)):
        v = evaluate(node.operand); return v if isinstance(node.op, ast.UAdd) else -v
    if isinstance(node, ast.BinOp):
        a = evaluate(node.left); b = evaluate(node.right)
        if isinstance(node.op, ast.Add): return a + b
        if isinstance(node.op, ast.Sub): return a - b
        if isinstance(node.op, ast.Mult): return a * b
        if isinstance(node.op, ast.Div):
            if b == 0: raise ZeroDivisionError()
            return a / b
        if isinstance(node.op, ast.Pow):
            if abs(b) > 100 or (abs(a) > 1e6 and b > 10): raise ValueError("too large")
            return a ** b
        if isinstance(node.op, ast.Mod): return a % b
    raise ValueError("unsupported expression")

def solve(text):
    """Return {expression, answer} for an arithmetic question, otherwise None."""
    normalized = (text or "").lower().replace("ё", "е")
    cue = any(c in normalized for c in CUES)
    parts = normalize_words(text)
    # Join converted speech numbers with explicit multiplication only in a question/math context.
    chunks = []
    for idx, (word, was_number, instrumental) in enumerate(parts):
        if idx and was_number and parts[idx - 1][1] and (instrumental or parts[idx - 1][2] or cue):
            chunks.append("*")
        chunks.append(word)
    s = " " + " ".join(chunks) + " "
    # Whisper may write spoken "семью восемь" as a digit pair: 7-8, 7.8 or 7,8.
    if cue: s = re.sub(r"(?<![0-9])([0-9])[.,\-–—]([0-9])(?![0-9])", r" \1 * \2 ", s)
    s = re.sub(r" (умножить|помножить|умножь|умножьте) (на )?", " * ", s)
    s = re.sub(r" (разделить|поделить|дели) (на )?", " / ", s)
    s = re.sub(r" (плюс|прибавить|прибавь|сложить) ", " + ", s)
    s = re.sub(r" (минус|отнять|вычесть|отними) ", " - ", s)
    s = re.sub(r" ([0-9]+) на ([0-9]+) ", r" \1 * \2 ", s)
    s = re.sub(r" ([0-9]+) процент(?:а|ов)? от ([0-9]+) ", r" (\1 * \2 / 100) ", s)
    s = re.sub(r" (?:из|от) ([0-9]+) (?:вычесть|отнять|минус) ([0-9]+) ", r" \1 - \2 ", s)
    s = re.sub(r" (?:к) ([0-9]+) (?:прибавить|плюс) ([0-9]+) ", r" \1 + \2 ", s)
    s = re.sub(r" в квадрате ", " ** 2 ", s); s = re.sub(r" в кубе ", " ** 3 ", s)
    s = re.sub(r" корень из ", " sqrt ", s)
    s = re.sub(r"\s+", " ", s).strip()
    # Spoken square root: solve common exact squares locally.
    m = re.fullmatch(r"сколько будет sqrt (\d+)", s)
    if m:
        n = int(m.group(1)); r = math.isqrt(n)
        if r * r == n: return {"expression": "sqrt(%d)" % n, "answer": str(r)}
    # Strip conversational wrappers but leave only a strict mathematical alphabet.
    expr = re.sub(r"[^0-9+\-*/(). ]", " ", s)
    expr = re.sub(r"\s+", " ", expr).strip()
    if not expr or len(expr) > 160: return None
    has_operator = bool(re.search(r"\d\s*(?:\+|-|\*|/|\*\*)", expr)) or "sqrt" in s
    if not has_operator and not (cue and re.fullmatch(r"\d+(?:\.\d+)?", expr)): return None
    try:
        tree = ast.parse(expr, mode="eval")
        value = evaluate(tree)
        formatted = format_number(value)
        if formatted is None: return None
        clean = expr.replace("**", "^").replace("*", "×").replace("/", "÷")
        return {"expression": clean, "answer": formatted}
    except ZeroDivisionError: return {"expression": expr, "answer": "На ноль делить нельзя."}
    except Exception: return None

CASES = [
    ("Сколько будет семью восемь? Ответь коротко.", "56"),
    ("Сколько будет семьью восемь?", "56"),
    ("Сколько будет 7-8?", "56"),
    ("Сколько будет семь плюс восемь?", "15"),
    ("Сколько будет двадцать три минус четыре?", "19"),
    ("Сколько будет сто сорок семь плюс тринадцать?", "160"),
    ("Сколько будет две тысячи триста минус триста?", "2000"),
    ("Вычисли семнадцать умножить на три.", "51"),
    ("Сколько будет восемьдесят четыре разделить на четыре?", "21"),
    ("Сколько будет двадцать процентов от двухсот?", "40"),
    ("Сколько будет два плюс два умножить на два?", "6"),
    ("Чему равно пять в квадрате?", "25"),
    ("Сколько будет корень из восьмидесяти одного?", "9"),
    ("Сколько будет одиннадцать минус восемнадцать?", "-7"),
    ("Посчитай восемь разделить на ноль.", "На ноль делить нельзя."),
    ("Почему небо синее?", None), ("Объясни, почему 2 больше 1.", None),
    ("Расскажи про семью и восемь друзей.", None),
]
if __name__ == "__main__":
    if "--self-test" in sys.argv:
        failed = 0
        for text, expected in CASES:
            result = solve(text)
            got = None if result is None else result["answer"]
            if got != expected: failed += 1; print("FAIL", text, "expected", expected, "got", got)
        print("voice solver: %d cases, %d failed" % (len(CASES), failed))
        sys.exit(1 if failed else 0)
    else: print(solve(" ".join(sys.argv[1:])))