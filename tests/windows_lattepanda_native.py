"""Native Windows opening, editing and saving of pinned upstream DXF drawings."""
import hashlib
import re
from pathlib import Path
import sys
import time

from pywinauto import Desktop

from external_corpus_audit import verify_external_native_saves
from fetch_framedeck_dxf import SHA256 as FRAMEDECK_SHA256
from fetch_keycool_dxf import SHA256 as KEYCOOL_SHA256
from fetch_lattepanda_dxf import SHA256
from fetch_turing_dxf import SHA256 as TURING_SHA256
from fetch_ribbon_dxf import SHA256 as RIBBON_SHA256
from windows_dxf_picker import choose_dxf
from windows_sidebar import show_tools


def probe(executable, source, directory, fixture="lattepanda"):
    if fixture == "framedeck":
        name, version, expected_hash = "Framedeck J2", "AC1014", FRAMEDECK_SHA256
        rings, area = 3, "367.977"
        original_position = ("X 102.522…137; Y 105.5…130",)
    elif fixture == "ribbon":
        name, version, expected_hash = "Ribbon Synth", "AC1021", RIBBON_SHA256
        rings, area, hole_diameter = 17, "19231.749", "Ø 4 мм: 8 шт."
        original_position = ("X -90…90; Y -55…55",)
        moved_position = ("X 10…190; Y 5…115",)
        dx, dy, depths = 100, 60, {0: 1, 1: 16}
        label = "Ribbon Synth R2007 LINE/ARC"
    elif fixture == "turing":
        name, version, expected_hash = "Turing Pi 2", "AC1032", TURING_SHA256
        rings, area, hole_diameter = 12, "15281.129", "Ø 3.2 мм: 8 шт."
        original_position = ("X 238.593…439.093; Y 142.326…239.026",)
        moved_position = ("X 251.593…452.093; Y 159.326…256.026",)
        dx, dy, depths = 13, 17, {0: 1, 1: 11}
        label = "Turing Pi 2 R2018"
    elif fixture == "keycool":
        name, version, expected_hash = "Keycool", "AC1021", KEYCOOL_SHA256
        rings, area, hole_diameter = 89, "23014.26", "Ø 4.3 мм: 4 шт."
        original_position = ("X 27.5…", "Y -307…-186.507")
        moved_position = ("X 40.5…", "Y 10…130.493")
        dx, dy, depths = 13, 317, {0: 1, 1: 88}
        label = "Keycool R2007"
    else:
        name, version, expected_hash = "LattePanda", "AC1027", SHA256
        rings, area, hole_diameter = 11, "238021.548", "Ø 3 мм: 8 шт."
        original_position = ("X 0…558.8; Y 0…431.8",)
        moved_position = ("X 13…571.8; Y 17…448.8",)
        dx, dy, depths = 13, 17, {0: 1, 1: 1, 2: 9}
        label = "LattePanda R2013"
    original = source.read_bytes()
    if hashlib.sha256(original).hexdigest() != expected_hash:
        raise RuntimeError(f"The real {name} input did not match its upstream SHA-256")
    proc = show_tools([str(executable)], cwd=executable.parent)
    main = None

    def windows():
        roots = [w for w in Desktop(backend="uia").windows()
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def wait(check, label):
        for _ in range(90 if fixture in ("keycool", "turing", "ribbon") else 45):
            result = check()
            if result:
                return result
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        labels = [] if main is None else [t.window_text() for t in main.descendants(control_type="Text")]
        raise RuntimeError(f"{name} native GUI: missing {label}; statuses: {labels[-18:]!r}")

    def click(label):
        wait(lambda: next((b for b in main.descendants(control_type="Button")
                           if b.window_text() == label), None), label).iface_invoke.Invoke()

    def status(fragment):
        wait(lambda: any(fragment in re.sub(r"(?<=\d),(?=\d)", ".", t.window_text())
                         for t in main.descendants(control_type="Text")), fragment)

    def set_offset(name, value):
        control = wait(lambda: next((b for b in main.descendants(control_type="Edit")
                                     if b.element_info.automation_id == name), None), name)
        control.iface_value.SetValue(str(value))
        wait(lambda: control.iface_value.CurrentValue == str(value), name + " value")
        return control

    def open_dxf(path, version, position):
        click("Открыть DXF (предпросмотр)")
        choose_dxf(windows, wait, "Открыть DXF для просмотра", path)
        status("версия: " + version)
        status(f"Аналитическая вложенность: {rings} контур(ов), площадь с учётом внутренних контуров {area} мм².")
        for fragment in position:
            status(fragment)

    def save_dxf(path, cancel=False):
        click("Сохранить проверенные контуры DXF")
        choose_dxf(windows, wait, "Сохранить аналитические DXF-контуры", path,
                   "{ESC}" if cancel else "{ENTER}")
        status("Сохранение DXF отменено." if cancel else f"DXF сохранён: {rings} контур(ов), площадь")
        if not cancel:
            status("Файл: " + path.name + ".")
        if path.is_file() == cancel or source.read_bytes() != original:
            statuses = [t.window_text() for t in main.descendants(control_type="Text")
                        if "DXF сохранён" in t.window_text()]
            raise RuntimeError(f"Unexpected native Save: expected name={path.name}, cancel={cancel}, "
                               f"present={path.is_file()}, status={statuses!r}, "
                               f"neighbor files={[p.name for p in path.parent.glob('*.dxf')]!r}")

    try:
        main = wait(lambda: next((w for w in windows() if w.window_text().startswith("AI CutPro")), None),
                    "main window")
        if fixture in ("framedeck", "keycool", "turing", "ribbon"):
            set_offset("DxfToleranceBox", "0.0001")
        open_dxf(source, version, original_position)
        if fixture == "framedeck":
            status("Допуск 0.0001 мм.")
            click("Экранные контуры DXF")
            screen = wait(lambda: next((w for w in windows()
                                       if w.window_text() == "AI CutPro | Экранные контуры DXF"), None),
                          "standalone Framedeck screen contours")
            def screen_text(fragment):
                wait(lambda: any(fragment in re.sub(r"(?<=\d),(?=\d)", ".", t.window_text())
                                 for t in screen.descendants(control_type="Text")), fragment)
            screen_text("Материальные контуры: 1; вырезы: 2. Чистая площадь: 367.977 мм².")
            screen_text("На экране: 3 из 3 колец.")
            close = wait(lambda: next((b for b in screen.descendants(control_type="Button")
                                      if b.window_text() == "Закрыть контуры"), None), "close screen")
            close.iface_invoke.Invoke()
            wait(lambda: not any(w.window_text() == "AI CutPro | Экранные контуры DXF" for w in windows()),
                 "Framedeck screen closed")
            if source.read_bytes() != original:
                raise RuntimeError("The Framedeck preview altered its original DXF")
            print("GUI native Framedeck J2 R14 PASS: standalone Open, 1 outer ring, 2 cutouts, "
                  "367.977 mm² on screen, source unchanged")
            return
        x = set_offset("ExportMoveXBox", dx)
        y = set_offset("ExportMoveYBox", dy)
        click("Применить перенос X/Y")
        status(f"Преобразование «перенос» применено. Контуров: {rings}; площадь {area} мм².")
        wait(lambda: (x.iface_value.CurrentValue, y.iface_value.CurrentValue) == ("0", "0"),
             "already-applied move reset before Save")

        click("Отменить изменение")
        status("Изменение отменено.")
        status(hole_diameter)
        undone = directory / "undo-original.dxf"
        save_dxf(undone)
        click("Повторить изменение")
        status("Изменение повторено.")
        redone = directory / "redo-moved.dxf"
        save_dxf(redone, cancel=True)
        save_dxf(redone)
        open_dxf(redone, "AC1032", moved_position)
        click("Отменить изменение")
        status("Нет изменений DXF для отмены")
        if source.read_bytes() != original:
            raise RuntimeError("Native roundtrip altered the upstream drawing")

        verify_external_native_saves(source, undone, redone, dx, dy, depths)
        print(f"GUI native {label} PASS: Open, move, Undo/Redo, cancel, Save and reopen; "
              f"{rings} rings and owners verified")
    finally:
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    flags = sys.argv[3:]
    if flags not in ([], ["--keycool"], ["--turing"], ["--ribbon"], ["--framedeck"]):
        raise SystemExit("Expected executable source [--keycool | --turing | --ribbon | --framedeck]")
    fixture = flags[0][2:] if flags else "lattepanda"
    executable, source = (Path(arg).resolve(strict=True) for arg in sys.argv[1:3])
    directory = (Path.cwd() / "dist" / (fixture + "-native")).resolve()
    directory.mkdir(parents=True, exist_ok=True)
    for name in ("undo-original.dxf", "redo-moved.dxf"):
        (directory / name).unlink(missing_ok=True)
    probe(executable, source, directory, fixture=fixture)
