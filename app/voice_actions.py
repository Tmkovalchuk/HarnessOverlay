# -*- coding: utf-8 -*-
"""Fast, deterministic voice intents for the overlay. No model calls are needed."""
import re

DEFAULT_HINT = "Нажмите «Далее», чтобы перейти к следующему шагу."

def normalize(text):
    return " ".join(re.sub(r"[^0-9a-zа-я ]+", " ", (text or "").lower().replace("ё", "е")).split())

def parse_action(text):
    words = normalize(text)
    if not words or "подсказк" not in words:
        return None
    tokens = words.split()
    if any(word in tokens for word in ("скрой", "скройте", "скрыть", "убери", "уберите", "убрать", "спрячь", "спрячьте")):
        return {"action": "clear"}
    if any(word in tokens for word in ("покажи", "покажите", "показать", "выведи", "выведите", "отобрази", "отобразите")):
        target = None
        match = re.search(r"(?:на|по)?\s*кнопк[ауеиыо]?\s+([а-яa-z0-9 ]+)", words)
        if match:
            label = match.group(1).strip()
            label = re.split(r"\s+(?:и|или|чтобы|которая|которую|которая|расположен\w*|в|на|с|по)\s+", label)[0].strip()
            if label and len(label) <= 40: target = label
        caption = "Нажмите «" + target[:1].upper() + target[1:] + "», чтобы продолжить." if target else DEFAULT_HINT
        return {"action": "show", "caption": caption, "target": target}
    return None

def self_test():
    cases = [
        ("Скрой подсказку.", {"action": "clear"}),
        ("Убери все подсказки", {"action": "clear"}),
        ("Покажи подсказку и укажи стрелкой на кнопку далее.", {"action": "show", "caption": "Нажмите «Далее», чтобы продолжить.", "target": "далее"}),
        ("Покажи подсказку", {"action": "show", "caption": DEFAULT_HINT, "target": None}),
        ("Сколько будет семь умножить на восемь?", None),
        ("Объясни, почему в бассейне холодно.", None),
    ]
    for text, expected in cases:
        actual = parse_action(text)
        assert actual == expected, (text, actual, expected)
    print("voice action tests passed:", len(cases))

if __name__ == "__main__":
    import sys
    if "--self-test" in sys.argv: self_test()
