# HarnessOverlay — учебное дополнение: вторая шестерня z=24 к уже готовой z=20.
# Запуск: официальный Fusion MCP -> Execute -> featureType='script', language='python'.
# Скрипт строит эскиз зубчатого венца (упрощённый профиль: эвольвенты + радиальные ножки)
# и выдавливает его. Запускать в документе, где уже есть наша z=20; первая шестерня не изменяется.
# Единицы параметров ниже — миллиметры; API Fusion принимает сантиметры.
import adsk.core
import adsk.fusion
import math


def involute(angle_deg: float) -> float:
    a = math.radians(angle_deg)
    return math.tan(a) - a


def run(_context: str):
    # --- ПАРАМЕТРЫ ШЕСТЕРНИ (меняйте здесь) ---
    module_mm = 2.0          # модуль m: шаг между зубьями; диаметр делительной окружности = m*z
    tooth_count = 24         # число зубьев второй шестерни z2
    pressure_angle_deg = 20.0  # угол зацепления исходного контура
    face_width_mm = 5.0      # та же толщина, что у первой (5 мм)
    center_x_mm = 44.0       # межосевое расстояние a = m*(z1+z2)/2 = 2*(20+24)/2
    phase_rad = math.pi / tooth_count  # половина шага: зубья z24 входят во впадины z20
    bore_diameter_mm = 10.0  # диаметр посадочного отверстия
    addendum_factor = 1.0    # высота головки зуба = 1*m
    dedendum_factor = 1.25   # высота ножки зуба = 1.25*m

    app = adsk.core.Application.get()
    design = adsk.fusion.Design.cast(app.activeProduct)
    if not design:
        raise RuntimeError('Откройте новый документ Fusion в режиме конструирования')
    root = design.rootComponent
    names = [root.bRepBodies.item(i).name for i in range(root.bRepBodies.count)]
    if len(names) != 1 or not names[0].startswith('Прямозубая шестерня m2 z20'):
        raise RuntimeError('Ожидается ровно одна наша шестерня z20; документ не изменён')

    # --- РАСЧЁТ ГЕОМЕТРИИ (мм) ---
    rp = module_mm * tooth_count / 2.0          # делительная окружность d=40
    ra = rp + addendum_factor * module_mm      # окружность вершин da=44
    rf = rp - dedendum_factor * module_mm      # окружность впадин df=35
    rb = rp * math.cos(math.radians(pressure_angle_deg))  # основная окружность ≈37.59
    if not (0 < rf < rb < ra and bore_diameter_mm < 2 * rf):
        raise RuntimeError('Некорректные параметры: проверьте модуль, z, угол и отверстие')

    inv_alpha = involute(pressure_angle_deg)
    half_pitch = math.pi / (2.0 * tooth_count)
    half_base = half_pitch + inv_alpha

    def half_tooth_angle(r: float) -> float:
        # Половина угловой толщины зуба на окружности радиуса r.
        if r <= rb:
            return half_base
        ar = math.acos(rb / r)
        return half_base - (math.tan(ar) - ar)

    # --- ПОЛЮСНЫЕ КООРДИНАТЫ ЗАМКНУТОГО КОНТУРА (против часовой стрелки) ---
    radial_samples = [rb + (ra - rb) * i / 13.0 for i in range(14)]
    tip_half = half_tooth_angle(ra)
    outline = []
    pitch = 2.0 * math.pi / tooth_count
    for i in range(tooth_count):
        center = i * pitch + phase_rad
        # Правая ножка: от окружности впадин к основной окружности.
        outline.append((rf, center - half_base))
        # Правая эвольвентная сторона: от основной окружности к окружности вершин.
        for r in radial_samples:
            outline.append((r, center - half_tooth_angle(r)))
        # Площадка вершины зуба (дуга по окружности вершин).
        for k in (1, 2, 3):
            t = -1.0 + 2.0 * k / 4.0
            outline.append((ra, center + t * tip_half))
        # Левая эвольвентная сторона: обратно от вершины к основной окружности.
        outline.append((ra, center + tip_half))
        for r in reversed(radial_samples[:-1]):
            outline.append((r, center + half_tooth_angle(r)))
        # Левая ножка и дуга впадины до начала следующего зуба.
        outline.append((rf, center + half_base))
        next_center = center + pitch
        a0 = center + half_base
        a1 = next_center - half_base
        for k in (1, 2, 3, 4):
            outline.append((rf, a0 + (a1 - a0) * k / 5.0))

    # --- ЭСКИЗ НА ПЛОСКОСТИ XY ---
    cm = 0.1  # 1 мм = 0.1 см (внутренние единицы API)
    sketch = root.sketches.add(root.xYConstructionPlane)
    sketch.name = 'Профиль шестерни m=%g z=%d' % (module_mm, tooth_count)
    lines = sketch.sketchCurves.sketchLines
    vertices = [adsk.core.Point3D.create((center_x_mm + r * math.cos(a)) * cm, r * math.sin(a) * cm, 0.0) for r, a in outline]
    n = len(vertices)
    for i in range(n):
        lines.addByTwoPoints(vertices[i], vertices[(i + 1) % n])
    # Центральное отверстие: внутренний контур кольцевого профиля.
    sketch.sketchCurves.sketchCircles.addByCenterRadius(adsk.core.Point3D.create(center_x_mm * cm, 0.0, 0.0), bore_diameter_mm * cm / 2.0)

    if sketch.profiles.count < 1:
        raise RuntimeError('Fusion не распознал замкнутый профиль; проверьте эскиз')
    # Нам нужно кольцо: выбираем профиль с максимальной площадью (внешний контур с отверстием).
    profile = sketch.profiles.item(sketch.profiles.count - 1)
    for i in range(sketch.profiles.count):
        candidate = sketch.profiles.item(i)
        if candidate.areaProperties().area > profile.areaProperties().area:
            profile = candidate

    # --- ВЫДАВЛИВАНИЕ НА ТОЛЩИНУ ---
    extrudes = root.features.extrudeFeatures
    ext_input = extrudes.createInput(profile, adsk.fusion.FeatureOperations.NewBodyFeatureOperation)
    ext_input.setDistanceExtent(False, adsk.core.ValueInput.createByReal(face_width_mm * cm))
    extrude = extrudes.add(ext_input)
    extrude.name = 'Толщина %g мм' % face_width_mm
    body = root.bRepBodies.item(root.bRepBodies.count - 1)
    body.name = 'Прямозубая шестерня m%g z%d' % (module_mm, tooth_count)
    app.activeViewport.fit()
    print('OK: построена прямозубая шестерня')
    print('m=%g мм, z=%d, alpha=%g°, ширина=%g мм, отверстие=%g мм' % (module_mm, tooth_count, pressure_angle_deg, face_width_mm, bore_diameter_mm))
    print('d=%g мм; da=%g мм; df=%g мм; db=%.4f мм' % (2 * rp, 2 * ra, 2 * rf, 2 * rb))
    print('Точек контура: %d; линий: %d; профилей: %d; тел: %d; особенностей: %d' % (n, sketch.sketchCurves.sketchLines.count, sketch.profiles.count, root.bRepBodies.count, root.features.count))
    print('FINAL_SKETCH_COUNT=%d' % root.sketches.count)
