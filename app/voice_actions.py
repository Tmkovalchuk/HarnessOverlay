# -*- coding: utf-8 -*-
"""Fast, deterministic voice intents for Harness Overlay / Skydive mode. No model calls needed."""
import re

DEFAULT_HINT = "Нажмите «Далее», чтобы перейти к следующему шагу."

def normalize(text):
    return " ".join(re.sub(r"[^0-9a-zа-я ]+", " ", (text or "").lower().replace("ё", "е")).split())

def _clean_target(raw):
    label = (raw or "").strip()
    label = re.sub(r"^(?:кнопк[ауеиыо]?|элемент[ауе]?|полю?|поле|пункт[ауе]?|вкладк[ауеи]?|значок|иконк[ауеи]?|меню)\s+", "", label).strip()
    label = re.split(r"\s+(?:и|или|чтобы|которая|которую|расположен\w*|пожалуйста|на экране)\b", label)[0].strip()
    if label and len(label) <= 40:
        return label
    return None

def parse_action(text):
    raw_text = (text or "").strip()
    words = normalize(raw_text)
    if not words:
        return None
    tokens = words.split()

    # 1. Instant stop / abort (Skydive kill-switch voice commands)
    if words in ("стоп", "хватит", "остановись", "останови", "отмена", "прекрати", "замри"):
        return {"action": "stop"}

    # 2. Clear hints / outlines
    if "подсказк" in words or "рамк" in words or "стрелк" in words:
        if any(w in tokens for w in ("скрой", "скройте", "скрыть", "убери", "уберите", "убрать", "спрячь", "спрячьте", "очисти", "очистить")):
            return {"action": "clear"}

    # 3. Legacy + natural "show hint / highlight"
    if "подсказк" in words and any(w in tokens for w in ("покажи", "покажите", "показать", "выведи", "выведите", "отобрази", "отобразите")):
        target = None
        match = re.search(r"(?:на|по)?\s*кнопк[ауеиыо]?\s+([а-яa-z0-9 ]+)", words)
        if match:
            label = match.group(1).strip()
            label = re.split(r"\s+(?:и|или|чтобы|которая|которую|расположен\w*|в|на|с|по)\s+", label)[0].strip()
            if label and len(label) <= 40:
                target = label
        caption = "Нажмите «" + target[:1].upper() + target[1:] + "», чтобы продолжить." if target else DEFAULT_HINT
        return {"action": "show", "caption": caption, "target": target}

    # 4. Natural Skydive "guide / point at" without needing the word "подсказка"
    m_guide = re.match(r"^(?:покажи|покажите|подсвети|подсветите|укажи|укажите|где|найди|найдите)\s+(?:мне\s+)?(?:на\s+)?(.+)$", words)
    if m_guide and "подсказк" not in words:
        cand = m_guide.group(1).strip()
        # Only trigger deterministic UI highlight if user names a UI control or says "где кнопка ..."
        if re.search(r"\b(?:кнопк[ауеиыо]?|поле|полю|меню|вкладк[ауеи]?|значок|иконк[ауеи]?|пункт)\b", cand) or words.startswith(("подсвети", "укажи")):
            target = _clean_target(cand)
            if target:
                caption = "Вот «" + target[:1].upper() + target[1:] + "» — нажмите здесь."
                return {"action": "show", "caption": caption, "target": target}

    # 5. Skydive autonomous click ("нажми ...", "кликни ...", "открой ...", "выбери ...")
    m_click = re.match(r"^(?:нажми|нажмите|кликни|кликните|щелкни|щелкните|открой|откройте|выбери|выберите|перейди|перейдите)\s+(?:по\s+|на\s+|в\s+)?(.+)$", words)
    if m_click:
        target = _clean_target(m_click.group(1))
        if target:
            return {"action": "click", "target": target}

    # 6. Skydive autonomous type ("напечатай ...", "введи ...")
    m_type = re.match(r"^(?:напечатай|напечатайте|введи|введите|набери|наберите)\s+(?:текст\s+)?(.+)$", raw_text, flags=re.IGNORECASE)
    if m_type:
        payload = m_type.group(1).strip().strip("«»\"'")
        if payload:
            return {"action": "type", "text": payload}

    # 7. Skydive scroll ("прокрути вниз / вверх")
    if any(w in tokens for w in ("прокрути", "прокрутите", "листай", "пролистай", "скролл")):
        if any(w in tokens for w in ("вверх", "наверх", "обратно")):
            return {"action": "scroll", "direction": "up"}
        if any(w in tokens for w in ("вниз", "ниже", "дальше")):
            return {"action": "scroll", "direction": "down"}

    return None

def self_test():
    cases = [
        ("Скрой подсказку.", {"action": "clear"}),
        ("Убери все подсказки", {"action": "clear"}),
        ("Покажи подсказку и укажи стрелкой на кнопку далее.", {"action": "show", "caption": "Нажмите «Далее», чтобы продолжить.", "target": "далее"}),
        ("Покажи подсказку", {"action": "show", "caption": DEFAULT_HINT, "target": None}),
        ("Стоп", {"action": "stop"}),
        ("Нажми кнопку Далее", {"action": "click", "target": "далее"}),
        ("Подсвети кнопку Сохранить", {"action": "show", "caption": "Вот «Сохранить» — нажмите здесь.", "target": "сохранить"}),
        ("Прокрути вниз", {"action": "scroll", "direction": "down"}),
        ("Напечатай привет мир", {"action": "type", "text": "привет мир"}),
        ("Сколько будет семь умножить на восемь?", None),
        ("Объясни, почему в бассейне холодно.", None),
    ]
    for text, expected in cases:
        actual = parse_action(text)
        assert actual == expected, (text, actual, expected)
    print("voice action tests passed:", len(cases))

if __name__ == "__main__":
    import sys
    if "--self-test" in sys.argv:
        self_test()
