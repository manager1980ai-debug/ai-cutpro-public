"""Windows-only acceptance of opening, editing and saving the upstream R2013 DXF."""
import hashlib
import re
from pathlib import Path
import subprocess
import sys
import time

from pywinauto import Desktop

from external_corpus_audit import verify_lattepanda_native_saves
from fetch_lattepanda_dxf import SHA256
from windows_dxf_picker import choose_dxf


def probe(executable, source, directory):
    original = source.read_bytes()
    if hashlib.sha256(original).hexdigest() != SHA256:
        raise RuntimeError("The real LattePanda R2013 input did not match its upstream SHA-256")
    proc = subprocess.Popen([str(executable)], cwd=executable.parent)
    main = None
    dx, dy = 13, 17

    def windows():
        roots = [w for w in Desktop(backend="uia").windows()
                 if w.process_id() == proc.pid and w.is_visible()]
        return roots + [w for root in roots for w in root.descendants(control_type="Window")
                        if w.process_id() == proc.pid and w.is_visible()]

    def wait(check, label):
        for _ in range(45):
            result = check()
            if result:
                return result
            if proc.poll() is not None:
                break
            time.sleep(0.2)
        labels = [] if main is None else [t.window_text() for t in main.descendants(control_type="Text")]
        raise RuntimeError(f"LattePanda native GUI: missing {label}; statuses: {labels[-18:]!r}")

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
        status("Аналитическая вложенность: 11 контур(ов), площадь с учётом внутренних контуров 238021.548 мм².")
        status(position)

    def save_dxf(path, cancel=False):
        click("Сохранить проверенные контуры DXF")
        choose_dxf(windows, wait, "Сохранить аналитические DXF-контуры", path,
                   "{ESC}" if cancel else "{ENTER}")
        status("Сохранение DXF отменено." if cancel else "DXF сохранён: 11 контур(ов), площадь")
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
        open_dxf(source, "AC1027", "X 0…558.8; Y 0…431.8")
        x = set_offset("ExportMoveXBox", dx)
        y = set_offset("ExportMoveYBox", dy)
        click("Применить перенос X/Y")
        status("Преобразование «перенос» применено. Контуров: 11; площадь 238021.548 мм².")
        wait(lambda: (x.iface_value.CurrentValue, y.iface_value.CurrentValue) == ("0", "0"),
             "already-applied move reset before Save")

        click("Отменить изменение")
        status("Изменение отменено.")
        status("Ø 3 мм: 8 шт.")
        undone = directory / "undo-original.dxf"
        save_dxf(undone)
        click("Повторить изменение")
        status("Изменение повторено.")
        redone = directory / "redo-moved.dxf"
        save_dxf(redone, cancel=True)
        save_dxf(redone)
        open_dxf(redone, "AC1032", "X 13…571.8; Y 17…448.8")
        click("Отменить изменение")
        status("Нет изменений DXF для отмены")
        if source.read_bytes() != original:
            raise RuntimeError("Native roundtrip altered the upstream drawing")

        verify_lattepanda_native_saves(source, undone, redone, dx, dy)
        print("GUI native LattePanda R2013 PASS: Open, move, Undo/Redo, cancel, Save and reopen; 11 rings and owners verified")
    finally:
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    executable, source = (Path(arg).resolve(strict=True) for arg in sys.argv[1:])
    directory = (Path.cwd() / "dist").resolve(strict=True)
    for name in ("undo-original.dxf", "redo-moved.dxf"):
        (directory / name).unlink(missing_ok=True)
    probe(executable, source, directory)
